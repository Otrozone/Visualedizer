using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class AddDeviceDialog : Form
{
    private readonly TextBox host = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown httpPort = Port(80);
    private readonly NumericUpDown webSocketPort = Port(81);
    private readonly Button discoverButton = new() { Text = "Discover", AutoSize = true };
    private readonly Label message = new() { Dock = DockStyle.Fill };
    private CancellationTokenSource? activeRequest;

    internal Device? DiscoveredDevice { get; private set; }

    internal AddDeviceDialog(Func<Device, CancellationToken, Task<Device>> discover)
    {
        Text = "Add controller";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(435, 215);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var fields = new TableLayoutPanel { ColumnCount = 2, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(12) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        AddField(fields, 0, "Hostname or IP address", host);
        AddField(fields, 1, "HTTP port", httpPort);
        AddField(fields, 2, "WebSocket port", webSocketPort);
        fields.Controls.Add(message, 0, 3);
        fields.SetColumnSpan(message, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        actions.Controls.Add(cancel);
        actions.Controls.Add(discoverButton);
        Controls.Add(fields);
        Controls.Add(actions);
        AcceptButton = discoverButton;
        CancelButton = cancel;
        discoverButton.Click += async (_, _) => await DiscoverAsync(discover);
        FormClosing += (_, _) => activeRequest?.Cancel();
    }

    private async Task DiscoverAsync(Func<Device, CancellationToken, Task<Device>> discover)
    {
        if (activeRequest is not null) return;
        var address = host.Text.Trim();
        if (Uri.CheckHostName(address) == UriHostNameType.Unknown)
        {
            message.Text = "Enter a hostname or IP address without a scheme, path, or port.";
            host.Focus();
            return;
        }

        using var request = new CancellationTokenSource();
        activeRequest = request;
        SetFieldsEnabled(false);
        message.Text = "Reading /get-conf…";
        try
        {
            var endpoint = new Device
            {
                Id = Guid.NewGuid(), Name = address, Host = address,
                HttpPort = (int)httpPort.Value, WebSocketPort = (int)webSocketPort.Value, Strips = []
            };
            var device = await discover(endpoint, request.Token);
            if (request.IsCancellationRequested || IsDisposed) return;
            DiscoveredDevice = device;
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException)
        {
            if (!request.IsCancellationRequested && !IsDisposed)
                message.Text = "The controller did not respond in time. Check its address and HTTP port.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or ProjectValidationException or UriFormatException)
        {
            if (!request.IsCancellationRequested && !IsDisposed)
                message.Text = $"Could not discover this controller. {error.Message}";
        }
        finally
        {
            activeRequest = null;
            if (!IsDisposed && DialogResult == DialogResult.None) SetFieldsEnabled(true);
        }
    }

    private void SetFieldsEnabled(bool enabled) =>
        discoverButton.Enabled = host.Enabled = httpPort.Enabled = webSocketPort.Enabled = enabled;

    private static NumericUpDown Port(int value) => new() { Minimum = 1, Maximum = 65535, Value = value, Width = 90 };

    private static void AddField(TableLayoutPanel fields, int row, string label, Control control)
    {
        fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        control.AccessibleName = label;
        fields.Controls.Add(control, 1, row);
    }
}
