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
            DemoRows = KeepRows(project.DemoRows),
            DemoCues = KeepCues(project.DemoRows, project.DemoCues),
            Playlist = project.Playlist.Select(entry => entry with
            {
                Rows = KeepRows(entry.Rows),
                Cues = KeepCues(entry.Rows, entry.Cues)
            }).ToList(),
            Scenes = project.Scenes.Select(s => s with
            {
                Layers = s.Layers.Where(layer => stripIds.Contains(layer.StripId)).ToList()
            }).ToList()
        };

        List<TimelineRow> KeepRows(List<TimelineRow> rows) =>
            rows.Where(row => stripIds.Contains(row.StripId)).ToList();

        List<Cue> KeepCues(List<TimelineRow> rows, List<Cue> cues)
        {
            var removed = rows.Where(row => !stripIds.Contains(row.StripId)).Select(row => row.Id).ToHashSet();
            return cues.Where(cue => cue.RowId is not Guid rowId || !removed.Contains(rowId)).ToList();
        }
    }
}
