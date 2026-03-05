using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VXChat.Models;
using VXChat.Services;

namespace VXChat;

public sealed partial class MainPage : Page
{
    private bool _spSplitterDragging;
    private double _spDragStartX;
    private double _spWidthAtDragStart;

    private AppLayoutMode _currentMode = AppLayoutMode.Wide;
    private bool _layoutInitialized;
    private NarrowPanel _narrowActivePanel = NarrowPanel.Spaces;

    private enum AppLayoutMode { Wide, Medium, Narrow }
    private enum NarrowPanel { Spaces, RoomList, Timeline }

    public MainPage()
    {
        this.InitializeComponent();

        IRoomDataProvider? matrixProvider = null;
#if !__WASM__ && !__ANDROID__
        try
        {
            var homeserver = Environment.GetEnvironmentVariable("MATRIX_HOMESERVER") is { Length: > 0 } h
                ? h : "http://localhost:18018";
            var username = Environment.GetEnvironmentVariable("MATRIX_USERNAME") is { Length: > 0 } u
                ? u : "@tcaadmin:staging.verji.app";
            var password = Environment.GetEnvironmentVariable("MATRIX_PASSWORD") is { Length: > 0 } p
                ? p : "migration-test-1234";

            matrixProvider = new MatrixBridgeService(homeserver, username, password);
            _ = Task.Run(async () =>
            {
                try { await matrixProvider.InitializeAsync(); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Matrix init failed: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Matrix provider creation failed: {ex.Message}");
        }
#endif

        this.DataContext = new BindableMainModel(new MockDataService(), new SettingsService(), matrixProvider);
    }

    // --- Responsive layout ---

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        AppLayoutMode newMode;

        if (width >= 1200)
            newMode = AppLayoutMode.Wide;
        else if (width >= 800)
            newMode = AppLayoutMode.Medium;
        else
            newMode = AppLayoutMode.Narrow;

        if (newMode == _currentMode && _layoutInitialized) return;
        _currentMode = newMode;
        _layoutInitialized = true;
        ApplyLayoutMode();
    }

    private void ApplyLayoutMode()
    {
        switch (_currentMode)
        {
            case AppLayoutMode.Wide:
                ApplyWideLayout();
                break;
            case AppLayoutMode.Medium:
                ApplyMediumLayout();
                break;
            case AppLayoutMode.Narrow:
                ApplyNarrowLayout();
                break;
        }
    }

    private void ApplyWideLayout()
    {
        // All panels visible
        SpacesPanelControl.Visibility = Visibility.Visible;
        SpacesSplitter.Visibility = Visibility.Visible;
        RoomListPanelControl.Visibility = Visibility.Visible;
        RoomListSeparator.Visibility = Visibility.Visible;
        DockAreaControl.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Collapsed;

        SpacesColumn.Width = new GridLength(1, GridUnitType.Auto);
        SpacesColumn.MinWidth = 72;
        SpacesSplitterColumn.Width = new GridLength(4);
        RoomListColumn.Width = new GridLength(260);

        DockAreaControl.SetThreadDockAllowed(true);
        DockAreaControl.SetSingleTabMode(false);
    }

    private void ApplyMediumLayout()
    {
        // All panels visible but no thread side panel
        SpacesPanelControl.Visibility = Visibility.Visible;
        SpacesSplitter.Visibility = Visibility.Visible;
        RoomListPanelControl.Visibility = Visibility.Visible;
        RoomListSeparator.Visibility = Visibility.Visible;
        DockAreaControl.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Collapsed;

        SpacesColumn.Width = new GridLength(1, GridUnitType.Auto);
        SpacesColumn.MinWidth = 72;
        SpacesSplitterColumn.Width = new GridLength(4);
        RoomListColumn.Width = new GridLength(260);

        DockAreaControl.SetThreadDockAllowed(false);
        DockAreaControl.SetSingleTabMode(false);
    }

    private void ApplyNarrowLayout()
    {
        // Single panel mode
        DockAreaControl.SetThreadDockAllowed(false);
        DockAreaControl.SetSingleTabMode(true);
        _narrowActivePanel = NarrowPanel.Spaces;
        ApplyNarrowPanel();
    }

    private void ApplyNarrowPanel()
    {
        BackButton.Visibility = _narrowActivePanel == NarrowPanel.Spaces
            ? Visibility.Collapsed
            : Visibility.Visible;

        switch (_narrowActivePanel)
        {
            case NarrowPanel.Spaces:
                SpacesPanelControl.Visibility = Visibility.Visible;
                SpacesSplitter.Visibility = Visibility.Collapsed;
                RoomListPanelControl.Visibility = Visibility.Collapsed;
                RoomListSeparator.Visibility = Visibility.Collapsed;
                DockAreaControl.Visibility = Visibility.Collapsed;

                SpacesColumn.Width = new GridLength(1, GridUnitType.Star);
                SpacesColumn.MinWidth = 0;
                SpacesSplitterColumn.Width = new GridLength(0);
                RoomListColumn.Width = new GridLength(0);
                break;

            case NarrowPanel.RoomList:
                SpacesPanelControl.Visibility = Visibility.Collapsed;
                SpacesSplitter.Visibility = Visibility.Collapsed;
                RoomListPanelControl.Visibility = Visibility.Visible;
                RoomListSeparator.Visibility = Visibility.Collapsed;
                DockAreaControl.Visibility = Visibility.Collapsed;

                SpacesColumn.Width = new GridLength(0);
                SpacesColumn.MinWidth = 0;
                SpacesSplitterColumn.Width = new GridLength(0);
                RoomListColumn.Width = new GridLength(1, GridUnitType.Star);
                break;

            case NarrowPanel.Timeline:
                SpacesPanelControl.Visibility = Visibility.Collapsed;
                SpacesSplitter.Visibility = Visibility.Collapsed;
                RoomListPanelControl.Visibility = Visibility.Collapsed;
                RoomListSeparator.Visibility = Visibility.Collapsed;
                DockAreaControl.Visibility = Visibility.Visible;

                SpacesColumn.Width = new GridLength(0);
                SpacesColumn.MinWidth = 0;
                SpacesSplitterColumn.Width = new GridLength(0);
                RoomListColumn.Width = new GridLength(0);
                break;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        if (_currentMode != AppLayoutMode.Narrow) return;

        // If viewing a thread tab, close it and return to the room tab first
        if (_narrowActivePanel == NarrowPanel.Timeline && DataContext is BindableMainModel model)
        {
            var activeTab = model.ActiveTab;
            if (activeTab is not null && (bool)(activeTab as dynamic).IsThread)
            {
                model.CloseActiveThreadTab.Execute(null);
                return; // Stay on timeline, now showing the room tab
            }
        }

        _narrowActivePanel = _narrowActivePanel switch
        {
            NarrowPanel.Timeline => NarrowPanel.RoomList,
            NarrowPanel.RoomList => NarrowPanel.Spaces,
            _ => NarrowPanel.Spaces
        };
        ApplyNarrowPanel();
    }

    /// <summary>
    /// Called by child panels when a space is selected in narrow mode.
    /// </summary>
    public void NavigateToRoomList()
    {
        if (_currentMode != AppLayoutMode.Narrow) return;
        _narrowActivePanel = NarrowPanel.RoomList;
        ApplyNarrowPanel();
    }

    /// <summary>
    /// Called by child panels when a room is selected in narrow mode.
    /// </summary>
    public void NavigateToTimeline()
    {
        if (_currentMode != AppLayoutMode.Narrow) return;
        _narrowActivePanel = NarrowPanel.Timeline;
        ApplyNarrowPanel();
    }

    // --- Spaces column splitter ---

    private void OnSpacesSplitterEntered(object sender, PointerRoutedEventArgs e)
    {
#if !__ANDROID__
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
#endif
    }

    private void OnSpacesSplitterExited(object sender, PointerRoutedEventArgs e)
    {
        if (_spSplitterDragging) return;
#if !__ANDROID__
        ProtectedCursor = null;
#endif
    }

    private void OnSpacesSplitterPressed(object sender, PointerRoutedEventArgs e)
    {
        _spSplitterDragging = true;
        _spDragStartX = e.GetCurrentPoint(RootGrid).Position.X;
        _spWidthAtDragStart = SpacesColumn.ActualWidth;
        ((UIElement)sender).CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSpacesSplitterMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_spSplitterDragging) return;

        var currentX = e.GetCurrentPoint(RootGrid).Position.X;
        var newWidth = _spWidthAtDragStart + (currentX - _spDragStartX);

        // Clamp to min/max
        newWidth = Math.Max(newWidth, 72);
        SpacesColumn.Width = new GridLength(newWidth, GridUnitType.Pixel);
        e.Handled = true;
    }

    private void OnSpacesSplitterReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_spSplitterDragging) return;
        _spSplitterDragging = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
#if !__ANDROID__
        ProtectedCursor = null;
#endif
        e.Handled = true;
    }
}
