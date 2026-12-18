using Visualedizer.Core;

namespace Visualedizer.App;

public sealed partial class MainViewModel
{
    public Guid AddEffect(EffectKind kind = EffectKind.Solid, string name = "Solid effect")
    {
        var id = Guid.NewGuid();
        Edit(p => p with { Effects = [.. p.Effects, new() { Id = id, Name = name, Kind = kind }] });
        return id;
    }
    public Guid AddScene()
    {
        var id = Guid.NewGuid();
        Edit(p => p with { Scenes = [.. p.Scenes, new() { Id = id, Name = "New scene" }] });
        return id;
    }
    public void EditEffect(Guid id, Func<EffectDefinition, EffectDefinition> edit) => Edit(p => p with { Effects = p.Effects.Select(e => e.Id == id ? edit(e) : e).ToList() });
    public void EditScene(Guid id, Func<Scene, Scene> edit) => Edit(p => p with { Scenes = p.Scenes.Select(s => s.Id == id ? edit(s) : s).ToList() });
    public void EditLayer(Guid sceneId, Guid layerId, Func<EffectLayer, EffectLayer> edit) => EditScene(sceneId, s => s with { Layers = s.Layers.Select(l => l.Id == layerId ? edit(l) : l).ToList() });
    public void EditCues(Guid? entryId, Func<List<Cue>, List<Cue>> edit) => Edit(p => entryId is null
        ? p with { DemoCues = edit(p.DemoCues) }
        : p with { Playlist = p.Playlist.Select(entry => entry.Id == entryId ? entry with { Cues = edit(entry.Cues) } : entry).ToList() });

    public void EditCue(Guid? entryId, Guid cueId, Func<Cue, Cue> edit) =>
        EditCues(entryId, cues => cues.Select(cue => cue.Id == cueId ? edit(cue) : cue).ToList());

    internal void EditTimelineRows(Guid? entryId, Action<List<TimelineRow>, List<Cue>> edit) => Edit(project =>
    {
        if (entryId is null)
            edit(project.DemoRows, project.DemoCues);
        else if (project.Playlist.Find(entry => entry.Id == entryId) is { } entry)
            edit(entry.Rows, entry.Cues);
        return project;
    });

    internal Guid? ImportMedia(IEnumerable<string> paths, bool addToPlaylist)
    {
        Guid? firstEntry = null;
        Edit(p =>
        {
            var sources = p.MediaSources.ToDictionary(source => source.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!sources.TryGetValue(path, out var source))
                {
                    source = new(Guid.NewGuid(), path);
                    sources.Add(path, source);
                    p.MediaSources.Add(source);
                }
                if (addToPlaylist)
                {
                    var entry = new PlaylistEntry(Guid.NewGuid(), source.Id);
                    firstEntry ??= entry.Id;
                    p.Playlist.Add(entry);
                }
            }
            return p;
        });
        return firstEntry;
    }

    internal Guid AppendMedia(Guid sourceId)
    {
        var entry = new PlaylistEntry(Guid.NewGuid(), sourceId);
        Edit(p => p with { Playlist = [.. p.Playlist, entry] });
        return entry.Id;
    }

    internal void RelinkMedia(Guid sourceId, string path)
    {
        path = Path.GetFullPath(path);
        Edit(p =>
        {
            var existing = p.MediaSources.FirstOrDefault(source => source.Id != sourceId &&
                StringComparer.OrdinalIgnoreCase.Equals(source.Path, path));
            if (existing is null)
                return p with { MediaSources = p.MediaSources.Select(source => source.Id == sourceId ? source with { Path = path } : source).ToList() };

            return p with
            {
                MediaSources = p.MediaSources.Where(source => source.Id != sourceId).ToList(),
                Playlist = p.Playlist.Select(entry => entry.MediaId == sourceId ? entry with { MediaId = existing.Id } : entry).ToList()
            };
        });
    }

    internal void RemoveMedia(Guid sourceId) => Edit(p =>
    {
        if (p.Playlist.Any(entry => entry.MediaId == sourceId))
            throw new ProjectValidationException("Remove this file's playlist entries before removing it from the Library.");
        return p with { MediaSources = p.MediaSources.Where(source => source.Id != sourceId).ToList() };
    });

    internal void RemovePlaylistEntry(Guid entryId) =>
        Edit(p => p with { Playlist = p.Playlist.Where(entry => entry.Id != entryId).ToList() });

    internal void MovePlaylistEntry(Guid entryId, int offset) => Edit(p =>
    {
        var index = p.Playlist.FindIndex(entry => entry.Id == entryId);
        var next = index + offset;
        if (index >= 0 && next >= 0 && next < p.Playlist.Count)
            (p.Playlist[index], p.Playlist[next]) = (p.Playlist[next], p.Playlist[index]);
        return p;
    });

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

    public bool IsEffectInUse(Guid id) => Project.Scenes.Any(scene => scene.Layers.Any(layer => layer.EffectId == id)) ||
        Project.DemoCues.Concat(Project.Playlist.SelectMany(entry => entry.Cues)).Any(cue => cue.EffectId == id);

    internal bool CanApplyEffectToAllLayers(Guid sceneId, Guid layerId) =>
        EffectToApply(Project.Scenes.Find(scene => scene.Id == sceneId), layerId) is not null;

    internal void ApplyEffectToAllLayers(Guid sceneId, Guid layerId) => EditScene(sceneId, scene =>
    {
        if (EffectToApply(scene, layerId) is not Guid effectId) return scene;

        return scene with
        {
            Layers = scene.Layers.Select(layer => layer.Id == layerId
                ? layer
                : layer with { EffectId = effectId, UseVideoRow = false }).ToList()
        };
    });

    private static Guid? EffectToApply(Scene? scene, Guid layerId)
    {
        if (scene is null || scene.Layers.Find(layer => layer.Id == layerId) is not { EffectId: Guid effectId, UseVideoRow: false })
            return null;

        return scene.Layers.Exists(layer => layer.Id != layerId && (layer.EffectId != effectId || layer.UseVideoRow))
            ? effectId
            : null;
    }

    public void RemoveEffect(Guid id)
    {
        if (IsEffectInUse(id)) throw new ProjectValidationException("This effect is in use. Reassign or remove its layers or cues first.");
        Edit(p => p with { Effects = p.Effects.Where(e => e.Id != id).ToList() });
    }
    public void RemoveScene(Guid id) => Edit(p => p with
    {
        Scenes = p.Scenes.Where(scene => scene.Id != id).ToList(),
        DemoCues = p.DemoCues.Where(cue => cue.SceneId != id).ToList(),
        Playlist = p.Playlist.Select(entry => entry with { Cues = entry.Cues.Where(cue => cue.SceneId != id).ToList() }).ToList(),
        ActiveSceneId = p.ActiveSceneId == id ? null : p.ActiveSceneId,
        DefaultLiveSceneId = p.DefaultLiveSceneId == id ? null : p.DefaultLiveSceneId
    });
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
