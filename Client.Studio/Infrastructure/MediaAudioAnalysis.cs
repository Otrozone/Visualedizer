using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

public sealed record MediaAudioTrack(int StreamIndex, string Name, bool IsDefault, double? DurationSeconds)
{
    internal bool UsesWindowsDecoder { get; init; }

    public override string ToString() => Name;
}

public static class MediaAudioAnalysis
{
    private const int SampleRate = 22_050;

    public static async Task<IReadOnlyList<MediaAudioTrack>> ProbeAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows() && (FindTool("ffprobe.exe") is null || FindTool("ffmpeg.exe") is null))
            return [WindowsMediaAudio.Probe(path)];

        var json = await RunAsync("ffprobe",
            ["-v", "error", "-protocol_whitelist", "file,pipe", "-select_streams", "a",
                "-show_entries", "stream=index,codec_name,duration:stream_disposition=default:stream_tags=language,title:format=duration",
                "-of", "json", "-i", path],
            (output, ct) => output.ReadToEndAsync(ct), token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var streams)) return [];
        var fileDuration = root.TryGetProperty("format", out var format) ? ReadDuration(format) : null;
        var tracks = new List<MediaAudioTrack>();
        foreach (var stream in streams.EnumerateArray())
        {
            var tags = stream.TryGetProperty("tags", out var metadata) ? metadata : default;
            string?[] details = [ReadTag(tags, "language"), ReadTag(tags, "title"), ReadText(stream, "codec_name")];
            var description = string.Join(" · ", details.Where(detail => !string.IsNullOrWhiteSpace(detail)));
            bool isDefault = stream.TryGetProperty("disposition", out var disposition) &&
                disposition.TryGetProperty("default", out var flag) && flag.GetInt32() == 1;
            var name = $"Track {tracks.Count + 1}";
            if (description.Length > 0) name += $" · {description}";
            tracks.Add(new(stream.GetProperty("index").GetInt32(), name, isDefault, ReadDuration(stream) ?? fileDuration));
        }
        return tracks;
    }

    public static Task<AudioAnalysis> AnalyzeAsync(string path, MediaAudioTrack track, IProgress<int>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (track.UsesWindowsDecoder && OperatingSystem.IsWindows())
            return WindowsMediaAudio.AnalyzeAsync(path, track.DurationSeconds, SampleRate, progress, token);

        return RunAsync("ffmpeg",
            ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file,pipe",
                "-copyts", "-start_at_zero", "-threads", "1", "-i", path,
                "-map", FormattableString.Invariant($"0:{track.StreamIndex}"),
                "-af", FormattableString.Invariant($"aresample={SampleRate}:async=1:first_pts=0"),
                "-ac", "1", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"],
            (output, ct) => ScanAsync((buffer, cancellation) => output.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellation),
                SampleRate, track.DurationSeconds, progress, ct), token);
    }

    internal static async Task<AudioAnalysis> ScanAsync(
        Func<byte[], CancellationToken, ValueTask<int>> readPcmBlock, int sampleRate, double? duration, IProgress<int>? progress,
        CancellationToken token)
    {
        var featureScan = new AudioFeatureScan(sampleRate);
        var block = new double[AudioFeatureScan.HopSize];
        var buffer = new byte[block.Length * sizeof(float)];
        long samples = 0;
        double sumSquares = 0;
        double peak = 0;
        int lastPercent = 0;
        while (true)
        {
            int read = await readPcmBlock(buffer, token).ConfigureAwait(false);
            if (read % sizeof(float) != 0) throw new InvalidDataException("The audio decoder returned incomplete samples.");
            int count = read / sizeof(float);
            for (int i = 0; i < count; i++)
            {
                double value = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(i * sizeof(float)));
                if (!double.IsFinite(value)) value = 0;
                block[i] = value;
                sumSquares += value * value;
                peak = Math.Max(peak, Math.Abs(value));
            }
            if (count > 0) featureScan.Add(block.AsSpan(0, count), samples / (double)sampleRate);
            samples += count;
            if (duration is > 0)
            {
                int percent = (int)Math.Min(99, 100 * (samples / (double)sampleRate / duration.Value));
                if (percent > lastPercent)
                {
                    progress?.Report(percent);
                    lastPercent = percent;
                }
            }
            if (read < buffer.Length) break;
        }
        if (samples == 0) throw new InvalidDataException("The selected audio track contains no samples.");
        token.ThrowIfCancellationRequested();
        return featureScan.Finish(samples / (double)sampleRate, Math.Sqrt(sumSquares / samples), peak);
    }

    private static string? ReadTag(JsonElement tags, string name)
    {
        if (tags.ValueKind != JsonValueKind.Object) return null;
        foreach (var tag in tags.EnumerateObject())
            if (string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase)) return tag.Value.GetString();
        return null;
    }

    private static string? ReadText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static double? ReadDuration(JsonElement element) =>
        double.TryParse(ReadText(element, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
        && double.IsFinite(seconds) && seconds > 0 ? seconds : null;

    private static async Task<T> RunAsync<T>(string tool, string[] arguments,
        Func<StreamReader, CancellationToken, Task<T>> readOutput, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executable = $"{tool}.exe";
        var toolPath = FindTool(executable);
        if (toolPath is null)
            throw new InvalidOperationException($"{executable} was not found. Put FFmpeg and ffprobe beside Studio or on PATH.");

        var startInfo = new ProcessStartInfo(toolPath)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try { process.Start(); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            throw new InvalidOperationException($"{executable} could not be opened.", ex);
        }

        using var stop = token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });
        var error = process.StandardError.ReadToEndAsync(token);
        var output = readOutput(process.StandardOutput, token);
        var exited = process.WaitForExitAsync();
        await Task.WhenAll(error, exited).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            // Observe any read failure before reporting the decoder's diagnostic.
            try { await output.ConfigureAwait(false); }
            catch (InvalidDataException) { }
            var detail = (await error.ConfigureAwait(false)).Trim();
            if (detail.Length > 350) detail = detail[..350] + "…";
            throw new InvalidDataException(string.IsNullOrWhiteSpace(detail)
                ? $"{tool} exited with code {process.ExitCode}." : $"{tool}: {detail}");
        }
        return await output.ConfigureAwait(false);
    }

    private static string? FindTool(string executable)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, executable);
        if (File.Exists(bundled)) return bundled;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory, executable);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
