using System.ComponentModel;
using System.Drawing.Drawing2D;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class Timeline : Control
{
    private const int Gutter = 88;
    private const int DurationTop = 53;
    private const int DurationHeight = 18;
    private const int ResizeGrip = 5;
    private const int SnapRadius = 8;
    private const double ZoomFactor = 1.25;
    private enum CueDragPart { None, Point, Body, Start, End }
    private sealed record CueDrag(Cue Original, Cue Preview, CueDragPart Part, int StartX, double? SnapTarget = null);

    private double duration = 60;
    private double position;
    private double viewStart;
    private double visibleDuration = 60;
    private bool followPlayhead;
    private CueDrag? dragging;
    private bool panning;
    private int panStartX;
    private double panStartTime;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Duration
    {
        get => duration;
        set
        {
            if (!double.IsFinite(value) || value <= 0 || value == duration) return;
            if (IsDragging) Capture = false;
            bool fitted = visibleDuration == duration;
            duration = value;
            SetViewport(viewStart, fitted ? duration : visibleDuration);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Position
    {
        get => position;
        set
        {
            if (position == value) return;
            position = value;
            FollowPosition();
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool FollowPlayhead
    {
        get => followPlayhead;
        set
        {
            followPlayhead = value;
            FollowPosition();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SnapEnabled { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool BeatSnapEnabled { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<(Cue Cue, string Name)> Markers { get; set; } = [];
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Cue? Selected { get; set; }
    public event Action<double>? SeekRequested;
    public event Action<Cue?>? CueSelected;
    public event Action<Cue>? CueChanged;

    public Timeline()
    {
        DoubleBuffered = true;
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        AccessibleName = "Cue timeline";
        SetStyle(ControlStyles.ResizeRedraw, true);
    }
    private int Span => Math.Max(1, ClientSize.Width - Gutter - 14);
    private double ViewEnd => viewStart == duration - visibleDuration ? duration : viewStart + visibleDuration;
    private bool IsDragging => panning || dragging is not null;
    private bool IsVisibleTime(double seconds) => seconds >= viewStart && seconds <= Math.BitIncrement(ViewEnd);
    private double FractionAt(int x) => Math.Clamp((x - Gutter) / (double)Span, 0, 1);
    private int X(double seconds) => Gutter + (int)Math.Round((seconds - viewStart) / visibleDuration * Span);
    private double Seconds(int x) => x >= Gutter + Span ? ViewEnd : viewStart + FractionAt(x) * visibleDuration;

    public void FitToDuration()
    {
        if (IsDragging) Capture = false;
        SetViewport(0, duration);
    }

    public void ZoomIn() => Zoom(1, 0.5);
    public void ZoomOut() => Zoom(-1, 0.5);

    private void Zoom(double steps, double anchor)
    {
        if (IsDragging) return;
        double length = ClampVisibleDuration(visibleDuration * Math.Pow(ZoomFactor, -steps));
        SetViewport(viewStart + anchor * (visibleDuration - length), length);
    }

    private double ClampVisibleDuration(double length) => Math.Clamp(length, Math.Min(1, duration), duration);

    private void SetViewport(double start, double length)
    {
        visibleDuration = ClampVisibleDuration(length);
        viewStart = Math.Clamp(start, 0, duration - visibleDuration);
        Invalidate();
    }

    private void FollowPosition()
    {
        if (!followPlayhead || IsDragging || IsVisibleTime(position)) return;
        SetViewport(position < viewStart ? position : position - visibleDuration, visibleDuration);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var grid = new Pen(SystemColors.ControlDark);
        using var marker = new SolidBrush(Application.IsDarkModeEnabled ? Color.MediumTurquoise : Color.Teal);
        using var selected = new Pen(ForeColor);
        using var durationBrush = new SolidBrush(SystemColors.Highlight);
        using var playhead = new Pen(SystemColors.Highlight, 2);
        var g = e.Graphics;
        g.DrawLine(grid, 0, 29, Width, 29);
        g.DrawLine(grid, 0, 74, Width, 74);
        g.DrawLine(grid, Gutter, 0, Gutter, Height);
        TextRenderer.DrawText(g, "TIME", Font, new Point(9, 8), ForeColor);
        TextRenderer.DrawText(g, "LED CUES", Font, new Point(9, 45), ForeColor);
        DrawAudioAnalysisLabels(g, grid);
        if (ClientSize.Width <= Gutter) return;

        var viewport = g.Save();
        g.SetClip(new Rectangle(Gutter, 0, ClientSize.Width - Gutter, Height), CombineMode.Intersect);
        var tickStep = TickStep();
        for (double index = Math.Ceiling(viewStart / tickStep); index * tickStep <= Math.BitIncrement(ViewEnd); index++)
        {
            double seconds = index * tickStep;
            int x = X(seconds);
            g.DrawLine(grid, x, 20, x, Height);
            string label = tickStep < 0.1 ? TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff") : FormatTime(seconds);
            if (x + 3 + TextRenderer.MeasureText(label, Font).Width <= ClientSize.Width)
                TextRenderer.DrawText(g, label, Font, new Point(x + 3, 4), ForeColor, TextFormatFlags.PreserveGraphicsClipping);
        }
        foreach (var (saved, name) in Markers)
        {
            var cue = dragging is { } drag && drag.Original.Id == saved.Id ? drag.Preview : saved;
            if (cue.EndTime is double end)
            {
                if (DurationBounds(cue.Time, end) is not { } bounds) continue;
                g.FillRectangle(durationBrush, bounds);
                if (cue.Id == Selected?.Id)
                    g.DrawRectangle(selected, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                if (bounds.Width > 12)
                    TextRenderer.DrawText(g, name, Font, Rectangle.Inflate(bounds, -4, 0), SystemColors.HighlightText,
                        TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.PreserveGraphicsClipping);
                continue;
            }
            if (!IsVisibleTime(cue.Time)) continue;
            int x = X(cue.Time);
            var diamond = new Point[] { new(x, 35), new(x + 6, 42), new(x, 49), new(x - 6, 42) };
            g.FillPolygon(marker, diamond);
            if (cue.Id == Selected?.Id) g.DrawPolygon(selected, diamond);
            TextRenderer.DrawText(g, name, Font, new Rectangle(x + 8, 31, Math.Max(0, Math.Min(105, Width - x - 8)), 21), ForeColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.PreserveGraphicsClipping);
        }
        DrawAudioAnalysis(g);
        if (IsVisibleTime(position))
            g.DrawLine(playhead, X(position), 23, X(position), Height);
        if (dragging?.SnapTarget is double target)
        {
            using var guide = new Pen(ForeColor) { DashStyle = DashStyle.Dash };
            g.DrawLine(guide, X(target), 20, X(target), 74);
        }
        g.Restore(viewport);
    }

    private Rectangle? DurationBounds(double start, double end)
    {
        if (end < viewStart || start > ViewEnd) return null;
        int left = X(Math.Max(start, viewStart));
        int right = X(Math.Min(end, ViewEnd));
        int width = Math.Min(Span, Math.Max(2 * ResizeGrip + 5, right - left));
        return new Rectangle(Math.Min(left, Gutter + Span - width), DurationTop, width, DurationHeight);
    }

    private (Cue? Cue, CueDragPart Part) HitCue(Point point)
    {
        for (int i = Markers.Count - 1; i >= 0; i--)
        {
            var cue = Markers[i].Cue;
            if (cue.EndTime is not double end)
            {
                if (point.Y is >= 30 and < DurationTop && IsVisibleTime(cue.Time) && Math.Abs(point.X - X(cue.Time)) <= 9)
                    return (cue, CueDragPart.Point);
                continue;
            }
            if (DurationBounds(cue.Time, end) is not { } bounds || point.Y < bounds.Top || point.Y >= bounds.Bottom)
                continue;

            var left = IsVisibleTime(cue.Time) ? Math.Abs(point.X - bounds.Left) : int.MaxValue;
            var right = IsVisibleTime(end) ? Math.Abs(point.X - (bounds.Right - 1)) : int.MaxValue;
            if (left <= ResizeGrip && left <= right) return (cue, CueDragPart.Start);
            if (right <= ResizeGrip) return (cue, CueDragPart.End);
            if (bounds.Contains(point)) return (cue, CueDragPart.Body);
        }
        return (null, CueDragPart.None);
    }

    private double? FindSnapTarget(Guid cueId, double time, double min, double max)
    {
        double? nearest = FindBeatSnapTarget(time, Math.Max(min, viewStart), Math.Min(max, Math.BitIncrement(ViewEnd)));
        if (!SnapEnabled) return nearest;

        double distanceLimit = nearest is double beat ? Math.Abs(beat - time) : SnapRadius * visibleDuration / Span;
        void Check(double target)
        {
            if (target < min || target > max || !IsVisibleTime(target)) return;
            double distance = Math.Abs(target - time);
            if (distance > distanceLimit || (nearest is not null && distance == distanceLimit)) return;
            nearest = target;
            distanceLimit = distance;
        }

        Check(position);
        foreach (var (cue, _) in Markers)
        {
            if (cue.Id == cueId) continue;
            Check(cue.Time);
            if (cue.EndTime is double end) Check(end);
        }
        return nearest;
    }

    private Cue PreviewDrag(CueDrag drag, int x, out double? snapTarget)
    {
        var cue = drag.Original;
        snapTarget = null;
        if (x == drag.StartX) return cue;
        bool snap = (SnapEnabled || BeatSnapEnabled) && x >= Gutter && x <= Gutter + Span;
        if (drag.Part == CueDragPart.Point)
        {
            double time = Seconds(x);
            if (snap) snapTarget = FindSnapTarget(cue.Id, time, 0, duration);
            return cue with { Time = snapTarget ?? time };
        }

        var end = cue.EndTime!.Value;
        double delta = (x - drag.StartX) * visibleDuration / Span;
        if (drag.Part == CueDragPart.Body)
            return MoveDurationCue(cue, end, delta, snap, out snapTarget);

        var endpoint = drag.Part == CueDragPart.Start ? cue.Time : end;
        double at = x <= Gutter ? viewStart : x >= Gutter + Span ? ViewEnd
            : endpoint + delta;
        var minimum = Math.Min(0.001, end - cue.Time);
        if (drag.Part == CueDragPart.Start)
        {
            var latestStart = Math.Min(duration, Math.Min(end - minimum, Math.BitDecrement(end)));
            if (snap) snapTarget = FindSnapTarget(cue.Id, at, 0, latestStart);
            return cue with { Time = snapTarget ?? Math.Clamp(at, 0, latestStart) };
        }

        var earliestEnd = Math.Min(duration, Math.Min(end, Math.Max(cue.Time + minimum, Math.BitIncrement(cue.Time))));
        if (snap) snapTarget = FindSnapTarget(cue.Id, at, earliestEnd, duration);
        return cue with { EndTime = snapTarget ?? Math.Clamp(at, earliestEnd, duration) };
    }

    private Cue MoveDurationCue(Cue cue, double end, double delta, bool snap, out double? snapTarget)
    {
        snapTarget = null;
        double rightLimit = Math.Max(end, duration);
        double shift = Math.Clamp(delta, -cue.Time, rightLimit - end);
        double movedStart = cue.Time + shift;
        double movedEnd = Math.Min(end + shift, rightLimit);
        if (snap)
        {
            double length = end - cue.Time;
            double wantedStart = cue.Time + delta;
            double wantedEnd = end + delta;
            double? startTarget = FindSnapTarget(cue.Id, wantedStart, 0, rightLimit - length);
            double? endTarget = FindSnapTarget(cue.Id, wantedEnd, length, rightLimit);
            if (endTarget is double right && (startTarget is null || Math.Abs(right - wantedEnd) < Math.Abs(startTarget.Value - wantedStart)))
            {
                movedStart = right - length;
                movedEnd = right;
                snapTarget = right;
            }
            else if (startTarget is double left)
            {
                movedStart = left;
                movedEnd = Math.Min(left + length, rightLimit);
                snapTarget = left;
            }
        }
        if (movedEnd > movedStart) return cue with { Time = movedStart, EndTime = movedEnd };
        snapTarget = null;
        return cue;
    }

    private void SetCueCursor(CueDragPart part) => Cursor = part switch
    {
        CueDragPart.Start or CueDragPart.End => Cursors.SizeWE,
        CueDragPart.Body => Cursors.SizeAll,
        _ => null
    };

    private double TickStep()
    {
        int spacing = TextRenderer.MeasureText("00:00:00.000", Font).Width + 8;
        double target = Math.Max(0.001, visibleDuration * (spacing / (double)Span));
        double unit = Math.Pow(10, Math.Floor(Math.Log10(target)));
        ReadOnlySpan<int> multiples = [1, 2, 5];
        foreach (int multiple in multiples)
            if (unit * multiple >= target) return unit * multiple;
        return unit * 10;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (IsDragging) return;
        if (e.Button == MouseButtons.Middle && e.X >= Gutter && visibleDuration < duration)
        {
            Focus();
            panning = true;
            panStartX = e.X;
            panStartTime = viewStart;
            Capture = true;
            Cursor = Cursors.Hand;
            return;
        }
        if (e.Button != MouseButtons.Left || e.X < Gutter - 6) return;
        Focus();
        var (cue, part) = HitCue(e.Location);
        CueSelected?.Invoke(cue);
        if (cue is null) SeekRequested?.Invoke(Seconds(e.X));
        else
        {
            dragging = new CueDrag(cue, cue, part, e.X);
            Capture = true;
            SetCueCursor(part);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panning)
        {
            SetViewport(panStartTime + (panStartX - e.X) / (double)Span * visibleDuration, visibleDuration);
            return;
        }
        if (dragging is { } drag)
        {
            var preview = PreviewDrag(drag, e.X, out var snapTarget);
            dragging = drag with { Preview = preview, SnapTarget = snapTarget };
            Invalidate();
        }
        else
            SetCueCursor(HitCue(e.Location).Part);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Middle && panning)
        {
            Capture = false;
            return;
        }
        if (e.Button != MouseButtons.Left || dragging is not { } drag) return;
        dragging = null;
        Capture = false;
        if (Math.Abs(e.X - drag.StartX) >= 3)
        {
            var cue = PreviewDrag(drag, e.X, out _);
            if (cue != drag.Original) CueChanged?.Invoke(cue);
        }
        SetCueCursor(HitCue(e.Location).Part);
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape || dragging is null) return base.ProcessCmdKey(ref msg, keyData);
        Capture = false;
        return true;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsDragging) ResetCursor();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture || !IsDragging) return;
        ResetCursor();
        panning = false;
        dragging = null;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e.X >= Gutter && ClientRectangle.Contains(e.Location))
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            Zoom(e.Delta / (double)SystemInformation.MouseWheelScrollDelta, FractionAt(e.X));
            return;
        }
        base.OnMouseWheel(e);
    }
    public static string FormatTime(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.f");
}


