using System.Diagnostics;
using Visualedizer.Core;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

internal sealed class EffectEditor : Panel
{
    private readonly Label empty = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(12),
        Text = "Select an effect in the Library or a layer that uses an effect."
    };
    private readonly TableLayoutPanel fields = new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 2,
        Dock = DockStyle.Top,
        Padding = new Padding(8)
    };
    private readonly Label effectName = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button kind = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly HsvColorPicker primary = new();
    private readonly HsvColorPicker secondary = new();
    private readonly HsvColorPicker background = new();
    private readonly HsvColorPicker treble = new();
    private readonly ComboBox audioSource = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox audioDirection = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox audioFillStyle = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox audioDash = new() { AutoSize = true };
    private readonly DashTrackBar audioDashLength = new()
    {
        Maximum = 100, SmallChange = 1, LargeChange = 10, TickStyle = TickStyle.None,
        AutoSize = false, Height = 28, Dock = DockStyle.Fill, AccessibleName = "Dash length (%)"
    };
    private readonly Label audioDashValue = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TableLayoutPanel audioDashControl = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2
    };
    private readonly NumericUpDown audioPeakHold = new()
    {
        Maximum = EffectDefinition.MaxAudioLevelPeakHoldMilliseconds, Increment = 100
    };
    private readonly NumericUpDown speed = new() { Minimum = 0, Maximum = 20, DecimalPlaces = 3, Increment = 0.1m };
    private readonly NumericUpDown width = new() { Minimum = 1, Maximum = 100, DecimalPlaces = 2 };
    private readonly ComboBox chaseMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
    private readonly NumericUpDown chaseTrailFade = new() { Maximum = EffectDefinition.MaxChaseTrailFadeMilliseconds, Increment = 100 };
    private readonly NumericUpDown seed = new() { Minimum = int.MinValue, Maximum = int.MaxValue };
    private readonly CheckBox reverse = new() { Text = "Reverse", AutoSize = true };
    private readonly CheckBox sparkleFlash = new() { AutoSize = true };
    private readonly PreviewStrip preview = new() { Height = 22, Dock = DockStyle.Fill, Margin = new Padding(3, 5, 3, 8) };
    private readonly System.Windows.Forms.Timer previewTimer = new() { Interval = 33 };
    private readonly Stopwatch previewClock = new();
    private readonly Stopwatch audioClock = Stopwatch.StartNew();
    private readonly BasicEffectRenderer renderer = new();
    private readonly Label previewLabel;
    private readonly Label primaryLabel, secondaryLabel, speedLabel, widthLabel, seedLabel, reverseLabel;
    private readonly Label audioSourceLabel, audioDirectionLabel, audioFillStyleLabel, backgroundLabel;
    private readonly Label audioDashLabel, audioDashLengthLabel, audioPeakHoldLabel;
    private readonly Label trebleLabel, sparkleFlashLabel;
    private readonly Label chaseModeLabel, chaseTrailFadeLabel;
    private ReactiveInput previewInput;
    private AudioPeakHold audioPeakHoldState;
    private double audioPeak;
    private Guid? dashDragEffect;
    private EffectDefinition? current;
    private EffectDefinition? previewEffect;
    private double previewCycles;
    private bool syncing;

    public event Action<Guid, Func<EffectDefinition, EffectDefinition>>? EffectChanged;

    public (EffectDefinition Original, EffectDefinition Preview)? Draft { get; private set; }

    public EffectEditor()
    {
        Name = StudioDocking.EffectId;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow("Name", effectName);
        AddRow("Type", kind);
        previewLabel = AddRow("LED preview", preview);
        audioSourceLabel = AddRow("Audio source", audioSource);
        audioDirectionLabel = AddRow("Fill direction", audioDirection);
        audioFillStyleLabel = AddRow("Fill style", audioFillStyle);
        audioDashLabel = AddRow("Dash", audioDash);
        audioDashControl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        audioDashControl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        audioDashControl.Controls.Add(audioDashLength, 0, 0);
        audioDashControl.Controls.Add(audioDashValue, 1, 0);
        audioDashLengthLabel = AddRow("Dash length (%)", audioDashControl);
        audioPeakHoldLabel = AddRow("Peak hold (ms)", audioPeakHold);
        primaryLabel = AddRow("Color", primary);
        secondaryLabel = AddRow("Background", secondary);
        trebleLabel = AddRow("Treble color", treble);
        backgroundLabel = AddRow("Background", background);
        speedLabel = AddRow("Cycles / sec", speed);
        widthLabel = AddRow("Lit LEDs (%)", width);
        chaseModeLabel = AddRow("Chase mode", chaseMode);
        chaseTrailFadeLabel = AddRow("Trail fade (ms)", chaseTrailFade);
        chaseTrailFade.AccessibleDescription = "Time for a passed LED to fade to the background color. Zero turns the trail off.";
        seedLabel = AddRow("Pattern seed", seed);
        sparkleFlashLabel = AddRow("Full-range flash", sparkleFlash);
        reverseLabel = AddRow("Direction", reverse);
        reverse.AccessibleName = "Reverse direction";
        Controls.Add(fields);
        Controls.Add(empty);
        fields.Visible = false;

        audioSource.Items.AddRange(["RMS", "Bass", "Mid", "Treble"]);
        audioDirection.Items.AddRange(["Start to end", "End to start", "Mid to out"]);
        audioFillStyle.Items.AddRange(["Solid", "Gradient", "Rainbow"]);
        chaseMode.Items.AddRange(ChaseModeConverter.Modes.Cast<object>().ToArray());
        chaseMode.Format += (_, e) =>
        {
            if (e.ListItem is ChaseMode mode) e.Value = ChaseModeConverter.Label(mode);
        };
        kind.Click += (_, _) =>
        {
            if (current is { } effect && EffectPicker.Pick(this, effect.Kind) is { } selected)
                Change(value => value with { Kind = selected });
        };
        audioSource.SelectedIndexChanged += (_, _) =>
            Change(effect => effect with { AudioLevelSource = (AudioSignal)audioSource.SelectedIndex });
        audioDirection.SelectedIndexChanged += (_, _) =>
            Change(effect => effect with { AudioLevelDirection = (AudioLevelDirection)audioDirection.SelectedIndex });
        audioFillStyle.SelectedIndexChanged += (_, _) =>
            Change(effect => effect with { AudioLevelFillStyle = (AudioLevelFillStyle)audioFillStyle.SelectedIndex });
        audioDash.CheckedChanged += (_, _) => Change(effect => effect with { AudioLevelDash = audioDash.Checked });
        audioDashLength.DragStarted += () => dashDragEffect = current?.Id;
        audioDashLength.DragEnded += CommitDashLength;
        audioDashLength.ValueChanged += (_, _) => ChangeDashLength();
        WireNumber(audioPeakHold, (effect, value) => effect with { AudioLevelPeakHoldMilliseconds = (int)value });
        WireColor(primary, effect => effect.Color, (effect, color) => effect with { Color = color });
        WireColor(secondary, effect => effect.SecondaryColor, (effect, color) => effect with { SecondaryColor = color });
        WireColor(background, effect => effect.AudioLevelBackground,
            (effect, color) => effect with { AudioLevelBackground = color });
        WireColor(treble, effect => effect.AudioBandsTrebleColor ?? EffectDefinition.DefaultAudioBandsTrebleColor,
            (effect, color) => effect with { AudioBandsTrebleColor = color });
        WireNumber(speed, (effect, value) => effect with { Speed = (double)value });
        WireNumber(width, (effect, value) => effect with { Width = (double)(value / 100) });
        chaseMode.SelectionChangeCommitted += (_, _) =>
        {
            if (chaseMode.SelectedItem is ChaseMode mode)
                Change(effect => effect with { ChaseMode = mode, Reverse = false });
        };
        WireNumber(chaseTrailFade, (effect, value) => effect with { ChaseTrailFadeMilliseconds = (int)value });
        WireNumber(seed, (effect, value) => effect with { Seed = (int)value });
        reverse.CheckedChanged += (_, _) => Change(effect => effect with { Reverse = reverse.Checked });
        sparkleFlash.CheckedChanged += (_, _) => Change(effect => effect with { SparkleFlashEnabled = sparkleFlash.Checked });
        previewTimer.Tick += (_, _) =>
        {
            UpdatePreviewAnimation();
            if (previewTimer.Enabled) preview.Invalidate();
        };
        preview.Paint += PaintPreview;
        preview.VisibleChanged += (_, _) => UpdatePreviewAnimation();
    }

    public void ShowEffect(EffectDefinition? effect)
    {
        if (effect == current) return;
        bool sameEffect = effect?.Id == current?.Id && effect?.Kind == current?.Kind;
        primary.CancelDrag();
        secondary.CancelDrag();
        background.CancelDrag();
        treble.CancelDrag();
        dashDragEffect = null;
        Draft = null;
        if (!sameEffect) AutoScrollPosition = Point.Empty;
        current = effect;
        syncing = true;
        fields.SuspendLayout();
        try
        {
            fields.Visible = effect is not null;
            empty.Visible = effect is null;
            if (effect is null) return;

            var type = effect.Kind;
            effectName.Text = effect.Name;
            kind.Text = $"{EffectPicker.Label(type)}…";
            speed.Value = (decimal)effect.Speed;
            width.Value = (decimal)effect.Width * 100;
            chaseMode.SelectedItem = effect.EffectiveChaseMode;
            chaseTrailFade.Value = effect.ChaseTrailFadeMilliseconds;
            seed.Value = effect.Seed;
            reverse.Checked = effect.Reverse;
            primary.ShowColor(effect.Color, sameEffect);
            secondary.ShowColor(effect.SecondaryColor, sameEffect);
            background.ShowColor(effect.AudioLevelBackground, sameEffect);
            treble.ShowColor(effect.AudioBandsTrebleColor ?? EffectDefinition.DefaultAudioBandsTrebleColor, sameEffect);
            sparkleFlash.Checked = effect.SparkleFlashEnabled;
            audioSource.SelectedIndex = (int)effect.AudioLevelSource;
            audioDirection.SelectedIndex = (int)effect.AudioLevelDirection;
            audioFillStyle.SelectedIndex = (int)effect.AudioLevelFillStyle;
            audioDash.Checked = effect.AudioLevelDash;
            audioDashLength.Value = effect.AudioLevelDashPercent;
            UpdateDashValue();
            audioDashControl.Enabled = effect.AudioLevelDash;
            audioPeakHold.Value = effect.AudioLevelPeakHoldMilliseconds;

            bool audioLevel = type == EffectKind.AudioLevel;
            bool audioBands = type == EffectKind.AudioBands;
            bool video = type == EffectKind.ScreenVideoColors;
            bool audioGradient = audioLevel && effect.AudioLevelFillStyle == AudioLevelFillStyle.Gradient;
            bool gradient = type == EffectKind.Gradient || audioGradient;
            bool strobe = type == EffectKind.LedStrobe;
            bool sparkle = type == EffectKind.Sparkle;
            bool sparkleAndFlash = type == EffectKind.SparkleAndFlash;
            bool chase = type == EffectKind.Chase;
            bool spatial = type is EffectKind.Gradient or EffectKind.Rainbow;
            ShowRow(previewLabel, preview, strobe ? "One cycle" : "LED preview", true);
            ShowRow(audioSourceLabel, audioSource, "Audio source", audioLevel);
            ShowRow(audioDirectionLabel, audioDirection, "Fill direction", audioLevel);
            ShowRow(audioFillStyleLabel, audioFillStyle, "Fill style", audioLevel);
            ShowRow(audioDashLabel, audioDash, "Dash", audioLevel);
            ShowRow(audioDashLengthLabel, audioDashControl, "Dash length (%)", audioLevel);
            ShowRow(audioPeakHoldLabel, audioPeakHold, "Peak hold (ms)", audioLevel);
            ShowRow(backgroundLabel, background, "Background", audioLevel);
            ShowRow(primaryLabel, primary, gradient ? "Start color" : type switch
            {
                EffectKind.Pulse => "Peak color",
                EffectKind.Sparkle or EffectKind.SparkleAndFlash => "Spark color",
                EffectKind.LedStrobe => "Flash color",
                EffectKind.AudioBands => "Bass color",
                _ => "Color"
            }, !video && type != EffectKind.Rainbow &&
                (!audioLevel || effect.AudioLevelFillStyle != AudioLevelFillStyle.Rainbow));
            ShowRow(secondaryLabel, secondary, gradient ? "End color" : type switch
            {
                EffectKind.Pulse => "Low color",
                EffectKind.LedStrobe => "Off color",
                EffectKind.AudioBands => "Mid color",
                _ => "Background"
            }, audioLevel ? audioGradient : !video && type is not (EffectKind.Solid or EffectKind.Rainbow));
            ShowRow(trebleLabel, treble, "Treble color", audioBands);
            ShowRow(speedLabel, speed, strobe ? "Flashes / sec" : "Cycles / sec", !audioLevel && !audioBands && !video &&
                type != EffectKind.Solid && !gradient);
            string widthCaption = strobe ? "On time (%)" : sparkle ? "Density (%)" : sparkleAndFlash ? "Cluster width (%)" : "Lit LEDs (%)";
            ShowRow(widthLabel, width, widthCaption, sparkle || sparkleAndFlash || strobe || chase);
            ShowRow(chaseModeLabel, chaseMode, "Chase mode", chase);
            ShowRow(chaseTrailFadeLabel, chaseTrailFade, "Trail fade (ms)", chase);
            ShowRow(seedLabel, seed, "Pattern seed", sparkle || sparkleAndFlash);
            ShowRow(sparkleFlashLabel, sparkleFlash, "Full-range flash", sparkleAndFlash);
            reverseLabel.Visible = reverse.Visible = spatial;
        }
        finally
        {
            fields.ResumeLayout(true);
            syncing = false;
            PerformLayout();
            SetPreviewEffect(effect);
        }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        int width = 0;
        if (current is not null && (primary.Visible || secondary.Visible || background.Visible))
        {
            int captionWidth = fields.Controls.OfType<Label>().Where(label => label.Visible)
                .Max(label => label.PreferredWidth + label.Margin.Horizontal);
            width = fields.Padding.Horizontal + captionWidth + primary.MinimumRowWidth + primary.Margin.Horizontal;
        }
        if (AutoScrollMinSize.Width != width)
            AutoScrollMinSize = new Size(width, 0);
        base.OnLayout(levent);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) PerformLayout();
    }

    public void SetInput(ReactiveInput input)
    {
        if (previewEffect is { Kind: EffectKind.AudioLevel } effect)
        {
            double level = input.Audio.Get(effect.AudioLevelSource);
            double peak = effect.AudioLevelPeakHoldMilliseconds > 0
                ? audioPeakHoldState.Update(level, effect.AudioLevelPeakHoldMilliseconds, audioClock.Elapsed)
                : 0;
            if (previewInput.Audio.Get(effect.AudioLevelSource) != level || audioPeak != peak) preview.Invalidate();
            audioPeak = peak;
        }
        else if ((previewEffect?.Kind == EffectKind.AudioBands && input.Audio != previewInput.Audio) ||
            (previewEffect?.Kind == EffectKind.ScreenVideoColors && !input.VideoRow.Equals(previewInput.VideoRow)))
        {
            preview.Invalidate();
        }
        previewInput = input;
    }

    public void ResetAudioPeak()
    {
        audioPeakHoldState = default;
        audioPeak = 0;
        preview.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) previewTimer.Dispose();
        base.Dispose(disposing);
    }

    private Label AddRow(string caption, Control control)
    {
        var label = new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left };
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        control.AccessibleName = caption;
        int row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(label, 0, row);
        fields.Controls.Add(control, 1, row);
        return label;
    }

    private static void ShowRow(Label label, Control control, string caption, bool visible)
    {
        label.Text = control.AccessibleName = caption;
        label.Visible = control.Visible = visible;
    }

    private void Change(Func<EffectDefinition, EffectDefinition> edit)
    {
        if (!syncing && current is { } effect && edit(effect) != effect)
            EffectChanged?.Invoke(effect.Id, edit);
    }

    private void UpdateDashValue()
    {
        audioDashValue.Text = audioDashLength.Value == 0 ? "0% (1 LED)" : $"{audioDashLength.Value}%";
        audioDashLength.AccessibleDescription = audioDashValue.Text;
    }

    private void ChangeDashLength()
    {
        UpdateDashValue();
        if (syncing || current is not { Kind: EffectKind.AudioLevel } effect) return;

        int value = audioDashLength.Value;
        if (dashDragEffect == effect.Id)
        {
            var draft = effect with { AudioLevelDashPercent = value };
            Draft = draft == effect ? null : (effect, draft);
            SetPreviewEffect(draft);
        }
        else
        {
            Change(e => e with { AudioLevelDashPercent = value });
        }
    }

    private void CommitDashLength()
    {
        if (dashDragEffect is not Guid id) return;
        dashDragEffect = null;
        Draft = null;
        if (current?.Id == id)
        {
            int value = audioDashLength.Value;
            Change(effect => effect with { AudioLevelDashPercent = value });
        }
        SetPreviewEffect(current);
    }

    private void WireNumber(NumericUpDown input, Func<EffectDefinition, decimal, EffectDefinition> edit)
    {
        input.ValueChanged += (_, _) => Change(effect => edit(effect, input.Value));
        input.TextChanged += (_, _) =>
        {
            if (syncing || !input.ContainsFocus || current is not { } effect) return;
            // Preview a valid draft while typing and commit it through the normal numeric control.
            if (decimal.TryParse(input.Text, out var value) && value >= input.Minimum && value <= input.Maximum)
                SetPreviewEffect(edit(effect, value));
            else
                SetPreviewEffect(effect);
        };
        input.Validated += (_, _) => SetPreviewEffect(current);
    }

    private void WireColor(HsvColorPicker picker, Func<EffectDefinition, RgbColor> getColor,
        Func<EffectDefinition, RgbColor, EffectDefinition> setColor)
    {
        picker.HexButton.Click += (_, _) => ChooseColor(getColor, setColor);
        picker.DraftChanged += () =>
        {
            Draft = current is { } effect && picker.DraftColor is { } color && color != getColor(effect)
                ? (effect, setColor(effect, color)) : null;
            SetPreviewEffect(Draft?.Preview ?? current);
        };
        picker.ColorCommitted += color =>
        {
            Change(effect => setColor(effect, color));
            if (current is { } effect) picker.ShowColor(getColor(effect), sameEffect: true);
        };
    }

    private void ChooseColor(Func<EffectDefinition, RgbColor> getColor,
        Func<EffectDefinition, RgbColor, EffectDefinition> setColor)
    {
        if (current is not { } effect) return;
        var rgb = getColor(effect);
        using var picker = new ColorDialog { Color = Color.FromArgb(rgb.R, rgb.G, rgb.B), FullOpen = true };
        if (picker.ShowDialog(this) != DialogResult.OK || current?.Id != effect.Id || current.Kind != effect.Kind) return;
        var selected = new RgbColor(picker.Color.R, picker.Color.G, picker.Color.B);
        Change(e => setColor(e, selected));
    }

    private void SetPreviewEffect(EffectDefinition? effect)
    {
        if (effect == previewEffect) return;
        bool newEffect = effect?.Id != previewEffect?.Id || effect?.Kind != previewEffect?.Kind;
        if (newEffect || effect?.AudioLevelSource != previewEffect?.AudioLevelSource ||
            effect?.AudioLevelPeakHoldMilliseconds != previewEffect?.AudioLevelPeakHoldMilliseconds)
            ResetAudioPeak();
        if (newEffect || effect?.Speed != previewEffect?.Speed) PausePreview();
        if (newEffect) previewCycles = 0;
        previewEffect = effect;
        UpdatePreviewAnimation();
        preview.Invalidate();
    }

    private void UpdatePreviewAnimation()
    {
        if (Disposing || IsDisposed) return;
        bool animate = preview.Visible && previewEffect is
            { Speed: > 0, Kind: EffectKind.Rainbow or EffectKind.Chase or EffectKind.Pulse or EffectKind.Sparkle or EffectKind.SparkleAndFlash };
        if (animate == previewClock.IsRunning) return;
        if (animate)
        {
            previewClock.Start();
            previewTimer.Start();
        }
        else PausePreview();
    }

    private void PausePreview()
    {
        previewCycles = GetPreviewCycles();
        previewClock.Reset();
        previewTimer.Stop();
    }

    private double GetPreviewCycles() =>
        previewCycles + previewClock.Elapsed.TotalSeconds * (previewEffect?.Speed ?? 0);

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        if (previewEffect is not { } effect || preview.Width == 0 || preview.Height == 0) return;
        // A docked or floating parent can change visibility without raising a child event.
        UpdatePreviewAnimation();
        bool showCycle = effect.Kind == EffectKind.LedStrobe;
        double cycles = GetPreviewCycles();
        int count = Math.Min(96, preview.Width);
        double audioLevel = effect.Kind == EffectKind.AudioLevel ? previewInput.Audio.Get(effect.AudioLevelSource) : 0;
        using var brush = new SolidBrush(Color.Black);
        for (int i = 0; i < count; i++)
        {
            var sample = renderer.Sample(effect, effect.Color, showCycle
                ? new((double)i / count, 0, 1)
                : new(cycles, i, count)
                {
                    Audio = previewInput.Audio,
                    AudioLevel = audioLevel,
                    AudioPeak = audioPeak,
                    VideoRow = previewInput.VideoRow
                });
            brush.Color = Color.FromArgb((int)Math.Round(sample.R * 255), (int)Math.Round(sample.G * 255),
                (int)Math.Round(sample.B * 255));
            int left = i * preview.Width / count;
            int right = (i + 1) * preview.Width / count;
            e.Graphics.FillRectangle(brush, left, 0, right - left, preview.Height);
        }
        e.Graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, preview.Width - 1, preview.Height - 1);
    }

    private sealed class DashTrackBar : TrackBar
    {
        private const int LeftButtonDown = 0x0201;
        private const int LeftButtonUp = 0x0202;
        private const int LeftButtonDoubleClick = 0x0203;
        private const int CaptureChanged = 0x0215;

        public event Action? DragStarted;
        public event Action? DragEnded;

        protected override void WndProc(ref Message message)
        {
            int type = message.Msg;
            // The native control can change its value while it processes the initial click.
            if (type is LeftButtonDown or LeftButtonDoubleClick) DragStarted?.Invoke();
            base.WndProc(ref message);
            if (type is LeftButtonUp or CaptureChanged) DragEnded?.Invoke();
        }
    }

    private sealed class PreviewStrip : Panel
    {
        public PreviewStrip()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }
}
