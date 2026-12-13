using System.Threading.Channels;
using Visualedizer.Core;

namespace Visualedizer.Engine;

public sealed record OutputTiming
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromMilliseconds(500);
}

public sealed record DeviceOutputStatus(Guid DeviceId, string State, string Detail);

// A single worker owns all writes for one device. The pending slot replaces older unsent frames.
public interface IDeviceOutput
{
    bool Offer(ReadOnlySpan<byte> rgb);
    Task StopAsync();
}

public sealed class LegacyDeviceOutput : IDeviceOutput
{
    public static ReadOnlyMemory<byte> AuxiliaryOff => new byte[] { (byte)'V', (byte)'A', (byte)'U', (byte)'X', 2, 2, 0, 0, 2 };
    private readonly Device device;
    private readonly IDeviceSocketFactory factory;
    private readonly OutputTiming timing;
    private readonly IDeviceDiscovery? discovery;
    private readonly Action<DeviceOutputStatus> report;
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationTokenSource stopDeadline = new();
    private readonly Task worker;
    private readonly int frameLength;
    private byte[]? pending;
    private byte[]? latest;
    private bool stopped;
    private long replacements;
    public long ReplacedFrames => Interlocked.Read(ref replacements);

    public LegacyDeviceOutput(Device device, IDeviceSocketFactory factory, OutputTiming timing, Action<DeviceOutputStatus>? report = null, IDeviceDiscovery? discovery = null)
    {
        this.device = device;
        this.factory = factory;
        this.timing = timing;
        this.discovery = discovery;
        this.report = report ?? (_ => { });
        frameLength = checked(device.Strips.Sum(s => s.LedCount) * 3);
        worker = Task.Run(RunAsync);
    }

