using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VXChat.Models;

namespace VXChat.Presentation;

public class EventTemplateSelector : DataTemplateSelector
{
    public DataTemplate? MessageTemplate { get; set; }
    public DataTemplate? StateEventTemplate { get; set; }
    public DataTemplate? FileTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
    {
        if (item is TimelineEvent evt)
        {
            return evt.EventType switch
            {
                TimelineEventType.Message => MessageTemplate,
                TimelineEventType.FileAttachment => FileTemplate,
                _ => StateEventTemplate
            };
        }
        return StateEventTemplate;
    }
}
