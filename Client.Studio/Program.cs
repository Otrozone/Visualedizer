namespace Visualedizer.WinForms;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(StudioTheme.Read());
        Application.Run(new StudioForm());
    }
}
