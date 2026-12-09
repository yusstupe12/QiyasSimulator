using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Utilities;

namespace QiyasSimulator.App.Converters;

public sealed class ArabicDigitsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null) return string.Empty;
        if (value is DateTime dt) return ArabicDigits.FormatDateTime(dt);
        if (value is double d)
        {
            string fmt = parameter as string ?? "F1";
            return ArabicDigits.Convert(d.ToString(fmt, CultureInfo.InvariantCulture));
        }
        return ArabicDigits.Convert(value.ToString());
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null) return Binding.DoNothing;
        string ascii = ArabicDigits.ToAscii(value.ToString()).Trim();
        if (targetType == typeof(int) || targetType == typeof(int?))
            return int.TryParse(ascii, out int i) ? i : Binding.DoNothing;
        if (targetType == typeof(double) || targetType == typeof(double?))
            return double.TryParse(ascii, CultureInfo.InvariantCulture, out double d) ? d : Binding.DoNothing;
        return ascii;
    }
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase))
            flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasText = value is string s && !string.IsNullOrWhiteSpace(s);
        if (parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase))
            hasText = !hasText;
        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isNotNull = value is not null;
        if (parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase))
            isNotNull = !isNotNull;
        return isNotNull ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PathToBitmapImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string rawPath || string.IsNullOrWhiteSpace(rawPath))
            return null;

        string fullPath = Path.IsPathRooted(rawPath)
            ? rawPath
            : Path.Combine(AppContext.BaseDirectory, rawPath);

        if (!File.Exists(fullPath))
        {
            string trimmed = rawPath.TrimStart('\\', '/');
            if (trimmed.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[5..];
            }

            string sharedAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QiyasSimulator",
                "Data",
                trimmed);

            string localAlt = Path.Combine(AppContext.BaseDirectory, "Data", trimmed);

            if (File.Exists(sharedAppData)) fullPath = sharedAppData;
            else if (File.Exists(localAlt)) fullPath = localAlt;
            else return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ExamModeToArabicConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ExamMode mode
            ? mode == ExamMode.StrictHallSimulation ? "محاكاة حقيقية" : "تدريب"
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EqualityToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not null && parameter is not null &&
        string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && parameter is not null ? parameter.ToString()! : Binding.DoNothing;
}

public sealed class BoolToFlagFillConverter : IValueConverter
{
    private static readonly SolidColorBrush FlagBlue = new(Color.FromRgb(0x2B, 0x6C, 0xB0));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? FlagBlue : Brushes.Transparent;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToFlagStrokeConverter : IValueConverter
{
    private static readonly SolidColorBrush FlagBlue = new(Color.FromRgb(0x2B, 0x6C, 0xB0));
    private static readonly SolidColorBrush FaintGray = new(Color.FromRgb(0xB0, 0xBE, 0xC5));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? FlagBlue : FaintGray;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
