using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Wheelhouse.Playback;

/// <summary>
/// Opens a song's file with Windows' decoders. Windows refuses an Apple Lossless file whose sound description holds anything
/// after the decoder's settings, such as the bit-rate box ("btrt") ffmpeg writes in plain MP4 files. Such a file is opened again
/// through <see cref="PatchedStream"/>, which gives the description's length without the extra part. The file is only read.
/// </summary>
internal static class SongFile
{
    /// <summary>Of a version 0 sound description: size, type and the fixed fields, before the boxes inside it.</summary>
    private const int EntryHeader = 36;

    public static WaveStream Open(string path)
    {
        try
        {
            return new MediaFoundationReader(path);
        }
        catch (COMException)
        {
            if (OpenPatched(path) is { } reader) return reader;
            throw;   // another reason: the first answer counts
        }
    }

    private static WaveStream? OpenPatched(string path)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (FindExtra(file) is { } patch) return new StreamReader(new PatchedStream(file, patch.Offset, patch.Size));
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
        file?.Dispose();
        return null;
    }

    /// <summary>Where the size of an Apple Lossless description with something extra at its end is, and the size without that;
    /// null when there is none.</summary>
    internal static (long Offset, uint Size)? FindExtra(Stream file)
    {
        foreach (var moov in Boxes(file, 0, file.Length, "moov"))
            foreach (var trak in Boxes(file, moov.Start, moov.End, "trak"))
                foreach (var mdia in Boxes(file, trak.Start, trak.End, "mdia"))
                    foreach (var minf in Boxes(file, mdia.Start, mdia.End, "minf"))
                        foreach (var stbl in Boxes(file, minf.Start, minf.End, "stbl"))
                            foreach (var stsd in Boxes(file, stbl.Start, stbl.End, "stsd"))
                                foreach (var entry in Boxes(file, stsd.Start + 8, stsd.End, "alac"))   // 8: version and count
                                {
                                    var at = entry.Start - 8;
                                    foreach (var settings in Boxes(file, at + EntryHeader, entry.End, "alac"))
                                        if (settings.Start - 8 == at + EntryHeader && settings.End < entry.End) return (at, (uint)(settings.End - at));
                                }
        return null;
    }

    /// <summary>The boxes of one type directly inside a stretch of the file, by where their contents start and end. Stops at damage.</summary>
    private static IEnumerable<(long Start, long End)> Boxes(Stream file, long from, long to, string type)
    {
        var header = new byte[16];
        while (from + 8 <= to)
        {
            file.Position = from;
            if (file.ReadAtLeast(header, 8, throwOnEndOfStream: false) < 8) yield break;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header), start = from + 8;
            if (size == 1) (size, start) = (BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8)), from + 16);
            else if (size == 0) size = to - from;
            if (size < start - from || size > to - from) yield break;
            if (header.AsSpan(4, 4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(type))) yield return (start, from + size);
            from += size;
        }
    }

    /// <summary>NAudio's reader leaves the stream open; this one closes the file with it.</summary>
    private sealed class StreamReader : StreamMediaFoundationReader
    {
        private readonly Stream _file;

        public StreamReader(Stream file) : base(file) => _file = file;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _file.Dispose();
        }
    }
}

/// <summary>A file read with one big-endian number in it replaced.</summary>
internal sealed class PatchedStream(Stream file, long offset, uint value) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => file.Length;
    public override long Position { get => file.Position; set => file.Position = value; }

    public override int Read(byte[] buffer, int start, int count)
    {
        var at = file.Position;
        var read = file.Read(buffer, start, count);
        for (var i = 0; i < 4; i++)
        {
            var place = offset + i - at;
            if (place >= 0 && place < read) buffer[start + place] = (byte)(value >> (24 - 8 * i));
        }
        return read;
    }

    public override long Seek(long to, SeekOrigin origin) => file.Seek(to, origin);
    public override void Flush() { }
    public override void SetLength(long length) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) file.Dispose();
        base.Dispose(disposing);
    }
}
