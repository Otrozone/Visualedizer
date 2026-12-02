using System.Diagnostics;
using Visualedizer.Core;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private readonly Stopwatch liveClock = new();
    private Panel livePanel = null!;
    private ComboBox audioDevice = null!, monitorDevice = null!;
    private CheckBox audioEnabled = null!, screenEnabled = null!, reverseRow = null!;
    private NumericUpDown rowPercent = null!, startPercent = null!, endPercent = null!;
    private ProgressBar[] meters = [];
    private Label captureStatus = null!;
    private LiveAudioCapture? audioCapture;
    private readonly ScreenRowCapture screenCapture = new();
    private ReactiveInput playerInput;
    private ReactiveInput liveInput;

    private void WireInputModes()
    {
        ledOutput.Click += async (_, _) =>
        {
            if (busy) return;
            RenderPreview();
            await RunStudioAction(model.IsRunning ? model.StopAsync : model.StartAsync);
        };
        playerMode.Click += (_, _) => SetLiveMode(false);
        liveMode.Click += (_, _) => SetLiveMode(true);

        livePanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(237, 241, 247), Visible = false, AutoScroll = true };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        audioEnabled = new CheckBox { Text = "Capture audio", AutoSize = true };
        screenEnabled = new CheckBox { Text = "Capture row", AutoSize = true };
        audioDevice = DeviceList();
        monitorDevice = DeviceList();
        audioEnabled.CheckedChanged += (_, _) => RestartLiveAudio();
        audioDevice.SelectedIndexChanged += (_, _) => RestartLiveAudio();
        rowPercent = Percent(50);
        startPercent = Percent(0);
        endPercent = Percent(100);
        reverseRow = new CheckBox { Text = "Reverse", AutoSize = true };
        controls.Controls.Add(Row(audioEnabled, audioDevice));
        controls.Controls.Add(Row(screenEnabled, monitorDevice));
        controls.Controls.Add(Row(Caption("Y %"), rowPercent, Caption("From %"), startPercent, Caption("To %"), endPercent, reverseRow));
        meters = Enumerable.Range(0, 4).Select(_ => new ProgressBar { Width = 48, Height = 14, Margin = new Padding(2, 5, 5, 2) }).ToArray();
        controls.Controls.Add(Row(Caption("RMS"), meters[0], Caption("Bass"), meters[1], Caption("Mid"), meters[2], Caption("Treble"), meters[3]));
        captureStatus = Caption("");
        controls.Controls.Add(captureStatus);
        livePanel.Controls.Add(controls);
        videoHost.Controls.Add(livePanel);
    }

    private void UpdateOutputButton() => ledOutput.Text = model.IsRunning ? "Stop LEDs" : "Start LEDs";

    private static ComboBox DeviceList() => new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    private static NumericUpDown Percent(int value) => new() { Width = 50, Minimum = 0, Maximum = 100, Value = value };
    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 5, 1, 0) };
    private static FlowLayoutPanel Row(params Control[] items)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
        row.Controls.AddRange(items);
        return row;
    }

    private void SetLiveMode(bool live)
    {
        if (live == liveMode.Checked) return;
        liveMode.Checked = live;
        playerMode.Checked = !live;
        if (live)
        {
            demoClock.Stop();
            video.Send("pause");
            liveClock.Restart();
            RefreshInputs();
            RestartLiveAudio();
        }
        else
        {
            liveClock.Stop();
            StopCapture();
        }
        video.Visible = !live;
        livePanel.Visible = live;
        if (live) livePanel.BringToFront();
        else video.BringToFront();
        videoPaneHeading.Text = live ? "LIVE INPUT" : "VIDEO PREVIEW";
        docking?.SetPreviewTitle(videoPaneHeading.Text);
        docking?.SetTimelineVisible(!live);
        status.Text = live ? "Live Input  |  Select a look and enable a capture source." : "Player  |  LED preview follows the playhead.";
        RenderPreview();
    }

    private void RefreshInputs()
    {
        var selectedAudio = (audioDevice.SelectedItem as LiveAudioCapture.Endpoint)?.Id;
        var selectedMonitor = (monitorDevice.SelectedItem as Display)?.Screen.DeviceName;
        audioDevice.Items.Clear();
        audioDevice.Items.Add("Default playback device");
        try { audioDevice.Items.AddRange(LiveAudioCapture.GetEndpoints()); }
        catch (Exception ex) { captureStatus.Text = ex.Message; }
        audioDevice.SelectedItem = audioDevice.Items.OfType<LiveAudioCapture.Endpoint>().FirstOrDefault(d => d.Id == selectedAudio);
        if (audioDevice.SelectedIndex < 0) audioDevice.SelectedIndex = 0;
        monitorDevice.Items.Clear();
        monitorDevice.Items.AddRange(Screen.AllScreens.Select(screen => new Display(screen)).ToArray());
        monitorDevice.SelectedItem = monitorDevice.Items.OfType<Display>().FirstOrDefault(d => d.Screen.DeviceName == selectedMonitor);
        if (monitorDevice.SelectedIndex < 0 && monitorDevice.Items.Count > 0) monitorDevice.SelectedIndex = 0;
    }

    private sealed record Display(Screen Screen)
    {
        public override string ToString() => $"{Screen.DeviceName}  {Screen.Bounds.Width} × {Screen.Bounds.Height}";
    }

    private void RestartLiveAudio()
    {
        DisposeAudio();
        if (!liveMode.Checked || !audioEnabled.Checked || audioDevice.SelectedIndex < 0) return;
        try { audioCapture = new LiveAudioCapture((audioDevice.SelectedItem as LiveAudioCapture.Endpoint)?.Id); }
        catch (Exception ex) { audioError = $"Audio unavailable: {ex.Message}"; }
    }

    private string? audioError;
    private string? screenError;

    private void SampleLiveInput()
    {
        if (audioCapture?.Error is { } error)
        {
            DisposeAudio();
            audioError = error;
        }
        var audio = audioCapture?.Levels ?? default;
        RgbColor[] row = [];
        if (screenEnabled.Checked && monitorDevice.SelectedItem is Display display)
        {
            if (startPercent.Value > endPercent.Value) screenError = "From % must be at most To %.";
            else
            {
                try
                {
                    row = screenCapture.Read(display.Screen, (int)rowPercent.Value, (int)startPercent.Value, (int)endPercent.Value, reverseRow.Checked);
                    screenError = null;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or ArgumentException)
                {
                    screenError = $"Screen unavailable: {ex.Message}";
                    screenEnabled.Checked = false;
                }
            }
        }
        liveInput = new(audio, row);
        meters[0].Value = MeterValue(audio.Volume);
        meters[1].Value = MeterValue(audio.Bass);
        meters[2].Value = MeterValue(audio.Mid);
        meters[3].Value = MeterValue(audio.Treble);
        captureStatus.Text = screenError ?? audioError ?? (row.Length > 0 ? $"Screen row sampled  |  {row.Length} colors" : "");
    }

    private static int MeterValue(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
    private void DisposeAudio()
    {
        audioCapture?.Dispose();
        audioCapture = null;
        audioError = null;
    }
    private void StopCapture()
    {
        DisposeAudio();
        screenCapture.Dispose();
        liveInput = default;
        screenError = null;
    }
}
