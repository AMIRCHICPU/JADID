using System.Globalization;
using System.Text;

namespace ParvazDM.Presentation.Localization;

/// <summary>Human readable sizes, speeds and durations in the current language.</summary>
public static class Formatter
{
    private const string PersianDigits = "۰۱۲۳۴۵۶۷۸۹";

    /// <summary>Replace ASCII digits with Persian ones and '.' between digits with the Persian decimal separator.</summary>
    public static string LocalizeDigits(string text, bool persian)
    {
        if (!persian || string.IsNullOrEmpty(text)) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9') sb.Append(PersianDigits[c - '0']);
            else if (c == '.' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1])) sb.Append('٫');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Bytes(long bytes, Strings s)
    {
        if (bytes < 0) return s.SizeUnknown;
        string[] units = [s.UnitB, s.UnitKB, s.UnitMB, s.UnitGB, s.UnitTB];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        string number = unit == 0 ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture);
        return LocalizeDigits(number, s.IsRtl) + " " + units[unit];
    }

    public static string Speed(double bytesPerSecond, Strings s) =>
        bytesPerSecond < 1 ? s.NotAvailable : string.Format(CultureInfo.InvariantCulture, s.SpeedFormat, Bytes((long)bytesPerSecond, s));

    public static string Duration(TimeSpan? span, Strings s)
    {
        if (span is not { } t || t < TimeSpan.Zero) return s.NotAvailable;
        string text = t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
        return LocalizeDigits(text, s.IsRtl);
    }

    public static string Percent(double fraction, Strings s)
    {
        string n = Math.Clamp(fraction * 100, 0, 100).ToString(fraction >= 0.995 || fraction < 0.1 ? "0" : "0.0", CultureInfo.InvariantCulture);
        return s.IsRtl ? LocalizeDigits(n, true) + "٪" : n + "%";
    }

    public static string Number(long value, Strings s) => LocalizeDigits(value.ToString(CultureInfo.InvariantCulture), s.IsRtl);

    public static string Date(DateTimeOffset? value, Strings s)
    {
        if (value is not { } v) return s.NotAvailable;
        var local = v.ToLocalTime();
        if (s.IsRtl)
        {
            var pc = new PersianCalendar();
            string text = $"{pc.GetYear(local.DateTime)}/{pc.GetMonth(local.DateTime):00}/{pc.GetDayOfMonth(local.DateTime):00} {local:HH:mm}";
            return LocalizeDigits(text, true);
        }
        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
