using System.Text.RegularExpressions;

namespace DockHouse.SelfTest;

/// <summary>
/// Every style, colour and converter a screen file names must be defined in that file or in the themes. The compiler
/// doesn't look: a missing one only shows when the window opens, as an error in place of the window.
/// </summary>
public static class ScreenFileTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("screen files: everything they name exists:");
        if (AccentTests.FindThemes() is not { } themes) { t.True("the app's source is beside the self-test", false); return; }
        var app = Path.GetDirectoryName(themes)!;
        var shared = Directory.GetFiles(themes, "*.xaml").Concat(Directory.GetFiles(Path.Combine(app, "Controls"), "*.xaml")).Append(Path.Combine(app, "App.xaml")).SelectMany(f => Keys(File.ReadAllText(f))).ToHashSet();
        t.True("a name that is defined nowhere is noticed", Missing("<A B=\"{StaticResource Nowhere}\" C=\"{DynamicResource Here}\"><X x:Key=\"Here\" /></A>", []).SequenceEqual(["Nowhere"]));
        var screens = Directory.GetFiles(Path.Combine(app, "Views"), "*.xaml");
        t.True("the screens are found", screens.Length > 20, screens.Length.ToString());
        foreach (var screen in screens)
        {
            var missing = Missing(File.ReadAllText(screen), shared);
            t.True($"{Path.GetFileName(screen)} names nothing that doesn't exist", missing.Count == 0, string.Join(", ", missing));
        }
    }

    private static IEnumerable<string> Keys(string xaml) => Regex.Matches(xaml, "x:Key=\"(\\w+)\"").Select(m => m.Groups[1].Value);

    private static List<string> Missing(string xaml, HashSet<string> shared)
    {
        var own = Keys(xaml).ToHashSet();
        return Regex.Matches(xaml, @"\{(?:Static|Dynamic)Resource (\w+)\}").Select(m => m.Groups[1].Value).Distinct().Where(k => !own.Contains(k) && !shared.Contains(k)).ToList();
    }
}
