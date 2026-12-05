using System.IO.Compression;
using System.Reflection;
using Blitz.Net.ModIo;
using Blitz.Net.Steam;

namespace Blitz.Net.Modding;

/// <summary>Where a mod was found.</summary>
public enum ModOrigin : byte
{
    /// <summary>A folder or package on disk.</summary>
    Local,
    /// <summary>Embedded in the game (works in the browser).</summary>
    Embedded,
    /// <summary>Added in code (tests, generated mods).</summary>
    Memory,
    /// <summary>A subscribed Steam Workshop item.</summary>
    SteamWorkshop,
    /// <summary>A subscribed mod.io mod, downloaded and extracted.</summary>
    ModIo,
}

/// <summary>A mod found by a provider, before it is enabled or loaded.</summary>
public sealed class ModCandidate
{
    /// <summary>Creates a candidate.</summary>
    public ModCandidate(ModManifest manifest, IModContentSource source, ModOrigin origin, string location)
    {
        Manifest = manifest; Source = source; Origin = origin; Location = location;
    }

    /// <summary>The parsed manifest.</summary>
    public ModManifest Manifest { get; }
    /// <summary>The files.</summary>
    public IModContentSource Source { get; }
    /// <summary>Where it came from.</summary>
    public ModOrigin Origin { get; }
    /// <summary>Folder, package, Workshop or mod.io location (for display).</summary>
    public string Location { get; }
    /// <summary>Steam Workshop item id, when from the Workshop.</summary>
    public ulong? WorkshopId { get; init; }
    /// <summary>mod.io mod id, when from mod.io.</summary>
    public long? ModIoId { get; init; }
    /// <summary>mod.io file id of the installed copy.</summary>
    public long? ModIoFileId { get; init; }
    /// <summary>True when the platform reports a newer version than the installed one.</summary>
    public bool UpdateAvailable { get; init; }

    /// <summary>Reads mod.json from <paramref name="source"/>; returns null (with diagnostics) when missing or invalid.</summary>
    public static ModCandidate? From(IModContentSource source, ModOrigin origin, string location, List<ModDiagnostic> diagnostics,
        ulong? workshopId = null, long? modIoId = null, long? modIoFileId = null, bool updateAvailable = false)
    {
        if (!source.Exists(ModManifest.FileName))
        {
            diagnostics.Add(ModDiagnostic.Error(ModCodes.ManifestUnreadable, null, $"{location} has no {ModManifest.FileName}."));
            return null;
        }
        string json;
        using (var r = new StreamReader(source.Open(ModManifest.FileName))) json = r.ReadToEnd();
        var local = new List<ModDiagnostic>();
        var m = ModManifest.Parse(json, local, location + "/" + ModManifest.FileName);
        foreach (var d in local) diagnostics.Add(d.ModId == null ? d with { Message = $"{location}: {d.Message}" } : d);
        return m == null ? null : new ModCandidate(m, source, origin, location)
        {
            WorkshopId = workshopId, ModIoId = modIoId, ModIoFileId = modIoFileId, UpdateAvailable = updateAvailable,
        };
    }
}

/// <summary>Finds mods. <see cref="ModManager"/> asks every provider on <see cref="ModManager.DiscoverAsync"/>.</summary>
public interface IModProvider
{
    /// <summary>Display name ("Local mods", "Steam Workshop"...).</summary>
    string Name { get; }

    /// <summary>Returns the mods this provider can see; problems go to <paramref name="diagnostics"/> (never throw for one bad mod).</summary>
    Task<IReadOnlyList<ModCandidate>> DiscoverAsync(List<ModDiagnostic> diagnostics, CancellationToken cancellationToken = default);
}

/// <summary>
/// Mods in a folder: each subfolder with a <c>mod.json</c> (unpacked, hot-reloadable) and each <c>*.blitzmod</c>
/// package.
/// </summary>
public sealed class FolderModProvider(string folder) : IModProvider
{
    /// <summary>The scanned folder.</summary>
    public string Folder { get; } = Path.GetFullPath(folder);
    /// <inheritdoc/>
    public string Name => "Local mods (" + Folder + ")";

    /// <inheritdoc/>
    public Task<IReadOnlyList<ModCandidate>> DiscoverAsync(List<ModDiagnostic> diagnostics, CancellationToken cancellationToken = default)
    {
        var list = new List<ModCandidate>();
        if (!Directory.Exists(Folder)) return Task.FromResult<IReadOnlyList<ModCandidate>>(list);
        foreach (var dir in Directory.EnumerateDirectories(Folder).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue;
            if (!File.Exists(Path.Combine(dir, ModManifest.FileName))) continue;
            if (ModCandidate.From(new FolderModSource(dir), ModOrigin.Local, dir, diagnostics) is { } c) list.Add(c);
        }
        foreach (var file in Directory.EnumerateFiles(Folder, "*" + ModPackager.Extension).Order(StringComparer.Ordinal))
        {
            try
            {
                if (ModCandidate.From(MemoryModSource.FromPackage(file), ModOrigin.Local, file, diagnostics) is { } c) list.Add(c);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"{file} is not a readable mod package: {ex.Message}"));
            }
        }
        return Task.FromResult<IReadOnlyList<ModCandidate>>(list);
    }
}

