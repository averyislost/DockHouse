using System.Buffers.Binary;
using System.Text;

namespace DockHouse.IPod.Nano;

/// <summary>
/// Changes one of Apple's binary property lists without losing anything in it: every value is kept, known or not. What it writes is laid out as
/// Python's plistlib does it, which iOpenPod uses, so the bytes are the same.
/// </summary>
internal static class BinaryPlist
{
    /// <summary>A dictionary with its keys in the file's order.</summary>
    public sealed class Dict : List<KeyValuePair<string, object>>;
    /// <summary>A value DockHouse doesn't change (a date, fraction, data, yes/no…): its bytes, with the byte that says what it is.</summary>
    public sealed record Raw(byte[] Bytes);

    private const int MaxDepth = 32, MaxObjects = 1_000_000;

    /// <summary>The dictionary at the top. Throws <see cref="InvalidDataException"/> when it can't be read, or names something twice.</summary>
    public static Dict Read(byte[] data)
    {
        try { return new Reader(data).Top() as Dict ?? throw new InvalidDataException(); }
        catch (Exception e) when (e is ArgumentException or OverflowException or IndexOutOfRangeException) { throw new InvalidDataException("", e); }
    }

    private sealed class Reader(byte[] data)
    {
        private int _offsetSize, _refSize, _read;
        private long _count, _table;

        public object Top()
        {
            if (data.Length < 40 || !data.AsSpan().StartsWith("bplist00"u8)) throw new InvalidDataException();
            (_offsetSize, _refSize) = (data[^26], data[^25]);
            _count = Number(data.Length - 24, 8);
            _table = Number(data.Length - 8, 8);
            if (_offsetSize is < 1 or > 8 || _refSize is < 1 or > 8 || _count > data.Length || _table > data.Length) throw new InvalidDataException();
            return Value(Number(data.Length - 16, 8), 0);
        }

        private long Number(long at, int size)
        {
            ulong value = 0;
            for (var i = 0; i < size; i++) value = (value << 8) | data[checked((int)(at + i))];
            return checked((long)value);
        }

