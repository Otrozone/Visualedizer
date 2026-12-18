using System.ComponentModel;
using System.Drawing.Design;
using System.Globalization;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class NameProperties(Func<string> getName, Action<string> changeName)
{
    [Category("General")]
    public string Name { get => getName(); set => changeName(value.Trim()); }
}

internal sealed class CueProperties(Cue cue, Action<Func<Cue, Cue>> edit)
{
    private Cue current = cue;
    internal bool UsesEffect => current.RowId is not null;
    internal SceneChoice[] Scenes { get; private set; } = [];
    internal EffectChoice[] Effects { get; private set; } = [];
    internal SceneChoice AssignedScene
    {
        get => Scenes.Single(scene => scene.Id == current.SceneId);
        set
        {
            if (value.Id == current.SceneId) return;
            Change(cue => cue with { SceneId = value.Id });
        }
    }
    internal EffectChoice AssignedEffect
    {
        get => Effects.Single(effect => effect.Id == current.EffectId);
        set
        {
            if (value.Id != current.EffectId) Change(cue => cue with { EffectId = value.Id });
        }
    }

    [Category("Cue"), DisplayName("Source")] public string Source => UsesEffect ? AssignedEffect.Label : AssignedScene.Label;
    [Category("Cue"), DisplayName("Start (s)")] public double StartSeconds => current.Time;
    [Category("Cue"), DisplayName("End (s)")] public double? EndSeconds => current.EndTime;
    [Category("Cue"), DisplayName("Duration (s)")] public double? DurationSeconds => current.EndTime - current.Time;

    internal void Update(Cue cue, StudioProject project)
    {
        current = cue;
        if (UsesEffect)
            Effects = EffectChoice.FromEffects(project.Effects).Where(effect => effect.Id is not null).ToArray();
        else
            Scenes = SceneChoice.FromScenes(project.Scenes);
    }

    internal void SetStart(string text) => Change(cue => cue with { Time = ParseSeconds(text) });
    internal void SetEnd(string text) => Change(cue => cue with { EndTime = ParseSeconds(text) });

    private static double ParseSeconds(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && double.IsFinite(value)
            ? value : throw new ProjectValidationException("Enter a time in seconds.");

    private void Change(Func<Cue, Cue> change)
    {
        edit(change);
        current = change(current);
    }
}

internal sealed record SceneChoice(Guid Id, string Label)
{
    internal static SceneChoice[] FromScenes(IReadOnlyList<Scene> scenes)
    {
        var choices = new List<SceneChoice>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scene in scenes)
        {
            var label = scene.Name;
            for (int suffix = 2; !labels.Add(label); suffix++)
                label = $"{scene.Name} ({suffix})";
            choices.Add(new(scene.Id, label));
        }
        return choices.ToArray();
    }
}

internal sealed class LayerInspector(EffectLayer layer, StripChoice[] strips, IReadOnlyList<EffectDefinition> effects,
    Action<Func<EffectLayer, EffectLayer>> edit)
{
    internal EffectLayer Current { get; private set; } = layer;
    internal StripChoice[] Strips { get; private set; } = strips;
    internal EffectChoice[] Effects { get; private set; } = EffectChoice.FromEffects(effects);

    internal void Update(EffectLayer layer, StripChoice[] strips, IReadOnlyList<EffectDefinition> effects)
    {
        Current = layer;
        Strips = strips;
        Effects = EffectChoice.FromEffects(effects);
    }

    [Category("Layer")] public string Name { get => Current.Name; set => Change(l => l with { Name = value }); }
    [Category("Layer")] public bool Enabled { get => Current.Enabled; set => Change(l => l with { Enabled = value }); }
    [Category("Layer"), Description("The shared effect assigned to this layer."), TypeConverter(typeof(EffectChoiceConverter))]
    public EffectChoice Effect
    {
        get => Effects.Single(effect => effect.Id == Current.EffectId);
        set
        {
            if (value.Id != Current.EffectId)
                Change(l => l with { EffectId = value.Id, ColorOverride = value.Id is null ? null : l.ColorOverride });
        }
    }

    [Category("Layer"), DisplayName("LED strip"), Description("The device and LED strip this layer controls."), TypeConverter(typeof(StripChoiceConverter))]
    public StripChoice Strip
    {
        get => Strips.Single(strip => strip.Id == Current.StripId);
        set
        {
            if (value.Id != Current.StripId)
                Change(l => l with { StripId = value.Id });
        }
    }

    [Category("Input"), DisplayName("Use video row"), Description("Use the player video row or Live Input screen row as the layer's color source.")]
    public bool UseVideoRow { get => Current.UseVideoRow; set => Change(l => l with { UseVideoRow = value }); }
    [Category("Input"), DisplayName("Audio brightness"), Description("Modulate brightness using RMS volume or the selected frequency band.")]
    public AudioResponse AudioResponse { get => Current.AudioResponse; set => Change(l => l with { AudioResponse = value }); }
    [Category("Composition")] public BlendMode Blend { get => Current.Blend; set => Change(l => l with { Blend = value }); }
    [Category("Composition"), Description("Fraction from 0 to 1.")]
    public double Opacity { get => Current.Opacity; set => Change(l => l with { Opacity = value }); }
    [Category("Range")] public int StartLed { get => Current.StartLed; set => Change(l => l with { StartLed = value }); }
    [Category("Range"), Description("0 extends the layer to the end of the strip.")]
    public int LedCount { get => Current.LedCount ?? 0; set => Change(l => l with { LedCount = value == 0 ? null : value }); }
    private void Change(Func<EffectLayer, EffectLayer> update)
    {
        edit(update);
        Current = update(Current);
    }
}

