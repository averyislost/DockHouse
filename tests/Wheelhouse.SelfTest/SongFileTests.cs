using NAudio.Wave;
using Wheelhouse.Playback;

namespace Wheelhouse.SelfTest;

/// <summary>Apple Lossless files Windows refuses to open. Fixtures/Playback: the same one-second tone made with ffmpeg as a plain MP4
/// (with the extra "btrt" box) and as an iPod file (without).</summary>
public static class SongFileTests
{
    public static void Run(Check t)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Playback");
        var (extra, plain) = (Path.Combine(folder, "alac-extra.m4a"), Path.Combine(folder, "alac-plain.m4a"));
        var before = File.ReadAllBytes(extra);

        using (var file = File.OpenRead(extra)) t.True("song file: the extra part is found", SongFile.FindExtra(file) is { Size: 72 });
        using (var file = File.OpenRead(plain)) t.True("song file: nothing to skip in an ordinary one", SongFile.FindExtra(file) is null);
        using (var cut = new MemoryStream(before, 0, before.Length - 200)) t.True("song file: a cut-off file is no crash", SongFile.FindExtra(cut) is null);
        using (var none = new MemoryStream(new byte[64])) t.True("song file: nor is something else", SongFile.FindExtra(none) is null);

        using (var file = File.OpenRead(extra))
        {
            var (offset, size) = SongFile.FindExtra(file)!.Value;
            var want = (byte[])before.Clone();
            want[offset + 3] = (byte)size;
            using var patched = new PatchedStream(file, offset, size);
            foreach (var step in new[] { 1, 3, 4096 })
            {
                patched.Position = 0;
                var got = new List<byte>();
                var part = new byte[step];
                for (int n; (n = patched.Read(part, 0, step)) > 0;) got.AddRange(part.AsSpan(0, n));
                t.True($"song file: only the size changes, read {step} at a time", got.SequenceEqual(want));
            }
        }

        if (!OperatingSystem.IsWindows()) return;
        var (a, b) = (Samples(extra, 0), Samples(plain, 0));
        t.True("song file: it plays, exactly as the ordinary one", a.Length > 44100 * 4 * 9 / 10 && a.Any(x => x != 0) && a.AsSpan().SequenceEqual(b));
        t.True("song file: also from the middle", Samples(extra, 0.5) is { Length: > 0 } c && c.AsSpan().SequenceEqual(Samples(plain, 0.5)));
        t.True("song file: the file itself is unchanged and let go", File.ReadAllBytes(extra).AsSpan().SequenceEqual(before) && CanOpenAlone(extra));
        var bad = Path.GetTempFileName();
        try
        {
            File.WriteAllText(bad, "not music");
            var refused = false;
            try { SongFile.Open(bad).Dispose(); } catch (System.Runtime.InteropServices.COMException) { refused = true; }
            t.True("song file: a file that isn't music is still refused", refused && CanOpenAlone(bad));
        }
        finally { File.Delete(bad); }
    }

    private static bool CanOpenAlone(string path)
    {
        try { using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return true; }
        catch (IOException) { return false; }
    }

    private static byte[] Samples(string path, double fromSeconds)
    {
        using WaveStream reader = SongFile.Open(path);
        if (fromSeconds > 0) reader.CurrentTime = TimeSpan.FromSeconds(fromSeconds);
        using var all = new MemoryStream();
        var part = new byte[8192];
        for (int n; (n = reader.Read(part, 0, part.Length)) > 0;) all.Write(part, 0, n);
        return all.ToArray();
    }
}
