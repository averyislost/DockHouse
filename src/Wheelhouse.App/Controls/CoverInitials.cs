using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Wheelhouse.Presentation.Services;
using Wheelhouse.Presentation.ViewModels;

namespace Wheelhouse.App.Controls;

/// <summary>In place of a missing cover: the album's (or artist's, or genre's) initials on its own calm colour (<see cref="CoverPlaceholder"/>).</summary>
public sealed class CoverInitials : FrameworkElement
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(CoverInitials),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RoundProperty = DependencyProperty.Register(nameof(Round), typeof(bool), typeof(CoverInitials),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(CoverInitials),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Letters = Frozen(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private static readonly Dictionary<string, Brush> Backs = CoverPlaceholder.Colors.ToDictionary(c => c, c => Frozen((Color)ColorConverter.ConvertFromString(c)));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public bool Round { get => (bool)GetValue(RoundProperty); set => SetValue(RoundProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    public static Brush BackFor(string? title) => Backs[CoverPlaceholder.ColorFor(title)];

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        if (w <= 0 || h <= 0) return;
        if (Round) dc.DrawEllipse(BackFor(Title), null, new Point(w / 2, h / 2), w / 2, h / 2);
        else dc.DrawRoundedRectangle(BackFor(Title), null, new Rect(0, 0, w, h), Radius, Radius);
        var family = (FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty);
        var text = new FormattedText(TileText.Initials(Title ?? ""), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), Math.Max(9, h * 0.3), Letters,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point((w - text.Width) / 2, (h - text.Height) / 2));
    }
}
