using Visualedizer.Core;

namespace Visualedizer.Engine;

public static class SceneRenderer
{
    private static readonly IEffectRenderer effectRenderer = new BasicEffectRenderer();
    public static IReadOnlyList<DeviceFrame> Render(StudioProject project) => Render(project, TimeSpan.Zero);
    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, double position, ReactiveInput input = default) =>
        RenderTimeline(project, project.DemoRows, project.DemoCues, position, input);

    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, IReadOnlyList<Cue> cues, double position,
        ReactiveInput input) => RenderTimeline(project, cues, position, input, null);

    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, IReadOnlyList<Cue> cues, double position,
        ReactiveInput input, AudioLevelPeakHistory? audioPeaks) => RenderTimeline(project, project.DemoRows, cues, position, input, audioPeaks);

    public static IReadOnlyList<DeviceFrame> RenderTimeline(StudioProject project, IReadOnlyList<TimelineRow> rows,
        IReadOnlyList<Cue> cues, double position, ReactiveInput input, AudioLevelPeakHistory? audioPeaks = null)
    {
        ProjectValidator.Validate(project);
        var byRow = cues.ToLookup(cue => cue.RowId);
        var sceneCue = CueScheduler.Evaluate(byRow[null], position);
        var stripCues = rows.Reverse()
            .Select(row => (Row: row, Cue: CueScheduler.Evaluate(byRow[row.Id], position)))
            .Where(item => item.Cue is not null).ToLookup(item => item.Row.StripId);
        if (sceneCue is null && stripCues.Count == 0)
        {
            audioPeaks?.Reset();
            return SolidColorRenderer.RenderBlack(project);
        }

        var scene = sceneCue is null ? null : project.Scenes.Find(item => item.Id == sceneCue.SceneId);
        var layers = LayersByStrip(scene);
        var effects = project.Effects.ToDictionary(effect => effect.Id);

        audioPeaks?.BeginFrame(null, null);
        var frames = RenderFrames(project, (strip, pixels) =>
        {
            if (sceneCue is not null)
                RenderLayers(strip, pixels, layers[strip.Id], effects,
                    layer => layer.EffectId is Guid effect ? (position - sceneCue.Time) * effects[effect].Speed : 0,
                    input, audioPeaks, sceneCue.Id);

            foreach (var (row, active) in stripCues[strip.Id])
            {
                var cue = active!;
                var effect = effects[cue.EffectId!.Value];
                var context = SampleContext(effect, strip.LedCount, strip.LedCount,
                    (position - cue.Time) * effect.Speed, input, audioPeaks, cue.Id, cue.Id);
                for (int i = 0; i < pixels.Length; i++)
                {
                    var color = effectRenderer.Sample(effect, effect.Color, context with { PixelIndex = i });
                    pixels[i] = BlendPixel(pixels[i], color, row.Blend, 1);
                }
            }
        });
        audioPeaks?.EndFrame();
        return frames;
    }

    public static IReadOnlyList<DeviceFrame> Render(StudioProject project, TimeSpan position, ReactiveInput input = default) =>
        RenderScene(project, position, input, null);

    public static IReadOnlyList<DeviceFrame> Render(StudioProject project, TimeSpan position, ReactiveInput input,
        AudioLevelPeakHistory audioPeaks) => RenderScene(project, position, input, audioPeaks);

    private static IReadOnlyList<DeviceFrame> RenderScene(StudioProject project, TimeSpan position, ReactiveInput input,
        AudioLevelPeakHistory? audioPeaks)
    {
        ProjectValidator.Validate(project);
        if (position < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(position));
        var speeds = project.Effects.ToDictionary(e => e.Id, e => e.Speed);
        var cycles = ActiveScene(project)?.Layers.Where(l => l.EffectId is not null)
            .ToDictionary(l => l.Id, l => position.TotalSeconds * speeds[l.EffectId!.Value]);
        audioPeaks?.BeginFrame(project.ActiveSceneId, null);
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
        var layers = LayersByStrip(scene);
        return RenderFrames(project, (strip, pixels) =>
            RenderLayers(strip, pixels, layers[strip.Id], effects, layer => cycles(layer.Id), input, audioPeaks));
    }

    private static ILookup<Guid, EffectLayer> LayersByStrip(Scene? scene) =>
        (scene?.Layers ?? []).AsEnumerable().Reverse().Where(layer => layer.Enabled).ToLookup(layer => layer.StripId);

    private static IReadOnlyList<DeviceFrame> RenderFrames(StudioProject project, Action<LedStrip, LinearRgb[]> composite) =>
        project.Devices.Select(device =>
        {
            var bytes = new byte[device.Strips.Sum(strip => strip.LedCount) * 3];
            var offset = 0;
            foreach (var strip in device.Strips.OrderBy(strip => strip.HardwareIndex))
            {
                if (!strip.Enabled || strip.LedCount == 0)
                {
                    offset += strip.LedCount * 3;
                    continue;
                }

                var pixels = new LinearRgb[strip.LedCount];
                composite(strip, pixels);
                foreach (var pixel in pixels)
                {
                    bytes[offset++] = Byte(pixel.R);
                    bytes[offset++] = Byte(pixel.G);
                    bytes[offset++] = Byte(pixel.B);
                }
            }
            return new DeviceFrame(device.Id, bytes);
        }).ToArray();

    private static void RenderLayers(LedStrip strip, LinearRgb[] pixels, IEnumerable<EffectLayer> layers,
        IReadOnlyDictionary<Guid, EffectDefinition> effects, Func<EffectLayer, double> cycles,
        ReactiveInput input, AudioLevelPeakHistory? audioPeaks, Guid? cueId = null)
    {
        foreach (var layer in layers)
        {
            var end = Math.Min(strip.LedCount, layer.StartLed + (layer.LedCount ?? strip.LedCount));
            var length = end - layer.StartLed;
            if (length <= 0) continue;

            var effect = layer.EffectId is Guid sourceId ? effects[sourceId] : null;
            var color = layer.ColorOverride ?? effect?.Color ?? default;
            var brightness = (input.LayerBrightnessAudio ?? input.Audio).Get(layer.AudioResponse);
            var context = effect is not null && !layer.UseVideoRow
                ? SampleContext(effect, strip.LedCount, length, cycles(layer), input, audioPeaks, layer.Id, cueId)
                : default;
            bool filterOnly = effect is null && !layer.UseVideoRow;
            var mode = filterOnly ? BlendMode.Normal : layer.Blend;
            for (int i = layer.StartLed; i < end; i++)
            {
                var lower = pixels[i];
                var source = layer.UseVideoRow
                    ? BasicEffectRenderer.SampleVideoRow(input.VideoRow.Span, i - layer.StartLed, length)
                    : effect is null ? lower : effectRenderer.Sample(effect, color, context with { PixelIndex = i - layer.StartLed });
                foreach (var filter in layer.Filters)
                    if (filter.Enabled) source = Filter(source, filter);
                source = new(source.R * brightness, source.G * brightness, source.B * brightness);
                pixels[i] = BlendPixel(lower, source, mode, layer.Opacity);
            }
        }
    }

    private static EffectSampleContext SampleContext(EffectDefinition effect, int stripCount, int count,
        double cycles, ReactiveInput input, AudioLevelPeakHistory? audioPeaks, Guid sourceId, Guid? cueId)
    {
        double level = effect.Kind == EffectKind.AudioLevel ? input.Audio.Get(effect.AudioLevelSource) : 0;
        double peak = effect is { Kind: EffectKind.AudioLevel, AudioLevelPeakHoldMilliseconds: > 0 }
            ? audioPeaks?.Sample(sourceId, effect, level, cueId) ?? 0 : 0;
        return new(cycles, 0, count)
        {
            Audio = input.Audio, AudioLevel = level, AudioPeak = peak, StripPixelCount = stripCount, VideoRow = input.VideoRow
        };
    }

    private static LinearRgb BlendPixel(LinearRgb lower, LinearRgb upper, BlendMode mode, double opacity) =>
        new(Blend(lower.R, upper.R, mode, opacity), Blend(lower.G, upper.G, mode, opacity), Blend(lower.B, upper.B, mode, opacity));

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

    private static LinearRgb Filter(LinearRgb pixel, ColorFilter filter)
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
        return new(rgb.Item1 + m, rgb.Item2 + m, rgb.Item3 + m);
    }
}
