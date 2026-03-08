using System.Collections.Specialized;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VXChat.Models;

namespace VXChat.Presentation;

public sealed partial class DockArea : UserControl
{
    private bool _isDragging;
    private double _dragStartX;
    private double _leftWidthAtDragStart;
    private double _rightWidthAtDragStart;
    private bool _rightDockVisible;
    private bool _threadDockAllowed = true;
    private bool _singleTabMode;
    private readonly HashSet<string> _openThreadTabIds = new();

    public DockArea()
    {
        this.InitializeComponent();
        this.DataContextChanged += OnDataContextChanged;

        // Capture UI thread dispatcher for cross-thread ObservableCollection access
        SpaceState.InitDispatcher(DispatcherQueue);

        // Bind timeline ListView directly to the shared ObservableCollection
        TimelineListView.ItemsSource = SpaceState.TimelineItems;
        UpdateTimelineEmptyState();
        SpaceState.TimelineItems.CollectionChanged += OnTimelineCollectionChanged;
    }

    private void OnTimelineCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateTimelineEmptyState();
    }

    private void UpdateTimelineEmptyState()
    {
        TimelineEmptyText.Visibility = SpaceState.TimelineItems.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (args.NewValue is BindableMainModel model)
        {
            model.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(BindableMainModel.SelectedSpace))
                    OnSpaceChanged(model);
                if (e.PropertyName == nameof(BindableMainModel.ActiveTab))
                    UpdateHeaderVisibility(model);
            };
        }
    }

    private void UpdateHeaderVisibility(BindableMainModel model)
    {
        // Only show thread header when threads open in the main area (narrow/mobile layout).
        // On wide desktop/wasm, threads open in the right dock — room header stays.
        if (_threadDockAllowed)
        {
            RoomHeader.Visibility = Visibility.Visible;
            ThreadHeader.Visibility = Visibility.Collapsed;
            return;
        }

        var activeTab = model.ActiveTab;
        bool isThread = false;
        string? threadTitle = null;
        try
        {
            isThread = activeTab is not null && (bool)(activeTab as dynamic).IsThread;
            if (isThread)
                threadTitle = (string?)(activeTab as dynamic).Title;
        }
        catch { }

        if (isThread)
        {
            RoomHeader.Visibility = Visibility.Collapsed;
            ThreadHeader.Visibility = Visibility.Visible;
            ThreadHeaderTitle.Text = threadTitle ?? "";
        }
        else
        {
            RoomHeader.Visibility = Visibility.Visible;
            ThreadHeader.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSpaceChanged(BindableMainModel model)
    {
        // 1. Save current splitter ratio to SpaceState (MainModel reads it on save)
        UpdateSpaceStateSplitterRatio();

        // 2. Clear thread tracking
        _openThreadTabIds.Clear();

        // 3. Force-collapse right dock immediately
        _rightDockVisible = true;
        HideRightDock();

        // 4. After MVUX has finished restoring state, check if we need to show the right dock
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            SyncThreadTabsFromModel(model);
        });
    }

    private void SyncThreadTabsFromModel(BindableMainModel model)
    {
        _openThreadTabIds.Clear();

        if (model.OpenThreadTabs is System.Collections.IEnumerable items)
        {
            foreach (var item in items)
            {
                if (item is TabItem tab)
                    _openThreadTabIds.Add(tab.Id);
            }
        }

        if (_openThreadTabIds.Count > 0 && _threadDockAllowed)
        {
            // Read splitter ratio from SpaceState (MainModel pushed it there during restore)
            var left = SpaceState.SplitterLeftRatio;
            var right = SpaceState.SplitterRightRatio;
            if (left > 0 && right > 0)
                ShowRightDockWithRatio(left, right);
            else
                ShowRightDock();
        }
    }

    /// <summary>
    /// Controls whether the right dock (thread side panel) is allowed to show.
    /// When disallowed, threads still open as tabs in the left dock via OpenThread.
    /// </summary>
    public void SetThreadDockAllowed(bool allowed)
    {
        _threadDockAllowed = allowed;
        if (!allowed && _rightDockVisible)
            HideRightDock();

        // Re-evaluate header visibility when layout mode changes
        if (DataContext is BindableMainModel model)
            UpdateHeaderVisibility(model);
    }

    public void SetSingleTabMode(bool singleTab)
    {
        _singleTabMode = singleTab;
        if (LeftTabStrip is not null)
            LeftTabStrip.Visibility = singleTab ? Visibility.Collapsed : Visibility.Visible;
        if (RightTabStrip is not null)
            RightTabStrip.Visibility = singleTab ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSpaceStateSplitterRatio()
    {
        if (!_rightDockVisible) return;
        var left = LeftDockColumn.ActualWidth;
        var right = RightDockColumn.ActualWidth;
        var total = left + right;
        if (total > 0)
        {
            SpaceState.SplitterLeftRatio = left / total;
            SpaceState.SplitterRightRatio = right / total;
        }
    }

    public void ShowRightDock()
    {
        if (_rightDockVisible) return;
        _rightDockVisible = true;

        LeftDockColumn.Width = new GridLength(1, GridUnitType.Star);
        SplitterColumn.Width = new GridLength(4, GridUnitType.Pixel);
        RightDockColumn.Width = new GridLength(1, GridUnitType.Star);
    }

    private void ShowRightDockWithRatio(double leftRatio, double rightRatio)
    {
        if (_rightDockVisible) return;
        _rightDockVisible = true;

        LeftDockColumn.Width = new GridLength(leftRatio, GridUnitType.Star);
        SplitterColumn.Width = new GridLength(4, GridUnitType.Pixel);
        RightDockColumn.Width = new GridLength(rightRatio, GridUnitType.Star);
    }

    public void HideRightDock()
    {
        if (!_rightDockVisible) return;
        _rightDockVisible = false;

        LeftDockColumn.Width = new GridLength(1, GridUnitType.Star);
        SplitterColumn.Width = new GridLength(0);
        RightDockColumn.Width = new GridLength(0);
    }

    // --- Splitter drag ---

    private void OnSplitterPointerEntered(object sender, PointerRoutedEventArgs e)
    {
#if !__ANDROID__
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
#endif
    }

    private void OnSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging) return;
