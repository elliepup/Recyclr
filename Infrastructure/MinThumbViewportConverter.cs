using System.Globalization;
using System.Windows.Data;

namespace Recyclr.Infrastructure;

/// <summary>
/// WPF's Track ignores Thumb.MinHeight, so with thousands of rows the thumb shrinks
/// to a sliver. Inflate the viewport the Track sees just enough to keep the thumb grabbable.
/// Values: [viewportSize, minimum, maximum, trackLength]; parameter: min thumb length.
/// </summary>
public sealed class MinThumbViewportConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 4
            || values[0] is not double viewport
            || values[1] is not double min
            || values[2] is not double max
            || values[3] is not double track)
            return double.NaN;

        var minThumb = double.Parse((string)parameter, CultureInfo.InvariantCulture);
        var range = max - min;
        if (range <= 0 || track <= minThumb) return viewport;

        var thumb = track * viewport / (range + viewport);
        if (thumb >= minThumb) return viewport;
        return minThumb * range / (track - minThumb);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
