using System.Net.WebSockets;
using System.Text.Json;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

public sealed class LegacyDiscovery(HttpClient? client = null) : IDeviceDiscovery
{
    private static readonly HttpClient SharedClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    public const int MaxMetadataBytes = 64 * 1024;
    public async Task<DeviceMetadata> FetchAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(device.Host)) throw new ProjectValidationException("Configure a host before discovery.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        using var response = await (client ?? SharedClient).GetAsync(DeviceAddress.Http(device), HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxMetadataBytes) throw new ProjectValidationException("Device metadata exceeds 64 KiB.");
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var block = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(block, deadline.Token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + read > MaxMetadataBytes) throw new ProjectValidationException("Device metadata exceeds 64 KiB.");
            buffer.Write(block, 0, read);
        }
        return Parse(buffer.ToArray(), device.Host);
    }

    public static DeviceMetadata Parse(ReadOnlyMemory<byte> json, string fallbackName = "Device")
    {
        Require(json.Length is > 0 and <= MaxMetadataBytes, "Device metadata exceeds 64 KiB or is empty.");
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "Metadata must be an object.");
            CheckDuplicateProperties(root);
            int[] counts;
            if (root.TryGetProperty("strips", out var strips))
            {
                Require(strips.ValueKind == JsonValueKind.Array && strips.GetArrayLength() is > 0 and <= ProjectValidator.MaxStripsPerDevice, "Invalid strips array.");
                counts = new int[strips.GetArrayLength()];
                var seen = new HashSet<int>();
                foreach (var strip in strips.EnumerateArray())
                {
                    var index = Integer(strip, "index");
                    Require(index >= 0 && index < counts.Length && seen.Add(index), "Strip indices must be unique and contiguous from zero.");
                    counts[index] = Integer(strip, "ledCount");
                }
                if (root.TryGetProperty("ledCounts", out var legacy))
                    Require(legacy.ValueKind == JsonValueKind.Array && legacy.EnumerateArray().Select(Number).SequenceEqual(counts), "Conflicting strip metadata.");
            }
            else if (root.TryGetProperty("ledCounts", out var legacy))
            {
                Require(legacy.ValueKind == JsonValueKind.Array, "ledCounts must be an array.");
                Require(legacy.GetArrayLength() is > 0 and <= ProjectValidator.MaxStripsPerDevice, "Invalid strip count.");
                counts = legacy.EnumerateArray().Select(Number).ToArray();
            }
            else
            {
                // A total alone is unambiguous only for a single strip. Never invent a multi-strip split.
                Require(!root.TryGetProperty("stripCount", out var count) || Number(count) == 1, "Per-strip LED counts are required for multiple strips.");
                counts = [root.TryGetProperty("totalLedCount", out var total) ? Number(total) : Integer(root, "ledCount")];
            }
            Require(counts.Length is > 0 and <= ProjectValidator.MaxStripsPerDevice, "Invalid strip count.");
            Require(counts.All(n => n is >= 0 and <= ProjectValidator.MaxLedsPerStrip) && counts.Sum(n => (long)n) <= ProjectValidator.MaxLedsPerDevice, "Device LED counts exceed supported limits.");
            Match(root, "stripCount", counts.Length);
            Match(root, "totalLedCount", counts.Sum());
            Match(root, "ledCount", counts.Sum());
            var name = root.TryGetProperty("deviceName", out var deviceName) ? deviceName.GetString() : fallbackName;
            return new DeviceMetadata(string.IsNullOrWhiteSpace(name) ? fallbackName : name, counts);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OverflowException)
        { throw new ProjectValidationException($"Invalid device metadata: {error.Message}"); }
    }
    private static void CheckDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                Require(names.Add(property.Name), $"Duplicate metadata field {property.Name}.");
                CheckDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckDuplicateProperties(item);
    }
    private static void Match(JsonElement root, string name, int expected)
    { if (root.TryGetProperty(name, out var value)) Require(Number(value) == expected, $"Conflicting {name}."); }
    private static int Integer(JsonElement root, string name)
    {
        Require(root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out _), $"Missing {name}.");
        return Number(root.GetProperty(name));
    }
    private static int Number(JsonElement value)
    {
        Require(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _), "LED metadata needs integer values.");
        return value.GetInt32();
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new ProjectValidationException(message); }
}

public sealed class LegacySocketFactory : IDeviceSocketFactory
{
    public IDeviceSocket Create() => new LegacySocket();
    private sealed class LegacySocket : IDeviceSocket
    {
        private readonly ClientWebSocket socket = new();
        public Task ConnectAsync(Uri uri, CancellationToken cancellationToken) => socket.ConnectAsync(uri, cancellationToken);
        public Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => socket.SendAsync(bytes, WebSocketMessageType.Binary, true, cancellationToken).AsTask();
        public async Task ReceiveUntilClosedAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[1024];
            while ((await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false))
                .MessageType != WebSocketMessageType.Close)
            {
                // Legacy output does not use controller replies to pace frames.
            }
        }
        public Task CloseAsync(CancellationToken cancellationToken) => socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Studio stop", cancellationToken);
        public void Abort() => socket.Abort();
        public void Dispose() => socket.Dispose();
    }
}
