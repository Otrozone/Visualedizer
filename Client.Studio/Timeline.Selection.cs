using System.ComponentModel;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class Timeline
{
    private sealed record CueSelection(HashSet<Guid> Ids, Guid? PrimaryId);
    // Marquee endpoints use document Y coordinates so scrolling keeps the starting edge anchored.
    private sealed record Marquee(Point Start, Point End)
    {
        public bool HasMoved => Math.Abs(Start.X - End.X) >= 3 || Math.Abs(Start.Y - End.Y) >= 3;
        public Rectangle Bounds => Rectangle.FromLTRB(Math.Min(Start.X, End.X), Math.Min(Start.Y, End.Y),
            Math.Max(Start.X, End.X), Math.Max(Start.Y, End.Y));
    }

    private CueSelection selection = new([], null);
    private Marquee? marquee;
    private IReadOnlyList<(Cue Cue, string Name)> markers = [];
    private Dictionary<Guid, Cue> cuesById = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Cue? Selected => selection.PrimaryId is Guid id ? cuesById.GetValueOrDefault(id) : null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal IReadOnlySet<Guid> SelectedCueIds => selection.Ids;

    internal void SetMarkers(IReadOnlyList<(Cue Cue, string Name)> value)
    {
        var oldPrimary = Selected;
        markers = value;
        cuesById = value.ToDictionary(marker => marker.Cue.Id, marker => marker.Cue);
        if (selection.Ids.Any(id => !cuesById.ContainsKey(id)))
            SelectCues(selection.Ids, selection.PrimaryId);
        else if (Selected is { } primary && primary.RowId != oldPrimary?.RowId)
            SelectedRowId = primary.RowId;
        Invalidate();
    }

    internal void ClearCueSelection()
    {
        CancelGesture(restoreSelection: false);
        SelectCues([], null);
    }

    internal void SelectCues(IEnumerable<Guid> ids, Guid? primaryId)
    {
        var existing = ids.Where(cuesById.ContainsKey).ToHashSet();
        if (primaryId is not Guid id || !existing.Contains(id))
            primaryId = markers.FirstOrDefault(marker => existing.Contains(marker.Cue.Id)).Cue?.Id;
        SetCueSelection(new(existing, primaryId));
    }

    private void SetCueSelection(CueSelection value)
    {
        selection = value;
        var primary = Selected;
        if (primary is not null) SelectedRowId = primary.RowId;
        Invalidate();
        CueSelected?.Invoke(primary);
    }

    private void ToggleBoxSelection(Cue cue)
    {
        var ids = selection.Ids.Where(id => cuesById[id].EndTime is not null).ToHashSet();
        if (ids.Add(cue.Id))
            SelectCues(ids, cue.Id);
        else
        {
            ids.Remove(cue.Id);
            SelectCues(ids, selection.PrimaryId);
        }
    }

    private Point MarqueePoint(Point point) => new(
        Math.Clamp(point.X, Gutter, Gutter + Span),
        Math.Clamp(point.Y, RulerHeight, Math.Max(RulerHeight, Height - 1)) + LaneOffset);

    private bool TouchesMarquee(Cue cue, Rectangle area)
    {
        if (cue.EndTime is not double end ||
            DurationBounds(cue.Time, end, RowTop(RowIndex(cue.RowId)) + LaneOffset) is not { } box)
            return false;
        return area.Left <= box.Right && area.Right >= box.Left && area.Top <= box.Bottom && area.Bottom >= box.Top;
    }

    private void FinishMarquee(Point point)
    {
        var area = marquee! with { End = MarqueePoint(point) };
        marquee = null;
        Capture = false;
        if (area.HasMoved)
        {
            var touched = markers.Where(marker => TouchesMarquee(marker.Cue, area.Bounds))
                .Select(marker => marker.Cue.Id);
            SelectCues(touched, selection.PrimaryId);
        }
        else
            ClickEmptyTimeline(point);
    }

    private void ClickEmptyTimeline(Point point)
    {
        int row = LaneAt(point.Y);
        if (row >= 0 && row <= rows.Count)
            RowSelected?.Invoke(row < rows.Count ? rows[row].Id : null);
        SetCueSelection(new([], null));
        if (point.X >= Gutter) SeekRequested?.Invoke(Seconds(point.X));
    }
}
