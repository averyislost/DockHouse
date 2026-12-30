namespace DockHouse.Core.Tags;

/// <summary>
/// Reads and writes the "part of a compilation" flag. Each tag format stores it differently
/// (ID3 TCMP frame, MP4 cpil atom, Vorbis COMPILATION field), so this uses the per-format APIs.
/// Some taggers put it in an ID3 field of their own named COMPILATION instead: that is read too, and removed with the mark.
/// </summary>
internal static class CompilationFlag
{
    private const string Field = "COMPILATION";

    private static bool IsYes(string value) => value.Trim() == "1" || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    public static bool Read(TagLib.File file)
    {
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple && apple.IsCompilation) return true;

        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            var frame = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", false);
            if (frame is not null && frame.Text.Length > 0 && frame.Text[0].Trim() == "1") return true;
            if (TagLib.Id3v2.UserTextInformationFrame.Get(id3, Field, false) is { Text: [var own, ..] } && IsYes(own)) return true;
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
        {
            if (xiph.GetFirstField(Field) is { } value && IsYes(value)) return true;
        }

        return false;
    }

    public static void Write(TagLib.File file, bool value)
    {
        if (file.GetTag(TagLib.TagTypes.Apple, false) is TagLib.Mpeg4.AppleTag apple)
            apple.IsCompilation = value;

        if (file.GetTag(TagLib.TagTypes.Id3v2, false) is TagLib.Id3v2.Tag id3)
        {
            if (value)
            {
                var frame = TagLib.Id3v2.TextInformationFrame.Get(id3, "TCMP", true);
                frame.Text = new[] { "1" };
            }
            else
            {
                id3.RemoveFrames("TCMP");
                if (TagLib.Id3v2.UserTextInformationFrame.Get(id3, Field, false) is { } own) id3.RemoveFrame(own);
            }
        }

        if (file.GetTag(TagLib.TagTypes.Xiph, false) is TagLib.Ogg.XiphComment xiph)
        {
            if (value) xiph.SetField("COMPILATION", "1");
            else xiph.RemoveField("COMPILATION");
        }
    }
}
