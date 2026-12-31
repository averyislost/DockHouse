namespace DockHouse.IPod.Device;

/// <summary>
/// Copies the iPod's database folders (iPod_Control\iTunes, \Artwork, \Device) to the computer.
/// Only reads from the iPod. Required before any write to an iPod (project rule).
/// </summary>
public static class IpodBackup
{
    public static readonly string[] Folders = ["iTunes", "Artwork", "Device"];

    /// <summary>The app sets this at its start to the folder inside its data folder.</summary>
    public static string DefaultBackupRoot { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DockHouse", "iPod Backups");

    /// <summary>
    /// Copy the database folders into <c>backupRoot\yyyy-MM-dd HHmmss\iPod_Control\…</c> and return that folder.
    /// The result is laid out like an iPod, so <see cref="IpodDevice.TryOpen"/> can read it.
    /// </summary>
    /// <param name="copyFile">Test hook: copies one file (from, to).</param>
    /// <param name="readFile">Test hook: reads one of the iPod's files to its end.</param>
    public static string Create(IpodDevice device, string? backupRoot = null, DateTime? now = null,
        Action<string, string>? copyFile = null, Action<string>? readFile = null)
    {
        backupRoot ??= DefaultBackupRoot;
        var stamp = Path.Combine(backupRoot, (now ?? DateTime.Now).ToString("yyyy-MM-dd HHmmss"));
        var target = stamp;
        for (var n = 2; Directory.Exists(target); n++) target = $"{stamp} ({n})";   // two backups in the same second
        var partial = target + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);

        try
        {
            foreach (var folder in Folders)
            {
                var from = Path.Combine(device.ControlDir, folder);
                if (Directory.Exists(from)) CopyDir(from, Path.Combine(partial, "iPod_Control", folder), Copy);
            }
            // Only a complete copy gets the final name, so a half-finished backup is never mistaken for a good one.
            Directory.Move(partial, target);
        }
        catch
        {
            try { if (Directory.Exists(partial)) Directory.Delete(partial, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the first problem is the one to tell
            throw;
        }
        return target;

        void Copy(string from, string to)
        {
            try { (copyFile ?? ((a, b) => File.Copy(a, b, overwrite: false)))(from, to); }
            catch (IOException e) when (IsDiskError(e))
            {
                // Windows names the copy on the PC even when it was the iPod's file it couldn't read, so that is tried alone.
                try { (readFile ?? ReadToEnd)(from); }
                catch (IOException onIpod) when (IsDiskError(onIpod))
                {
                    throw new IOException($"Windows can't read a file on your iPod ({Path.Combine("iPod_Control", Path.GetRelativePath(device.ControlDir, from))}), "
                        + "so there seems to be an error on your iPod's disk. Nothing was changed. Eject the iPod, plug it in again and try once more. "
                        + "If this comes back, let Windows check the disk: in File Explorer, right-click the iPod's drive, then Properties > Tools > Check.", onIpod);
                }
                throw;
            }
        }
    }

    /// <summary>The disk or its file table is damaged: ERROR_CRC, ERROR_SECTOR_NOT_FOUND, ERROR_IO_DEVICE, ERROR_FILE_CORRUPT, ERROR_DISK_CORRUPT.</summary>
    internal static bool IsDiskError(IOException e) => (e.HResult & 0xFFFF) is 23 or 27 or 1117 or 1392 or 1393;

    private static void ReadToEnd(string file)
    {
        using var stream = File.OpenRead(file);
        stream.CopyTo(Stream.Null);
    }

    private static void CopyDir(string from, string to, Action<string, string> copy)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(from)) CopyDir(dir, Path.Combine(to, Path.GetFileName(dir)), copy);
    }
}