    public bool Offer(ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length != frameLength) throw new ArgumentException("RGB frame length must match device topology.", nameof(rgb));
        lock (gate)
        {
            if (stopped) return false;
            if (pending is not null) Interlocked.Increment(ref replacements);
            pending = latest = rgb.ToArray();
            Signal();
            return true;
        }
    }
    private void Signal() { if (wake.CurrentCount == 0) wake.Release(); }

    public Task StopAsync()
    {
        lock (gate)
        {
            if (!stopped) { stopped = true; pending = latest = null; stopDeadline.CancelAfter(timing.StopTimeout); stopping.Cancel(); }
        }
        return worker;
    }

    private async Task RunAsync()
    {
        IDeviceSocket? socket = null;
        CancellationTokenSource? connection = null;
        Task? receive = null;
        var usable = false;
        var operationActive = false;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    await wake.WaitAsync(stopping.Token).ConfigureAwait(false);
                    if (socket is null)
                    {
                        Status("Connecting", "Legacy RGB");
                        socket = factory.Create();
                        operationActive = true;
                        await ConnectAsync(socket, timing.ConnectTimeout, stopping.Token).ConfigureAwait(false);
                        operationActive = false;
                        usable = true;
                        connection = CancellationTokenSource.CreateLinkedTokenSource(stopDeadline.Token);
                        receive = MonitorAsync(socket, connection);
                        Status("Connected", "Legacy RGB · send completion does not confirm rendering");
                    }
                    byte[]? frame;
                    lock (gate) { frame = pending; pending = null; }
                    if (frame is null) continue;
                    connection!.Token.ThrowIfCancellationRequested();
                    operationActive = true;
                    await Bounded(socket.SendAsync(frame, connection.Token), timing.SendTimeout, connection.Token, socket).ConfigureAwait(false);
                    operationActive = false;
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { if (operationActive) usable = false; break; }
                catch (Exception error)
                {
                    Status("Retrying", $"{error.Message} · newest frame retained");
                    operationActive = false;
                    DisposeConnection();
                    lock (gate) { if (!stopped && latest is not null) { pending = latest; Signal(); } }
                    await Task.Delay(timing.ReconnectDelay, stopping.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        finally
        {
            // No producer can offer after Stop. This worker remains the only writer through shutdown.
            var result = "Off unconfirmed: connection unavailable";
            try
            {
                // A cancelled/failed send invalidates its socket. A fresh bounded connection may still turn the target off.
                if (!usable || socket is null || connection?.IsCancellationRequested == true)
                {
                    DisposeConnection();
                    stopDeadline.Token.ThrowIfCancellationRequested();
                    socket = factory.Create();
                    await ConnectAsync(socket, timing.StopTimeout, stopDeadline.Token).ConfigureAwait(false);
                }
                stopDeadline.Token.ThrowIfCancellationRequested();
                await Bounded(socket!.SendAsync(new byte[frameLength], stopDeadline.Token), timing.StopTimeout, stopDeadline.Token, socket).ConfigureAwait(false);
                await Bounded(socket.SendAsync(AuxiliaryOff, stopDeadline.Token), timing.StopTimeout, stopDeadline.Token, socket).ConfigureAwait(false);
                result = "Black RGB + auxiliary off sent best effort; physical off unconfirmed";
                await Bounded(socket.CloseAsync(stopDeadline.Token), timing.StopTimeout, stopDeadline.Token, socket).ConfigureAwait(false);
            }
            catch (Exception error) { result = $"Off unconfirmed: {error.Message}"; }
            finally
            {
                DisposeConnection();
                Status("Stopped", result);
            }
        }

        void DisposeConnection()
        {
            usable = false;
            connection?.Cancel();
            socket?.Abort();
            if (receive is not null)
                _ = receive.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            socket?.Dispose(); socket = null;
            connection?.Dispose(); connection = null; receive = null;
        }
    }

    private async Task ConnectAsync(IDeviceSocket socket, TimeSpan timeout, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        if (discovery is not null)
        {
            var check = discovery.FetchAsync(device, deadline.Token);
            await Bounded(check, timeout, deadline.Token, socket).ConfigureAwait(false);
            var metadata = await check.ConfigureAwait(false);
            var configured = device.Strips.OrderBy(strip => strip.HardwareIndex).Select(strip => strip.LedCount);
            if (!metadata.LedCounts.SequenceEqual(configured))
                throw new ProjectValidationException("Device topology changed. Stop and refresh strips before starting again.");
        }

        deadline.Token.ThrowIfCancellationRequested();
        await Bounded(socket.ConnectAsync(DeviceAddress.WebSocket(device), deadline.Token), timeout, deadline.Token, socket)
            .ConfigureAwait(false);
    }

    private async Task MonitorAsync(IDeviceSocket socket, CancellationTokenSource connection)
    {
        try { await socket.ReceiveUntilClosedAsync(connection.Token).ConfigureAwait(false); }
        catch (Exception) { /* The cancelled connection makes the serialized sender reconnect. */ }
        finally
        {
            try { connection.Cancel(); } catch (ObjectDisposedException) { }
            lock (gate) { if (!stopped && latest is not null) { pending = latest; Signal(); } }
        }
    }
    private void Status(string state, string detail) => report(new(device.Id, state, detail));
    private static async Task Bounded(Task operation, TimeSpan timeout, CancellationToken token, IDeviceSocket socket)
    {
        try { await operation.WaitAsync(timeout, token).ConfigureAwait(false); }
        catch
        {
            socket.Abort();
            // Observe faults from operations that ignore cancellation, without delaying the device worker.
            _ = operation.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }
}

public sealed class LegacyOutputController(IDeviceSocketFactory factory, OutputTiming? timing = null, IDeviceDiscovery? discovery = null, ScenePlayback? playback = null,
    Func<IReadOnlyList<DeviceFrame>>? renderedFrames = null, bool useExternalFrames = false)
{
    private readonly ScenePlayback playback = playback ?? new();
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private StudioProject? project;
    private List<IDeviceOutput> outputs = [];
    private CancellationTokenSource? producerCancellation;
    private ChannelWriter<IReadOnlyList<DeviceFrame>>? frameWriter;
    private Task? producer;
    public bool IsRunning => producerCancellation is not null;
    public event Action<DeviceOutputStatus>? StatusChanged;

    public void OfferRenderedFrames(IReadOnlyList<DeviceFrame> frames) =>
        Volatile.Read(ref frameWriter)?.TryWrite(frames);

    public static string TargetSignature(StudioProject project) => string.Join("|", project.Devices.Select(d => $"{d.Id}:{d.Host}:{d.HttpPort}:{d.WebSocketPort}:" + string.Join(",", d.Strips.OrderBy(s => s.HardwareIndex).Select(s => $"{s.HardwareIndex}={s.LedCount}"))));
    public void Update(StudioProject candidate)
    {
        ProjectValidator.Validate(candidate);
        if (IsRunning && TargetSignature(candidate) != TargetSignature(project!)) throw new ProjectValidationException("Stop output before changing connection or strip topology.");
        playback.Publish(candidate);
        Volatile.Write(ref project, candidate);
    }

    public async Task StartAsync(StudioProject candidate)
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsRunning) return;
            ProjectValidator.Validate(candidate);
            if (candidate.Devices.Any(d => d.Strips.Sum(s => s.LedCount) == 0)) throw new ProjectValidationException("RGB output needs at least one LED per device. Zero-length hardware slots may remain in the topology.");
            if (candidate.Devices.Any(d => string.IsNullOrWhiteSpace(d.Host))) throw new ProjectValidationException("Configure every device host before Start. The demo is preview only.");
            if (candidate.Devices.Select(d => DeviceAddress.WebSocket(d).AbsoluteUri).Distinct(StringComparer.OrdinalIgnoreCase).Count() != candidate.Devices.Count)
                throw new ProjectValidationException("Two devices cannot target the same host and WebSocket port.");
            playback.Publish(candidate);
            project = candidate;
            outputs = candidate.Devices.Select(d => (IDeviceOutput)new LegacyDeviceOutput(
                d, factory, timing ?? new(), status => StatusChanged?.Invoke(status), discovery)).ToList();
            producerCancellation = new();
            var token = producerCancellation.Token;
            if (useExternalFrames)
            {
                var channel = Channel.CreateBounded<IReadOnlyList<DeviceFrame>>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
                Volatile.Write(ref frameWriter, channel.Writer);
                producer = Task.Run(() => ForwardFramesAsync(channel.Reader, token));
            }
            else
                producer = Task.Run(() => ProduceAsync(token));
        }
        finally { lifecycle.Release(); }
    }

    private async Task ForwardFramesAsync(ChannelReader<IReadOnlyList<DeviceFrame>> reader, CancellationToken token)
    {
        try
        {
            await foreach (var frames in reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                OfferFrames(Volatile.Read(ref project)!, frames);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ProduceAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var snapshot = Volatile.Read(ref project)!;
                OfferFrames(snapshot, renderedFrames?.Invoke() ?? playback.Render());
                await Task.Delay(TimeSpan.FromSeconds(1d / snapshot.FramesPerSecond), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void OfferFrames(StudioProject snapshot, IReadOnlyList<DeviceFrame> frames)
    {
        if (frames.Count != snapshot.Devices.Count) return;
        for (var i = 0; i < outputs.Count; i++)
            if (frames[i].DeviceId == snapshot.Devices[i].Id) outputs[i].Offer(frames[i].Rgb);
    }

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (producerCancellation is null) return;
            Interlocked.Exchange(ref frameWriter, null)?.TryComplete();
            producerCancellation.Cancel();
            var stoppingOutputs = Task.WhenAll(outputs.Select(output => output.StopAsync()));
            try { if (producer is not null) await producer.ConfigureAwait(false); }
            finally
            {
                try { await stoppingOutputs.ConfigureAwait(false); }
                finally { producerCancellation.Dispose(); producerCancellation = null; producer = null; outputs = []; }
            }
        }
        finally { lifecycle.Release(); }
    }
}
