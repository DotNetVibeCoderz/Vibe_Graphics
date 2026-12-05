using Blitz.Net.ModIo;
using Blitz.Net.Modding;
using Blitz.Net.Steam;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Cli;

/// <summary>
/// <c>blitz mod new|validate|pack|keygen|publish</c>: scaffolds, checks, packages, signs and uploads mods for
/// Blitz.Net games.
/// </summary>
internal static class ModCommand
{
    private const string Usage = """
        Usage:
          blitz mod new <id> [-o <dir>] [--name "<Name>"] [--game <gameId>] [--script]
          blitz mod validate <folder|file.blitzmod> [--game <gameId>] [--grant <perm,...>] [--key-trust <fingerprint>]
          blitz mod pack <folder> [-o <file.blitzmod>] [--key <key.pem>]
          blitz mod keygen [-o <key.pem>]
          blitz mod publish <folder> --modio <modId> [--changelog "<text>"] [--key <key.pem>]
                                     (needs MODIO_GAME_ID and MODIO_ACCESS_TOKEN)
          blitz mod publish <folder> --workshop <appId> [--item <itemId>] [--key <key.pem>]
                                     (needs Steam running and steam_api next to blitz)
        """;

    public static async Task<int> ExecuteAsync(string[] args)
    {
        if (args.Length == 0) throw new CliException(Usage);
        var rest = args[1..];
        return args[0] switch
        {
            "new" => New(rest),
            "validate" or "check" => Validate(rest),
            "pack" => Pack(rest),
            "keygen" => Keygen(rest),
            "publish" => await PublishAsync(rest),
            _ => throw new CliException($"Unknown mod command '{args[0]}'.\n{Usage}"),
        };
    }

