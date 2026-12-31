using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DockHouse.App.Controls;
using DockHouse.Presentation.ViewModels;

namespace DockHouse.App.Views;

/// <summary>The Lyrics tab: keeps the line being sung in the middle, until the person scrolls; then it waits a few seconds.</summary>
public partial class LyricsView : UserControl
{
    private static readonly TimeSpan HandsOff = TimeSpan.FromSeconds(5);
    private LyricsViewModel? _vm;
    private DateTime _byHand;
    private bool _wasEditing;
    private object? _boxes;

    public LyricsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(DataContext as LyricsViewModel);
        IsVisibleChanged += (_, _) => { if (IsVisible) Later(glide: false); };
        SizeChanged += (_, _) => Later(glide: false);
    }

    private void Follow(LyricsViewModel? vm)
    {
        if (_vm is not null) { _vm.PropertyChanged -= OnChanged; _vm.Jumped -= OnJumped; }
        _vm = vm;
        if (vm is not null) { vm.PropertyChanged += OnChanged; vm.Jumped += OnJumped; }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsViewModel.Lines))
        {
            if (_vm?.KeepsPlace == true) return;
            _byHand = default;
            Scroller.ScrollToTop();
            Later(glide: false);
        }
        else if (e.PropertyName == nameof(LyricsViewModel.CurrentIndex)) Later(glide: true);
        else if (e.PropertyName == nameof(LyricsViewModel.IsEditing))
        {
            var (editing, was) = (_vm?.IsEditing == true, _wasEditing);
            _wasEditing = editing;
            if (was == editing)
            {
                // Other lyrics in the boxes: from the top. Only a note: nothing moves.
                if (editing && !ReferenceEquals(_boxes, _vm!.EditLines)) EditScroller.ScrollToTop();
                _boxes = _vm?.EditLines;
                return;
            }
            _boxes = _vm?.EditLines;
            if (!editing) { Later(glide: false); return; }
            // The boxes start at the line that was at the top.
            var first = 0;
            while (first < LineList.Items.Count - 1 && LineList.ItemContainerGenerator.ContainerFromIndex(first) is FrameworkElement line && line.IsDescendantOf(Scroller)
                   && line.TranslatePoint(new Point(0, line.ActualHeight / 2), Scroller).Y < 0) first++;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (EditList.ItemContainerGenerator.ContainerFromIndex(first) is FrameworkElement box && box.IsDescendantOf(EditScroller))
                    EditScroller.ScrollToVerticalOffset(first == 0 ? 0 : box.TranslatePoint(new Point(), EditScroller).Y + EditScroller.VerticalOffset);
            });
        }
    }

    /// <summary>A click in the timeline: the person wants that place, so a scroll by hand just before doesn't count any more.</summary>
    private void OnJumped()
    {
        _byHand = default;
        Later(glide: false);   // at once: a long glide would lag behind the song
    }

    /// <summary>Once the lines have their places.</summary>
    private void Later(bool glide) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ShowCurrent(glide));

    private void ShowCurrent(bool glide)
    {
        if (!IsVisible || _vm?.IsEditing == true || _vm is not { IsTimed: true, CurrentIndex: var index } || DateTime.UtcNow - _byHand < HandsOff) return;
        if (index < 0)   // before the first line
        {
            SmoothScrolling.GlideTo(Scroller, 0, glide);
            return;
        }
        if (LineList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement line || !line.IsDescendantOf(Scroller)) return;
        var top = line.TranslatePoint(new Point(), Scroller).Y + Scroller.VerticalOffset;
        SmoothScrolling.GlideTo(Scroller, top - (Scroller.ViewportHeight - line.ActualHeight) / 2, glide);
    }

    private void OnByHand(object sender, MouseWheelEventArgs e) => _byHand = DateTime.UtcNow;

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is Visual; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollBar) { _byHand = DateTime.UtcNow; return; }
    }

    private void OnLineClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LyricLineViewModel { IsTimed: true } line) return;
        _byHand = default;
        _vm?.GoToCommand.Execute(line);
    }
}