#if !__ANDROID__
        ProtectedCursor = null;
#endif
    }

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDragging = true;
        _dragStartX = e.GetCurrentPoint(DockGrid).Position.X;

        _leftWidthAtDragStart = LeftDockColumn.ActualWidth;
        _rightWidthAtDragStart = RightDockColumn.ActualWidth;

        ((UIElement)sender).CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;

        var currentX = e.GetCurrentPoint(DockGrid).Position.X;
        var delta = currentX - _dragStartX;

        var newLeft = _leftWidthAtDragStart + delta;
        var newRight = _rightWidthAtDragStart - delta;

        const double minWidth = 200;
        if (newLeft < minWidth || newRight < minWidth) return;

        LeftDockColumn.Width = new GridLength(newLeft, GridUnitType.Pixel);
        RightDockColumn.Width = new GridLength(newRight, GridUnitType.Pixel);

        e.Handled = true;
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;

        ((UIElement)sender).ReleasePointerCapture(e.Pointer);

        var left = LeftDockColumn.ActualWidth;
        var right = RightDockColumn.ActualWidth;
        var total = left + right;
        if (total > 0)
        {
            LeftDockColumn.Width = new GridLength(left / total, GridUnitType.Star);
            RightDockColumn.Width = new GridLength(right / total, GridUnitType.Star);
        }

        // Keep SpaceState in sync so MainModel can persist it
        UpdateSpaceStateSplitterRatio();

#if !__ANDROID__
        ProtectedCursor = null;
