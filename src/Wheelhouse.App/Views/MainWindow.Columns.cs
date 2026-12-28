using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Wheelhouse.App.Controls;
using Wheelhouse.Core.Library;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.App.Views;

/// <summary>
/// The song list's columns (UI polish, Dec 2026): right-click the header to show or hide them; order, widths and
/// choices are remembered in settings.json (one layout for every list). The fixed list of columns and the rules are
/// <see cref="SongColumns"/>; this applies a layout to the grid and reads it back.
/// </summary>
public partial class MainWindow
{
    private IEnumerable<(DataGridColumn Column, string Id)> IdColumns() =>
        SongGrid.Columns.Select(c => (c, ColumnId.GetId(c))).Where(x => x.Item2 is not null).Select(x => (x.c, x.Item2!));

    private DataGridColumn? ColumnFor(string id) => IdColumns().FirstOrDefault(x => x.Id == id).Column;

    /// <summary>The columns' own widths while the list fits the window: what is saved, and what the fitted widths are worked out from.</summary>
    private readonly Dictionary<string, double> _ownWidths = [];
    /// <summary>The width the columns were last fitted to.</summary>
    private double _fittedTo;

    private bool FitsWindow => _vm.Settings.SongListFitsWindow;

    private static double WidthNow(DataGridColumn column) => column.Width.IsAbsolute ? column.Width.Value : column.ActualWidth;

    /// <summary>The text columns take the room there is (<see cref="SongColumns.Fit"/>), so the list needs no sideways scroll bar.</summary>
    private void FitColumns()
    {
        if (!FitsWindow || _fittedTo <= 0) return;
        var shown = IdColumns().Where(x => x.Column.Visibility == Visibility.Visible).ToList();
        var widths = SongColumns.Fit(shown.Select(x => (x.Id, _ownWidths.GetValueOrDefault(x.Id, WidthNow(x.Column)))).ToList(), _fittedTo);
        for (var i = 0; i < shown.Count; i++)
            if (Math.Abs(WidthNow(shown[i].Column) - widths[i]) > 0.01) shown[i].Column.Width = new DataGridLength(widths[i], DataGridLengthUnitType.Pixel);
    }

