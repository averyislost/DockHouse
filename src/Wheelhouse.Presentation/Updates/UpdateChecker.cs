using System.Text.Json;
using System.Text.RegularExpressions;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Updates;

/// <summary>A newer version: its release page, and the installer (or the page again when the release has none).</summary>
public sealed record AppUpdate(Version Version, string Page, string Download);

public enum UpdateAnswer { UpToDate, Newer, Unreachable }

public sealed record UpdateResult(UpdateAnswer Answer, AppUpdate? Update = null);

public interface IUpdateChecker
{
    Task<UpdateResult> CheckAsync(CancellationToken ct);
}

/// <summary>The rules of the update message, without the network.</summary>
public static partial class UpdateRules
{
    public static readonly TimeSpan Every = TimeSpan.FromDays(7);

    /// <summary>A week since GitHub last answered (or the PC's clock was set back), and not turned off.</summary>
    public static bool IsDue(AppSettings settings, DateTimeOffset now) =>
        settings.CheckForUpdates && (settings.LastUpdateCheck is not { } last || last > now || now - last >= Every);

    /// <summary>"v0.8.0" → 0.8.0; anything else = null.</summary>
    public static Version? ReadVersion(string? tag) =>
        tag is not null && Tag().Match(tag) is { Success: true } m
            ? new Version(int.Parse(m.Groups[1].ValueSpan), int.Parse(m.Groups[2].ValueSpan), int.Parse(m.Groups[3].ValueSpan))
            : null;

    /// <summary>The address if it is inside Wheelhouse's own project on GitHub, else null: nothing else is ever opened.</summary>
    public static string? OurAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
        && uri.AbsoluteUri.StartsWith(LookupOptions.ProjectPage + "/", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsoluteUri
            : null;

    public static string ReleasePage(Version version) => $"{LookupOptions.ProjectPage}/releases/tag/v{version}";

    [GeneratedRegex(@"\Av(\d{1,5})\.(\d{1,5})\.(\d{1,5})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();
}

/// <summary>Asks GitHub for Wheelhouse's latest release. Sends the app's version and project page, nothing about the person.</summary>
public sealed class UpdateChecker : IUpdateChecker, IDisposable
{
    private const string Latest = "https://api.github.com/repos/averyislost/Wheelhouse/releases/latest";
    private readonly LookupHttp _http;
    private readonly Version _current;
    private HttpMessageHandler? _owned;

    public UpdateChecker(HttpMessageHandler handler, Version current, LookupOptions? options = null)
    {
        _http = new LookupHttp(handler, options);
        _current = current;
    }

    /// <summary>This version of Wheelhouse, as three numbers.</summary>
    public static Version Current => Version.Parse(LookupOptions.AppVersion);

    /// <summary>The real one, with a connection of its own.</summary>
    public static UpdateChecker Online()
    {
        var handler = CdImportServices.NewHandler();
        return new UpdateChecker(handler, Current) { _owned = handler };
    }

    public async Task<UpdateResult> CheckAsync(CancellationToken ct)
    {
        var response = await _http.GetAsync(Latest, "application/vnd.github+json", ct).ConfigureAwait(false);
        if (response.NotFound) return new UpdateResult(UpdateAnswer.UpToDate);   // nothing released yet
        if (!response.Ok) return new UpdateResult(UpdateAnswer.Unreachable);
        try
        {
            using var json = JsonDocument.Parse(response.Body!);
            var release = json.RootElement;
            var version = UpdateRules.ReadVersion(release.GetProperty("tag_name").GetString());
            if (version is null || version <= _current) return new UpdateResult(UpdateAnswer.UpToDate);
            var page = UpdateRules.OurAddress(Text(release, "html_url")) ?? UpdateRules.ReleasePage(version);
            string? installer = null;
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var asset in assets.EnumerateArray())
                    if (Text(asset, "name") == $"Wheelhouse-Setup-{version}.exe") installer = UpdateRules.OurAddress(Text(asset, "browser_download_url"));
            return new UpdateResult(UpdateAnswer.Newer, new AppUpdate(version, page, installer ?? page));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return new UpdateResult(UpdateAnswer.Unreachable);   // not GitHub's usual answer (a sign-in page of a hotel's Wi-Fi, say)
        }
    }

    private static string? Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void Dispose()
    {
        _http.Dispose();
        _owned?.Dispose();
    }
}