#endif
        e.Handled = true;
    }

    // --- Drop on left dock (room drag from room list) ---

    private void OnLeftDockDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (DragState.DraggedRoom is not null)
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link;
    }

    private void OnLeftDockDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (DragState.DraggedRoom is { } room && DataContext is BindableMainModel model)
        {
            model.DockRoom.Execute(room);
            DragState.DraggedRoom = null;
        }
    }

    // --- Tab click handlers ---

    private void OnTabClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TabItem tab && DataContext is BindableMainModel model)
            model.SwitchTab.Execute(tab);
    }

    private void OnTabCloseClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not BindableMainModel model) return;
        var tab = (btn.Tag as TabItem) ?? (btn.DataContext as TabItem);
        if (tab is not null)
            model.CloseTab.Execute(tab);
    }

    private void OnThreadBackClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is BindableMainModel model)
            model.CloseActiveThreadTab.Execute(null);
    }

    private void OnThreadHyperlinkClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || DataContext is not BindableMainModel model) return;
        var dc = fe.DataContext;
        if (dc is null) return;

        if (_threadDockAllowed)
        {
            model.OpenThread.Execute(dc);
            // Extract Id for tracking — works with both raw and bindable types
            try { _openThreadTabIds.Add($"thread-{(string)(dc as dynamic).Id}"); } catch { }
            ShowRightDock();
        }
        else
        {
            model.OpenThreadAsTab.Execute(dc);
        }
    }

    private void OnThreadTabClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TabItem tab && DataContext is BindableMainModel model)
            model.SwitchThreadTab.Execute(tab);
    }

    private async void OnFileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        var dc = fe.Tag ?? fe.DataContext;
        if (dc is null) return;

        string? mediaSourceJson = null;
        string? fileName = null;
        try { mediaSourceJson = (string?)(dc as dynamic).MediaSourceJson; } catch { }
        try { fileName = (string?)(dc as dynamic).FileName; } catch { }

        // Try SDK-based download (handles auth + decryption)
        if (!string.IsNullOrEmpty(mediaSourceJson) && SpaceState.MatrixProvider is { } provider)
        {
            try
            {
                var localPath = await provider.DownloadMediaToFileAsync(mediaSourceJson, fileName);
                if (!string.IsNullOrEmpty(localPath))
                {
                    // WASM returns "browser-download" — file was already downloaded by the browser
                    if (localPath != "browser-download")
                    {
#if __ANDROID__
                        var context = Android.App.Application.Context;
                        var file = new Java.IO.File(localPath);
                        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
                            context, context.PackageName + ".fileprovider", file);
                        var mime = Android.Webkit.MimeTypeMap.Singleton!
                            .GetMimeTypeFromExtension(
                                Android.Webkit.MimeTypeMap.GetFileExtensionFromUrl(localPath))
                            ?? "application/octet-stream";
                        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
                        intent.SetDataAndType(uri, mime);
                        intent.AddFlags(Android.Content.ActivityFlags.GrantReadUriPermission | Android.Content.ActivityFlags.NewTask);
                        context.StartActivity(intent);
#else
                        var psi = new System.Diagnostics.ProcessStartInfo(localPath) { UseShellExecute = true };
                        System.Diagnostics.Process.Start(psi);
#endif
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VXChat] SDK media download failed: {ex.Message}");
            }
        }

        // Fallback: open mxc URL directly (won't work if auth required)
        string? fileUrl = null;
        try { fileUrl = (string?)(dc as dynamic).FileUrl; } catch { }
        if (string.IsNullOrEmpty(fileUrl)) return;

        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(fileUrl));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VXChat] Failed to open file: {ex.Message}");
        }
    }

    private void OnThreadTabCloseClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not BindableMainModel model) return;
        var tab = (btn.Tag as TabItem) ?? (btn.DataContext as TabItem);
        if (tab is not null)
        {
            model.CloseThreadTab.Execute(tab);
            _openThreadTabIds.Remove(tab.Id);
            if (_openThreadTabIds.Count == 0)
                HideRightDock();
        }
    }
}