    private static string? Positional(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith('-')) { if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && args[i] is not "--script") i++; continue; }
            return args[i];
        }
        return null;
    }

    // ------------------------------------------------------------------ new

    private static int New(string[] args)
    {
        string id = Positional(args) ?? throw new CliException("Usage: blitz mod new <id> [-o <dir>] [--name \"<Name>\"] [--game <gameId>] [--script]");
        if (!ModManifest.IsValidId(id)) throw new CliException($"'{id}' is not a valid mod id: use 2-64 lowercase letters, digits, '.', '-' or '_'.");
        string dir = Path.GetFullPath(Cli.Opt(args, "-o") ?? id);
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new CliException($"{dir} already exists and is not empty.");
        bool script = Cli.Has(args, "--script");
        var manifest = new ModManifest
        {
            Id = id,
            Name = Cli.Opt(args, "--name") ?? id,
            Version = new SemVersion(0, 1, 0),
            Authors = [Environment.UserName],
            Description = "A Blitz.Net mod.",
            Game = Cli.Opt(args, "--game"),
            Engine = VersionRange.Parse($">={ModEnvironment.CurrentEngineVersion.Major}.{ModEnvironment.CurrentEngineVersion.Minor}.0"),
            EntryPoints = new ModEntryPoints { Scripts = script ? ["scripts/hello.bvs.json"] : [] },
        };
        Directory.CreateDirectory(Path.Combine(dir, "content", "data"));
        File.WriteAllText(Path.Combine(dir, ModManifest.FileName), manifest.ToJson() + "\n");
        File.WriteAllText(Path.Combine(dir, "content", "data", "example.patch.json"), """
            {
              "_comment": "A JSON merge patch (RFC 7386) for data/example.json: only the fields you list change; null deletes a field."
            }
            """);
        if (script)
        {
            Directory.CreateDirectory(Path.Combine(dir, "scripts"));
            var b = new VsBuilder("Hello");
            var ready = b.Node("event.ready", 0, 0);
            var print = b.Node("debug.print", 220, 0);
            b.Lit(print, "value", $"Hello from {id}!").Exec(ready, print);
            VsRuntime.SaveFile(b.Document, Path.Combine(dir, "scripts", "hello.bvs.json"));
        }
        Out.Ok($"Created mod '{id}' in {dir}");
        Out.Hint("content/ is layered over the game's files: same path = replace, name.patch.json = merge patch.");
        Out.Hint($"Next: blitz mod validate \"{dir}\" && blitz mod pack \"{dir}\"");
        return 0;
    }

    // ------------------------------------------------------------------ validate

    private static IModContentSource Open(string path)
    {
        if (Directory.Exists(path)) return new FolderModSource(path);
        if (File.Exists(path)) return MemoryModSource.FromPackage(path);
        throw new CliException($"'{path}' is neither a mod folder nor a .blitzmod package.");
    }

    private static int Validate(string[] args)
    {
        string path = Positional(args) ?? throw new CliException("Usage: blitz mod validate <folder|file.blitzmod> [--game <gameId>] [--grant <perm,...>]");
        var source = Open(path);
        var manager = new ModManager(new ModEnvironment { GameId = Cli.Opt(args, "--game") });
        foreach (var p in (Cli.Opt(args, "--grant") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!ModPermissions.IsKnown(p)) ModPermissions.Define(p, "game-defined");
            manager.Policy.GrantablePermissions.Add(p);
        }
        if (Cli.Opt(args, "--key-trust") is { } trust) manager.Signatures.TrustedKeys.Add(trust);
        manager.AddSource(source, ModOrigin.Local);
        manager.Discover();
        var all = manager.Diagnostics.ToList();
        var mod = manager.Mods.FirstOrDefault();
        if (mod != null)
        {
            manager.Apply();
            all = manager.Diagnostics.ToList();
            Out.Step($"{mod.Manifest.Name} ({mod.Manifest}) — {mod.Source.EnumerateFiles().Count()} files");
            Out.Hint($"permissions: {(mod.Manifest.Permissions.Count == 0 ? "none" : string.Join(", ", mod.Manifest.Permissions))}; " +
                     $"scripts: {mod.Manifest.EntryPoints.Scripts.Count}; plugin: {mod.Manifest.EntryPoints.Plugin ?? "none"}");
            Out.Hint("signature: " + (mod.Signature?.Message ?? "not checked"));
            foreach (var p in manager.FileSystem.Paths)
            {
                var c = manager.FileSystem.GetContributions(p);
                Out.Hint($"  {(c.Any(x => x.Operation == ModFileOperation.Patch) ? "patch  " : "replace")} {p}");
            }
        }
        // Plugins cannot load in the CLI (by design: it never runs mod code); report that as a note, not a failure.
        int errors = 0;
        foreach (var d in all)
        {
            if (d.Message.Contains("no scene is attached", StringComparison.Ordinal)) continue;   // the CLI never runs scripts
            if (d.Code == ModCodes.PluginUnsupported) { Out.Hint("note: the assembly plugin is not loaded by the CLI; the game loads it with Blitz.Net.Modding.Plugins."); continue; }
            if (d.Code == ModCodes.ScriptError && d.Message.Contains("Unknown node type", StringComparison.OrdinalIgnoreCase))
            {
                Out.Warn($"{d.Code} [{d.ModId}]: {d.Message} The CLI knows only the built-in nodes; if this is one of the game's mod API nodes, check the mod in the game.");
                continue;
            }
            switch (d.Severity)
            {
                case ModSeverity.Error: Out.Error(d.ToString()); errors++; break;
                case ModSeverity.Warning: Out.Warn(d.ToString()); break;
                default: Out.Hint(d.ToString()); break;
            }
        }
        if (errors > 0) { Out.Error($"{errors} error(s)."); return 1; }
        Out.Ok("The mod is valid.");
        return 0;
    }

    // ------------------------------------------------------------------ pack / keygen

    private static ModSigningKey? Key(string[] args)
    {
        var path = Cli.Opt(args, "--key");
        if (path == null) return null;
        if (!File.Exists(path)) throw new CliException($"Key file '{path}' not found (create one with: blitz mod keygen -o {path}).");
        return ModSigningKey.FromPem(File.ReadAllText(path));
    }

    private static int Pack(string[] args)
    {
        string folder = Positional(args) ?? throw new CliException("Usage: blitz mod pack <folder> [-o <file.blitzmod>] [--key <key.pem>]");
        if (!Directory.Exists(folder)) throw new CliException($"'{folder}' is not a folder.");
        var diags = new List<ModDiagnostic>();
        var src = new FolderModSource(folder);
        using var key = Key(args);
        var bytes = ModPackager.Pack(src, key, diags);
        foreach (var d in diags) if (d.IsError) Out.Error(d.ToString()); else Out.Warn(d.ToString());
        if (bytes.Length == 0) return 1;
        string id;
        using (var r = new StreamReader(src.Open(ModManifest.FileName))) { var m = ModManifest.Parse(r.ReadToEnd()); id = $"{m.Id}-{m.Version}"; }
        string output = Cli.Opt(args, "-o") ?? id + ModPackager.Extension;
        var dir = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(output, bytes);
        Out.Ok($"Packed {Path.GetFullPath(output)} ({bytes.Length / 1024.0:0.0} KB){(key != null ? ", signed by " + key.Fingerprint : ", unsigned")}");
        return 0;
    }

    private static int Keygen(string[] args)
    {
        string output = Cli.Opt(args, "-o") ?? "mod-signing-key.pem";
        if (File.Exists(output)) throw new CliException($"'{output}' exists; refusing to overwrite a key.");
        using var key = ModSigningKey.Create();
        File.WriteAllText(output, key.ExportPrivateKeyPem());
        Out.Ok($"Wrote private key {Path.GetFullPath(output)} (keep it secret; do not commit it).");
        Console.WriteLine($"  fingerprint  {key.Fingerprint}");
        Console.WriteLine($"  public key   {key.PublicKey}");
        Out.Hint("Games trust it with: manager.Signatures.TrustedKeys.Add(\"" + key.Fingerprint + "\")");
        return 0;
    }

    // ------------------------------------------------------------------ publish

    private static async Task<int> PublishAsync(string[] args)
    {
        string folder = Positional(args) ?? throw new CliException(Usage);
        using var key = Key(args);
        ModPublishResult result;
        if (Cli.Opt(args, "--modio") is { } modText)
        {
            if (!long.TryParse(modText, out long modId)) throw new CliException("--modio expects the numeric mod id.");
            if (!long.TryParse(Environment.GetEnvironmentVariable("MODIO_GAME_ID"), out long gameId)) throw new CliException("Set MODIO_GAME_ID to your game's mod.io id.");
            var token = Environment.GetEnvironmentVariable("MODIO_ACCESS_TOKEN") ?? throw new CliException("Set MODIO_ACCESS_TOKEN (an OAuth token with write access).");
            using var client = new ModIoClient(new ModIoOptions { GameId = gameId, ApiKey = Environment.GetEnvironmentVariable("MODIO_API_KEY"), AccessToken = token });
            Out.Step($"Uploading to mod.io mod {modId} …");
            result = await ModPublisher.PublishToModIoAsync(client, modId, folder, Cli.Opt(args, "--changelog"), key);
        }
        else if (Cli.Opt(args, "--workshop") is { } appText)
        {
            if (!uint.TryParse(appText, out uint appId)) throw new CliException("--workshop expects the Steam app id.");
            ulong item = ulong.TryParse(Cli.Opt(args, "--item"), out var it) ? it : 0;
            using var steam = SteamPlatform.TryInit(appId);
            if (!steam.IsAvailable) throw new CliException("Steam is not available: " + steam.StatusMessage);
            Out.Step(item == 0 ? "Creating a Workshop item …" : $"Updating Workshop item {item} …");
            var task = ModPublisher.PublishToWorkshopAsync(steam, folder, new WorkshopPublishOptions { ItemId = item, SigningKey = key, ChangeNote = Cli.Opt(args, "--changelog") ?? "" },
                new Progress<WorkshopUploadProgress>(p => Console.Write($"\r  {p.Status,-22} {p.Fraction,6:P0}")));
            while (!task.IsCompleted) { steam.RunCallbacks(); await Task.Delay(50); }
            Console.WriteLine();
            result = await task;
        }
        else throw new CliException("Pick a destination: --modio <modId> or --workshop <appId>.\n" + Usage);

        foreach (var d in result.Diagnostics.Where(d => d.Severity != ModSeverity.Info)) if (d.IsError) Out.Error(d.ToString()); else Out.Warn(d.ToString());
        if (result.Success) { Out.Ok(result.Message); return 0; }
        Out.Error(result.Message);
        return 1;
    }
}
