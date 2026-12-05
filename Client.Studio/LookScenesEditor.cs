using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class LookScenesEditor : Form
{
    private sealed record SceneChoice(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly SceneChoice[] scenes;
    private readonly ListBox linked = new() { Dock = DockStyle.Fill, AccessibleName = "Linked scenes in render order" };
    private readonly ListBox available = new() { Dock = DockStyle.Fill, AccessibleName = "Available scenes" };

    public List<Guid> SceneIds => linked.Items.Cast<SceneChoice>().Select(scene => scene.Id).ToList();

    public LookScenesEditor(SceneCollection look, IReadOnlyList<Scene> projectScenes)
    {
        var byName = projectScenes.ToLookup(scene => scene.Name, StringComparer.OrdinalIgnoreCase);
        scenes = projectScenes.Select((scene, index) => new SceneChoice(scene.Id,
            byName[scene.Name].Count() > 1 ? $"{scene.Name} (Scene {index + 1})" : scene.Name)).ToArray();
        var byId = scenes.ToDictionary(scene => scene.Id);
        linked.Items.AddRange(look.SceneIds.Select(id => byId[id]).ToArray());

        Text = $"Edit scenes — {look.Name}";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(640, 350);
        MinimumSize = new Size(545, 290);
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;

        var link = new Button { Text = "Link", AutoSize = true };
        var unlink = new Button { Text = "Unlink", AutoSize = true };
        var up = new Button { Text = "Move up", AutoSize = true };
        var down = new Button { Text = "Move down", AutoSize = true };
        var apply = new Button { Text = "Apply", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = apply;
        CancelButton = cancel;

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(8) };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(Pane("Linked scenes in render order", linked, unlink, up, down), 0, 0);
        content.Controls.Add(Pane("Available scenes", available, link), 1, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        actions.Controls.AddRange([cancel, apply]);
        Controls.Add(content);
        Controls.Add(actions);

        link.Click += (_, _) => Link();
        unlink.Click += (_, _) => Unlink();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        linked.SelectedIndexChanged += (_, _) => UpdateButtons();
        available.SelectedIndexChanged += (_, _) => UpdateButtons();
        if (linked.Items.Count > 0) linked.SelectedIndex = 0;
        RefreshAvailable();

        void UpdateButtons()
        {
            unlink.Enabled = linked.SelectedIndex >= 0;
            up.Enabled = linked.SelectedIndex > 0;
            down.Enabled = unlink.Enabled && linked.SelectedIndex < linked.Items.Count - 1;
            link.Enabled = available.SelectedIndex >= 0;
        }

        void RefreshAvailable(Guid? preferred = null)
        {
            int previousIndex = available.SelectedIndex;
            var linkedIds = SceneIds.ToHashSet();
            var choices = scenes.Where(scene => !linkedIds.Contains(scene.Id)).ToArray();
            available.Items.Clear();
            available.Items.AddRange(choices);
            if (choices.Length > 0)
            {
                int preferredIndex = Array.FindIndex(choices, scene => scene.Id == preferred);
                available.SelectedIndex = preferredIndex >= 0 ? preferredIndex : Math.Clamp(previousIndex, 0, choices.Length - 1);
            }
            UpdateButtons();
        }

        void Link()
        {
            if (available.SelectedItem is not SceneChoice scene) return;
            linked.SelectedIndex = linked.Items.Add(scene);
            RefreshAvailable();
        }

        void Unlink()
        {
            if (linked.SelectedItem is not SceneChoice scene) return;
            int index = linked.SelectedIndex;
            linked.Items.RemoveAt(index);
            linked.SelectedIndex = Math.Min(index, linked.Items.Count - 1);
            RefreshAvailable(scene.Id);
        }

        void Move(int offset)
        {
            int index = linked.SelectedIndex;
            int target = index + offset;
            if (linked.SelectedItem is not SceneChoice scene || target < 0 || target >= linked.Items.Count) return;
            linked.Items.RemoveAt(index);
            linked.Items.Insert(target, scene);
            linked.SelectedIndex = target;
        }
    }

    private static Panel Pane(string title, ListBox list, params Button[] buttons)
    {
        var panel = new Panel { Dock = DockStyle.Fill };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.AddRange(buttons);
        panel.Controls.Add(list);
        panel.Controls.Add(bar);
        panel.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft });
        return panel;
    }
}
