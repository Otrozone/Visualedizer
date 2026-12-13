using System.Numerics;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

internal sealed class AudioFeatureScan
{
    private const int FftSize = 2048;
    internal const int HopSize = FftSize / 2;
    private readonly double[] history = new double[FftSize];
    private readonly Complex[] spectrum = new Complex[FftSize];
    private readonly double[] previous = new double[FftSize / 2];
    private static readonly double[] Window = Enumerable.Range(0, FftSize)
        .Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize)).ToArray();
    private static readonly Complex[] Twiddles = Enumerable.Range(0, FftSize / 2)
        .Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / FftSize)).ToArray();
    private readonly List<AudioFeatureFrame> frames = [];
    private readonly List<double> flux = [];
    private readonly List<AudioToneChange> tones = [];
    private readonly double hopSeconds;
    private readonly double binHz;
    private int candidateTone = -1, lastTone = -1, toneFrames;

    public AudioFeatureScan(int sampleRate)
    {
        hopSeconds = HopSize / (double)sampleRate;
        binHz = sampleRate / (double)FftSize;
    }

    public void Add(ReadOnlySpan<double> samples, double time)
    {
        history.AsSpan(HopSize).CopyTo(history);
        history.AsSpan(HopSize).Clear();
        samples.CopyTo(history.AsSpan(HopSize));
        double sumSquares = 0;
        foreach (var sample in samples) sumSquares += sample * sample;
        double rms = Math.Sqrt(sumSquares / samples.Length);
        for (int i = 0; i < FftSize; i++) spectrum[i] = history[i] * Window[i];
        Transform();

        double bass = 0, mid = 0, treble = 0, rise = 0, total = 0, strongest = 0;
        int dominant = 0;
        for (int i = 1; i < FftSize / 2; i++)
        {
            double amplitude = spectrum[i].Magnitude;
            double power = amplitude * amplitude;
            double hz = i * binHz;
            if (hz >= 2500) treble += power;
            else if (hz >= 250) mid += power;
            else if (hz >= 40) bass += power;
            if (hz >= 40)
            {
                rise += Math.Max(0, amplitude - previous[i]);
                total += power;
                if (power > strongest) (strongest, dominant) = (power, i);
            }
            previous[i] = amplitude;
        }

        static float Band(double power) => (float)(Math.Sqrt(power * (2 / 0.375)) / FftSize);
        frames.Add(new(time, (float)rms, Band(bass), Band(mid), Band(treble)));
        flux.Add(rise / FftSize);
        ObserveTone(dominant, strongest, total, rms, time);
    }

    private void ObserveTone(int dominant, double strongest, double total, double rms, double time)
    {
        int pitch = -1;
        double hz = dominant * binHz;
        if (rms > 0.015 && strongest > total * 0.45 && hz is >= 75 and <= 2000)
        {
            double left = spectrum[dominant - 1].Magnitude;
            double peak = spectrum[dominant].Magnitude;
            double right = spectrum[dominant + 1].Magnitude;
            double curvature = left - 2 * peak + right;
            double offset = curvature == 0 ? 0 : 0.5 * (left - right) / curvature;
            pitch = (int)Math.Round(69 + 12 * Math.Log2((dominant + offset) * binHz / 440)) % 12;
        }

        if (pitch != candidateTone)
        {
            candidateTone = pitch;
            toneFrames = 0;
        }
        if (++toneFrames != 4) return;
        if (pitch >= 0 && pitch != lastTone)
            tones.Add(new(Math.Max(0, time - 3 * hopSeconds), pitch));
        lastTone = pitch;
    }

    public AudioAnalysis Finish(double duration, double rms, double peak)
    {
        var onsets = FindOnsets();
        var (beats, bpm) = FindBeats(onsets);
        var (regions, sections) = DescribeSections(duration);
        return new(duration, rms, peak, bpm, frames, beats, onsets.Select(i => frames[i].Time).ToArray(), regions, sections, tones)
        {
            FilledBeats = bpm is double tempo ? FillMissingBeats(beats, 60 / tempo) : []
        };
    }

    private List<double> FillMissingBeats(IReadOnlyList<double> beats, double period)
    {
        const int maxMissing = 4;
        var filled = new List<double>();
        double tolerance = Math.Max(1.5 * hopSeconds, period * 0.1);
        for (int i = 1; i < beats.Count; i++)
        {
            double start = beats[i - 1];
            double gap = beats[i] - start;
            double steps = Math.Round(gap / period);
            if (steps < 2 || steps > maxMissing + 1 || Math.Abs(gap - steps * period) > tolerance) continue;

            // Spread the inferred beats between both detections to absorb small timing differences.
            for (int step = 1; step < steps; step++)
                filled.Add(start + gap * step / steps);
        }
        return filled;
    }

    private List<int> FindOnsets()
    {
        List<int> onsets = [];
        for (int i = 0; i < flux.Count; i++)
        {
            double value = flux[i];
            if (value < 0.012 || (i > 0 && value <= flux[i - 1]) || (i + 1 < flux.Count && value < flux[i + 1]))
                continue;
            double baseline = 0;
            int start = Math.Max(0, i - 9);
            for (int j = start; j < i; j++) baseline += flux[j];
            if (i > start && value < 2.5 * baseline / (i - start)) continue;
            if (onsets.Count == 0 || i - onsets[^1] >= 3) onsets.Add(i);
            else if (flux[onsets[^1]] < value) onsets[^1] = i;
        }
        return onsets;
    }

    private (double[] Beats, double? Bpm) FindBeats(List<int> onsets)
    {
        if (onsets.Count < 4) return ([], null);
        var detected = new bool[frames.Count];
        foreach (int index in onsets) detected[index] = true;
        bool Near(int index)
        {
            for (int i = Math.Max(0, index - 1); i <= Math.Min(index + 1, detected.Length - 1); i++)
                if (detected[i]) return true;
            return false;
        }

        int bestLag = 0, bestMatches = 0, bestExact = 0;
        for (int lag = (int)Math.Ceiling(0.30 / hopSeconds); lag <= (int)(1.15 / hopSeconds); lag++)
        {
            int matches = 0, exact = 0;
            foreach (int onset in onsets)
            {
                if (Near(onset + lag)) matches++;
                if (onset + lag < detected.Length && detected[onset + lag]) exact++;
            }
            if (matches > bestMatches || (matches == bestMatches && exact > bestExact))
                (bestLag, bestMatches, bestExact) = (lag, matches, exact);
        }
        if (bestMatches < 3 || bestMatches < onsets.Count * 0.4) return ([], null);

        // Use the observed intervals to avoid rounding the tempo to the FFT hop size.
        var intervals = new List<int>();
        var beats = new List<double>();
        int next = 1;
        for (int i = 0; i < onsets.Count; i++)
        {
            int index = onsets[i];
            next = Math.Max(next, i + 1);
            while (next < onsets.Count && onsets[next] < index + bestLag - 1) next++;
            if (next < onsets.Count && onsets[next] <= index + bestLag + 1)
                intervals.Add(onsets[next] - index);
            if (Near(index + bestLag) || Near(index - bestLag))
                beats.Add(frames[index].Time);
        }
        return (beats.ToArray(), 60 / (intervals.Average() * hopSeconds));
    }

    private (List<AudioEnergyRegion> Regions, List<double> Sections) DescribeSections(double duration)
    {
        List<AudioEnergyRegion> regions = [];
        List<double> sections = [];
        if (frames.Count == 0) return (regions, sections);
        int block = (int)Math.Round(1 / hopSeconds);
        var windows = new List<AudioFeatureFrame>();
        for (int start = 0; start < frames.Count; start += block)
        {
            int count = Math.Min(block, frames.Count - start);
            float rms = 0, bass = 0, mid = 0, treble = 0;
            for (int i = start; i < start + count; i++)
            {
                var frame = frames[i];
                rms += frame.Rms;
                bass += frame.Bass;
                mid += frame.Mid;
                treble += frame.Treble;
            }
            windows.Add(new(frames[start].Time, rms / count, bass / count, mid / count, treble / count));
        }
        double mean = windows.Average(window => window.Rms);
        int Energy(double rms) => rms < Math.Max(0.01, mean * 0.35) ? -1 : rms > Math.Max(0.04, mean * 1.4) ? 1 : 0;
        int previousEnergy = Energy(windows[0].Rms);
        double regionStart = windows[0].Time;
        for (int i = 1; i <= windows.Count; i++)
        {
            int energy = i < windows.Count ? Energy(windows[i].Rms) : 0;
            if (energy == previousEnergy) continue;
            double time = i < windows.Count ? windows[i].Time : duration;
            if (previousEnergy != 0 && time - regionStart >= 0.9)
                regions.Add(new(regionStart, time, previousEnergy > 0));
            (previousEnergy, regionStart) = (energy, time);
        }

        for (int i = 2; i + 1 < windows.Count; i++)
        {
            double time = windows[i].Time;
            if (sections.Count > 0 && time - sections[^1] < 8) continue;
            var before = windows[i - 2];
            var after = windows[i + 1];
            double scale = Math.Max(0.06, before.Rms + after.Rms);
            double spectralChange = Math.Abs(after.Bass - before.Bass) + Math.Abs(after.Mid - before.Mid)
                + Math.Abs(after.Treble - before.Treble);
            var current = windows[i];
            var previousWindow = windows[i - 1];
            double localChange = Math.Abs(current.Rms - previousWindow.Rms) + Math.Abs(current.Bass - previousWindow.Bass)
                + Math.Abs(current.Mid - previousWindow.Mid) + Math.Abs(current.Treble - previousWindow.Treble);
            if (localChange >= scale * 0.20 && spectralChange + Math.Abs(after.Rms - before.Rms) >= scale * 0.55)
                sections.Add(time);
        }
        return (regions, sections);
    }

    private void Transform()
    {
        for (int i = 1, j = 0; i < FftSize; i++)
        {
            int bit = FftSize >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (spectrum[i], spectrum[j]) = (spectrum[j], spectrum[i]);
        }
        for (int length = 2; length <= FftSize; length *= 2)
        {
            int half = length / 2;
            for (int i = 0; i < FftSize; i += length)
                for (int j = 0; j < half; j++)
                {
                    Complex even = spectrum[i + j];
                    Complex odd = spectrum[i + j + half] * Twiddles[j * FftSize / length];
                    spectrum[i + j] = even + odd;
                    spectrum[i + j + half] = even - odd;
                }
        }
    }
}
