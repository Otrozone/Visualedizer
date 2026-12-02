using System.Diagnostics;
using Visualedizer.Core;

namespace Visualedizer.Engine;

// One instance is shared by preview and output. No animation state is persisted.
public sealed class ScenePlayback
{
    private readonly object gate = new();
    private readonly Func<TimeSpan> clock;
    private readonly Dictionary<Guid, InstanceState> instances = [];
    private TimeSpan? lastTime;
    private StudioProject? published;
    private sealed record InstanceKey(Guid Source, EffectKind Kind, Guid Strip, int StripCount, int Start, int? Count);
    private sealed record InstanceState(InstanceKey Key, double Cycles, double Speed, TimeSpan Anchor);

    public ScenePlayback(Func<TimeSpan>? clock = null)
    {
        var stopwatch = Stopwatch.StartNew();
        this.clock = clock ?? (() => stopwatch.Elapsed);
    }

    public IReadOnlyList<DeviceFrame> Render(StudioProject project)
    {
        lock (gate) return RenderAt(project, clock());
    }
    public void Publish(StudioProject project)
    {
        ProjectValidator.Validate(project);
        lock (gate) published = project;
    }
    public IReadOnlyList<DeviceFrame> Render()
    {
        lock (gate) return RenderAt(published ?? throw new InvalidOperationException("Publish a project before rendering."), clock());
    }
    public IReadOnlyList<DeviceFrame> Render(StudioProject project, TimeSpan time)
    {
        lock (gate) return RenderAt(project, time);
    }
    public void Reset()
    {
        lock (gate) { instances.Clear(); lastTime = null; }
    }
    private IReadOnlyList<DeviceFrame> RenderAt(StudioProject project, TimeSpan time)
    {
        ProjectValidator.Validate(project);
        if (time < TimeSpan.Zero || (lastTime is TimeSpan previous && time < previous)) throw new ArgumentOutOfRangeException(nameof(time), "Render time must be nonnegative and monotonic. Reset before reconstructing at another position.");
        var effects = project.Effects.ToDictionary(e => e.Id);
        var strips = project.Devices.SelectMany(d => d.Strips).ToDictionary(s => s.Id);
        var sceneIds = project.Collections.FirstOrDefault(c => c.Id == project.ActiveCollectionId)?.SceneIds.ToHashSet() ?? [];
        var active = new HashSet<Guid>();
        foreach (var layer in project.Scenes.Where(s => sceneIds.Contains(s.Id)).SelectMany(s => s.Layers))
        {
            if (!layer.Enabled || !strips[layer.StripId].Enabled || layer.EffectId is not Guid effectId) continue;
            var effect = effects[effectId];
            var key = new InstanceKey(effectId, effect.Kind, layer.StripId, strips[layer.StripId].LedCount, layer.StartLed, layer.LedCount);
            if (!instances.TryGetValue(layer.Id, out var state) || state.Key != key)
                instances[layer.Id] = new(key, 0, effect.Speed, time);
            else if (state.Speed != effect.Speed)
                instances[layer.Id] = new(key, CyclesAt(state, time), effect.Speed, time);
            active.Add(layer.Id);
        }
        foreach (var id in instances.Keys.Where(id => !active.Contains(id)).ToArray()) instances.Remove(id);
        lastTime = time;
        return SceneRenderer.RenderWithCycles(project, id => instances.TryGetValue(id, out var state) ? CyclesAt(state, time) : 0);
    }
    private static double CyclesAt(InstanceState state, TimeSpan time) => state.Cycles + (time - state.Anchor).TotalSeconds * state.Speed;
}
