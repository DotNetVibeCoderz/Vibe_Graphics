using Blitz.Net.ModIo;
using Blitz.Net.Steam;

namespace Blitz.Net.Modding;

/// <summary>Options for <see cref="ModPublisher.PublishToWorkshopAsync"/>.</summary>
public sealed class WorkshopPublishOptions
{
    /// <summary>Existing item to update (0 creates a new item).</summary>
    public ulong ItemId { get; init; }
    /// <summary>Preview image (png/jpg under 1 MB).</summary>
    public string? PreviewFile { get; init; }
    /// <summary>Change note.</summary>
    public string ChangeNote { get; init; } = "";
    /// <summary>Visibility (null keeps the item's current setting).</summary>
    public WorkshopVisibility? Visibility { get; init; }
    /// <summary>Optional signing key; the uploaded content then contains <c>signature.json</c>.</summary>
    public ModSigningKey? SigningKey { get; init; }
}

/// <summary>Result of a publish: what was uploaded and any validation findings.</summary>
/// <param name="Success">True when the upload went through.</param>
/// <param name="Manifest">The validated manifest (null when validation failed).</param>
/// <param name="Diagnostics">Validation and packaging findings.</param>
/// <param name="WorkshopItemId">Workshop item id, for Workshop uploads.</param>
/// <param name="ModIoFile">The created mod.io file, for mod.io uploads.</param>
/// <param name="Message">Summary for the user.</param>
public sealed record ModPublishResult(bool Success, ModManifest? Manifest, IReadOnlyList<ModDiagnostic> Diagnostics, ulong WorkshopItemId = 0, ModFile? ModIoFile = null, string Message = "");

/// <summary>
/// Publishing helpers: validate and pack a mod folder (as <c>blitz mod pack</c> does), then upload it through the Steam
/// Workshop (<see cref="ISteamPlatform"/>) or mod.io (<see cref="ModIoClient"/>) clients.
/// </summary>
public static class ModPublisher
{
    /// <summary>
    /// Uploads a mod folder to the Steam Workshop. The folder is validated and staged (dot files and build output
    /// dropped, optionally signed) into a temporary folder, which becomes the item's content; title and description come
    /// from mod.json. Pump <see cref="ISteamPlatform.RunCallbacks"/> while awaiting.
    /// </summary>
    public static async Task<ModPublishResult> PublishToWorkshopAsync(ISteamPlatform steam, string modFolder, WorkshopPublishOptions? options = null,
        IProgress<WorkshopUploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        options ??= new WorkshopPublishOptions();
        var diags = new List<ModDiagnostic>();
        var package = ModPackager.Pack(new FolderModSource(modFolder), options.SigningKey, diags);
        var manifest = ReadManifest(modFolder, diags);
        if (package.Length == 0 || manifest == null) return new(false, manifest, diags, Message: "the mod is not valid; nothing was uploaded.");
        if (!steam.IsAvailable) return new(false, manifest, diags, Message: "Steam is not available: " + steam.StatusMessage);

        string stage = Path.Combine(Path.GetTempPath(), "blitz-workshop-" + manifest.Id + "-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var ms = new MemoryStream(package))
            {
                var files = MemoryModSource.FromPackage(ms);
                foreach (var f in files.EnumerateFiles())
                {
                    var dest = Path.Combine(stage, f.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, files.Read(f));
                }
            }
            var draft = new WorkshopItemDraft
            {
                ItemId = options.ItemId,
                Title = manifest.Name,
                Description = manifest.Description,
                ContentFolder = stage,
                PreviewFile = options.PreviewFile,
                ChangeNote = string.IsNullOrEmpty(options.ChangeNote) ? "Version " + manifest.Version : options.ChangeNote,
                Visibility = options.Visibility,
            };
            var r = await steam.Workshop.SubmitItemAsync(draft, progress, cancellationToken).ConfigureAwait(false);
            string msg = r.Success
                ? $"published {manifest} as Workshop item {r.ItemId}{(r.NeedsLegalAgreement ? " (accept the Workshop legal agreement to make it visible)" : "")}."
                : $"Steam rejected the upload: {r.Result}.";
            return new(r.Success, manifest, diags, WorkshopItemId: r.ItemId, Message: msg);
        }
        finally
        {
            // Steam copies the content during the submit; the staging folder is ours to clean up.
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Uploads a mod folder as a new file of an existing mod.io mod (<paramref name="modIoModId"/>): validated, packed
    /// (optionally signed) into a zip and sent with the manifest's version. Needs an access token on the client.
    /// </summary>
    public static async Task<ModPublishResult> PublishToModIoAsync(ModIoClient client, long modIoModId, string modFolder, string? changelog = null,
        ModSigningKey? signingKey = null, IProgress<ModDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var diags = new List<ModDiagnostic>();
        var package = ModPackager.Pack(new FolderModSource(modFolder), signingKey, diags);
        var manifest = ReadManifest(modFolder, diags);
        if (package.Length == 0 || manifest == null) return new(false, manifest, diags, Message: "the mod is not valid; nothing was uploaded.");
        string zip = Path.Combine(Path.GetTempPath(), $"{manifest.Id}-{manifest.Version}-{Guid.NewGuid().ToString("N")[..8]}.zip");
        try
        {
            File.WriteAllBytes(zip, package);
            var file = await client.UploadModFileAsync(modIoModId, new ModFileUpload { FilePath = zip, Version = manifest.Version.ToString(), Changelog = changelog }, progress, cancellationToken).ConfigureAwait(false);
            return new(true, manifest, diags, ModIoFile: file, Message: $"uploaded {manifest} to mod.io mod {modIoModId} as file {file.Id}.");
        }
        finally
        {
            try { File.Delete(zip); } catch (IOException) { }
        }
    }

    private static ModManifest? ReadManifest(string folder, List<ModDiagnostic> diags)
    {
        var path = Path.Combine(folder, ModManifest.FileName);
        if (!File.Exists(path)) return null;
        return ModManifest.Parse(File.ReadAllText(path), []);
    }
}
