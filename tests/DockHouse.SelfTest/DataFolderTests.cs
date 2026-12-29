using DockHouse.Core.Library;
using DockHouse.IPod.Device;

namespace DockHouse.SelfTest;

/// <summary>The data folder of version 0.7.0 and earlier gets its new name, whole or not at all. Temp folders only.</summary>
public static class DataFolderTests
{
    public static void Run(Check t)
    {
        var temp = Directory.CreateTempSubdirectory("dockhouse-datafolder-").FullName;
        try
        {
            var n = 0;
            string Place() => Directory.CreateDirectory(Path.Combine(temp, (++n).ToString())).FullName;
            string New(string p) => Path.Combine(p, DataFolder.Name);
            string Old(string p) => Path.Combine(p, DataFolder.OldName);
            void Fill(string folder, bool log = true, string library = """{"Version":5,"NextId":7,"Tracks":[]}""")
            {
                Directory.CreateDirectory(Path.Combine(folder, "Devices"));
                Directory.CreateDirectory(Path.Combine(folder, "iPod Backups", "2026-12-22 130312"));
                File.WriteAllText(Path.Combine(folder, "library.json"), library);
                File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
                File.WriteAllText(Path.Combine(folder, "Devices", "a.json"), "device");
                if (log) File.WriteAllText(Path.Combine(folder, "wheelhouse.log"), "log");
            }
            string All(string folder) => string.Join("|", Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(f => Path.GetRelativePath(folder, f).Replace("wheelhouse.", "dockhouse.") + "=" + (File.Exists(f) ? File.ReadAllText(f) : "")).Order(StringComparer.Ordinal));

            var p = Place();
            t.True("data folder: a new person gets the new name, nothing is made", DataFolder.Find(p, true, out _) == New(p) && !Directory.EnumerateFileSystemEntries(p).Any());

            p = Place(); Fill(Old(p));
            File.WriteAllText(Path.Combine(Old(p), "wheelhouse.old.log"), "older");
            var before = All(Old(p));
            t.True("data folder: only looking changes nothing", DataFolder.Find(p, false, out _) == Old(p) && All(Old(p)) == before && !Directory.Exists(New(p)));
            t.True("data folder: the old one is moved with everything in it", DataFolder.Find(p, true, out var problem) == New(p) && problem is null && !Directory.Exists(Old(p)) && All(New(p)) == before);
            t.True("data folder: the logs have the new name", File.Exists(Path.Combine(New(p), "dockhouse.log")) && File.Exists(Path.Combine(New(p), "dockhouse.old.log"))
                && !Directory.EnumerateFiles(New(p), "*wheelhouse*").Any());
            t.True("data folder: the next start finds it", DataFolder.Find(p, true, out _) == New(p) && All(New(p)) == before);

            p = Place(); Fill(Old(p)); Directory.CreateDirectory(New(p));
            t.True("data folder: an empty new one is no obstacle", DataFolder.Find(p, true, out _) == New(p) && File.Exists(Path.Combine(New(p), "library.json")));

            p = Place(); Fill(Old(p)); Fill(New(p), library: """{"Version":5,"NextId":99,"Tracks":[]}""");
            var (a, b) = (All(Old(p)), All(New(p)));
            t.True("data folder: with a library in both, the new one is used and neither is changed", DataFolder.Find(p, true, out _) == New(p) && All(Old(p)) == a && All(New(p)) == b);

            p = Place(); Fill(Old(p)); Directory.CreateDirectory(New(p)); File.WriteAllText(Path.Combine(New(p), "stray.txt"), "x");
            t.True("data folder: a new one with something else in it: the library stays in use where it is", DataFolder.Find(p, true, out problem, tries: 2) == Old(p) && problem is not null
                && File.Exists(Path.Combine(New(p), "stray.txt")) && File.Exists(Path.Combine(Old(p), "library.json")));

            p = Place(); Fill(Old(p)); before = All(Old(p));
            using (new FileStream(Path.Combine(Old(p), "library.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                t.True("data folder: a file in use: the old one is used, whole", DataFolder.Find(p, true, out problem, tries: 2) == Old(p) && problem is not null && !Directory.Exists(New(p)));
            t.True("data folder: and it is moved at the next start", All(Old(p)) == before && DataFolder.Find(p, true, out problem) == New(p) && problem is null && All(New(p)) == before);

            p = Place(); Fill(Old(p), log: false, library: """{"songs":[]}""");
            t.True("data folder: another app's folder of the old name is left alone", DataFolder.Find(p, true, out _) == New(p) && Directory.Exists(Old(p)) && !Directory.Exists(New(p)));

            p = Place(); Fill(Old(p), log: false);
            t.True("data folder: ours without its log is known by the library", DataFolder.Find(p, true, out _) == New(p) && !Directory.Exists(Old(p)));

            BackupLabel(t, Place());
            Unfinished(t, Place());
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void BackupLabel(Check t, string root)
    {
        var backup = Path.Combine(root, "2026-12-22 130312");
        Directory.CreateDirectory(Path.Combine(backup, "iPod_Control", "iTunes"));
        File.WriteAllText(Path.Combine(backup, IpodBackupStore.OldLabelFile), """{"Version":1,"Owner":"abc","Songs":3,"PodcastEpisodes":0,"Kept":true}""");
        var store = new IpodBackupStore(root);
        t.True("backup label: an older one is read and gets the new name", store.List() is [{ Label: { Owner: "abc", Songs: 3, Kept: true } }]
            && File.Exists(Path.Combine(backup, IpodBackupStore.LabelFile)) && !File.Exists(Path.Combine(backup, IpodBackupStore.OldLabelFile)));
        store.Delete(backup);
        t.True("backup label: such a backup can still be deleted", !Directory.Exists(backup));
    }

    /// <summary>A save that 0.7.0 left half done on the iPod is still undone.</summary>
    private static void Unfinished(Check t, string root)
    {
        File.WriteAllText(Path.Combine(root, "one"), "old 1");
        File.WriteAllText(Path.Combine(root, "two"), "old 2");
        var save = new IpodTransaction(root) { SimulateCrash = true, BeforePublishStep = step => { if (step == 1) throw new IOException("power cut"); } };
        save.Writes.Add(new IpodWrite("one", Data: "new 1"u8.ToArray()));
        save.Writes.Add(new IpodWrite("two", Data: "new 2"u8.ToArray()));
        var stopped = false;
        try { save.Execute(); }
        catch (IOException) { stopped = true; }
        t.True("unfinished save: stopped half way", stopped);
        Directory.Move(Path.Combine(root, IpodTransaction.RecoveryFolder), Path.Combine(root, IpodTransaction.OldRecoveryFolder));
        t.True("unfinished save: an older version's is noticed", File.ReadAllText(Path.Combine(root, "one")) == "new 1" && IpodTransaction.IsUnfinished(root));
        t.True("unfinished save: and undone, with nothing left behind", IpodTransaction.Recover(root) && File.ReadAllText(Path.Combine(root, "one")) == "old 1"
            && File.ReadAllText(Path.Combine(root, "two")) == "old 2" && !IpodTransaction.IsUnfinished(root) && !Directory.Exists(Path.Combine(root, IpodTransaction.OldRecoveryFolder)));
    }
}
