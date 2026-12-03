using System.Diagnostics;
using Visualedizer.App;
using Visualedizer.Core;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm : Form
{
    private MainViewModel model = null!;
    private VideoPreview video = null!;
    private StudioDocking? docking;
    private EffectEditor effectEditor = null!;
    private readonly List<Cue> cues = [];
    private readonly Stopwatch demoClock = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private Guid? sceneId, layerId, collectionId, liveCollectionId;
    private double position, demoStart, duration = 60;
    private bool mediaLoaded, updating, busy;
    private bool closing, closePending;
    private IReadOnlyList<DeviceFrame> frames = [];
    private sealed record Item(string Kind, Guid Id);

    public StudioForm()
    {
        InitializeComponent();
        if (System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime) return;

        model = new MainViewModel(renderedFrames: () => Volatile.Read(ref frames));
        effectEditor = new EffectEditor();
        video = new VideoPreview { Dock = DockStyle.Fill };
        videoHost.Controls.Add(video);
        video.BringToFront();
        openProjectItem.Click += async (_, _) => await OpenProject();
        saveProjectItem.Click += async (_, _) => await SaveProject();
        saveProjectAsItem.Click += async (_, _) => await SaveProject(saveAs: true);
        exitItem.Click += (_, _) => Close();
        undoItem.Click += (_, _) => Edit(model.Undo);
        redoItem.Click += (_, _) => Edit(model.Redo);
        devicesItem.Click += (_, _) =>
        {
            if (busy) return;
            if (model.IsRunning) { status.Text = "Stop LEDs before editing devices."; return; }
            using var editor = new DeviceEditor(model.Project, model.DiscoverNewDeviceAsync);
            if (editor.ShowDialog(this) == DialogResult.OK) Edit(() => model.ApplyDevices(editor.Devices));
        };
        Load += (_, _) =>
        {
            WireDocking();
            SetLiveMode(true);
        };
        WireLibraryAndLayers();
        WireTimeline();
        WireInputModes();
        WireThemes();
        SeedDemo();
        RefreshStudio();
        video.TransportChanged += MediaChanged;
        video.InputChanged += input => rawPlayerInput = input;
        output.Paint += PaintOutput;
        timer.Tick += (_, _) => Tick();
        Shown += async (_, _) =>
        {
            docking?.ShowFloatingWindows();
            timer.Start();
            var path = RecentProject.Read();
            if (!string.IsNullOrWhiteSpace(path))
                await OpenProjectFromPath(path);
            await video.InitializeAsync();
        };
        FormClosing += async (_, e) =>
        {
            if (closing) return;
            if (busy || closePending) { e.Cancel = true; return; }
            if (!model.IsDirty && !model.IsRunning) return;

            e.Cancel = true;
            closePending = true;
            try
            {
                // Let the canceled closing event finish before attempting to close again.
                await Task.Yield();
                if (model.IsDirty && !await ConfirmExitAsync()) return;
                if (model.IsRunning)
                {
                    await RunStudioAction(model.StopAsync);
                    if (model.IsRunning) return;
                }

                closing = true;
                Close();
            }
            finally
            {
                closePending = false;
                closing = false;
            }
        };
        FormClosed += (_, _) => { timer.Dispose(); StopCapture(); };
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel) docking?.Save();
    }

    private void WireDocking()
    {
        var panes = new (Panel Pane, Label? Heading, string Caption)[]
        {
            (libraryPane, libraryPaneHeading, "Library"), (layerPane, null, "Layers"),
            (effectEditor, null, "Effect"), (inspectorPane, inspectorPaneHeading, "Inspector"),
            (videoPane, videoPaneHeading, "Video Preview"),
            (outputPane, outputPaneHeading, "LED Output"), (timelinePane, timelinePaneHeading, "Timeline")
        };
        var workspace = new StudioDocking(this, workspaceSplit, panes);
        docking = workspace;

        var viewMenu = new ToolStripMenuItem("&View");
        foreach (var (pane, _, caption) in panes)
        {
            var id = pane.Name;
            var item = new ToolStripMenuItem(caption);
            viewMenu.DropDownOpening += (_, _) =>
            {
                item.Text = workspace.GetPaneTitle(id);
                item.Enabled = workspace.IsPaneAvailable(id);
                item.Checked = workspace.IsPaneVisible(id);
            };
            item.Click += (_, _) => workspace.TogglePane(id);
            viewMenu.DropDownItems.Add(item);
        }

        var resetLayoutItem = new ToolStripMenuItem("&Reset Layout");
        resetLayoutItem.Click += (_, _) => workspace.Reset();
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        viewMenu.DropDownItems.Add(resetLayoutItem);
        tools.Items.Insert(tools.Items.IndexOf(configurationMenu), viewMenu);
    }

    private void WireThemes()
    {
        tools.Renderer = new MainMenuRenderer(ledOutput, () => model.IsRunning);
        var themesMenu = new ToolStripMenuItem("&Themes");
        var lightItem = new ToolStripMenuItem("&Light");
        var darkItem = new ToolStripMenuItem("&Dark");
        themesMenu.DropDownItems.AddRange(lightItem, darkItem);
        configurationMenu.DropDownItems.Add(themesMenu);
        UpdateSelection();
        ApplyLayerGridColors();
        lightItem.Click += (_, _) => SelectTheme(SystemColorMode.Classic);
        darkItem.Click += (_, _) => SelectTheme(SystemColorMode.Dark);

        void SelectTheme(SystemColorMode mode)
        {
            if (mode == Application.ColorMode) return;

            themesMenu.Enabled = false;
            try
            {
                Application.SetColorMode(mode);
                if (IsDisposed) return;
                ApplyLayerGridColors();
                library.BackColor = Color.FromArgb(SystemColors.Window.ToArgb());
                library.ForeColor = Color.FromArgb(SystemColors.WindowText.ToArgb());
                video.ApplyTheme();
                StudioTheme.RefreshNativeControls(this);
                docking?.RefreshTheme();
                Invalidate(true);
                UpdateSelection();

                if (!StudioTheme.Remember(mode))
                    status.Text = "The theme is active, but the preference could not be saved.";
            }
            finally
            {
                if (!IsDisposed) themesMenu.Enabled = true;
            }
        }

        void UpdateSelection()
        {
            lightItem.Checked = Application.ColorMode == SystemColorMode.Classic;
            darkItem.Checked = Application.ColorMode == SystemColorMode.Dark;
        }
    }

    private void ApplyLayerGridColors()
    {
        var cell = Color.FromArgb(SystemColors.Window.ToArgb());
        var text = Color.FromArgb(SystemColors.WindowText.ToArgb());
        var header = Color.FromArgb(SystemColors.Control.ToArgb());
        var headerText = Color.FromArgb(SystemColors.ControlText.ToArgb());

        layers.EnableHeadersVisualStyles = false;
        layers.BackgroundColor = cell;
        layers.GridColor = Color.FromArgb(SystemColors.ControlDark.ToArgb());
        layers.DefaultCellStyle.BackColor = cell;
        layers.DefaultCellStyle.ForeColor = text;
        layers.DefaultCellStyle.SelectionBackColor = Color.FromArgb(SystemColors.Highlight.ToArgb());
        layers.DefaultCellStyle.SelectionForeColor = Color.FromArgb(SystemColors.HighlightText.ToArgb());
        layers.ColumnHeadersDefaultCellStyle.BackColor = header;
        layers.ColumnHeadersDefaultCellStyle.ForeColor = headerText;
        layers.ColumnHeadersDefaultCellStyle.SelectionBackColor = header;
        layers.ColumnHeadersDefaultCellStyle.SelectionForeColor = headerText;
        layers.Invalidate();
    }

    private void WireLibraryAndLayers()
    {
        linkSceneItem.Click += (_, _) => Edit(LinkScene);
        library.AfterSelect += (_, _) => { if (!updating) SelectLibrary(); };
        WireLibraryManagement();

        addLayerItem.Click += (_, _) => Edit(AddLayer);
        moveUpItem.Click += (_, _) => Edit(() => MoveLayer(-1));
        moveDownItem.Click += (_, _) => Edit(() => MoveLayer(1));
        removeLayerItem.Click += (_, _) => Edit(() => ChangeLayers(list => list.Where(l => l.Id != layerId).ToList()));
        layers.SelectionChanged += (_, _) =>
        {
            if (updating || layers.SelectedRows.Count == 0) return;
            layerId = (Guid)layers.SelectedRows[0].Tag!;
            InspectLayer();
        };
        layers.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && inspector.SelectedObject is EffectInspector) InspectLayer();
        };
        inspector.PropertyValueChanged += (_, _) => RefreshStudio(rebuildInspector: false);
        effectEditor.EffectChanged += (id, edit) => Edit(() => model.EditEffect(id, edit));
    }

    private void WireTimeline()
    {
        playPauseItem.Click += (_, _) => TogglePlayback();
        toStartItem.Click += (_, _) => Seek(0);
        addCueItem.Click += (_, _) =>
        {
            if (collectionId is not Guid id) { status.Text = "Select a look in the library first."; return; }
            Cue cue = new(position, id);
            cues.Add(cue);
            timeline.Selected = cue;
            UpdateMarkers();
        };
        removeCueItem.Click += (_, _) =>
        {
            if (timeline.Selected is { } cue) cues.RemoveAll(item => ReferenceEquals(item, cue));
            timeline.Selected = null;
            UpdateMarkers();
        };
        timeline.SeekRequested += Seek;
        timeline.CueSelected += cue => { timeline.Selected = cue; timeline.Invalidate(); };
        timeline.CueMoved += (cue, at) =>
        {
            var index = cues.FindIndex(item => ReferenceEquals(item, cue));
            if (index < 0) return;
            cues[index] = cue with { Time = at };
            timeline.Selected = cues[index];
            UpdateMarkers();
        };
    }

    private void SeedDemo()
    {
        var p = model.Project;
        var strip = p.Devices[0].Strips[0];
        var shelf = p.Devices[0].Strips[1];
        var effects = new EffectDefinition[]
        {
            new() { Id = Guid.NewGuid(), Name = "Copper gradient", Kind = EffectKind.Gradient, Color = new(255, 104, 35), SecondaryColor = new(210, 46, 110) },
            new() { Id = Guid.NewGuid(), Name = "Spectrum", Kind = EffectKind.Rainbow, Speed = 0.18 },
            new() { Id = Guid.NewGuid(), Name = "Ice pulse", Kind = EffectKind.Pulse, Color = new(73, 214, 242), SecondaryColor = new(18, 30, 100), Speed = 0.33 }
        };
        EffectLayer Layer(string name, LedStrip target, EffectDefinition effect) =>
            new() { Id = Guid.NewGuid(), Name = name, StripId = target.Id, EffectId = effect.Id };
        var warm = new Scene { Id = Guid.NewGuid(), Name = "Warm desk", Layers = [Layer("Desk gradient", strip, effects[0]), Layer("Shelf pulse", shelf, effects[2])] };
        var spectrum = new Scene { Id = Guid.NewGuid(), Name = "Spectrum desk", Layers = [Layer("Desk spectrum", strip, effects[1]), Layer("Shelf pulse", shelf, effects[2])] };
        var a = new SceneCollection { Id = Guid.NewGuid(), Name = "Warm opening", SceneIds = [warm.Id] };
        var b = new SceneCollection { Id = Guid.NewGuid(), Name = "Spectrum", SceneIds = [spectrum.Id] };
        var reactive = new Scene
        {
            Id = Guid.NewGuid(), Name = "Audio and video",
            Layers = [
                Layer("Video row", strip, effects[0]) with { UseVideoRow = true },
                Layer("Volume", shelf, effects[2]) with { AudioResponse = AudioResponse.Volume }
            ]
        };
        var live = new SceneCollection { Id = Guid.NewGuid(), Name = "Audio + video input", SceneIds = [reactive.Id] };
        model.LoadPrototype(p with
        {
            Name = "Studio demo", Effects = [..effects], Scenes = [warm, spectrum, reactive],
            Collections = [a, b, live], ActiveCollectionId = a.Id, LiveInput = defaultLiveInput
        });
        sceneId = warm.Id;
        liveCollectionId = collectionId = a.Id;
        cues.AddRange([new(0, a.Id), new(12, b.Id), new(32, a.Id)]);
    }

    private void RefreshStudio(bool rebuildInspector = true)
    {
        ApplyLiveInputSettings();
        if (sceneId is Guid scene && !model.Project.Scenes.Any(item => item.Id == scene))
        {
            sceneId = null;
            layerId = null;
        }
        if (collectionId is Guid look && !model.Project.Collections.Any(item => item.Id == look))
            collectionId = null;
        if (liveCollectionId is Guid liveLook && !model.Project.Collections.Any(item => item.Id == liveLook))
            liveCollectionId = null;
        RefreshTree();
        RefreshLayers(rebuildInspector);
        UpdateMarkers();
        UpdateProjectTitle();
    }

    private void UpdateProjectTitle() => Text = $"Visualedizer Studio  ·  {model.Project.Name}{(model.IsDirty ? " *" : "")}";
    private void RefreshTree(Item? preferred = null)
    {
        var old = preferred ?? library.SelectedNode?.Tag as Item;
        updating = true;
        library.BeginUpdate();
        try
        {
            library.Nodes.Clear();
            Populate("Looks", "Look", model.Project.Collections.Select(c => (c.Id, c.Name)));
            Populate("Scenes", "Scene", model.Project.Scenes.Select(s => (s.Id, s.Name)));
            Populate("Effects", "Effect", model.Project.Effects.Select(e => (e.Id, e.Name)));
            Populate("Strips", "Strip", model.Project.Devices.SelectMany(d => d.Strips.Select(s => (s.Id, $"{d.Name} / {s.Name}"))));
        }
        finally { library.EndUpdate(); updating = false; }

        void Populate(string label, string kind, IEnumerable<(Guid Id, string Name)> entries)
        {
            var group = library.Nodes.Add(label);
            group.Tag = kind;
            foreach (var (id, name) in entries)
            {
                var node = group.Nodes.Add(name);
                node.Tag = new Item(kind, id);
                if (old == (Item)node.Tag) library.SelectedNode = node;
            }
            group.Expand();
        }
    }
    private void SelectLibrary(bool activateLiveLook = true)
    {
        if (library.SelectedNode?.Tag is not Item item)
        {
            InspectLayer();
            return;
        }
        if (item.Kind == "Scene")
        {
            sceneId = item.Id;
            layerId = null;
            RefreshLayers();
        }
        if (item.Kind == "Look")
        {
            collectionId = item.Id;
            if (activateLiveLook) liveCollectionId = item.Id;
            sceneId = model.Project.Collections.Single(c => c.Id == item.Id).SceneIds.FirstOrDefault();
            layerId = null;
            RefreshLayers();
            status.Text = liveMode.Checked ? $"Live look: {library.SelectedNode.Text}"
                : $"Selected look: {library.SelectedNode.Text}  |  Add a cue to place it on the timeline.";
        }
        if (item.Kind == "Effect") InspectEffect(item.Id);
    }

    private void RefreshLayers(bool rebuildInspector = true)
    {
        var scene = model.Project.Scenes.FirstOrDefault(s => s.Id == sceneId);
        var strips = StripChoice.FromDevices(model.Project.Devices);
        var stripLabels = strips.ToDictionary(strip => strip.Id, strip => strip.Label);
        updating = true;
        try
        {
            layers.Rows.Clear();
            foreach (var layer in scene?.Layers ?? [])
            {
                var effect = model.Project.Effects.FirstOrDefault(e => e.Id == layer.EffectId);
                var source = layer.UseVideoRow ? "Video row" : effect?.Name ?? "Filter";
                if (layer.AudioResponse != AudioResponse.None) source += $" + {layer.AudioResponse}";
                int index = layers.Rows.Add(layer.Name, source, stripLabels[layer.StripId], layer.Opacity.ToString("P0"), layer.Enabled ? "Yes" : "No");
                layers.Rows[index].Tag = layer.Id;
            }
            var selected = layers.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => (Guid)r.Tag! == layerId) ?? layers.Rows.Cast<DataGridViewRow>().FirstOrDefault();
            layers.ClearSelection();
            if (selected is not null) selected.Selected = true;
            layerId = selected?.Tag as Guid?;
        }
        finally { updating = false; }
        if (!rebuildInspector)
        {
            ShowEffectInEditor();
            return;
        }
        if (inspector.SelectedObject is not LayerInspector && library.SelectedNode?.Tag is Item { Kind: "Effect" } item)
            InspectEffect(item.Id);
        else
            InspectLayer(strips);
    }
    private void InspectLayer(StripChoice[]? strips = null)
    {
        var layer = model.Project.Scenes.FirstOrDefault(s => s.Id == sceneId)?.Layers.FirstOrDefault(l => l.Id == layerId);
        var selectedScene = sceneId;
        inspector.SelectedObject = layer is null || selectedScene is null ? null
            : new LayerInspector(layer, strips ?? StripChoice.FromDevices(model.Project.Devices), model.Project.Effects,
                edit => model.EditLayer(selectedScene.Value, layer.Id, edit));
        ShowEffectInEditor();
    }
    private void InspectEffect(Guid id)
    {
        var effect = model.Project.Effects.FirstOrDefault(e => e.Id == id);
        if (effect is not null && inspector.SelectedObject is EffectInspector selected && selected.Id == id)
        {
            selected.Update(effect);
            inspector.Refresh();
        }
        else
            inspector.SelectedObject = effect is null ? null : new EffectInspector(effect, edit => model.EditEffect(id, edit));
        ShowEffectInEditor();
    }

    private void ShowEffectInEditor()
    {
        Guid? id = inspector.SelectedObject switch
        {
            EffectInspector effect => effect.Id,
            LayerInspector layer => layer.Current.EffectId,
            _ => null
        };
        effectEditor.ShowEffect(model.Project.Effects.FirstOrDefault(effect => effect.Id == id));
    }
    private void ChangeLayers(Func<List<EffectLayer>, List<EffectLayer>> update)
    {
        if (sceneId is not Guid id) throw new ProjectValidationException("Select a scene first.");
        model.EditScene(id, scene => scene with { Layers = update(scene.Layers) });
    }
    private void AddLayer()
    {
        var effect = library.SelectedNode?.Tag is Item { Kind: "Effect" } item
            ? model.Project.Effects.FirstOrDefault(e => e.Id == item.Id) : model.Project.Effects.FirstOrDefault();
        if (effect is null) throw new ProjectValidationException("Create an effect first.");
        var strip = library.SelectedNode?.Tag is Item { Kind: "Strip" } target
            ? model.Project.Devices.SelectMany(d => d.Strips).Single(s => s.Id == target.Id) : model.Project.Devices[0].Strips[0];
        var layer = new EffectLayer { Id = Guid.NewGuid(), Name = effect.Name, StripId = strip.Id, EffectId = effect.Id };
        ChangeLayers(list => [layer, .. list]);
        layerId = layer.Id;
    }
    private void MoveLayer(int offset) => ChangeLayers(list =>
    {
        var index = list.FindIndex(l => l.Id == layerId);
        int next = index + offset;
        if (index >= 0 && next >= 0 && next < list.Count) (list[index], list[next]) = (list[next], list[index]);
        return list;
    });
    private void LinkScene()
    {
        if (collectionId is not Guid look || sceneId is not Guid scene || !model.Project.Scenes.Any(s => s.Id == scene))
            throw new ProjectValidationException("Select a look and then a scene to link.");
        model.EditCollection(look, c => c.SceneIds.Contains(scene) ? c : c with { SceneIds = [.. c.SceneIds, scene] });
    }

    private void UpdateMarkers()
    {
        var looks = model.Project.Collections.ToDictionary(c => c.Id, c => c.Name);
        if (timeline.Selected is { } selected && !looks.ContainsKey(selected.CollectionId))
            timeline.Selected = null;
        timeline.Markers = cues.Where(c => looks.ContainsKey(c.CollectionId)).OrderBy(c => c.Time).Select(c => (c, looks[c.CollectionId])).ToArray();
        timeline.Invalidate();
        RenderPreview();
    }
    private void Tick()
    {
        if (liveMode.Checked) SampleLiveInput();
        if (demoClock.IsRunning)
        {
            position = Math.Min(duration, demoStart + demoClock.Elapsed.TotalSeconds);
            if (position == duration) demoClock.Stop();
        }
        RenderPreview();
    }
    private void RenderPreview()
    {
        var project = model.Project;
        var input = liveMode.Checked ? liveInput : GetPlayerRenderInput();
        effectEditor.SetAudioLevels(input.Audio);
        if (liveMode.Checked)
        {
            var look = project.Collections.Any(c => c.Id == liveCollectionId) ? liveCollectionId : project.ActiveCollectionId;
            Volatile.Write(ref frames, SceneRenderer.Render(project with { ActiveCollectionId = look }, liveClock.Elapsed, input));
            time.Text = $"LIVE  {Timeline.FormatTime(liveClock.Elapsed.TotalSeconds)}";
            output.Invalidate();
            return;
        }
        var current = timeline.Markers.LastOrDefault(m => m.Cue.Time <= position).Cue;
        Volatile.Write(ref frames, SceneRenderer.Render(project with { ActiveCollectionId = current?.CollectionId ?? project.ActiveCollectionId },
            TimeSpan.FromSeconds(Math.Max(0, position - (current?.Time ?? 0))), input));
        timeline.Duration = duration;
        timeline.Position = position;
        timeline.Invalidate();
        time.Text = $"{Timeline.FormatTime(position)}  /  {Timeline.FormatTime(duration)}";
        output.Invalidate();
    }
    private void Seek(double seconds)
    {
        position = Math.Clamp(seconds, 0, duration);
        if (mediaLoaded) video.Send("seek", position);
        else if (demoClock.IsRunning)
        {
            demoStart = position;
            demoClock.Restart();
        }
        RenderPreview();
    }
    private void TogglePlayback()
    {
        if (mediaLoaded) { video.Send("toggle"); return; }
        if (demoClock.IsRunning) demoClock.Stop();
        else
        {
            if (position >= duration) position = 0;
            demoStart = position;
            demoClock.Restart();
        }
    }
    private void MediaChanged(string kind, double at, double length)
    {
        if (kind is "loading" or "error")
        {
            rawPlayerInput = default;
            demoClock.Reset();
            mediaLoaded = false;
            position = 0;
            duration = 60;
            status.Text = kind == "error" ? "Media unavailable  |  Demo transport available" : "Loading media…";
        }
        else if (double.IsFinite(length) && length > 0 && double.IsFinite(at))
        {
            demoClock.Reset();
            mediaLoaded = true;
            duration = length;
            position = Math.Clamp(at, 0, length);
            if (!liveMode.Checked && kind != "position") status.Text = "Player  |  LED output follows the playhead";
        }
        if (!liveMode.Checked && kind != "position") RenderPreview();
    }
    private void PaintOutput(object? sender, PaintEventArgs e)
    {
        int y = 12;
        using var stripBorder = new Pen(SystemColors.ControlDark);
        foreach (var device in model.Project.Devices)
        {
            var frame = frames.FirstOrDefault(f => f.DeviceId == device.Id);
            if (frame is null) continue;
            int offset = 0;
            foreach (var strip in device.Strips.OrderBy(s => s.HardwareIndex))
            {
                if (y + 40 > output.Height) return;
                TextRenderer.DrawText(e.Graphics, $"{strip.Name} · {strip.LedCount} LEDs", Font, new Point(11, y), output.ForeColor);
                var width = Math.Max(1, output.Width - 22);
                var samples = Math.Min(Math.Min(strip.LedCount, width), 100);
                for (int i = 0; i < samples; i++)
                {
                    int pixel = offset + i * strip.LedCount / samples * 3;
                    using var brush = new SolidBrush(Color.FromArgb(frame.Rgb[pixel], frame.Rgb[pixel + 1], frame.Rgb[pixel + 2]));
                    int left = width * i / samples;
                    int right = width * (i + 1) / samples;
                    e.Graphics.FillRectangle(brush, 11 + left, y + 20, right - left, 16);
                }
                e.Graphics.DrawRectangle(stripBorder, 10, y + 19, width + 1, 17);
                offset += strip.LedCount * 3;
                y += 49;
            }
        }
    }
    private void Edit(Action action)
    {
        if (busy) return;
        try { action(); RefreshStudio(); status.Text = model.IsDirty ? "Unsaved project changes" : "Project ready"; }
        catch (ProjectValidationException ex) { status.Text = ex.Message; }
    }
    private bool ConfirmDiscard() => !model.IsDirty || MessageBox.Show(this, "Discard unsaved project changes?", Text,
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    private async Task OpenProject()
    {
        if (busy || !ConfirmDiscard()) return;
        using var picker = new OpenFileDialog { Filter = "Visualedizer project|*.json" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        if (await OpenProjectFromPath(picker.FileName))
            RecentProject.Remember(picker.FileName);
    }

    private Task<bool> OpenProjectFromPath(string path) =>
        RunStudioAction(async () =>
        {
            await model.OpenAsync(path, defaultLiveInput);
            cues.Clear();
            timeline.Selected = null;
            sceneId = model.Project.Scenes.FirstOrDefault()?.Id;
            liveCollectionId = collectionId = model.Project.ActiveCollectionId ?? model.Project.Collections.FirstOrDefault()?.Id;
            layerId = null;
            RefreshStudio();
        }, fileOperation: true);
    private async Task<bool> ConfirmExitAsync()
    {
        var save = new TaskDialogButton("Save");
        var dontSave = new TaskDialogButton("Don't Save");
        var choice = TaskDialog.ShowDialog(this, new TaskDialogPage
        {
            Caption = Text,
            Heading = "Save changes before exiting?",
            Text = "There are unsaved changes in the current project.",
            Buttons = { save, dontSave, TaskDialogButton.Cancel },
            DefaultButton = TaskDialogButton.Cancel,
            AllowCancel = true
        });

        return choice == dontSave || (choice == save && await SaveProject());
    }

    private async Task<bool> SaveProject(bool saveAs = false)
    {
        if (busy) return false;
        var path = saveAs ? null : model.FilePath;
        if (path is null)
        {
            using var picker = new SaveFileDialog
            {
                Filter = "Visualedizer project|*.json",
                DefaultExt = "json",
                InitialDirectory = Path.GetDirectoryName(model.FilePath) ?? "",
                FileName = Path.GetFileName(model.FilePath) ?? "studio-project.json"
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return false;
            path = picker.FileName;
        }

        return await RunStudioAction(async () =>
        {
            await model.SaveAsync(path);
            RecentProject.Remember(path);
            RefreshStudio();
        }, fileOperation: true);
    }

    private async Task<bool> RunStudioAction(Func<Task> action, bool fileOperation = false)
    {
        busy = true;
        Enabled = false;
        effectEditor.Enabled = false;
        try
        {
            await action();
            status.Text = fileOperation ? $"{model.Status}  |  Timeline cues are session-only." : model.Status;
            return true;
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            return false;
        }
        finally
        {
            effectEditor.Enabled = true;
            Enabled = true;
            busy = false;
            UpdateOutputButton();
        }
    }
}


