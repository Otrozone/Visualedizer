using System.Globalization;
using System.Security;
using Microsoft.Win32;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal static class LiveAudioRangePreferences
{
    private const string SettingsKey = @"Software\Visualedizer\Studio";
    private const string ValuePrefix = "LiveAudioRange.";

    public static LiveInputSettings ReadDefaults() => new()
    {
        Rms = Read("RMS"), Bass = Read("Bass"), Mid = Read("Mid"), Treble = Read("Treble")
    };

    private static LiveAudioRange Read(string band)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (key?.GetValue(ValuePrefix + band) is string[] { Length: 2 } values &&
                TryReadPercent(values[0], out decimal low) && TryReadPercent(values[1], out decimal max))
            {
                var range = new LiveAudioRange(low, max);
                if (range.IsValid()) return range;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Studio can use the default ranges without access to user preferences.
        }
        return new(0, 100);
    }

    private static bool TryReadPercent(string value, out decimal percent) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out percent);
}
