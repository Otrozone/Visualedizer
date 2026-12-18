using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private bool CanPlaceTimelineCue => !busy && (loadedTrackId is null || mediaLoaded);

    private void WireTimelineRows()
    {
        var rowsMenu = new ToolStripDropDownButton("Rows");
        var add = new ToolStripMenuItem("Add Row");
        var remove = new ToolStripMenuItem("Remove Row");
        var up = new ToolStripMenuItem("Move Up");
        var down = new ToolStripMenuItem("Move Down");
        var blend = new ToolStripMenuItem("Blend");
        rowsMenu.DropDownItems.AddRange([add, remove, up, down, blend]);
        timelineTools.Items.Insert(timelineTools.Items.IndexOf(removeCueItem) + 1, rowsMenu);

        var blendChoices = Enum.GetValues<BlendMode>().ToDictionary(mode => mode, mode =>
        {
            var item = new ToolStripMenuItem(mode.ToString());
            item.Click += (_, _) => SetTimelineBlend(mode);
            blend.DropDownItems.Add(item);
            return item;
        });
        rowsMenu.DropDownOpening += (_, _) =>
        {
            ClearMenu(add.DropDownItems);
            foreach (var device in model.Project.Devices)
                foreach (var strip in device.Strips.OrderBy(strip => strip.HardwareIndex))
                    add.DropDownItems.Add(TimelineStripLabel(device, strip), null, (_, _) => AddTimelineRow(strip.Id));

            var rows = TimelineRows;
            int index = rows.ToList().FindIndex(row => row.Id == timeline.SelectedRowId);
            add.Enabled = !busy && add.DropDownItems.Count > 0;
            remove.Enabled = blend.Enabled = !busy && index >= 0;
            up.Enabled = !busy && index > 0;
            down.Enabled = !busy && index >= 0 && index < rows.Count - 1;
            foreach (var (mode, item) in blendChoices)
                item.Checked = index >= 0 && rows[index].Blend == mode;
        };
        remove.Click += (_, _) => RemoveTimelineRow();
        up.Click += (_, _) => MoveTimelineRow(-1);
        down.Click += (_, _) => MoveTimelineRow(1);
        timeline.RowSelected += id => timeline.SelectedRowId = id;

        var effectsMenu = new ContextMenuStrip();
        timeline.Disposed += (_, _) => effectsMenu.Dispose();
        addCueItem.Click += (_, _) => AddFromTimelineToolbar(addCueItem, hasDuration: false, effectsMenu);
        addDurationCueItem.Click += (_, _) => AddFromTimelineToolbar(addDurationCueItem, hasDuration: true, effectsMenu);

        timeline.AllowDrop = true;
        timeline.DragEnter += (_, e) => PreviewDrop(e);
        timeline.DragOver += (_, e) => PreviewDrop(e);
        timeline.DragLeave += (_, _) => SetDropPreview(null);
        timeline.DragDrop += (_, e) =>
        {
            var drop = FindTimelineDrop(e);
            SetDropPreview(null);
            e.Effect = DragDropEffects.None;
            if (drop is not { } target) return;
            AddTimelineCue(target.Cue);
            e.Effect = DragDropEffects.Copy;
        };

        void PreviewDrop(DragEventArgs e)
        {
            var drop = FindTimelineDrop(e);
            SetDropPreview(drop);
            e.Effect = drop is null ? DragDropEffects.None : DragDropEffects.Copy;
        }
    }

    private static void ClearMenu(ToolStripItemCollection items)
    {
        while (items.Count > 0)
        {
            var item = items[0];
            items.RemoveAt(0);
            item.Dispose();
        }
    }

    private static string TimelineStripLabel(Device device, LedStrip strip) => $"{strip.Name} · {device.Name}";

    private void AddTimelineRow(Guid stripId)
    {
        var row = new TimelineRow(Guid.NewGuid(), stripId);
        Edit(() =>
        {
            model.EditTimelineRows(loadedTrackId, (rows, _) => rows.Insert(0, row));
            timeline.ClearCueSelection();
            timeline.SelectedRowId = row.Id;
        });
        if (timeline.SelectedRowId == row.Id) timeline.RevealRow(row.Id);
        timeline.Focus();
    }

    private void MoveTimelineRow(int offset)
    {
        if (timeline.SelectedRowId is not Guid id) return;
        Edit(() => model.EditTimelineRows(loadedTrackId, (rows, _) =>
        {
            int index = rows.FindIndex(row => row.Id == id);
            int next = index + offset;
            if (index >= 0 && next >= 0 && next < rows.Count)
                (rows[index], rows[next]) = (rows[next], rows[index]);
        }));
        timeline.RevealRow(timeline.SelectedRowId);
        timeline.Focus();
    }

    private void SetTimelineBlend(BlendMode mode)
    {
        if (timeline.SelectedRowId is not Guid id) return;
        Edit(() => model.EditTimelineRows(loadedTrackId, (rows, _) =>
        {
            int index = rows.FindIndex(row => row.Id == id);
            if (index >= 0) rows[index] = rows[index] with { Blend = mode };
        }));
        timeline.Focus();
    }

    private void RemoveTimelineRow()
    {
        if (busy || timeline.SelectedRowId is not Guid id) return;
        int count = TimelineCues.Count(cue => cue.RowId == id);
        if (count > 0 && MessageBox.Show(timeline.FindForm() ?? this,
            $"Remove this strip row and its {count} cue(s)?", "Remove Timeline Row",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Edit(() => model.EditTimelineRows(loadedTrackId, (rows, cues) =>
        {
            rows.RemoveAll(row => row.Id == id);
            cues.RemoveAll(cue => cue.RowId == id);
        }));
        timeline.RevealRow(timeline.SelectedRowId);
        timeline.Focus();
    }

    private void RemoveSelectedTimelineCue()
    {
        var ids = timeline.SelectedCueIds;
        if (ids.Count == 0) return;
        Edit(() => model.EditCues(loadedTrackId, cues => cues.Where(cue => !ids.Contains(cue.Id)).ToList()));
        timeline.Focus();
    }

    private void ApplyTimelineCueDrag(IReadOnlyDictionary<Guid, Cue> changes, Guid anchorId, bool copy)
    {
        var copyIds = new Dictionary<Guid, Guid>();
        Edit(() => model.EditCues(loadedTrackId, cues =>
        {
            if (cues.Count(cue => changes.ContainsKey(cue.Id)) != changes.Count) return cues;
            if (!copy)
                return cues.Select(cue => changes.TryGetValue(cue.Id, out var preview) ? ApplyPlacement(cue, preview) : cue).ToList();

            var copies = new List<Cue>(changes.Count);
            foreach (var cue in cues)
            {
                if (!changes.TryGetValue(cue.Id, out var preview)) continue;
                var id = Guid.NewGuid();
                copyIds.Add(cue.Id, id);
                copies.Add(ApplyPlacement(cue, preview) with { Id = id });
            }
            return [.. cues, .. copies];
        }));

        if (copyIds.TryGetValue(anchorId, out var copyId) && TimelineCues.Any(cue => cue.Id == copyId))
            timeline.SelectCues(copyIds.Values, copyId);

        static Cue ApplyPlacement(Cue cue, Cue preview) =>
            cue with { Time = preview.Time, EndTime = preview.EndTime, RowId = preview.RowId };
    }

    private void AddFromTimelineToolbar(ToolStripItem button, bool hasDuration, ContextMenuStrip effectsMenu)
    {
        if (!CanPlaceTimelineCue) return;
        if (timeline.SelectedRowId is Guid rowId)
        {
            var entryId = loadedTrackId;
            ClearMenu(effectsMenu.Items);
            foreach (var choice in EffectChoice.FromEffects(model.Project.Effects).Where(choice => choice.Id is not null))
                effectsMenu.Items.Add(choice.Label, null, (_, _) =>
                {
                    if (entryId == loadedTrackId)
                        PlaceAtPlayhead(hasDuration, rowId, choice.Id, scene: null);
                });
            if (button.GetCurrentParent() is { } parent && effectsMenu.Items.Count > 0)
                effectsMenu.Show(parent, new Point(button.Bounds.Left, button.Bounds.Bottom));
            return;
        }

        if (sceneId is Guid scene)
            PlaceAtPlayhead(hasDuration, row: null, effect: null, scene);
        else
            status.Text = "Select a scene in the Library first.";
    }

    private void PlaceAtPlayhead(bool hasDuration, Guid? row, Guid? effect, Guid? scene)
    {
        if (!CanPlaceTimelineCue || (row is Guid id && !TimelineRows.Any(item => item.Id == id))) return;
        if (CreateTimelineCue(position, hasDuration, row, effect, scene) is { } cue)
            AddTimelineCue(cue);
        else
            status.Text = "There is no room to add a duration cue at the end of the timeline.";
    }

    private Cue? CreateTimelineCue(double at, bool hasDuration, Guid? row, Guid? effect, Guid? scene)
    {
        double limit = mediaLoaded ? duration : Math.BitDecrement(TimeSpan.MaxValue.TotalSeconds);
        if (hasDuration && at >= limit) return null;
        double latestStart = hasDuration ? Math.Min(Math.BitDecrement(limit), duration) : duration;
        double start = timeline.SnapCueTimeToBeat(at, 0, latestStart);
        double? end = hasDuration ? Math.Min(start + 5, limit) : null;
        if (end <= start) return null;
        if (end is double endTime)
            end = timeline.SnapCueTimeToBeat(endTime, Math.BitIncrement(start), limit);
        return new Cue(Guid.Empty, start, scene) { RowId = row, EffectId = effect, EndTime = end };
    }

    private void AddTimelineCue(Cue draft)
    {
        var cue = draft with { Id = Guid.NewGuid() };
        timeline.Focus();
        Edit(() => model.EditCues(loadedTrackId, cues => [.. cues, cue]));
        if (TimelineCues.Any(item => item.Id == cue.Id))
        {
            timeline.SelectCues([cue.Id], cue.Id);
            timeline.RevealRow(cue.RowId);
        }
    }

    private (Cue Cue, string Name)? FindTimelineDrop(DragEventArgs e)
    {
        if (!CanPlaceTimelineCue || GetSceneDrag(e) is not { SourceSceneId: null } drag ||
            model.Project.Effects.Find(effect => effect.Id == drag.Id) is not { } effect ||
            timeline.EffectDropAt(timeline.PointToClient(new Point(e.X, e.Y))) is not { } target ||
            !TimelineRows.Any(row => row.Id == target.RowId)) return null;

        var cue = CreateTimelineCue(target.Time, hasDuration: true, target.RowId, effect.Id, scene: null);
        return cue is null ? null : (cue, effect.Name);
    }

    private void SetDropPreview((Cue Cue, string Name)? preview)
    {
        if (timeline.DropPreview == preview) return;
        timeline.DropPreview = preview;
        timeline.Invalidate();
    }
}
