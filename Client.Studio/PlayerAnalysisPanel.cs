using Visualedizer.Core;
using Visualedizer.Infrastructure;

namespace Visualedizer.WinForms;

internal sealed class PlayerAnalysisPanel : UserControl
{
    private readonly ComboBox tracks = new()
    {
        Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Analysis track", Enabled = false
    };
    private readonly Button analyze = new() { Text = "Analyze", AutoSize = true, Enabled = false };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Visible = false, AccessibleName = "Analysis progress" };
    private readonly Label result = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolTip details = new();
    private CancellationTokenSource? job;
    private string? mediaPath;
    public event Action<AudioAnalysis?>? AnalysisChanged;

    public PlayerAnalysisPanel()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 2,
            Padding = new Padding(6, 2, 6, 2)
        };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 26));
        layout.Controls.Add(new Label { Text = "Analysis track", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        layout.Controls.Add(tracks, 1, 0);
        layout.Controls.Add(analyze, 2, 0);
        layout.Controls.Add(result, 0, 1);
        layout.SetColumnSpan(result, 2);
        layout.Controls.Add(progress, 2, 1);
        Controls.Add(layout);

        analyze.Click += async (_, _) =>
        {
            if (job is { } running)
            {
                analyze.Enabled = false;
                ShowStatus("Canceling analysis…");
                running.Cancel();
            }
            else if (mediaPath is { } path)
            {
                if (tracks.SelectedItem is MediaAudioTrack track) await AnalyzeAsync(path, track);
                else await SetMediaAsync(path);
            }
        };
        tracks.SelectionChangeCommitted += (_, _) =>
        {
            AnalysisChanged?.Invoke(null);
            ShowStatus("Ready to analyze.");
        };
        Disposed += (_, _) =>
        {
            AbandonJob();
            details.Dispose();
        };
        ShowStatus("Open media to analyze its audio.");
    }

    public async Task SetMediaAsync(string? path)
    {
        AbandonJob();
        AnalysisChanged?.Invoke(null);
        mediaPath = path;
        tracks.Items.Clear();
        tracks.Enabled = analyze.Enabled = false;
        analyze.Text = "Analyze";
        progress.Visible = false;
        if (path is null)
        {
            ShowStatus("Open media to analyze its audio.");
            return;
        }

        var pending = new CancellationTokenSource();
        job = pending;
        ShowStatus("Finding audio tracks…");
        try
        {
            var available = await Task.Run(() => MediaAudioAnalysis.ProbeAsync(path, pending.Token));
            if (job != pending) return;
            foreach (var track in available) tracks.Items.Add(track);
            if (available.Count == 0)
            {
                ShowStatus("This file has no audio tracks.");
                return;
            }

            var preferred = available.FirstOrDefault(track => track.IsDefault) ?? available[0];
            tracks.SelectedItem = preferred;
            tracks.Enabled = analyze.Enabled = true;
            ShowStatus("Ready to analyze.");
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (job == pending)
            {
                ShowStatus(ex.Message);
                analyze.Text = "Retry tracks";
                analyze.Enabled = true;
            }
        }
        finally
        {
            if (job == pending) job = null;
            pending.Dispose();
        }
    }

    private async Task AnalyzeAsync(string path, MediaAudioTrack track)
    {
        var pending = new CancellationTokenSource();
        job = pending;
        tracks.Enabled = false;
        analyze.Text = "Cancel";
        progress.Value = 0;
        progress.Style = track.DurationSeconds is null ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        progress.Visible = true;
        ShowStatus(track.DurationSeconds is null ? "Analyzing audio…" : "Analyzing audio… 0%");
        var updates = new Progress<int>(percent =>
        {
            if (job != pending || pending.IsCancellationRequested) return;
            progress.Value = percent;
            ShowStatus($"Analyzing audio… {percent}%");
        });

        try
        {
            var scan = await Task.Run(() => MediaAudioAnalysis.AnalyzeAsync(path, track, updates, pending.Token));
            if (job != pending) return;
            pending.Token.ThrowIfCancellationRequested();
            AnalysisChanged?.Invoke(scan);
            var tempo = scan.BeatsPerMinute is double bpm ? $" · {bpm:F0} BPM" : "";
            ShowStatus($"Audio scan complete · {scan.DurationSeconds:F1} s{tempo} · RMS {scan.Rms:P1} · Peak {scan.Peak:P1}");
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            if (job == pending) ShowStatus("Analysis canceled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (job == pending)
                ShowStatus(pending.IsCancellationRequested ? "Analysis canceled." : $"Analysis failed. {ex.Message}");
        }
        finally
        {
            if (job == pending)
            {
                job = null;
                tracks.Enabled = analyze.Enabled = true;
                analyze.Text = "Analyze";
                progress.Visible = false;
            }
            pending.Dispose();
        }
    }

    private void AbandonJob()
    {
        var pending = job;
        job = null;
        pending?.Cancel();
    }

    private void ShowStatus(string message)
    {
        result.Text = message;
        details.SetToolTip(result, message);
    }
}
