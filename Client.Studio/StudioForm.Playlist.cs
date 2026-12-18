using Visualedizer.Core;

namespace Visualedizer.WinForms;

public sealed partial class StudioForm
{
    private readonly Panel playlistPane = new() { Name = StudioDocking.PlaylistId, Dock = DockStyle.Fill };
    private readonly ListView playlistRows = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, AccessibleName = "Playlist"
    };
    private readonly ToolStripButton removeTrack = new("Remove");
    private readonly ToolStripButton moveTrackUp = new("Move Up");
    private readonly ToolStripButton moveTrackDown = new("Move Down");
    private readonly Dictionary<string, double> mediaDurations = new(StringComparer.OrdinalIgnoreCase);
    private Guid? selectedTrackId, editorTrackId, loadedTrackId, loadedSourceId;
    private int loadedTrackIndex;
    private bool refreshingPlaylist;
    private string? playerMediaError;

    private IReadOnlyList<Cue> TimelineCues => loadedTrackId is Guid id
        ? model.Project.Playlist.FirstOrDefault(entry => entry.Id == id)?.Cues ?? []
        : model.Project.DemoCues;

    private IReadOnlyList<TimelineRow> TimelineRows => loadedTrackId is Guid id
        ? model.Project.Playlist.FirstOrDefault(entry => entry.Id == id)?.Rows ?? []
        : model.Project.DemoRows;

    private void WirePlaylist()
    {
        var commands = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden };
        var add = new ToolStripButton("Add Files");
        commands.Items.AddRange([add, removeTrack, moveTrackUp, moveTrackDown]);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Relink…", null, (_, _) =>
        {
            if (model.Project.Playlist.FirstOrDefault(entry => entry.Id == selectedTrackId) is { } entry)
                RelinkMedia(entry.MediaId);
        });
        menu.Opening += (_, e) => e.Cancel = busy || selectedTrackId is null;
        playlistRows.ContextMenuStrip = menu;
        playlistRows.Disposed += (_, _) => menu.Dispose();
        playlistRows.Columns.Add("Loaded", 60);
        playlistRows.Columns.Add("File", 205);
        playlistPane.Controls.AddRange([playlistRows, commands]);
        add.Click += (_, _) => ImportMedia(addToPlaylist: true);
        removeTrack.Click += (_, _) => RemoveSelectedTrack();
        moveTrackUp.Click += (_, _) => MoveSelectedTrack(-1);
        moveTrackDown.Click += (_, _) => MoveSelectedTrack(1);
        playlistRows.SelectedIndexChanged += (_, _) => SelectPlaylistRow();
        playlistRows.Click += (_, _) => SelectPlaylistRow();
        playlistRows.ItemActivate += (_, _) =>
        {
            if (!busy && selectedTrackId is Guid id) OpenPlaylistTrack(id);
        };
        playlistRows.KeyDown += (_, e) =>
        {
            if (e.KeyData != Keys.Delete) return;
            RemoveSelectedTrack();
            e.SuppressKeyPress = true;
        };
    }

    private void SelectPlaylistRow()
    {
        if (refreshingPlaylist || busy) return;
        selectedTrackId = playlistRows.SelectedItems.Count == 0 ? null : (Guid)playlistRows.SelectedItems[0].Tag!;
        editorTrackId = selectedTrackId;
        if (editorTrackId is not null)
        {
            editorCueId = null;
            editorSceneSelection = null;
            timeline.ClearCueSelection();
        }
        UpdatePlaylistCommands();
        RefreshEditor();
    }

    private void RefreshPlaylist()
    {
        var project = model.Project;
        var sources = project.MediaSources.ToDictionary(source => source.Id);
        if (!project.Playlist.Any(entry => entry.Id == selectedTrackId)) selectedTrackId = null;
        if (!project.Playlist.Any(entry => entry.Id == editorTrackId)) editorTrackId = null;
        refreshingPlaylist = true;
        playlistRows.BeginUpdate();
        try
        {
            playlistRows.Items.Clear();
            foreach (var entry in project.Playlist)
            {
                var name = Path.GetFileName(sources[entry.MediaId].Path);
                var row = new ListViewItem([entry.Id == loadedTrackId ? "Loaded" : "", name]) { Tag = entry.Id };
                playlistRows.Items.Add(row);
                if (entry.Id == selectedTrackId)
                {
                    row.Selected = true;
                    row.Focused = true;
                    row.EnsureVisible();
                }
            }
        }
        finally
        {
            playlistRows.EndUpdate();
            refreshingPlaylist = false;
        }
        UpdatePlaylistCommands();
    }

    private void UpdatePlaylistCommands()
    {
        var index = model.Project.Playlist.FindIndex(entry => entry.Id == selectedTrackId);
        removeTrack.Enabled = index >= 0;
        moveTrackUp.Enabled = index > 0;
        moveTrackDown.Enabled = index >= 0 && index < model.Project.Playlist.Count - 1;
    }

    private void ImportMedia(bool addToPlaylist, bool open = false)
    {
        if (busy) return;
        var owner = (open ? video.FindForm() : ActiveForm) ?? this;
        var files = VideoPreview.PickMedia(owner, playerMediaPath, multiple: true);
        if (files.Length == 0) return;
        Guid? first = null;
        Edit(() =>
        {
            first = model.ImportMedia(files, addToPlaylist);
            if (first is Guid id)
            {
                selectedTrackId = editorTrackId = id;
                editorCueId = null;
                editorSceneSelection = null;
                timeline.ClearCueSelection();
                if (open) LoadTrack(id);
            }
        });
        if (first is not null)
        {
            if (open) ShowPlayerPreview();
            else docking?.ShowPane(StudioDocking.PlaylistId);
        }
    }

    private void AddMediaToPlaylist(Guid id)
    {
        Edit(() =>
        {
            selectedTrackId = editorTrackId = model.AppendMedia(id);
            editorCueId = null;
            editorSceneSelection = null;
            timeline.ClearCueSelection();
        });
        docking?.ShowPane(StudioDocking.PlaylistId);
    }

    private void RelinkMedia(Guid id)
    {
        if (busy || model.Project.MediaSources.FirstOrDefault(source => source.Id == id) is not { } media) return;
        var files = VideoPreview.PickMedia(ActiveForm ?? this, media.Path, multiple: false);
        if (files.Length == 0) return;
        Edit(() =>
        {
            model.RelinkMedia(id, files[0]);
            if (loadedSourceId == id)
            {
                mediaDurations.Remove(files[0]);
                LoadTrack(loadedTrackId);
            }
        });
    }

    private void RemoveSelectedTrack()
    {
        if (busy || model.Project.Playlist.FirstOrDefault(entry => entry.Id == selectedTrackId) is not { } entry) return;
        if ((entry.Cues.Count > 0 || entry.Rows.Count > 0) && MessageBox.Show(playlistPane.FindForm() ?? this,
            $"Remove this track, its {entry.Rows.Count} strip rows and {entry.Cues.Count} cues?", "Remove playlist track",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        Edit(() =>
        {
            var index = model.Project.Playlist.FindIndex(item => item.Id == entry.Id);
            model.RemovePlaylistEntry(entry.Id);
            var playlist = model.Project.Playlist;
            selectedTrackId = editorTrackId = playlist.Count == 0 ? null : playlist[Math.Min(index, playlist.Count - 1)].Id;
        });
    }

    private void MoveSelectedTrack(int offset)
    {
        if (selectedTrackId is Guid id) Edit(() => model.MovePlaylistEntry(id, offset));
    }

    private void OpenPlaylistTrack(Guid id)
    {
        ShowPlayerPreview();
        LoadTrack(id);
        RefreshPlaylist();
        RefreshEditor();
        UpdateMarkers();
    }

    private void ShowPlayerPreview()
    {
        SetLiveMode(false);
        docking?.ShowPane("videoPane");
    }

    private void SyncPlayerMedia()
    {
        var playlist = model.Project.Playlist;
        var index = playlist.FindIndex(entry => entry.Id == loadedTrackId);
        if (index < 0)
        {
            if (playlist.Count > 0) LoadTrack(playlist[Math.Min(loadedTrackIndex, playlist.Count - 1)].Id);
            else if (loadedTrackId is not null) LoadTrack(null);
            return;
        }

        loadedTrackIndex = index;
        var entry = playlist[index];
        var source = model.Project.MediaSources.Single(item => item.Id == entry.MediaId);
        if (loadedSourceId != source.Id || playerMediaPath != source.Path) LoadTrack(entry.Id);
    }

    private void LoadTrack(Guid? id, bool play = false)
    {
        var project = model.Project;
        var index = project.Playlist.FindIndex(entry => entry.Id == id);
        var entry = index < 0 ? null : project.Playlist[index];
        var source = entry is null ? null : project.MediaSources.Single(item => item.Id == entry.MediaId);
        loadedTrackIndex = Math.Max(index, 0);
        loadedTrackId = entry?.Id;
        loadedSourceId = source?.Id;
        playerMediaPath = source?.Path;
        playerMediaError = null;
        editorCueId = null;
        timeline.ClearCueSelection();
        timeline.SelectedRowId = null;
        SetDropPreview(null);
        timeline.ResetLaneScroll();
        ResetPlayerTransport();
        video.SetMedia(playerMediaPath, play);
    }

    private void AdvancePlaylist()
    {
        if (liveMode.Checked) return;
        var playlist = model.Project.Playlist;
        var index = playlist.FindIndex(entry => entry.Id == loadedTrackId);
        if (index < 0 || index + 1 >= playlist.Count)
        {
            status.Text = "End of playlist";
            return;
        }
        LoadTrack(playlist[index + 1].Id, play: true);
        RefreshPlaylist();
        RefreshEditor();
        UpdateMarkers();
    }

    private MediaProperties DescribeMedia(MediaSource source, int cueCount) =>
        new(Path.GetFileName(source.Path), source.Path,
            source.Id == loadedSourceId && playerMediaError is not null
                ? playerMediaError : File.Exists(source.Path) ? "Available" : "File not found",
            cueCount, mediaDurations.TryGetValue(source.Path, out var seconds) ? seconds : null);

    private MediaProperties DescribeTrack(PlaylistEntry entry) =>
        DescribeMedia(model.Project.MediaSources.Single(source => source.Id == entry.MediaId), entry.Cues.Count);
}
