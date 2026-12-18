namespace Visualedizer.Core;

public readonly record struct RgbColor
{
    public required byte R { get; init; }
    public required byte G { get; init; }
    public required byte B { get; init; }
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public RgbColor(byte r, byte g, byte b) { R = r; G = g; B = b; }
}

public sealed record LedStrip
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required int HardwareIndex { get; init; }
    public required int LedCount { get; init; }
    public required bool Enabled { get; init; }
    public required RgbColor Color { get; init; }
}

public sealed record Device
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required List<LedStrip> Strips { get; init; }
    public string Host { get; init; } = "";
    public int HttpPort { get; init; } = 80;
    public int WebSocketPort { get; init; } = 81;
}

public sealed record MediaSource(Guid Id, string Path);

public sealed record PlaylistEntry(Guid Id, Guid MediaId)
{
    public List<Cue> Cues { get; init; } = [];
    public List<TimelineRow> Rows { get; init; } = [];
}

public sealed record StudioProject
{
    public const int CurrentVersion = 8;
    public required int FormatVersion { get; init; }
    public required string Name { get; init; }
    public required List<Device> Devices { get; init; }
    public int FramesPerSecond { get; init; } = 50;
    public List<EffectDefinition> Effects { get; init; } = [];
    public List<Scene> Scenes { get; init; } = [];
    public Guid? ActiveSceneId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? DefaultLiveSceneId { get; init; }
    public LiveInputSettings? LiveInput { get; init; }
    public List<MediaSource> MediaSources { get; init; } = [];
    public List<PlaylistEntry> Playlist { get; init; } = [];
    public List<Cue> DemoCues { get; init; } = [];
    public List<TimelineRow> DemoRows { get; init; } = [];
}

public class ProjectValidationException(string message) : Exception(message);
public sealed class UnsupportedProjectVersionException(int version)
    : ProjectValidationException($"Project format version {version} is unsupported. This app supports version {StudioProject.CurrentVersion}.");

public static class ProjectValidator
{
    public const int MaxDevices = 32;
    public const int MaxStripsPerDevice = 8;
    public const int MaxLedsPerStrip = 16_384;
    public const int MaxLedsPerDevice = 65_536;
    public const int MaxFramesPerSecond = 50;
    public static void Validate(StudioProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.FormatVersion != StudioProject.CurrentVersion)
            throw new UnsupportedProjectVersionException(project.FormatVersion);
        Require(!string.IsNullOrWhiteSpace(project.Name), "Project name is required.");
        Require(project.FramesPerSecond is > 0 and <= MaxFramesPerSecond, $"Frame cap must be 1–{MaxFramesPerSecond} FPS.");
        if (project.LiveInput is { } live)
        {
            Require(live.RowPercent is >= 0 and <= 100 && live.StartPercent is >= 0 and <= 100 && live.EndPercent is >= 0 and <= 100,
                "Live Input screen row percentages must be 0–100.");
            Require(live.Rms.IsValid() && live.Bass.IsValid() && live.Mid.IsValid() && live.Treble.IsValid(),
                "Live Input audio ranges must be within 0–100% with at least 0.1% between Low and Max.");
        }
        Require(project.Devices is { Count: > 0 and <= MaxDevices }, $"A project needs 1–{MaxDevices} devices.");
        var ids = new HashSet<Guid>();
        foreach (var device in project.Devices!)
        {
            Require(device is not null, "A device cannot be null.");
            Require(device!.Id != Guid.Empty && ids.Add(device.Id), "Device and strip IDs must be nonempty and globally unique.");
            Require(!string.IsNullOrWhiteSpace(device.Name), "Device name is required.");
            Require(device.Host is not null && (device.Host.Length == 0 || Uri.CheckHostName(device.Host) != UriHostNameType.Unknown), "Host must be a hostname or IP address without a scheme, path or port.");
            Require(device.HttpPort is > 0 and <= 65535 && device.WebSocketPort is > 0 and <= 65535, "Ports must be 1–65535.");
            Require(device.Strips is { Count: > 0 and <= MaxStripsPerDevice }, $"A device needs 1–{MaxStripsPerDevice} strips.");
            var indices = new HashSet<int>();
            long total = 0;
            foreach (var strip in device.Strips!)
            {
                Require(strip is not null, "A strip cannot be null.");
                Require(strip!.Id != Guid.Empty && ids.Add(strip.Id), "Device and strip IDs must be nonempty and globally unique.");
                Require(!string.IsNullOrWhiteSpace(strip.Name), "Strip name is required.");
                Require(strip.HardwareIndex >= 0 && strip.HardwareIndex < device.Strips.Count && indices.Add(strip.HardwareIndex), "Hardware indices must be unique and contiguous from zero per device.");
                Require(strip.LedCount is >= 0 and <= MaxLedsPerStrip, $"LED count must be 0–{MaxLedsPerStrip}.");
                total += strip.LedCount;
            }
            Require(total <= MaxLedsPerDevice, $"A device may contain at most {MaxLedsPerDevice} LEDs.");
        }
        CompositionValidator.Validate(project, ids);
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ProjectValidationException(message);
    }
}

public static class DemoProject
{
    public static StudioProject Create() => new()
    {
        FormatVersion = StudioProject.CurrentVersion, Name = "Studio demo",
        Devices = [new Device { Id = Guid.NewGuid(), Name = "Preview device", Strips =
        [
            new() { Id = Guid.NewGuid(), Name = "Desk", HardwareIndex = 0, LedCount = 30, Enabled = true, Color = new(255, 96, 32) },
            new() { Id = Guid.NewGuid(), Name = "Shelf", HardwareIndex = 1, LedCount = 18, Enabled = true, Color = new(48, 128, 255) },
            new() { Id = Guid.NewGuid(), Name = "Backlight", HardwareIndex = 2, LedCount = 12, Enabled = false, Color = new(160, 64, 255) }
        ] }]
    };
}

public interface IProjectStore
{
    Task<StudioProject> LoadAsync(string path, CancellationToken cancellationToken = default);
    Task SaveAsync(string path, StudioProject project, CancellationToken cancellationToken = default);
}
