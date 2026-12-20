using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipboardManager.Controls;
using ClipboardManager.Services;
using ClipboardManager.ViewModels;
using ClipboardManager.Utilities;

namespace ClipboardManager.Views;

public partial class MainView : Grid
{
    public static readonly RecordHoverTemplateSelector RecordHoverSelector = CreateRecordHoverSelector();

    private static RecordHoverTemplateSelector CreateRecordHoverSelector()
    {
        var selector = new RecordHoverTemplateSelector();
        return selector;
    }

    private readonly ContextMenu _menu = new();
    private bool _menuOpening;
    private bool _recordContextMenuOpen;
    private bool _recordDragInProgress;
    private bool _historyChangedWhileClosed;
    private Button? _dragCandidate;
    private Button? _draggedButtonAwaitingRelease;
    private Point _dragOrigin;
    private readonly DispatcherTimer _hoverPreviewOpenTimer;
    private readonly DispatcherTimer _hoverPreviewCloseTimer;
    private FrameworkElement? _hoverPreviewTarget;
    private ContextMenu? _hoverPreviewContextMenu;

    public MainView()
    {
        InitializeComponent();
        RecordHoverSelector.TextTemplate = (DataTemplate)FindResource("HoverPreviewText");
        RecordHoverSelector.ImageTemplate = (DataTemplate)FindResource("HoverPreviewImage");
        _hoverPreviewOpenTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(300) };
        _hoverPreviewCloseTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(300) };
        _hoverPreviewOpenTimer.Tick += (_, _) =>
        {
            _hoverPreviewOpenTimer.Stop();
            if (_hoverPreviewTarget is not { IsLoaded: true, Tag: not null } target
                || _recordDragInProgress || IsContextMenuOpen) return;
            HoverPreviewSurface.Content = target.Tag;
            ConfigureHoverPreviewPlacement(HoverPreviewPopup, target);
            HoverPreviewPopup.IsOpen = true;
        };
        _hoverPreviewCloseTimer.Tick += (_, _) =>
        {
            _hoverPreviewCloseTimer.Stop();
            if (!HoverPreviewSurface.IsMouseCaptureWithin && _hoverPreviewContextMenu is null) CloseHoverPreview();
        };
        Unloaded += (_, _) => CloseHoverPreview();
        BuildMenu();
        HistoryToggleButton.Click += (_, _) => HistoryToggleRequested?.Invoke(this, EventArgs.Empty);
        MoreButton.Click += (_, _) => ToggleMoreMenu();
        _menu.Closed += (_, _) => _menuOpening = false;
        HistoryRecords.PreviewKeyDown += OnHistoryRecordsPreviewKeyDown;
        ((INotifyCollectionChanged)HistoryRecords.Items).CollectionChanged += (_, _) =>
        {
            if (!HistoryPopup.IsOpen) _historyChangedWhileClosed = true;
        };
        HistoryPopup.Closed += (_, _) => { CloseHoverPreview(); CloseMoreMenu(); HistoryToggleButton.IsChecked = false; };
        Capsule.MouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            OpenMenu(Capsule, PlacementMode.MousePoint);
        };
    }

    public event EventHandler? ExitRequested;

    public event EventHandler? HistoryToggleRequested;

    public event EventHandler? RecordDragCompleted;

    public bool IsRecordDragInProgress => _recordDragInProgress;

    public bool IsContextMenuOpen => _menu.IsOpen || _menuOpening || _recordContextMenuOpen
        || _hoverPreviewContextMenu is not null;

    public bool IsMoreMenuOpen => _menu.IsOpen && ReferenceEquals(_menu.PlacementTarget, MoreButton);

    public bool IsHistoryPopupOpen => HistoryPopup.IsOpen;

    public bool IsHistoryPopupPointerOver => HistoryPopupBorder.IsMouseOver || IsHoverPreviewPointerOver;

    public bool IsHoverPreviewOpen => HoverPreviewPopup.IsOpen;

    public bool IsHoverPreviewPointerOver => HoverPreviewPopup.IsOpen
        && (HoverPreviewSurface.IsMouseOver || HoverPreviewSurface.IsMouseCaptureWithin
            || _hoverPreviewContextMenu is not null);


    public bool IsHistoryTogglePointerOver => HistoryToggleButton.IsMouseOver;

    public void CloseMoreMenu()
    {
        if (!IsMoreMenuOpen) return;
        _menu.IsOpen = false;
        _menuOpening = false;
    }

    private void ToggleMoreMenu()
    {
        if (IsMoreMenuOpen) CloseMoreMenu();
        else OpenMenu(MoreButton, PlacementMode.Top);
    }

    private void OnHistoryFilterClick(object sender, RoutedEventArgs args) => CloseHoverPreview();

    public void CloseHistoryPopup()
    {
        CloseHoverPreview();
        CloseMoreMenu();
        HistoryPopup.IsOpen = false;
        HistoryToggleButton.IsChecked = false;
    }

    internal Size MeasureHistoryPopup(double width)
    {
        HistoryPopup.DataContext = DataContext;
        HistoryPopupBorder.DataContext = DataContext;
        HistoryRecords.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
        HistoryPopupBorder.Width = width;
        HistoryPopupBorder.MaxHeight = 360;

        // Closed virtualized popups may report only their chrome before rows are realized.
        // Reserve each record's row extent before its template is loaded.
        double innerWidth = Math.Max(0, width - HistoryPopupBorder.BorderThickness.Left - HistoryPopupBorder.BorderThickness.Right);
        HistoryHeader.Measure(new Size(innerWidth, double.PositiveInfinity));
        HistoryFooter.Measure(new Size(innerWidth, double.PositiveInfinity));
        double textRowHeight = (double)FindResource("HistoryRowHeight");
        double imageRowHeight = (double)FindResource("HistoryImageRowHeight");
        double rowsHeight = 0;
        foreach (object item in HistoryRecords.Items)
        {
            rowsHeight += (item is RecordViewModel { IsImage: true } ? imageRowHeight : textRowHeight) + 1;
            if (rowsHeight >= 280) break; // Further rows cannot enlarge the capped viewport.
        }
        double viewport = Math.Min(280, Math.Max(44,
            rowsHeight + HistoryRecords.Padding.Top + HistoryRecords.Padding.Bottom));
        double height = viewport + HistoryHeader.DesiredSize.Height + HistoryFooter.DesiredSize.Height
            + HistoryPopupBorder.BorderThickness.Top + HistoryPopupBorder.BorderThickness.Bottom;
        HistoryPopupBorder.Height = Math.Min(360, Math.Ceiling(height));
        return new Size(width, HistoryPopupBorder.Height);
    }

    internal void ShowHistoryPopup(CapsulePopupLayout layout)
    {
        HistoryPopup.DataContext = DataContext;
        HistoryPopup.Placement = layout.Placement;
        HistoryPopup.HorizontalOffset = layout.HorizontalOffset;
        HistoryPopup.VerticalOffset = layout.Placement == PlacementMode.Bottom ? 4 : -4;
        HistoryPopupBorder.Width = layout.Width;
        HistoryPopupBorder.Height = layout.MaxHeight;
        HistoryPopupBorder.MaxHeight = layout.MaxHeight;
        HistoryToggleButton.IsChecked = true;
        HistoryPopup.IsOpen = true;
        if (_historyChangedWhileClosed)
        {
            _historyChangedWhileClosed = false;
            HistoryRecords.UpdateLayout();
            FindItemsHost(HistoryRecords)?.SetVerticalOffset(0);
            HistoryRecords.SelectedIndex = HistoryRecords.Items.Count == 0 ? -1 : 0;
        }
    }

    internal void FocusHistoryRecords()
    {
        if (!HistoryPopup.IsOpen) return;
        HistoryRecords.UpdateLayout();
        // Wheel scrolling leaves selection behind. Focusing that row would scroll it back into view.
        ListBoxItem? target = null;
        if (FindItemsHost(HistoryRecords) is { } panel)
        {
            foreach (ListBoxItem row in panel.Children)
            {
                double top = row.TranslatePoint(new Point(), panel).Y;
                if (row.ActualHeight == 0 || top < 0 || top + row.ActualHeight > panel.ViewportHeight) continue;
                target ??= row;
                if (!row.IsSelected) continue;
                target = row;
                break;
            }
        }
        if (target is null)
        {
            if (HistoryRecords.Items.Count > 0) HistoryRecords.SelectedIndex = 0;
            HistoryRecords.Focus();
            return;
        }
        target.IsSelected = true;
        target.Focus();
    }

    private static VirtualizingStackPanel? FindItemsHost(DependencyObject element)
    {
        if (element is VirtualizingStackPanel { IsItemsHost: true } panel) return panel;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindItemsHost(VisualTreeHelper.GetChild(element, i)) is { } host) return host;
        return null;
    }

    private void OnHistoryRecordsPreviewKeyDown(object sender, KeyEventArgs args)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (args.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            CloseHistoryPopup();
            args.Handled = true;
        }
        else if ((args.Key == Key.Enter && modifiers == ModifierKeys.None)
            || (args.Key == Key.C && modifiers == ModifierKeys.Control))
        {
            if (HistoryRecords.SelectedItem is RecordViewModel item && item.CopyCommand.CanExecute(null))
            {
                args.Handled = true;
                item.CopyCommand.Execute(null);
            }
        }
    }

    private void OnRecordPreviewMouseEnter(object sender, MouseEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: not null } target || _recordDragInProgress || IsContextMenuOpen) return;
        _hoverPreviewCloseTimer.Stop();
        if (ReferenceEquals(target, _hoverPreviewTarget) && HoverPreviewPopup.IsOpen) return;
        CloseHoverPreview();
        _hoverPreviewTarget = target;
        _hoverPreviewOpenTimer.Start();
    }

    private void OnRecordPreviewMouseLeave(object sender, MouseEventArgs args)
    {
        if (!ReferenceEquals(sender, _hoverPreviewTarget)) return;
        _hoverPreviewOpenTimer.Stop();
        if (HoverPreviewPopup.IsOpen) ScheduleHoverPreviewClose();
        else _hoverPreviewTarget = null;
    }

    private void OnRecordPreviewUnloaded(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _hoverPreviewTarget)) CloseHoverPreview();
    }

    private void OnHoverPreviewMouseEnter(object sender, MouseEventArgs args) => _hoverPreviewCloseTimer.Stop();

    private void OnHoverPreviewMouseLeave(object sender, MouseEventArgs args) => ScheduleHoverPreviewClose();

    private void OnHoverPreviewLostMouseCapture(object sender, MouseEventArgs args)
    {
        if (!HoverPreviewSurface.IsMouseOver && _hoverPreviewTarget?.IsMouseOver != true)
            ScheduleHoverPreviewClose();
    }

    private void OnHoverPreviewMouseDown(object sender, MouseButtonEventArgs args) => HoverPreviewSurface.Focus();

    private void OnHoverPreviewTextMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || !ReferenceEquals(_hoverPreviewTarget, LatestCopyButton)) return;
        // The popup does not activate on click. Activate its owner before TextBox handles this press.
        if (Window.GetWindow(this) is { IsActive: false } owner) owner.Activate();
    }

    private void OnHoverPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
        CloseHistoryPopup();
        args.Handled = true;
    }

    private void OnHoverPreviewContextMenuOpening(object sender, RoutedEventArgs args)
    {
        _hoverPreviewContextMenu = sender as ContextMenu ?? ContextMenuService.GetContextMenu((DependencyObject)sender);
        _hoverPreviewCloseTimer.Stop();
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnHoverPreviewContextMenuClosed(object sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, _hoverPreviewContextMenu)) return;
        _hoverPreviewContextMenu = null;
        if (!HoverPreviewSurface.IsMouseOver && _hoverPreviewTarget?.IsMouseOver != true)
            ScheduleHoverPreviewClose();
    }

    private void OnHoverPreviewEditClick(object sender, RoutedEventArgs args)
    {
        // Run after Button captures its command, before editor loading and further input.
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(CloseHoverPreview));
    }

    private void ScheduleHoverPreviewClose()
    {
        _hoverPreviewCloseTimer.Stop();
        _hoverPreviewCloseTimer.Start();
    }

    public void CloseHoverPreview()
    {
        ContextMenu? menu = _hoverPreviewContextMenu;
        _hoverPreviewContextMenu = null;
        if (menu is not null) menu.IsOpen = false;
        _hoverPreviewOpenTimer.Stop();
        _hoverPreviewCloseTimer.Stop();
        HoverPreviewPopup.IsOpen = false;
        HoverPreviewSurface.Content = null;
        HoverPreviewPopup.PlacementTarget = null;
        HoverPreviewPopup.CustomPopupPlacementCallback = null;
        _hoverPreviewTarget = null;
    }

    internal void ConfigureHoverPreviewPlacement(Popup popup, FrameworkElement target)
    {
        popup.PlacementTarget = target;
        popup.Placement = PlacementMode.Custom;
        Point screenOrigin = target.PointToScreen(new Point());
        Matrix? transformFromDevice = PresentationSource.FromVisual(target)?.CompositionTarget?.TransformFromDevice;
        Point targetOrigin = transformFromDevice.HasValue
            ? transformFromDevice.Value.Transform(screenOrigin)
            : screenOrigin;
        Window? owner = Window.GetWindow(this);
        Rect workArea = owner is null ? SystemParameters.WorkArea : OverlayWindowPresenter.GetWorkArea(owner);
        var preferredTarget = new Rect(targetOrigin, target.RenderSize);
        HoverPreviewLayout preferredLayout = HoverPreviewPositioning.Calculate(workArea, preferredTarget, new Size(424, 360));
        HoverPreviewSurface.MaxWidth = preferredLayout.Width;
        HoverPreviewSurface.MaxHeight = preferredLayout.Height;
        popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
        {
            var targetBounds = new Rect(targetOrigin, targetSize);
            HoverPreviewLayout layout = HoverPreviewPositioning.Calculate(workArea, targetBounds, popupSize);
            var offset = new Point(layout.Left - targetBounds.Left, layout.Top - targetBounds.Top);
            return [new CustomPopupPlacement(offset, PopupPrimaryAxis.None)];
        };
    }
    private void BeginRecordDrag()
    {
        CloseHoverPreview();
        _recordDragInProgress = true;
    }

    private void CompleteRecordDrag()
    {
        if (!_recordDragInProgress) return;
        _recordDragInProgress = false;
        RecordDragCompleted?.Invoke(this, EventArgs.Empty);
    }

    private static void ReleaseMouseCaptureForRecordDrag(Button button)
    {
        if (button.IsMouseCaptured) button.ReleaseMouseCapture();
    }
    private void OnRecordDragMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        _draggedButtonAwaitingRelease = null;
        if (sender is not Button button || GetRecordForDrag(button.DataContext) is null)
        {
            _dragCandidate = null;
            return;
        }

        _dragCandidate = button;
        _dragOrigin = args.GetPosition(button);
    }

    private void OnRecordDragMouseLeftButtonUp(object sender, MouseButtonEventArgs args)
    {
        if (ReferenceEquals(sender, _draggedButtonAwaitingRelease))
        {
            _draggedButtonAwaitingRelease = null;
            args.Handled = true;
        }
        if (ReferenceEquals(sender, _dragCandidate)) _dragCandidate = null;
    }

    private async void OnRecordDragMouseMove(object sender, MouseEventArgs args)
    {
        if (sender is not Button button || !ReferenceEquals(button, _dragCandidate)
            || args.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = args.GetPosition(button);
        if (!RecordDragData.HasExceededThreshold(_dragOrigin, current,
                SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance))
            return;

        _dragCandidate = null;
        _draggedButtonAwaitingRelease = button;
        args.Handled = true;
        BeginRecordDrag();
        try
        {
            RecordViewModel? record = GetRecordForDrag(button.DataContext);
            if (record is null) return;
            DataObject? data = await CreateDragDataAsync(record);
            if (data is null || !button.IsLoaded || Mouse.LeftButton != MouseButtonState.Pressed) return;
            ReleaseMouseCaptureForRecordDrag(button);
            DragDrop.DoDragDrop(button, data, DragDropEffects.Copy);
        }
        catch (Exception exception)
        {
            AppLogger.LogException("拖放剪贴板记录失败", exception);
        }
        finally
        {
            CompleteRecordDrag();
        }
    }

    private static RecordViewModel? GetRecordForDrag(object? dataContext) => dataContext switch
    {
        RecordViewModel record => record,
        MainViewModel owner => owner.LatestRecord,
        _ => null
    };

    private static async Task<DataObject?> CreateDragDataAsync(RecordViewModel record)
    {
        if (!record.IsImage) return RecordDragData.CreateText(record.Record.Text ?? string.Empty, record.Record.QqRichText);
        if (string.IsNullOrWhiteSpace(record.ImagePath)) return null;

        BitmapSource? bitmap = null;
        try { bitmap = await ImageLoader.LoadAsync(record.ImagePath, maxEdge: 0); }
        catch (Exception exception) { AppLogger.LogException("拖放图片时读取图像失败", exception); }
        return RecordDragData.CreateImage(record.ImagePath, bitmap);
    }
    private void OnRecordContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        CloseHoverPreview();
        if (sender is not Button button || button.DataContext is not RecordViewModel { IsImage: true } record)
        {
            args.Handled = true;
            return;
        }
        if (button.ContextMenu is null) return;
        button.ContextMenu.DataContext = record;
        _recordContextMenuOpen = true;
    }

    private void OnRecordContextMenuClosed(object sender, RoutedEventArgs args) => _recordContextMenuOpen = false;

    private void BuildMenu()
    {
        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _menu.Items.Add(CommandItem(nameof(MainViewModel.EditLatestImageCommand), "编辑最新图片"));
        _menu.Items.Add(new Separator());
        _menu.Items.Add(CommandItem(nameof(MainViewModel.PauseCommand), headerPath: nameof(MainViewModel.PauseToolTip)));
        _menu.Items.Add(new Separator());
        _menu.Items.Add(CommandItem(nameof(MainViewModel.SettingsCommand), "设置"));
        _menu.Items.Add(CommandItem(nameof(MainViewModel.UpdateCommand), "检查更新"));
        MenuItem clear = CommandItem(nameof(MainViewModel.ClearCommand), "清空全部历史记录…");
        clear.SetResourceReference(Control.ForegroundProperty, "DangerTextBrush");
        _menu.Items.Add(clear);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(exit);
    }

    private static MenuItem CommandItem(string commandPath, string? header = null, string? headerPath = null)
    {
        var item = new MenuItem { Header = header };
        item.SetBinding(MenuItem.CommandProperty, new Binding(commandPath));
        if (headerPath is not null) item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(headerPath));
        return item;
    }

    private void OpenMenu(UIElement target, PlacementMode placement)
    {
        CloseHoverPreview();
        // The menu lives outside the visual tree, so it needs the view model handed to it.
        // Mark it before opening the popup HWND: the owner can deactivate during this transition.
        _menuOpening = true;
        _menu.DataContext = DataContext;
        _menu.PlacementTarget = target;
        _menu.Placement = placement;
        _menu.IsOpen = true;
    }
}
