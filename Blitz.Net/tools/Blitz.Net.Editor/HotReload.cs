using System.Diagnostics;
using Avalonia.Threading;
using Blitz.Net.Diagnostics;

namespace Blitz.Net.Editor.App;

/// <summary>
/// Two halves of "hot reload" in the editor:
/// <list type="bullet">
/// <item><b>Code:</b> runs <c>dotnet watch run</c> for the project's game .csproj and streams its output to the
/// console. .NET Hot Reload patches method bodies of the running game; scenes and node state stay alive.</item>
/// <item><b>Scenes:</b> watches the project's <c>*.scene.json</c> files and reports open documents whose file
/// changed on disk, so the editor can offer "Reload from disk".</item>
/// </list>
/// </summary>
internal sealed class HotReloadService : IDisposable
{
    private readonly EditorContext _ctx;
    private Process? _watch;
    private FileSystemWatcher? _files;

    public HotReloadService(EditorContext ctx)
    {
        _ctx = ctx;
        ctx.ProjectChanged += WatchProject;
        WatchProject();
    }

    public bool IsWatching => _watch is { HasExited: false };
    public event Action? StateChanged;
    /// <summary>Raised on the UI thread with a document whose file changed on disk.</summary>
    public event Action<SceneDocument>? DocumentChangedOnDisk;

    private void WatchProject()
    {
        _files?.Dispose();
        _files = null;
        if (_ctx.Project is not { } p) return;
        _files = new FileSystemWatcher(p.Root, "*.json") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName, EnableRaisingEvents = true };
        _files.Changed += (_, e) => Dispatcher.UIThread.Post(() => Check(e.FullPath), DispatcherPriority.Background);
    }

    private void Check(string path)
    {
        foreach (var doc in _ctx.Documents)
            if (doc.FilePath != null && string.Equals(Path.GetFullPath(doc.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) && doc.HasChangedOnDisk())
                DocumentChangedOnDisk?.Invoke(doc);
    }

    /// <summary>The game project to watch: <c>gameProject</c> from blitz.project.json, else the first .csproj in or one level below the project folder.</summary>
    public static string? FindGameProject(EditorProject p)
    {
        if (p.Settings.GameProject is { } gp) return p.GetFullPath(gp);
        var top = Directory.EnumerateFiles(p.Root, "*.csproj").FirstOrDefault();
        if (top != null) return top;
        foreach (var d in Directory.EnumerateDirectories(p.Root))
            if (Directory.EnumerateFiles(d, "*.csproj").FirstOrDefault() is { } f) return f;
        return null;
    }

    public void Start()
    {
        if (IsWatching || _ctx.Project is not { } project) return;
        var csproj = FindGameProject(project);
        if (csproj == null || !File.Exists(csproj))
        {
            Log.Warn("No game .csproj found. Set \"gameProject\" in blitz.project.json to use dotnet watch.", "watch");
            return;
        }
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(csproj)!,
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "watch", "--project", csproj, "run", "--non-interactive" }) psi.ArgumentList.Add(a);
        psi.Environment["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1";
        psi.Environment["DOTNET_WATCH_RESTART_ON_RUDE_EDIT"] = "true";
        try
        {
            _watch = Process.Start(psi);
            if (_watch == null) return;
            _watch.EnableRaisingEvents = true;
            _watch.OutputDataReceived += (_, e) => Forward(e.Data, false);
            _watch.ErrorDataReceived += (_, e) => Forward(e.Data, true);
            _watch.Exited += (_, _) => Dispatcher.UIThread.Post(() => { Log.Info("dotnet watch exited.", "watch"); StateChanged?.Invoke(); });
            _watch.BeginOutputReadLine();
            _watch.BeginErrorReadLine();
            Log.Info($"dotnet watch run --project {Path.GetFileName(csproj)}", "watch");
        }
        catch (Exception ex) { Log.Error($"Could not start dotnet watch: {ex.Message}", "watch"); }
        StateChanged?.Invoke();
    }

    private static void Forward(string? line, bool stderr)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var level = stderr || line.Contains(" error ", StringComparison.OrdinalIgnoreCase) || line.Contains("error CS", StringComparison.Ordinal) ? LogLevel.Error
            : line.Contains("warn", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning : LogLevel.Info;
        Log.Write(level, "watch", line.Trim());
    }

    public void Stop()
    {
        if (_watch == null) return;
        try { if (!_watch.HasExited) _watch.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _watch.Dispose();
        _watch = null;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        Stop();
        _files?.Dispose();
    }
}
