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
        await Bar(t);
        await LeavesByItself(t);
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

    private sealed class FakeChecker : IUpdateChecker
    {
        public int Asked;
        public UpdateResult Answer = new(UpdateAnswer.UpToDate);
        public Task<UpdateResult> CheckAsync(CancellationToken ct) { Asked++; return Task.FromResult(Answer); }
    }

    private static UpdateResult Found(string v) =>
        new(UpdateAnswer.Newer, new AppUpdate(Version.Parse(v), $"{Repo}releases/tag/v{v}", $"{Repo}releases/download/v{v}/Wheelhouse-Setup-{v}.exe"));

    private static async Task Bar(Check t)
    {
        var settings = new AppSettings();
        var checker = new FakeChecker { Answer = Found("0.8.0") };
        var ui = new FakeUi();
        var (saves, busy, now) = (0, false, Now);
        UpdateBarViewModel New(string have = "0.7.0") =>
            new(checker, settings, () => saves++, () => busy, ui, Version.Parse(have), () => now) { StartDelay = TimeSpan.Zero };

        var bar = New();
        t.True("nothing shows before a check", !bar.IsShown);
        await bar.StartAsync();
        t.True("found: shown", bar.IsShown);
        t.Equal("found: the words", "Wheelhouse 0.8.0 is available | You have Wheelhouse 0.7.0.", bar.Text + " | " + bar.Details);
        t.True("found: noted and saved", settings.LastUpdateCheck == now && settings.FoundVersion == "0.8.0" && saves > 0);
        bar.WhatsNewCommand.Execute(null);
        bar.DownloadCommand.Execute(null);
        t.Equal("the buttons open the page and the installer", $"{Repo}releases/tag/v0.8.0 {Repo}releases/download/v0.8.0/Wheelhouse-Setup-0.8.0.exe", string.Join(" ", ui.Pages));

        busy = true; bar.Refresh();
        t.True("hidden during a sync or CD import", !bar.IsShown);
        busy = false; bar.Refresh();
        t.True("back afterwards", bar.IsShown);
        bar.CloseCommand.Execute(null);
        t.True("×: gone", !bar.IsShown);

        now += TimeSpan.FromDays(1);
        bar = New();
        await bar.StartAsync();
        t.True("next start, same week: shown again", bar.IsShown);
        t.Equal("… without asking GitHub", 1, checker.Asked);
        bar.SkipCommand.Execute(null);
        t.True("skipped: gone, saved", !bar.IsShown && settings.SkippedVersion == "0.8.0");

        now += TimeSpan.FromDays(7);
        bar = New();
        await bar.StartAsync();
        t.True("a week later it asks again, and the skipped one stays away", checker.Asked == 2 && !bar.IsShown);
        await bar.CheckNowAsync();
        t.True("Check for Updates… shows a skipped one", bar.IsShown);
        t.Equal("… without a message box", 0, ui.Errors.Count);
        checker.Answer = Found("0.8.1");
        now += TimeSpan.FromDays(7);
        bar = New();
        await bar.StartAsync();
        t.True("newer than the skipped one: shown", bar.IsShown && bar.Text.Contains("0.8.1"));

        bar = New("0.8.1");
        await bar.StartAsync();
        t.True("after updating: nothing to say", !bar.IsShown);

        checker.Answer = new(UpdateAnswer.UpToDate);
        await bar.CheckNowAsync();
        t.Equal("Check for Updates…, up to date: says so", 1, ui.Errors.Count);
        t.True("… and forgets the one found earlier", settings.FoundVersion is null);
        checker.Answer = new(UpdateAnswer.Unreachable);
        var last = settings.LastUpdateCheck;
        await bar.CheckNowAsync();
        t.True("Check for Updates…, offline: says so, not noted as a check", ui.Errors.Count == 2 && settings.LastUpdateCheck == last);

        now += TimeSpan.FromDays(8);
        bar = New("0.8.1");
        await bar.StartAsync();
        t.True("offline at a start: silent, tried again next time", ui.Errors.Count == 2 && UpdateRules.IsDue(settings, now));

        checker.Answer = Found("0.9.0");
        var asked = checker.Asked;
        bar.ToggleWeeklyCommand.Execute(null);
        t.True("switched off: saved", !settings.CheckForUpdates && !bar.ChecksWeekly);
        bar = New("0.8.1");
        await bar.StartAsync();
        t.True("switched off: no request, no bar", checker.Asked == asked && !bar.IsShown);

        busy = true;
        await bar.CheckNowAsync();
        t.True("asked for by hand: shown even during a sync", bar.IsShown);

        settings.CheckForUpdates = true; settings.LastUpdateCheck = now; settings.SkippedVersion = null; busy = false;
        settings.FoundVersion = "0.9.0"; settings.FoundDownload = "https://evil.example/x.exe";
        ui.Pages.Clear();
        bar = New("0.8.1");
        await bar.StartAsync();
        bar.DownloadCommand.Execute(null);
        t.Equal("a changed address in settings.json isn't opened", Repo + "releases/tag/v0.9.0", string.Join(" ", ui.Pages));
    }

    private static async Task LeavesByItself(Check t)
    {
        var waits = new List<(TimeSpan Time, TaskCompletionSource Over, CancellationToken Ct)>();
        Task Wait(TimeSpan time, CancellationToken ct)
        {
            var over = new TaskCompletionSource();
            ct.Register(() => over.TrySetCanceled());
            waits.Add((time, over, ct));
            return over.Task;
        }
        int Running() => waits.Count(w => !w.Ct.IsCancellationRequested && !w.Over.Task.IsCompleted);
        var settings = new AppSettings();
        var checker = new FakeChecker { Answer = Found("0.8.0") };
        var busy = false;
        UpdateBarViewModel New() => new(checker, settings, () => { }, () => busy, new FakeUi(), new Version(0, 7, 0), () => Now) { StartDelay = TimeSpan.Zero, Wait = Wait };

        var bar = New();
        await bar.StartAsync();
        t.True("the note stays 30 seconds", bar.IsShown && waits is [{ Time.TotalSeconds: 30 }]);
        bar.IsPointedAt = true;
        t.True("the mouse is on it: no time runs", bar.IsShown && Running() == 0);
        bar.IsPointedAt = false;
        t.Equal("the mouse left: 30 seconds from the beginning", 1, Running());
        busy = true; bar.Refresh();
        t.True("hidden by a sync: no time runs", !bar.IsShown && Running() == 0);
        busy = false; bar.Refresh();
        t.True("shown again: 30 seconds", bar.IsShown && Running() == 1);
        waits[^1].Over.SetResult();
        t.True("time over: gone by itself", !bar.IsShown && Running() == 0);
        t.True("… but not skipped", settings.SkippedVersion is null);

        bar = New();
        await bar.StartAsync();
        t.True("back at the next start", bar.IsShown && checker.Asked == 1);
        await bar.CheckNowAsync();
        t.True("asked by hand while it shows: one time runs, from the beginning", bar.IsShown && Running() == 1);
        bar.IsPointedAt = true;
        bar.CloseCommand.Execute(null);
        await bar.CheckNowAsync();
        t.True("× with the mouse on it, then asked again: leaves by itself too", bar.IsShown && Running() == 1);
        bar.Stop();
        t.Equal("Wheelhouse closes: nothing left running", 0, Running());
    }
}
