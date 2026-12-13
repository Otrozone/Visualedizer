using System.ComponentModel;
using System.Runtime.CompilerServices;
using Visualedizer.Core;
using Visualedizer.Engine;
using Visualedizer.Infrastructure;

namespace Visualedizer.App;

public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly IProjectStore store;
    private readonly IDeviceDiscovery discovery;
    private readonly LegacyOutputController output;
    private readonly ScenePlayback playback = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DeviceOutputStatus> deviceStatuses = new();
    private readonly List<string> undo = [];
    private readonly List<string> redo = [];
    private string? savedDocument;
    private static string Document(StudioProject project) => System.Text.Json.JsonSerializer.Serialize(project);
    private static StudioProject Restore(string document) => System.Text.Json.JsonSerializer.Deserialize<StudioProject>(document)!;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public MainViewModel(IProjectStore? store = null, IDeviceDiscovery? discovery = null, IDeviceSocketFactory? sockets = null,
        Func<IReadOnlyList<DeviceFrame>>? renderedFrames = null, bool useExternalFrames = false)
    {
        this.store = store ?? new JsonProjectStore();
        this.discovery = discovery ?? new LegacyDiscovery();
        output = new(sockets ?? new LegacySocketFactory(), discovery: this.discovery, playback: playback,
            renderedFrames: renderedFrames, useExternalFrames: useExternalFrames);
        output.Update(Project);
        output.StatusChanged += status => { deviceStatuses[status.DeviceId] = status; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DeviceStatus))); };
        savedDocument = Document(Project);
    }
    public StudioProject Project { get; private set; } = DemoProject.Create();
    public string? FilePath { get; private set; }
    public bool IsDirty { get; private set; }
    public string Status { get; private set; } = "Demo loaded. Configure hosts and discover topology, then Start explicitly.";
    public bool IsRunning => output.IsRunning;
    public string DeviceStatus(Guid id) => deviceStatuses.TryGetValue(id, out var value) ? $"{value.State} · {value.Detail}" : "Stopped · streaming mode checked at Start";
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Edit(Func<StudioProject, StudioProject> edit)
    {
        var before = Document(Project);
        // Isolate editable lists from the frame currently being rendered and from history.
        var candidate = edit(Restore(before));
        ProjectValidator.Validate(candidate);
        if (Document(candidate) == before) return;
        output.Update(candidate);
        undo.Add(before);
        if (undo.Count > 32) undo.RemoveAt(0);
        redo.Clear();
        Project = candidate;
        IsDirty = Document(Project) != savedDocument;
        Status = IsRunning ? "Unsaved changes · Live output" : "Unsaved changes · Output stopped";
        Notify();
    }
    public IReadOnlyList<DeviceFrame> Render() => playback.Render();
    public void OfferRenderedFrames(IReadOnlyList<DeviceFrame> frames) => output.OfferRenderedFrames(frames);
    public void Undo() => NavigateHistory(undo, redo);
    public void Redo() => NavigateHistory(redo, undo);
    private void NavigateHistory(List<string> from, List<string> to)
    {
        if (from.Count == 0) return;
        var candidate = Restore(from[^1]);
        output.Update(candidate);
        to.Add(Document(Project));
        from.RemoveAt(from.Count - 1);
        Project = candidate;
        IsDirty = Document(Project) != savedDocument;
        Status = $"{(IsDirty ? "Unsaved changes" : "Saved state")} · {(IsRunning ? "Live output" : "Output stopped")}";
        Notify();
    }
    public Task OpenAsync(string path) => OpenAsync(path, null);

    internal async Task OpenAsync(string path, LiveInputSettings? defaultLiveInput)
    {
        var candidate = await store.LoadAsync(path);
        if (candidate.LiveInput is null && defaultLiveInput is not null)
            candidate = candidate with { LiveInput = defaultLiveInput };
        await StopAsync();
        playback.Reset();
        output.Update(candidate);
        Project = candidate;
        FilePath = path;
        IsDirty = false;
        savedDocument = Document(Project);
        undo.Clear(); redo.Clear();
        deviceStatuses.Clear();
        Status = $"Opened {Path.GetFileName(path)} · Output stopped";
        Notify();
    }
    public async Task SaveAsync(string path)
    {
        var saving = Project;
        await store.SaveAsync(path, saving);
        FilePath = path;
        savedDocument = Document(saving);
        IsDirty = Document(Project) != savedDocument;
        Status = $"Saved {Path.GetFileName(path)} · {(IsRunning ? "Live output" : "Output stopped")}";
        Notify();
    }
    public async Task StartAsync()
    {
        await output.StartAsync(Project);
        Status = "Output started · fresh discovery selects RGB v1 or legacy per device · see device status";
        Notify();
    }
    public async Task StopAsync()
    {
        await output.StopAsync();
        Status = "Output stopped · shutdown is best effort; physical off is unconfirmed. See device status.";
        Notify();
    }
    public async Task ConfigureDeviceAsync(Guid id, string host, int httpPort, int webSocketPort)
    {
        var candidate = Project with { Devices = Project.Devices.Select(d => d.Id == id ? d with { Host = host.Trim(), HttpPort = httpPort, WebSocketPort = webSocketPort } : d).ToList() };
        ProjectValidator.Validate(candidate);
        if (LegacyOutputController.TargetSignature(candidate) == LegacyOutputController.TargetSignature(Project)) return;
        await StopAsync();
        Edit(_ => candidate);
        deviceStatuses.TryRemove(id, out _);
    }
    public async Task DiscoverAsync(Guid id)
    {
        var device = Project.Devices.Single(d => d.Id == id);
        var metadata = await discovery.FetchAsync(device);
        var replacement = metadata.ApplyTo(device);
        var candidate = Project with { Devices = Project.Devices.Select(d => d.Id == id ? replacement : d).ToList() };
        ProjectValidator.Validate(candidate);
        await StopAsync();
        Edit(_ => candidate);
        Status = $"Discovered {metadata.Name}: {replacement.Strips.Count} strips, {replacement.Strips.Sum(s => s.LedCount)} LEDs · Output stopped";
        Notify();
    }
    public async Task AddDeviceAsync()
    {
        if (Project.Devices.Count >= ProjectValidator.MaxDevices) throw new ProjectValidationException($"At most {ProjectValidator.MaxDevices} devices are supported.");
        await StopAsync();
        var added = DemoProject.Create().Devices[0] with { Name = "New device", Strips = [new LedStrip { Id = Guid.NewGuid(), Name = "Strip 1", HardwareIndex = 0, LedCount = 1, Color = new(255, 96, 32), Enabled = true }] };
        Edit(p => p with { Devices = [.. p.Devices, added] });
    }
    public async Task RemoveDeviceAsync(Guid id)
    {
        if (Project.Devices.Count == 1) throw new ProjectValidationException("Keep at least one device in the project; configure it for your hardware.");
        await StopAsync();
        Edit(p => p with { Devices = p.Devices.Where(d => d.Id != id).ToList() });
        deviceStatuses.TryRemove(id, out _);
    }
    public void ReportError(Exception error) { Status = error.Message; Notify(); }
    private void Notify([CallerMemberName] string? unused = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
    }
}
