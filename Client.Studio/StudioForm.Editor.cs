using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private (Guid SceneId, Item Item)? editorSceneSelection;
    private Item? editedItem;
    private object? editorProperties;

    private void ActivateLibraryEditor()
    {
        editorSceneSelection = null;
        RefreshEditor();
    }

    private void SelectSceneRow(DataGridViewRow row)
    {
        if (updating || sceneId is not Guid scene || row.Tag is not LayerRow selection) return;

        var target = (scene, selection.LayerId is Guid layer ? new Item("Layer", layer) : new Item("Strip", selection.StripId));
        if (editorSceneSelection == target && layerId == selection.LayerId && stripId == selection.StripId) return;

        UpdateLayerSelection(row);
        editorSceneSelection = target;
        RefreshEditor();
    }

    private void RefreshEditor()
    {
        var project = model.Project;
        var scene = project.Scenes.FirstOrDefault(s => s.Id == sceneId);
        var item = library.SelectedNode?.Tag as Item;
        if (editorSceneSelection is { } selection)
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
            case { Kind: "Effect" } when project.Effects.FirstOrDefault(e => e.Id == item.Id) is { } effect:
                selectedEffect = effect;
                if (editorProperties is EffectInspector effectProperties)
                    effectProperties.Update(effect);
                else
                    editorProperties = new EffectInspector(effect, edit => model.EditEffect(effect.Id, edit));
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
            case { Kind: "Look" } when project.Collections.FirstOrDefault(l => l.Id == item.Id) is { } look:
                editorProperties ??= new LookProperties(
                    () => model.Project.Collections.FirstOrDefault(l => l.Id == look.Id)?.Name ?? look.Name,
                    name => model.EditCollection(look.Id, l => l with { Name = name }),
                    () => EditLookScenes(look.Id, editor));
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
            editor.ShowProperties(item.Kind == "Strip" ? "LED strip" : item.Kind, editorProperties, editAllowed);
        else
            editor.ShowEmpty();

        effectEditor.ShowEffect(selectedEffect);
    }
}
