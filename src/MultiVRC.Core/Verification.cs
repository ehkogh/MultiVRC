using System.Text.Json;

namespace MultiVRC.Core;

public enum TrustLevel
{
    Official,
    /// <summary>A verified community server whose client runs under Easy Anti-Cheat.</summary>
    Protected,
    Verified,
    Unverified,
}

public sealed class VerifiedServer
{
    public required string Name { get; set; }
    public required string TemplateUrl { get; set; }
    public List<string> VerifiedBy { get; set; } = [];
    public string Note { get; set; } = "";
    /// <summary>
    /// Set by MultiVRC's own list, never by a template: the server ships a signed client that
    /// runs under Easy Anti-Cheat and enforces it. Makes the server Protected instead of Verified.
    /// </summary>
    public bool AntiCheat { get; set; }
}

public sealed record Trust(TrustLevel Level, VerifiedServer? Entry);

public sealed class Verification(LauncherPaths paths, HttpClient http, string listUrl)
{
    public const string DefaultListUrl = "https://multivrc.ehko.dev/api/verified-servers";

    private List<VerifiedServer> _servers = JsonFiles.Read<List<VerifiedServer>>(CacheFile(paths)) ?? [];

    public IReadOnlyList<VerifiedServer> Servers => _servers;

    private static string CacheFile(LauncherPaths paths) => Path.Combine(paths.Root, "verified-servers.json");

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var json = Uri.TryCreate(listUrl, UriKind.Absolute, out var uri) && uri.IsFile
                ? await File.ReadAllTextAsync(uri.LocalPath, ct)
                : await http.GetStringAsync(listUrl, ct);
            _servers = JsonSerializer.Deserialize<List<VerifiedServer>>(json, JsonFiles.Options) ?? [];
            JsonFiles.Write(CacheFile(paths), _servers);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
        }
    }

    public Trust Of(Instance instance, Template? template) =>
        instance.Kind == InstanceKind.Official && (template is null || Library.IsOfficial(template)) ? new Trust(TrustLevel.Official, null) : Community(template);

    public Trust Of(Template template) =>
        Library.IsOfficial(template) ? new Trust(TrustLevel.Official, null) : Community(template);

    private Trust Community(Template? template)
    {
        var entry = template?.SourceUrl is { } url ? Find(url) : null;
        return entry is null ? new Trust(TrustLevel.Unverified, null) : Listed(entry);
    }

    /// <summary>The trust a server on the list gets: Protected when the list says it runs EAC.</summary>
    public static Trust Listed(VerifiedServer entry) =>
        new(entry.AntiCheat ? TrustLevel.Protected : TrustLevel.Verified, entry);

    public VerifiedServer? Find(string templateUrl) => _servers.FirstOrDefault(s => Same(s.TemplateUrl, templateUrl));

    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
