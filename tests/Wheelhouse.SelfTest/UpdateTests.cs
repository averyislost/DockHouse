using System.Net;
using Wheelhouse.Presentation.Cd;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.Updates;

namespace Wheelhouse.SelfTest;

/// <summary>The weekly update message: when it asks, how it reads GitHub's answer, what the bar shows. Fake network and clock.</summary>
public static class UpdateTests
{
    private const string Repo = "https://github.com/averyislost/Wheelhouse/";
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 12, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync(Check t)
    {
        Console.WriteLine("updates:");
        Due(t);
        Tags(t);
        await Answers(t);
    }

    internal static string Release(string tag, string? asset = null, string? page = null) =>
        $$"""{ "tag_name": "{{tag}}", "html_url": "{{page ?? Repo + "releases/tag/" + tag}}", "assets": [ { "name": "SHA256SUMS.txt", "browser_download_url": "{{Repo}}releases/download/{{tag}}/SHA256SUMS.txt" }, { "name": "Wheelhouse-Setup-{{tag.TrimStart('v')}}.exe", "browser_download_url": "{{asset ?? $"{Repo}releases/download/{tag}/Wheelhouse-Setup-{tag.TrimStart('v')}.exe"}}" } ] }""";

    private static void Due(Check t)
    {
        bool At(TimeSpan ago, bool on = true) => UpdateRules.IsDue(new AppSettings { CheckForUpdates = on, LastUpdateCheck = Now - ago }, Now);
        t.True("never checked: due", UpdateRules.IsDue(new AppSettings(), Now));
        t.True("6 days 23 hours: not due", !At(TimeSpan.FromHours(167)));
        t.True("7 days: due", At(TimeSpan.FromDays(7)));
        t.True("turned off: never due", !At(TimeSpan.FromDays(30), on: false));
        t.True("clock set back (last check in the future): due", At(TimeSpan.FromDays(-3)));
    }

    private static void Tags(Check t)
    {
        t.Equal("tag v0.8.0", new Version(0, 8, 0), UpdateRules.ReadVersion("v0.8.0"));
        t.True("0.10.0 is newer than 0.9.0", UpdateRules.ReadVersion("v0.10.0") > UpdateRules.ReadVersion("v0.9.0"));
        foreach (var bad in new[] { null, "", "0.8", "v0.8", "v0.8.0-beta", "latest", "v0.8.0.1", "v999999.0.0" })
            t.True($"tag {bad ?? "null"}: not a version", UpdateRules.ReadVersion(bad) is null);
        t.True("our own page is accepted", UpdateRules.OurAddress(Repo + "releases/tag/v0.8.0") is not null);
        foreach (var bad in new[] { null, "", "http://github.com/averyislost/Wheelhouse/x", "https://github.com/someone/Wheelhouse/x", "https://evil.example/averyislost/Wheelhouse/",
                                    "https://github.com/averyislost/Wheelhouse/../../someone/x", "https://github.com@evil.example/averyislost/Wheelhouse/", "file:///C:/x.exe" })
            t.True($"address refused: {bad ?? "null"}", UpdateRules.OurAddress(bad) is null);
    }

    private static async Task Answers(Check t)
    {
        async Task<(UpdateResult Result, CdLookupTests.FakeHttp Http)> Ask(Func<HttpResponseMessage> answer, string have = "0.7.0")
        {
            var http = new CdLookupTests.FakeHttp { Respond = (_, _) => Task.FromResult(answer()) };
            using var checker = new UpdateChecker(http, Version.Parse(have), new LookupOptions { Version = have, Delay = (_, _) => Task.CompletedTask });
            return (await checker.CheckAsync(default), http);
        }
        HttpResponseMessage Json(string s) => CdLookupTests.FakeHttp.Json(s);

        var (newer, sent) = await Ask(() => Json(Release("v0.8.0")));
        t.Equal("newer: said so", UpdateAnswer.Newer, newer.Answer);
        t.Equal("newer: the version", new Version(0, 8, 0), newer.Update?.Version);
        t.Equal("newer: What's New", Repo + "releases/tag/v0.8.0", newer.Update?.Page);
        t.Equal("newer: Download is the installer", Repo + "releases/download/v0.8.0/Wheelhouse-Setup-0.8.0.exe", newer.Update?.Download);
        t.Equal("one request, to the latest release", "https://api.github.com/repos/averyislost/Wheelhouse/releases/latest", string.Join(" ", sent.Requests.Select(r => r.Url)));
        t.Equal("only the version and project page are sent", $"Wheelhouse/0.7.0 ({LookupOptions.ProjectPage})", sent.Requests[0].UserAgent);
        t.True("no cookies", !sent.Requests[0].HasCookie);

        t.Equal("same version: up to date", UpdateAnswer.UpToDate, (await Ask(() => Json(Release("v0.7.0")))).Result.Answer);
        t.Equal("older release: up to date", UpdateAnswer.UpToDate, (await Ask(() => Json(Release("v0.6.0")))).Result.Answer);
        t.Equal("no release yet (404): up to date", UpdateAnswer.UpToDate, (await Ask(() => new HttpResponseMessage(HttpStatusCode.NotFound))).Result.Answer);
        t.Equal("a tag that isn't a version: up to date", UpdateAnswer.UpToDate, (await Ask(() => Json(Release("nightly")))).Result.Answer);
        t.Equal("offline", UpdateAnswer.Unreachable, (await Ask(() => throw new HttpRequestException("offline"))).Result.Answer);
        t.Equal("GitHub refuses (403)", UpdateAnswer.Unreachable, (await Ask(() => new HttpResponseMessage(HttpStatusCode.Forbidden))).Result.Answer);
        foreach (var broken in new[] { "", "{", "[]", "null", """{ "tag_name": 5 }""" })
            t.Equal($"broken answer {broken}", UpdateAnswer.Unreachable, (await Ask(() => Json(broken))).Result.Answer);

        var elsewhere = (await Ask(() => Json(Release("v0.8.0", asset: "https://evil.example/x.exe", page: "https://evil.example/")))).Result;
        t.Equal("addresses elsewhere: our own release page instead", $"{Repo}releases/tag/v0.8.0 {Repo}releases/tag/v0.8.0", $"{elsewhere.Update?.Page} {elsewhere.Update?.Download}");
        var bare = (await Ask(() => Json("""{ "tag_name": "v0.8.0" }"""))).Result;
        t.Equal("no installer in it: Download opens the release page", Repo + "releases/tag/v0.8.0", bare.Update?.Download);
    }
}
