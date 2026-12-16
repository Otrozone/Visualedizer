using Visualedizer.Core;

namespace Visualedizer.Engine;

public readonly record struct LinearRgb(double R, double G, double B);
public readonly record struct EffectSampleContext(double Cycles, int PixelIndex, int PixelCount)
{
    public double AudioLevel { get; init; }
    public double AudioPeak { get; init; }
    public int? StripPixelCount { get; init; }
    public AudioLevels Audio { get; init; }
    public ReadOnlyMemory<RgbColor> VideoRow { get; init; }
}

public interface IEffectRenderer
{
    LinearRgb Sample(EffectDefinition effect, RgbColor primary, EffectSampleContext context);
}

// Analytic samples depend on position, never on the number of frames rendered.
public sealed class BasicEffectRenderer : IEffectRenderer
{
    public LinearRgb Sample(EffectDefinition effect, RgbColor primary, EffectSampleContext context)
    {
        if (effect.Kind == EffectKind.ScreenVideoColors)
            return SampleVideoRow(context.VideoRow.Span, context.PixelIndex, context.PixelCount);

        var a = ToLinear(primary);
        var b = ToLinear(effect.SecondaryColor);
        if (effect.Kind == EffectKind.AudioLevel) return SampleAudioLevel(effect, a, b, context);
        if (effect.Kind == EffectKind.AudioBands) return SampleAudioBands(effect, a, b, context);
        if (effect.Kind == EffectKind.SparkleAndFlash) return SampleSparkleAndFlash(effect, a, b, context);
        var t = context.Cycles;
        var phase = Fraction(t);
        var index = effect.Reverse ? context.PixelCount - 1 - context.PixelIndex : context.PixelIndex;
        var x = context.PixelCount <= 1 ? 0 : (double)index / (context.PixelCount - 1);
        return effect.Kind switch
        {
            EffectKind.Solid => a,
            EffectKind.Gradient => Mix(a, b, x),
            EffectKind.Rainbow => Rainbow(Fraction((double)index / Math.Max(1, context.PixelCount) + phase)),
            EffectKind.Chase => SampleChase(effect, a, b, t, phase, context.PixelIndex, context.PixelCount),
            EffectKind.Pulse => Mix(b, a, (1 + Math.Cos(2 * Math.PI * phase)) / 2),
            EffectKind.Sparkle => Noise(effect.Seed, index, (ulong)Math.Floor(t)) < effect.Width ? a : b,
            EffectKind.LedStrobe => phase < effect.Width ? a : b,
            _ => throw new ProjectValidationException("Unsupported effect type.")
        };
    }

    private static LinearRgb SampleChase(EffectDefinition effect, LinearRgb foreground, LinearRgb background,
        double cycles, double phase, int index, int count)
    {
        var mode = effect.EffectiveChaseMode;
        if (mode == ChaseMode.EndToStart)
            index = count - 1 - index;
        double fadeCycles = effect.Speed * effect.ChaseTrailFadeMilliseconds / 1000;
        double age;
        if (mode == ChaseMode.Bounce)
        {
            double width = Math.Max(effect.Width, 1d / count);
            if (width >= 1) return foreground;

            double travel = 1 - width;
            double position = (index + 0.5) / count;
            double start = 2 * travel * Math.Min(phase, 1 - phase);
            if (position >= start && position <= start + width) return foreground;
            if (fadeCycles <= 0) return background;

            // A pixel can be left behind on either leg. Find the latest exit without replaying frames.
            double outboundAge = position < travel
                ? Fraction(phase - position / (2 * travel))
                : double.PositiveInfinity;
            double returnAge = position > width
                ? Fraction(phase - (1 - (position - width) / (2 * travel)))
                : double.PositiveInfinity;
            age = Math.Min(outboundAge, returnAge);
        }
        else
        {
            double position = (double)index / Math.Max(1, count);
            if (Fraction(position - phase) < effect.Width) return foreground;
            if (fadeCycles <= 0) return background;
            age = Fraction(phase - position);
        }

        // The first pass has no trail from cycles before the effect started.
        return age > cycles || age >= fadeCycles ? background : Mix(foreground, background, age / fadeCycles);
    }

    internal static LinearRgb SampleVideoRow(ReadOnlySpan<RgbColor> row, int index, int count)
    {
        if (row.IsEmpty) return default;
        int column = count == 1 ? row.Length / 2 : (int)((long)index * (row.Length - 1) / (count - 1));
        return ToLinear(row[column]);
    }

