using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Blitz.Net.ModIo;

/// <summary>Configuration of a <see cref="ModIoClient"/>.</summary>
public sealed class ModIoOptions
{
    /// <summary>Your game's id on mod.io.</summary>
    public required long GameId { get; init; }

    /// <summary>The game's API key (from the mod.io dashboard). Needed for public reads and the email login.</summary>
    public string? ApiKey { get; init; }

    /// <summary>An OAuth 2 access token for user actions (subscribe, rate, upload). Can also be set later.</summary>
    public string? AccessToken { get; set; }

    /// <summary>
    /// API root. Default: the per-game host <c>https://g-{GameId}.modapi.io/v1</c> recommended by mod.io; use
    /// <c>https://api.mod.io/v1</c> for the legacy global host or <c>https://api.test.mod.io/v1</c> for the test environment.
    /// </summary>
    public Uri? BaseUri { get; init; }

    internal Uri ResolvedBase => BaseUri ?? new Uri($"https://g-{GameId.ToString(CultureInfo.InvariantCulture)}.modapi.io/v1/");
}

/// <summary>Sort orders for <see cref="ModQuery"/>.</summary>
public enum ModSort
{
    /// <summary>Server default.</summary>
    Default,
    Newest,
    RecentlyUpdated,
    MostPopular,
    MostDownloaded,
    MostSubscribed,
    HighestRated,
    Name,
}

/// <summary>Search parameters for <see cref="ModIoClient.GetModsAsync"/>. Translated to mod.io filter syntax.</summary>
public sealed class ModQuery
{
    /// <summary>Full-text search (<c>_q</c>).</summary>
    public string? Search { get; init; }
    /// <summary>Tag filter: one tag means "has this tag" (<c>tags</c>); several mean "has any of them" (<c>tags-in</c>).</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>Name wildcard (<c>name-lk</c>, use <c>*</c> as wildcard).</summary>
    public string? NameLike { get; init; }
    /// <summary>Only mods by this user id.</summary>
    public long? SubmittedBy { get; init; }
    public ModSort Sort { get; init; }
    /// <summary>Page size (1-100).</summary>
    public int Limit { get; init; } = 20;
    public int Offset { get; init; }
    /// <summary>Raw extra filters passed through verbatim (e.g. <c>["date_live-min"] = "1700000000"</c>).</summary>
    public IReadOnlyDictionary<string, string> Filters { get; init; } = new Dictionary<string, string>();

    internal string ToQueryString()
    {
        var q = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrWhiteSpace(Search)) q.Add(new("_q", Search));
        if (Tags.Count == 1) q.Add(new("tags", Tags[0]));
        else if (Tags.Count > 1) q.Add(new("tags-in", string.Join(',', Tags)));
        if (!string.IsNullOrWhiteSpace(NameLike)) q.Add(new("name-lk", NameLike));
        if (SubmittedBy is { } by) q.Add(new("submitted_by", by.ToString(CultureInfo.InvariantCulture)));
        string? sort = Sort switch
        {
            ModSort.Newest => "-date_live",
            ModSort.RecentlyUpdated => "-date_updated",
            ModSort.MostPopular => "-popular",
            ModSort.MostDownloaded => "-downloads_total",
            ModSort.MostSubscribed => "-subscribers_total",
            ModSort.HighestRated => "-ratings_weighted_aggregate",
            ModSort.Name => "name",
            _ => null,
        };
        if (sort is not null) q.Add(new("_sort", sort));
        q.Add(new("_limit", Math.Clamp(Limit, 1, 100).ToString(CultureInfo.InvariantCulture)));
        if (Offset > 0) q.Add(new("_offset", Offset.ToString(CultureInfo.InvariantCulture)));
        foreach (var (k, v) in Filters) q.Add(new(k, v));
        return ModIoClient.Encode(q);
    }
}

/// <summary>Download progress.</summary>
public readonly record struct ModDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double Fraction => TotalBytes is > 0 ? (double)BytesReceived / TotalBytes.Value : 0;
}

/// <summary>Upload request for <see cref="ModIoClient.UploadModFileAsync"/>.</summary>
public sealed class ModFileUpload
{
    /// <summary>Path of the archive to upload (mod.io expects a .zip).</summary>
    public required string FilePath { get; init; }
    public string? Version { get; init; }
    public string? Changelog { get; init; }
    /// <summary>Make this the live file (default true).</summary>
    public bool Active { get; init; } = true;
    public string? MetadataBlob { get; init; }
}

