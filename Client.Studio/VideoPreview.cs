using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Visualedizer.Core;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

internal sealed class VideoPreview : UserControl
{
    private const string Origin = "https://studio-preview.example";
    private const string Page = Origin + "/player.html";
    private readonly PlayerAnalysisPanel analysis = new() { Dock = DockStyle.Top };
    private readonly WebView2 player = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = SystemColors.Window };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Starting video preview…" };
    private string? mediaPath;
    private int mediaRequest;
    private bool pageReady;
    private bool playOnLoad;
    private string? previewError;
    public event Action<string, double, double, double, string?>? TransportChanged;
    public event Action<ReactiveInput>? InputChanged;
    public event Action? OpenRequested;
    public event Action<AudioAnalysis?>? AnalysisChanged;

    public VideoPreview()
    {
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        var playback = new Panel { Dock = DockStyle.Fill };
        playback.Controls.Add(status);
        playback.Controls.Add(player);
        Controls.Add(playback);
        Controls.Add(analysis);
        analysis.AnalysisChanged += result => AnalysisChanged?.Invoke(result);
        status.BringToFront();
    }

    public void ApplyTheme()
    {
        try
        {
            player.DefaultBackgroundColor = Color.FromArgb(SystemColors.Window.ToArgb());
            if (player.CoreWebView2 is { } core)
            {
                core.Profile.PreferredColorScheme = Application.IsDarkModeEnabled
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        Invalidate(true);
    }

    public async Task InitializeAsync()
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Visualedizer", "StudioPreview");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            if (IsDisposed) return;
            await player.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;
            var core = player.CoreWebView2;
            ApplyTheme();
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = e.Uri != Page;
                if (!e.Cancel) pageReady = false;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    ShowPreviewError("The video preview process stopped.");
            };
            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind != CoreWebView2PermissionKind.Autoplay ||
                    (e.Uri != Origin && e.Uri != Origin + "/" && e.Uri != Page)) return;
                e.SavesInProfile = false;
                e.State = CoreWebView2PermissionState.Allow;
            };
            core.SetVirtualHostNameToFolderMapping("studio-preview.example", Path.Combine(AppContext.BaseDirectory, "Media"), CoreWebView2HostResourceAccessKind.Deny);
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source != Page) return;
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var data = message.RootElement;
                var kind = data.GetProperty("kind").GetString() ?? "";
                switch (kind)
                {
                    case "ready":
                        pageReady = true;
                        PublishMedia();
                        return;
                    case "open":
                        OpenRequested?.Invoke();
                        return;
                }
                if (data.GetProperty("request").GetInt32() != mediaRequest) return;
                if (data.TryGetProperty("audio", out var audio) && audio.GetArrayLength() == 4 &&
                    data.TryGetProperty("row", out var rawRow) && rawRow.GetArrayLength() <= 96 * 3 && rawRow.GetArrayLength() % 3 == 0)
                {
                    var row = new RgbColor[rawRow.GetArrayLength() / 3];
                    for (int i = 0; i < row.Length; i++)
                        row[i] = new(rawRow[i * 3].GetByte(), rawRow[i * 3 + 1].GetByte(), rawRow[i * 3 + 2].GetByte());
                    InputChanged?.Invoke(new(new AudioLevels(audio[0].GetDouble(), audio[1].GetDouble(), audio[2].GetDouble(), audio[3].GetDouble()), row));
                }
                TransportChanged?.Invoke(kind, data.GetProperty("position").GetDouble(), data.GetProperty("duration").GetDouble(),
                    data.GetProperty("playbackRate").GetDouble(),
                    data.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess)
                {
                    previewError = null;
                    player.BringToFront();
                }
                else ShowPreviewError("The video preview page failed to load.");
            };
            core.Navigate(Page);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsDisposed) ShowPreviewError($"Video preview unavailable. Check the WebView2 Runtime.\n{ex.Message}");
        }
    }
    public static string[] PickMedia(IWin32Window owner, string? path, bool multiple)
    {
        using var picker = new OpenFileDialog
        {
            Title = multiple ? "Add media files" : "Relink media",
            Filter = "Audio and video|*.mp4;*.m4v;*.webm;*.mov;*.mkv;*.avi;*.mp3;*.m4a;*.aac;*.wav;*.flac;*.ogg;*.oga;*.opus;*.wma;*.wmv|All files|*.*",
            InitialDirectory = Path.GetDirectoryName(path) ?? "",
            FileName = multiple ? "" : Path.GetFileName(path) ?? "",
            Multiselect = multiple
        };
        return picker.ShowDialog(owner) == DialogResult.OK ? picker.FileNames : [];
    }

    public void SetMedia(string? path, bool play = false)
    {
        _ = analysis.SetMediaAsync(path);
        mediaPath = path;
        playOnLoad = play;
        mediaRequest++;
        if (path is not null && previewError is not null)
        {
            playOnLoad = false;
            TransportChanged?.Invoke("error", 0, 0, 0, previewError);
            return;
        }
        PublishMedia();
    }

    private void ShowPreviewError(string detail)
    {
        pageReady = false;
        playOnLoad = false;
        previewError = detail;
        status.Text = detail;
        status.BringToFront();
        if (mediaPath is not null) TransportChanged?.Invoke("error", 0, 0, 0, detail);
    }

    private void PublishMedia()
    {
        if (!pageReady || player.CoreWebView2 is not { Source: Page } core) return;
        var name = Path.GetFileName(mediaPath);
        string? error = null;
        if (mediaPath is not null)
        {
            if (!File.Exists(mediaPath))
                error = "Media file not found.";
            else
            {
                try
                {
                    var file = core.Environment.CreateWebFileSystemFileHandle(mediaPath, CoreWebView2FileSystemHandlePermission.ReadOnly);
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "media", request = mediaRequest, name, play = playOnLoad }), [file]);
                    playOnLoad = false;
                    return;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or NotImplementedException or ArgumentException)
                {
                    error = "Unable to open the media file.";
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
        }
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "media", request = mediaRequest, name, error }));
    }

    public void Send(string kind, double position = 0)
    {
        if (pageReady && player.CoreWebView2 is { Source: Page } core)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind, request = mediaRequest, position }));
        else if (kind == "toggle")
            playOnLoad = !playOnLoad;
        else if (kind == "pause")
            playOnLoad = false;
    }
}