        private object Value(long index, int depth)
        {
            if (index >= _count || depth > MaxDepth || ++_read > MaxObjects) throw new InvalidDataException();
            var start = checked((int)Number(_table + index * _offsetSize, _offsetSize));
            int at = start, kind = data[at] >> 4, low = data[at++] & 15;
            Raw Kept(int length) => new(data.AsSpan(start, length).ToArray());
            switch (kind)
            {
                case 0: return Kept(1);
                case 1:
                    var number = data.AsSpan(at, 1 << low);
                    return number.Length switch
                    {
                        8 => (Int128)BinaryPrimitives.ReadInt64BigEndian(number),
                        16 => BinaryPrimitives.ReadInt128BigEndian(number),
                        <= 4 => (Int128)Number(at, number.Length),
                        _ => throw new InvalidDataException(),
                    };
                case 2 when low == 2:      // plistlib writes every fraction with 8 bytes
                    var wide = new byte[9];
                    wide[0] = 0x23;
                    BinaryPrimitives.WriteDoubleBigEndian(wide.AsSpan(1), BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(at, 4)));
                    return new Raw(wide);
                case 2 when low == 3: return Kept(9);
                case 3 when low == 3: return Kept(9);
                case 8: return Kept(2 + low);
            }
            if (kind is not (4 or 5 or 6 or 10 or 13)) throw new InvalidDataException();
            long length = low;
            if (low == 15)
            {
                var width = 1 << (data[at++] & 15);
                length = Number(at, width);
                at += width;
            }
            if (length > data.Length) throw new InvalidDataException();
            object Item(long n) => Value(Number(at + n * _refSize, _refSize), depth + 1);
            switch (kind)
            {
                case 4: return Kept(checked(at - start + (int)length));
                case 5: return Encoding.ASCII.GetString(data, at, (int)length);
                case 6: return Encoding.BigEndianUnicode.GetString(data, at, checked((int)length * 2));
                case 10: return Enumerable.Range(0, (int)length).Select(i => Item(i)).ToList();
                default:
                    var dict = new Dict();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 0; i < length; i++)
                    {
                        var key = Item(i) as string;
                        if (key is null || !seen.Add(key)) throw new InvalidDataException();
                        dict.Add(new(key, Item(length + i)));
                    }
                    return dict;
            }
        }
    }

    public static byte[] Write(Dict top)
    {
        // Equal texts, numbers and other values are stored once; lists and dictionaries each time.
        var objects = new List<object>();
        var known = new Dictionary<object, int>();
        var places = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        static object Key(object value) => value is Raw raw ? "raw:" + Convert.ToHexString(raw.Bytes) : value is string s ? "text:" + s : value;
        int Place(object value) => value is Dict or List<object> ? places[value] : known[Key(value)];
        void Flatten(object value)
        {
            if (value is Dict or List<object>) places[value] = objects.Count;
            else if (!known.TryAdd(Key(value), objects.Count)) return;
            objects.Add(value);
            if (value is Dict dict)
            {
                foreach (var pair in dict) Flatten(pair.Key);
                foreach (var pair in dict) Flatten(pair.Value);
            }
            else if (value is List<object> list) foreach (var item in list) Flatten(item);
        }
        Flatten(top);

        var made = new MemoryStream();
        void Number(ulong value, int size) { for (var i = size - 1; i >= 0; i--) made.WriteByte((byte)(value >> (8 * i))); }
        void Size(int kind, int length)
        {
            if (length < 15) { made.WriteByte((byte)(kind << 4 | length)); return; }
            made.WriteByte((byte)(kind << 4 | 15));
            var bits = length < 1 << 8 ? 0 : length < 1 << 16 ? 1 : 2;
            made.WriteByte((byte)(0x10 | bits));
            Number((ulong)length, 1 << bits);
        }
        static int Width(long value) => value < 1 << 8 ? 1 : value < 1 << 16 ? 2 : value < 1L << 32 ? 4 : 8;
        var refSize = Width(objects.Count);
        var offsets = new List<long>();
        made.Write("bplist00"u8);
        foreach (var value in objects)
        {
            offsets.Add(made.Position);
            switch (value)
            {
                case Raw raw: made.Write(raw.Bytes); break;
                case Int128 n when n >= 0 && n < (Int128)1 << 32:
                    var size = Width((long)n);
                    made.WriteByte((byte)(size == 1 ? 0x10 : size == 2 ? 0x11 : 0x12));
                    Number((ulong)n, size);
                    break;
                case Int128 n when n <= long.MaxValue:
                    made.WriteByte(0x13);
                    Number(unchecked((ulong)(long)n), 8);
                    break;
                case Int128 n:
                    made.WriteByte(0x14);
                    Number(0, 8);
                    Number((ulong)n, 8);
                    break;
                case string text when text.All(char.IsAscii):
                    Size(5, text.Length);
                    made.Write(Encoding.ASCII.GetBytes(text));
                    break;
                case string text:
                    Size(6, text.Length);
                    made.Write(Encoding.BigEndianUnicode.GetBytes(text));
                    break;
                case List<object> list:
                    Size(10, list.Count);
                    foreach (var item in list) Number((ulong)Place(item), refSize);
                    break;
                case Dict dict:
                    Size(13, dict.Count);
                    foreach (var pair in dict) Number((ulong)Place(pair.Key), refSize);
                    foreach (var pair in dict) Number((ulong)Place(pair.Value), refSize);
                    break;
            }
        }
        var table = made.Position;
        var offsetSize = Width(table);
        foreach (var offset in offsets) Number((ulong)offset, offsetSize);
        Number(0, 6);
        made.WriteByte((byte)offsetSize);
        made.WriteByte((byte)refSize);
        Number((ulong)objects.Count, 8);
        Number(0, 8);
        Number((ulong)table, 8);
        return made.ToArray();
    }
}
