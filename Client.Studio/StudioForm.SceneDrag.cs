using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private const string SceneDragFormat = "Visualedizer.Studio.SceneDrag";
    private sealed record SceneDrag(Guid Id, Guid? SourceSceneId = null)
    {
        public DragDropEffects Effect => SourceSceneId is null ? DragDropEffects.Copy : DragDropEffects.Move;
    }

    private sealed record SceneDrop(Guid SceneId, Guid StripId, Guid? BeforeLayerId, int MarkerRow, bool BelowRow);
    private SceneDrag? sceneDrag;
    private SceneDrop? sceneDrop;

    private void WireSceneDrag()
    {
        library.ItemDrag += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && libraryRename is null &&
                e.Item is TreeNode { Tag: Item { Kind: "Effect" } effect })
                BeginSceneDrag(library, new(effect.Id));
        };

        (SceneDrag Drag, Rectangle Threshold)? pending = null;
        layers.MouseDown += (_, e) =>
        {
            pending = null;
            if (busy || e.Button != MouseButtons.Left || sceneId is not Guid scene) return;
            var hit = layers.HitTest(e.X, e.Y);
            if (hit.RowIndex < 0 || layers.Rows[hit.RowIndex].Tag is not LayerRow { LayerId: Guid id }) return;

            var size = SystemInformation.DragSize;
            var bounds = new Rectangle(e.X - size.Width / 2, e.Y - size.Height / 2, size.Width, size.Height);
            pending = (new SceneDrag(id, scene), bounds);
        };
        layers.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
            {
                pending = null;
                return;
            }
            if (pending is not { } drag || drag.Threshold.Contains(e.Location)) return;
            pending = null;
            BeginSceneDrag(layers, drag.Drag);
        };
        layers.MouseUp += (_, _) => pending = null;

        var scroll = new System.Windows.Forms.Timer { Interval = 110 };
        layers.Disposed += (_, _) => scroll.Dispose();
        scroll.Tick += (_, _) =>
        {
            if (sceneDrag is not { } drag || busy)
            {
                EndHover();
                return;
            }

            var point = layers.PointToClient(Cursor.Position);
            if (!layers.ClientRectangle.Contains(point))
            {
                EndHover();
                return;
            }

            var first = layers.FirstDisplayedScrollingRowIndex;
            if (first < 0) return;
            int edge = SystemInformation.VerticalScrollBarArrowHeight;
            if (point.Y >= layers.ColumnHeadersHeight && point.Y < layers.ColumnHeadersHeight + edge && first > 0)
                layers.FirstDisplayedScrollingRowIndex = first - 1;
            else if (point.Y >= layers.ClientSize.Height - edge && first < layers.Rows.Count - 1 &&
                first + layers.DisplayedRowCount(includePartialRow: false) < layers.Rows.Count)
                layers.FirstDisplayedScrollingRowIndex = first + 1;
            SetSceneDrop(FindSceneDrop(drag, point));
        };

        layers.AllowDrop = true;
        layers.DragEnter += (_, e) => UpdateHover(e);
        layers.DragOver += (_, e) => UpdateHover(e);
        layers.DragLeave += (_, _) => EndHover();
        layers.DragDrop += (_, e) =>
        {
            var drag = GetSceneDrag(e);
            var target = drag is null ? null : FindSceneDrop(drag, layers.PointToClient(new Point(e.X, e.Y)));
            EndHover();
            e.Effect = DragDropEffects.None;
            if (drag is null || target is null) return;
            Edit(() =>
            {
                PlaceSceneLayer(drag, target);
                e.Effect = drag.Effect;
            });
        };
        layers.Paint += (_, e) =>
        {
            if (sceneDrop is not { } target || target.MarkerRow >= layers.Rows.Count) return;
            var bounds = layers.GetRowDisplayRectangle(target.MarkerRow, cutOverflow: false);
            if (bounds.IsEmpty) return;
            int y = target.BelowRow ? bounds.Bottom - 1 : bounds.Top + 1;
            if (y < layers.ColumnHeadersHeight || y >= layers.ClientSize.Height) return;
            using var pen = new Pen(SystemColors.Highlight, 3);
            e.Graphics.DrawLine(pen, bounds.Left + 4, y, bounds.Right - 4, y);
        };

        void UpdateHover(DragEventArgs e)
        {
            if (GetSceneDrag(e) is not { } drag)
            {
                e.Effect = DragDropEffects.None;
                EndHover();
                return;
            }
            scroll.Start();
            var target = FindSceneDrop(drag, layers.PointToClient(new Point(e.X, e.Y)));
            e.Effect = target is null ? DragDropEffects.None : drag.Effect;
            SetSceneDrop(target);
        }

        void EndHover()
        {
            scroll.Stop();
            SetSceneDrop(null);
        }
    }

    private void BeginSceneDrag(Control source, SceneDrag drag)
    {
        if (busy || sceneDrag is not null) return;
        var data = new DataObject();
        data.SetData(SceneDragFormat, autoConvert: false, "Studio");
        sceneDrag = drag;
        try { source.DoDragDrop(data, drag.Effect); }
        finally
        {
            sceneDrag = null;
            SetSceneDrop(null);
            SetDropPreview(null);
        }
    }

    private SceneDrag? GetSceneDrag(DragEventArgs e) =>
        !busy && sceneDrag is { } drag && (e.AllowedEffect & drag.Effect) != 0 &&
        e.Data?.GetDataPresent(SceneDragFormat, autoConvert: false) == true ? drag : null;

    private void SetSceneDrop(SceneDrop? target)
    {
        if (target == sceneDrop) return;
        sceneDrop = target;
        layers.Invalidate();
    }

    private SceneDrop? FindSceneDrop(SceneDrag drag, Point point)
    {
        if (sceneId is not Guid scene || (drag.SourceSceneId is Guid source && source != scene)) return null;
        var hit = layers.HitTest(point.X, point.Y);
        if (hit.RowIndex < 0 || layers.Rows[hit.RowIndex].Tag is not LayerRow row) return null;
        var bounds = layers.GetRowDisplayRectangle(hit.RowIndex, cutOverflow: false);
        bool below = row.LayerId is null || point.Y >= bounds.Top + bounds.Height / 2;
        var before = below ? LayerAt(hit.RowIndex + 1, row.StripId) : row.LayerId;

        if (drag.SourceSceneId is not null)
        {
            var previous = below ? row.LayerId : LayerAt(hit.RowIndex - 1, row.StripId);
            if (before == drag.Id || previous == drag.Id) return null;
        }

        return new SceneDrop(scene, row.StripId, before, hit.RowIndex, below);

        Guid? LayerAt(int index, Guid strip) => index >= 0 && index < layers.Rows.Count &&
            layers.Rows[index].Tag is LayerRow other && other.StripId == strip ? other.LayerId : null;
    }

    private void PlaceSceneLayer(SceneDrag drag, SceneDrop target)
    {
        if (!model.Project.Devices.SelectMany(d => d.Strips).Any(s => s.Id == target.StripId && s.Enabled))
            throw new ProjectValidationException("The destination LED strip is unavailable.");

        var id = drag.SourceSceneId is null ? Guid.NewGuid() : drag.Id;
        model.EditScene(target.SceneId, scene =>
        {
            var rows = scene.Layers;
            EffectLayer layer;
            if (drag.SourceSceneId is not null)
            {
                int source = rows.FindIndex(row => row.Id == drag.Id);
                if (source < 0) throw new ProjectValidationException("The layer being moved is unavailable.");
                layer = rows[source] with { StripId = target.StripId };
                rows.RemoveAt(source);
            }
            else
            {
                var effect = model.Project.Effects.FirstOrDefault(e => e.Id == drag.Id)
                    ?? throw new ProjectValidationException("The dragged effect is unavailable.");
                layer = CreateEffectLayer(effect, target.StripId, id);
            }

            int index;
            if (target.BeforeLayerId is Guid before)
            {
                index = rows.FindIndex(row => row.Id == before && row.StripId == target.StripId);
                if (index < 0) throw new ProjectValidationException("The destination layer is unavailable.");
            }
            else
            {
                int last = rows.FindLastIndex(row => row.StripId == target.StripId);
                index = last >= 0 ? last + 1 : rows.Count;
            }
            rows.Insert(index, layer);
            return scene;
        });

        layerId = id;
        editorSceneSelection = (target.SceneId, new Item("Layer", id));
    }
}
