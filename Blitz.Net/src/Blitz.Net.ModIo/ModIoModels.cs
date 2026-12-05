using System.Text.Json.Serialization;

namespace Blitz.Net.ModIo;

// Shapes follow the mod.io REST API v1 reference (https://docs.mod.io/restapi/). Unknown fields are ignored, so the
// client keeps working when mod.io adds fields. Dates are UNIX timestamps (seconds).

/// <summary>A page of results: <c>{ data, result_count, result_offset, result_limit, result_total }</c>.</summary>
public sealed class ModIoPage<T>
{
    public List<T> Data { get; set; } = [];
    public int ResultCount { get; set; }
    public int ResultOffset { get; set; }
    public int ResultLimit { get; set; }
    public int ResultTotal { get; set; }
}

/// <summary>A mod profile.</summary>
public sealed class Mod
{
    public long Id { get; set; }
    public long GameId { get; set; }
    public int Status { get; set; }
    public int Visible { get; set; }
    public ModIoUser? SubmittedBy { get; set; }
    public long DateAdded { get; set; }
    public long DateUpdated { get; set; }
    public long DateLive { get; set; }
    public ModLogo? Logo { get; set; }
    public string? HomepageUrl { get; set; }
    public string Name { get; set; } = "";
    public string NameId { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Description { get; set; }
    public string? DescriptionPlaintext { get; set; }
    public string? MetadataBlob { get; set; }
    public string? ProfileUrl { get; set; }
    /// <summary>The current live file (null when the mod has no file yet).</summary>
    public ModFile? Modfile { get; set; }
    public ModStats? Stats { get; set; }
    public List<ModTag> Tags { get; set; } = [];
    public int MaturityOption { get; set; }
}

/// <summary>Mod author / user.</summary>
public sealed class ModIoUser
{
    public long Id { get; set; }
    public string NameId { get; set; } = "";
    public string Username { get; set; } = "";
    public string? ProfileUrl { get; set; }
    public long DateOnline { get; set; }
}

/// <summary>Logo thumbnails.</summary>
public sealed class ModLogo
{
    public string? Filename { get; set; }
    public string? Original { get; set; }
    [JsonPropertyName("thumb_320x180")] public string? Thumb320x180 { get; set; }
    [JsonPropertyName("thumb_640x360")] public string? Thumb640x360 { get; set; }
    [JsonPropertyName("thumb_1280x720")] public string? Thumb1280x720 { get; set; }
}

/// <summary>Popularity and rating statistics.</summary>
public sealed class ModStats
{
    public long ModId { get; set; }
    public int PopularityRankPosition { get; set; }
    public int PopularityRankTotalMods { get; set; }
    public long DownloadsToday { get; set; }
    public long DownloadsTotal { get; set; }
    public long SubscribersTotal { get; set; }
    public int RatingsTotal { get; set; }
    public int RatingsPositive { get; set; }
    public int RatingsNegative { get; set; }
    public int RatingsPercentagePositive { get; set; }
    public double RatingsWeightedAggregate { get; set; }
    public string? RatingsDisplayText { get; set; }
}

/// <summary>A tag.</summary>
public sealed class ModTag
{
    public string Name { get; set; } = "";
    public long DateAdded { get; set; }
}

/// <summary>An uploaded mod file (a release).</summary>
public sealed class ModFile
{
    public long Id { get; set; }
    public long ModId { get; set; }
    public long DateAdded { get; set; }
    public long DateScanned { get; set; }
    /// <summary>0 = not scanned, 1 = scan complete, 2 = in progress, 3 = too large to scan, 4 = not found, 5 = error.</summary>
    public int VirusStatus { get; set; }
    /// <summary>1 when a scan found a threat: never install such a file.</summary>
    public int VirusPositive { get; set; }
    public long Filesize { get; set; }
    public long FilesizeUncompressed { get; set; }
    public ModFileHash? Filehash { get; set; }
    public string Filename { get; set; } = "";
    public string? Version { get; set; }
    public string? Changelog { get; set; }
    public string? MetadataBlob { get; set; }
    public ModDownload? Download { get; set; }
}

/// <summary>File hashes.</summary>
public sealed class ModFileHash
{
    public string? Md5 { get; set; }
}

/// <summary>Download link (it expires: fetch the file again for a fresh one).</summary>
public sealed class ModDownload
{
    public string? BinaryUrl { get; set; }
    public long DateExpires { get; set; }
}

/// <summary>Generic <c>{ code, message }</c> response.</summary>
public sealed class ModIoMessage
{
    public int Code { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>Response of <c>POST /oauth/emailexchange</c>.</summary>
public sealed class ModIoAccessToken
{
    public int Code { get; set; }
    public string AccessToken { get; set; } = "";
    public long DateExpires { get; set; }
}

/// <summary>Error envelope: <c>{ "error": { code, error_ref, message, errors } }</c>.</summary>
internal sealed class ModIoErrorEnvelope
{
    public ModIoErrorBody? Error { get; set; }
}

internal sealed class ModIoErrorBody
{
    public int Code { get; set; }
    public int ErrorRef { get; set; }
    public string Message { get; set; } = "";
    public Dictionary<string, string>? Errors { get; set; }
}

/// <summary>Source-generated serializer metadata: no reflection, so the client is trimming and Native AOT safe.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(ModIoPage<Mod>))]
[JsonSerializable(typeof(ModIoPage<ModFile>))]
[JsonSerializable(typeof(Mod))]
[JsonSerializable(typeof(ModFile))]
[JsonSerializable(typeof(ModIoUser))]
[JsonSerializable(typeof(ModIoMessage))]
[JsonSerializable(typeof(ModIoAccessToken))]
[JsonSerializable(typeof(ModIoErrorEnvelope))]
internal sealed partial class ModIoJsonContext : JsonSerializerContext;
