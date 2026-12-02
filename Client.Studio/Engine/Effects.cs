using Visualedizer.Core;

namespace Visualedizer.Engine;

public readonly record struct LinearRgb(double R, double G, double B);
public readonly record struct EffectSampleContext(double Cycles, int PixelIndex, int PixelCount);

public interface IEffectRenderer
{
    LinearRgb Sample(EffectDefinition effect, RgbColor primary, EffectSampleContext context);
}

// Analytic samples depend on position, never on the number of frames rendered.
public sealed class BasicEffectRenderer : IEffectRenderer
{
    public LinearRgb Sample(EffectDefinition effect, RgbColor primary, EffectSampleContext context)
    {
        var a = new LinearRgb(primary.R / 255d, primary.G / 255d, primary.B / 255d);
        var b = new LinearRgb(effect.SecondaryColor.R / 255d, effect.SecondaryColor.G / 255d, effect.SecondaryColor.B / 255d);
        var t = context.Cycles;
        var phase = Fraction(t);
        var index = effect.Reverse ? context.PixelCount - 1 - context.PixelIndex : context.PixelIndex;
        var x = context.PixelCount <= 1 ? 0 : (double)index / (context.PixelCount - 1);
        return effect.Kind switch
        {
            EffectKind.Solid => a,
            EffectKind.Gradient => Mix(a, b, x),
            EffectKind.Rainbow => Rainbow(Fraction((double)index / Math.Max(1, context.PixelCount) + phase)),
            EffectKind.Chase => Fraction((double)index / Math.Max(1, context.PixelCount) - phase) < effect.Width ? a : b,
            EffectKind.Pulse => Mix(b, a, (1 + Math.Cos(2 * Math.PI * phase)) / 2),
            EffectKind.Sparkle => Noise(effect.Seed, index, (ulong)Math.Floor(t)) < effect.Width ? a : b,
            EffectKind.LedStrobe => phase < effect.Width ? a : b,
            _ => throw new ProjectValidationException("Unsupported effect type.")
        };
    }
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
