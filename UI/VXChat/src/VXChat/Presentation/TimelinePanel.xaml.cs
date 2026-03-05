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
        if (sender is Button { Tag: TimelineEvent evt } && DataContext is BindableMainModel model)
        {
            model.OpenThread.Execute(evt);
        }
    }

    private void OnTabClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TabItem tab && DataContext is BindableMainModel model)
        {
            model.SwitchTab.Execute(tab);
        }
    }

    private void OnTabCloseClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TabItem tab } && DataContext is BindableMainModel model)
        {
            model.CloseTab.Execute(tab);
        }
    }
}