internal sealed record StripChoice(Guid Id, string Label)
{
    public static StripChoice[] FromEnabledStrips(IReadOnlyList<Device> devices)
    {
        var devicesByName = devices.ToLookup(device => device.Name, StringComparer.OrdinalIgnoreCase);
        var choices = new List<StripChoice>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < devices.Count; index++)
        {
            var device = devices[index];
            var deviceLabel = devicesByName[device.Name].Count() > 1 ? $"{device.Name} (Device {index + 1})" : device.Name;
            var stripsByName = device.Strips.ToLookup(strip => strip.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var strip in device.Strips.Where(strip => strip.Enabled).OrderBy(strip => strip.HardwareIndex))
            {
                var stripLabel = stripsByName[strip.Name].Count() > 1 ? $"{strip.Name} (Output {strip.HardwareIndex + 1})" : strip.Name;
                var label = $"{deviceLabel} / {stripLabel}";
                while (!labels.Add(label))
                    label += $" (Device {index + 1}, Output {strip.HardwareIndex + 1})";
                choices.Add(new(strip.Id, label));
            }
        }

        return choices.ToArray();
    }
}

internal sealed class StripChoiceConverter : TypeConverter
{
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => context?.Instance is LayerInspector;

    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => true;

    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) =>
        new(context?.Instance is LayerInspector inspector ? inspector.Strips : Array.Empty<StripChoice>());

    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string label && context?.Instance is LayerInspector inspector)
        {
            var strip = inspector.Strips.FirstOrDefault(strip => strip.Label == label);
            if (strip is not null) return strip;
        }

        return base.ConvertFrom(context, culture, value);
    }

    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
        destinationType == typeof(string) && value is StripChoice strip
            ? strip.Label
            : base.ConvertTo(context, culture, value, destinationType);
}

internal sealed record EffectChoice(Guid? Id, string Label)
{
    internal static EffectChoice[] FromEffects(IReadOnlyList<EffectDefinition> effects)
    {
        const string none = "None";
        var choices = new List<EffectChoice> { new(null, none) };
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { none };
        foreach (var effect in effects)
        {
            var label = effect.Name;
            for (int suffix = 2; !labels.Add(label); suffix++)
                label = $"{effect.Name} ({suffix})";
            choices.Add(new(effect.Id, label));
        }

        return choices.ToArray();
    }
}

internal sealed class EffectChoiceConverter : TypeConverter
{
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => context?.Instance is LayerInspector;

    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => true;

    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) =>
        new(context?.Instance is LayerInspector inspector ? inspector.Effects : Array.Empty<EffectChoice>());

    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string label && context?.Instance is LayerInspector inspector)
        {
            var effect = inspector.Effects.FirstOrDefault(effect => effect.Label == label);
            if (effect is not null) return effect;
        }

        return base.ConvertFrom(context, culture, value);
    }

    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
        destinationType == typeof(string) && value is EffectChoice effect
            ? effect.Label
            : base.ConvertTo(context, culture, value, destinationType);
}

internal sealed class ChaseModeConverter() : EnumConverter(typeof(ChaseMode))
{
    internal static readonly ChaseMode[] Modes = [ChaseMode.StartToEnd, ChaseMode.EndToStart, ChaseMode.Bounce];

    internal static string Label(ChaseMode mode) => mode switch
    {
        ChaseMode.StartToEnd => "Start to End",
        ChaseMode.EndToStart => "End to Start",
        _ => mode.ToString()
    };

    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) => new(Modes);

    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
        destinationType == typeof(string) && value is ChaseMode mode
            ? Label(mode)
            : base.ConvertTo(context, culture, value, destinationType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
    {
        if (value is string label)
            foreach (var mode in Modes)
                if (string.Equals(label.Trim(), Label(mode), StringComparison.OrdinalIgnoreCase))
                    return mode;
        return base.ConvertFrom(context, culture, value);
    }
}

