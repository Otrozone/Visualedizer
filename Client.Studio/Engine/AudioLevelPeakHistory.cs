using System.Diagnostics;
using Visualedizer.Core;

namespace Visualedizer.Engine;

public struct AudioPeakHold
{
    private double heldLevel;
    private TimeSpan lastPeak;

    public double Update(double level, int holdMilliseconds, TimeSpan time)
    {
        double fall = Math.Max(0, (time - lastPeak).TotalSeconds - holdMilliseconds / 1000d);
        double peak = heldLevel - fall;
        if (level < peak) return peak;

        heldLevel = level;
        lastPeak = time;
        return level;
    }
}

public sealed class AudioLevelPeakHistory
{
    private readonly Func<TimeSpan> clock;
    private readonly Dictionary<(Guid Source, Guid? Cue), LayerPeak> layers = [];
    private (Guid? Scene, Guid? Cue) context;
    private TimeSpan frameTime;
    private long frame;

    private record struct LayerPeak(Guid Effect, AudioSignal Source, int HoldMilliseconds, long Frame, AudioPeakHold Peak);

    public AudioLevelPeakHistory(Func<TimeSpan>? clock = null)
    {
        var stopwatch = Stopwatch.StartNew();
        this.clock = clock ?? (() => stopwatch.Elapsed);
    }

    public void Reset() => layers.Clear();

    internal void BeginFrame(Guid? scene, Guid? cue)
    {
        if (context != (scene, cue)) Reset();
        context = (scene, cue);
        frameTime = clock();
        frame++;
    }

    internal double Sample(Guid source, EffectDefinition effect, double level, Guid? cue = null)
    {
        var key = (source, cue);
        if (!layers.TryGetValue(key, out var state) || state.Effect != effect.Id ||
            state.Source != effect.AudioLevelSource || state.HoldMilliseconds != effect.AudioLevelPeakHoldMilliseconds)
        {
            state = new(effect.Id, effect.AudioLevelSource, effect.AudioLevelPeakHoldMilliseconds, frame, default);
        }

        var peak = state.Peak;
        double value = peak.Update(level, state.HoldMilliseconds, frameTime);
        layers[key] = state with { Frame = frame, Peak = peak };
        return value;
    }

    internal void EndFrame()
    {
        foreach (var (layer, state) in layers)
            if (state.Frame != frame) layers.Remove(layer);
    }
}
