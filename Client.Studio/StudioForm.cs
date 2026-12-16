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
    private EditorView editor = null!;
    private EffectEditor effectEditor = null!;
    private readonly Stopwatch demoClock = new();
    private readonly AudioLevelPeakHistory audioPeaks = new();
    private PeriodicTimer? frameTimer;
    private Guid? sceneId, stripId, layerId, liveSceneId;
    private double position, demoStart, duration = 60;
    private double playerPosition, playerPlaybackRate;
    private long playerPositionStamp;
    private bool mediaLoaded, playerSeeking, updating, busy;
    private string? playerMediaPath;
    private bool closing, closePending;
    private IReadOnlyList<DeviceFrame> frames = [];
    private sealed record Item(string Kind, Guid Id);
    private sealed record LayerRow(Guid StripId, Guid? LayerId = null);

    public StudioForm()
    {
        InitializeComponent();
        if (System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime) return;

        model = new MainViewModel(useExternalFrames: true);
        editor = new EditorView();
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
        WirePlaylist();
        WireTimeline();
        WireInputModes();
        WireRenderRate();
        WireThemes();
        SeedDemo();
        RefreshStudio(sceneId is Guid initialScene ? new Item("Scene", initialScene) : null);
        video.TransportChanged += MediaChanged;
        video.InputChanged += input => rawPlayerInput = input;
        video.AnalysisChanged += timeline.SetAudioAnalysis;
        video.OpenRequested += () => ImportMedia(addToPlaylist: true, open: true);
        output.Paint += PaintOutput;
        Shown += async (_, _) => await RunFrameLoopAsync();
        Shown += async (_, _) =>
        {
            docking?.ShowFloatingWindows();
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
        FormClosed += (_, _) => { frameTimer?.Dispose(); StopCapture(); };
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
            (libraryPane, libraryPaneHeading, "Library"), (playlistPane, null, "Playlist"), (layerPane, null, "Scene"),
            (editor, null, "Editor"), (inspectorPane, inspectorPaneHeading, "Inspector"), (effectEditor, null, "Effect"),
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

    private void WireRenderRate()
    {
        var item = new ToolStripMenuItem("&Render rate…");
        configurationMenu.DropDownItems.Add(item);
        configurationMenu.DropDownOpening += (_, _) => item.Enabled = !busy;
        item.Click += (_, _) =>
        {
            if (busy) return;
            using var dialog = new Form
            {
                Text = "Project render rate",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false
            };
            var rate = new NumericUpDown
            {
                AccessibleName = "Frames per second",
                Minimum = 1,
                Maximum = ProjectValidator.MaxFramesPerSecond,
                Value = model.Project.FramesPerSecond,
                Width = 70
            };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var fields = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(12), WrapContents = false };
            fields.Controls.AddRange(new Control[]
            {
                new Label { Text = "Frames per second", AutoSize = true, Anchor = AnchorStyles.Left },
                rate, ok, cancel
            });
            dialog.Controls.Add(fields);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            dialog.ActiveControl = rate;
            if (dialog.ShowDialog(this) == DialogResult.OK)
                Edit(() => model.Edit(project => project with { FramesPerSecond = (int)rate.Value }));
        };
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
        library.AfterSelect += (_, _) => { if (!updating) SelectLibrary(); };
        WireLibraryManagement();

        addLayerItem.Click += (_, _) => Edit(AddLayer);
        moveUpItem.Click += (_, _) => Edit(() => MoveLayer(-1));
        moveDownItem.Click += (_, _) => Edit(() => MoveLayer(1));
        removeLayerItem.Click += (_, _) => Edit(() => ChangeLayers(list => list.Where(l => l.Id != layerId).ToList()));
        WireLayerMenu();
        WireSceneDrag();
        layers.SelectionChanged += (_, _) =>
        {
            if (layers.SelectedRows.Count > 0) SelectSceneRow(layers.SelectedRows[0]);
        };
        layers.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || layers.Rows[e.RowIndex].Tag is not LayerRow { LayerId: null } || e.CellStyle is not { } style) return;
            style.BackColor = layers.ColumnHeadersDefaultCellStyle.BackColor;
            style.ForeColor = layers.ColumnHeadersDefaultCellStyle.ForeColor;
        };
        layers.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0) SelectSceneRow(layers.Rows[e.RowIndex]);
        };
        inspector.PropertyValueChanged += (_, _) => RefreshAfterEdit();
        effectEditor.EffectChanged += (id, edit) => Edit(() => model.EditEffect(id, edit));
        editor.PropertyEdited += () =>
        {
            // A text field may commit while focus is moving to a Library or Scene row.
            if (IsHandleCreated) BeginInvoke(RefreshAfterEdit);
            else RefreshAfterEdit();
        };
    }

    private void WireLayerMenu()
    {
        var menu = new ContextMenuStrip();
        var editEffect = new ToolStripMenuItem("Edit Effect");
        var applyEffect = new ToolStripMenuItem("Apply Effect to All Layers");
        var makeIndependent = new ToolStripMenuItem("Make Independent");
        menu.Items.AddRange([editEffect, applyEffect, makeIndependent]);
        layers.Disposed += (_, _) => menu.Dispose();

        (Guid Scene, Guid Layer) target = default;
        editEffect.Click += (_, _) =>
        {
            var effectId = model.Project.Scenes.FirstOrDefault(s => s.Id == target.Scene)?.Layers
                .FirstOrDefault(l => l.Id == target.Layer)?.EffectId;
            if (effectId is Guid id && library.Nodes.Find(id.ToString(), searchAllChildren: true).FirstOrDefault() is { } node)
            {
                if (library.SelectedNode == node)
                    ActivateSelectedLibraryItem(node);
                else
                    library.SelectedNode = node;
                docking?.ShowPane(StudioDocking.EffectId);
            }
        };
        applyEffect.Click += (_, _) => Edit(() =>
        {
            if (sceneId != target.Scene) return;
            model.ApplyEffectToAllLayers(target.Scene, target.Layer);
            layerId = target.Layer;
            editorSceneSelection = (target.Scene, new Item("Layer", target.Layer));
            editorCueId = null;
            editorTrackId = null;
        });
        makeIndependent.Click += (_, _) => Edit(() =>
        {
            model.MakeIndependent(target.Scene, target.Layer);
            layerId = target.Layer;
            editorSceneSelection = (target.Scene, new Item("Layer", target.Layer));
        });

        layers.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = layers.HitTest(e.X, e.Y);
            if (hit.RowIndex >= 0) ShowMenu(layers.Rows[hit.RowIndex], e.Location);
        };
        layers.KeyDown += (_, e) =>
        {
            if (e.KeyData is not (Keys.Apps or (Keys.Shift | Keys.F10)) || layers.SelectedRows.Count == 0) return;
            var row = layers.SelectedRows[0];
            var bounds = layers.GetRowDisplayRectangle(row.Index, cutOverflow: true);
            e.SuppressKeyPress = ShowMenu(row, new Point(bounds.Left, bounds.Bottom));
        };

        bool ShowMenu(DataGridViewRow row, Point location)
        {
            if (busy || sceneId is not Guid scene || row.Tag is not LayerRow { LayerId: Guid layer }) return false;
            target = (scene, layer);
            editEffect.Enabled = makeIndependent.Enabled = model.Project.Scenes.FirstOrDefault(s => s.Id == scene)?.Layers
                .FirstOrDefault(l => l.Id == layer)?.EffectId is not null;
            applyEffect.Enabled = model.CanApplyEffectToAllLayers(scene, layer);
            menu.Show(layers, location);
            return true;
        }
    }

    private void WireTimeline()
    {
        playPauseItem.Click += (_, _) => TogglePlayback();
        toStartItem.Click += (_, _) => Seek(0);
        timelineZoomInItem.Click += (_, _) => timeline.ZoomIn();
        timelineZoomOutItem.Click += (_, _) => timeline.ZoomOut();
        timelineFitItem.Click += (_, _) => timeline.FitToDuration();
        timelineFollowItem.CheckedChanged += (_, _) => timeline.FollowPlayhead = timelineFollowItem.Checked;
        timelineSnapItem.CheckedChanged += (_, _) => timeline.SnapEnabled = timelineSnapItem.Checked;
        timelineBeatSnapItem.CheckedChanged += (_, _) => timeline.BeatSnapEnabled = timelineBeatSnapItem.Checked;
        addCueItem.Click += (_, _) => AddTimelineCue(hasDuration: false);
        addDurationCueItem.Click += (_, _) => AddTimelineCue(hasDuration: true);
        removeCueItem.Click += (_, _) =>
        {
            if (timeline.Selected is { } cue)
                Edit(() => model.EditCues(loadedTrackId, cues => cues.Where(item => item.Id != cue.Id).ToList()));
        };
        timeline.SeekRequested += Seek;
        timeline.CueSelected += SelectTimelineCue;
        timeline.CueChanged += cue => Edit(() => model.EditCue(loadedTrackId, cue.Id, current => current with
        {
            Time = cue.Time,
            EndTime = cue.EndTime
        }));
    }

    private void AddTimelineCue(bool hasDuration)
    {
        if (busy || (loadedTrackId is not null && !mediaLoaded)) return;
        if (sceneId is not Guid id) { status.Text = "Select a scene in the Library first."; return; }

        double start = timeline.SnapCueTimeToBeat(position, 0, hasDuration && mediaLoaded ? Math.BitDecrement(duration) : duration);
        double limit = mediaLoaded ? duration : Math.BitDecrement(TimeSpan.MaxValue.TotalSeconds);
        double? endTime = hasDuration ? Math.Min(start + 5, limit) : null;
        if (endTime <= start)
        {
            status.Text = "There is no room to add a duration cue at the end of the timeline.";
            return;
        }

        if (endTime is double end)
            endTime = timeline.SnapCueTimeToBeat(end, Math.BitIncrement(start), limit);

        var cue = new Cue(Guid.NewGuid(), start, id) { EndTime = endTime };
        Edit(() =>
        {
            model.EditCues(loadedTrackId, cues => [.. cues, cue]);
            SelectTimelineCue(cue);
        });
    }

    private void SelectTimelineCue(Cue? cue)
    {
        timeline.Selected = cue;
        timeline.Invalidate();
        if (cue is null)
        {
            if (editorCueId is not null) ActivateLibraryEditor();
            return;
        }

        editorCueId = cue.Id;
        editorTrackId = null;
        editorSceneSelection = null;
        if (library.Nodes["Scene"]?.Nodes[cue.SceneId.ToString()] is { } node)
        {
            bool wasUpdating = updating;
            updating = true;
            try { library.SelectedNode = node; }
            finally { updating = wasUpdating; }
            node.EnsureVisible();
        }
        ShowCueScene(cue);
        RefreshLayers();
        RefreshEditor();
    }

    private void ShowCueScene(Cue cue)
    {
        if (sceneId == cue.SceneId) return;
        sceneId = cue.SceneId;
        layerId = null;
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
        var warm = new Scene { Id = Guid.NewGuid(), Name = "Warm opening", Layers = [Layer("Desk gradient", strip, effects[0]), Layer("Shelf pulse", shelf, effects[2])] };
        var spectrum = new Scene { Id = Guid.NewGuid(), Name = "Spectrum", Layers = [Layer("Desk spectrum", strip, effects[1]), Layer("Shelf pulse", shelf, effects[2])] };
        var reactive = new Scene
        {
            Id = Guid.NewGuid(), Name = "Audio + video input",
            Layers = [
                Layer("Video row", strip, effects[0]) with { UseVideoRow = true },
                Layer("Volume", shelf, effects[2]) with { AudioResponse = AudioResponse.Volume }
            ]
        };
        model.LoadPrototype(p with
        {
            Name = "Studio demo", Effects = [..effects], Scenes = [warm, spectrum, reactive],
            ActiveSceneId = warm.Id, LiveInput = defaultLiveInput,
            DemoCues = [new(Guid.NewGuid(), 0, warm.Id), new(Guid.NewGuid(), 12, spectrum.Id), new(Guid.NewGuid(), 32, warm.Id)]
        });
        liveSceneId = sceneId = warm.Id;
    }

    private void RefreshStudio(Item? preferred = null)
    {
        if (frameTimer is not null && frameTimer.Period != FramePeriod)
            frameTimer.Period = FramePeriod;
        ApplyLiveInputSettings();
        SyncPlayerMedia();
        RefreshPlaylist();
        var cue = TimelineCues.FirstOrDefault(cue => cue.Id == editorCueId);
        if (cue is not null)
        {
            ShowCueScene(cue);
            preferred = new Item("Scene", cue.SceneId);
        }
        else
            editorCueId = null;
        if (sceneId is Guid scene && !model.Project.Scenes.Any(item => item.Id == scene))
        {
            sceneId = null;
            layerId = null;
        }
        RefreshTree(preferred);
        if (cue is not null) library.SelectedNode?.EnsureVisible();
        RefreshLayers();
        RefreshEditor();
        UpdateMarkers();
        UpdateProjectTitle();
        RenderPreview();
    }

    private void UpdateProjectTitle() => Text = $"Visualedizer Studio  ·  {model.Project.Name}{(model.IsDirty ? " *" : "")}";
    private void RefreshTree(Item? preferred = null)
    {
        var old = preferred ?? library.SelectedNode?.Tag as Item;
        var oldGroup = old is null ? library.SelectedNode?.Tag as string : null;
        var collapsedDevices = library.Nodes["Device"]?.Nodes.Cast<TreeNode>()
            .Where(node => !node.IsExpanded).Select(node => node.Name).ToHashSet() ?? [];
        bool devicesExpanded = library.Nodes["Device"]?.IsExpanded ?? true;
        updating = true;
        library.BeginUpdate();
        try
        {
            library.Nodes.Clear();
            Populate("Scenes", "Scene", model.Project.Scenes.Select(s => (s.Id, s.Name)));
            Populate("Effects", "Effect", model.Project.Effects.Select(e => (e.Id, e.Name)));
            Populate("Media", "Media", model.Project.MediaSources.Select(source => (source.Id, Path.GetFileName(source.Path))));
            var devices = AddGroup("Devices", "Device");
            foreach (var device in model.Project.Devices)
            {
                var node = AddItem(devices, "Device", device.Id, device.Name);
                foreach (var strip in device.Strips.OrderBy(strip => strip.HardwareIndex))
                    AddItem(node, "Strip", strip.Id, strip.Name);
                if (!collapsedDevices.Contains(node.Name)) node.Expand();
            }
            if (devicesExpanded) devices.Expand();

            if (old is not null)
                library.SelectedNode = library.Nodes.Find(old.Id.ToString(), searchAllChildren: true).FirstOrDefault();
            else if (oldGroup is not null)
                library.SelectedNode = library.Nodes[oldGroup];
        }
        finally { library.EndUpdate(); updating = false; }

        void Populate(string label, string kind, IEnumerable<(Guid Id, string Name)> entries)
        {
            var group = AddGroup(label, kind);
            foreach (var (id, name) in entries)
                AddItem(group, kind, id, name);
            group.Expand();
        }

        TreeNode AddGroup(string label, string kind)
        {
            var group = library.Nodes.Add(kind, label);
            group.Tag = kind;
            return group;
        }

        static TreeNode AddItem(TreeNode parent, string kind, Guid id, string name)
        {
            var node = parent.Nodes.Add(id.ToString(), name);
            node.Tag = new Item(kind, id);
            return node;
        }
    }
    private void SelectLibrary(bool activateLiveScene = true)
    {
        ActivateLibraryEditor();
        if (library.SelectedNode?.Tag is not Item item) return;
        if (item.Kind == "Scene")
        {
            sceneId = item.Id;
            if (activateLiveScene) liveSceneId = item.Id;
            layerId = null;
            RefreshLayers();
            status.Text = liveMode.Checked && activateLiveScene ? $"Live scene: {library.SelectedNode.Text}"
                : $"Selected scene: {library.SelectedNode.Text}";
            if (liveMode.Checked && activateLiveScene) RenderPreview();
        }
        if (item.Kind == "Strip")
        {
            stripId = item.Id;
            layerId = null;
            RefreshLayers();
        }
    }

    private void RefreshLayers()
    {
        var scene = model.Project.Scenes.FirstOrDefault(s => s.Id == sceneId);
        var strips = StripChoice.FromEnabledStrips(model.Project.Devices);
        updating = true;
        try
        {
            layers.Rows.Clear();
            DataGridViewRow? selectedLayer = null;
            DataGridViewRow? selectedStrip = null;
            if (scene is not null)
            {
                var byStrip = scene.Layers.ToLookup(layer => layer.StripId);
                foreach (var strip in strips)
                {
                    var heading = layers.Rows[layers.Rows.Add(strip.Label)];
                    heading.Tag = new LayerRow(strip.Id);
                    if (strip.Id == stripId) selectedStrip = heading;

                    foreach (var layer in byStrip[strip.Id])
                    {
                        var effect = model.Project.Effects.FirstOrDefault(e => e.Id == layer.EffectId);
                        var source = layer.UseVideoRow ? "Video row" : effect?.Name ?? "Filter";
                        if (layer.AudioResponse != AudioResponse.None) source += $" + {layer.AudioResponse}";
                        var row = layers.Rows[layers.Rows.Add(layer.Name, source, layer.Opacity.ToString("P0"), layer.Enabled ? "Yes" : "No")];
                        row.Tag = new LayerRow(strip.Id, layer.Id);
                        row.Cells[0].Style.Padding = new Padding(16, 0, 0, 0);
                        if (layer.Id == layerId) selectedLayer = row;
                    }
                }
            }
            var selected = selectedLayer ?? selectedStrip ?? layers.Rows.Cast<DataGridViewRow>().FirstOrDefault();
            layers.ClearSelection();
            layers.CurrentCell = selected?.Cells[0];
            if (selected is not null) selected.Selected = true;
            UpdateLayerSelection(selected);
        }
        finally { updating = false; }
    }

    private void UpdateLayerSelection(DataGridViewRow? row)
    {
        var selection = row?.Tag as LayerRow;
        stripId = selection?.StripId;
        layerId = selection?.LayerId;
        addLayerItem.Enabled = stripId is not null;
        removeLayerItem.Enabled = layerId is not null;
        moveUpItem.Enabled = HasNeighbor(-1);
        moveDownItem.Enabled = HasNeighbor(1);

        bool HasNeighbor(int offset)
        {
            if (row is null || layerId is null) return false;
            int index = row.Index + offset;
            return index >= 0 && index < layers.Rows.Count &&
                layers.Rows[index].Tag is LayerRow { LayerId: not null } neighbor && neighbor.StripId == stripId;
        }
    }

    private void ChangeLayers(Func<List<EffectLayer>, List<EffectLayer>> update)
    {
        if (sceneId is not Guid id) throw new ProjectValidationException("Select a scene first.");
        model.EditScene(id, scene => scene with { Layers = update(scene.Layers) });
    }
    private void AddLayer()
    {
        if (stripId is not Guid target) throw new ProjectValidationException("Select an LED strip first.");
        var effect = library.SelectedNode?.Tag is Item { Kind: "Effect" } item
            ? model.Project.Effects.FirstOrDefault(e => e.Id == item.Id) : model.Project.Effects.FirstOrDefault();
        if (effect is null) throw new ProjectValidationException("Create an effect first.");
        var layer = CreateEffectLayer(effect, target, Guid.NewGuid());
        ChangeLayers(list => [layer, .. list]);
        layerId = layer.Id;
    }

    private static EffectLayer CreateEffectLayer(EffectDefinition effect, Guid strip, Guid id) =>
        new() { Id = id, Name = effect.Name, StripId = strip, EffectId = effect.Id };

    private void MoveLayer(int offset) => ChangeLayers(list =>
    {
        var index = list.FindIndex(l => l.Id == layerId);
        if (index < 0) return list;
        var target = list[index].StripId;
        for (int next = index + offset; next >= 0 && next < list.Count; next += offset)
        {
            if (list[next].StripId != target) continue;
            (list[index], list[next]) = (list[next], list[index]);
            break;
        }
        return list;
    });
    private void UpdateMarkers()
    {
        var cues = TimelineCues;
        var scenes = model.Project.Scenes.ToDictionary(s => s.Id, s => s.Name);
        if (timeline.Selected is { } selected)
            timeline.Selected = cues.FirstOrDefault(cue => cue.Id == selected.Id);
        timeline.Markers = cues.OrderBy(c => c.Time).Select(c => (c, scenes[c.SceneId])).ToArray();
        if (loadedTrackId is null)
        {
            duration = DemoDuration();
            position = Math.Min(position, duration);
        }
        UpdateTimelineCommands();
        timeline.Invalidate();
        RenderPreview();
    }
    private TimeSpan FramePeriod => TimeSpan.FromSeconds(1d / model.Project.FramesPerSecond);

    private async Task RunFrameLoopAsync()
    {
        using var timer = new PeriodicTimer(FramePeriod);
        frameTimer = timer;
        while (await timer.WaitForNextTickAsync() && !IsDisposed)
        {
            Tick();
            model.OfferRenderedFrames(frames);
        }
        frameTimer = null;
    }

    private void Tick()
    {
        if (liveMode.Checked) SampleLiveInput();
        else if (mediaLoaded && playerPlaybackRate > 0)
            position = Math.Min(duration, playerPosition + Stopwatch.GetElapsedTime(playerPositionStamp).TotalSeconds * playerPlaybackRate);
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
        if (!busy && effectEditor.Draft is { } draft)
            project = project with
            {
                Effects = project.Effects.Select(effect => effect == draft.Original ? draft.Preview : effect).ToList()
            };
        var input = liveMode.Checked ? liveInput : GetPlayerRenderInput();
        if (!liveMode.Checked && playerSeeking) input = input with { Audio = default };
        effectEditor.SetInput(input);
        if (liveMode.Checked)
        {
            var liveScene = project.Scenes.Any(scene => scene.Id == liveSceneId)
                ? liveSceneId : project.DefaultLiveSceneId ?? project.ActiveSceneId;
            frames = SceneRenderer.Render(project with { ActiveSceneId = liveScene }, liveClock.Elapsed, input, audioPeaks);
            time.Text = $"LIVE  {Timeline.FormatTime(liveClock.Elapsed.TotalSeconds)}";
            output.Invalidate();
            return;
        }
        IReadOnlyList<Cue> cues = loadedTrackId is not null && !mediaLoaded ? [] : TimelineCues;
        frames = SceneRenderer.RenderTimeline(project, cues, position, input, audioPeaks);
        timeline.Duration = duration;
        timeline.Position = position;
        timeline.Invalidate();
        time.Text = $"{Timeline.FormatTime(position)}  /  {Timeline.FormatTime(duration)}";
        output.Invalidate();
    }
    private void Seek(double seconds)
    {
        if (loadedTrackId is not null && !mediaLoaded) return;
        if (!liveMode.Checked) ResetAudioPeaks();
        position = Math.Clamp(seconds, 0, duration);
        if (mediaLoaded)
        {
            playerSeeking = true;
            playerPlaybackRate = 0;
            video.Send("seek", position);
        }
        else if (demoClock.IsRunning)
        {
            demoStart = position;
            demoClock.Restart();
        }
        RenderPreview();
    }
    private void TogglePlayback()
    {
        if (loadedTrackId is not null)
        {
            if (playerMediaError is null) video.Send("toggle");
            else status.Text = playerMediaError;
            return;
        }
        if (demoClock.IsRunning) demoClock.Stop();
        else
        {
            if (position >= duration)
            {
                position = 0;
                ResetAudioPeaks();
            }
            demoStart = position;
            demoClock.Restart();
        }
    }
    private double DemoDuration() => Math.Max(60, model.Project.DemoCues.Select(cue => cue.EndTime ?? cue.Time).DefaultIfEmpty().Max());

    private void ResetPlayerTransport()
    {
        if (!liveMode.Checked) ResetAudioPeaks();
        rawPlayerInput = default;
        demoClock.Reset();
        playerSeeking = false;
        playerPlaybackRate = 0;
        mediaLoaded = false;
        position = 0;
        duration = loadedTrackId is null ? DemoDuration() : 0;
        timeline.Duration = duration;
        timeline.Position = position;
        timeline.FitToDuration();
    }

    private void UpdateTimelineCommands()
    {
        bool ready = loadedTrackId is null || mediaLoaded;
        addCueItem.Enabled = addDurationCueItem.Enabled = toStartItem.Enabled = ready;
    }

    private void MediaChanged(string kind, double at, double length, double playbackRate, string? error)
    {
        if (loadedTrackId is null) return;
        if (kind is "seeking" or "seeked")
        {
            playerSeeking = kind == "seeking";
            if (!liveMode.Checked) ResetAudioPeaks();
        }
        if (kind == "error")
        {
            ResetPlayerTransport();
            playerMediaError = $"{Path.GetFileName(playerMediaPath)}: {error ?? "Media unavailable."}";
            if (!liveMode.Checked) status.Text = playerMediaError;
            RefreshEditor();
        }
        else if (kind == "loading")
        {
            if (!liveMode.Checked) status.Text = $"Loading {Path.GetFileName(playerMediaPath)}…";
        }
        else if (kind == "playbackRejected")
        {
            if (!liveMode.Checked) status.Text = $"{Path.GetFileName(playerMediaPath)}: {error}";
        }
        else if (playerMediaError is null && length > 0 && length < TimeSpan.MaxValue.TotalSeconds && double.IsFinite(at))
        {
            bool first = !mediaLoaded;
            mediaLoaded = true;
            duration = length;
            position = playerPosition = Math.Clamp(at, 0, length);
            playerPlaybackRate = playbackRate;
            playerPositionStamp = Stopwatch.GetTimestamp();
            if (first)
            {
                timeline.Duration = length;
                timeline.FitToDuration();
            }
            if (playerMediaPath is { } path && (!mediaDurations.TryGetValue(path, out var saved) || saved != length))
            {
                mediaDurations[path] = length;
                RefreshEditor();
            }
            if (!liveMode.Checked && kind != "position") status.Text = "Player  |  LED output follows the playhead";
        }
        UpdateTimelineCommands();
        if (kind == "ended" && mediaLoaded) AdvancePlaylist();
        if (!liveMode.Checked && kind != "position") RenderPreview();
    }

    private void ResetAudioPeaks()
    {
        audioPeaks.Reset();
        effectEditor.ResetAudioPeak();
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
        try { action(); RefreshAfterEdit(); }
        catch (ProjectValidationException ex) { status.Text = ex.Message; }
    }

    private void RefreshAfterEdit()
    {
        RefreshStudio();
        status.Text = !liveMode.Checked && playerMediaError is not null ? playerMediaError
            : model.IsDirty ? "Unsaved project changes" : "Project ready";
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
            ResetAudioPeaks();
            editorTrackId = selectedTrackId = null;
            mediaDurations.Clear();
            LoadTrack(model.Project.Playlist.FirstOrDefault()?.Id);
            liveSceneId = model.Project.DefaultLiveSceneId ?? model.Project.ActiveSceneId;
            sceneId = liveSceneId ?? model.Project.Scenes.FirstOrDefault()?.Id;
            stripId = layerId = null;
            editorSceneSelection = null;
            editorCueId = null;
            RefreshStudio(sceneId is Guid scene ? new Item("Scene", scene) : null);
        });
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
        });
    }

    private async Task<bool> RunStudioAction(Func<Task> action)
    {
        busy = true;
        Enabled = false;
        editor.Enabled = false;
        inspector.Enabled = false;
        effectEditor.Enabled = false;
        try
        {
            await action();
            status.Text = model.Status;
            return true;
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            return false;
        }
        finally
        {
            Enabled = true;
            busy = false;
            RefreshEditor();
            editor.Enabled = true;
            effectEditor.Enabled = true;
            UpdateOutputButton();
        }
    }
}


