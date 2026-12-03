using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace Visualedizer.WinForms;

internal readonly record struct LiveAudioRange(decimal LowPercent, decimal MaxPercent)
{
    public const decimal Step = 0.1m;

    public double Map(double input)
    {
        double low = (double)(LowPercent / 100);
        double max = (double)(MaxPercent / 100);
        return Math.Clamp((input - low) / (max - low), 0, 1);
    }
}

internal static class LiveAudioRangePreferences
{
    private const string SettingsKey = @"Software\Visualedizer\Studio";
    private const string ValuePrefix = "LiveAudioRange.";

    public static LiveAudioRange Read(string band)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (key?.GetValue(ValuePrefix + band) is string[] { Length: 2 } values &&
                TryReadPercent(values[0], out decimal low) && TryReadPercent(values[1], out decimal max) &&
                low >= 0 && max <= 100 && max - low >= LiveAudioRange.Step)
            {
                return new(low, max);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Studio can use the default ranges without access to user preferences.
        }
        return new(0, 100);
    }

    public static void Save(string band, LiveAudioRange range)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsKey);
            string[] values = [range.LowPercent.ToString(CultureInfo.InvariantCulture), range.MaxPercent.ToString(CultureInfo.InvariantCulture)];
            key.SetValue(ValuePrefix + band, values, RegistryValueKind.MultiString);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Live capture works without saving user preferences.
        }
    }

    private static bool TryReadPercent(string value, out decimal percent) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out percent) &&
        percent == decimal.Round(percent, 1);
}
