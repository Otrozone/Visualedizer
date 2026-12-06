using System.ComponentModel;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Visualedizer.WinForms;

internal sealed class StudioDocking
{
    private const string SettingsKey = @"HKEY_CURRENT_USER\Software\Visualedizer\Studio";
    private const string LayoutValue = "DockLayout";
    private const string TimelineId = "timelinePane";
    private const string VideoId = "videoPane";
    private const string InspectorId = "inspectorPane";
    private const string LibraryId = "libraryPane";
    public const string PlaylistId = "playlistPane";
    public const string EffectId = "effectPane";
    public const string EditorId = "editorPane";

    private readonly Form owner;
    private readonly Panel workspace = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, TabPage> pages = [];
    private readonly HashSet<string> hiddenPanes = [];
    private readonly List<FloatingWindow> floating = [];
    private readonly System.Windows.Forms.Timer dragTimer = new() { Interval = 16 };
    private readonly ContextMenuStrip tabMenu = new();
    private DockNode? layout;
    private Control? dockedControl;
    private bool timelineAvailable = true;
    private bool floatingReady;
    private bool rebuilding;
    private long activationOrder;
    private Drag? drag;
    private DockPreview? dragPreview;

    public StudioDocking(Form owner, SplitContainer designerLayout, params (Panel Pane, Label? Heading, string Caption)[] panels)
    {
        this.owner = owner;
        dragTimer.Tick += (_, _) => UpdateDrag(Cursor.Position);
        tabMenu.Items.Add("&Hide View", null, (_, _) =>
        {
            if (tabMenu.Tag is string id) SetPaneVisible(id, false);
        });
        foreach (var (pane, heading, caption) in panels)
        {
            heading?.Hide();
            var page = new TabPage(caption)
            {
                Name = pane.Name,
                BackColor = SystemColors.Control,
                ToolTipText = "Drag to stack, split, or float this panel"
            };
            page.Controls.Add(pane);
            pages.Add(pane.Name, page);
        }

        owner.Controls.Add(workspace);
        owner.Controls.SetChildIndex(workspace, owner.Controls.GetChildIndex(designerLayout));
        var saved = ReadLayout();
        layout = saved is null ? DefaultLayout() : saved.Docked;
        if (saved?.HiddenPanes is { } hidden)
            hiddenPanes.UnionWith(hidden.Where(id => id is not null && pages.ContainsKey(id)));
        foreach (var entry in saved?.Floating ?? [])
            CreateFloating(entry.Group!, entry.Bounds);

        RebuildLayout();
        designerLayout.Dispose();
        owner.Disposed += (_, _) =>
        {
            dragTimer.Dispose();
            tabMenu.Dispose();
            dragPreview?.Dispose();
            foreach (var window in floating) window.Dispose();
            foreach (var page in pages.Values) page.Dispose();
        };
    }

    public void SetPreviewTitle(string title)
    {
        var page = pages[VideoId];
        page.Text = title;
        if (page.FindForm() is FloatingWindow window) UpdateCaption(window);
    }

    public void RefreshTheme()
    {
        foreach (var window in floating)
        {
            StudioTheme.RefreshNativeControls(window);
            window.Invalidate(true);
        }
    }

    public string GetPaneTitle(string id) => pages[id].Text;

    public bool IsPaneAvailable(string id) => id != TimelineId || timelineAvailable;

    public bool IsPaneVisible(string id) => IsPaneAvailable(id) && !hiddenPanes.Contains(id);

    public void TogglePane(string id) => SetPaneVisible(id, !IsPaneVisible(id));

    public void ShowPane(string id)
    {
        SetPaneVisible(id, true);
        var page = pages[id];
        if (page.Parent is DockTabs tabs && tabs.SelectedTab != page)
            tabs.SelectedTab = page;
    }

    private void SetPaneVisible(string id, bool visible)
    {
        if (!IsPaneAvailable(id)) return;
        var changed = visible ? hiddenPanes.Remove(id) : hiddenPanes.Add(id);
        if (!changed) return;
        UpdatePaneVisibility();
        var page = pages[id];
        if (visible && page.Parent is DockTabs tabs)
        {
            tabs.Group.ActiveTab = id;
            tabs.SelectedTab = page;
        }
        Save();
    }