/// <summary>An API error reported by mod.io (<c>error.code</c>, <c>error.error_ref</c>, <c>error.message</c>).</summary>
public class ModIoException : Exception
{
    public ModIoException(HttpStatusCode status, int errorRef, string message, IReadOnlyDictionary<string, string>? fieldErrors = null, TimeSpan? retryAfter = null)
        : base(message)
    {
        Status = status; ErrorRef = errorRef; FieldErrors = fieldErrors ?? new Dictionary<string, string>(); RetryAfter = retryAfter;
    }

    public HttpStatusCode Status { get; }
    /// <summary>mod.io's numeric error reference (see the API docs' error list).</summary>
    public int ErrorRef { get; }
    /// <summary>Per-field validation errors.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; }
    /// <summary>For 429 responses: how long to wait.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>A downloaded file did not match the MD5 that mod.io published; the partial file was deleted.</summary>
public sealed class ModIoChecksumException(string expected, string actual)
    : ModIoException(HttpStatusCode.OK, 0, $"MD5 mismatch: expected {expected}, got {actual}.")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

/// <summary>
/// mod.io REST API v1 client. Public reads use the API key; user actions need an OAuth token from
/// <see cref="RequestEmailCodeAsync"/> + <see cref="ExchangeEmailCodeAsync"/> or from a platform login (Steam, Epic...)
/// done elsewhere and set in <see cref="ModIoOptions.AccessToken"/>.
/// </summary>
/// <example>
/// <code>
/// using var modio = new ModIoClient(new ModIoOptions { GameId = 1234, ApiKey = key });
/// var page = await modio.GetModsAsync(new ModQuery { Search = "castle", Tags = ["Maps"], Sort = ModSort.MostPopular });
/// var mod = page.Data[0];
/// await modio.DownloadModFileAsync(mod.Modfile!, "mods/castle.zip", new Progress&lt;ModDownloadProgress&gt;(p => bar = p.Fraction));
/// </code>
/// </example>
public sealed class ModIoClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    /// <param name="options">Game id, keys and host.</param>
    /// <param name="httpClient">Optional client (inject a handler for tests or proxies). Owned only when null.</param>
    public ModIoClient(ModIoOptions options, HttpClient? httpClient = null)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient();
        Base = options.ResolvedBase.AbsoluteUri.EndsWith('/') ? options.ResolvedBase : new Uri(options.ResolvedBase.AbsoluteUri + "/");
    }

    public ModIoOptions Options { get; }

    /// <summary>API root in use.</summary>
    public Uri Base { get; }

    private string Game => Options.GameId.ToString(CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- auth

    /// <summary>Emails a 5-digit security code to the user (<c>POST /oauth/emailrequest</c>).</summary>
    public Task<ModIoMessage> RequestEmailCodeAsync(string email, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, "oauth/emailrequest", Form(("api_key", RequireApiKey()), ("email", email)), ModIoJsonContext.Default.ModIoMessage, auth: false, ct);

    /// <summary>
    /// Exchanges the emailed code for an access token (<c>POST /oauth/emailexchange</c>) and stores it in
    /// <see cref="ModIoOptions.AccessToken"/>.
    /// </summary>
    public async Task<ModIoAccessToken> ExchangeEmailCodeAsync(string securityCode, CancellationToken ct = default)
    {
        var token = await SendAsync(HttpMethod.Post, "oauth/emailexchange", Form(("api_key", RequireApiKey()), ("security_code", securityCode)),
            ModIoJsonContext.Default.ModIoAccessToken, auth: false, ct).ConfigureAwait(false);
        Options.AccessToken = token.AccessToken;
        return token;
    }

    /// <summary>The authenticated user (<c>GET /me</c>).</summary>
    public Task<ModIoUser> GetMeAsync(CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, "me", null, ModIoJsonContext.Default.ModIoUser, auth: true, ct);

    // ---------------------------------------------------------------- browse

    /// <summary>Browses or searches the game's mods (<c>GET /games/{game}/mods</c>).</summary>
    public Task<ModIoPage<Mod>> GetModsAsync(ModQuery? query = null, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"games/{Game}/mods?{(query ?? new ModQuery()).ToQueryString()}", null, ModIoJsonContext.Default.ModIoPageMod, auth: false, ct);

    /// <summary>One mod (<c>GET /games/{game}/mods/{mod}</c>).</summary>
    public Task<Mod> GetModAsync(long modId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"games/{Game}/mods/{Id(modId)}", null, ModIoJsonContext.Default.Mod, auth: false, ct);

    /// <summary>The mod's files, newest first (<c>GET /games/{game}/mods/{mod}/files</c>).</summary>
    public Task<ModIoPage<ModFile>> GetModFilesAsync(long modId, int limit = 20, int offset = 0, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"games/{Game}/mods/{Id(modId)}/files?_sort=-date_added&_limit={Math.Clamp(limit, 1, 100)}&_offset={Math.Max(0, offset)}",
            null, ModIoJsonContext.Default.ModIoPageModFile, auth: false, ct);

    /// <summary>One file (<c>GET /games/{game}/mods/{mod}/files/{file}</c>). Use it to refresh an expired download link.</summary>
    public Task<ModFile> GetModFileAsync(long modId, long fileId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"games/{Game}/mods/{Id(modId)}/files/{Id(fileId)}", null, ModIoJsonContext.Default.ModFile, auth: false, ct);

    /// <summary>The user's subscriptions for this game (<c>GET /me/subscribed?game_id=</c>).</summary>
    public Task<ModIoPage<Mod>> GetSubscriptionsAsync(int limit = 100, int offset = 0, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"me/subscribed?game_id={Game}&_limit={Math.Clamp(limit, 1, 100)}&_offset={Math.Max(0, offset)}",
            null, ModIoJsonContext.Default.ModIoPageMod, auth: true, ct);

    // ---------------------------------------------------------------- user actions

    /// <summary>Subscribes the user (<c>POST /games/{game}/mods/{mod}/subscribe</c>); returns the mod.</summary>
    public Task<Mod> SubscribeAsync(long modId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, $"games/{Game}/mods/{Id(modId)}/subscribe", Form(), ModIoJsonContext.Default.Mod, auth: true, ct);

    /// <summary>Unsubscribes the user (<c>DELETE /games/{game}/mods/{mod}/subscribe</c>, 204 No Content).</summary>
    public Task UnsubscribeAsync(long modId, CancellationToken ct = default)
        => SendNoContentAsync(HttpMethod.Delete, $"games/{Game}/mods/{Id(modId)}/subscribe", ct);

    /// <summary>Rates a mod: +1 positive, -1 negative, 0 removes the rating (<c>POST .../ratings</c>).</summary>
    public Task<ModIoMessage> RateAsync(long modId, int rating, CancellationToken ct = default)
    {
        if (rating is < -1 or > 1) throw new ArgumentOutOfRangeException(nameof(rating), "Rating must be -1, 0 or 1.");
        return SendAsync(HttpMethod.Post, $"games/{Game}/mods/{Id(modId)}/ratings", Form(("rating", rating.ToString(CultureInfo.InvariantCulture))),
            ModIoJsonContext.Default.ModIoMessage, auth: true, ct);
    }

    /// <summary>
    /// Uploads a new file to a mod you own (<c>POST /games/{game}/mods/{mod}/files</c>, multipart). The MD5 is computed
    /// locally and sent as <c>filehash</c> so mod.io can reject a corrupted upload.
    /// </summary>
    public async Task<ModFile> UploadModFileAsync(long modId, ModFileUpload upload, IProgress<ModDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        if (!File.Exists(upload.FilePath)) throw new FileNotFoundException("Mod archive not found.", upload.FilePath);
        string md5;
        await using (var hashStream = File.OpenRead(upload.FilePath))
            md5 = Convert.ToHexStringLower(await MD5.HashDataAsync(hashStream, ct).ConfigureAwait(false));

        using var content = new MultipartFormDataContent();
        var file = File.OpenRead(upload.FilePath);
        var fileContent = new ProgressStreamContent(file, progress);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Add(fileContent, "filedata", Path.GetFileName(upload.FilePath));
        if (upload.Version is { } v) content.Add(new StringContent(v), "version");
        if (upload.Changelog is { } c) content.Add(new StringContent(c), "changelog");
        content.Add(new StringContent(upload.Active ? "true" : "false"), "active");
        content.Add(new StringContent(md5), "filehash");
        if (upload.MetadataBlob is { } m) content.Add(new StringContent(m), "metadata_blob");
        return await SendAsync(HttpMethod.Post, $"games/{Game}/mods/{Id(modId)}/files", content, ModIoJsonContext.Default.ModFile, auth: true, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- download

    /// <summary>
    /// Downloads a mod file to <paramref name="destinationPath"/>, reporting progress and verifying the MD5 published by
    /// mod.io. The file is written to a temporary name and moved into place only when the hash matches; on mismatch it is
    /// deleted and <see cref="ModIoChecksumException"/> is thrown. Files flagged by the virus scan are refused.
    /// </summary>
    public async Task<string> DownloadModFileAsync(ModFile file, string destinationPath, IProgress<ModDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.VirusPositive != 0) throw new ModIoException(HttpStatusCode.OK, 0, $"File {file.Id} was flagged by mod.io's virus scan; refusing to download.");
        string url = file.Download?.BinaryUrl ?? throw new ModIoException(HttpStatusCode.OK, 0, $"File {file.Id} has no download link (fetch it again with GetModFileAsync).");
        var dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = destinationPath + ".part";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddAuth(request, auth: false); // downloads of public mods need no token, but it does no harm for hidden ones
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) await ThrowFor(response, ct).ConfigureAwait(false);
        long? total = response.Content.Headers.ContentLength ?? (file.Filesize > 0 ? file.Filesize : null);

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                md5.AppendData(buffer, 0, n);
                await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                received += n;
                progress?.Report(new ModDownloadProgress(received, total));
            }
        }
        string actual = Convert.ToHexStringLower(md5.GetHashAndReset());
        string? expected = file.Filehash?.Md5;
        if (!string.IsNullOrEmpty(expected) && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(temp);
            throw new ModIoChecksumException(expected, actual);
        }
        File.Move(temp, destinationPath, overwrite: true);
        return destinationPath;
    }

    // ---------------------------------------------------------------- plumbing

    private string RequireApiKey() => Options.ApiKey ?? throw new InvalidOperationException("This call needs ModIoOptions.ApiKey.");

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields)
        => new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    internal static string Encode(IEnumerable<KeyValuePair<string, string>> pairs)
        => string.Join('&', pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));

    private void AddAuth(HttpRequestMessage request, bool auth)
    {
        if (Options.AccessToken is { Length: > 0 } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        else if (auth) throw new InvalidOperationException("This call needs a user access token (ModIoOptions.AccessToken); log in with RequestEmailCodeAsync/ExchangeEmailCodeAsync first.");
    }

    private Uri BuildUri(string relative, bool withApiKey)
    {
        var uri = new Uri(Base, relative);
        if (!withApiKey || Options.ApiKey is null) return uri;
        var sep = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return new Uri(uri.AbsoluteUri + sep + "api_key=" + Uri.EscapeDataString(Options.ApiKey));
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string relative, HttpContent? content, JsonTypeInfo<T> type, bool auth, CancellationToken ct)
    {
        // Reads authenticate with the token when we have one (it sees hidden/own mods), else with the api_key.
        bool useKey = method == HttpMethod.Get && Options.AccessToken is null;
        using var request = new HttpRequestMessage(method, BuildUri(relative, useKey)) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        AddAuth(request, auth);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) await ThrowFor(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false)
            ?? throw new ModIoException(response.StatusCode, 0, "Empty response.");
    }

    private async Task SendNoContentAsync(HttpMethod method, string relative, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, BuildUri(relative, false));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        AddAuth(request, auth: true);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) await ThrowFor(response, ct).ConfigureAwait(false);
    }

    private static async Task ThrowFor(HttpResponseMessage response, CancellationToken ct)
    {
        string body = response.Content is null ? "" : await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        TimeSpan? retry = response.Headers.RetryAfter?.Delta;
        if (retry is null && response.Headers.TryGetValues("retry-after", out var values) && int.TryParse(values.FirstOrDefault(), out int secs)) retry = TimeSpan.FromSeconds(secs);
        ModIoErrorBody? error = null;
        try { error = JsonSerializer.Deserialize(body, ModIoJsonContext.Default.ModIoErrorEnvelope)?.Error; }
        catch (JsonException) { }
        throw new ModIoException(response.StatusCode, error?.ErrorRef ?? 0,
            error?.Message is { Length: > 0 } m ? m : $"mod.io request failed with HTTP {(int)response.StatusCode}.", error?.Errors, retry);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    /// <summary>Stream content that reports how much has been sent.</summary>
    private sealed class ProgressStreamContent(Stream stream, IProgress<ModDownloadProgress>? progress) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream target, TransportContext? context)
        {
            var buffer = new byte[81920];
            long sent = 0, total = stream.CanSeek ? stream.Length : -1;
            int n;
            while ((n = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
                sent += n;
                progress?.Report(new ModDownloadProgress(sent, total >= 0 ? total : null));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = stream.CanSeek ? stream.Length : -1;
            return stream.CanSeek;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) stream.Dispose();
            base.Dispose(disposing);
        }
    }
}
