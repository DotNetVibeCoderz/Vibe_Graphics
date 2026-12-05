namespace Blitz.Net.Modding;

/// <summary>How bad a <see cref="ModDiagnostic"/> is.</summary>
public enum ModSeverity : byte
{
    /// <summary>Informational.</summary>
    Info,
    /// <summary>The mod loads, but something deserves attention (unsigned, a file conflict, an ignored hint).</summary>
    Warning,
    /// <summary>The mod does not load (or was disabled).</summary>
    Error,
}

/// <summary>
/// One finding about a mod: manifest validation, dependency resolution, signatures, sandbox checks, conflicts and
/// runtime faults all report through this type so a mod manager UI can list them in one place.
/// </summary>
/// <param name="Severity">How bad it is.</param>
/// <param name="Code">Stable code (see <see cref="ModCodes"/>), for docs and filtering.</param>
/// <param name="ModId">The mod it concerns, or null for global findings.</param>
/// <param name="Message">Human-readable explanation, written for mod authors and players.</param>
public sealed record ModDiagnostic(ModSeverity Severity, string Code, string? ModId, string Message)
{
    /// <summary>True for errors.</summary>
    public bool IsError => Severity == ModSeverity.Error;

    /// <inheritdoc/>
    public override string ToString() => $"{Severity.ToString().ToLowerInvariant()} {Code}{(ModId != null ? " [" + ModId + "]" : "")}: {Message}";

    internal static ModDiagnostic Error(string code, string? mod, string message) => new(ModSeverity.Error, code, mod, message);
    internal static ModDiagnostic Warn(string code, string? mod, string message) => new(ModSeverity.Warning, code, mod, message);
    internal static ModDiagnostic Info(string code, string? mod, string message) => new(ModSeverity.Info, code, mod, message);
}

/// <summary>Diagnostic codes. Documented in <c>docs/en/modding.md</c>.</summary>
public static class ModCodes
{
    /// <summary>mod.json missing or not valid JSON.</summary>
    public const string ManifestUnreadable = "MOD001";
    /// <summary>A required field is missing.</summary>
    public const string MissingField = "MOD002";
    /// <summary>The id is not a valid mod id.</summary>
    public const string InvalidId = "MOD003";
    /// <summary>A version is not semver.</summary>
    public const string InvalidVersion = "MOD004";
    /// <summary>A version range does not parse.</summary>
    public const string InvalidRange = "MOD005";
    /// <summary>A field has the wrong JSON type.</summary>
    public const string WrongType = "MOD006";
    /// <summary>An unknown permission was requested (warning).</summary>
    public const string UnknownPermission = "MOD007";
    /// <summary>A path is absolute or escapes the mod folder.</summary>
    public const string InvalidPath = "MOD008";
    /// <summary>An unknown top-level field (typo?) (warning).</summary>
    public const string UnknownField = "MOD009";
    /// <summary>Two mods share an id.</summary>
    public const string DuplicateId = "MOD010";
    /// <summary>The mod is for another game.</summary>
    public const string WrongGame = "MOD011";
    /// <summary>The engine (or game) version is outside the mod's range.</summary>
    public const string EngineIncompatible = "MOD012";
    /// <summary>A required dependency is not installed or not enabled.</summary>
    public const string MissingDependency = "MOD013";
    /// <summary>A dependency is installed in a version outside the range.</summary>
    public const string IncompatibleDependency = "MOD014";
    /// <summary>A dependency failed to load, so this mod cannot either.</summary>
    public const string DependencyFailed = "MOD015";
    /// <summary>Dependencies form a cycle.</summary>
    public const string DependencyCycle = "MOD016";
    /// <summary>A loadBefore/loadAfter hint contradicts the dependencies or other hints and was ignored (warning).</summary>
    public const string HintIgnored = "MOD017";
    /// <summary>A mod depends on itself.</summary>
    public const string SelfDependency = "MOD018";
    /// <summary>The mod is unsigned (warning, or error when signatures are required).</summary>
    public const string Unsigned = "MOD020";
    /// <summary>The signature or a file hash does not match.</summary>
    public const string BadSignature = "MOD021";
    /// <summary>Validly signed, but by a key the game does not trust.</summary>
    public const string UntrustedSigner = "MOD022";
    /// <summary>Signatures cannot be checked on this platform (browser) (warning).</summary>
    public const string SignatureUnavailable = "MOD023";
    /// <summary>Signed by a trusted key (info).</summary>
    public const string Signed = "MOD024";
    /// <summary>A script uses a node its permissions do not grant.</summary>
    public const string PermissionDenied = "MOD030";
    /// <summary>The mod requests a permission the game does not grant to mods.</summary>
    public const string PermissionNotGrantable = "MOD031";
    /// <summary>A script failed to load or has graph errors.</summary>
    public const string ScriptError = "MOD032";
    /// <summary>A script exceeded an execution, spawn or memory budget; the mod was disabled.</summary>
    public const string BudgetExceeded = "MOD033";
    /// <summary>A script threw at run time; the mod was disabled.</summary>
    public const string ScriptFault = "MOD034";
    /// <summary>Two mods replace the same file (warning; the later one in load order wins).</summary>
    public const string FileConflict = "MOD040";
    /// <summary>A mod tried to replace a file the game locks against mods.</summary>
    public const string LockedFile = "MOD041";
    /// <summary>A merge patch could not be applied.</summary>
    public const string PatchFailed = "MOD042";
    /// <summary>The mod has an assembly plugin but this game cannot load plugins (Native AOT, browser, or no loader).</summary>
    public const string PluginUnsupported = "MOD050";
    /// <summary>The plugin assembly failed to load or threw in a lifecycle method.</summary>
    public const string PluginFailed = "MOD051";
    /// <summary>A mod.io or Workshop item could not be fetched or extracted.</summary>
    public const string SourceFailed = "MOD060";
    /// <summary>A newer version is available (info).</summary>
    public const string UpdateAvailable = "MOD061";
}
