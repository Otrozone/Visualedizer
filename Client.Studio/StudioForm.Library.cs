using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private (TreeNode Node, TreeNode? PreviousSelection)? libraryRename;

    private void WireLibraryManagement()
    {
        addSceneItem.Click += (_, _) => AddLibraryItem("Scene");
        addEffectItem.Click += (_, _) => AddLibraryItem("Effect");

        var menu = new ContextMenuStrip();
        var add = new ToolStripMenuItem();
        var rename = new ToolStripMenuItem("Rename") { ShortcutKeyDisplayString = "F2" };
        var duplicate = new ToolStripMenuItem("Duplicate");
        var delete = new ToolStripMenuItem("Delete") { ShortcutKeyDisplayString = "Del" };
        var import = new ToolStripMenuItem("Import Media…");
        var append = new ToolStripMenuItem("Add to Playlist");
        var relink = new ToolStripMenuItem("Relink…");
        var removeMedia = new ToolStripMenuItem("Remove from Library");
        menu.Items.AddRange([add, rename, duplicate, delete, import, append, relink, removeMedia]);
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
        import.Click += (_, _) => ImportMedia(addToPlaylist: false);
        append.Click += (_, _) =>
        {
            if (menuNode?.Tag is Item { Kind: "Media" } item) AddMediaToPlaylist(item.Id);
        };
        relink.Click += (_, _) =>
        {
            if (menuNode?.Tag is Item { Kind: "Media" } item) RelinkMedia(item.Id);
        };
        removeMedia.Click += (_, _) =>
        {
            if (menuNode?.Tag is Item { Kind: "Media" } item) Edit(() => model.RemoveMedia(item.Id));
        };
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
            else if (e.KeyData == Keys.Enter)
            {
                if (!ActivateSelectedLibraryItem(node)) return;
            }
            else if (!IsManageable(node))
                return;
            else if (e.KeyData == Keys.F2)
                BeginLibraryRename(node, node);
            else if (e.KeyData == Keys.Delete)
                DeleteLibraryItem(node);
            else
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
            bool mediaGroup = node.Tag is "Media";
            var source = node.Tag as Item;
            bool media = source?.Kind == "Media";
            if (kind is null && !manage && !mediaGroup && !media) return false;

            add.Available = kind is not null;
            add.Text = kind == "Effect" ? "Add Effect…" : $"Add {kind}";
            rename.Available = duplicate.Available = delete.Available = manage;
            import.Available = mediaGroup;
            append.Available = relink.Available = removeMedia.Available = media;
            removeMedia.Enabled = media && !model.Project.Playlist.Any(entry => entry.MediaId == source!.Id);
            menuNode = node;
            menu.Show(library, location);
            return true;
        }
    }

    private static string? GetAddableKind(TreeNode? node) =>
        node is { Parent: null, Tag: string kind } && kind is "Scene" or "Effect" ? kind : null;

    private void AddLibraryItem(string kind)
    {
        if (busy) return;
        var effect = kind == "Effect" ? EffectPicker.Pick(this) : null;
        if (kind == "Effect" && effect is null) return;

        Edit(() =>
        {
            var id = kind switch
            {
                "Scene" => model.AddScene(),
                "Effect" when effect is EffectKind type => model.AddEffect(type, EffectPicker.Label(type)),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            RefreshTree(new(kind, id));
            SelectLibrary();
        });
    }

    private static bool IsManageable(TreeNode? node) => node?.Tag is Item { Kind: "Scene" or "Effect" };

    private bool ActivateSelectedLibraryItem(TreeNode node)
    {
        if (busy) return false;
        bool restoredEditor = editorSceneSelection is not null || editorCueId is not null || editorTrackId is not null;
        if (restoredEditor) ActivateLibraryEditor();
        if (node.Tag is not Item item) return restoredEditor;
        if (item.Kind == "Effect") return true;
        if (item.Kind == "Scene" && liveMode.Checked && liveSceneId != item.Id)
        {
            SelectLibrary();
            return true;
        }
        return restoredEditor;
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
            var id = item.Kind == "Scene" ? model.DuplicateScene(item.Id) : model.DuplicateEffect(item.Id);
            RefreshTree(item with { Id = id });
            SelectLibrary(activateLiveScene: false);
        });
    }

    private void DeleteLibraryItem(TreeNode? node)
    {
        if (busy || node?.TreeView != library || !IsManageable(node) || node.Tag is not Item item) return;
        if (item.Kind == "Effect" && model.IsEffectInUse(item.Id))
        {
            status.Text = "This effect is in use. Reassign or remove its layers or cues first.";
            return;
        }

        string message = $"Delete {item.Kind.ToLowerInvariant()} ‘{node.Text}’?";
        if (item.Kind == "Scene" && model.Project.DemoCues.Concat(model.Project.Playlist.SelectMany(entry => entry.Cues))
            .Any(cue => cue.SceneId == item.Id))
            message += "\n\nIts timeline cues will be removed. Undo restores the scene and its cues.";
        if (MessageBox.Show(library.FindForm() ?? this, message, "Delete Library item", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

        Edit(() =>
        {
            switch (item.Kind)
            {
                case "Scene": model.RemoveScene(item.Id); break;
                case "Effect": model.RemoveEffect(item.Id); break;
            }
        });
    }
}
