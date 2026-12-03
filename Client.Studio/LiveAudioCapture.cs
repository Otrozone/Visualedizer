using System.Buffers.Binary;
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using Visualedizer.Engine;

namespace Visualedizer.WinForms;

internal sealed class LiveAudioCapture : IDisposable
{
    internal sealed record Endpoint(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private const int FftPower = 12;
    private const int WindowSize = 1 << FftPower;
    private readonly MMDevice? endpoint;
    private readonly IWaveIn capture;
    private readonly Complex[] spectrum = new Complex[WindowSize];
    private readonly double[] window = Enumerable.Range(0, WindowSize)
        .Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (WindowSize - 1))).ToArray();
    private readonly WaveFormat format;
    private int count;
    private double squares;
    private volatile Reading? latest;
    private volatile string? error;
    private sealed record Reading(AudioLevels Levels, long Stamp);

    public static Endpoint[] GetEndpoints()
    {
        using var devices = new MMDeviceEnumerator();
        return devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(device =>
        {
            using (device) return new Endpoint(device.ID, device.FriendlyName);
        }).ToArray();
    }

    public LiveAudioCapture(string? endpointId, bool ignoreSystemVolume)
    {
        if (ignoreSystemVolume) capture = new ProcessLoopbackCapture();
        else
        {
            using var devices = new MMDeviceEnumerator();
            endpoint = endpointId is null
                ? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : devices.GetDevice(endpointId);
            try { capture = new WasapiLoopbackCapture(endpoint); }
            catch { endpoint.Dispose(); throw; }
        }
        try
        {
            format = capture.WaveFormat;
            bool supported = format.Encoding switch
            {
                WaveFormatEncoding.IeeeFloat => format.BitsPerSample == 32,
                WaveFormatEncoding.Pcm => format.BitsPerSample is 16 or 24 or 32,
                _ => false
            };
            if (!supported) throw new NotSupportedException($"Unsupported audio mix format: {format}");
            capture.DataAvailable += OnAudio;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();
        }
        catch { Dispose(); throw; }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e) =>
        error = e.Exception is { } exception ? $"Audio unavailable: {exception.Message}" : "Audio capture stopped.";

    public string? Error => error;
    public AudioLevels Levels
    {
        get
        {
            var reading = latest;
            return error is null && reading is not null && Stopwatch.GetElapsedTime(reading.Stamp) < TimeSpan.FromMilliseconds(300)
                ? reading.Levels : default;
        }
    }

    private void OnAudio(object? sender, WaveInEventArgs e)
    {
        int bytesPerSample = format.BitsPerSample / 8;
        var data = e.Buffer.AsSpan(0, e.BytesRecorded);
        for (int offset = 0; offset + format.BlockAlign <= data.Length; offset += format.BlockAlign)
        {
            double mono = 0;
            double power = 0;
            for (int channel = 0; channel < format.Channels; channel++)
            {
                var sampleBytes = data.Slice(offset + channel * bytesPerSample, bytesPerSample);
                double sample = ReadSample(sampleBytes);
                if (!double.IsFinite(sample)) continue;
                mono += sample;
                power += sample * sample;
            }
            spectrum[count].X = (float)(mono / format.Channels * window[count]);
            spectrum[count].Y = 0;
            squares += power / format.Channels;
            if (++count < WindowSize) continue;
            FastFourierTransform.FFT(true, FftPower, spectrum);
            latest = new(new AudioLevels(
                Math.Sqrt(squares / WindowSize),
                Band(40, 250), Band(250, 2500), Band(2500, 12000)), Stopwatch.GetTimestamp());
            count = 0;
            squares = 0;
        }
    }

    private double ReadSample(ReadOnlySpan<byte> sample)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
            return BinaryPrimitives.ReadSingleLittleEndian(sample);
        return sample.Length switch
        {
            2 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768d,
            3 => (sample[0] | (sample[1] << 8) | ((sbyte)sample[2] << 16)) / 8388608d,
            _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648d
        };
    }

    private double Band(int fromHz, int toHz)
    {
        var binHz = format.SampleRate / (double)WindowSize;
        double power = 0;
        for (int i = Math.Max(1, (int)Math.Ceiling(fromHz / binHz)); i < Math.Min(WindowSize / 2, (int)Math.Ceiling(toHz / binHz)); i++)
            power += spectrum[i].X * spectrum[i].X + spectrum[i].Y * spectrum[i].Y;
        return Math.Clamp(Math.Sqrt(power * 2 / 0.375), 0, 1);
    }

    public void Dispose()
    {
        capture.DataAvailable -= OnAudio;
        capture.RecordingStopped -= OnRecordingStopped;
        try { capture.Dispose(); }
        finally { endpoint?.Dispose(); }
    }
}
