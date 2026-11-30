using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Watch.Desktop;

internal static class ShortcutLauncher
{
    public const string Mode = "--shortcut-launcher";
    public const string AddWatch = "--add-watch";
    private const int HotkeyId = 1;

    public static string Scope(string directory) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..24];

    public static string EventName(string scope, string action) => $"Local\\WATCH-{action}-{scope}";

    public static int Run(string directory, bool isolated, string binding)
    {
        var scope = Scope(directory);
        using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(scope, "LauncherStop"));
        using var instance = new Mutex(true, EventName(scope, "Launcher"), out var acquired);
        if (!acquired) return 0;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(scope, "LauncherReady"));
        using var window = new HwndSource(new HwndSourceParameters("WATCH Shortcut Launcher") { ParentWindow = new nint(-3) });
        var dispatcher = Dispatcher.CurrentDispatcher;
        window.AddHook((nint _, int message, nint id, nint data, ref bool handled) =>
        {
            if (message == 0x0312 && id == HotkeyId)
            {
                handled = true;
                if (!TrySignal(scope, "Add"))
                {
                    try { using var launched = StartProcess(AddWatch, isolated ? directory : null); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            return 0;
        });
        if (!Native.Hotkey(window.Handle, HotkeyId, binding)) return 1;

        var wait = ThreadPool.RegisterWaitForSingleObject(stop, (_, _) =>
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal), null, -1, true);
        try
        {
            ready.Set();
            Dispatcher.Run();
            return 0;
        }
        finally
        {
            wait.Unregister(null);
            Native.UnregisterHotKey(window.Handle, HotkeyId);
            ready.Reset();
            instance.ReleaseMutex();
        }
    }

    public static bool IsReady(string scope)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(scope, "LauncherReady"), out var ready)) return false;
        using (ready) return ready.WaitOne(0);
    }

    public static async Task<bool> Start(string scope, string binding)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(scope, "LauncherReady"));
        if (ready.WaitOne(0)) return true;
        using var process = StartProcess(Mode, null, binding);
        if (process is null) return false;
        return await Task.Run(() =>
        {
            for (var attempt = 0; attempt < 100 && !process.HasExited; attempt++)
                if (ready.WaitOne(50)) return true;
            return ready.WaitOne(0);
        });
    }

    public static Task<bool> Stop(string scope) => Task.Run(() =>
    {
        if (!Mutex.TryOpenExisting(EventName(scope, "Launcher"), out var instance)) return true;
        using (instance)
        {
            TrySignal(scope, "LauncherStop");
            try
            {
                if (!instance.WaitOne(TimeSpan.FromSeconds(4))) return false;
            }
            catch (AbandonedMutexException) { }
            instance.ReleaseMutex();
            return true;
        }
    });

    private static bool TrySignal(string scope, string action)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(scope, action), out var signal)) return false;
        using (signal) return signal.Set();
    }

    private static Process? StartProcess(string mode, string? directory, string? binding = null)
    {
        if (Environment.ProcessPath is not { } executable) return null;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(mode);
        if (binding is not null)
        {
            start.ArgumentList.Add("--binding");
            start.ArgumentList.Add(binding);
        }
        if (directory is not null)
        {
            start.ArgumentList.Add("--data-dir");
            start.ArgumentList.Add(directory);
        }
        return Process.Start(start);
    }
}