    /// <summary>The list got wider or narrower (the window, the sidebar, Up Next, its scroll bar).</summary>
    private void OnSongGridScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer { ViewportWidth: > 0 } list || SongGrid.Columns.Count == 0) return;
        var room = list.ViewportWidth - SongGrid.Columns[0].ActualWidth;
        if (Math.Abs(room - _fittedTo) < 0.5) return;
        _fittedTo = room;
        FitColumns();
    }

    /// <summary>A column was sized by hand: from now on the widths are the person's own, as they are on screen.</summary>
    private void OnSongColumnResized(object sender, DragCompletedEventArgs e)
    {
        if (!FitsWindow || (e.OriginalSource as Thumb)?.TemplatedParent is not DataGridColumnHeader { Column: { } column }) return;
        if (Math.Abs(WidthNow(column) - _widthAtPress) < 0.5) return;   // only a click
        SetFitsWindow(false);
    }

    private double _widthAtPress;

    private void OnSongColumnResizing(object sender, DragStartedEventArgs e)
    {
        if ((e.OriginalSource as Thumb)?.TemplatedParent is DataGridColumnHeader { Column: { } column }) _widthAtPress = WidthNow(column);
    }

    private void SetFitsWindow(bool fits)
    {
        if (fits)
            foreach (var (column, id) in IdColumns()) _ownWidths[id] = WidthNow(column);
        _vm.Settings.SongListFitsWindow = fits;
        FitColumns();
        SaveColumnLayout();
    }

    private void SetUpColumns()
    {
        SongGrid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnSongGridScrollChanged));
        SongGrid.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnSongColumnResizing), handledEventsToo: true);
        SongGrid.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnSongColumnResized), handledEventsToo: true);
        foreach (var (column, id) in IdColumns())
        {
            if (SongColumns.Info(id) is not { } info) continue;
            // The rule's minimum and usual width, so XAML can't drift from them. Every column is pixels: resizing one
            // pushes the columns to its right over (the grid scrolls sideways when they don't fit).
            column.MinWidth = info.MinWidth;
            column.Width = new DataGridLength(info.DefaultWidth, DataGridLengthUnitType.Pixel);
            column.CanUserResize = true;
        }
        ApplyColumnLayout(_vm.Settings.SongListColumns ?? SongColumns.Defaults());
        // Sorted by a column that is hidden: back to the list's own order.
        if (SongColumns.SortIsHidden(_vm.Settings.SongListColumns, _vm.SortColumn)) _vm.ClearSortIfBy(_vm.SortColumn);
    }

    /// <summary>Shows, hides, orders and sizes the columns as <paramref name="layout"/> says (after the now-playing mark).</summary>
    private void ApplyColumnLayout(List<SongColumnSetting> layout)
    {
        layout = SongColumns.Normalize(layout);
        var place = 1;   // 0 is the now-playing mark
        foreach (var setting in layout)
        {
            if (ColumnFor(setting.Id) is not { } column) continue;
            column.Visibility = setting.Visible ? Visibility.Visible : Visibility.Collapsed;
            _ownWidths[setting.Id] = SongColumns.WidthOf(setting);
            column.Width = new DataGridLength(SongColumns.WidthOf(setting), DataGridLengthUnitType.Pixel);
            if (place < SongGrid.Columns.Count) column.DisplayIndex = place;
            place++;
        }
        if (SongGrid.Columns.Count > 0) SongGrid.Columns[0].DisplayIndex = 0;
        FitColumns();
    }

    /// <summary>The layout as the grid shows it now (order, shown, widths), for settings.json.</summary>
    private List<SongColumnSetting> CaptureColumnLayout() => SongColumns.Capture(IdColumns().Select(x =>
    {
        var value = FitsWindow && _ownWidths.TryGetValue(x.Id, out var own) ? own : WidthNow(x.Column);   // never the fitted width
        return (x.Id, x.Column.DisplayIndex, x.Column.Visibility == Visibility.Visible, value);
    }));

    private void SaveColumnLayout() => _vm.Settings.SongListColumns = CaptureColumnLayout();

    /// <summary>The now-playing mark stays the first column whatever is dragged in front of it.</summary>
    private void OnSongColumnReordered(object? sender, DataGridColumnEventArgs e)
    {
        if (SongGrid.Columns.Count > 0 && SongGrid.Columns[0].DisplayIndex != 0) SongGrid.Columns[0].DisplayIndex = 0;
        SaveColumnLayout();
    }

    /// <summary>Right-click on the column headers: tick the columns to show (Name always shows).</summary>
    private void FillColumnMenu(ContextMenu menu)
    {
        var layout = CaptureColumnLayout();
        foreach (var info in SongColumns.All)
        {
            var shown = layout.FirstOrDefault(c => c.Id == info.Id)?.Visible ?? info.ShownByDefault;
            var item = new MenuItem { Header = info.Name, IsChecked = shown, IsEnabled = info.CanHide, StaysOpenOnClick = true };
            var id = info.Id;
            item.Click += (_, _) =>
            {
                var now = CaptureColumnLayout();
                var show = !(now.FirstOrDefault(c => c.Id == id)?.Visible ?? false);
                if (!SongColumns.SetVisible(now, id, show)) return;
                if (ColumnFor(id) is { } column)
                {
                    column.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    // Hiding the column the list is sorted by: back to the list's own order.
                    if (!show && Enum.TryParse<TrackSortColumn>(column.SortMemberPath, out var sorted)) _vm.ClearSortIfBy(sorted);
                }
                item.IsChecked = show;
                FitColumns();
                SaveColumnLayout();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var fit = new MenuItem { Header = "Fit to Window", IsChecked = FitsWindow, ToolTip = "The columns grow and shrink with the window. Resizing one by hand turns this off." };
        fit.Click += (_, _) => SetFitsWindow(!FitsWindow);
        menu.Items.Add(fit);
        var reset = new MenuItem { Header = "Reset Columns" };
        reset.Click += (_, _) =>
        {
            _vm.Settings.SongListFitsWindow = true;
            ApplyColumnLayout(SongColumns.Defaults());
            _vm.Settings.SongListColumns = null;
            foreach (var (column, _) in IdColumns())
                if (column.Visibility != Visibility.Visible && Enum.TryParse<TrackSortColumn>(column.SortMemberPath, out var sorted))
                    _vm.ClearSortIfBy(sorted);
        };
        menu.Items.Add(reset);
    }

    private static bool IsOnColumnHeaders(object? originalSource) =>
        FindAncestor<DataGridColumnHeader>(originalSource as DependencyObject) is not null
        || FindAncestor<DataGridColumnHeadersPresenter>(originalSource as DependencyObject) is not null;
}
