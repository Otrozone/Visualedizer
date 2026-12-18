using System.ComponentModel;
using Visualedizer.App;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class DeviceEditor : Form
{
    private readonly StudioProject project;
    private readonly List<Device> devices;
    private readonly Func<Device, CancellationToken, Task<Device>> discover;
    private readonly ListBox deviceList = new() { Dock = DockStyle.Fill };
    private readonly ListBox stripList = new() { Dock = DockStyle.Fill };
    private readonly PropertyGrid properties = new() { Dock = DockStyle.Fill, ToolbarVisible = false };
    private readonly Label message = new() { AutoSize = true, MaximumSize = new Size(770, 0), Margin = new Padding(6, 6, 6, 2) };
    private bool refreshing;

    internal IReadOnlyList<Device> Devices => devices;

    public DeviceEditor(StudioProject project, Func<Device, CancellationToken, Task<Device>> discover)
    {
        this.project = project;
        this.discover = discover;
        devices = project.Devices.Select(d => d with { Strips = d.Strips.OrderBy(s => s.HardwareIndex).ToList() }).ToList();
        Text = "Devices and strips";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(795, 460);
        MinimumSize = new Size(740, 410);
        AutoScaleMode = AutoScaleMode.Dpi;

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(8) };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        content.Controls.Add(Pane("Controllers", deviceList, MakeButton("Add", AddDevice), MakeButton("Edit", () => RefreshLists(deviceList.SelectedIndex)), MakeButton("Remove", RemoveDevice)), 0, 0);
        content.Controls.Add(Pane("Strips in hardware order", stripList,
            MakeButton("Add", AddStrip), MakeButton("Remove", RemoveStrip),
            MakeButton("↑", () => MoveStrip(-1), "Move strip earlier"), MakeButton("↓", () => MoveStrip(1), "Move strip later")), 1, 0);
        content.Controls.Add(Pane("Properties", properties), 2, 0);

        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        actions.Controls.Add(cancel);
        actions.Controls.Add(MakeButton("Apply", Apply));
        var footer = new Panel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
        message.Dock = DockStyle.Top;
        footer.Controls.Add(message);
        footer.Controls.Add(actions);
        Controls.Add(content);
        Controls.Add(footer);
        CancelButton = cancel;

        deviceList.SelectedIndexChanged += (_, _) => { if (!refreshing) RefreshLists(deviceList.SelectedIndex); };
        stripList.SelectedIndexChanged += (_, _) => { if (!refreshing && stripList.SelectedIndex >= 0) InspectStrip(); };
        properties.PropertyValueChanged += (_, _) => RefreshLists(deviceList.SelectedIndex, properties.SelectedObject is StripProperties ? stripList.SelectedIndex : -1);
        RefreshLists(0);
    }

    private static Button MakeButton(string text, Action action, string? accessibleName = null)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(25, 0), AccessibleName = accessibleName ?? text };
        button.Click += (_, _) => action();
        return button;
    }

    private static Control Pane(string title, Control body, params Button[] buttons)
    {
        var panel = new Panel { Dock = DockStyle.Fill };
        panel.Controls.Add(body);
        if (buttons.Length > 0)
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            bar.Controls.AddRange(buttons);
            panel.Controls.Add(bar);
        }
        panel.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft });
        return panel;
    }

    private void RefreshLists(int deviceIndex, int stripIndex = -1)
    {
        refreshing = true;
        try
        {
            deviceList.Items.Clear();
            deviceList.Items.AddRange(devices.Select(d => d.Host.Length == 0 ? d.Name : $"{d.Name}  ({d.Host})").ToArray());
            deviceList.SelectedIndex = Math.Clamp(deviceIndex, 0, devices.Count - 1);
            stripList.Items.Clear();
            stripList.Items.AddRange(devices[deviceList.SelectedIndex].Strips
                .Select(s => $"#{s.HardwareIndex}  {s.Name} · {s.LedCount} LEDs").ToArray());
            stripList.SelectedIndex = Math.Clamp(stripIndex, -1, stripList.Items.Count - 1);
            if (stripList.SelectedIndex >= 0) InspectStrip();
            else
            {
                int index = deviceList.SelectedIndex;
                properties.SelectedObject = new DeviceProperties(() => devices[index], edit => devices[index] = edit(devices[index]));
            }
        }
        finally { refreshing = false; }
    }

    private void InspectStrip()
    {
        int device = deviceList.SelectedIndex, strip = stripList.SelectedIndex;
        properties.SelectedObject = new StripProperties(() => devices[device].Strips[strip], edit =>
            SetStrips(device, devices[device].Strips.Select((item, index) => index == strip ? edit(item) : item)));
    }

    private void SetStrips(int index, IEnumerable<LedStrip> strips) =>
        devices[index] = devices[index] with { Strips = strips.Select((s, i) => s with { HardwareIndex = i }).ToList() };

    private static LedStrip NewStrip(int index) => new()
    {
        Id = Guid.NewGuid(), Name = $"Strip {index + 1}", HardwareIndex = index,
        LedCount = 30, Enabled = true, Color = new(255, 96, 32)
    };

    private void AddDevice()
    {
        if (devices.Count >= ProjectValidator.MaxDevices) { message.Text = $"Maximum {ProjectValidator.MaxDevices} devices per project."; return; }
        using var dialog = new AddDeviceDialog(DiscoverAsync);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.DiscoveredDevice is not { } device) return;
        devices.Add(device);
        RefreshLists(devices.Count - 1);
        message.Text = $"Discovered {device.Strips.Count} strip(s) on {device.Name}. Select Apply to keep the device.";
    }

    private Task<Device> DiscoverAsync(Device device, CancellationToken cancellationToken)
    {
        var target = DeviceAddress.WebSocket(device);
        if (devices.Any(existing => existing.Host.Length > 0 && DeviceAddress.WebSocket(existing).Equals(target)))
            throw new ProjectValidationException("A device with this host and WebSocket port is already in the list.");
        return discover(device, cancellationToken);
    }

    private void RemoveDevice()
    {
        if (devices.Count == 1) { message.Text = "Keep at least one device in the project."; return; }
        int index = deviceList.SelectedIndex;
        devices.RemoveAt(index);
        RefreshLists(index);
    }

    private void AddStrip()
    {
        int index = deviceList.SelectedIndex;
        var strips = devices[index].Strips;
        if (strips.Count >= ProjectValidator.MaxStripsPerDevice) { message.Text = $"Maximum {ProjectValidator.MaxStripsPerDevice} strips per device."; return; }
        SetStrips(index, strips.Append(NewStrip(strips.Count)));
        RefreshLists(index, strips.Count);
    }

    private void RemoveStrip()
    {
        int device = deviceList.SelectedIndex, strip = stripList.SelectedIndex;
        if (strip < 0) return;
        var strips = devices[device].Strips;
        if (strips.Count == 1) { message.Text = "Keep at least one strip per device, or remove the device."; return; }
        SetStrips(device, strips.Where((_, index) => index != strip));
        RefreshLists(device, strip);
    }

    private void MoveStrip(int direction)
    {
        int device = deviceList.SelectedIndex, strip = stripList.SelectedIndex;
        int target = strip + direction;
        var strips = devices[device].Strips.ToList();
        if (strip < 0 || target < 0 || target >= strips.Count) return;
        (strips[strip], strips[target]) = (strips[target], strips[strip]);
        SetStrips(device, strips);
        RefreshLists(device, target);
    }

    private void Apply()
    {
        var candidate = MainViewModel.WithDevices(project, devices);
        try { ProjectValidator.Validate(candidate); }
        catch (ProjectValidationException error) { message.Text = error.Message; return; }
        var removedLayers = project.Scenes.Sum(s => s.Layers.Count) - candidate.Scenes.Sum(s => s.Layers.Count);
        int removedRows = project.DemoRows.Count - candidate.DemoRows.Count +
            project.Playlist.Sum(entry => entry.Rows.Count) - candidate.Playlist.Sum(entry => entry.Rows.Count);
        int removedCues = project.DemoCues.Count - candidate.DemoCues.Count +
            project.Playlist.Sum(entry => entry.Cues.Count) - candidate.Playlist.Sum(entry => entry.Cues.Count);
        var affected = new List<string>();
        if (removedLayers > 0) affected.Add($"{removedLayers} Scene layer(s)");
        if (removedRows > 0) affected.Add($"{removedRows} Timeline row(s)");
        if (removedCues > 0) affected.Add($"{removedCues} cue(s)");
        if (affected.Count > 0 && MessageBox.Show(this,
                $"Removing these strips also removes {string.Join(", ", affected)}. Apply these changes?",
                "Remove affected layers and rows", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class DeviceProperties(Func<Device> get, Action<Func<Device, Device>> change)
{
    [Category("Device")] public string Name { get => get().Name; set => change(d => d with { Name = value.Trim() }); }
    [Category("Connection"), Description("Hostname or IP address. Leave blank for preview-only use.")]
    public string Host { get => get().Host; set => change(d => d with { Host = value.Trim() }); }
    [Category("Connection"), DisplayName("HTTP port")] public int HttpPort { get => get().HttpPort; set => change(d => d with { HttpPort = value }); }
    [Category("Connection"), DisplayName("WebSocket port")] public int WebSocketPort { get => get().WebSocketPort; set => change(d => d with { WebSocketPort = value }); }
}

internal sealed class StripProperties(Func<LedStrip> get, Action<Func<LedStrip, LedStrip>> change)
{
    [Category("Strip")] public string Name { get => get().Name; set => change(s => s with { Name = value.Trim() }); }
    [Category("Strip")] public bool Enabled { get => get().Enabled; set => change(s => s with { Enabled = value }); }
    [Category("Strip"), DisplayName("LED count")] public int LedCount { get => get().LedCount; set => change(s => s with { LedCount = value }); }
    [Category("Strip"), DisplayName("Hardware index")] public int HardwareIndex => get().HardwareIndex;
    [Category("Strip"), DisplayName("Base color")]
    public Color BaseColor
    {
        get { var color = get().Color; return Color.FromArgb(color.R, color.G, color.B); }
        set => change(s => s with { Color = new RgbColor(value.R, value.G, value.B) });
    }
}
