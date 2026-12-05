using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Blitz.Net.Content.MSBuild;

/// <summary>
/// MSBuild task behind <c>build/Blitz.Net.Content.targets</c>: runs <see cref="ContentBuilder.Build"/> and returns
/// every output with a <c>RelativePath</c> metadata (used as the Content link). Runs out of process
/// (TaskHostFactory), so it is not part of the Native AOT surface of this library.
/// </summary>
public sealed class BlitzContentBuild : Microsoft.Build.Utilities.Task
{
    /// <summary>Path of content.json.</summary>
    [Required]
    public string Manifest { get; set; } = "";

    /// <summary>Output folder (usually under obj/).</summary>
    public string? OutputDirectory { get; set; }

    /// <summary>Rebuild everything.</summary>
    public bool Force { get; set; }

    [Output]
    public ITaskItem[] Outputs { get; private set; } = [];

    public override bool Execute()
    {
        try
        {
            var result = ContentBuilder.Build(Manifest, new ContentBuildOptions
            {
                OutputDirectory = OutputDirectory,
                Force = Force,
                Log = m => Log.LogMessage(MessageImportance.Low, "Blitz.Net.Content: " + m),
            });
            foreach (var w in result.Warnings) Log.LogWarning("Blitz.Net.Content: " + w);
            Log.LogMessage(MessageImportance.Normal,
                $"Blitz.Net.Content: {result.Built.Count} built, {result.Skipped.Count} up to date, {result.Removed.Count} removed in {result.Elapsed.TotalMilliseconds:0} ms" +
                (AssetsRuntime.IsAvailable ? "" : $" (managed fallbacks: {AssetsRuntime.UnavailableReason})"));
            Outputs = result.Outputs.Select(o =>
            {
                var item = new TaskItem(Path.Combine(result.OutputDirectory, o));
                item.SetMetadata("RelativePath", o.Replace('/', Path.DirectorySeparatorChar));
                return (ITaskItem)item;
            }).ToArray();
            return true;
        }
        catch (ContentException e)
        {
            Log.LogError("Blitz.Net.Content: " + e.Message);
            return false;
        }
    }
}
