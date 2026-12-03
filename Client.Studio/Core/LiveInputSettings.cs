namespace Visualedizer.Core;

public sealed record LiveInputSettings
{
    public bool CaptureAudio { get; init; }
    public bool UseSystemVolume { get; init; } = true;
    public string? PlaybackDeviceId { get; init; }
    public bool CaptureRow { get; init; }
    public string? DisplayName { get; init; }
    public int RowPercent { get; init; } = 50;
    public int StartPercent { get; init; }
    public int EndPercent { get; init; } = 100;
    public bool ReverseRow { get; init; }
    public LiveAudioRange Rms { get; init; } = new(0, 100);
    public LiveAudioRange Bass { get; init; } = new(0, 100);
    public LiveAudioRange Mid { get; init; } = new(0, 100);
    public LiveAudioRange Treble { get; init; } = new(0, 100);
}

public readonly record struct LiveAudioRange(decimal LowPercent, decimal MaxPercent)
{
    public const decimal Step = 0.1m;

    public bool IsValid() => LowPercent is >= 0 and <= 100 && MaxPercent is >= 0 and <= 100 && MaxPercent - LowPercent >= Step &&
        LowPercent == decimal.Round(LowPercent, 1) && MaxPercent == decimal.Round(MaxPercent, 1);

    public double Map(double input)
    {
        double low = (double)(LowPercent / 100);
        double max = (double)(MaxPercent / 100);
        return Math.Clamp((input - low) / (max - low), 0, 1);
    }
}
