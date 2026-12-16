using Visualedizer.Core;

namespace Visualedizer.Engine;

public static class SceneRenderer
{
    private static readonly IEffectRenderer effectRenderer = new BasicEffectRenderer();
    public static IReadOnlyList<DeviceFrame> Render(StudioProject project) => Render(project, TimeSpan.Zero);
    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, double position, ReactiveInput input = default) =>
        RenderTimeline(project, project.DemoCues, position, input);

    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, IReadOnlyList<Cue> cues, double position,
        ReactiveInput input) => RenderTimeline(project, cues, position, input, null);

    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, IReadOnlyList<Cue> cues, double position,
        ReactiveInput input, AudioLevelPeakHistory? audioPeaks)
    {
        var cue = CueScheduler.Evaluate(cues, position);
        if (cue is null)
        {
            audioPeaks?.Reset();
            return SolidColorRenderer.RenderBlack(project);
        }

        return RenderScene(project with { ActiveSceneId = cue.SceneId }, TimeSpan.FromSeconds(position - cue.Time),
            input, audioPeaks, cue.Id);
    }

    public static IReadOnlyList<DeviceFrame> Render(StudioProject project, TimeSpan position, ReactiveInput input = default) =>
        RenderScene(project, position, input, null, null);

    public static IReadOnlyList<DeviceFrame> Render(StudioProject project, TimeSpan position, ReactiveInput input,
        AudioLevelPeakHistory audioPeaks) => RenderScene(project, position, input, audioPeaks, null);

    private static IReadOnlyList<DeviceFrame> RenderScene(StudioProject project, TimeSpan position, ReactiveInput input,
        AudioLevelPeakHistory? audioPeaks, Guid? cueId)
    {
        ProjectValidator.Validate(project);
        if (position < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(position));
        var speeds = project.Effects.ToDictionary(e => e.Id, e => e.Speed);
        var cycles = ActiveScene(project)?.Layers.Where(l => l.EffectId is not null)
            .ToDictionary(l => l.Id, l => position.TotalSeconds * speeds[l.EffectId!.Value]);
        audioPeaks?.BeginFrame(project.ActiveSceneId, cueId);
        var frames = RenderWithCycles(project, id => cycles?.GetValueOrDefault(id) ?? 0, input, audioPeaks);
        audioPeaks?.EndFrame();
        return frames;
    }

    internal static Scene? ActiveScene(StudioProject project) => project.Scenes.FirstOrDefault(scene => scene.Id == project.ActiveSceneId);

    internal static IReadOnlyList<DeviceFrame> RenderWithCycles(StudioProject project, Func<Guid, double> cycles,
        ReactiveInput input = default, AudioLevelPeakHistory? audioPeaks = null)
    {
        if (ActiveScene(project) is not { } scene) return SolidColorRenderer.Render(project);
        var effects = project.Effects.ToDictionary(e => e.Id);
        // The first row in each scene is the top layer and composites last within that scene.
        var layers = scene.Layers.AsEnumerable().Reverse().Where(l => l.Enabled).ToLookup(l => l.StripId);
        return project.Devices.Select(device =>
        {
            var bytes = new byte[device.Strips.Sum(s => s.LedCount) * 3];
            var offset = 0;
            foreach (var strip in device.Strips.OrderBy(s => s.HardwareIndex))
            {
                // Keep precision across every layer; clamp only at the byte boundary.
                var pixels = new (double R, double G, double B)[strip.LedCount];
                if (strip.Enabled)
                {
                    foreach (var layer in layers[strip.Id])
                    {
                        var end = Math.Min(strip.LedCount, layer.StartLed + (layer.LedCount ?? strip.LedCount));
                        var color = layer.ColorOverride ?? (layer.EffectId is Guid id ? effects[id].Color : default);
                        var effect = layer.EffectId is Guid sourceId ? effects[sourceId] : null;
                        var length = Math.Max(0, end - layer.StartLed);
                        var phase = cycles(layer.Id);
                        var brightness = (input.LayerBrightnessAudio ?? input.Audio).Get(layer.AudioResponse);
                        var audioLevel = effect is { Kind: EffectKind.AudioLevel }
                            ? input.Audio.Get(effect.AudioLevelSource)
                            : 0;
                        var audioPeak = length > 0 && !layer.UseVideoRow &&
                            effect is { Kind: EffectKind.AudioLevel, AudioLevelPeakHoldMilliseconds: > 0 }
                            ? audioPeaks?.Sample(layer.Id, effect, audioLevel) ?? 0
                            : 0;
                        var row = input.VideoRow.Span;
                        for (var i = layer.StartLed; i < end; i++)
                        {
                            var lower = pixels[i];
                            var sample = effect is null ? default : effectRenderer.Sample(effect, color,
                                new(phase, i - layer.StartLed, length)
                                {
                                    AudioLevel = audioLevel,
                                    AudioPeak = audioPeak,
                                    StripPixelCount = strip.LedCount
                                });
                            var source = effect is null ? lower : (sample.R, sample.G, sample.B);
                            if (layer.UseVideoRow)
                            {
                                int column = length == 1 ? row.Length / 2 : (int)((long)(i - layer.StartLed) * (row.Length - 1) / (length - 1));
                                var pixel = row.IsEmpty ? default : row[column];
                                source = (pixel.R / 255d, pixel.G / 255d, pixel.B / 255d);
                            }
                            foreach (var filter in layer.Filters)
                                if (filter.Enabled) source = Filter(source, filter);
                            // Filter-only layers interpolate their transformed incoming pixels.
                            source = (source.Item1 * brightness, source.Item2 * brightness, source.Item3 * brightness);
                            var mode = effect is null && !layer.UseVideoRow ? BlendMode.Normal : layer.Blend;
                            pixels[i] = (Blend(lower.R, source.Item1, mode, layer.Opacity), Blend(lower.G, source.Item2, mode, layer.Opacity), Blend(lower.B, source.Item3, mode, layer.Opacity));
                        }
                    }
                    foreach (var pixel in pixels)
                    {
                        bytes[offset++] = Byte(pixel.R); bytes[offset++] = Byte(pixel.G); bytes[offset++] = Byte(pixel.B);
                    }
                }
                else offset += strip.LedCount * 3;
            }
            return new DeviceFrame(device.Id, bytes);
        }).ToArray();
    }

    private static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
    private static double Blend(double lower, double upper, BlendMode mode, double opacity)
    {
        var mixed = mode switch
        {
            BlendMode.Add => Math.Min(1, lower + upper),
            BlendMode.Multiply => lower * upper,
            BlendMode.Screen => 1 - (1 - lower) * (1 - upper),
            _ => upper
        };
        return lower + (mixed - lower) * opacity;
    }

    private static (double, double, double) Filter((double R, double G, double B) pixel, ColorFilter filter)
    {
        var max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
        var min = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
        var delta = max - min;
        var hue = delta == 0 ? 0 : max == pixel.R ? 60 * ((pixel.G - pixel.B) / delta) : max == pixel.G ? 60 * ((pixel.B - pixel.R) / delta + 2) : 60 * ((pixel.R - pixel.G) / delta + 4);
        hue = ((hue + filter.HueDegrees) % 360 + 360) % 360;
        var saturation = Math.Clamp((max == 0 ? 0 : delta / max) * filter.Saturation, 0, 1);
        var value = Math.Clamp(max * filter.Brightness, 0, 1);
        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - chroma;
        var rgb = hue switch
        {
            < 60 => (chroma, x, 0d), < 120 => (x, chroma, 0d), < 180 => (0d, chroma, x),
            < 240 => (0d, x, chroma), < 300 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        return (rgb.Item1 + m, rgb.Item2 + m, rgb.Item3 + m);
    }
}
