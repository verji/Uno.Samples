using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VXChat.Models;
using VXChat.Presentation;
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

    /// <summary>
    /// Static reference so Android Activity can invoke back navigation.
    /// </summary>
    internal static MainPage? Current { get; private set; }

    /// <summary>
    /// Returns true if back was handled (should not finish activity).
    /// </summary>
    internal bool TryGoBack()
    {
        if (_webViewVisible) { HideWebView(); return true; }
        if (_currentMode == AppLayoutMode.Narrow && _narrowActivePanel != NarrowPanel.Spaces)
        {
            GoBack();
            return true;
        }
        return false;
    }

    public MainPage()
    {
        this.InitializeComponent();
        Current = this;

        // Handle system back button (browser back, etc.) — Android uses OnBackPressedDispatcher instead
        var nav = Windows.UI.Core.SystemNavigationManager.GetForCurrentView();
        nav.BackRequested += OnSystemBackRequested;

        IRoomDataProvider? matrixProvider = null;

#if __ANDROID__
        var homeserver = "http://10.0.2.2:18018"; // Android emulator → host localhost
#else
        var homeserver = "http://localhost:18018";
#endif
        SpaceState.HomeserverUrl = homeserver;
        var username = "@tcaadmin:staging.verji.app";
        var password = "migration-test-1234";
#if !__WASM__
        try
        {
#if __ANDROID__
            Android.Util.Log.Info("VXChat", $"Creating MatrixBridgeService for {homeserver}");
#endif
            Console.WriteLine($"[VXChat] Creating MatrixBridgeService for {homeserver}");
            homeserver = Environment.GetEnvironmentVariable("MATRIX_HOMESERVER") is { Length: > 0 } h
                ? h : homeserver;
            username = Environment.GetEnvironmentVariable("MATRIX_USERNAME") is { Length: > 0 } u
                ? u : username;
            password = Environment.GetEnvironmentVariable("MATRIX_PASSWORD") is { Length: > 0 } p
                ? p : password;
            SpaceState.HomeserverUrl = homeserver;

            matrixProvider = new MatrixBridgeService(homeserver, username, password);
#if __ANDROID__
            Android.Util.Log.Info("VXChat", "MatrixBridgeService created, starting init...");
#endif
            matrixProvider.RecoveryKeyRequired += () => PromptForRecoveryKey();
            _ = Task.Run(async () =>
            {
                try
                {
#if __ANDROID__
                    Android.Util.Log.Info("VXChat", $"Matrix init starting, homeserver={homeserver}");
#endif
                    await matrixProvider.InitializeAsync();
#if __ANDROID__
                    Android.Util.Log.Info("VXChat", "Matrix init complete!");
#endif
                }
                catch (Exception ex)
                {
#if __ANDROID__
                    var fullMsg = ex.ToString();
                    if (ex.InnerException is { } inner)
                        fullMsg += $"\n--- Inner: {inner.GetType().Name}: {inner.Message}\n{inner.StackTrace}";
                    Android.Util.Log.Error("VXChat", fullMsg);
#endif
                    Console.WriteLine($"[VXChat] Matrix init failed: {ex.GetType().Name}: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
#if __ANDROID__
            Android.Util.Log.Error("VXChat", $"Matrix provider creation failed: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
#endif
            Console.WriteLine($"[VXChat] Matrix provider creation failed: {ex.GetType().Name}: {ex.Message}");
        }
#elif __WASM__
        try
        {
            Console.WriteLine("[VXChat] Creating WASM Matrix provider...");
            matrixProvider = new WasmMatrixBridgeService(homeserver, username, password);
            matrixProvider.RecoveryKeyRequired += () => PromptForRecoveryKey();
            _ = Task.Run(async () =>
            {
                try
                {
                    Console.WriteLine("[VXChat] Starting WASM Matrix init...");
                    await matrixProvider.InitializeAsync();
                    Console.WriteLine("[VXChat] WASM Matrix init complete!");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[VXChat] WASM Matrix init failed: {ex.GetType().Name}: {ex.Message}");
                    Console.WriteLine($"[VXChat] Stack: {ex.StackTrace}");
                }
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VXChat] WASM Matrix provider creation failed: {ex.Message}");
        }
#endif

        SpaceState.MatrixProvider = matrixProvider;
        this.DataContext = new BindableMainModel(new MockDataService(), new SettingsService(), matrixProvider);
    }

    private async Task<string?> PromptForRecoveryKey()
    {
        var tcs = new TaskCompletionSource<string?>();

        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var input = new TextBox
                {
                    PlaceholderText = "Enter your recovery key (e.g. EsTV j9hC ...)",
                    AcceptsReturn = false,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas, monospace"),
                    FontSize = 13
                };

                var dialog = new ContentDialog
                {
                    Title = "Recovery Key Required",
                    Content = new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "A key backup exists on the server. Enter your recovery key to decrypt old messages.",
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                                    Microsoft.UI.Colors.LightGray)
                            },
                            input
                        }
                    },
                    PrimaryButtonText = "Recover",
                    CloseButtonText = "Skip",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot
                };

                var result = await dialog.ShowAsync();
                tcs.TrySetResult(result == ContentDialogResult.Primary ? input.Text : null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VXChat] Recovery dialog error: {ex.Message}");
                tcs.TrySetResult(null);
            }
        });

        return await tcs.Task;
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

    private void OnSystemBackRequested(object? sender, Windows.UI.Core.BackRequestedEventArgs e)
    {
        if (_webViewVisible)
        {
            HideWebView();
            e.Handled = true;
            return;
        }

        if (_currentMode == AppLayoutMode.Narrow && _narrowActivePanel != NarrowPanel.Spaces)
        {
            GoBack();
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        if (_currentMode != AppLayoutMode.Narrow) return;
        GoBack();
    }

    private void GoBack()
    {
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

    // --- WebView ---

    private bool _webViewVisible;

    public void ShowWebView(string url)
    {
        _webViewVisible = true;
#if __WASM__
        // Uno's WebView2 on WASM doesn't create a real iframe — inject one directly
        ShowWasmIframe(url);
#else
        WebViewControl.Source = new Uri(url);
        WebViewControl.Visibility = Visibility.Visible;
#endif
        RoomListPanelControl.Visibility = Visibility.Collapsed;
        RoomListSeparator.Visibility = Visibility.Collapsed;
        DockAreaControl.Visibility = Visibility.Collapsed;
    }

    public void HideWebView()
    {
        if (!_webViewVisible) return;
        _webViewVisible = false;
#if __WASM__
        HideWasmIframe();
#else
        WebViewControl.Visibility = Visibility.Collapsed;
        WebViewControl.Source = new Uri("about:blank");
#endif
        ApplyLayoutMode(); // restore normal layout
    }

#if __WASM__
    private void ShowWasmIframe(string url)
    {
        var escapedUrl = url.Replace("'", "\\'");
        Uno.Foundation.WebAssemblyRuntime.InvokeJS($@"
            (function() {{
                var existing = document.getElementById('vxchat-webview-iframe');
                if (existing) existing.remove();

                var iframe = document.createElement('iframe');
                iframe.id = 'vxchat-webview-iframe';
                iframe.src = '{escapedUrl}';
                iframe.credentialless = true;
                iframe.style.cssText = 'position:fixed; top:0; right:0; bottom:0; border:none; z-index:9999; background:white;';

                // Position: match columns 2+3 (room list + dock area)
                // We'll set left offset after the spaces panel
                var unoRoot = document.querySelector('#uno-body') || document.body;
                unoRoot.appendChild(iframe);

                // Resize to fill the right portion (after spaces panel)
                function resizeIframe() {{
                    // Find the spaces panel width by reading the first grid column
                    var spacesEl = document.querySelector('[class*=""spacespanel""]');
                    var leftOffset = spacesEl ? (spacesEl.getBoundingClientRect().right + 4) : 200;
                    iframe.style.left = leftOffset + 'px';
                    iframe.style.width = (window.innerWidth - leftOffset) + 'px';
                    iframe.style.height = window.innerHeight + 'px';
                }}
                resizeIframe();
                window.addEventListener('resize', resizeIframe);
                iframe._resizeHandler = resizeIframe;
            }})();
        ");
    }

    private void HideWasmIframe()
    {
        Uno.Foundation.WebAssemblyRuntime.InvokeJS(@"
            (function() {
                var iframe = document.getElementById('vxchat-webview-iframe');
                if (iframe) {
                    if (iframe._resizeHandler) window.removeEventListener('resize', iframe._resizeHandler);
                    iframe.remove();
                }
            })();
        ");
    }
#endif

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
