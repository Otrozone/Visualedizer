using System.Text.Json.Serialization;

namespace Visualedizer.Core;

public enum BlendMode { Normal, Add, Multiply, Screen }
public enum EffectKind { Solid, Gradient, Rainbow, Chase, Pulse, Sparkle, LedStrobe, AudioLevel }
public enum AudioResponse { None, Volume, Bass, Mid, Treble }
public enum AudioSignal { Rms, Bass, Mid, Treble }
public enum AudioLevelDirection { StartToEnd, EndToStart, MidToOut }
public enum AudioLevelFillStyle { Solid, Gradient, Rainbow }

public sealed record EffectDefinition
{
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
    public AudioSignal AudioLevelSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AudioLevelDirection AudioLevelDirection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AudioLevelFillStyle AudioLevelFillStyle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RgbColor AudioLevelBackground { get; init; }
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

public sealed record SceneCollection
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public List<Guid> SceneIds { get; init; } = [];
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
        Require(project.Effects is { Count: <= 1024 } && project.Scenes is { Count: <= 256 } && project.Collections is { Count: <= 256 }, "Library limits are 1024 effects, 256 scenes and 256 collections.");
        var effects = new HashSet<Guid>();
        foreach (var effect in project.Effects!)
        {
            Require(effect is not null, "An effect cannot be null.");
            Identity(effect!.Id, effect.Name); effects.Add(effect.Id);
            Require(Enum.IsDefined(effect.Kind), "Effect type is invalid.");
            Require(Enum.IsDefined(effect.AudioLevelSource) && Enum.IsDefined(effect.AudioLevelDirection) &&
                Enum.IsDefined(effect.AudioLevelFillStyle), "Audio Level settings are invalid.");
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
            Require(scene.Layers is { Count: <= 256 }, "A scene supports at most 256 layers.");
            totalLayers += scene.Layers!.Count;
            Require(totalLayers <= 4096, "A project supports at most 4096 layers.");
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
        foreach (var collection in project.Collections!)
        {
            Require(collection is not null, "A collection cannot be null.");
            Identity(collection!.Id, collection.Name);
            Require(collection.SceneIds is { Count: <= 256 } && collection.SceneIds.All(scenes.Contains) && collection.SceneIds.Distinct().Count() == collection.SceneIds.Count, "Collections need unique references to existing scenes (at most 256).");
        }
        Require(project.ActiveCollectionId is null || project.Collections.Any(c => c.Id == project.ActiveCollectionId), "The active collection is missing.");
    }
}
