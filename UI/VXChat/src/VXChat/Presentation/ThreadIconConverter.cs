using Microsoft.UI.Xaml.Data;

namespace VXChat.Presentation;

public class ThreadIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is bool isThread && isThread)
            return "\uE8F2"; // Thread icon
        return "\uE8BD"; // Chat icon
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