internal class EffectInspector(EffectDefinition effect, Action<Func<EffectDefinition, EffectDefinition>> edit)
{
    private EffectDefinition current = effect;
    internal void Update(EffectDefinition value) => current = value;
    [Category("Effect")] public string Name { get => current.Name; set => Change(e => e with { Name = value }); }
    [Category("Effect"), DisplayName("Type"), TypeConverter(typeof(EffectKindConverter)), Editor(typeof(EffectKindEditor), typeof(UITypeEditor))]
    public EffectKind Kind { get => current.Kind; set => Change(e => e with { Kind = value }); }
    [Category("Color")] public Color Primary { get => ToColor(current.Color); set => Change(e => e with { Color = ToRgb(value) }); }
    [Category("Color")] public Color Secondary { get => ToColor(current.SecondaryColor); set => Change(e => e with { SecondaryColor = ToRgb(value) }); }
    [Category("Animation")] public double Speed { get => current.Speed; set => Change(e => e with { Speed = value }); }
    [Category("Animation")] public double Width { get => current.Width; set => Change(e => e with { Width = value }); }
    protected bool ReverseDirection { get => current.Reverse; set => Change(e => e with { Reverse = value }); }
    [Category("Animation")] public int Seed { get => current.Seed; set => Change(e => e with { Seed = value }); }
    [Category("Chase"), DisplayName("Chase mode"), TypeConverter(typeof(ChaseModeConverter))]
    public ChaseMode ChaseMode
    {
        get => current.Kind == EffectKind.Chase ? current.EffectiveChaseMode : current.ChaseMode;
        set => Change(e => e with { ChaseMode = value, Reverse = e.Kind != EffectKind.Chase && e.Reverse });
    }
    [Category("Chase"), DisplayName("Trail fade (ms)"), Description("Time for a passed LED to fade to the background color. 0 turns the trail off.")]
    public int ChaseTrailFadeMilliseconds
    {
        get => current.ChaseTrailFadeMilliseconds;
        set => Change(e => e with { ChaseTrailFadeMilliseconds = value });
    }
    [Category("Sparkle & Flash"), DisplayName("Full-range flash")]
    public bool SparkleFlashEnabled { get => current.SparkleFlashEnabled; set => Change(e => e with { SparkleFlashEnabled = value }); }
    [Category("Audio Bands"), DisplayName("Bass color")]
    public Color BassColor { get => Primary; set => Primary = value; }
    [Category("Audio Bands"), DisplayName("Mid color")]
    public Color MidColor { get => Secondary; set => Secondary = value; }
    [Category("Audio Bands"), DisplayName("Treble color")]
    public Color TrebleColor
    {
        get => ToColor(current.AudioBandsTrebleColor ?? EffectDefinition.DefaultAudioBandsTrebleColor);
        set => Change(e => e with { AudioBandsTrebleColor = ToRgb(value) });
    }
    [Category("Audio Level"), DisplayName("Audio source")]
    public AudioSignal AudioLevelSource { get => current.AudioLevelSource; set => Change(e => e with { AudioLevelSource = value }); }
    [Category("Audio Level"), DisplayName("Fill direction")]
    public AudioLevelDirection AudioLevelDirection { get => current.AudioLevelDirection; set => Change(e => e with { AudioLevelDirection = value }); }
    [Category("Audio Level"), DisplayName("Fill style")]
    public AudioLevelFillStyle AudioLevelFillStyle { get => current.AudioLevelFillStyle; set => Change(e => e with { AudioLevelFillStyle = value }); }
    [Category("Audio Level"), DisplayName("Dash")]
    public bool AudioLevelDash { get => current.AudioLevelDash; set => Change(e => e with { AudioLevelDash = value }); }
    [Category("Audio Level"), DisplayName("Dash length (%)"), Description("Percentage of the full LED strip. 0% draws one LED.")]
    public int AudioLevelDashPercent { get => current.AudioLevelDashPercent; set => Change(e => e with { AudioLevelDashPercent = value }); }
    [Category("Audio Level"), DisplayName("Peak hold (ms)"), Description("Time to hold the peak marker. 0 turns it off.")]
    public int AudioLevelPeakHoldMilliseconds { get => current.AudioLevelPeakHoldMilliseconds; set => Change(e => e with { AudioLevelPeakHoldMilliseconds = value }); }
    [Category("Audio Level"), DisplayName("Background")]
    public Color AudioLevelBackground { get => ToColor(current.AudioLevelBackground); set => Change(e => e with { AudioLevelBackground = ToRgb(value) }); }
    private static Color ToColor(RgbColor c) => Color.FromArgb(c.R, c.G, c.B);
    private static RgbColor ToRgb(Color c) => new(c.R, c.G, c.B);
    private void Change(Func<EffectDefinition, EffectDefinition> update)
    {
        edit(update);
        current = update(current);
    }
}

internal sealed class DirectionalEffectInspector(EffectDefinition effect, Action<Func<EffectDefinition, EffectDefinition>> edit)
    : EffectInspector(effect, edit)
{
    [Category("Animation")] public bool Reverse { get => ReverseDirection; set => ReverseDirection = value; }
}
