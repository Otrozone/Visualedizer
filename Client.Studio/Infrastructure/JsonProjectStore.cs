using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

public sealed class JsonProjectStore : IProjectStore
{
    public const long MaxFileBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<StudioProject> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFileBytes) throw new ProjectValidationException("Project file exceeds the 4 MiB limit.");
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number))
                throw new ProjectValidationException("Project needs an integer formatVersion.");
            if (number is < 1 or > StudioProject.CurrentVersion) throw new UnsupportedProjectVersionException(number);
            var project = DeserializeProject(root) ?? throw new ProjectValidationException("Project cannot be null.");
            if (number != StudioProject.CurrentVersion) project = project with { FormatVersion = StudioProject.CurrentVersion };
            ProjectValidator.Validate(project);
            return project;
        }
        catch (JsonException ex) { throw new ProjectValidationException($"Invalid project JSON: {ex.Message}"); }
    }

    private static StudioProject? DeserializeProject(JsonElement root)
    {
        if (!root.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array ||
            !devices.EnumerateArray().Any(device => device.ValueKind == JsonValueKind.Object &&
                device.TryGetProperty("maxInFlightFrames", out _)))
            return root.Deserialize<StudioProject>(Options);

        // Earlier Studio builds saved a renderer window. Preserve the rest of the project.
        var migrated = JsonNode.Parse(root.GetRawText())!.AsObject();
        foreach (var device in migrated["devices"]!.AsArray())
            if (device is JsonObject entry) entry.Remove("maxInFlightFrames");
        return migrated.Deserialize<StudioProject>(Options);
    }

    public async Task SaveAsync(string path, StudioProject project, CancellationToken cancellationToken = default)
    {
        ProjectValidator.Validate(project);
        var fullPath = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, project, Options, cancellationToken);
                if (stream.Length > MaxFileBytes) throw new ProjectValidationException("Project file exceeds the 4 MiB limit.");
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // Same-directory rename/replacement keeps an existing destination intact until the new file is complete.
            if (File.Exists(fullPath)) File.Replace(temporary, fullPath, null);
            else File.Move(temporary, fullPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
