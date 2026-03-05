using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace VXChat.Presentation;

internal static class VisualTreeExtensions
{
    public static MainPage? FindParentMainPage(this DependencyObject element)
    {
        var current = element;
        while (current != null)
        {
            if (current is MainPage page)
                return page;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
