using Blitz.Net.Content;

namespace Blitz.Net.Cli;

/// <summary><c>blitz assets build|clean|watch [content.json] [-o dir] [--force]</c>: the content pipeline from the command line.</summary>
internal static class Assets
{
    public static int Execute(string[] args)
    {
        if (args.Length == 0)
            throw new CliException("Usage: blitz assets <build|clean|watch> [content.json] [-o <dir>] [--force]");
        string manifest = args.Length > 1 && !args[1].StartsWith('-') ? args[1] : "content.json";
        if (Directory.Exists(manifest)) manifest = Path.Combine(manifest, "content.json");
        if (!File.Exists(manifest))
            throw new CliException($"'{manifest}' not found. Create a content.json (see docs/en/content-pipeline.md).");
        string? output = Cli.Opt(args, "-o");
        return args[0] switch
        {
            "build" => Build(manifest, output, Cli.Has(args, "--force")) ? 0 : 1,
            "clean" => Clean(manifest, output),
            "watch" => Watch(manifest, output),
            _ => throw new CliException($"Unknown assets command '{args[0]}'. Use build, clean or watch."),
        };
    }

    private static bool Build(string manifest, string? output, bool force)
    {
        try
        {
            var r = ContentBuilder.Build(manifest, new ContentBuildOptions
            {
                OutputDirectory = output,
                Force = force,
                Log = m => Out.Step(m),
            });
            foreach (var w in r.Warnings) Out.Warn(w);
            foreach (var removed in r.Removed) Out.Hint($"removed {removed}");
            Out.Ok($"{r.Built.Count} built, {r.Skipped.Count} up to date, {r.Outputs.Count} files in {r.OutputDirectory} ({r.Elapsed.TotalMilliseconds:0} ms)");
            if (!AssetsRuntime.IsAvailable) Out.Hint($"Managed fallbacks in use: {AssetsRuntime.UnavailableReason}");
            return true;
        }
        catch (ContentException e)
        {
            Out.Error(e.Message);
            return false;
        }
    }

    private static int Clean(string manifest, string? output)
    {
        int n = ContentBuilder.Clean(manifest, output);
        Out.Ok($"Removed {n} files.");
        return 0;
    }

    private static int Watch(string manifest, string? output)
    {
        Build(manifest, output, force: false);
        string root = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        string outDir = Path.GetFullPath(output ?? Path.Combine(root, ContentManifest.Load(manifest).Output));
        using var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        var changed = new System.Threading.AutoResetEvent(false);
        void OnChange(object _, FileSystemEventArgs e)
        {
            if (!Path.GetFullPath(e.FullPath).StartsWith(outDir, StringComparison.OrdinalIgnoreCase)) changed.Set();
        }
        watcher.Changed += OnChange; watcher.Created += OnChange; watcher.Deleted += OnChange;
        watcher.Renamed += (s, e) => OnChange(s, e);
        Out.Hint($"Watching {root} (Ctrl+C to stop)...");
        while (true)
        {
            changed.WaitOne();
            // Debounce: editors write files in several steps.
            while (changed.WaitOne(300)) { }
            Build(manifest, output, force: false);
        }
    }
}
