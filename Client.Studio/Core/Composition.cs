using System.Text.Json.Serialization;

namespace Visualedizer.Core;

public enum BlendMode { Normal, Add, Multiply, Screen }
public enum EffectKind
{
    Solid, Gradient, Rainbow, Chase, Pulse, Sparkle, LedStrobe, AudioLevel,
    SparkleAndFlash, AudioBands, ScreenVideoColors
}
public enum AudioResponse { None, Volume, Bass, Mid, Treble }
public enum AudioSignal { Rms, Bass, Mid, Treble }
public enum AudioLevelDirection { StartToEnd, EndToStart, MidToOut }
public enum AudioLevelFillStyle { Solid, Gradient, Rainbow }
public enum ChaseMode { StartToEnd = 0, Bounce = 1, EndToStart = 2 }

public sealed record EffectDefinition
{
    public const int MaxAudioLevelPeakHoldMilliseconds = 10_000;
    public const int MaxChaseTrailFadeMilliseconds = 10_000;
    public static readonly RgbColor DefaultAudioBandsTrebleColor = new(96, 255, 96);

    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public RgbColor Color { get; init; } = new(255, 96, 32);
    public EffectKind Kind { get; init; }
    public RgbColor SecondaryColor { get; init; } = new(32, 96, 255);
    public double Speed { get; init; } = 0.5;
    public double Width { get; init; } = 0.2;
    public bool Reverse { get; init; }
    public int Seed { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ChaseMode ChaseMode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ChaseTrailFadeMilliseconds { get; init; }
    // Older looping Chase effects stored their direction in the shared Reverse flag.
    [JsonIgnore]
    public ChaseMode EffectiveChaseMode => ChaseMode == ChaseMode.StartToEnd && Reverse
        ? ChaseMode.EndToStart : ChaseMode;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AudioSignal AudioLevelSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AudioLevelDirection AudioLevelDirection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AudioLevelFillStyle AudioLevelFillStyle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RgbColor AudioLevelBackground { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AudioLevelDash { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AudioLevelDashPercent { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AudioLevelPeakHoldMilliseconds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SparkleFlashEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RgbColor? AudioBandsTrebleColor { get; init; }
}

// Filters transform incoming pixels in list order; neutral values are defaults.
public sealed record ColorFilter
{
    public bool Enabled { get; init; } = true;
    public double Brightness { get; init; } = 1;
    public double Saturation { get; init; } = 1;
    public double HueDegrees { get; init; }
}

public sealed record EffectLayer
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required Guid StripId { get; init; }
    // A null source is a filter-only layer operating on the accumulated pixels.
    public Guid? EffectId { get; init; }
    public RgbColor? ColorOverride { get; init; }
    public bool Enabled { get; init; } = true;
    public int StartLed { get; init; }
    public int? LedCount { get; init; }
    public double Opacity { get; init; } = 1;
    public BlendMode Blend { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseVideoRow { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public AudioResponse AudioResponse { get; init; }
    public List<ColorFilter> Filters { get; init; } = [];
}

public sealed record Scene
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public List<EffectLayer> Layers { get; init; } = [];
}

public enum CueOrigin { Manual, Generated }

public sealed record TimelineRow(Guid Id, Guid StripId, BlendMode Blend = BlendMode.Normal);

public sealed record Cue(Guid Id, double Time, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SceneId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RowId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? EffectId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? EndTime { get; init; }
    public bool Enabled { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CueOrigin Origin { get; init; }

    public bool IsActiveAt(double position) => Enabled && Time <= position && (EndTime is not double end || position < end);
}

internal static class CompositionValidator
{
    public static void Validate(StudioProject project, HashSet<Guid> ids)
    {
        static void Require(bool ok, string message) { if (!ok) throw new ProjectValidationException(message); }
        void Identity(Guid id, string name)
        {
            Require(id != Guid.Empty && ids.Add(id), "All entity IDs must be nonempty and globally unique.");
            Require(!string.IsNullOrWhiteSpace(name), "Library items and layers need a name.");
        }
        const int maxScenes = 512;
        const int maxLayersPerScene = 4096;
        const int maxProjectLayers = 257 * maxLayersPerScene; // Each of 256 legacy looks could use every original layer.
        Require(project.Effects is { Count: <= 1024 } && project.Scenes is { Count: <= maxScenes }, "Library limits are 1024 effects and 512 scenes.");
        var effects = new HashSet<Guid>();
        foreach (var effect in project.Effects!)
        {
            Require(effect is not null, "An effect cannot be null.");
            Identity(effect!.Id, effect.Name); effects.Add(effect.Id);
            Require(Enum.IsDefined(effect.Kind), "Effect type is invalid.");
            Require(Enum.IsDefined(effect.ChaseMode), "Chase mode is invalid.");
            Require(effect.ChaseTrailFadeMilliseconds is >= 0 and <= EffectDefinition.MaxChaseTrailFadeMilliseconds,
                "Chase trail fade must be 0–10,000 ms.");
            Require(Enum.IsDefined(effect.AudioLevelSource) && Enum.IsDefined(effect.AudioLevelDirection) &&
                Enum.IsDefined(effect.AudioLevelFillStyle), "Audio Level settings are invalid.");
            Require(effect.AudioLevelDashPercent is >= 0 and <= 100, "Audio Level dash length must be 0–100%.");
            Require(effect.AudioLevelPeakHoldMilliseconds is >= 0 and <= EffectDefinition.MaxAudioLevelPeakHoldMilliseconds,
                "Audio Level peak hold must be 0–10,000 ms.");
            Require(double.IsFinite(effect.Speed) && effect.Speed is >= 0 and <= 20, "Effect speed must be 0–20 cycles per second.");
            Require(double.IsFinite(effect.Width) && effect.Width is >= 0.01 and <= 1, "Effect width/duty must be 0.01–1.");
        }
        var strips = project.Devices.SelectMany(d => d.Strips).Select(s => s.Id).ToHashSet();
        var scenes = new HashSet<Guid>();
        var totalLayers = 0;
        foreach (var scene in project.Scenes!)
        {
            Require(scene is not null, "A scene cannot be null.");
            Identity(scene!.Id, scene.Name); scenes.Add(scene.Id);
            Require(scene.Layers is { Count: <= maxLayersPerScene }, $"A scene supports at most {maxLayersPerScene} layers.");
            totalLayers += scene.Layers!.Count;
            Require(totalLayers <= maxProjectLayers, $"A project supports at most {maxProjectLayers} layers.");
            foreach (var layer in scene.Layers)
            {
                Require(layer is not null, "A layer cannot be null.");
                Identity(layer!.Id, layer.Name);
                Require(strips.Contains(layer.StripId), "A layer references a missing strip. Remove or reroute its layers first.");
                Require(layer.EffectId is null || effects.Contains(layer.EffectId.Value), "A layer references a missing effect. Replace or remove its layers first.");
                Require(layer.EffectId is not null || layer.ColorOverride is null, "A filter-only layer cannot override an effect color.");
                Require(layer.StartLed is >= 0 and <= ProjectValidator.MaxLedsPerStrip && (layer.LedCount is null || layer.LedCount is >= 0 and <= ProjectValidator.MaxLedsPerStrip), "Layer range is invalid.");
                Require(double.IsFinite(layer.Opacity) && layer.Opacity is >= 0 and <= 1 && Enum.IsDefined(layer.Blend), "Layer opacity or blend mode is invalid.");
                Require(Enum.IsDefined(layer.AudioResponse), "Layer audio response is invalid.");
                Require(layer.Filters is { Count: <= 16 }, "A layer supports at most 16 filters.");
                foreach (var filter in layer.Filters!)
                    Require(filter is not null && double.IsFinite(filter.Brightness) && filter.Brightness is >= 0 and <= 4 && double.IsFinite(filter.Saturation) && filter.Saturation is >= 0 and <= 4 && double.IsFinite(filter.HueDegrees) && filter.HueDegrees is >= -360 and <= 360, "Filter values must be finite: brightness/saturation 0–4, hue -360–360.");
            }
        }
        Require(project.ActiveSceneId is null || scenes.Contains(project.ActiveSceneId.Value), "The active scene is missing.");
        Require(project.DefaultLiveSceneId is null || scenes.Contains(project.DefaultLiveSceneId.Value), "The default live scene is missing.");
        var sources = new HashSet<Guid>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Require(project.MediaSources is not null && project.Playlist is not null, "Media sources and playlist are required.");
        foreach (var source in project.MediaSources!)
        {
            Require(source is not null && source.Id != Guid.Empty && ids.Add(source.Id), "Media sources need unique IDs.");
            Require(!string.IsNullOrWhiteSpace(source!.Path) && paths.Add(source.Path), "Media sources need unique, nonempty paths.");
            sources.Add(source.Id);
        }
        foreach (var entry in project.Playlist!)
        {
            Require(entry is not null && entry.Id != Guid.Empty && ids.Add(entry.Id), "Playlist entries need unique IDs.");
            Require(sources.Contains(entry!.MediaId), "A playlist entry references missing media.");
            ValidateTimeline(entry.Rows, entry.Cues);
        }
        ValidateTimeline(project.DemoRows, project.DemoCues);

        void ValidateTimeline(List<TimelineRow>? rows, List<Cue>? cues)
        {
            Require(rows is not null, "Timeline rows are required.");
            var rowIds = new HashSet<Guid>();
            foreach (var row in rows!)
            {
                Require(row is not null && row.Id != Guid.Empty && ids.Add(row.Id), "Timeline rows need unique IDs.");
                Require(strips.Contains(row!.StripId), "A timeline row references a missing strip.");
                Require(Enum.IsDefined(row.Blend), "Timeline row blend mode is invalid.");
                rowIds.Add(row.Id);
            }
            Require(cues is not null, "Timeline cues are required.");
            foreach (var cue in cues!)
            {
                Require(cue is not null && cue.Id != Guid.Empty && ids.Add(cue.Id), "Timeline cues need unique IDs.");
                Require(double.IsFinite(cue!.Time) && cue.Time >= 0 && cue.Time < TimeSpan.MaxValue.TotalSeconds,
                    "Cue time must be a nonnegative number of seconds.");
                Require(cue.EndTime is null || (cue.EndTime > cue.Time && cue.EndTime < TimeSpan.MaxValue.TotalSeconds),
                    "A duration cue needs a finite end time later than its start.");
                Require(Enum.IsDefined(cue.Origin), "Cue origin is invalid.");
                if (cue.RowId is Guid rowId)
                {
                    Require(rowIds.Contains(rowId), "A cue references a row outside its timeline.");
                    Require(cue.SceneId is null && cue.EffectId is Guid effectId && effects.Contains(effectId),
                        "A strip row cue needs an existing effect.");
                }
                else
                    Require(cue.EffectId is null && cue.SceneId is Guid sceneId && scenes.Contains(sceneId),
                        "An All Strips cue needs an existing scene.");
            }
        }
    }
}
