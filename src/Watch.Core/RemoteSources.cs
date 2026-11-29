using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Watch.Core;

public sealed class RemoteSources(HttpClient http, ISecretStore secrets) : ISourceAdapter
{
    public IReadOnlyCollection<SourceKind> Kinds { get; } = [SourceKind.Website, SourceKind.Api, SourceKind.GitHub];
    private const int MaxBody = 2 * 1024 * 1024;
    public static HttpClient Client() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10), ConnectTimeout = TimeSpan.FromSeconds(7), UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<Observation> Check(CheckContext context, CancellationToken token)
    {
        var config = context.Config;
        if (config.Source.Kind == SourceKind.GitHub) return await CheckGitHub(config.Source, token);
        var source = config.Source;
        var uri = SourceSafety.HttpUri(source.Target);
        var secret = source.Kind == SourceKind.Api && source.Extra.Length > 0
            ? context.PreviewSecret ?? secrets.Read("watch-" + config.Id) : null;
        if (source.Kind == SourceKind.Api && source.Extra.Length > 0 && string.IsNullOrEmpty(secret))
            throw new SourceException("Add the API header value in the watch editor.", true);
        var clock = Stopwatch.StartNew();
        using var response = await Get(uri, null, source.Extra, secret, token);
        var link = uri.AbsoluteUri;
        if (source.Mode == "Status") return Observation.Numeric((int)response.StatusCode) with { Link = link };
        if (source.Mode == "Health")
        {
            if (IsRateLimited(response)) EnsureSuccess(response);
            return Observation.Presence(response.IsSuccessStatusCode, "Available", $"Unavailable ({(int)response.StatusCode})") with { Link = link };
        }
        EnsureSuccess(response);
        if (source.Mode == "Response time") return Observation.Numeric(clock.Elapsed.TotalMilliseconds, " ms") with { Link = link };
        var body = await ReadBounded(response, token);
        if (source.Kind == SourceKind.Api)
        {
            using var json = JsonDocument.Parse(body);
            return ValueParsing.JsonValue(json.RootElement, source.Argument) with { Link = link };
        }
        var normalized = await Normalize(body, source.Argument, token);
        return source.Mode == "Price" ? Observation.Numeric(ValueParsing.Price(normalized)) with { Link = link }
            : FileSources.TextValue(normalized, link);
    }

    public static async Task<string> Normalize(string html, string selector, CancellationToken token)
    {
        using var document = await new HtmlParser().ParseDocumentAsync(html, token);
        foreach (var element in document.QuerySelectorAll("script, style, noscript, template, [hidden]")) element.Remove();
        IElement? match;
        try { match = selector.Length == 0 ? document.Body : document.QuerySelector(selector); }
        catch (DomException) { throw new SourceException("The CSS selector is invalid.", unavailable: false); }
        if (match is null) throw new SourceException("The selector did not match. The page may have changed or require JavaScript.");
        return string.Join(' ', match.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<Observation> CheckGitHub(Source source, CancellationToken token)
    {
        var pieces = source.Target.Split('/').Select(Uri.EscapeDataString);
        var repo = string.Join('/', pieces);
        var home = "https://github.com/" + repo;
        var prefix = $"https://api.github.com/repos/{repo}/";
        var secret = secrets.Read("github");
        var branch = source.Extra.Length > 0 ? "&branch=" + Uri.EscapeDataString(source.Extra) : "";
        var suffix = source.Mode switch
        {
            "Latest release" => "releases/latest",
            "Latest commit" => "commits?per_page=1" + (source.Extra.Length > 0 ? "&sha=" + Uri.EscapeDataString(source.Extra) : ""),
            _ => "actions/" + (source.Argument.Length > 0 ? $"workflows/{Uri.EscapeDataString(source.Argument)}/" : "") +
                "runs?per_page=1" + branch + "&status=" + (source.Mode switch
                {
                    "Successful run" => "success", "Failed run" => "failure", "Cancelled run" => "cancelled", _ => "completed"
                })
        };
        using var response = await Get(new Uri(prefix + suffix), secret, "", null, token);
        if (response.StatusCode == HttpStatusCode.NotFound && source.Mode == "Latest release")
            return new("No release available", Present: false, Link: home);
        EnsureSuccess(response);
        using var json = JsonDocument.Parse(await ReadBounded(response, token));
        var root = json.RootElement;
        if (source.Mode == "Latest release")
            return GitHubResult(root, String(root, "tag_name") ?? "Release", "id", home);
        if (source.Mode == "Latest commit")
        {
            if (root.GetArrayLength() == 0) return new("No commits", Present: false, Link: home);
            var entry = root[0];
            var sha = String(entry, "sha") ?? "";
            return GitHubResult(entry, sha[..Math.Min(8, sha.Length)], "sha", home);
        }
        var runs = root.GetProperty("workflow_runs");
        if (runs.GetArrayLength() == 0) return new("No matching workflow runs", Present: false, Link: home);
        var run = runs[0];
        var result = GitHubResult(run, String(run, "conclusion") ?? "completed", "id", home);
        var attempt = String(run, "run_attempt");
        return result with { Identity = result.Identity + "/" + attempt };
    }

    private static Observation GitHubResult(JsonElement element, string value, string identityKey, string fallback)
    {
        var link = String(element, "html_url");
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" || uri.UserInfo.Length > 0)
            link = fallback;
        return new(value, Present: true, Identity: String(element, identityKey), Link: link);
    }

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
        ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText() : null;

    private async Task<HttpResponseMessage> Get(Uri initial, string? bearer, string header, string? secret, CancellationToken token)
    {
        var uri = initial;
        for (var i = 0; i <= 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("WATCH/0.1");
            if (uri.Host == "api.github.com" && uri.Scheme == "https" && uri.IsDefaultPort && bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            }
            if (secret is not null && uri.Scheme == initial.Scheme && uri.Host == initial.Host && uri.Port == initial.Port)
            {
                if (!Conditions.Pattern(@"^[A-Za-z0-9-]{1,80}\z").IsMatch(header) ||
                    new[] { "Host", "Content-Length", "Transfer-Encoding", "Connection", "Proxy-Authorization" }.Contains(header, StringComparer.OrdinalIgnoreCase)
                    || secret.Contains('\r') || secret.Contains('\n') || !request.Headers.TryAddWithoutValidation(header, secret))
                    throw new SourceException("The API header is invalid.", unavailable: false);
            }
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is null) return response;
            var redirect = new Uri(uri, response.Headers.Location);
            response.Dispose();
            uri = SourceSafety.HttpUri(redirect.AbsoluteUri, initial.Scheme == "https");
        }
        throw new SourceException("The endpoint redirected too many times.");
    }

    public static bool IsRateLimited(HttpResponseMessage response) => (int)response.StatusCode == 429 ||
        (response.StatusCode == HttpStatusCode.Forbidden &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) && values.Contains("0"));

    public static void EnsureSuccess(HttpResponseMessage response)
    {
        var code = (int)response.StatusCode;
        if (IsRateLimited(response))
        {
            var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow);
            if (retry is null && response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
                long.TryParse(reset.FirstOrDefault(), out var unix) && unix is > 0 and < 253402300799)
                retry = DateTimeOffset.FromUnixTimeSeconds(unix) - DateTimeOffset.UtcNow;
            throw new SourceException("The endpoint is rate limiting requests.", retryAfter: retry ?? TimeSpan.FromMinutes(1));
        }
        if (code is 401 or 403) throw new SourceException($"Authentication or access is required (HTTP {code}).", true);
        if (!response.IsSuccessStatusCode) throw new SourceException($"The endpoint returned HTTP {code}.", unavailable: code >= 500);
    }

    public static async Task<string> ReadBounded(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MaxBody) throw new SourceException("The response exceeds 2 MB.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var destination = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0) break;
            if (destination.Length + read > MaxBody) throw new SourceException("The response exceeds 2 MB.");
            destination.Write(buffer, 0, read);
        }
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        Encoding encoding;
        try { encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset); }
        catch (ArgumentException) { encoding = Encoding.UTF8; }
        using var reader = new StreamReader(new MemoryStream(destination.GetBuffer(), 0, (int)destination.Length), encoding);
        return await reader.ReadToEndAsync(token);
    }
}

