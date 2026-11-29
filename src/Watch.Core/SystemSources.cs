using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Watch.Core;

public sealed class SystemSources : ISourceAdapter
{
    public IReadOnlyCollection<SourceKind> Kinds { get; } = [SourceKind.System, SourceKind.Process];
    private readonly SemaphoreSlim gpuGate = new(1);
    private DateTimeOffset gpuChecked;
    private string[][] gpuRows = [];

    public async Task<Observation> Check(CheckContext context, CancellationToken token)
    {
        var source = context.Config.Source;
        if (source.Kind == SourceKind.Process) return ProcessValue(source);
        return source.Mode switch
        {
            "CPU usage" => Observation.Numeric(await Cpu(token), "%"),
            "RAM usage" => Observation.Numeric(Ram(), "%"),
            "Disk free GB" => Observation.Numeric(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(source.Target))!).AvailableFreeSpace / 1e9, " GB"),
            "Battery" => Observation.Numeric(Battery().BatteryLifePercent is 255 ? throw Unsupported("Battery status") : Battery().BatteryLifePercent, "%"),
            "Plugged in" => Battery().AcLineStatus switch
            {
                0 => Observation.Presence(false, "", "On battery"),
                1 => Observation.Presence(true, "Plugged in", ""),
                _ => throw Unsupported("Power connection")
            },
            "Network connected" => Observation.Presence(NetworkInterface.GetIsNetworkAvailable(), "Connected", "Disconnected"),
            _ => await Gpu(source, token)
        };
    }

    private static Observation ProcessValue(Source source)
    {
        if (source.Mode == "Local TCP port")
        {
            if (!int.TryParse(source.Target, out var port) || port is < 1 or > 65535)
                throw new SourceException("Enter a TCP port between 1 and 65535.", unavailable: false);
            var exists = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
            return Observation.Presence(exists, "Listening", "Closed");
        }
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(source.Target));
        try
        {
            return source.Mode == "Memory MB" ? Observation.Numeric(processes.Sum(item => item.WorkingSet64) / 1e6, " MB") with { Present = processes.Length > 0 }
                : Observation.Presence(processes.Length > 0, "Running", "Stopped");
        }
        catch (InvalidOperationException) { throw new SourceException("Process state changed during the check."); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private async Task<Observation> Gpu(Source source, CancellationToken token)
    {
        if (!int.TryParse(source.Target, out var index) || index < 0) throw new SourceException("Enter an NVIDIA GPU index, usually 0.");
        await gpuGate.WaitAsync(token);
        try
        {
            if (DateTimeOffset.UtcNow - gpuChecked > TimeSpan.FromSeconds(3))
            {
                var exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
                if (!File.Exists(exe)) throw Unsupported("NVIDIA GPU metrics");
                var start = new ProcessStartInfo(exe, "--query-gpu=utilization.gpu,temperature.gpu,memory.used --format=csv,noheader,nounits")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using var process = Process.Start(start) ?? throw Unsupported("NVIDIA GPU metrics");
                try
                {
                    var output = process.StandardOutput.ReadToEndAsync(token);
                    var errors = process.StandardError.ReadToEndAsync(token);
                    await process.WaitForExitAsync(token);
                    await errors;
                    if (process.ExitCode != 0) throw Unsupported("NVIDIA GPU metrics");
                    gpuRows = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(row => row.Split(',', StringSplitOptions.TrimEntries)).ToArray();
                    gpuChecked = DateTimeOffset.UtcNow;
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
            var (column, unit) = source.Mode switch { "GPU usage" => (0, "%"), "GPU temperature" => (1, " °C"), _ => (2, " MB") };
            if (index >= gpuRows.Length || gpuRows[index].Length <= column || !Observation.TryNumber(gpuRows[index][column], out var metric))
                throw Unsupported(source.Mode);
            return Observation.Numeric(metric, unit);
        }
        finally { gpuGate.Release(); }
    }

    private static async Task<double> Cpu(CancellationToken token)
    {
        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1)) throw Unsupported("CPU usage");
        await Task.Delay(275, token);
        if (!GetSystemTimes(out var idle2, out var kernel2, out var user2)) throw Unsupported("CPU usage");
        var total = kernel2 - kernel1 + user2 - user1;
        return total <= 0 ? throw Unsupported("CPU usage") : Math.Clamp(100d * (total - (idle2 - idle1)) / total, 0, 100);
    }

    private static double Ram()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0
            ? 100d * (status.TotalPhysical - status.AvailablePhysical) / status.TotalPhysical : throw Unsupported("RAM usage");
    }

    private static PowerStatus Battery() => GetSystemPowerStatus(out var status) ? status : throw Unsupported("Battery status");
    private static SourceException Unsupported(string metric) => new(metric + " is unavailable on this computer.");

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
}