/// <summary>Mods from content sources the game already has (embedded resources, memory). Works in the browser.</summary>
public sealed class SourceModProvider : IModProvider
{
    private readonly List<(IModContentSource Source, ModOrigin Origin, string Location)> _sources = [];

    /// <summary>Creates an empty provider.</summary>
    public SourceModProvider(string name = "Built-in mods") { Name = name; }

    /// <inheritdoc/>
    public string Name { get; }

    /// <summary>Adds one mod.</summary>
    public SourceModProvider Add(IModContentSource source, ModOrigin origin = ModOrigin.Memory, string? location = null)
    {
        _sources.Add((source, origin, location ?? source.Description));
        return this;
    }

    /// <summary>A provider over every mod embedded in <paramref name="assembly"/> (see <see cref="MemoryModSource.FromEmbeddedResources"/>).</summary>
    public static SourceModProvider FromEmbedded(Assembly assembly, string prefix = "Mods/")
    {
        var p = new SourceModProvider("Embedded mods");
        foreach (var (folder, src) in MemoryModSource.FromEmbeddedResources(assembly, prefix)) p.Add(src, ModOrigin.Embedded, "embedded:" + folder);
        return p;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ModCandidate>> DiscoverAsync(List<ModDiagnostic> diagnostics, CancellationToken cancellationToken = default)
    {
        var list = new List<ModCandidate>();
        foreach (var (s, o, l) in _sources)
            if (ModCandidate.From(s, o, l, diagnostics) is { } c) list.Add(c);
        return Task.FromResult<IReadOnlyList<ModCandidate>>(list);
    }
}

/// <summary>
/// Subscribed Steam Workshop items that are installed. Each install folder holds either the unpacked mod
/// (<c>mod.json</c> at its root or in one subfolder) or a <c>.blitzmod</c> package. Items Steam flags as needing an
/// update are reported with <see cref="ModCandidate.UpdateAvailable"/>; Steam downloads updates itself.
/// </summary>
public sealed class SteamWorkshopModProvider(ISteamPlatform steam) : IModProvider
{
    /// <inheritdoc/>
    public string Name => "Steam Workshop";

    /// <inheritdoc/>
    public Task<IReadOnlyList<ModCandidate>> DiscoverAsync(List<ModDiagnostic> diagnostics, CancellationToken cancellationToken = default)
    {
        var list = new List<ModCandidate>();
        if (!steam.IsAvailable) return Task.FromResult<IReadOnlyList<ModCandidate>>(list);
        foreach (var item in steam.Workshop.GetSubscribedItems())
        {
            if (!item.IsInstalled || item.Install is not { } install || !Directory.Exists(install.Folder)) continue;
            bool update = (item.State & WorkshopItemState.NeedsUpdate) != 0;
            string loc = $"workshop:{item.Id}";
            try
            {
                var source = ModInstall.OpenFolder(install.Folder);
                if (source == null)
                {
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"Workshop item {item.Id} ({install.Folder}) has no mod.json or .blitzmod package."));
                    continue;
                }
                if (ModCandidate.From(source, ModOrigin.SteamWorkshop, loc, diagnostics, workshopId: item.Id, updateAvailable: update) is { } c) list.Add(c);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"Workshop item {item.Id}: {ex.Message}"));
            }
        }
        return Task.FromResult<IReadOnlyList<ModCandidate>>(list);
    }
}

