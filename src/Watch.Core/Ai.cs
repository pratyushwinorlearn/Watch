using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Watch.Core;

public sealed record AiSettings(bool Enabled = false, string Endpoint = "http://localhost:11434/v1/chat/completions",
    string Model = "");

public interface IWatchDraftProvider
{
    Task<WatchConfig> Draft(string instruction, AiSettings settings, CancellationToken token);
}

public sealed class OpenAiCompatibleProvider(HttpClient http, ISecretStore secrets) : IWatchDraftProvider
{
    public async Task<WatchConfig> Draft(string instruction, AiSettings settings, CancellationToken token)
    {
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Model))
            throw new SourceException("Enable an AI provider and enter its model in Integrations.", unavailable: false);
        if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > 2000)
            throw new SourceException("Enter a watch description of up to 2,000 characters.", unavailable: false);
        var endpoint = SourceSafety.HttpUri(settings.Endpoint, true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        token = timeout.Token;
        var schema = string.Join("\n", SourceCatalog.All.Where(source => source.Kind != SourceKind.Screen)
            .Select(source => $"{source.Kind}: {string.Join(", ", source.Modes)}. Target: {source.TargetLabel}. Argument: {source.ArgumentLabel}."));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new
            {
                model = settings.Model,
                messages = new[]
                {
                    new { role = "system", content = "Return a JSON object with name, sourceKind, target, mode, argument, ruleKind, operand. " +
                        "The user must confirm it. Use an empty target when unspecified. Do not output commands, credentials, screen capture or actions. " +
                        "Rules: " + string.Join(", ", Enum.GetNames<RuleKind>()) + "\n" + schema },
                    new { role = "user", content = instruction }
                },
                response_format = new { type = "json_object" }
            })
        };
        if (secrets.Read("ai") is { Length: > 0 } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        RemoteSources.EnsureSuccess(response);
        using var json = JsonDocument.Parse(await RemoteSources.ReadBounded(response, token));
        var raw = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()!;
        return ParseDraft(raw);
    }

    public static WatchConfig ParseDraft(string json)
    {
        using var document = JsonDocument.Parse(json);
        string Field(string name, int max = 512) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? SourceSafety.Clip(value.GetString()!.Trim(), max) : "";
        if (!Enum.TryParse<SourceKind>(Field("sourceKind"), true, out var kind) || !Enum.IsDefined(kind) || kind == SourceKind.Screen ||
            !Enum.TryParse<RuleKind>(Field("ruleKind"), true, out var rule) || !Enum.IsDefined(rule))
            throw new SourceException("The provider returned an unsupported watch draft.", unavailable: false);
        var definition = SourceCatalog.For(kind);
        var mode = definition.Modes.FirstOrDefault(mode => mode.Equals(Field("mode"), StringComparison.OrdinalIgnoreCase)) ?? definition.Modes[0];
        return new(Guid.NewGuid(), Field("name", 100), new(kind, Field("target", 2048), mode, Field("argument")),
            new(rule, Field("operand")), Math.Max(30, definition.Minimum), Created: DateTimeOffset.UtcNow);
    }
}

