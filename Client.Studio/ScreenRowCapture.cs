using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class ScreenRowCapture : IDisposable
{
    private Bitmap? bitmap;
    private Graphics? graphics;

    public RgbColor[] Read(Screen screen, int rowPercent, int startPercent, int endPercent, bool reverse)
    {
        var bounds = screen.Bounds;
        int x = (bounds.Width - 1) * startPercent / 100;
        int width = (bounds.Width - 1) * endPercent / 100 - x + 1;
        int y = bounds.Top + (bounds.Height - 1) * rowPercent / 100;
        if (bitmap?.Width != width)
        {
            Dispose();
            bitmap = new Bitmap(width, 1);
            graphics = Graphics.FromImage(bitmap);
        }
        graphics!.CopyFromScreen(bounds.Left + x, y, 0, 0, new Size(width, 1));
        var colors = new RgbColor[Math.Min(512, width)];
        for (int i = 0; i < colors.Length; i++)
        {
            int index = colors.Length == 1 ? 0 : i * (width - 1) / (colors.Length - 1);
            var pixel = bitmap.GetPixel(reverse ? width - 1 - index : index, 0);
            colors[i] = new(pixel.R, pixel.G, pixel.B);
        }
        return colors;
    }

    public void Dispose()
    {
        graphics?.Dispose();
        bitmap?.Dispose();
        graphics = null;
        bitmap = null;
    }
}
