using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class Timeline
{
    private IReadOnlyDictionary<Guid, Cue>? PreviewDrag(CueDrag drag, Point point, out double? snapTarget)
    {
        snapTarget = null;
        if (!drag.HasMoved(point, LaneOffset)) return null;

        var anchor = drag.Anchor;
        bool snap = (SnapEnabled || BeatSnapEnabled) && IsTimeArea(point.X);
        if (drag.Part == CueDragPart.Point)
        {
            double time = Seconds(point.X);
            if (snap) snapTarget = FindSnapTarget(drag.Originals, time, 0, duration);
            return new Dictionary<Guid, Cue> { [anchor.Id] = anchor with { Time = snapTarget ?? time } };
        }

        int rowShift = 0;
        if (drag.CanChangeRows)
        {
            if (StripRowAt(point.Y) is not Guid rowId) return null;
            rowShift = RowIndex(rowId) - RowIndex(anchor.RowId);
            if (rowShift != 0 && (!IsTimeArea(point.X) || drag.Originals.Values.Any(cue =>
                cue.RowId is null || RowIndex(cue.RowId) + rowShift < 0 || RowIndex(cue.RowId) + rowShift >= rows.Count)))
                return null;
        }
        else if (drag.Part == CueDragPart.Body && drag.Originals.Count > 1 && LaneAt(point.Y) != rows.Count)
            return null;

        int deltaX = point.X - drag.Start.X;
        double shift = 0;
        if (Math.Abs(deltaX) >= 3)
            shift = DurationShift(drag, point.X, deltaX, snap, out snapTarget);

        var preview = new Dictionary<Guid, Cue>(drag.Originals.Count);
        foreach (var cue in drag.Originals.Values)
        {
            var updated = drag.Part switch
            {
                CueDragPart.Start => cue with { Time = cue.Time + shift },
                CueDragPart.End => cue with { EndTime = cue.EndTime + shift },
                _ => cue with
                {
                    Time = cue.Time + shift,
                    EndTime = cue.EndTime + shift,
                    RowId = rowShift == 0 ? cue.RowId : rows[RowIndex(cue.RowId) + rowShift].Id
                }
            };
            if (updated.Time < 0 || updated.EndTime <= updated.Time || updated.EndTime >= TimeSpan.MaxValue.TotalSeconds)
                return null;
            preview.Add(updated.Id, updated);
        }
        return preview;
    }

    private double DurationShift(CueDrag drag, int x, int deltaX, bool snap, out double? snapTarget)
    {
        double min = double.NegativeInfinity;
        double max = double.PositiveInfinity;
        foreach (var cue in drag.Originals.Values)
        {
            var end = cue.EndTime!.Value;
            double minimum = Math.Min(0.001, end - cue.Time);
            var (lower, upper) = drag.Part switch
            {
                CueDragPart.Start => (-cue.Time, Math.Min(Math.Max(duration, cue.Time),
                    Math.Min(end - minimum, Math.BitDecrement(end))) - cue.Time),
                CueDragPart.End => (Math.Min(end, Math.Max(cue.Time + minimum, Math.BitIncrement(cue.Time))) - end,
                    Math.Max(end, duration) - end),
                _ => (-cue.Time, Math.Max(end, duration) - end)
            };
            min = Math.Max(min, Math.Min(0, lower));
            max = Math.Min(max, Math.Max(0, upper));
        }

        var anchor = drag.Anchor;
        double endpoint = drag.Part == CueDragPart.End ? anchor.EndTime!.Value : anchor.Time;
        double shift = deltaX * visibleDuration / Span;
        if (drag.Part != CueDragPart.Body)
        {
            if (x <= Gutter) shift = viewStart - endpoint;
            else if (x >= Gutter + Span) shift = ViewEnd - endpoint;
        }

        snapTarget = null;
        if (snap)
        {
            snapTarget = FindSnapTarget(drag.Originals, endpoint + shift, endpoint + min, endpoint + max);
            if (drag.Part == CueDragPart.Body)
            {
                var end = anchor.EndTime!.Value;
                var endSnap = FindSnapTarget(drag.Originals, end + shift, end + min, end + max);
                if (endSnap is double later && (snapTarget is null ||
                    Math.Abs(later - end - shift) < Math.Abs(snapTarget.Value - endpoint - shift)))
                {
                    endpoint = end;
                    snapTarget = later;
                }
            }
        }

        return Math.Clamp(snapTarget is double target ? target - endpoint : shift, min, max);
    }
}
