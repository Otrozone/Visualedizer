using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class Timeline
{
    private const int AnalysisRows = 6;
    private static readonly string[] AnalysisLabels = ["BEATS", "ONSETS", "RMS", "BANDS", "SECTIONS", "TONE"];
    private static readonly string[] PitchNames = ["C", "C♯", "D", "E♭", "E", "F", "F♯", "G", "A♭", "A", "B♭", "B"];
    private AudioAnalysis? analysis;

    public void SetAudioAnalysis(AudioAnalysis? result)
    {
        analysis = result;
        UpdateLaneScroll();
    }

    private int AnalysisTop => RulerHeight + CueLanesHeight - LaneOffset;
    private int AnalysisRowHeight => Math.Max(Font.Height + 1, 19);
    private int AnalysisY(int row) => AnalysisTop + row * AnalysisRowHeight;

    private void DrawAudioAnalysisLabels(Graphics g, Pen grid)
    {
        if (analysis is null) return;
        for (int row = 0; row < AnalysisRows; row++)
        {
            int y = AnalysisY(row);
            TextRenderer.DrawText(g, AnalysisLabels[row], Font, new Point(9, y), ForeColor,
                TextFormatFlags.PreserveGraphicsClipping);
            g.DrawLine(grid, 0, AnalysisY(row + 1), ContentWidth, AnalysisY(row + 1));
        }
    }

    private void DrawAudioAnalysis(Graphics g)
    {
        if (analysis is not { } data || Height <= AnalysisTop) return;
        bool dark = Application.IsDarkModeEnabled;
        using var beat = new Pen(dark ? Color.DeepSkyBlue : Color.RoyalBlue);
        using var filledBeat = new Pen(dark ? Color.LightSkyBlue : Color.CornflowerBlue);
        using var onset = new Pen(dark ? Color.SandyBrown : Color.DarkOrange, 2);
        using var rms = new Pen(ForeColor);
        using var bass = new Pen(dark ? Color.Salmon : Color.Firebrick);
        using var mid = new Pen(dark ? Color.MediumTurquoise : Color.Teal);
        using var treble = new Pen(dark ? Color.Violet : Color.DarkViolet);
        using var section = new Pen(dark ? Color.Khaki : Color.DarkGoldenrod);
        using var quiet = new SolidBrush(Color.FromArgb(33, beat.Color));
        using var loud = new SolidBrush(Color.FromArgb(60, onset.Color));
        int height = AnalysisRowHeight;
        int beatCenter = AnalysisY(0) + height / 2;
        DrawTicks(g, data.FilledBeats, filledBeat, beatCenter - 2, 4);
        DrawTicks(g, data.Beats, beat, beatCenter - 3, 6);
        DrawTicks(g, data.Onsets, onset, AnalysisY(1) + 3, height - 6);
        foreach (var region in data.EnergyRegions)
        {
            if (region.End < viewStart) continue;
            if (region.Start > ViewEnd) break;
            int left = X(Math.Max(viewStart, region.Start));
            int right = X(Math.Min(ViewEnd, region.End));
            g.FillRectangle(region.Loud ? loud : quiet, left, AnalysisY(2), Math.Max(1, right - left), height);
        }
        DrawCurves(g, data.Features, rms, bass, mid, treble);
        DrawTicks(g, data.Sections, section, AnalysisY(4) + 1, height - 2);
        int lastLabel = int.MinValue / 2;
        for (int i = FirstAtOrAfter(data.ToneChanges, viewStart, tone => tone.Time); i < data.ToneChanges.Count; i++)
        {
            var tone = data.ToneChanges[i];
            if (tone.Time > ViewEnd) break;
            int x = X(tone.Time);
            int y = AnalysisY(5);
            g.DrawLine(treble, x, y + 3, x, y + height - 3);
            if (x - lastLabel < 32) continue;
            TextRenderer.DrawText(g, PitchNames[tone.PitchClass], Font, new Point(x + 2, y), treble.Color,
                TextFormatFlags.PreserveGraphicsClipping);
            lastLabel = x;
        }
    }

    public double SnapCueTimeToBeat(double time, double min, double max) =>
        FindBeatSnapTarget(time, min, max) ?? time;

    private double? FindBeatSnapTarget(double time, double min, double max)
    {
        if (!BeatSnapEnabled || analysis is not { } data || min > max) return null;
        double radius = SnapRadius * visibleDuration / Span;
        double lower = Math.Max(min, time - radius);
        double upper = Math.Min(max, time + radius);
        if (lower > upper) return null;

        double? nearest = null;
        void Check(IReadOnlyList<double> beats)
        {
            int after = FirstAtOrAfter(beats, Math.Clamp(time, lower, upper), beat => beat);
            if (after < beats.Count && beats[after] <= upper) Compare(beats[after]);
            if (after > 0 && beats[after - 1] >= lower && beats[after - 1] <= upper) Compare(beats[after - 1]);
        }

        void Compare(double beat)
        {
            if (nearest is null || Math.Abs(beat - time) < Math.Abs(nearest.Value - time)) nearest = beat;
        }

        Check(data.Beats);
        Check(data.FilledBeats);
        return nearest;
    }

    private void DrawTicks(Graphics g, IReadOnlyList<double> times, Pen pen, int top, int height)
    {
        int previous = int.MinValue;
        for (int i = FirstAtOrAfter(times, viewStart, time => time); i < times.Count && times[i] <= ViewEnd; i++)
        {
            int x = X(times[i]);
            if (x == previous) continue;
            g.DrawLine(pen, x, top, x, top + height);
            previous = x;
        }
    }

    private void DrawCurves(Graphics g, IReadOnlyList<AudioFeatureFrame> frames, Pen rms, Pen bass, Pen mid, Pen treble)
    {
        if (frames.Count == 0) return;
        int start = Math.Max(0, FirstAtOrAfter(frames, viewStart, frame => frame.Time) - 1);
        int end = Math.Min(frames.Count - 1, FirstAtOrAfter(frames, ViewEnd, frame => frame.Time));
        int stride = Math.Max(1, (end - start) / Span);
        var previous = frames[start];
        int previousX = X(Math.Max(viewStart, previous.Time));
        for (int i = start + stride; i <= end; i += stride)
        {
            var frame = frames[i];
            int x = X(Math.Clamp(frame.Time, viewStart, ViewEnd));
            DrawCurveSegment(g, rms, 2, previousX, x, previous.Rms, frame.Rms);
            DrawCurveSegment(g, bass, 3, previousX, x, previous.Bass, frame.Bass);
            DrawCurveSegment(g, mid, 3, previousX, x, previous.Mid, frame.Mid);
            DrawCurveSegment(g, treble, 3, previousX, x, previous.Treble, frame.Treble);
            (previous, previousX) = (frame, x);
        }
    }

    private void DrawCurveSegment(Graphics g, Pen pen, int row, int x1, int x2, float a, float b)
    {
        int height = AnalysisRowHeight - 3;
        int bottom = AnalysisY(row + 1) - 2;
        g.DrawLine(pen, x1, bottom - (int)(Math.Clamp(a, 0, 1) * height),
            x2, bottom - (int)(Math.Clamp(b, 0, 1) * height));
    }

    private static int FirstAtOrAfter<T>(IReadOnlyList<T> items, double time, Func<T, double> getTime)
    {
        int low = 0;
        int high = items.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (getTime(items[middle]) < time) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
