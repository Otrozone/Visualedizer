using System.ComponentModel;
using System.Drawing.Drawing2D;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class HsvColorPicker : TableLayoutPanel
{
    private static readonly Color[] Spectrum =
        [Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red];
    private readonly ToolTip values = new();
    private readonly ColorTrackBar hue = new("Hue", "H", 360);
    private readonly ColorTrackBar saturation = new("Saturation", "S", 100);
    private readonly ColorTrackBar value = new("Value", "V", 100);
    private (Hsv Hsv, RgbColor Rgb)? dragStart;
    private Hsv hsv;
    private RgbColor rgb;

    public Button HexButton { get; } = new()
    {
        Text = "#000000",
        AccessibleName = "Hex color",
        FlatStyle = FlatStyle.Flat,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(65, 0),
        MaximumSize = new Size(65, 0),
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 0, 3, 0)
    };

    public RgbColor? DraftColor => dragStart.HasValue ? rgb : null;
    public int MinimumRowWidth => HexButton.MinimumSize.Width + HexButton.Margin.Horizontal
        + 3 * (hue.MinimumSize.Width + hue.Margin.Horizontal);
    public event Action? DraftChanged;
    public event Action<RgbColor>? ColorCommitted;

    public HsvColorPicker()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ColumnCount = 4;
        RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(HexButton, 0, 0);
        hue.Colors = Spectrum;
        AddSlider(hue, 1, position => hsv with { Hue = position * 360 });
        AddSlider(saturation, 2, position => hsv with { Saturation = position });
        AddSlider(value, 3, position => hsv with { Value = position });
    }

    public void ShowColor(RgbColor color, bool sameEffect)
    {
        if (sameEffect && color == rgb) return;
        Display(Hsv.FromRgb(color, sameEffect ? hsv : default), color);
    }

    public void CancelDrag()
    {
        hue.CancelDrag();
        saturation.CancelDrag();
        value.CancelDrag();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) values.Dispose();
        base.Dispose(disposing);
    }

    private void AddSlider(ColorTrackBar slider, int column, Func<double, Hsv> edit)
    {
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 1));
        Controls.Add(slider, column, 0);
        slider.DragStarted += () => dragStart = (hsv, rgb);
        slider.PositionEdited += position =>
        {
            var next = edit(position);
            Display(next, next.ToRgb());
            if (dragStart.HasValue) DraftChanged?.Invoke();
            else ColorCommitted?.Invoke(rgb);
        };
        slider.DragEnded += commit =>
        {
            if (dragStart is not { } start) return;
            dragStart = null;
            if (!commit) Display(start.Hsv, start.Rgb);
            DraftChanged?.Invoke();
            if (commit && rgb != start.Rgb) ColorCommitted?.Invoke(rgb);
        };
    }

    private void Display(Hsv color, RgbColor bytes)
    {
        hsv = color;
        rgb = bytes;
        HexButton.BackColor = ToColor(bytes);
        double luminance = 0.299 * bytes.R + 0.587 * bytes.G + 0.114 * bytes.B;
        HexButton.ForeColor = luminance >= 128 ? Color.Black : Color.White;
        HexButton.Text = $"#{bytes.R:X2}{bytes.G:X2}{bytes.B:X2}";
        saturation.Colors =
        [
            ToColor((hsv with { Saturation = 0 }).ToRgb()),
            ToColor((hsv with { Saturation = 1 }).ToRgb())
        ];
        value.Colors = [Color.Black, ToColor((hsv with { Value = 1 }).ToRgb())];
        UpdateSlider(hue, hsv.Hue / 360, $"{hsv.Hue:0}°");
        UpdateSlider(saturation, hsv.Saturation, $"{hsv.Saturation * 100:0}%");
        UpdateSlider(value, hsv.Value, $"{hsv.Value * 100:0}%");
    }

    private void UpdateSlider(ColorTrackBar slider, double position, string displayValue)
    {
        slider.Position = position;
        if (slider.AccessibleDescription != displayValue)
        {
            slider.AccessibleDescription = displayValue;
            values.SetToolTip(slider, $"{slider.AccessibleName} {displayValue}");
        }
        slider.Invalidate();
    }

    private static Color ToColor(RgbColor color) => Color.FromArgb(color.R, color.G, color.B);

    private readonly record struct Hsv(double Hue, double Saturation, double Value)
    {
        public static Hsv FromRgb(RgbColor rgb, Hsv previous)
        {
            int max = Math.Max(rgb.R, Math.Max(rgb.G, rgb.B));
            int min = Math.Min(rgb.R, Math.Min(rgb.G, rgb.B));
            double delta = max - min;
            // RGB cannot encode hue on gray or hue and saturation at black.
            if (max == 0) return previous with { Value = 0 };
            if (delta == 0) return new(previous.Hue, 0, max / 255d);

            var sector = max == rgb.R ? (rgb.G - rgb.B) / delta
                : max == rgb.G ? 2 + (rgb.B - rgb.R) / delta
                : 4 + (rgb.R - rgb.G) / delta;
            return new((sector * 60 + 360) % 360, delta / max, max / 255d);
        }

        public RgbColor ToRgb()
        {
            double sector = Hue % 360 / 60;
            double chroma = Value * Saturation;
            double x = chroma * (1 - Math.Abs(sector % 2 - 1));
            double offset = Value - chroma;
            var (red, green, blue) = sector switch
            {
                < 1 => (chroma, x, 0d),
                < 2 => (x, chroma, 0d),
                < 3 => (0d, chroma, x),
                < 4 => (0d, x, chroma),
                < 5 => (x, 0d, chroma),
                _ => (chroma, 0d, x)
            };
            return new(Channel(red), Channel(green), Channel(blue));

            byte Channel(double component) => (byte)Math.Round((component + offset) * 255);
        }
    }

    private sealed class ColorTrackBar : Control
    {
        private readonly string label;
        private readonly int steps;
        private bool dragging;
        private double dragOffset;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color[] Colors { get; set; } = [Color.Black, Color.White];
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public double Position { get; set; }
        public event Action? DragStarted;
        public event Action<double>? PositionEdited;
        public event Action<bool>? DragEnded;

        public ColorTrackBar(string name, string label, int steps)
        {
            this.label = label;
            this.steps = steps;
            AccessibleName = name;
            AccessibleRole = AccessibleRole.Slider;
            Dock = DockStyle.Fill;
            Margin = new Padding(1, 0, 2, 0);
            MinimumSize = new Size(58, 24);
            TabStop = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, true);
        }

        public void CancelDrag() => EndDrag(commit: false);

        private Rectangle TrackBounds
        {
            get
            {
                int labelWidth = TextRenderer.MeasureText(label, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                int left = labelWidth + LogicalToDeviceUnits(7);
                int height = LogicalToDeviceUnits(10);
                return new Rectangle(left, (Height - height) / 2,
                    Math.Max(2, Width - left - LogicalToDeviceUnits(4)), height);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            TextRenderer.DrawText(e.Graphics, label, Font, ClientRectangle, ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            var track = TrackBounds;
            using var brush = new LinearGradientBrush(track, Colors[0], Colors[^1], LinearGradientMode.Horizontal);
            if (Colors.Length > 2)
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Colors = Colors,
                    Positions = [0, 1f / 6, 2f / 6, 0.5f, 4f / 6, 5f / 6, 1]
                };
            }
            e.Graphics.FillRectangle(brush, track);
            e.Graphics.DrawRectangle(SystemPens.ControlDark, track.X, track.Y, track.Width - 1, track.Height - 1);
            int x = track.Left + (int)Math.Round(Position * (track.Width - 1));
            int halfWidth = LogicalToDeviceUnits(2);
            int overhang = LogicalToDeviceUnits(2);
            var pointer = new Rectangle(x - halfWidth, track.Top - overhang, 2 * halfWidth, track.Height + 2 * overhang);
            e.Graphics.FillRectangle(Brushes.White, pointer);
            e.Graphics.DrawRectangle(Pens.Black, pointer);
            if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Focus()) return;
            var track = TrackBounds;
            int hitPadding = LogicalToDeviceUnits(2);
            if (e.X < track.Left - hitPadding || e.X >= track.Right + hitPadding) return;
            Capture = true;
            if (!Capture) return;
            dragging = true;
            double pointerX = track.Left + Position * (track.Width - 1);
            dragOffset = Math.Abs(e.X - pointerX) <= hitPadding ? pointerX - e.X : 0;
            DragStarted?.Invoke();
            EditAt(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) EditAt(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging || e.Button != MouseButtons.Left) return;
            EditAt(e.X);
            EndDrag(commit: true);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) CancelDrag();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (dragging && keyData == Keys.Escape)
            {
                CancelDrag();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down
            or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (dragging || e.Modifiers != Keys.None) return;
            double next = e.KeyCode switch
            {
                Keys.Left or Keys.Down => Position - 1d / steps,
                Keys.Right or Keys.Up => Position + 1d / steps,
                Keys.Home => 0,
                Keys.End => 1,
                _ => double.NaN
            };
            if (double.IsNaN(next)) return;
            e.SuppressKeyPress = true;
            EditPosition(Math.Clamp(next, 0, 1));
        }

        private void EditAt(int x)
        {
            var track = TrackBounds;
            EditPosition(Math.Clamp((x + dragOffset - track.Left) / (track.Width - 1), 0, 1));
        }

        private void EditPosition(double next)
        {
            if (next != Position) PositionEdited?.Invoke(next);
        }

        private void EndDrag(bool commit)
        {
            if (!dragging) return;
            dragging = false;
            Capture = false;
            DragEnded?.Invoke(commit);
        }
    }
}
