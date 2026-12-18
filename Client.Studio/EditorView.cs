using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed record MediaProperties
{
    public MediaProperties(string filename, string path, string availability, int cueCount, double? durationSeconds)
    {
        Filename = filename;
        Path = path;
        Availability = availability;
        CueCount = cueCount;
        Duration = durationSeconds is double seconds ? Timeline.FormatTime(seconds) : "Unknown";
    }

    public string Filename { get; }
    public string Path { get; }
    public string Availability { get; }
    public int CueCount { get; }
    public string Duration { get; }
}

internal sealed class EditorView : Panel
{
    private readonly Label empty = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Padding(12),
        Text = "Select a Library item, playlist track, Scene row, or timeline cue."
    };
    private readonly Label heading = new()
    {
        AutoSize = true,
        Dock = DockStyle.Top,
        Padding = new Padding(8, 6, 8, 6)
    };
    private readonly TableLayoutPanel fields = new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 1,
        Dock = DockStyle.Top,
        Padding = new Padding(8, 0, 8, 8)
    };
    private readonly Label error = new()
    {
        AutoSize = true,
        Dock = DockStyle.Top,
        Padding = new Padding(8, 2, 8, 4)
    };
    private readonly List<Action> refreshFields = [];
    private object? current;
    private bool syncing;

    public event Action? PropertyEdited;

    public EditorView()
    {
        Name = StudioDocking.EditorId;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.AddRange([empty, fields, error, heading]);
        fields.Hide();
        error.Hide();
        heading.Hide();
    }

    public void ShowProperties(string caption, object value, bool editAllowed)
    {
        empty.Hide();
        if (current != value)
        {
            ResetFields();
            current = value;
            BuildFields(value);
        }

        heading.Text = editAllowed ? caption : $"{caption} · Stop LEDs to edit";
        heading.Show();
        fields.Enabled = editAllowed;
        RefreshFields();
        fields.Show();
    }

    public void ShowEmpty()
    {
        ResetFields();
        fields.Hide();
        heading.Hide();
        empty.Show();
    }

    private void BuildFields(object value)
    {
        switch (value)
        {
            case MediaProperties media:
                AddReadOnly("Filename", () => media.Filename);
                AddReadOnly("Path", () => media.Path);
                AddReadOnly("Availability", () => media.Availability);
                AddReadOnly("Cues", () => media.CueCount.ToString());
                AddReadOnly("Duration", () => media.Duration);
                break;
            case CueProperties cue:
                if (cue.UsesEffect)
                {
                    AddChoice("Effect", () => cue.Effects, () => cue.AssignedEffect, effect => cue.AssignedEffect = effect, effect => effect.Label);
                    AddText("Start (s)", () => cue.StartSeconds.ToString("G"), cue.SetStart);
                    if (cue.EndSeconds is not null)
                        AddText("End (s)", () => cue.EndSeconds?.ToString("G") ?? "", cue.SetEnd);
                }
                else
                {
                    AddChoice("Scene", () => cue.Scenes, () => cue.AssignedScene, scene => cue.AssignedScene = scene, scene => scene.Label);
                    AddReadOnly("Start (s)", () => cue.StartSeconds.ToString("0.###"));
                    if (cue.EndSeconds is not null)
                        AddReadOnly("End (s)", () => cue.EndSeconds?.ToString("0.###") ?? "");
                }
                if (cue.EndSeconds is not null)
                    AddReadOnly("Duration (s)", () => cue.DurationSeconds?.ToString("0.###") ?? "");
                break;
            case NameProperties item:
                AddText("Name", () => item.Name, name => item.Name = name);
                break;
            case EffectInspector effect:
                AddText("Name", () => effect.Name, name => effect.Name = name);
                var type = new Button { AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                AddField("Type", type);
                refreshFields.Add(() => type.Text = $"{EffectPicker.Label(effect.Kind)}…");
                type.Click += (_, _) =>
                {
                    if (EffectPicker.Pick(this, effect.Kind) is { } selected && selected != effect.Kind)
                        Commit(() => effect.Kind = selected);
                };
                break;
            case LayerInspector layer:
                AddText("Name", () => layer.Name, name => layer.Name = name);
                AddCheck("Enabled", () => layer.Enabled, enabled => layer.Enabled = enabled);
                AddChoice("Effect", () => layer.Effects, () => layer.Effect, effect => layer.Effect = effect, effect => effect.Label);
                AddChoice("LED strip", () => layer.Strips, () => layer.Strip, strip => layer.Strip = strip, strip => strip.Label);
                AddNumber("Opacity (%)", () => (decimal)layer.Opacity * 100, percent => layer.Opacity = (double)(percent / 100), 100, 1);
                break;
            case DeviceProperties device:
                AddText("Name", () => device.Name, name => device.Name = name);
                AddText("Hostname or IP address", () => device.Host, host => device.Host = host);
                break;
            case StripProperties strip:
                AddText("Name", () => strip.Name, name => strip.Name = name);
                AddCheck("Enabled", () => strip.Enabled, enabled => strip.Enabled = enabled);
                AddNumber("LED count", () => strip.LedCount, count => strip.LedCount = (int)count, ProjectValidator.MaxLedsPerStrip);
                break;
        }
    }

    private void AddReadOnly(string caption, Func<string> get)
    {
        var input = new TextBox { ReadOnly = true };
        AddField(caption, input);
        refreshFields.Add(() => input.Text = get());
    }

    private void AddText(string caption, Func<string> get, Action<string> set)
    {
        var input = new TextBox();
        AddField(caption, input);
        refreshFields.Add(() => input.Text = get());
        input.Validated += (_, _) => SaveText();
        input.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Enter)
                SaveText();
            else if (e.KeyData == Keys.Escape)
                input.Text = get();
            else
                return;
            e.SuppressKeyPress = true;
        };

        void SaveText()
        {
            if (input.Text != get()) Commit(() => set(input.Text));
            input.Text = get();
        }
    }

    private void AddCheck(string caption, Func<bool> get, Action<bool> set)
    {
        var input = new CheckBox { Text = caption, AccessibleName = caption, AutoSize = true };
        fields.Controls.Add(input);
        refreshFields.Add(() => input.Checked = get());
        input.CheckedChanged += (_, _) => Commit(() => set(input.Checked));
    }

    private void AddNumber(string caption, Func<decimal> get, Action<decimal> set, decimal maximum, int decimals = 0)
    {
        var input = new NumericUpDown { Maximum = maximum, DecimalPlaces = decimals };
        AddField(caption, input);
        refreshFields.Add(() => input.Value = get());
        input.ValueChanged += (_, _) => Commit(() => set(input.Value));
    }

    private void AddChoice<T>(string caption, Func<IReadOnlyList<T>> getChoices, Func<T> get, Action<T> set, Func<T, string> label)
        where T : notnull
    {
        var input = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true, IntegralHeight = false };
        AddField(caption, input);
        input.Format += (_, e) =>
        {
            if (e.ListItem is T item) e.Value = label(item);
        };
        input.SelectionChangeCommitted += (_, _) =>
        {
            if (input.SelectedItem is T selected) Commit(() => set(selected));
        };
        refreshFields.Add(() =>
        {
            var choices = getChoices();
            if (!input.Items.Cast<T>().SequenceEqual(choices))
            {
                input.Items.Clear();
                input.Items.AddRange(choices.Cast<object>().ToArray());
            }
            input.SelectedItem = get();
        });
    }

    private void AddField(string caption, Control input)
    {
        fields.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(3, 5, 3, 0) });
        input.AccessibleName = caption;
        input.Dock = DockStyle.Top;
        fields.Controls.Add(input);
    }

    private void ResetFields()
    {
        current = null;
        foreach (var control in fields.Controls.Cast<Control>().ToArray()) control.Dispose();
        refreshFields.Clear();
        error.Hide();
        AutoScrollPosition = Point.Empty;
    }

    private void RefreshFields()
    {
        syncing = true;
        try { foreach (var refresh in refreshFields) refresh(); }
        finally { syncing = false; }
    }

    private void Commit(Action edit)
    {
        if (syncing || current is null || !fields.Enabled) return;
        try
        {
            edit();
            error.Hide();
        }
        catch (ProjectValidationException ex)
        {
            error.Text = ex.Message;
            error.MaximumSize = new Size(Math.Max(1, ClientSize.Width - Padding.Horizontal), 0);
            error.Show();
            RefreshFields();
            return;
        }
        PropertyEdited?.Invoke();
    }
}
