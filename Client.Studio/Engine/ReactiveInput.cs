using Visualedizer.Core;

namespace Visualedizer.Engine;

public readonly record struct AudioLevels(double Volume, double Bass, double Mid, double Treble)
{
    public double Get(AudioSignal signal)
    {
        double value = signal switch
        {
            AudioSignal.Rms => Volume,
            AudioSignal.Bass => Bass,
            AudioSignal.Mid => Mid,
            AudioSignal.Treble => Treble,
            _ => 0
        };
        return double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
    }

    public double Get(Core.AudioResponse response) => Math.Clamp(response switch
    {
        Core.AudioResponse.Volume => Volume,
        Core.AudioResponse.Bass => Bass,
        Core.AudioResponse.Mid => Mid,
        Core.AudioResponse.Treble => Treble,
        _ => 1
    }, 0, 1);
}

public readonly record struct ReactiveInput(AudioLevels Audio, ReadOnlyMemory<RgbColor> VideoRow)
{
    // Player retains its original analyzer levels for existing layer brightness bindings.
    public AudioLevels? LayerBrightnessAudio { get; init; }
}
