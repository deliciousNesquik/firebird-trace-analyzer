using System.Globalization;
using Avalonia.Data.Converters;

namespace FirebirdTraceAnalyzer.Converters;

/// <summary>
/// Форматирует длительность в миллисекундах (int/long) в компактную человекочитаемую строку:
/// "740ms", "5s 900ms", "3m 32s", "1h 4m". null / отрицательное → пустая строка.
/// </summary>
public sealed class DurationConverter : IValueConverter
{
    public static readonly DurationConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        long? ms = value switch
        {
            int i => i,
            long l => l,
            _ => null,
        };

        if (ms is not { } d || d < 0)
            return string.Empty;

        if (d < 1000)
            return $"{d}ms";

        if (d < 60_000)
        {
            var seconds = d / 1000;
            var remainder = d % 1000;
            return remainder > 0 ? $"{seconds}s {remainder}ms" : $"{seconds}s";
        }

        if (d < 3_600_000)
        {
            var minutes = d / 60_000;
            var remainderSeconds = d % 60_000 / 1000;
            return remainderSeconds > 0 ? $"{minutes}m {remainderSeconds}s" : $"{minutes}m";
        }

        var hours = d / 3_600_000;
        var remainderMinutes = d % 3_600_000 / 60_000;
        return remainderMinutes > 0 ? $"{hours}h {remainderMinutes}m" : $"{hours}h";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
