using Visualedizer.Core;

namespace Visualedizer.App;

public sealed partial class MainViewModel
{
    public Guid AddEffect()
    {
        var id = Guid.NewGuid();
        Edit(p => p with { Effects = [.. p.Effects, new() { Id = id, Name = "Solid effect" }] });
        return id;
    }
    public Guid AddScene()
    {
        var id = Guid.NewGuid();
        Edit(p => p with { Scenes = [.. p.Scenes, new() { Id = id, Name = "New scene" }] });
        return id;
    }
    public Guid AddCollection()
    {
        var id = Guid.NewGuid();
        Edit(p => p with { Collections = [.. p.Collections, new() { Id = id, Name = "New collection" }] });
        return id;
    }
    public void EditScene(Guid id, Func<Scene, Scene> edit) => Edit(p => p with { Scenes = p.Scenes.Select(s => s.Id == id ? edit(s) : s).ToList() });
    public void EditLayer(Guid sceneId, Guid layerId, Func<EffectLayer, EffectLayer> edit) => EditScene(sceneId, s => s with { Layers = s.Layers.Select(l => l.Id == layerId ? edit(l) : l).ToList() });
    public void EditCollection(Guid id, Func<SceneCollection, SceneCollection> edit) => Edit(p => p with { Collections = p.Collections.Select(c => c.Id == id ? edit(c) : c).ToList() });
    public void ActivateCollection(Guid? id) => Edit(p => p with { ActiveCollectionId = id });
    public void RemoveEffect(Guid id)
    {
        if (Project.Scenes.Any(s => s.Layers.Any(l => l.EffectId == id))) throw new ProjectValidationException("This effect is in use. Replace or remove its layers first.");
        Edit(p => p with { Effects = p.Effects.Where(e => e.Id != id).ToList() });
    }
    public void RemoveScene(Guid id)
    {
        if (Project.Collections.Any(c => c.SceneIds.Contains(id))) throw new ProjectValidationException("This scene is in use. Remove its collection references first.");
        Edit(p => p with { Scenes = p.Scenes.Where(s => s.Id != id).ToList() });
    }
    public void RemoveCollection(Guid id) => Edit(p => p with { Collections = p.Collections.Where(c => c.Id != id).ToList(), ActiveCollectionId = p.ActiveCollectionId == id ? null : p.ActiveCollectionId });
    public void MakeIndependent(Guid sceneId, Guid layerId)
    {
        Edit(p =>
        {
            var layer = p.Scenes.Single(s => s.Id == sceneId).Layers.Single(l => l.Id == layerId);
            if (layer.EffectId is not Guid source) throw new ProjectValidationException("Select an effect layer to make independent.");
            var copy = p.Effects.Single(e => e.Id == source) with { Id = Guid.NewGuid(), Name = p.Effects.Single(e => e.Id == source).Name + " copy" };
            return p with
            {
                Effects = [.. p.Effects, copy],
                Scenes = p.Scenes.Select(s => s.Id == sceneId ? s with { Layers = s.Layers.Select(l => l.Id == layerId ? l with { EffectId = copy.Id } : l).ToList() } : s).ToList()
            };
        });
    }
}
