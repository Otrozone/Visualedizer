using Visualedizer.Core;

namespace Visualedizer.Engine;

public sealed record DeviceFrame(Guid DeviceId, byte[] Rgb);

public static class SolidColorRenderer
{
    public static IReadOnlyList<DeviceFrame> RenderBlack(StudioProject project)
    {
        ProjectValidator.Validate(project);
        return project.Devices.Select(device =>
            new DeviceFrame(device.Id, new byte[checked(device.Strips.Sum(strip => strip.LedCount) * 3)])).ToArray();
    }

    public static IReadOnlyList<DeviceFrame> Render(StudioProject project)
    {
        ProjectValidator.Validate(project);
        return project.Devices.Select(device =>
        {
            var rgb = new byte[checked(device.Strips.Sum(s => s.LedCount) * 3)];
            var offset = 0;
            foreach (var strip in device.Strips.OrderBy(s => s.HardwareIndex))
            {
                if (strip.Enabled)
                    for (var led = 0; led < strip.LedCount; led++)
                    {
                        rgb[offset + led * 3] = strip.Color.R;
                        rgb[offset + led * 3 + 1] = strip.Color.G;
                        rgb[offset + led * 3 + 2] = strip.Color.B;
                    }
                offset += strip.LedCount * 3;
            }
            return new DeviceFrame(device.Id, rgb);
        }).ToArray();
    }
}
