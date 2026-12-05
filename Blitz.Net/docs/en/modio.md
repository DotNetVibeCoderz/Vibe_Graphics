# mod.io (`Blitz.Net.ModIo`)

## What it is

`Blitz.Net.ModIo` is a client for the [mod.io](https://mod.io) REST API v1. With it you can:

- browse and search mods with filters;
- list a mod's files and download one, with progress reporting and MD5 verification;
- subscribe to and unsubscribe from mods;
- rate mods;
- upload new mod files;
- sign in with an emailed security code, or use an OAuth token you got elsewhere.

It uses `HttpClient` with System.Text.Json source generation, so it is trimming and Native AOT safe.

> **Status:** the client was tested against recorded-style JSON fixtures that follow the documented response shapes.
> It was not tested against the live service, because no API key was available.

## Quick start

```csharp
using Blitz.Net.ModIo;

using var modio = new ModIoClient(new ModIoOptions { GameId = 1234, ApiKey = Environment.GetEnvironmentVariable("MODIO_API_KEY") });

// browse / search (public: API key only)
var page = await modio.GetModsAsync(new ModQuery
{
    Search = "castle", Tags = ["Maps"], Sort = ModSort.MostPopular, Limit = 20,
    Filters = new Dictionary<string, string> { ["date_live-min"] = "1700000000" },   // any raw mod.io filter
});
foreach (var mod in page.Data) Console.WriteLine($"{mod.Name} by {mod.SubmittedBy?.Username} - {mod.Stats?.RatingsDisplayText}");

// download the live file with progress + MD5 verification
var file = page.Data[0].Modfile!;
await modio.DownloadModFileAsync(file, $"mods/{file.Filename}", new Progress<ModDownloadProgress>(p => bar = p.Fraction));

// sign the user in by email code
await modio.RequestEmailCodeAsync("player@example.com");
await modio.ExchangeEmailCodeAsync(codeTheUserTyped);           // stores Options.AccessToken
await modio.SubscribeAsync(page.Data[0].Id);
await modio.RateAsync(page.Data[0].Id, +1);
var mine = await modio.GetSubscriptionsAsync();

// upload a new release of a mod you own
await modio.UploadModFileAsync(myModId, new ModFileUpload { FilePath = "build/castle.zip", Version = "1.2", Changelog = "New gate" });
```

## Key concepts

- **Host.** The default host is the per-game `https://g-{gameId}.modapi.io/v1/` that mod.io recommends. Set
  `BaseUri` to `https://api.mod.io/v1` (the legacy host) or `https://api.test.mod.io/v1` (the test environment).
- **Auth.** Reads add `api_key` to the query string until you have an access token. After that, every request sends
  `Authorization: Bearer <token>`. User actions without a token throw before any request is sent.
- **Filters.** `ModQuery` maps to mod.io's filter syntax:
  - `Search` → `_q`
  - one tag → `tags`; several tags → `tags-in`
  - `NameLike` → `name-lk`
  - `Sort` → `_sort` (for example `-popular`)
  - `Limit` and `Offset` → `_limit` and `_offset`

  Anything else (`-min`, `-max`, `-not`, `-in`...) goes through `Filters` verbatim.
- **Downloads.** The file is streamed to `<dest>.part` while MD5 is computed incrementally. It is moved into place
  only when the hash matches mod.io's `filehash.md5`. On a mismatch the partial file is deleted and
  `ModIoChecksumException` is thrown. Files flagged by mod.io's virus scan are refused. Download links expire:
  `GetModFileAsync` returns a fresh one.
- **Uploads.** The upload is a multipart `POST .../files` with `filedata`, `version`, `changelog`, `active`,
  `metadata_blob` and a locally computed `filehash`. Progress reports bytes sent.
- **Errors.** Non-2xx responses become a `ModIoException` carrying the HTTP status, mod.io's `error_ref`, the message
  and any per-field validation errors. HTTP 429 also fills `RetryAfter`.

## API overview

| Member | Endpoint |
|---|---|
| `RequestEmailCodeAsync(email)` | `POST /oauth/emailrequest` |
| `ExchangeEmailCodeAsync(code)` | `POST /oauth/emailexchange` |
| `GetMeAsync()` | `GET /me` |
| `GetModsAsync(ModQuery)` | `GET /games/{game}/mods` |
| `GetModAsync(id)` | `GET /games/{game}/mods/{mod}` |
| `GetModFilesAsync(id)` / `GetModFileAsync(id, file)` | `GET .../mods/{mod}/files[/{file}]` |
| `GetSubscriptionsAsync()` | `GET /me/subscribed?game_id=` |
| `SubscribeAsync(id)` / `UnsubscribeAsync(id)` | `POST` / `DELETE .../mods/{mod}/subscribe` |
| `RateAsync(id, -1/0/1)` | `POST .../mods/{mod}/ratings` |
| `UploadModFileAsync(id, upload)` | `POST .../mods/{mod}/files` (multipart) |
| `DownloadModFileAsync(file, path, progress)` | `GET download.binary_url`, MD5-verified |
| `Mod`, `ModFile`, `ModStats`, `ModLogo`, `ModTag`, `ModIoUser`, `ModIoPage<T>` | Response models (snake_case JSON) |

## Performance notes

- Responses are deserialized straight from the stream with source-generated metadata, with no reflection.
- Downloads and uploads stream in 80 KB chunks, so whole files are never held in memory.
- Inject your own `HttpClient` (for example from `IHttpClientFactory`) to share connections. The client disposes
  the `HttpClient` only when it created it.

## Limitations

- This is not a full mod.io SDK. Not covered: mod creation and editing, media, comments, dependencies, platform
  token exchange (Steam, Epic...), multipart uploads for files over 500 MB, mod installation management and
  terms-of-use flows. Bring your own token for platform logins.
- The client has not been run against the live API (no key in this environment). If mod.io changes a response
  shape, unknown fields are ignored, but renamed fields would need a model update.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
