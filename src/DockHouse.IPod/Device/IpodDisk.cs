using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DockHouse.IPod.Device;

/// <summary>
/// Whether a drive is an iPod's disk, by the maker and product name Windows already knows. For an iPod with nothing on it yet,
/// as after a restore. Reads nothing from the disk itself and needs no special rights.
/// </summary>
public static partial class IpodDisk
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;

    /// <summary>Only removable drives are asked; anything that goes wrong means no.</summary>
    public static bool IsIpod(string root)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var full = Path.GetFullPath(root);
            if (full.Length != 3 || full[1] != ':' || new DriveInfo(full).DriveType != DriveType.Removable) return false;
            return Describe(full[0]) is { } answer && IsIpod(answer);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Reads a STORAGE_DEVICE_DESCRIPTOR: the maker is "Apple" and the product "iPod".</summary>
    public static bool IsIpod(ReadOnlySpan<byte> descriptor) =>
        Text(descriptor, 12).Equals("Apple", StringComparison.OrdinalIgnoreCase) && Text(descriptor, 16).Equals("iPod", StringComparison.OrdinalIgnoreCase);

    /// <summary>The text whose place is given at <paramref name="at"/>; "" when there is none.</summary>
    private static string Text(ReadOnlySpan<byte> descriptor, int at)
    {
        if (descriptor.Length < at + 4) return "";
        var start = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[at..]);
        if (start == 0 || start >= descriptor.Length) return "";
        var text = descriptor[(int)start..];
        var end = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? text : text[..end]).Trim();
    }

    /// <summary>What Windows knows about a drive, or null.</summary>
    public static unsafe byte[]? Describe(char driveLetter)
    {
        // Access 0: only asking about the device, never reading or writing it.
        using var handle = CreateFile($@"\\.\{driveLetter}:", 0, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) return null;
        var query = stackalloc byte[12];     // STORAGE_PROPERTY_QUERY: StorageDeviceProperty, PropertyStandardQuery
        new Span<byte>(query, 12).Clear();
        var answer = new byte[1024];
        fixed (byte* to = answer)
            return DeviceIoControl(handle, IoctlStorageQueryProperty, query, 12, to, answer.Length, out var length, 0) ? answer[..length] : null;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, int inputSize, byte* output, int outputSize, out int returned, nint overlapped);
}
