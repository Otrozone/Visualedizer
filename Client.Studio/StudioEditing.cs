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
    public void EditEffect(Guid id, Func<EffectDefinition, EffectDefinition> edit) => Edit(p => p with { Effects = p.Effects.Select(e => e.Id == id ? edit(e) : e).ToList() });
    public void EditScene(Guid id, Func<Scene, Scene> edit) => Edit(p => p with { Scenes = p.Scenes.Select(s => s.Id == id ? edit(s) : s).ToList() });
    public void EditLayer(Guid sceneId, Guid layerId, Func<EffectLayer, EffectLayer> edit) => EditScene(sceneId, s => s with { Layers = s.Layers.Select(l => l.Id == layerId ? edit(l) : l).ToList() });
    public void EditCollection(Guid id, Func<SceneCollection, SceneCollection> edit) => Edit(p => p with { Collections = p.Collections.Select(c => c.Id == id ? edit(c) : c).ToList() });
    public void ActivateCollection(Guid? id) => Edit(p => p with { ActiveCollectionId = id });

    public Guid DuplicateEffect(Guid id)
    {
        var copyId = Guid.NewGuid();
        Edit(p =>
        {
            var source = p.Effects.Single(effect => effect.Id == id);
            return p with { Effects = [.. p.Effects, source with { Id = copyId, Name = source.Name + " copy" }] };
        });
        return copyId;
    }

    public Guid DuplicateScene(Guid id)
    {
        var copyId = Guid.NewGuid();
        Edit(p =>
        {
            var source = p.Scenes.Single(scene => scene.Id == id);
            var copy = source with
            {
                Id = copyId,
                Name = source.Name + " copy",
                Layers = source.Layers.Select(layer => layer with { Id = Guid.NewGuid(), Filters = [.. layer.Filters] }).ToList()
            };
            return p with { Scenes = [.. p.Scenes, copy] };
        });
        return copyId;
    }

    public Guid DuplicateCollection(Guid id)
    {
        var copyId = Guid.NewGuid();
        Edit(p =>
        {
            var source = p.Collections.Single(collection => collection.Id == id);
            var copy = source with { Id = copyId, Name = source.Name + " copy", SceneIds = [.. source.SceneIds] };
            return p with { Collections = [.. p.Collections, copy] };
        });
        return copyId;
    }

    public bool IsEffectInUse(Guid id) => Project.Scenes.Any(scene => scene.Layers.Any(layer => layer.EffectId == id));

    public void RemoveEffect(Guid id)
    {
        if (IsEffectInUse(id)) throw new ProjectValidationException("This effect is in use. Reassign or remove its layers first.");
        Edit(p => p with { Effects = p.Effects.Where(e => e.Id != id).ToList() });
    }
    public void RemoveScene(Guid id) => Edit(p => p with
    {
        Scenes = p.Scenes.Where(scene => scene.Id != id).ToList(),
        Collections = p.Collections.Select(collection => collection.SceneIds.Contains(id)
            ? collection with { SceneIds = collection.SceneIds.Where(sceneId => sceneId != id).ToList() }
            : collection).ToList()
    });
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
