using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private (TreeNode Node, TreeNode? PreviousSelection)? libraryRename;

    private void WireLibraryManagement()
    {
        addLookItem.Click += (_, _) => AddLibraryItem("Look");
        addSceneItem.Click += (_, _) => AddLibraryItem("Scene");
        addEffectItem.Click += (_, _) => AddLibraryItem("Effect");

        var menu = new ContextMenuStrip();
        var add = new ToolStripMenuItem();
        var rename = new ToolStripMenuItem("Rename") { ShortcutKeyDisplayString = "F2" };
        var duplicate = new ToolStripMenuItem("Duplicate");
        var delete = new ToolStripMenuItem("Delete") { ShortcutKeyDisplayString = "Del" };
        menu.Items.AddRange([add, rename, duplicate, delete]);
        library.Disposed += (_, _) => menu.Dispose();

        TreeNode? menuNode = null;
        add.Click += (_, _) =>
        {
            if (menuNode?.TreeView == library && GetAddableKind(menuNode) is { } kind)
                AddLibraryItem(kind);
        };
        rename.Click += (_, _) =>
        {
            if (menuNode is { } node)
                library.BeginInvoke(() => BeginLibraryRename(node, library.SelectedNode));
        };
        duplicate.Click += (_, _) => DuplicateLibraryItem(menuNode);
        delete.Click += (_, _) => DeleteLibraryItem(menuNode);
        library.NodeMouseClick += (_, e) =>
        {
            if (e.Node is not { } node) return;
            if (e.Button == MouseButtons.Right)
                ShowMenu(node, e.Location);
            else if (e.Button == MouseButtons.Left && node == library.SelectedNode)
                ActivateSelectedLibraryItem(node);
        };
        library.KeyDown += (_, e) =>
        {
            if (busy || libraryRename is not null || library.SelectedNode is not { } node) return;
            if (e.KeyData is Keys.Apps or (Keys.Shift | Keys.F10))
            {
                if (!ShowMenu(node, new Point(node.Bounds.Left, node.Bounds.Bottom))) return;
            }
            else if (!IsManageable(node))
                return;
            else if (e.KeyData == Keys.F2)
                BeginLibraryRename(node, node);
            else if (e.KeyData == Keys.Delete)
                DeleteLibraryItem(node);
            else if (e.KeyData != Keys.Enter || !ActivateSelectedLibraryItem(node))
                return;
            e.SuppressKeyPress = true;
        };

        library.LabelEdit = true;
        library.BeforeLabelEdit += (_, e) => e.CancelEdit = busy || libraryRename?.Node != e.Node;
        library.AfterLabelEdit += (_, e) => FinishLibraryRename(e);

        bool ShowMenu(TreeNode node, Point location)
        {
            if (busy) return false;
            var kind = GetAddableKind(node);
            bool manage = IsManageable(node);
            if (kind is null && !manage) return false;

            add.Available = kind is not null;
            add.Text = $"Add {kind}";
            rename.Available = duplicate.Available = delete.Available = manage;
            menuNode = node;
            menu.Show(library, location);
            return true;
        }
    }

    private static string? GetAddableKind(TreeNode? node) =>
        node is { Parent: null, Tag: string kind } && kind is "Look" or "Scene" or "Effect" ? kind : null;

    private void AddLibraryItem(string kind) => Edit(() =>
    {
        switch (kind)
        {
            case "Look": liveCollectionId = collectionId = model.AddCollection(); break;
            case "Scene": sceneId = model.AddScene(); break;
            case "Effect":
                RefreshTree(new("Effect", model.AddEffect()));
                SelectLibrary();
                break;
        }
    });

    private static bool IsManageable(TreeNode? node) => node?.Tag is Item { Kind: "Look" or "Scene" or "Effect" };

    private bool ActivateSelectedLibraryItem(TreeNode node)
    {
        if (busy || node.Tag is not Item item) return false;
        if (item.Kind == "Effect")
        {
            if (inspector.SelectedObject is not EffectInspector) InspectEffect(item.Id);
            return true;
        }
        if (item.Kind == "Look" && liveMode.Checked && liveCollectionId != item.Id)
        {
            SelectLibrary();
            return true;
        }
        return false;
    }

    private void BeginLibraryRename(TreeNode node, TreeNode? previousSelection)
    {
        if (busy || libraryRename is not null || node.TreeView != library || !IsManageable(node)) return;
        libraryRename = (node, previousSelection);
        bool wasUpdating = updating;
        updating = true;
        try
        {
            library.Focus();
            node.BeginEdit();
        }
        finally
        {
            updating = wasUpdating;
            if (!node.IsEditing) libraryRename = null;
        }
    }

    private void FinishLibraryRename(NodeLabelEditEventArgs e)
    {
        e.CancelEdit = true;
        if (libraryRename is not { } edit || e.Node != edit.Node) return;
        libraryRename = null;

        string? name = e.Label?.Trim();
        bool retry = !busy && name is { Length: 0 };
        bool renamed = false;
        if (retry)
            status.Text = "Library items need a name.";
        else if (!busy && name is not null && e.Label != edit.Node.Text && name != edit.Node.Text && edit.Node.Tag is Item item)
        {
            try
            {
                switch (item.Kind)
                {
                    case "Look": model.EditCollection(item.Id, look => look with { Name = name }); break;
                    case "Scene": model.EditScene(item.Id, scene => scene with { Name = name }); break;
                    case "Effect": model.EditEffect(item.Id, effect => effect with { Name = name }); break;
                }
                renamed = true;
                status.Text = model.IsDirty ? "Unsaved project changes" : "Project ready";
            }
            catch (ProjectValidationException ex) { status.Text = ex.Message; }
        }

        // The native editor still owns the row during AfterLabelEdit.
        library.BeginInvoke(() =>
        {
            if (edit.Node.TreeView == library && library.SelectedNode == edit.Node && libraryRename is null)
            {
                if (retry && !busy && library.ContainsFocus)
                {
                    BeginLibraryRename(edit.Node, edit.PreviousSelection);
                    return;
                }
                if (edit.PreviousSelection != edit.Node)
                {
                    bool wasUpdating = updating;
                    updating = true;
                    try { library.SelectedNode = edit.PreviousSelection?.TreeView == library ? edit.PreviousSelection : null; }
                    finally { updating = wasUpdating; }
                }
            }
            if (renamed) RefreshStudio();
        });
    }

    private void DuplicateLibraryItem(TreeNode? node)
    {
        if (node?.TreeView != library || !IsManageable(node) || node.Tag is not Item item) return;
        Edit(() =>
        {
            var id = item.Kind switch
            {
                "Look" => model.DuplicateCollection(item.Id),
                "Scene" => model.DuplicateScene(item.Id),
                _ => model.DuplicateEffect(item.Id)
            };
            RefreshTree(item with { Id = id });
            SelectLibrary(activateLiveLook: !liveMode.Checked);
        });
    }

    private void DeleteLibraryItem(TreeNode? node)
    {
        if (busy || node?.TreeView != library || !IsManageable(node) || node.Tag is not Item item) return;
        if (item.Kind == "Effect" && model.IsEffectInUse(item.Id))
        {
            status.Text = "This effect is in use. Reassign or remove its layers first.";
            return;
        }

        string message = $"Delete {item.Kind.ToLowerInvariant()} ‘{node.Text}’?";
        if (item.Kind == "Scene")
        {
            int lookCount = model.Project.Collections.Count(look => look.SceneIds.Contains(item.Id));
            if (lookCount > 0)
                message += lookCount == 1 ? "\n\nThis will remove its link from 1 look." : $"\n\nThis will remove its links from {lookCount} looks.";
        }
        if (MessageBox.Show(library.FindForm() ?? this, message, "Delete Library item", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

        Edit(() =>
        {
            switch (item.Kind)
            {
                case "Look": model.RemoveCollection(item.Id); break;
                case "Scene": model.RemoveScene(item.Id); break;
                case "Effect": model.RemoveEffect(item.Id); break;
            }
        });
    }
}
