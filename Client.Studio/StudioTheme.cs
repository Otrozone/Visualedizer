using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace Visualedizer.WinForms;

internal sealed class MainMenuRenderer(ToolStripButton ledOutput, Func<bool> isOutputRunning) : ToolStripSystemRenderer
{
    private static readonly Color OutputStoppedBackground = Color.FromArgb(149, 37, 45);
    private static readonly Color OutputRunningBackground = Color.FromArgb(25, 97, 66);
    private static readonly Color ModeBackground = Color.FromArgb(78, 78, 78);

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        if (SystemInformation.HighContrast || e.Item is not ToolStripButton button || !button.Enabled)
        {
            base.OnRenderButtonBackground(e);
            return;
        }

        var bounds = new Rectangle(Point.Empty, button.Size);
        var backgroundColor = button == ledOutput
            ? (isOutputRunning() ? OutputRunningBackground : OutputStoppedBackground)
            : ModeBackground;
        using var background = new SolidBrush(backgroundColor);
        e.Graphics.FillRectangle(background, bounds);

        if (button.Pressed || button.Selected)
        {
            using var overlay = new SolidBrush(button.Pressed ? Color.FromArgb(48, Color.Black) : Color.FromArgb(32, Color.White));
            e.Graphics.FillRectangle(overlay, bounds);
        }

        if (button.Checked)
        {
            bounds.Inflate(-2, -2);
            e.Graphics.DrawRectangle(Pens.White, bounds);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (!SystemInformation.HighContrast && e.Item is ToolStripButton { Enabled: true })
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, Color.White, e.TextFormat);
        else
            base.OnRenderItemText(e);
    }
}

internal static class StudioTheme
{
    private const string SettingsKey = @"HKEY_CURRENT_USER\Software\Visualedizer\Studio";
    private const string ThemeValue = "Theme";

    public static SystemColorMode Read()
    {
        try
        {
            return Registry.GetValue(SettingsKey, ThemeValue, null) as string == "Dark"
                ? SystemColorMode.Dark
                : SystemColorMode.Classic;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return SystemColorMode.Classic;
        }
    }

    public static bool Remember(SystemColorMode mode)
    {
        try
        {
            Registry.SetValue(SettingsKey, ThemeValue, mode == SystemColorMode.Dark ? "Dark" : "Light",
                RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    // WinForms assigns these visual styles when the native handles are created.
    // Refresh the existing handles so a theme change does not recreate any controls.
    internal static void RefreshNativeControls(Control control)
    {
        if (control.IsHandleCreated)
        {
            bool dark = Application.IsDarkModeEnabled;
            string? explorerTheme = dark ? "DarkMode_Explorer" : null;
            switch (control)
            {
                case Form:
                    const int immersiveDarkMode = 20;
                    int enabled = dark ? 1 : 0;
                    DwmSetWindowAttribute(control.Handle, immersiveDarkMode, in enabled, sizeof(int));
                    break;
                case TabControl:
                    SetWindowTheme(control.Handle, null, dark ? "DarkMode::FileExplorerBannerContainer" : null);
                    var overflow = FindWindowEx(control.Handle, 0, "msctls_updown32", null);
                    if (overflow != 0) SetWindowTheme(overflow, explorerTheme, null);
                    break;
                case ComboBox:
                    SetWindowTheme(control.Handle, dark ? "DarkMode_CFD" : null, null);
                    var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
                    if (GetComboBoxInfo(control.Handle, ref info) && info.List != 0)
                        SetWindowTheme(info.List, explorerTheme, null);
                    break;
                case TreeView or ScrollBar:
                    SetWindowTheme(control.Handle, explorerTheme, null);
                    break;
            }
        }

        foreach (Control child in control.Controls) RefreshNativeControls(child);
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(nint window, string? appName, string? classList);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(nint window, ref ComboBoxInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        public int Size;
        public NativeRect ItemBounds;
        public NativeRect ButtonBounds;
        public int ButtonState;
        public nint Combo;
        public nint Edit;
        public nint List;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
