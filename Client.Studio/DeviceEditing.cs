using Visualedizer.Core;

namespace Visualedizer.App;

public sealed partial class MainViewModel
{
    internal async Task<Device> DiscoverNewDeviceAsync(Device endpoint, CancellationToken cancellationToken)
    {
        var metadata = await discovery.FetchAsync(endpoint, cancellationToken);
        return metadata.ApplyTo(endpoint with { Name = metadata.Name });
    }

    internal void ApplyDevices(IReadOnlyList<Device> devices)
    {
        if (IsRunning) throw new ProjectValidationException("Stop LEDs before editing devices.");
        Edit(project => WithDevices(project, devices));
    }

    internal void EditDevice(Guid id, Func<Device, Device> edit)
    {
        if (IsRunning) throw new ProjectValidationException("Stop LEDs before editing devices.");
        Edit(project => project with
        {
            Devices = project.Devices.Select(device => device.Id == id ? edit(device) : device).ToList()
        });
    }

    internal void EditStrip(Guid id, Func<LedStrip, LedStrip> edit)
    {
        var device = Project.Devices.Single(d => d.Strips.Any(strip => strip.Id == id));
        EditDevice(device.Id, d => d with
        {
            Strips = d.Strips.Select(strip => strip.Id == id ? edit(strip) : strip).ToList()
        });
    }

    internal static StudioProject WithDevices(StudioProject project, IReadOnlyList<Device> devices)
    {
        var stripIds = devices.SelectMany(d => d.Strips).Select(s => s.Id).ToHashSet();
        return project with
        {
            Devices = devices.Select(d => d with { Strips = d.Strips.ToList() }).ToList(),
            Scenes = project.Scenes.Select(s => s with
            {
                Layers = s.Layers.Where(layer => stripIds.Contains(layer.StripId)).ToList()
            }).ToList()
        };
    }
}
