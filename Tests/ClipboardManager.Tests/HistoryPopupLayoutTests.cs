using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Reflection;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Input;
using ClipboardManager.Utilities;
using ClipboardManager.Views;
using Xunit;

namespace ClipboardManager.Tests;

[Collection(SettingsOverlayWpfCollection.Name)]
public sealed class HistoryPopupLayoutTests(SettingsOverlayWpfFixture wpf)
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(20)]
    public void FirstOpenReservesVisibleRowsBeforePopupTemplatesHaveLoaded(int count)
    {
        wpf.Run(() => WithView(view =>
        {
            view.DataContext = CreateContext(count);
            Size desired = view.MeasureHistoryPopup(300);
            view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(
                SystemParameters.WorkArea, new Rect(100, 100, 240, 40), desired));
            PumpLayout(view);
            var list = (ListBox)view.FindName("HistoryRecords");
            Assert.Equal(count, list.Items.Count);
            Assert.True(list.ActualHeight >= (count == 0 ? 36 : count == 2 ? 74 : 200),
                $"First open: {count} records, measured {desired}, list height {list.ActualHeight}.");
            if (count > 0)
            {
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                Rect bounds = row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize));
                Assert.True(bounds.Bottom <= list.ActualHeight, $"First row clipped: {bounds} in {list.ActualHeight}.");
                list.ScrollIntoView(list.Items[count - 1]);
                PumpLayout(view);
                var last = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(count - 1));
                Rect lastBounds = last.TransformToAncestor(list).TransformBounds(new Rect(last.RenderSize));
                Assert.True(lastBounds.Top >= 0 && lastBounds.Bottom <= list.ActualHeight,
                    $"Last row cannot be reached: {lastBounds} in {list.ActualHeight}.");
            }
        }));
    }

    [Theory]
    [InlineData(0, 791)]
    [InlineData(40, 0)]
    [InlineData(40, 159)]
    [InlineData(5, 159)]
    [InlineData(40, 159, true)]
    [InlineData(40, 159, true, false)]
    public void ReopeningHistoryKeepsPositionUnlessRecordsChanged(int selected, double offset,
        bool refresh = false, bool focus = true)
    {
        wpf.Run(() => WithView(view =>
        {
            view.DataContext = CreateContext(100);
            void Open(bool focusList)
            {
                view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(SystemParameters.WorkArea,
                    new Rect(100, 100, 240, 40), view.MeasureHistoryPopup(300)));
                PumpLayout(view);
                if (focusList) view.FocusHistoryRecords();
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            }

            Open(true);
            var list = view.HistoryRecords;
            var first = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            var scroll = Assert.IsAssignableFrom<IScrollInfo>(VisualTreeHelper.GetParent(first)).ScrollOwner;
            Assert.Equal(0, scroll.VerticalOffset);
            list.SelectedIndex = selected;
            list.ScrollIntoView(list.SelectedItem);
            PumpLayout(view);
            ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(selected)).Focus();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            scroll.ScrollToVerticalOffset(offset);
            PumpLayout(view);
            double before = scroll.VerticalOffset;
            Assert.InRange(before, offset - 1, offset + 1);

            view.CloseHistoryPopup();
            PumpLayout(view);
            if (refresh) view.DataContext = CreateContext(101);
            Open(focus);

            Assert.Equal(refresh ? 0 : before, scroll.VerticalOffset, 1);
            if (refresh) Assert.Equal(0, list.SelectedIndex);
            else if (selected == 5) Assert.Equal(selected, list.SelectedIndex);
            var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex));
            Rect bounds = row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize));
            Assert.InRange(bounds.Top, 0, list.ActualHeight - row.ActualHeight);
        }));
    }

    [Fact]
    public void ReopeningAfterEmptyPopupGrowsToFitNewRecords()
    {
        wpf.Run(() => WithView(view =>
        {
            view.DataContext = CreateContext(0);
            var area = SystemParameters.WorkArea;
            var target = new Rect(area.Left, area.Bottom - 88, 240, 40);
            view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(area, target, view.MeasureHistoryPopup(300)));
            PumpLayout(view);
            view.CloseHistoryPopup();
            PumpLayout(view);
            view.DataContext = CreateContext(3);
            PumpLayout(view);
            Size desired = view.MeasureHistoryPopup(300);
            view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(area, target, desired));
            PumpLayout(view);
            var list = (ListBox)view.FindName("HistoryRecords");
            Assert.Equal(3, list.Items.Count);
            Assert.True(list.ActualHeight >= 110, $"Reopened: measured {desired}, list height {list.ActualHeight}.");
        }, nearScreenEdge: true));
    }

    [Theory]
    [InlineData(40, PlacementMode.Bottom, 236)]
    [InlineData(240, PlacementMode.Top, 236)]
    public void SmallWorkAreaUsesTheSideWithMoreRoom(double top, PlacementMode expected, double height)
    {
        var layout = CapsulePopupPositioning.Calculate(new Rect(0, 0, 500, 320),
            new Rect(20, top, 240, 40), new Size(300, 360));
        Assert.Equal(expected, layout.Placement);
        Assert.Equal(height, layout.MaxHeight);
    }

    [Fact]
    public void IconContainsEnoughPixelsForUpdatePageAtHighDpi()
    {
        wpf.Run(() =>
        {
            var icon = ViewLoader.LoadIcon();
            Assert.True(icon.PixelWidth >= 132 && icon.PixelHeight >= 132,
                $"44 DIP update icon at 300% needs 132 pixels; loaded {icon.PixelWidth}x{icon.PixelHeight}.");
        });
    }

    private static object CreateContext(int count) => new
    {
        HasRecords = count > 0,
        RecordCount = count,
        PauseToolTip = "暂停监听",
        HistoryRecords = Enumerable.Range(1, count).Select(index => new
        {
            SingleLine = $"历史记录 {index} · 清晰度与布局验证",
            PositionLabel = index.ToString(),
            ShortTimeLabel = "12:00"
        }).ToArray()
    };

    [Fact]
    public void HistoryPopupRemeasuresRecordsAfterClosedPopupBindingsChange()
    {
        wpf.Run(() => WithView(view =>
        {
            // Prime a closed popup with empty bindings, then supply its records before opening.
            object? populatedContext = view.DataContext;
            view.DataContext = null;
            PumpLayout(view);
            view.MeasureHistoryPopup(300);
            view.DataContext = populatedContext;
            Size desired = view.MeasureHistoryPopup(300);
            var beforeList = (ListBox)view.FindName("HistoryRecords");
            string before = $"items={beforeList.Items.Count}, desired={beforeList.DesiredSize}, valid={beforeList.IsMeasureValid}, context={beforeList.DataContext is not null}";
            view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(
                SystemParameters.WorkArea, new Rect(100, 100, 240, 40), desired));
            PumpLayout(view);
            var list = (ListBox)view.FindName("HistoryRecords");
            Assert.Equal(2, list.Items.Count);
            Assert.True(list.ActualHeight >= 74, $"Two rows need space, but list height is {list.ActualHeight}; measured popup: {desired}; before: {before}.");
            for (int index = 0; index < 2; index++)
            {
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));
                Rect bounds = row.TransformToAncestor(list).TransformBounds(new Rect(row.RenderSize));
                Assert.True(bounds.Bottom <= list.ActualHeight, $"Row {index} is clipped: {bounds}, list height {list.ActualHeight}.");
            }
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoreMenuShowsEveryActionEvenWhenHistoryPopupIsShort(bool nearScreenEdge)
    {
        wpf.Run(() => WithView(view =>
        {
            view.ShowHistoryPopup(new CapsulePopupLayout(PlacementMode.Bottom, 300, 90, 0));
            PumpLayout(view);
            var more = (Button)view.FindName("MoreButton");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, more));
            PumpLayout(view);
            var menu = GetMenu(view);
            Assert.Equal(new[] { "编辑最新图片", "暂停监听", "设置", "检查更新", "清空全部历史记录…", "退出" },
                menu.Items.OfType<MenuItem>().Select(item => item.Header));
            Assert.True(menu.ActualHeight > 0);
            var exit = Assert.IsType<MenuItem>(menu.Items[^1]);
            Rect exitBounds = exit.TransformToAncestor(menu).TransformBounds(new Rect(exit.RenderSize));
            Assert.True(exitBounds.Bottom <= menu.ActualHeight,
                $"Last action ends at {exitBounds.Bottom}, but menu height is {menu.ActualHeight}.");
            Point screenOrigin = menu.PointToScreen(new Point());
            Point origin = PresentationSource.FromVisual(menu)!.CompositionTarget!.TransformFromDevice.Transform(screenOrigin);
            Rect workArea = SystemParameters.WorkArea;
            Assert.InRange(origin.X, workArea.Left - 1, workArea.Right - menu.ActualWidth + 1);
            Assert.InRange(origin.Y, workArea.Top - 1, workArea.Bottom - menu.ActualHeight + 1);
            Assert.True(view.IsHistoryPopupOpen);

            menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(menu),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
            PumpLayout(view);
            Assert.False(view.IsMoreMenuOpen);
            Assert.True(view.IsHistoryPopupOpen);

            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, more));
            PumpLayout(view);
            Assert.True(view.IsMoreMenuOpen);
            view.CloseHistoryPopup();
            Assert.False(view.IsMoreMenuOpen);
        }, nearScreenEdge));
    }

    [Theory]
    [InlineData(ClipboardManager.Models.AppTheme.Light)]
    [InlineData(ClipboardManager.Models.AppTheme.Dark)]
    public void FooterButtonsRemainVisibleAndClickableInBothThemes(ClipboardManager.Models.AppTheme theme)
    {
        wpf.Run(() =>
        {
            var originalTheme = ClipboardManager.Services.ThemeManager.Preference;
            try
            {
                ClipboardManager.Services.ThemeManager.Apply(theme);
                WithView(view =>
                {
                    var window = Window.GetWindow(view)!;
                    window.WindowStyle = WindowStyle.None;
                    window.ResizeMode = ResizeMode.NoResize;
                    window.UpdateLayout();
                    view.Capsule.DataContext = new { CapsuleText = "307 × 51 · 3.9 KB", CapsuleImagePath = (string?)null, RecordCount = 24, HasRecords = true };
                    int settingsRequests = 0;
                    view.SettingsButton.Command = new RelayCommand(() => settingsRequests++);
                    view.ShowHistoryPopup(CapsulePopupPositioning.Calculate(SystemParameters.WorkArea,
                        new Rect(100, 100, 240, 40), view.MeasureHistoryPopup(300)));
                    PumpLayout(view);
                    foreach (var button in new[] { view.SettingsButton, view.MoreButton })
                    {
                        Rect bounds = button.TransformToAncestor(view.HistoryFooter).TransformBounds(new Rect(button.RenderSize));
                        Assert.True(bounds.Width > 0 && bounds.Height >= 28);
                        Assert.True(new Rect(view.HistoryFooter.RenderSize).Contains(bounds));
                        var hit = view.HistoryFooter.InputHitTest(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)) as DependencyObject;
                        while (hit is not null && !ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit);
                        Assert.Same(button, hit);
                    }
                    string? directory = Environment.GetEnvironmentVariable("CLIPBOARD_WIDGET_QA_DIR");
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        CaptureWidgetVisual(view.Capsule, System.IO.Path.Combine(directory, $"capsule-{theme}.png"));
                        CaptureWidgetVisual(view.HistoryPopupBorder, System.IO.Path.Combine(directory, $"history-{theme}.png"));
                    }
                    var click = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    click.Invoke(view.SettingsButton, null);
                    Assert.Equal(1, settingsRequests);
                    click.Invoke(view.MoreButton, null);
                    PumpLayout(view);
                    Assert.True(view.IsMoreMenuOpen);
                });
            }
            finally { ClipboardManager.Services.ThemeManager.Apply(originalTheme); }
        });
    }

    private static void CaptureWidgetVisual(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            Rect bounds = new(element.RenderSize);
            context.DrawRectangle((Brush)element.FindResource("PopupBackgroundBrush"), null, bounds);
            context.DrawRectangle(new VisualBrush(element), null, bounds);
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);
    }

    private static void PumpLayout(MainView view)
    {
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        ((Border)view.FindName("HistoryPopupBorder")).UpdateLayout();
        GetMenu(view).UpdateLayout();
    }

    private static ContextMenu GetMenu(MainView view) =>
        (ContextMenu)typeof(MainView).GetField("_menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;

    private static void WithView(Action<MainView> action, bool nearScreenEdge = false)
    {
        var view = new MainView
        {
            DataContext = new
            {
                HasRecords = true,
                RecordCount = 2,
                PauseToolTip = "暂停监听",
                HistoryRecords = new[]
                {
                    new { SingleLine = "first", PositionLabel = "1", ShortTimeLabel = "12:00" },
                    new { SingleLine = "second", PositionLabel = "2", ShortTimeLabel = "11:59" }
                }
            }
        };
        var owner = new Window { Content = view, Width = 240, Height = 40, ShowInTaskbar = false,
            Left = 100, Top = 100, WindowStartupLocation = WindowStartupLocation.Manual };
        if (nearScreenEdge)
        {
            owner.Left = SystemParameters.WorkArea.Right - owner.Width - 10;
            owner.Top = SystemParameters.WorkArea.Bottom - owner.Height - 10;
        }
        try
        {
            owner.Show();
            owner.UpdateLayout();
            action(view);
        }
        finally
        {
            view.CloseHistoryPopup();
            owner.Close();
        }
    }
}
