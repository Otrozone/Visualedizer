using System.Security;
using Microsoft.Win32;

namespace Visualedizer.WinForms;

internal static class RecentProject
{
    private const string KeyName = @"HKEY_CURRENT_USER\Software\Visualedizer\Studio";
    private const string ValueName = "LastProject";

    public static string? Read()
    {
        try
        {
            return Registry.GetValue(KeyName, ValueName, null) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    public static void Remember(string path)
    {
        try
        {
            Registry.SetValue(KeyName, ValueName, path, RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Remembering the path is optional. The project is already open or saved.
        }
    }
}
