using System.ComponentModel;
using System.Drawing.Drawing2D;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class Timeline : Control
{
    private const int Gutter = 154;
    private const int RulerHeight = 30;
    private const int CueRowHeight = 45;
    private const int DurationTop = 23;
    private const int DurationHeight = 18;
    private const int ResizeGrip = 5;
    private const int SnapRadius = 8;
    private const double ZoomFactor = 1.25;
    private enum CueDragPart { None, Point, Body, Start, End }
    private sealed record CueDrag(Cue Anchor, IReadOnlyDictionary<Guid, Cue> Originals, CueDragPart Part,
        Point Start, int StartOffset, CueSelection Before, Guid? BeforeRow, IReadOnlyDictionary<Guid, Cue>? Preview = null,
        bool Copy = false, double? SnapTarget = null)
    {
        public bool CanCopy => Part == CueDragPart.Body;
        public bool CanChangeRows => CanCopy && Anchor.RowId is not null;
        public bool HasMoved(Point point, int offset) => Math.Abs(point.X - Start.X) >= 3 ||
            (CanChangeRows && Math.Abs(point.Y + offset - Start.Y - StartOffset) >= 3);
    }

    private double duration = 60;
    private double position;
    private double viewStart;
    private double visibleDuration = 60;
    private bool followPlayhead;
    private CueDrag? dragging;
    private bool panning;
    private int panStartX;
    private double panStartTime;
    private readonly VScrollBar laneScroll = new() { Dock = DockStyle.Right, Visible = false, TabStop = false };
    private IReadOnlyList<(Guid Id, string Label)> rows = [];
    private Dictionary<Guid, int> rowIndices = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Guid? SelectedRowId { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal (Cue Cue, string Name)? DropPreview { get; set; }
    internal event Action<Guid?>? RowSelected;
    internal event Action? RemoveSelectedCue;
    internal event Action<IReadOnlyDictionary<Guid, Cue>, Guid, bool>? CueDragCompleted;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Duration
    {
        get => duration;
        set
        {
            if (!double.IsFinite(value) || value <= 0 || value == duration) return;
            if (IsDragging) CancelGesture();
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

    public event Action<double>? SeekRequested;
    public event Action<Cue?>? CueSelected;

    public Timeline()
    {
        DoubleBuffered = true;
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        AccessibleName = "Cue timeline";
        TabStop = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Controls.Add(laneScroll);
        laneScroll.ValueChanged += (_, _) => Invalidate();
    }
    private int ContentWidth => ClientSize.Width - (laneScroll.Visible ? laneScroll.Width : 0);
    private int Span => Math.Max(1, ContentWidth - Gutter - 14);
    private int CueLanesHeight => (rows.Count + 1) * CueRowHeight;
    private int LaneOffset => laneScroll.Value;
    private int RowTop(int index) => RulerHeight + index * CueRowHeight - LaneOffset;
    private int RowIndex(Guid? rowId) => rowId is Guid id ? rowIndices[id] : rows.Count;

    internal void SetRows(IReadOnlyList<(Guid Id, string Label)> value)
    {
        if (dragging is not null || marquee is not null) CancelGesture();
        rows = value;
        rowIndices = value.Select((row, index) => (row.Id, Index: index)).ToDictionary(row => row.Id, row => row.Index);
        UpdateLaneScroll();
    }

    internal void ResetLaneScroll() => laneScroll.Value = 0;

    internal void RevealRow(Guid? rowId)
    {
        if (!laneScroll.Visible) return;
        var top = RowIndex(rowId) * CueRowHeight;
        var viewport = Math.Max(1, Height - RulerHeight);
        if (top < LaneOffset)
            laneScroll.Value = top;
        else if (top + CueRowHeight > LaneOffset + viewport)
            laneScroll.Value = top + CueRowHeight - viewport;
    }

    private void UpdateLaneScroll()
    {
        int viewport = Math.Max(1, Height - RulerHeight);
        int height = CueLanesHeight + (analysis is null ? 0 : AnalysisRows * AnalysisRowHeight);
        laneScroll.LargeChange = viewport;
        laneScroll.SmallChange = CueRowHeight;
        laneScroll.Maximum = height - 1;
        laneScroll.Value = Math.Min(laneScroll.Value, Math.Max(0, height - viewport));
        laneScroll.Visible = height > viewport;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (laneScroll is not null) UpdateLaneScroll();
    }

    internal (Guid RowId, double Time)? EffectDropAt(Point point)
    {
        if (!IsTimeArea(point.X) || StripRowAt(point.Y) is not Guid rowId) return null;
        return (rowId, Seconds(point.X));
    }

    private bool IsTimeArea(int x) => x >= Gutter && x <= Gutter + Span && x < ContentWidth;
    private int LaneAt(int y) => y >= RulerHeight && y < Height ? (y - RulerHeight + LaneOffset) / CueRowHeight : -1;

    private Guid? StripRowAt(int y)
    {
        int index = LaneAt(y);
        return index >= 0 && index < rows.Count ? rows[index].Id : null;
    }

    private double ViewEnd => viewStart == duration - visibleDuration ? duration : viewStart + visibleDuration;
    private bool IsDragging => panning || dragging is not null || marquee is not null;
    private bool IsVisibleTime(double seconds) => seconds >= viewStart && seconds <= Math.BitIncrement(ViewEnd);
    private double FractionAt(int x) => Math.Clamp((x - Gutter) / (double)Span, 0, 1);
    private int X(double seconds) => Gutter + (int)Math.Round((seconds - viewStart) / visibleDuration * Span);
    private double Seconds(int x) => x >= Gutter + Span ? ViewEnd : viewStart + FractionAt(x) * visibleDuration;

    public void FitToDuration()
    {
        if (IsDragging) CancelGesture();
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
        var lanes = g.Save();
        g.SetClip(new Rectangle(0, RulerHeight, Math.Max(0, ContentWidth), Math.Max(0, Height - RulerHeight)), CombineMode.Intersect);
        for (int index = 0; index <= rows.Count; index++)
        {
            int top = RowTop(index);
            if (top + CueRowHeight <= RulerHeight || top >= Height) continue;
            Guid? rowId = index == rows.Count ? null : rows[index].Id;
            string label = index == rows.Count ? "All Strips" : rows[index].Label;
            bool active = rowId == SelectedRowId;
            var bounds = new Rectangle(0, top, Gutter, CueRowHeight);
            if (active) g.FillRectangle(durationBrush, bounds);
            TextRenderer.DrawText(g, label, Font, Rectangle.Inflate(bounds, -8, 0),
                active ? SystemColors.HighlightText : ForeColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.PreserveGraphicsClipping);
            g.DrawLine(grid, 0, top + CueRowHeight - 1, ContentWidth, top + CueRowHeight - 1);
        }
        DrawAudioAnalysisLabels(g, grid);
        g.Restore(lanes);
        g.DrawLine(grid, 0, RulerHeight - 1, ContentWidth, RulerHeight - 1);
        g.DrawLine(grid, Gutter, 0, Gutter, Height);
        TextRenderer.DrawText(g, "TIME", Font, new Point(9, 8), ForeColor);
        if (ContentWidth <= Gutter) return;

        var viewport = g.Save();
        g.SetClip(new Rectangle(Gutter, 0, ContentWidth - Gutter, Height), CombineMode.Intersect);
        var tickStep = TickStep();
        for (double index = Math.Ceiling(viewStart / tickStep); index * tickStep <= Math.BitIncrement(ViewEnd); index++)
        {
            double seconds = index * tickStep;
            int x = X(seconds);
            g.DrawLine(grid, x, 20, x, Height);
            string label = tickStep < 0.1 ? TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff") : FormatTime(seconds);
            if (x + 3 + TextRenderer.MeasureText(label, Font).Width <= ContentWidth)
                TextRenderer.DrawText(g, label, Font, new Point(x + 3, 4), ForeColor, TextFormatFlags.PreserveGraphicsClipping);
        }
        var body = g.Save();
        g.SetClip(new Rectangle(Gutter, RulerHeight, ContentWidth - Gutter, Math.Max(0, Height - RulerHeight)), CombineMode.Intersect);
        var previewCues = dragging?.Preview;
        var activeMarquee = marquee is { HasMoved: true } area ? area.Bounds : (Rectangle?)null;
        foreach (var (saved, name) in markers)
        {
            if (previewCues is not null && dragging?.Copy == false && previewCues.ContainsKey(saved.Id)) continue;
            DrawCue(saved, name, false);
        }
        if (previewCues is not null)
            foreach (var (saved, name) in markers)
                if (previewCues.TryGetValue(saved.Id, out var updated))
                    DrawCue(updated, name, dragging?.Copy == true);
        if (DropPreview is { } preview) DrawCue(preview.Cue, preview.Name, true);

        void DrawCue(Cue cue, string name, bool preview)
        {
            int top = RowTop(RowIndex(cue.RowId));
            if (top + CueRowHeight <= RulerHeight || top >= Height) return;
            if (cue.EndTime is double end)
            {
                if (DurationBounds(cue.Time, end, top) is not { } bounds) return;
                using var previewBrush = preview ? new SolidBrush(Color.FromArgb(155, SystemColors.Highlight)) : null;
                g.FillRectangle(previewBrush ?? durationBrush, bounds);
                if (preview || (activeMarquee is Rectangle areaBounds
                    ? TouchesMarquee(cue, areaBounds) : selection.Ids.Contains(cue.Id)))
                    g.DrawRectangle(selected, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
                if (bounds.Width > 12)
                    TextRenderer.DrawText(g, name, Font, Rectangle.Inflate(bounds, -4, 0), SystemColors.HighlightText,
                        TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.PreserveGraphicsClipping);
                return;
            }
            if (!IsVisibleTime(cue.Time)) return;
            int x = X(cue.Time);
            var diamond = new Point[] { new(x, top + 5), new(x + 6, top + 12), new(x, top + 19), new(x - 6, top + 12) };
            g.FillPolygon(marker, diamond);
            if (activeMarquee is null && selection.Ids.Contains(cue.Id)) g.DrawPolygon(selected, diamond);
            TextRenderer.DrawText(g, name, Font, new Rectangle(x + 8, top + 1, Math.Max(0, Math.Min(105, ContentWidth - x - 8)), 21), ForeColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.PreserveGraphicsClipping);
        }
        DrawAudioAnalysis(g);
        if (activeMarquee is Rectangle rectangle)
        {
            rectangle.Offset(0, -LaneOffset);
            using var fill = new SolidBrush(Color.FromArgb(45, SystemColors.Highlight));
            using var outline = new Pen(SystemColors.Highlight) { DashStyle = DashStyle.Dash };
            g.FillRectangle(fill, rectangle);
            g.DrawRectangle(outline, rectangle);
        }
        g.Restore(body);
        if (IsVisibleTime(position))
            g.DrawLine(playhead, X(position), 23, X(position), Height);
        if (dragging?.SnapTarget is double target)
        {
            using var guide = new Pen(ForeColor) { DashStyle = DashStyle.Dash };
            g.DrawLine(guide, X(target), 20, X(target), Height);
        }
        g.Restore(viewport);
    }

    private Rectangle? DurationBounds(double start, double end, int rowTop)
    {
        if (end < viewStart || start > ViewEnd) return null;
        int left = X(Math.Max(start, viewStart));
        int right = X(Math.Min(end, ViewEnd));
        int width = Math.Min(Span, Math.Max(2 * ResizeGrip + 5, right - left));
        return new Rectangle(Math.Min(left, Gutter + Span - width), rowTop + DurationTop, width, DurationHeight);
    }

    private (Cue? Cue, CueDragPart Part) HitCue(Point point)
    {
        int rowIndex = LaneAt(point.Y);
        if (rowIndex < 0 || rowIndex > rows.Count || point.X < Gutter - 6 || point.X >= ContentWidth)
            return (null, CueDragPart.None);
        int top = RowTop(rowIndex);
        for (int i = markers.Count - 1; i >= 0; i--)
        {
            var cue = markers[i].Cue;
            if (RowIndex(cue.RowId) != rowIndex) continue;
            if (cue.EndTime is not double end)
            {
                if (point.Y < top + DurationTop && IsVisibleTime(cue.Time) && Math.Abs(point.X - X(cue.Time)) <= 9)
                    return (cue, CueDragPart.Point);
                continue;
            }
            if (DurationBounds(cue.Time, end, top) is not { } bounds || point.Y < bounds.Top || point.Y >= bounds.Bottom)
                continue;

            var left = IsVisibleTime(cue.Time) ? Math.Abs(point.X - bounds.Left) : int.MaxValue;
            var right = IsVisibleTime(end) ? Math.Abs(point.X - (bounds.Right - 1)) : int.MaxValue;
            if (left <= ResizeGrip && left <= right) return (cue, CueDragPart.Start);
            if (right <= ResizeGrip) return (cue, CueDragPart.End);
            if (bounds.Contains(point)) return (cue, CueDragPart.Body);
        }
        return (null, CueDragPart.None);
    }

    private double? FindSnapTarget(IReadOnlyDictionary<Guid, Cue> originals, double time, double min, double max)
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
        foreach (var (cue, _) in markers)
        {
            if (originals.ContainsKey(cue.Id)) continue;
            Check(cue.Time);
            if (cue.EndTime is double end) Check(end);
        }
        return nearest;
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
        if (e.Button != MouseButtons.Left) return;
        Focus();
        BeginCueGesture(e.Location, (ModifierKeys & Keys.Shift) != 0);
    }

    private void BeginCueGesture(Point point, bool shift)
    {
        var (cue, part) = HitCue(point);
        if (cue is null)
        {
            int lane = LaneAt(point.Y);
            if (IsTimeArea(point.X) && lane >= 0 && lane <= rows.Count)
            {
                var start = MarqueePoint(point);
                marquee = new(start, start);
                Capture = true;
            }
            else
                ClickEmptyTimeline(point);
            return;
        }

        if (shift && cue.EndTime is not null)
        {
            ToggleBoxSelection(cue);
            return;
        }

        var before = selection;
        var beforeRow = SelectedRowId;
        if (selection.Ids.Contains(cue.Id))
            SetCueSelection(selection with { PrimaryId = cue.Id });
        else
            SelectCues([cue.Id], cue.Id);

        var originals = selection.Ids.ToDictionary(id => id, id => cuesById[id]);
        dragging = new CueDrag(cue, originals, part, point, LaneOffset, before, beforeRow);
        Capture = true;
        SetCueCursor(part);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panning)
        {
            SetViewport(panStartTime + (panStartX - e.X) / (double)Span * visibleDuration, visibleDuration);
            return;
        }
        if (marquee is not null)
        {
            marquee = marquee with { End = MarqueePoint(e.Location) };
            Invalidate();
        }
        else if (dragging is not null)
            UpdateCueDragPreview(e.Location, (ModifierKeys & Keys.Control) != 0);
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
        if (e.Button != MouseButtons.Left) return;
        if (marquee is not null)
        {
            FinishMarquee(e.Location);
            return;
        }
        if (dragging is not { } drag) return;
        dragging = null;
        Capture = false;
        FinishCueDrag(drag, e.Location, (ModifierKeys & Keys.Control) != 0);
        SetCueCursor(HitCue(e.Location).Part);
        Invalidate();
    }

    private void UpdateCueDragPreview(Point point, bool copy)
    {
        if (dragging is not { } drag) return;
        var preview = PreviewDrag(drag, point, out var snapTarget);
        dragging = drag with { Preview = preview, Copy = copy && drag.CanCopy, SnapTarget = snapTarget };
        if (drag.CanCopy && drag.HasMoved(point, LaneOffset) && preview is null)
            Cursor = Cursors.No;
        else
            SetCueCursor(drag.Part);
        Invalidate();
    }

    private void FinishCueDrag(CueDrag drag, Point point, bool copy)
    {
        if (PreviewDrag(drag, point, out _) is not { } cues ||
            !cues.Any(pair => pair.Value != drag.Originals[pair.Key])) return;
        CueDragCompleted?.Invoke(cues, drag.Anchor.Id, copy && drag.CanCopy);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.ControlKey && dragging is { CanCopy: true })
            UpdateCueDragPreview(PointToClient(System.Windows.Forms.Cursor.Position), copy: true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.ControlKey && dragging is { CanCopy: true })
            UpdateCueDragPreview(PointToClient(System.Windows.Forms.Cursor.Position), copy: false);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Delete && Selected is not null)
        {
            if (IsDragging) CancelGesture(restoreSelection: false);
            RemoveSelectedCue?.Invoke();
            return true;
        }
        if (keyData != Keys.Escape || !IsDragging) return base.ProcessCmdKey(ref msg, keyData);
        CancelGesture();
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
        if (!Capture && IsDragging) CancelGesture();
    }

    private void CancelGesture(bool restoreSelection = true)
    {
        var drag = dragging;
        dragging = null;
        marquee = null;
        panning = false;
        Capture = false;
        ResetCursor();
        if (restoreSelection && drag is not null)
        {
            SelectedRowId = drag.BeforeRow;
            SetCueSelection(drag.Before);
        }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        bool transferring = dragging is { CanCopy: true };
        bool selecting = marquee is not null;
        if (laneScroll.Visible && (transferring || selecting || e.X < Gutter || (ModifierKeys & Keys.Shift) != 0))
        {
            if (e is HandledMouseEventArgs scroll) scroll.Handled = true;
            if (!IsDragging || transferring || selecting)
            {
                laneScroll.Value = Math.Clamp(LaneOffset - e.Delta * CueRowHeight / SystemInformation.MouseWheelScrollDelta,
                    0, laneScroll.Maximum + 1 - laneScroll.LargeChange);
                if (transferring) UpdateCueDragPreview(e.Location, (ModifierKeys & Keys.Control) != 0);
                if (marquee is not null) marquee = marquee with { End = MarqueePoint(e.Location) };
            }
            return;
        }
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


