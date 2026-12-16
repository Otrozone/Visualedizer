using System.ComponentModel;
using System.Drawing.Design;
using System.Globalization;
using System.Windows.Forms.Design;
using Visualedizer.Core;

namespace Visualedizer.WinForms;

internal sealed class EffectPicker : Form
{
    private static readonly (string Name, (EffectKind Kind, string Label)[] Effects)[] Catalog =
    [
        ("Color & Pattern", [(EffectKind.Solid, "Solid Color"), (EffectKind.Gradient, "Gradient")]),
        ("Motion", [(EffectKind.Rainbow, "Rainbow"), (EffectKind.Chase, "Chase"), (EffectKind.Pulse, "Pulse"),
            (EffectKind.Sparkle, "Sparkle"), (EffectKind.LedStrobe, "LED Strobe"), (EffectKind.SparkleAndFlash, "Sparkle & Flash")]),
        ("Audio Response", [(EffectKind.AudioLevel, "Audio Level"), (EffectKind.AudioBands, "Audio Bands")]),
        ("Image & Video", [(EffectKind.ScreenVideoColors, "Screen & Video Colors")])
    ];

    private static readonly Dictionary<EffectKind, string> Labels = Catalog.SelectMany(group => group.Effects)
        .ToDictionary(item => item.Kind, item => item.Label);

    private readonly TreeView choices = new() { Dock = DockStyle.Fill, HideSelection = false, AccessibleName = "Effect types" };

    public EffectPicker(EffectKind? current)
    {
        Text = current.HasValue ? "Change Effect Type" : "Add Effect";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new(340, 376);
        MinimumSize = new(300, 330);
        Padding = new(10);

        var select = new Button { Text = current.HasValue ? "Select" : "Add", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        buttons.Controls.AddRange([cancel, select]);
        Controls.AddRange([choices, buttons]);
        AcceptButton = select;
        CancelButton = cancel;

        TreeNode? selected = null;
        foreach (var group in Catalog)
        {
            var parent = choices.Nodes.Add(group.Name);
            foreach (var effect in group.Effects)
            {
                var node = parent.Nodes.Add(effect.Label);
                node.Tag = effect.Kind;
                if (effect.Kind == (current ?? EffectKind.Solid)) selected = node;
            }
        }
        choices.AfterSelect += (_, _) => select.Enabled = SelectedKind.HasValue;
        choices.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Node is { Tag: EffectKind } node)
            {
                choices.SelectedNode = node;
                DialogResult = DialogResult.OK;
            }
        };
        choices.ExpandAll();
        choices.SelectedNode = selected;
        ActiveControl = choices;
    }

    public EffectKind? SelectedKind => choices.SelectedNode?.Tag is EffectKind kind ? kind : null;
    public static string Label(EffectKind kind) => Labels[kind];

    public static EffectKind? Pick(IWin32Window owner, EffectKind? current = null)
    {
        using var picker = new EffectPicker(current);
        return picker.ShowDialog(owner) == DialogResult.OK ? picker.SelectedKind : null;
    }
}

internal sealed class EffectKindEditor : UITypeEditor
{
    public override UITypeEditorEditStyle GetEditStyle(ITypeDescriptorContext? context) => UITypeEditorEditStyle.Modal;

    public override object? EditValue(ITypeDescriptorContext? context, IServiceProvider provider, object? value)
    {
        if (value is not EffectKind kind || provider.GetService(typeof(IWindowsFormsEditorService)) is not IWindowsFormsEditorService service)
            return value;

        using var picker = new EffectPicker(kind);
        return service.ShowDialog(picker) == DialogResult.OK ? picker.SelectedKind ?? kind : kind;
    }
}

internal sealed class EffectKindConverter : TypeConverter
{
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
        destinationType == typeof(string) && value is EffectKind kind
            ? EffectPicker.Label(kind)
            : base.ConvertTo(context, culture, value, destinationType);
}