/// <summary>
/// The user's mod.io subscriptions: each mod's live file is downloaded (MD5-verified by <see cref="ModIoClient"/>) into
/// <see cref="CacheFolder"/> and extracted, once per file id. A newer live file than the cached one is an update:
/// downloaded automatically when <see cref="AutoUpdate"/> is true, otherwise reported with
/// <see cref="ModCandidate.UpdateAvailable"/> while the cached copy keeps loading.
/// </summary>
public sealed class ModIoModProvider(ModIoClient client, string cacheFolder) : IModProvider
{
    /// <summary>Where downloads are cached (<c>{cache}/{modId}/{fileId}/</c>).</summary>
    public string CacheFolder { get; } = Path.GetFullPath(cacheFolder);
    /// <summary>Download new files as soon as they are seen (default true).</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <inheritdoc/>
    public string Name => "mod.io";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ModCandidate>> DiscoverAsync(List<ModDiagnostic> diagnostics, CancellationToken cancellationToken = default)
    {
        var list = new List<ModCandidate>();
        var mods = new List<Mod>();
        try
        {
            for (int offset = 0; ; offset += 100)
            {
                var page = await client.GetSubscriptionsAsync(100, offset, cancellationToken).ConfigureAwait(false);
                mods.AddRange(page.Data);
                if (page.Data.Count == 0 || offset + page.Data.Count >= page.ResultTotal) break;
            }
        }
        catch (Exception ex) when (ex is ModIoException or HttpRequestException or InvalidOperationException)
        {
            diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"mod.io subscriptions could not be read: {ex.Message}"));
            mods.Clear();
        }

        foreach (var mod in mods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mod.Modfile is not { } live) continue;
            string modDir = Path.Combine(CacheFolder, mod.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            long? installed = InstalledFileId(modDir);
            bool update = installed != live.Id;
            long? use = installed;
            if (update && (AutoUpdate || installed == null))
            {
                try
                {
                    await DownloadAsync(mod, live, modDir, cancellationToken).ConfigureAwait(false);
                    use = live.Id;
                    update = false;
                }
                catch (Exception ex) when (ex is ModIoException or HttpRequestException or IOException or InvalidDataException)
                {
                    diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"mod.io mod '{mod.Name}' ({mod.Id}) could not be downloaded: {ex.Message}"));
                }
            }
            if (use == null) continue;
            var source = ModInstall.OpenFolder(Path.Combine(modDir, use.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (source == null)
            {
                diagnostics.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"mod.io mod '{mod.Name}' ({mod.Id}) has no mod.json."));
                continue;
            }
            var c = ModCandidate.From(source, ModOrigin.ModIo, $"mod.io:{mod.Id}", diagnostics, modIoId: mod.Id, modIoFileId: use, updateAvailable: update);
            if (c == null) continue;
            if (update) diagnostics.Add(ModDiagnostic.Info(ModCodes.UpdateAvailable, c.Manifest.Id, $"mod.io has a newer file ({live.Version ?? live.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)})."));
            list.Add(c);
        }
        return list;
    }

    /// <summary>Lists subscribed mods whose live file differs from the cached one (no downloads).</summary>
    public async Task<IReadOnlyList<(Mod Mod, long? InstalledFileId)>> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<(Mod, long?)>();
        for (int offset = 0; ; offset += 100)
        {
            var page = await client.GetSubscriptionsAsync(100, offset, cancellationToken).ConfigureAwait(false);
            foreach (var m in page.Data)
            {
                if (m.Modfile == null) continue;
                var installed = InstalledFileId(Path.Combine(CacheFolder, m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (installed != m.Modfile.Id) result.Add((m, installed));
            }
            if (page.Data.Count == 0 || offset + page.Data.Count >= page.ResultTotal) break;
        }
        return result;
    }

    private static long? InstalledFileId(string modDir)
    {
        if (!Directory.Exists(modDir)) return null;
        long? best = null;
        foreach (var d in Directory.EnumerateDirectories(modDir))
            if (long.TryParse(Path.GetFileName(d), out var id) && File.Exists(Path.Combine(d, ".complete")) && (best == null || id > best)) best = id;
        return best;
    }

    private async Task DownloadAsync(Mod mod, ModFile file, string modDir, CancellationToken ct)
    {
        Directory.CreateDirectory(modDir);
        string zip = Path.Combine(modDir, file.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".zip");
        await client.DownloadModFileAsync(file, zip, null, ct).ConfigureAwait(false);
        string target = Path.Combine(modDir, file.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (Directory.Exists(target)) Directory.Delete(target, true);
        ModInstall.ExtractSafely(zip, target);
        File.WriteAllText(Path.Combine(target, ".complete"), DateTimeOffset.UtcNow.ToString("O"));
        File.Delete(zip);
        // Keep only the new file.
        foreach (var d in Directory.EnumerateDirectories(modDir))
            if (!string.Equals(Path.GetFullPath(d), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) Directory.Delete(d, true);
    }
}

/// <summary>Helpers for installed mods.</summary>
public static class ModInstall
{
    /// <summary>
    /// Opens an install folder: <c>mod.json</c> at its root, in its only subfolder, or a single <c>.blitzmod</c> inside.
    /// Returns null when none is found.
    /// </summary>
    public static IModContentSource? OpenFolder(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        if (File.Exists(Path.Combine(folder, ModManifest.FileName))) return new FolderModSource(folder);
        var packages = Directory.GetFiles(folder, "*" + ModPackager.Extension);
        if (packages.Length == 1) return MemoryModSource.FromPackage(packages[0]);
        var dirs = Directory.GetDirectories(folder).Where(d => !Path.GetFileName(d).StartsWith('.')).ToArray();
        if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], ModManifest.FileName))) return new FolderModSource(dirs[0]);
        return null;
    }

    /// <summary>Extracts a zip, refusing entries that would land outside <paramref name="target"/> ("zip slip").</summary>
    public static void ExtractSafely(string zipPath, string target)
    {
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var e in archive.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(root, e.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Archive entry '{e.FullName}' escapes the target folder.");
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, overwrite: true);
        }
    }
}
