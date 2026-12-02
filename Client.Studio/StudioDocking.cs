using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace Visualedizer.WinForms;

internal sealed class StudioDocking
{
    private const string SettingsKey = @"HKEY_CURRENT_USER\Software\Visualedizer\Studio";
    private const string LayoutValue = "DockLayout";
    private const string TimelineId = "timelinePane";

    private readonly Form owner;
    private readonly Panel workspace = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, Panel> panes;
    private readonly Dictionary<string, Form> floating = [];
    private readonly System.Windows.Forms.ToolTip tips = new();
    private DockNode? layout;
    private Control? dockedControl;
    private bool timelineVisible = true;
    private bool rebuilding;
    private Drag? drag;
    private DockPreview? dragPreview;

    public StudioDocking(Form owner, SplitContainer designerLayout, params (Panel Pane, Label Heading)[] panels)
    {
        this.owner = owner;
        panes = panels.ToDictionary(entry => entry.Pane.Name, entry => entry.Pane);

        foreach (var (pane, heading) in panels)
        {
            var id = pane.Name;
            heading.Cursor = Cursors.SizeAll;
            tips.SetToolTip(heading, "Drag to dock or float this panel");
            heading.MouseDown += (_, e) => BeginDrag(id, heading, e);
            heading.MouseMove += (_, _) => UpdateDrag();
            heading.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) EndDrag(Cursor.Position);
            };
            heading.MouseCaptureChanged += (_, _) =>
            {
                if (!heading.Capture && drag?.Heading == heading) EndDrag(null);
            };
        }

        owner.Controls.Add(workspace);
        owner.Controls.SetChildIndex(workspace, owner.Controls.GetChildIndex(designerLayout));
        var saved = ReadLayout();
        layout = saved is null ? DefaultLayout() : saved.Docked;
        foreach (var entry in saved?.Floating ?? [])
            CreateFloating(entry.Id, entry.Bounds);

        RebuildDocked();
        designerLayout.Dispose();
        owner.Disposed += (_, _) =>
        {
            dragPreview?.Dispose();
            foreach (var window in floating.Values) window.Dispose();
            tips.Dispose();
        };
    }

    public void SetPreviewTitle(string title)
    {
        if (floating.TryGetValue("videoPane", out var window)) window.Text = title;
    }

    public void SetTimelineVisible(bool visible)
    {
        timelineVisible = visible;
        UpdateVisibility(dockedControl);
        if (floating.TryGetValue(TimelineId, out var window))
        {
            if (visible) window.Show(owner);
            else window.Hide();
        }
    }

    public void Reset()
    {
        layout = DefaultLayout();
        RebuildDocked();
        foreach (var id in floating.Keys.ToArray()) RemoveFloating(id);
        Save();
    }

    public void ShowFloatingWindows()
    {
        foreach (var (id, window) in floating)
        {
            window.Bounds = OnScreen(window.Bounds);
            if (timelineVisible || id != TimelineId) window.Show(owner);
        }
        if (floating.Count > 0) owner.Activate();
    }

    public void Save()
    {
        if (rebuilding) return;

        var positions = floating.Select(entry =>
        {
            var window = entry.Value;
            var bounds = window.WindowState == FormWindowState.Normal ? window.Bounds : window.RestoreBounds;
            return new FloatingPane(entry.Key, bounds);
        }).ToArray();

        try
        {
            Registry.SetValue(SettingsKey, LayoutValue, JsonSerializer.Serialize(new DockLayout(layout, positions)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // The workspace remains usable if Windows settings are unavailable.
        }
    }

    private DockLayout? ReadLayout()
    {
        try
        {
            if (Registry.GetValue(SettingsKey, LayoutValue, null) is not string json) return null;
            var saved = JsonSerializer.Deserialize<DockLayout>(json);
            if (saved?.Floating is null) return null;

            var remaining = panes.Keys.ToHashSet();
            bool CheckNode(DockNode node, int depth)
            {
                if (depth >= panes.Count) return false;
                if (node.Id is { } id)
                    return node.First is null && node.Second is null && remaining.Remove(id);
                return node.First is not null && node.Second is not null && node.Ratio is > 0 and < 1 &&
                    CheckNode(node.First, depth + 1) && CheckNode(node.Second, depth + 1);
            }

            if (saved.Docked is not null && !CheckNode(saved.Docked, 0)) return null;
            foreach (var entry in saved.Floating)
            {
                if (entry is null || !remaining.Remove(entry.Id) || entry.Bounds.Width <= 0 || entry.Bounds.Height <= 0)
                    return null;
            }
            return remaining.Count == 0 ? saved : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static DockNode DefaultLayout()
    {
        var previews = Split(Leaf("videoPane"), Leaf("outputPane"), DockStyle.Right, 0.44);
        var editing = Split(Leaf("layerPane"), Leaf("inspectorPane"), DockStyle.Right, 0.57);
        var content = Split(previews, editing, DockStyle.Bottom, 0.36);
        var upper = Split(Leaf("libraryPane"), content, DockStyle.Right, 0.19);
        return Split(upper, Leaf(TimelineId), DockStyle.Bottom, 0.70);
    }

    private void RebuildDocked()
    {
        rebuilding = true;
        workspace.SuspendLayout();
        try
        {
            var previous = dockedControl;
            var next = layout is null ? null : BuildControl(layout);
            if (previous is not null) workspace.Controls.Remove(previous);
            if (next is not null)
            {
                workspace.Controls.Add(next);
                UpdateVisibility(next);
            }
            dockedControl = next;
            // Each pane has already moved to its new split or floating window.
            if (previous is DockSplit) previous.Dispose();
        }
        finally
        {
            workspace.ResumeLayout(true);
            rebuilding = false;
        }
    }

    private Control BuildControl(DockNode node)
    {
        if (node.Id is { } id) return panes[id];

        var split = new DockSplit(node);
        split.Panel1.Controls.Add(BuildControl(node.First!));
        split.Panel2.Controls.Add(BuildControl(node.Second!));
        return split;
    }

    private bool UpdateVisibility(Control? control)
    {
        if (control is null) return false;
        if (control is DockSplit split)
        {
            var first = UpdateVisibility(split.Panel1.Controls[0]);
            var second = UpdateVisibility(split.Panel2.Controls[0]);
            split.Panel1Collapsed = !first && second;
            split.Panel2Collapsed = first && !second;
            split.Visible = first || second;
            return first || second;
        }

        var visible = control.Name != TimelineId || timelineVisible;
        control.Visible = visible;
        return visible;
    }

    private Form CreateFloating(string id, Rectangle bounds, Screen? preferredScreen = null)
    {
        var pane = panes[id];
        var heading = pane.Controls.OfType<Label>().Single(label => label.Dock == DockStyle.Top);
        var window = new Form
        {
            Text = heading.Text,
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            MinimumSize = new Size(200, 125),
            Bounds = OnScreen(bounds, preferredScreen)
        };
        window.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || !floating.ContainsKey(id)) return;
            e.Cancel = true;
            window.BeginInvoke(() =>
            {
                if (floating.TryGetValue(id, out var current) && current == window)
                    Dock(id, new Drop(null, DockStyle.Right, Rectangle.Empty));
            });
        };
        window.Controls.Add(pane);
        floating.Add(id, window);
        return window;
    }

    private Rectangle OnScreen(Rectangle bounds, Screen? preferredScreen = null)
    {
        var screen = preferredScreen ?? Screen.AllScreens
            .Where(display => display.WorkingArea.IntersectsWith(bounds))
            .MaxBy(display =>
            {
                var overlap = Rectangle.Intersect(display.WorkingArea, bounds);
                return (long)overlap.Width * overlap.Height;
            })
            ?? Screen.FromControl(owner);
        var area = screen.WorkingArea;
        int width = Math.Clamp(bounds.Width, Math.Min(200, area.Width), area.Width);
        int height = Math.Clamp(bounds.Height, Math.Min(125, area.Height), area.Height);
        return new Rectangle(
            Math.Clamp(bounds.X, area.Left, area.Right - width),
            Math.Clamp(bounds.Y, area.Top, area.Bottom - height),
            width, height);
    }

    private void RemoveFloating(string id)
    {
        if (floating.Remove(id, out var window)) window.Dispose();
    }

    private void BeginDrag(string id, Label heading, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || drag is not null) return;
        drag = new Drag(id, heading, Cursor.Position);
        heading.Capture = true;
    }

    private static bool HasMoved(Point start, Point location)
    {
        var threshold = SystemInformation.DragSize;
        return Math.Abs(location.X - start.X) >= threshold.Width / 2 ||
            Math.Abs(location.Y - start.Y) >= threshold.Height / 2;
    }

    private void UpdateDrag()
    {
        if (drag is not { } current) return;
        var point = Cursor.Position;
        DrawTarget(HasMoved(current.Start, point) ? FindDrop(current.Id, point)?.Bounds ?? Rectangle.Empty : Rectangle.Empty);
    }

    private void EndDrag(Point? point)
    {
        if (drag is not { } current) return;
        drag = null;
        DrawTarget(Rectangle.Empty);
        current.Heading.Capture = false;
        if (point is not { } location || !HasMoved(current.Start, location)) return;

        if (FindDrop(current.Id, location) is { } drop)
        {
            Dock(current.Id, drop);
            return;
        }
        if (workspace.RectangleToScreen(workspace.ClientRectangle).Contains(location) && !IsOverFloatingWindow(location))
            return;

        if (!floating.TryGetValue(current.Id, out var window))
        {
            var pane = panes[current.Id];
            var bounds = new Rectangle(location.X - 80, location.Y - 40, Math.Max(340, pane.Width + 16), Math.Max(210, pane.Height + 30));
            window = CreateFloating(current.Id, bounds, Screen.FromPoint(location));
            layout = Remove(layout, current.Id);
            RebuildDocked();
            window.Show(owner);
        }
        else
        {
            var bounds = window.Bounds;
            bounds.Offset(location.X - current.Start.X, location.Y - current.Start.Y);
            window.Bounds = OnScreen(bounds, Screen.FromPoint(location));
        }
        Save();
    }

    private void Dock(string id, Drop drop)
    {
        layout = Remove(layout, id);
        var pane = Leaf(id);
        if (layout is null) layout = pane;
        else if (drop.Target is null) layout = Split(layout, pane, drop.Edge, EdgeRatio(drop.Edge, 0.24));
        else layout = Insert(layout, drop.Target, pane, drop.Edge);

        RebuildDocked();
        RemoveFloating(id);
        Save();
    }

    private bool IsOverFloatingWindow(Point point) =>
        floating.Values.Any(window => window.Visible && window.Bounds.Contains(point));

    private Drop? FindDrop(string id, Point point)
    {
        var area = workspace.RectangleToScreen(workspace.ClientRectangle);
        if (!area.Contains(point) || IsOverFloatingWindow(point)) return null;

        var outer = Math.Min(24, Math.Min(area.Width, area.Height) / 4);
        var inner = Rectangle.Inflate(area, -outer, -outer);
        if (!inner.Contains(point))
        {
            var edge = NearestEdge(area, point);
            return new Drop(null, edge, TargetBounds(area, edge, 0.24));
        }

        foreach (var (target, pane) in panes)
        {
            if (floating.ContainsKey(target) || !pane.Visible) continue;
            var bounds = pane.RectangleToScreen(pane.ClientRectangle);
            if (!bounds.Contains(point)) continue;
            if (target == id) return null;
            var edge = NearestEdge(bounds, point);
            return new Drop(target, edge, TargetBounds(bounds, edge, 0.5));
        }

        // Splitter gaps also accept a drop at the nearest workspace edge.
        var fallback = NearestEdge(area, point);
        return new Drop(null, fallback, TargetBounds(area, fallback, 0.24));
    }

    private void DrawTarget(Rectangle bounds)
    {
        if (bounds.Width < 8 || bounds.Height < 8)
        {
            dragPreview?.Hide();
            return;
        }

        dragPreview ??= new DockPreview();
        dragPreview.Outline(bounds);
        if (!dragPreview.Visible) dragPreview.Show(owner);
    }

    private sealed class DockPreview : Form
    {
        public DockPreview()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.DeepSkyBlue;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int WsExTransparent = 0x20;
                const int WsExNoActivate = 0x08000000;
                var parameters = base.CreateParams;
                parameters.ExStyle |= WsExTransparent | WsExNoActivate;
                return parameters;
            }
        }

        public void Outline(Rectangle bounds)
        {
            if (Region is not null && Bounds == bounds) return;
            Bounds = bounds;
            var rectangle = new Rectangle(Point.Empty, bounds.Size);
            var border = new Region(rectangle);
            border.Exclude(Rectangle.Inflate(rectangle, -3, -3));
            var previous = Region;
            Region = border;
            previous?.Dispose();
        }
    }

    private static DockStyle NearestEdge(Rectangle bounds, Point point)
    {
        var x = (double)(point.X - bounds.Left) / bounds.Width;
        var y = (double)(point.Y - bounds.Top) / bounds.Height;
        if (Math.Min(x, 1 - x) <= Math.Min(y, 1 - y))
            return x < 0.5 ? DockStyle.Left : DockStyle.Right;
        return y < 0.5 ? DockStyle.Top : DockStyle.Bottom;
    }

    private static Rectangle TargetBounds(Rectangle bounds, DockStyle edge, double fraction)
    {
        var width = (int)(bounds.Width * fraction);
        var height = (int)(bounds.Height * fraction);
        return edge switch
        {
            DockStyle.Left => new Rectangle(bounds.X, bounds.Y, width, bounds.Height),
            DockStyle.Right => new Rectangle(bounds.Right - width, bounds.Y, width, bounds.Height),
            DockStyle.Top => new Rectangle(bounds.X, bounds.Y, bounds.Width, height),
            _ => new Rectangle(bounds.X, bounds.Bottom - height, bounds.Width, height)
        };
    }

    private static bool IsLeadingEdge(DockStyle edge) => edge is DockStyle.Left or DockStyle.Top;
    private static double EdgeRatio(DockStyle edge, double fraction) => IsLeadingEdge(edge) ? fraction : 1 - fraction;
    private static DockNode Leaf(string id) => new() { Id = id };

    private static DockNode Split(DockNode target, DockNode inserted, DockStyle edge, double ratio) => new()
    {
        First = IsLeadingEdge(edge) ? inserted : target,
        Second = IsLeadingEdge(edge) ? target : inserted,
        Horizontal = edge is DockStyle.Top or DockStyle.Bottom,
        Ratio = ratio
    };

    private static DockNode? Remove(DockNode? node, string id)
    {
        if (node is null || node.Id == id) return null;
        if (node.Id is not null) return node;
        var first = Remove(node.First, id);
        var second = Remove(node.Second, id);
        if (first is null) return second;
        if (second is null) return first;
        return node with { First = first, Second = second };
    }

    private static DockNode Insert(DockNode node, string target, DockNode pane, DockStyle edge)
    {
        if (node.Id == target) return Split(node, pane, edge, 0.5);
        if (node.Id is not null) return node;
        return node with
        {
            First = Insert(node.First!, target, pane, edge),
            Second = Insert(node.Second!, target, pane, edge)
        };
    }

    private sealed class DockSplit : SplitContainer
    {
        private readonly DockNode state;
        private bool applying;
        private int lastSpan = -1;
        private int Span => (Orientation == Orientation.Horizontal ? Height : Width) - SplitterWidth;

        public DockSplit(DockNode state)
        {
            this.state = state;
            Orientation = state.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
            BackColor = Color.FromArgb(74, 88, 110);
            Dock = DockStyle.Fill;
            SplitterWidth = 6;
            Panel1MinSize = 0;
            Panel2MinSize = 0;
            SplitterMoved += (_, _) =>
            {
                if (!applying && Span > 0 && Span == lastSpan && !Panel1Collapsed && !Panel2Collapsed)
                    state.Ratio = Math.Clamp((double)SplitterDistance / Span, 0.01, 0.99);
            };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (state is null || applying) return;
            if (Panel1Collapsed || Panel2Collapsed)
            {
                lastSpan = -1;
                return;
            }

            var span = Span;
            if (span <= 0 || lastSpan == span) return;
            lastSpan = span;
            var minimum = Math.Min(40, span / 2);
            int distance = Math.Clamp((int)Math.Round(span * state.Ratio), minimum, span - minimum);
            if (SplitterDistance == distance) return;

            applying = true;
            try { SplitterDistance = distance; }
            finally { applying = false; }
        }
    }

    private sealed record Drag(string Id, Label Heading, Point Start);
    private sealed record Drop(string? Target, DockStyle Edge, Rectangle Bounds);
    private sealed record FloatingPane(string Id, Rectangle Bounds);
    private sealed record DockLayout(DockNode? Docked, FloatingPane[] Floating);

    private sealed record DockNode
    {
        public string? Id { get; init; }
        public DockNode? First { get; init; }
        public DockNode? Second { get; init; }
        public bool Horizontal { get; init; }
        public double Ratio { get; set; }
    }
}
