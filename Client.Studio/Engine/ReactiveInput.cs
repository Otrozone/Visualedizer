namespace Visualedizer.Engine;

public readonly record struct AudioLevels(double Volume, double Bass, double Mid, double Treble)
{
    public double Get(Core.AudioResponse response) => Math.Clamp(response switch
    {
        Core.AudioResponse.Volume => Volume,
        Core.AudioResponse.Bass => Bass,
        Core.AudioResponse.Mid => Mid,
        Core.AudioResponse.Treble => Treble,
        _ => 1
    }, 0, 1);
}

public readonly record struct ReactiveInput(AudioLevels Audio, ReadOnlyMemory<Core.RgbColor> VideoRow);
