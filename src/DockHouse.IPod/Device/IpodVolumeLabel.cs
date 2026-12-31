using System.Globalization;
using System.Text;

namespace DockHouse.IPod.Device;

/// <summary>The name Windows shows for the iPod's drive. It is apart from the iPod's own name, which is in its song list.</summary>
public static class IpodVolumeLabel
{
    /// <summary>FAT32 has room for no more.</summary>
    public const int MaxLength = 11;

    /// <summary>The iPod's name as a drive name: plain letters, without the characters FAT32 refuses, cut to 11. Null = nothing is left.</summary>
    public static string? For(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;   // é → e
            if (c is '\u2019' or '\u2018') text.Append('\'');
            else if (c is >= ' ' and <= '~' && !"*?/\\|.,;:+=<>[]\"".Contains(c)) text.Append(c);
        }
        var label = string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (label.Length > MaxLength) label = label[..MaxLength].TrimEnd();
        return label.Length == 0 ? null : label;
    }

    /// <summary>Names the drive. Only a whole drive ("E:\"): for a folder Windows would rename the drive it is on.</summary>
    public static void Set(string root, string label)
    {
        if (!OperatingSystem.IsWindows() || !IsWholeDrive(root)) return;
        var drive = new DriveInfo(root);
        if (drive.VolumeLabel != label) drive.VolumeLabel = label;
    }

    public static bool IsWholeDrive(string root) => root.Length is 2 or 3 && char.IsAsciiLetter(root[0]) && root[1] == ':' && (root.Length == 2 || root[2] is '\\' or '/');
}
