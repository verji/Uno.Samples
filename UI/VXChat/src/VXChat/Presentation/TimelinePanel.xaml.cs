using Microsoft.UI.Xaml.Controls;
using VXChat.Models;

namespace VXChat.Presentation;

public sealed partial class TimelinePanel : UserControl
{
    public TimelinePanel()
    {
        this.InitializeComponent();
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
