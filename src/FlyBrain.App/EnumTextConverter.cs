using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace FlyBrain.App;

/// <summary>Shows enum values as words: FollowLatest -> "Follow latest".</summary>
public sealed partial class EnumTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = WordBoundary().Replace(value?.ToString() ?? string.Empty, " $1").ToLowerInvariant();
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex WordBoundary();
}
