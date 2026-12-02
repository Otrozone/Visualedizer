namespace Visualedizer.Core;

public sealed record DeviceMetadata(string Name, IReadOnlyList<int> LedCounts)
{
    public Device ApplyTo(Device device)
    {
        var strips = LedCounts.Select((count, index) =>
        {
            var previous = device.Strips.SingleOrDefault(s => s.HardwareIndex == index);
            return previous is null
                ? new LedStrip { Id = Guid.NewGuid(), Name = $"Strip {index + 1}", HardwareIndex = index, LedCount = count, Enabled = true, Color = new(255, 96, 32) }
                : previous with { LedCount = count };
        }).ToList();
        var result = device with { Strips = strips };
        ProjectValidator.Validate(new StudioProject { FormatVersion = StudioProject.CurrentVersion, Name = "Discovery", Devices = [result] });
        return result;
    }
}

public interface IDeviceDiscovery
{
    Task<DeviceMetadata> FetchAsync(Device device, CancellationToken cancellationToken = default);
}

// One reader and one sender may operate concurrently; implementations must abort promptly.
public interface IDeviceSocket : IDisposable
{
    Task ConnectAsync(Uri uri, CancellationToken cancellationToken);
    Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);
    Task ReceiveUntilClosedAsync(CancellationToken cancellationToken);
    Task CloseAsync(CancellationToken cancellationToken);
    void Abort();
}

public interface IDeviceSocketFactory
{
    IDeviceSocket Create();
}

public static class DeviceAddress
{
    public static Uri Http(Device device) => new UriBuilder("http", device.Host, device.HttpPort, "/get-conf").Uri;
    public static Uri WebSocket(Device device) => new UriBuilder("ws", device.Host, device.WebSocketPort).Uri;
}
