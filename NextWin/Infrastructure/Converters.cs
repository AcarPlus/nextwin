using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using NextWin.Models;

namespace NextWin.Infrastructure;

public sealed class StatusBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Gray = B("#6B7280");
    private static readonly SolidColorBrush Blue = B("#4C9AFF");
    private static readonly SolidColorBrush Green = B("#3FB950");
    private static readonly SolidColorBrush Red = B("#F85149");
    private static readonly SolidColorBrush Amber = B("#D29922");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is RunStatus s
            ? s switch
            {
                RunStatus.Running => Blue,
                RunStatus.Succeeded => Green,
                RunStatus.Failed => Red,
                RunStatus.Skipped => Amber,
                RunStatus.Cancelled => Amber,
                _ => Gray
            }
            : Gray;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CategoryNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Loc.Instance["Cat_" + value];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Maps a used-percent to green / amber / red (75 and 90 thresholds).</summary>
public sealed class UsageBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
    private static readonly SolidColorBrush G = B("#3DDC97"), A = B("#FFB84D"), R = B("#FF6B6B");
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double d ? (d >= 90 ? R : d >= 75 ? A : G) : G;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class UpperConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        (value as string ?? "").ToUpper(CultureInfo.CurrentUICulture);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CategoryIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is TaskCategory c
            ? c switch
            {
                TaskCategory.Safety => "", TaskCategory.Update => "", TaskCategory.Repair => "",
                TaskCategory.Disk => "", TaskCategory.Diagnostics => "", _ => ""
            }
            : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