    private static LinearRgb SampleAudioBands(EffectDefinition effect, LinearRgb bass, LinearRgb mid,
        EffectSampleContext context)
    {
        var (color, signal) = (context.PixelIndex * 3 / context.PixelCount) switch
        {
            0 => (bass, AudioSignal.Bass),
            1 => (mid, AudioSignal.Mid),
            _ => (ToLinear(effect.AudioBandsTrebleColor ?? EffectDefinition.DefaultAudioBandsTrebleColor), AudioSignal.Treble)
        };
        return Mix(default, color, context.Audio.Get(signal));
    }

    private static LinearRgb SampleSparkleAndFlash(EffectDefinition effect, LinearRgb spark, LinearRgb background,
        EffectSampleContext context)
    {
        double cycle = Math.Floor(context.Cycles);
        double phase = context.Cycles - cycle;
        int count = context.PixelCount;
        int width = Math.Clamp((int)Math.Round(count * effect.Width, MidpointRounding.AwayFromZero), 1, count);
        int start = (int)(Noise(effect.Seed, 0, (ulong)cycle) * (count - width + 1));
        bool inCluster = context.PixelIndex >= start && context.PixelIndex < start + width;
        double intensity = inCluster ? 1 - phase : 0;
        if (effect.SparkleFlashEnabled && cycle % 12 == 11 && phase < 0.25)
            intensity = Math.Max(intensity, 1 - phase / 0.25);
        return Mix(background, spark, intensity);
    }

    private static LinearRgb SampleAudioLevel(EffectDefinition effect, LinearRgb primary, LinearRgb secondary,
        EffectSampleContext context)
    {
        int count = context.PixelCount;
        int index = context.PixelIndex;
        int stepCount = count;
        int step = index;
        switch (effect.AudioLevelDirection)
        {
            case AudioLevelDirection.EndToStart:
                step = count - 1 - index;
                break;
            case AudioLevelDirection.MidToOut:
                stepCount = (count + 1) / 2;
                step = Math.Max((count - 1) / 2 - index, index - count / 2);
                break;
        }

        int litSteps = LevelSteps(context.AudioLevel, stepCount);
        if (effect.AudioLevelPeakHoldMilliseconds > 0)
        {
            int peakSteps = LevelSteps(context.AudioPeak, stepCount);
            if (peakSteps > litSteps && step == peakSteps - 1) return new(1, 1, 1);
        }

        int firstLitStep = 0;
        if (effect.AudioLevelDash)
        {
            int stripCount = context.StripPixelCount ?? count;
            int dashLength = Math.Max(1, (int)(((long)stripCount * effect.AudioLevelDashPercent + 50) / 100));
            firstLitStep = Math.Max(0, litSteps - dashLength);
        }
        if (step < firstLitStep || step >= litSteps) return ToLinear(effect.AudioLevelBackground);

        return effect.AudioLevelFillStyle switch
        {
            AudioLevelFillStyle.Gradient => Mix(primary, secondary, (double)step / Math.Max(1, stepCount - 1)),
            AudioLevelFillStyle.Rainbow => Rainbow((double)step / Math.Max(1, stepCount)),
            _ => primary
        };
    }

    private static int LevelSteps(double level, int stepCount) => double.IsNaN(level)
        ? 0
        : (int)Math.Round(Math.Clamp(level, 0, 1) * stepCount, MidpointRounding.AwayFromZero);

    private static LinearRgb ToLinear(RgbColor color) => new(color.R / 255d, color.G / 255d, color.B / 255d);
    private static double Fraction(double value) => value - Math.Floor(value);
    private static LinearRgb Mix(LinearRgb a, LinearRgb b, double t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    private static LinearRgb Rainbow(double phase)
    {
        var h = phase * 6;
        var x = 1 - Math.Abs(h % 2 - 1);
        return h switch { < 1 => new(1, x, 0), < 2 => new(x, 1, 0), < 3 => new(0, 1, x), < 4 => new(0, x, 1), < 5 => new(x, 0, 1), _ => new(1, 0, x) };
    }
    private static double Noise(int seed, int index, ulong tick)
    {
        // Specified integer mixing avoids framework Random/hash implementation changes.
        unchecked
        {
            var value = (ulong)(uint)seed ^ ((ulong)(uint)index * 0x9E3779B97F4A7C15UL) ^ (tick * 0xBF58476D1CE4E5B9UL);
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            value ^= value >> 31;
            return (value >> 11) * (1d / (1UL << 53));
        }
    }
}
