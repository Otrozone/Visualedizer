namespace Visualedizer.Core;

public readonly record struct AudioFeatureFrame(double Time, float Rms, float Bass, float Mid, float Treble);
public readonly record struct AudioEnergyRegion(double Start, double End, bool Loud);
public readonly record struct AudioToneChange(double Time, int PitchClass);

public sealed record AudioAnalysis(
    double DurationSeconds, double Rms, double Peak, double? BeatsPerMinute,
    IReadOnlyList<AudioFeatureFrame> Features, IReadOnlyList<double> Beats, IReadOnlyList<double> Onsets,
    IReadOnlyList<AudioEnergyRegion> EnergyRegions, IReadOnlyList<double> Sections, IReadOnlyList<AudioToneChange> ToneChanges)
{
    public IReadOnlyList<double> FilledBeats { get; init; } = [];
}
