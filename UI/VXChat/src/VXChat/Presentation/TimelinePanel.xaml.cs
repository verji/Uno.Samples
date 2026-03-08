using System.Collections.Specialized;
using Microsoft.UI.Xaml.Controls;
using VXChat.Models;

namespace VXChat.Presentation;

public sealed partial class TimelinePanel : UserControl
{
    public TimelinePanel()
    {
        this.InitializeComponent();

        // Bind ListView directly to the shared ObservableCollection
        TimelineListView.ItemsSource = SpaceState.TimelineItems;

        // Toggle empty-state text based on collection contents
        UpdateEmptyState();
        SpaceState.TimelineItems.CollectionChanged += OnTimelineCollectionChanged;
    }

    private void OnTimelineCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        TimelineEmptyText.Visibility = SpaceState.TimelineItems.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void OnFileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        var dc = fe.Tag ?? fe.DataContext;
        if (dc is null) return;

        string? fileUrl = null;
        try { fileUrl = (string?)(dc as dynamic).FileUrl; } catch { }

        if (string.IsNullOrEmpty(fileUrl)) return;

        var url = fileUrl;
        if (url.StartsWith("mxc://") && SpaceState.HomeserverUrl is { } hs)
        {
            var mxcPath = url["mxc://".Length..];
            url = $"{hs.TrimEnd('/')}/_matrix/media/v3/download/{mxcPath}";
        }

        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VXChat] Failed to open file: {ex.Message}");
        }
    }

    private void OnThreadClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not BindableMainModel model) return;
        var evt = (btn.Tag as TimelineEvent) ?? (btn.DataContext as TimelineEvent);
        if (evt is not null)
            model.OpenThread.Execute(evt);
    }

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
}
