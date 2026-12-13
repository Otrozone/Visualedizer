using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.Wave;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

[SupportedOSPlatform("windows")]
internal static class WindowsMediaAudio
{
    public static MediaAudioTrack Probe(string path)
    {
        using var source = Open(path);
        double duration = source.TotalTime.TotalSeconds;
        return new(0, "First audio track (Windows decoder)", true, duration > 0 ? duration : null)
        {
            UsesWindowsDecoder = true
        };
    }

    public static async Task<AudioAnalysis> AnalyzeAsync(string path, double? duration, int sampleRate, IProgress<int>? progress,
        CancellationToken token)
    {
        using var source = Open(path);
        using var pcm = new MediaFoundationResampler(source, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1));
        return await MediaAudioAnalysis.ScanAsync((buffer, cancellation) =>
        {
            int count = 0;
            while (count < buffer.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                int read = pcm.Read(buffer, count, buffer.Length - count);
                if (read == 0) break;
                count += read;
            }
            return ValueTask.FromResult(count);
        }, sampleRate, duration, progress, token).ConfigureAwait(false);
    }

    private static MediaFoundationReader Open(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("Media file not found. Relink it and try again.");
        try { return new MediaFoundationReader(path); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException)
        {
            throw new InvalidDataException("Windows could not open an audio track. Try FFmpeg for this file.", ex);
        }
    }
}
