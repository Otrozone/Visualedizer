namespace Visualedizer.WinForms;

internal sealed class LedOutputPreview : Panel
{
    public LedOutputPreview()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }
}
