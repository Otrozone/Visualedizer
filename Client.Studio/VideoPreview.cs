using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Visualedizer.Core;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

internal sealed class VideoPreview : UserControl
{
    private const string Page = "https://studio-preview.example/player.html";
    private readonly WebView2 player = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = SystemColors.Window };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Starting video preview…" };
    public event Action<string, double, double>? TransportChanged;
    public event Action<ReactiveInput>? InputChanged;

    public VideoPreview()
    {
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        Controls.Add(status);
        Controls.Add(player);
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
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.SetVirtualHostNameToFolderMapping("studio-preview.example", Path.Combine(AppContext.BaseDirectory, "Media"), CoreWebView2HostResourceAccessKind.Deny);
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source != Page) return;
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var data = message.RootElement;
                if (data.TryGetProperty("audio", out var audio) && audio.GetArrayLength() == 4 &&
                    data.TryGetProperty("row", out var rawRow) && rawRow.GetArrayLength() <= 96 * 3 && rawRow.GetArrayLength() % 3 == 0)
                {
                    var row = new RgbColor[rawRow.GetArrayLength() / 3];
                    for (int i = 0; i < row.Length; i++)
                        row[i] = new(rawRow[i * 3].GetByte(), rawRow[i * 3 + 1].GetByte(), rawRow[i * 3 + 2].GetByte());
                    InputChanged?.Invoke(new(new AudioLevels(audio[0].GetDouble(), audio[1].GetDouble(), audio[2].GetDouble(), audio[3].GetDouble()), row));
                }
                TransportChanged?.Invoke(data.GetProperty("kind").GetString() ?? "", data.GetProperty("position").GetDouble(), data.GetProperty("duration").GetDouble());
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) player.BringToFront();
                else status.Text = "The video preview page failed to load.";
            };
            core.Navigate(Page);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsDisposed) status.Text = $"Video preview unavailable. Check the WebView2 Runtime.\n{ex.Message}";
        }
    }
    public void Send(string kind, double position = 0) =>
        player.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind, position }));
}
