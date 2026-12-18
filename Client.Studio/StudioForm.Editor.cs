using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private (Guid SceneId, Item Item)? editorSceneSelection;
    private Guid? editorCueId;
    private Item? editedItem;
    private object? editorProperties;

    private void ActivateLibraryEditor()
    {
        editorSceneSelection = null;
        editorCueId = null;
        editorTrackId = null;
        RefreshEditor();
    }

    private void SelectSceneRow(DataGridViewRow row)
    {
        if (updating || sceneId is not Guid scene || row.Tag is not LayerRow selection) return;

        var target = (scene, selection.LayerId is Guid layer ? new Item("Layer", layer) : new Item("Strip", selection.StripId));
        if (editorCueId is null && editorTrackId is null && editorSceneSelection == target && layerId == selection.LayerId && stripId == selection.StripId) return;

        UpdateLayerSelection(row);
        editorSceneSelection = target;
        editorCueId = null;
        editorTrackId = null;
        RefreshEditor();
    }

    private void RefreshEditor()
    {
        var project = model.Project;
        var scene = project.Scenes.FirstOrDefault(s => s.Id == sceneId);
        var cue = TimelineCues.FirstOrDefault(cue => cue.Id == editorCueId);
        var track = project.Playlist.FirstOrDefault(entry => entry.Id == editorTrackId);
        var item = library.SelectedNode?.Tag as Item;
        if (cue is not null)
            item = new Item("Cue", cue.Id);
        else if (track is not null)
            item = new Item("Track", track.Id);
        else if (editorSceneSelection is { } selection)
        {
            if (scene?.Id == selection.SceneId && (selection.Item.Kind == "Strip"
                ? project.Devices.Any(d => d.Strips.Any(s => s.Id == selection.Item.Id))
                : layerId == selection.Item.Id))
                item = selection.Item;
            else
                editorSceneSelection = null;
        }

        if (item != editedItem)
        {
            editedItem = item;
            editorProperties = null;
        }

        EffectDefinition? selectedEffect = null;
        switch (item)
        {
            case { Kind: "Cue" } when cue is not null:
                if (editorProperties is not CueProperties cueProperties)
                {
                    var entryId = loadedTrackId;
                    cueProperties = new CueProperties(cue, change => model.EditCue(entryId, cue.Id, change));
                    editorProperties = cueProperties;
                }
                cueProperties.Update(cue, project);
                break;
            case { Kind: "Track" } when track is not null:
                editorProperties = DescribeTrack(track);
                break;
            case { Kind: "Media" } when project.MediaSources.FirstOrDefault(source => source.Id == item.Id) is { } media:
                editorProperties = DescribeMedia(media, project.Playlist.Where(entry => entry.MediaId == media.Id).Sum(entry => entry.Cues.Count));
                break;
            case { Kind: "Effect" } when project.Effects.FirstOrDefault(e => e.Id == item.Id) is { } effect:
                selectedEffect = effect;
                bool showReverse = effect.Kind != EffectKind.Chase;
                if (editorProperties is EffectInspector effectProperties &&
                    (effectProperties is DirectionalEffectInspector) == showReverse)
                    effectProperties.Update(effect);
                else
                {
                    Action<Func<EffectDefinition, EffectDefinition>> edit = change => model.EditEffect(effect.Id, change);
                    editorProperties = showReverse ? new DirectionalEffectInspector(effect, edit) : new EffectInspector(effect, edit);
                }
                break;
            case { Kind: "Scene" } when project.Scenes.FirstOrDefault(s => s.Id == item.Id) is { } selectedScene:
                editorProperties ??= new NameProperties(
                    () => model.Project.Scenes.FirstOrDefault(s => s.Id == selectedScene.Id)?.Name ?? selectedScene.Name,
                    name => model.EditScene(selectedScene.Id, s => s with { Name = name }));
                break;
            case { Kind: "Layer" } when scene?.Layers.FirstOrDefault(l => l.Id == item.Id) is { } layer:
                selectedEffect = project.Effects.FirstOrDefault(effect => effect.Id == layer.EffectId);
                var strips = StripChoice.FromEnabledStrips(project.Devices);
                if (editorProperties is LayerInspector layerProperties)
                    layerProperties.Update(layer, strips, project.Effects);
                else
                    editorProperties = new LayerInspector(layer, strips, project.Effects,
                        edit => model.EditLayer(scene.Id, layer.Id, edit));
                break;
            case { Kind: "Device" } when project.Devices.FirstOrDefault(d => d.Id == item.Id) is { } device:
                editorProperties ??= new DeviceProperties(
                    () => model.Project.Devices.FirstOrDefault(d => d.Id == device.Id) ?? device,
                    edit => model.EditDevice(device.Id, edit));
                break;
            case { Kind: "Strip" } when project.Devices.SelectMany(d => d.Strips).FirstOrDefault(s => s.Id == item.Id) is { } strip:
                editorProperties ??= new StripProperties(
                    () => model.Project.Devices.SelectMany(d => d.Strips).FirstOrDefault(s => s.Id == strip.Id) ?? strip,
                    edit => model.EditStrip(strip.Id, edit));
                break;
            default:
                editorProperties = null;
                break;
        }

        bool editAllowed = !model.IsRunning || item?.Kind is not ("Device" or "Strip");
        inspector.Enabled = !busy && editAllowed;
        if (inspector.SelectedObject != editorProperties)
            inspector.SelectedObject = editorProperties;
        else if (editorProperties is not null)
            inspector.Refresh();

        if (item is not null && editorProperties is not null)
        {
            var caption = item.Kind switch
            {
                "Strip" => "LED strip",
                "Cue" when timeline.SelectedCueIds.Count > 1 => $"Primary cue ({timeline.SelectedCueIds.Count} selected)",
                "Cue" => cue?.EndTime is null ? "Point cue" : "Duration cue",
                _ => item.Kind
            };
            editor.ShowProperties(caption, editorProperties, editAllowed);
        }
        else
            editor.ShowEmpty();

        effectEditor.ShowEffect(selectedEffect);
    }
}
