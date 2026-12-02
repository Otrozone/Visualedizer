using System.ComponentModel;

namespace Visualedizer.WinForms;

public sealed record Cue(double Time, Guid CollectionId);

public sealed class Timeline : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Duration { get; set; } = 60;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Position { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(Cue Cue, string Name)> Markers { get; set; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Cue? Selected { get; set; }
    public event Action<double>? SeekRequested;
    public event Action<Cue?>? CueSelected;
    public event Action<Cue, double>? CueMoved;
    private const int Gutter = 88;
    private Cue? dragging;
    private double dragTime;
    private int dragStart;
    public Timeline()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(25, 30, 40);
        ForeColor = Color.FromArgb(195, 207, 225);
        AccessibleName = "Cue timeline";
        SetStyle(ControlStyles.ResizeRedraw, true);
    }
    private int Span => Math.Max(1, Width - Gutter - 14);
    private int X(double seconds) => Gutter + (int)(seconds / Math.Max(0.01, Duration) * Span);
    private double Seconds(int x) => Math.Clamp((x - Gutter) / (double)Span, 0, 1) * Duration;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var grid = new Pen(Color.FromArgb(57, 68, 87));
        using var cyan = new SolidBrush(Color.FromArgb(111, 223, 215));
        using var playhead = new Pen(Color.FromArgb(116, 188, 255), 2);
        var g = e.Graphics;
        g.DrawLine(grid, 0, 29, Width, 29);
        g.DrawLine(grid, 0, 74, Width, 74);
        g.DrawLine(grid, Gutter, 0, Gutter, Height);
        TextRenderer.DrawText(g, "TIME", Font, new Point(9, 8), ForeColor);
        TextRenderer.DrawText(g, "LED CUES", Font, new Point(9, 45), ForeColor);
        var ticks = Math.Clamp(Span / 80, 2, 14);
        for (var i = 0; i <= ticks; i++)
        {
            var seconds = Duration * i / ticks;
            int x = X(seconds);
            g.DrawLine(grid, x, 20, x, Height);
            if (i < ticks)
                TextRenderer.DrawText(g, FormatTime(seconds), Font, new Point(x + 3, 4), ForeColor);
        }
        foreach (var (cue, name) in Markers)
        {
            var x = X(ReferenceEquals(cue, dragging) ? dragTime : cue.Time);
            if (x > Width) continue;
            var diamond = new Point[] { new(x, 35), new(x + 6, 42), new(x, 49), new(x - 6, 42) };
            g.FillPolygon(cyan, diamond);
            if (ReferenceEquals(cue, Selected)) g.DrawPolygon(Pens.White, diamond);
            TextRenderer.DrawText(g, name, Font, new Rectangle(x + 8, 39, Math.Max(0, Math.Min(105, Width - x - 8)), 25), ForeColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        g.DrawLine(playhead, X(Position), 23, X(Position), Height);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.X < Gutter - 6) return;
        dragging = e.Y is >= 30 and < 74
            ? Markers.Select(m => m.Cue).Reverse().FirstOrDefault(c => Math.Abs(e.X - X(c.Time)) <= 9)
            : null;
        CueSelected?.Invoke(dragging);
        if (dragging is null) SeekRequested?.Invoke(Seconds(e.X));
        else
        {
            Capture = true;
            dragStart = e.X;
            dragTime = dragging.Time;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging is null) return;
        dragTime = Seconds(e.X);
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (dragging is not { } cue) return;
        dragging = null;
        Capture = false;
        if (Math.Abs(e.X - dragStart) >= 3) CueMoved?.Invoke(cue, Seconds(e.X));
        Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) { dragging = null; Invalidate(); }
    }
    public static string FormatTime(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.f");
}