    public void SetTimelineAvailable(bool available)
    {
        timelineAvailable = available;
        UpdatePaneVisibility();
    }

    public void Reset()
    {
        hiddenPanes.Clear();
        layout = DefaultLayout();
        var previousWindows = floating.ToArray();
        floating.Clear();
        RebuildLayout();
        foreach (var window in previousWindows) window.Dispose();
        Save();
    }

    public void ShowFloatingWindows()
    {
        floatingReady = true;
        foreach (var window in floating)
        {
            window.Bounds = OnScreen(window.Bounds);
            UpdateFloatingVisibility(window);
        }
        if (floating.Count > 0) owner.Activate();
    }

    public void Save()
    {
        if (rebuilding) return;

        var positions = floating.Select(window =>
        {
            var bounds = window.WindowState == FormWindowState.Normal ? window.Bounds : window.RestoreBounds;
            return new FloatingPane(null, bounds, window.Group);
        }).ToArray();

        try
        {
            Registry.SetValue(SettingsKey, LayoutValue, JsonSerializer.Serialize(new DockLayout(layout, positions, hiddenPanes.ToArray())));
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

            var remaining = pages.Keys.ToHashSet();
            DockNode? inspectorGroup = null;
            DockNode? libraryGroup = null;
            DockNode? ReadGroup(DockNode node)
            {
                var ids = node.Tabs ?? (node.Id is { } id ? [id] : []);
                if (node.First is not null || node.Second is not null || ids.Length == 0 ||
                    !ids.All(remaining.Remove) || (node.ActiveTab is not null && !ids.Contains(node.ActiveTab)))
                    return null;
                var group = Group(ids, node.ActiveTab);
                if (ids.Contains(InspectorId)) inspectorGroup = group;
                if (ids.Contains(LibraryId)) libraryGroup = group;
                return group;
            }

            DockNode? ReadNode(DockNode node, int depth)
            {
                if (depth >= pages.Count) return null;
                if (node.Tabs is not null || node.Id is not null) return ReadGroup(node);
                if (node.First is null || node.Second is null || node.Ratio is not (> 0 and < 1)) return null;
                var first = ReadNode(node.First, depth + 1);
                var second = ReadNode(node.Second, depth + 1);
                return first is null || second is null ? null : node with { First = first, Second = second };
            }

            var docked = saved.Docked is null ? null : ReadNode(saved.Docked, 0);
            if (saved.Docked is not null && docked is null) return null;
            var windows = new List<FloatingPane>();
            foreach (var entry in saved.Floating)
            {
                if (entry is null || entry.Bounds.Width <= 0 || entry.Bounds.Height <= 0) return null;
                var group = ReadGroup(entry.Group ?? new DockNode { Id = entry.Id });
                if (group is null) return null;
                windows.Add(entry with { Group = group });
            }
            if (libraryGroup is { Tabs: { } libraryTabs } && remaining.Remove(PlaylistId))
            {
                var ids = libraryTabs.ToList();
                ids.Insert(ids.IndexOf(LibraryId) + 1, PlaylistId);
                var expanded = Group([.. ids], libraryGroup.ActiveTab);
                int index = windows.FindIndex(window => ReferenceEquals(window.Group, libraryGroup));
                if (index >= 0)
                    windows[index] = windows[index] with { Group = expanded };
                else
                    docked = ReplaceGroup(docked, libraryGroup, expanded);
                if (ReferenceEquals(inspectorGroup, libraryGroup)) inspectorGroup = expanded;
            }
            if (remaining.Count > 0 && remaining.All(id => id is EditorId or EffectId) &&
                inspectorGroup is { Tabs: { } tabs })
            {
                bool addEditor = remaining.Remove(EditorId);
                bool addEffect = remaining.Remove(EffectId);
                int index = windows.FindIndex(window => ReferenceEquals(window.Group, inspectorGroup));
                if (index >= 0)
                {
                    if (addEffect) tabs = [.. tabs, EffectId];
                    if (addEditor) tabs = [.. tabs, EditorId];
                    windows[index] = windows[index] with { Group = Group(tabs, inspectorGroup.ActiveTab) };
                }
                else
                {
                    var expanded = addEffect ? Group([.. tabs, EffectId], inspectorGroup.ActiveTab) : inspectorGroup;
                    var replacement = addEditor ? Split(expanded, Leaf(EditorId), DockStyle.Left, 0.5) : expanded;
                    docked = ReplaceGroup(docked, inspectorGroup, replacement);
                }
            }
            return remaining.Count == 0 ? new DockLayout(docked, windows.ToArray(), saved.HiddenPanes) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static DockNode DefaultLayout()
    {
        var previews = Split(Leaf("videoPane"), Leaf("outputPane"), DockStyle.Right, 0.44);
        var properties = Split(Leaf(EditorId), Leaf(InspectorId), DockStyle.Right, 0.52);
        var editing = Split(Group(["layerPane", EffectId]), properties, DockStyle.Right, 0.43);
        var content = Split(previews, editing, DockStyle.Bottom, 0.36);
        var upper = Split(Group([LibraryId, PlaylistId]), content, DockStyle.Right, 0.19);
        return Split(upper, Leaf(TimelineId), DockStyle.Bottom, 0.70);
    }

    private void RebuildLayout()
    {
        rebuilding = true;
        workspace.SuspendLayout();
        try
        {
            var previous = new List<Control>();
            if (dockedControl is not null)
            {
                previous.Add(dockedControl);
                workspace.Controls.Remove(dockedControl);
            }
            dockedControl = layout is null ? null : BuildControl(layout);
            if (dockedControl is not null) workspace.Controls.Add(dockedControl);

            foreach (var window in floating)
            {
                if (window.Controls.Count > 0 && ReferenceEquals(((DockTabs)window.Controls[0]).Group, window.Group))
                    continue;
                if (window.Controls.Count > 0)
                {
                    previous.Add(window.Controls[0]);
                    window.Controls.RemoveAt(0);
                }
                window.Controls.Add(BuildControl(window.Group));
            }

            UpdatePaneVisibility();
            // Dispose the old containers only after the existing pages have moved.
            foreach (var control in previous) control.Dispose();
        }
        finally
        {
            workspace.ResumeLayout(true);
            rebuilding = false;
        }
    }

    private Control BuildControl(DockNode node)
    {
        if (node.Tabs is not null) return CreateTabs(node);

        var split = new DockSplit(node);
        split.Panel1.Controls.Add(BuildControl(node.First!));
        split.Panel2.Controls.Add(BuildControl(node.Second!));
        return split;
    }

    private void UpdatePaneVisibility()
    {
        UpdateVisibility(dockedControl);
        foreach (var window in floating) UpdateFloatingVisibility(window);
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

        var tabs = (DockTabs)control;
        tabs.SyncPages(pages, IsPaneVisible);
        tabs.Visible = tabs.TabCount > 0;
        return tabs.TabCount > 0;
    }

    private DockTabs CreateTabs(DockNode group)
    {
        var tabs = new DockTabs(group);
        tabs.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || drag is not null || tabs.HitTab(e.Location) is not { } page) return;
            drag = new Drag(page.Name, tabs, tabs.PointToScreen(e.Location));
            dragTimer.Start();
            tabs.Capture = true;
        };
        tabs.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) EndDrag(tabs.PointToScreen(e.Location));
            else if (e.Button == MouseButtons.Right && drag is null && tabs.HitTab(e.Location) is { } page)
                ShowTabMenu(page, e.Location);
        };
        tabs.KeyDown += (_, e) =>
        {
            if (e.KeyData is not (Keys.Apps or (Keys.Shift | Keys.F10)) || drag is not null ||
                tabs.SelectedTab is not { } page) return;

            var bounds = tabs.GetTabRect(tabs.SelectedIndex);
            ShowTabMenu(page, new Point(bounds.Left, bounds.Bottom));
            e.SuppressKeyPress = true;
        };
        tabs.MouseCaptureChanged += (_, _) =>
        {
            if (!tabs.Capture && drag?.Source == tabs) EndDrag(null);
        };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (rebuilding || tabs.Syncing || tabs.SelectedTab is not { } page) return;
            group.ActiveTab = page.Name;
            if (tabs.FindForm() is FloatingWindow window) UpdateCaption(window);
        };
        return tabs;

        void ShowTabMenu(TabPage page, Point location)
        {
            tabMenu.Tag = page.Name;
            tabMenu.Show(tabs, location);
        }
    }

    private void UpdateFloatingVisibility(FloatingWindow window)
    {
        var visible = UpdateVisibility(window.Controls[0]);
        UpdateCaption(window);
        if (visible && floatingReady)
        {
            if (!window.Visible) window.Show(owner);
        }
        else window.Hide();
    }

    private static void UpdateCaption(FloatingWindow window)
    {
        if (((DockTabs)window.Controls[0]).SelectedTab is { } page) window.Text = page.Text;
    }

    private void CreateFloating(DockNode group, Rectangle bounds, Screen? preferredScreen = null)
    {
        var window = new FloatingWindow(group)
        {
            FormBorderStyle = FormBorderStyle.SizableToolWindow,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            MinimumSize = new Size(200, 125),
            Bounds = OnScreen(bounds, preferredScreen)
        };
        window.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || !floating.Contains(window)) return;
            e.Cancel = true;
            window.BeginInvoke(() =>
            {
                if (!floating.Remove(window)) return;
                DockAtWorkspaceEdge(window.Group, DockStyle.Right);
                RebuildLayout();
                window.Dispose();
                Save();
            });
        };
        window.Activated += (_, _) => window.ActivationOrder = ++activationOrder;
        floating.Add(window);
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

    private static bool HasMoved(Point start, Point location)
    {
        var threshold = SystemInformation.DragSize;
        return Math.Abs(location.X - start.X) >= threshold.Width / 2 ||
            Math.Abs(location.Y - start.Y) >= threshold.Height / 2;
    }

    private void UpdateDrag(Point point)
    {
        if (drag is not { } current) return;
        DrawTarget(HasMoved(current.Start, point) ? FindDrop(current, point) : null);
    }

    private void EndDrag(Point? point)
    {
        if (drag is not { } current) return;
        drag = null;
        dragTimer.Stop();
        DrawTarget(null);
        current.Source.Capture = false;
        if (point is not { } location || !HasMoved(current.Start, location)) return;

        if (FindDrop(current, location) is { } drop)
        {
            Dock(current, drop);
            return;
        }
        if (ScreenBounds(workspace).Contains(location) || FloatingAt(location) is not null)
            return;

        if (current.Source.FindForm() is FloatingWindow window && current.Source.Group.Tabs!.Length == 1)
        {
            var bounds = window.Bounds;
            bounds.Offset(location.X - current.Start.X, location.Y - current.Start.Y);
            window.Bounds = OnScreen(bounds, Screen.FromPoint(location));
        }
        else
        {
            var bounds = new Rectangle(location.X - 80, location.Y - 40,
                Math.Max(340, current.Source.Width + 16), Math.Max(210, current.Source.Height + 30));
            var emptiedWindow = SetGroup(current.Source, WithoutTab(current.Source.Group, current.Id));
            CreateFloating(Group([current.Id]), bounds, Screen.FromPoint(location));
            RebuildLayout();
            emptiedWindow?.Dispose();
        }
        Save();
    }

    private FloatingWindow? SetGroup(DockTabs tabs, DockNode? replacement)
    {
        if (tabs.FindForm() is not FloatingWindow window)
        {
            layout = ReplaceGroup(layout, tabs.Group, replacement);
            return null;
        }
        if (replacement is not null)
        {
            window.Group = replacement;
            return null;
        }
        floating.Remove(window);
        return window;
    }

    private void Dock(Drag current, Drop drop)
    {
        var source = current.Source;
        var id = current.Id;
        var target = drop.Target;
        FloatingWindow? emptiedWindow = null;
        if (target == source)
        {
            if (drop.Edge == DockStyle.Fill)
                SetGroup(source, WithTab(source.Group, id, drop.BeforeTab));
            else if (WithoutTab(source.Group, id) is { } remainder)
                SetGroup(source, Split(remainder, Group([id]), drop.Edge, 0.5));
            else return;
        }
        else
        {
            emptiedWindow = SetGroup(source, WithoutTab(source.Group, id));
            if (target is null) DockAtWorkspaceEdge(Group([id]), drop.Edge);
            else if (drop.Edge == DockStyle.Fill) SetGroup(target, WithTab(target.Group, id, drop.BeforeTab));
            else SetGroup(target, Split(target.Group, Group([id]), drop.Edge, 0.5));
        }

        RebuildLayout();
        emptiedWindow?.Dispose();
        Save();
    }

    private void DockAtWorkspaceEdge(DockNode group, DockStyle edge) =>
        layout = layout is null ? group : Split(layout, group, edge, EdgeRatio(edge, 0.24));

    private FloatingWindow? FloatingAt(Point point) =>
        floating.Where(window => window.Visible && window.Bounds.Contains(point)).MaxBy(window => window.ActivationOrder);

    private static Rectangle ScreenBounds(Control control) => control.RectangleToScreen(control.ClientRectangle);

    private static DockTabs? FindTabs(Control? control, Point point)
    {
        if (control is null || !control.Visible || !ScreenBounds(control).Contains(point)) return null;
        if (control is DockTabs tabs) return tabs;
        var split = (DockSplit)control;
        return FindTabs(split.Panel1.Controls[0], point) ?? FindTabs(split.Panel2.Controls[0], point);
    }

    private Drop? FindDrop(Drag current, Point point)
    {
        if (FloatingAt(point) is { } window)
        {
            var tabs = (DockTabs)window.Controls[0];
            if (!ScreenBounds(tabs).Contains(point)) return null;
            if (tabs.IsOverTabStrip(point)) return TabStripDrop(current, tabs, point);
            return tabs != current.Source ? new Drop(tabs, DockStyle.Fill, ScreenBounds(tabs)) : null;
        }

        var area = ScreenBounds(workspace);
        if (!area.Contains(point)) return null;
        var target = FindTabs(dockedControl, point);
        // Keep the outside border available for splitting below a bottom tab strip.
        var border = Math.Min(6, Math.Min(area.Width, area.Height) / 4);
        if (target is not null && Rectangle.Inflate(area, -border, -border).Contains(point) &&
            target.IsOverTabStrip(point))
            return TabStripDrop(current, target, point);

        var outer = Math.Min(24, Math.Min(area.Width, area.Height) / 4);
        if (target is null || !Rectangle.Inflate(area, -outer, -outer).Contains(point))
        {
            var edge = NearestEdge(area, point);
            return new Drop(null, edge, layout is null ? area : TargetBounds(area, edge, 0.24));
        }

        var bounds = ScreenBounds(target);
        var center = Rectangle.Inflate(bounds, -bounds.Width / 4, -bounds.Height / 4);
        if (center.Contains(point)) return target != current.Source ? new Drop(target, DockStyle.Fill, bounds) : null;
        if (target == current.Source && target.Group.Tabs!.Length == 1) return null;
        var targetEdge = NearestEdge(bounds, point);
        return new Drop(target, targetEdge, TargetBounds(bounds, targetEdge, 0.5));
    }

    private static Drop? TabStripDrop(Drag current, DockTabs target, Point point)
    {
        var local = target.PointToClient(point);
        var hit = target.HitTab(local);
        if (hit?.Name == current.Id || (target == current.Source && target.Group.Tabs!.Length == 1)) return null;

        string? before = null;
        if (hit is not null)
        {
            var index = target.TabPages.IndexOf(hit);
            var rect = target.GetTabRect(index);
            if (local.X >= rect.Left + rect.Width / 2) index++;
            while (index < target.TabCount && target.TabPages[index].Name == current.Id) index++;
            if (index < target.TabCount) before = target.TabPages[index].Name;
        }
        return new Drop(target, DockStyle.Fill, ScreenBounds(target), before);
    }

    private void DrawTarget(Drop? drop)
    {
        if (drop is null || drop.Bounds.Width < 8 || drop.Bounds.Height < 8)
        {
            dragPreview?.Hide();
            return;
        }

        dragPreview ??= new DockPreview();
        dragPreview.Highlight(drop.Bounds, drop.Edge == DockStyle.Fill);
        if (!dragPreview.Visible) dragPreview.Show(owner);
    }

    private sealed class DockPreview : Form
    {
        public DockPreview()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            Opacity = 0.38;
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

        public void Highlight(Rectangle bounds, bool stacking)
        {
            BackColor = stacking ? Color.MediumPurple : Color.DodgerBlue;
            if (Bounds != bounds) Bounds = bounds;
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
    private static DockNode Leaf(string id) => Group([id]);

    private static DockNode Group(string[] ids, string? active = null) =>
        new() { Tabs = ids, ActiveTab = active ?? ids[0] };

    private static DockNode? WithoutTab(DockNode group, string id)
    {
        var tabs = group.Tabs!;
        var index = Array.IndexOf(tabs, id);
        var remaining = tabs.Where(tab => tab != id).ToArray();
        if (remaining.Length == 0) return null;
        var active = group.ActiveTab == id ? remaining[Math.Min(index, remaining.Length - 1)] : group.ActiveTab;
        return Group(remaining, active);
    }

    private static DockNode WithTab(DockNode group, string id, string? before)
    {
        var tabs = group.Tabs!.Where(tab => tab != id).ToList();
        var index = before is null ? tabs.Count : tabs.IndexOf(before);
        tabs.Insert(index, id);
        return Group(tabs.ToArray(), id);
    }

    private static DockNode Split(DockNode target, DockNode inserted, DockStyle edge, double ratio) => new()
    {
        First = IsLeadingEdge(edge) ? inserted : target,
        Second = IsLeadingEdge(edge) ? target : inserted,
        Horizontal = edge is DockStyle.Top or DockStyle.Bottom,
        Ratio = ratio
    };

    private static DockNode? ReplaceGroup(DockNode? node, DockNode group, DockNode? replacement)
    {
        if (ReferenceEquals(node, group)) return replacement;
        if (node is null || node.Tabs is not null) return node;
        var first = ReplaceGroup(node.First, group, replacement);
        var second = ReplaceGroup(node.Second, group, replacement);
        if (first is null) return second;
        if (second is null) return first;
        if (ReferenceEquals(first, node.First) && ReferenceEquals(second, node.Second)) return node;
        return node with { First = first, Second = second };
    }

    private sealed class DockTabs : TabControl
    {
        public DockNode Group { get; }
        public bool Syncing { get; private set; }

        public DockTabs(DockNode group)
        {
            Group = group;
            Dock = DockStyle.Fill;
            Alignment = TabAlignment.Bottom;
            Padding = new Point(9, 4);
            ShowToolTips = true;
        }

        public TabPage? HitTab(Point point)
        {
            for (var index = 0; index < TabCount; index++)
            {
                if (GetTabRect(index).Contains(point)) return TabPages[index];
            }
            return null;
        }

        public bool IsOverTabStrip(Point screenPoint) => PointToClient(screenPoint).Y >= DisplayRectangle.Bottom;

        public void SyncPages(Dictionary<string, TabPage> pages, Func<string, bool> isPaneVisible)
        {
            var ids = Group.Tabs!.Where(isPaneVisible).ToArray();
            if (TabPages.Cast<TabPage>().Select(page => page.Name).SequenceEqual(ids)) return;

            Syncing = true;
            try
            {
                for (var index = TabCount - 1; index >= 0; index--)
                {
                    if (!ids.Contains(TabPages[index].Name)) TabPages.RemoveAt(index);
                }
                for (var index = 0; index < ids.Length; index++)
                {
                    var page = pages[ids[index]];
                    if (index < TabCount && TabPages[index] == page) continue;
                    if (page.Parent is DockTabs previous) previous.TabPages.Remove(page);
                    TabPages.Insert(index, page);
                }
                if (Group.ActiveTab is { } active && TabPages.ContainsKey(active))
                    SelectedTab = TabPages[active];
                else if (TabCount > 0) SelectedIndex = 0;
            }
            finally
            {
                Syncing = false;
            }
        }
    }

    private sealed class FloatingWindow(DockNode group) : Form
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public DockNode Group { get; set; } = group;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public long ActivationOrder { get; set; }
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
            BackColor = SystemColors.ControlDark;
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

    private sealed record Drag(string Id, DockTabs Source, Point Start);
    private sealed record Drop(DockTabs? Target, DockStyle Edge, Rectangle Bounds, string? BeforeTab = null);
    private sealed record FloatingPane(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id,
        Rectangle Bounds,
        DockNode? Group);
    private sealed record DockLayout(DockNode? Docked, FloatingPane[] Floating, string[]? HiddenPanes);

    private sealed record DockNode
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Id { get; init; }
        public string[]? Tabs { get; init; }
        public string? ActiveTab { get; set; }
        public DockNode? First { get; init; }
        public DockNode? Second { get; init; }
        public bool Horizontal { get; init; }
        public double Ratio { get; set; }
    }
}
