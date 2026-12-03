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
    private LiveAudioBandControls rmsBand = null!, bassBand = null!, midBand = null!, trebleBand = null!;
    private Label captureStatus = null!;
    private LiveAudioCapture? audioCapture;
    private readonly ScreenRowCapture screenCapture = new();
    private ReactiveInput rawPlayerInput;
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

        livePanel = new Panel { Dock = DockStyle.Fill, Visible = false, AutoScroll = true };
        var controls = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6), FlowDirection = FlowDirection.TopDown, WrapContents = false };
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
        controls.Controls.Add(CreateAudioRangeTable());
        captureStatus = Caption("");
        controls.Controls.Add(captureStatus);
        livePanel.Controls.Add(controls);
        videoHost.Controls.Add(livePanel);
    }

    private TableLayoutPanel CreateAudioRangeTable()
    {
        var table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 7, RowCount = 5 };
        var inputHeader = Caption("Input %");
        table.Controls.Add(inputHeader, 1, 0);
        table.SetColumnSpan(inputHeader, 2);
        var outputHeader = Caption("Output %");
        table.Controls.Add(outputHeader, 3, 0);
        table.SetColumnSpan(outputHeader, 2);
        table.Controls.Add(Caption("Low %"), 5, 0);
        table.Controls.Add(Caption("Max %"), 6, 0);

        rmsBand = new(table, 1, "RMS");
        bassBand = new(table, 2, "Bass");
        midBand = new(table, 3, "Mid");
        trebleBand = new(table, 4, "Treble");
        FormClosed += (_, _) =>
        {
            rmsBand.Save();
            bassBand.Save();
            midBand.Save();
            trebleBand.Save();
        };
        return table;
    }

    private sealed class LiveAudioBandControls
    {
        private readonly string band;
        private readonly NumericUpDown low;
        private readonly NumericUpDown max;
        private readonly (ProgressBar Bar, Label Percentage) inputMeter;
        private readonly (ProgressBar Bar, Label Percentage) outputMeter;
        private LiveAudioRange range;

        public LiveAudioBandControls(TableLayoutPanel table, int row, string band)
        {
            this.band = band;
            range = LiveAudioRangePreferences.Read(band);
            low = CreateRangeInput($"{band} low percent", range.LowPercent);
            max = CreateRangeInput($"{band} max percent", range.MaxPercent);
            low.Maximum = range.MaxPercent - LiveAudioRange.Step;
            max.Minimum = range.LowPercent + LiveAudioRange.Step;
            low.ValueChanged += (_, _) => UpdateRange(low);
            max.ValueChanged += (_, _) => UpdateRange(max);

            table.Controls.Add(Caption(band), 0, row);
            inputMeter = AddLevelMeter(table, row, 1, band, isOutput: false);
            outputMeter = AddLevelMeter(table, row, 3, band, isOutput: true);
            table.Controls.Add(low, 5, row);
            table.Controls.Add(max, 6, row);
        }

        private static (ProgressBar Bar, Label Percentage) AddLevelMeter(TableLayoutPanel table, int row, int column, string band, bool isOutput)
        {
            ProgressBar bar = isOutput ? new OutputLevelBar() : new ProgressBar();
            bar.AccessibleName = $"{band} {(isOutput ? "output" : "input")} level";
            bar.Maximum = 1000;
            Control meter = isOutput ? bar : CreateInputMeterFrame(bar);
            meter.Size = new Size(48, 14);
            meter.Anchor = AnchorStyles.Left;
            var percentage = new Label { Text = 0m.ToString("F1"), Width = 44, TextAlign = ContentAlignment.MiddleRight, Anchor = AnchorStyles.Left };
            table.Controls.Add(meter, column, row);
            table.Controls.Add(percentage, column + 1, row);
            return (bar, percentage);
        }

        private static Panel CreateInputMeterFrame(ProgressBar bar)
        {
            var frame = new Panel { Padding = new Padding(1) };
            bar.Dock = DockStyle.Fill;
            frame.Controls.Add(bar);
            frame.Paint += (_, e) =>
            {
                Color border = SystemInformation.HighContrast ? SystemColors.WindowText
                    : Application.IsDarkModeEnabled ? Color.FromArgb(0x6A, 0xA7, 0x86) : Color.FromArgb(0x4F, 0x89, 0x65);
                ControlPaint.DrawBorder(e.Graphics, frame.ClientRectangle, border, ButtonBorderStyle.Solid);
            };
            return frame;
        }

        private static NumericUpDown CreateRangeInput(string name, decimal value) => new()
        {
            AccessibleName = name,
            Width = 62,
            DecimalPlaces = 1,
            Increment = LiveAudioRange.Step,
            Minimum = 0,
            Maximum = 100,
            Value = value
        };

        private void UpdateRange(NumericUpDown input)
        {
            decimal rounded = decimal.Round(input.Value, 1, MidpointRounding.AwayFromZero);
            if (rounded != input.Value)
            {
                input.Value = rounded;
                return;
            }
            range = new(low.Value, max.Value);
            low.Maximum = range.MaxPercent - LiveAudioRange.Step;
            max.Minimum = range.LowPercent + LiveAudioRange.Step;
        }

        public double Sample(double input)
        {
            double level = double.IsNaN(input) ? 0 : Math.Clamp(input, 0, 1);
            double output = MapOutput(level);
            UpdateLevelMeter(inputMeter, level);
            UpdateLevelMeter(outputMeter, output);
            return output;
        }

        public double MapOutput(double input) =>
            range.Map(double.IsNaN(input) ? 0 : Math.Clamp(input, 0, 1));

        private static void UpdateLevelMeter((ProgressBar Bar, Label Percentage) meter, double level)
        {
            int tenths = (int)Math.Round(level * meter.Bar.Maximum, MidpointRounding.AwayFromZero);
            if (meter.Bar.Value == tenths) return;
            meter.Bar.Value = tenths;
            meter.Bar.Invalidate();
            meter.Percentage.Text = (tenths / 10m).ToString("F1");
        }

        public void Save() => LiveAudioRangePreferences.Save(band, range);
    }

    private sealed class OutputLevelBar : ProgressBar
    {
        public OutputLevelBar()
        {
            // Windows visual styles override the native progress bar's fill color.
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var (track, fill, border) = SystemInformation.HighContrast
                ? (SystemColors.Window, SystemColors.Highlight, SystemColors.WindowText)
                : Application.IsDarkModeEnabled
                    ? (Color.FromArgb(0x20, 0x31, 0x44), Color.FromArgb(0x63, 0xAF, 0xFF), Color.FromArgb(0x5E, 0x78, 0x94))
                    : (Color.FromArgb(0xE9, 0xF1, 0xFA), Color.FromArgb(0x17, 0x68, 0xB7), Color.FromArgb(0x80, 0x99, 0xB4));

            var inner = Rectangle.Inflate(ClientRectangle, -1, -1);
            if (inner.Width <= 0 || inner.Height <= 0) return;

            using var trackBrush = new SolidBrush(track);
            using var fillBrush = new SolidBrush(fill);
            e.Graphics.FillRectangle(trackBrush, inner);
            int fillWidth = (int)Math.Round(inner.Width * (Value / (double)Maximum));
            e.Graphics.FillRectangle(fillBrush, inner.X, inner.Y, fillWidth, inner.Height);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, border, ButtonBorderStyle.Solid);
        }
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
        docking?.SetPreviewTitle(live ? "Live Input" : "Video Preview");
        docking?.SetTimelineAvailable(!live);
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
        liveInput = new(new AudioLevels(rmsBand.Sample(audio.Volume), bassBand.Sample(audio.Bass),
            midBand.Sample(audio.Mid), trebleBand.Sample(audio.Treble)), row);
        captureStatus.Text = screenError ?? audioError ?? (row.Length > 0 ? $"Screen row sampled  |  {row.Length} colors" : "");
    }

    private ReactiveInput GetPlayerRenderInput()
    {
        var raw = rawPlayerInput.Audio;
        return rawPlayerInput with
        {
            Audio = new(rmsBand.MapOutput(raw.Volume), bassBand.MapOutput(raw.Bass),
                midBand.MapOutput(raw.Mid), trebleBand.MapOutput(raw.Treble)),
            LayerBrightnessAudio = raw
        };
    }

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
