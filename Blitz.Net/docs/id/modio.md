# mod.io (`Blitz.Net.ModIo`)

## Apa ini

`Blitz.Net.ModIo` adalah client untuk REST API v1 [mod.io](https://mod.io). Dengan library ini Anda bisa:

- menjelajah dan mencari mod dengan filter;
- melihat daftar file sebuah mod dan mengunduhnya, lengkap dengan progres dan verifikasi MD5;
- berlangganan dan berhenti berlangganan mod;
- memberi rating;
- mengunggah file mod baru;
- login dengan kode keamanan lewat email, atau memakai token OAuth yang Anda dapatkan dari tempat lain.

Library ini memakai `HttpClient` dan source generation System.Text.Json, sehingga aman untuk trimming dan Native AOT.

> **Status:** sudah diuji dengan fixture JSON yang meniru bentuk respons resmi, tetapi belum diuji terhadap layanan
> live karena tidak ada API key.

## Mulai cepat

```csharp
using var modio = new ModIoClient(new ModIoOptions { GameId = 1234, ApiKey = Environment.GetEnvironmentVariable("MODIO_API_KEY") });

var halaman = await modio.GetModsAsync(new ModQuery { Search = "castle", Tags = ["Maps"], Sort = ModSort.MostPopular });
var file = halaman.Data[0].Modfile!;
await modio.DownloadModFileAsync(file, $"mods/{file.Filename}", new Progress<ModDownloadProgress>(p => bar = p.Fraction));

await modio.RequestEmailCodeAsync("pemain@example.com");
await modio.ExchangeEmailCodeAsync(kodeDariPemain);     // token disimpan di Options.AccessToken
await modio.SubscribeAsync(halaman.Data[0].Id);
await modio.RateAsync(halaman.Data[0].Id, +1);
await modio.UploadModFileAsync(idModSaya, new ModFileUpload { FilePath = "build/castle.zip", Version = "1.2" });
```

## Konsep utama

- **Host.** Default-nya adalah host per game `https://g-{gameId}.modapi.io/v1/`. Isi `BaseUri` untuk memakai
  `https://api.mod.io/v1` atau lingkungan uji `https://api.test.mod.io/v1`.
- **Autentikasi.** Permintaan baca memakai `api_key` di query string. Setelah token tersedia, setiap permintaan
  mengirim `Authorization: Bearer <token>`. Aksi pengguna tanpa token langsung gagal sebelum ada permintaan yang
  dikirim.
- **Filter.** `ModQuery` dipetakan ke sintaks filter mod.io:
  - `Search` → `_q`
  - satu tag → `tags`; beberapa tag → `tags-in`
  - `NameLike` → `name-lk`
  - `Sort` → `_sort`
  - `Limit` dan `Offset` → `_limit` dan `_offset`

  Filter lain bisa dititipkan apa adanya lewat `Filters`.
- **Unduhan.** File ditulis ke `<tujuan>.part` sambil MD5-nya dihitung, lalu baru dipindahkan ke `<tujuan>` bila
  hash-nya cocok dengan `filehash.md5`. Bila tidak cocok, file dihapus dan `ModIoChecksumException` dilempar. File
  yang ditandai virus oleh mod.io ditolak.
- **Unggahan.** Unggahan dikirim sebagai `POST .../files` multipart dengan `filedata`, `version`, `changelog`,
  `active`, dan `filehash` yang dihitung secara lokal.
- **Error.** Respons non-2xx menjadi `ModIoException` yang berisi status HTTP, `error_ref`, pesan, dan error per
  field. Untuk HTTP 429, `RetryAfter` juga diisi.

## Ringkasan API

| Member | Endpoint |
|---|---|
| `RequestEmailCodeAsync` / `ExchangeEmailCodeAsync` | `POST /oauth/emailrequest` / `/oauth/emailexchange` |
| `GetModsAsync`, `GetModAsync` | `GET /games/{game}/mods[/{mod}]` |
| `GetModFilesAsync`, `GetModFileAsync` | `GET .../mods/{mod}/files[/{file}]` |
| `GetSubscriptionsAsync`, `GetMeAsync` | `GET /me/subscribed`, `GET /me` |
| `SubscribeAsync` / `UnsubscribeAsync` | `POST` / `DELETE .../subscribe` |
| `RateAsync` | `POST .../ratings` |
| `UploadModFileAsync` | `POST .../files` (multipart) |
| `DownloadModFileAsync` | Unduhan dengan verifikasi MD5 |

## Catatan performa

- Respons dibaca langsung dari stream dengan metadata hasil source generation, tanpa refleksi.
- Unduhan dan unggahan dialirkan per potongan 80 KB, jadi file tidak pernah dimuat utuh ke memori.

## Keterbatasan

- Ini bukan SDK mod.io lengkap. Belum ada pembuatan dan penyuntingan mod, media, komentar, dependensi, pertukaran
  token platform, maupun unggahan multipart untuk file di atas 500 MB.
- Belum diuji terhadap API live.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
