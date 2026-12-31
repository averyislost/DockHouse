using System.Text.RegularExpressions;
using DockHouse.IPod.ITunesDb;

namespace DockHouse.IPod.Device;

/// <summary>
/// A disk-mode iPod found on a drive (e.g. "E:\"). Everything here only reads from the iPod,
/// except <see cref="IpodBackup"/>, which copies files *off* it.
/// </summary>
public sealed partial class IpodDevice
{
    public string Root { get; }
    public string ControlDir => Path.Combine(Root, "iPod_Control");
    /// <summary>Its song list: iTunesDB, or iTunesCDB on the newest nanos.</summary>
    public string DatabasePath => IpodSongList.PathOn(Root);
    public string? VolumeLabel { get; }

    private IpodDevice(string root, string? label) { Root = root; VolumeLabel = label; }

    /// <summary>Every ready drive that is an iPod, also one without a song list yet (see <see cref="Find"/>). CD drives are left alone.</summary>
    public static IReadOnlyList<IpodDevice> FindAll()
    {
        var found = new List<IpodDevice>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // The type first: it comes from Windows alone, while IsReady and the label go to the disc.
                if (!MayBeIpod(drive.DriveType) || !drive.IsReady) continue;
                if (Find(drive.RootDirectory.FullName, drive.VolumeLabel) is { } d) found.Add(d);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return found;
    }

    /// <summary>Whether a drive of this type is looked at for an iPod. CD drives never are: asking one whether it is
    /// ready wakes it, and would get in the way of a CD that is being imported.</summary>
    public static bool MayBeIpod(DriveType type) => type != DriveType.CDRom;

    /// <summary>
    /// The iPod on a drive: by its song list, else by its iPod_Control folder, else by what Windows says the disk is. A restored iPod
    /// has no song list until a program makes one, and must still be shown (a tester's 4th generation, Dec 31 2026).
    /// </summary>
    /// <param name="isIpodDisk">Tests pass a fake; null = <see cref="IpodDisk.IsIpod(string)"/>.</param>
    public static IpodDevice? Find(string root, string? label = null, Func<string, bool>? isIpodDisk = null) =>
        TryOpen(root, label) ?? (Directory.Exists(Path.Combine(root, "iPod_Control")) || (isIpodDisk ?? IpodDisk.IsIpod)(root) ? new IpodDevice(root, label) : null);

    /// <summary>Open a folder laid out like an iPod, with a song list (a real drive root, or a backup copy).</summary>
    public static IpodDevice? TryOpen(string root, string? label = null) =>
        File.Exists(IpodSongList.PathOn(root)) ? new IpodDevice(root, label) : null;

    public ITunesDatabase ReadDatabase() => ITunesDbReader.ReadFile(DatabasePath);

    /// <summary>
    /// Which iPod model this is. Read-only: the iPod's own description (asked over SCSI INQUIRY, only for a removable
    /// drive root, see <see cref="IpodDescriptionReader"/>), SysInfo, SysInfoExtended and the USB product id Windows
    /// reports. The GUID picks this iPod's USB device when several are plugged in and keys the in-memory cache of the
    /// description; it is never shown or stored.
    /// </summary>
    /// <param name="description">Tests pass a fake; null = <see cref="IpodDescriptionReader.Shared"/>.</param>
    public Models.IpodModelResult IdentifyModel(IIpodDescriptionSource? description = null)
    {
        var usbIds = PresentUsbIds();
        IpodGuid? guid;
        try { guid = ResolveFirewireGuid(AppleUsbSerials()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { guid = null; }
        var guidHex = guid?.Check == GuidCheck.Mismatch ? null : guid?.Hex;
        var pid = UsbProductId(usbIds, guidHex);
        var answer = description is null ? IpodDescriptionReader.Shared.Read(Root, guidHex) : description.Read(Root);
        return Models.IpodIdentifier.Identify(Models.IpodEvidence.Read(Root, pid).WithDescription(answer));
    }

    /// <summary>
    /// The FireWire GUID from iPod_Control\Device\SysInfo ("FirewireGuid: 0x…") or SysInfoExtended
    /// (&lt;key&gt;FireWireGUID&lt;/key&gt;&lt;string&gt;…&lt;/string&gt;). Null when neither has it
    /// (then it comes from the USB serial number: see <see cref="ResolveFirewireGuid"/>).
    /// </summary>
    public string? ReadFirewireGuid()
    {
        var deviceDir = Path.Combine(ControlDir, "Device");
        return FirewireGuidFromSysInfo(ReadIfExists(Path.Combine(deviceDir, "SysInfo")))
               ?? FirewireGuidFromSysInfoExtended(ReadIfExists(Path.Combine(deviceDir, "SysInfoExtended")));
    }

    public static string? FirewireGuidFromSysInfo(string? text)
    {
        if (text is null) return null;
        var m = SysInfoGuid().Match(text);
        return m.Success ? Normalize(m.Groups[1].Value) : null;
    }

    public static string? FirewireGuidFromSysInfoExtended(string? xml)
    {
        if (xml is null) return null;
        var m = ExtendedGuid().Match(xml);
        return m.Success ? Normalize(m.Groups[1].Value) : null;
    }


    public static string LocationToPath(string root, string ipodLocation) =>
        Path.Combine(root, ipodLocation.TrimStart(':').Replace(':', Path.DirectorySeparatorChar));

    private static string? Normalize(string hex)
    {
        hex = hex.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        hex = hex.ToUpperInvariant();
        return hex.Length == 16 && hex.All(Uri.IsHexDigit) && hex.Any(ch => ch != '0') ? hex : null;
    }

    private static string? ReadIfExists(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
    }

    [GeneratedRegex(@"FirewireGuid:\s*(0x[0-9A-Fa-f]+|[0-9A-Fa-f]{16})", RegexOptions.IgnoreCase)]
    private static partial Regex SysInfoGuid();

    [GeneratedRegex(@"<key>\s*FireWireGUID\s*</key>\s*<string>\s*([0-9A-Fa-fx]+)\s*</string>", RegexOptions.IgnoreCase)]
    private static partial Regex ExtendedGuid();
}
