using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Visualedizer.Core;

namespace Visualedizer.Infrastructure;

public sealed class JsonProjectStore : IProjectStore
{
    private const long LegacyMaxFileBytes = 4 * 1024 * 1024;
    // Flattening legacy looks can repeat a shared layer stack in up to 256 scenes.
    public const long MaxFileBytes = 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<StudioProject> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFileBytes) throw new ProjectValidationException("Project file exceeds the 1 GiB limit.");
        try
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number))
                throw new ProjectValidationException("Project needs an integer formatVersion.");
            if (number is < 1 or > StudioProject.CurrentVersion) throw new UnsupportedProjectVersionException(number);
            if (number < 4 && stream.Length > LegacyMaxFileBytes)
                throw new ProjectValidationException("Legacy project file exceeds the 4 MiB limit.");
            var project = DeserializeProject(root, number);
            ProjectValidator.Validate(project);
            return project with { MediaPath = ResolveMediaPath(project.MediaPath, fullPath) };
        }
        catch (JsonException ex) { throw new ProjectValidationException($"Invalid project JSON: {ex.Message}"); }
    }

    private static StudioProject DeserializeProject(JsonElement root, int version)
    {
        if (version >= 4)
            return root.Deserialize<StudioProject>(Options)! with { FormatVersion = StudioProject.CurrentVersion };

        var migrated = JsonNode.Parse(root.GetRawText())!.AsObject();
        // Earlier Studio builds saved a renderer window on each device.
        if (migrated["devices"] is JsonArray devices)
            foreach (var device in devices.OfType<JsonObject>())
                device.Remove("maxInFlightFrames");

        var looks = new List<LegacyLook>();
        if (migrated.TryGetPropertyValue("collections", out var collections))
            looks = collections?.Deserialize<List<LegacyLook>>(Options)
                ?? throw new ProjectValidationException("Legacy collections cannot be null.");
        var activeLookId = migrated["activeCollectionId"]?.Deserialize<Guid>(Options);
        migrated.Remove("collections");
        migrated.Remove("activeCollectionId");
        migrated["formatVersion"] = StudioProject.CurrentVersion;

        var project = migrated.Deserialize<StudioProject>(Options)!;
        ProjectValidator.Validate(project);
        return MigrateLooks(project, looks, activeLookId);
    }

    private sealed record LegacyLook
    {
        public required Guid Id { get; init; }
        public required string Name { get; init; }
        public List<Guid> SceneIds { get; init; } = [];
    }

    private static StudioProject MigrateLooks(StudioProject project, List<LegacyLook> looks, Guid? activeLookId)
    {
        if (looks.Count > 256 || project.Scenes.Count > 256 ||
            project.Scenes.Any(scene => scene.Layers.Count > 256) || project.Scenes.Sum(scene => scene.Layers.Count) > 4096)
            throw new ProjectValidationException("Legacy project exceeds its scene, collection, or layer limits.");

        var scenes = project.Scenes.ToDictionary(scene => scene.Id);
        var ids = scenes.Keys.Concat(project.Effects.Select(effect => effect.Id))
            .Concat(project.Devices.SelectMany(device => device.Strips.Select(strip => strip.Id).Prepend(device.Id)))
            .Concat(project.Scenes.SelectMany(scene => scene.Layers.Select(layer => layer.Id))).ToHashSet();
        foreach (var look in looks)
        {
            if (look is null || look.Id == Guid.Empty || !ids.Add(look.Id) || string.IsNullOrWhiteSpace(look.Name))
                throw new ProjectValidationException("Legacy collections need unique IDs and nonempty names.");
            if (look.SceneIds is null || look.SceneIds.Count > 256 ||
                look.SceneIds.Distinct().Count() != look.SceneIds.Count || !look.SceneIds.All(scenes.ContainsKey))
                throw new ProjectValidationException("Legacy collections need unique references to existing scenes.");
        }
        if (activeLookId is Guid active && !looks.Any(look => look.Id == active))
            throw new ProjectValidationException("The legacy active collection is missing.");

        var sceneUsage = looks.SelectMany(look => look.SceneIds).CountBy(id => id).ToDictionary();
        var converted = new List<Scene>();
        foreach (var look in looks)
        {
            List<EffectLayer> layers;
            if (look.SceneIds is [var single] && sceneUsage[single] == 1)
            {
                // A one-to-one look already has a complete layer stack.
                layers = scenes[single].Layers;
                scenes.Remove(single);
            }
            else
            {
                // A scene stores the top layer first, while a look listed its bottom scene first.
                layers = look.SceneIds.AsEnumerable().Reverse().SelectMany(id => scenes[id].Layers)
                    .Select(layer => layer with { Id = NewLayerId(), Filters = [.. layer.Filters] }).ToList();
            }
            converted.Add(new Scene { Id = look.Id, Name = look.Name, Layers = layers });
        }
        converted.AddRange(project.Scenes.Where(scene => scenes.ContainsKey(scene.Id)));
        return project with
        {
            Scenes = converted,
            ActiveSceneId = activeLookId,
            // Older Studio opened its first look in Live Input even without a Player default.
            DefaultLiveSceneId = activeLookId is null ? looks.FirstOrDefault()?.Id : null
        };

        Guid NewLayerId()
        {
            Guid id;
            do { id = Guid.NewGuid(); }
            while (!ids.Add(id));
            return id;
        }
    }

    public async Task SaveAsync(string path, StudioProject project, CancellationToken cancellationToken = default)
    {
        ProjectValidator.Validate(project);
        var fullPath = Path.GetFullPath(path);
        var mediaPath = ResolveMediaPath(project.MediaPath, fullPath);
        if (mediaPath is not null)
        {
            var relative = Path.GetRelativePath(Path.GetDirectoryName(fullPath)!, mediaPath);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                mediaPath = relative;
        }
        var temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, project with { MediaPath = mediaPath }, Options, cancellationToken);
                if (stream.Length > MaxFileBytes) throw new ProjectValidationException("Project file exceeds the 1 GiB limit.");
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

    private static string? ResolveMediaPath(string? mediaPath, string projectPath)
    {
        if (mediaPath is null) return null;
        try
        {
            if (Path.IsPathRooted(mediaPath) && !Path.IsPathFullyQualified(mediaPath))
                throw new ProjectValidationException("The media path must be absolute or relative to the project folder.");
            return Path.GetFullPath(mediaPath, Path.GetDirectoryName(projectPath)!);
        }
        catch (ArgumentException) { throw new ProjectValidationException("The project contains an invalid media path."); }
    }
}
