# Mobile: Android dan iOS (`Blitz.Net.Mobile`, `Blitz.Net.Android`, `Blitz.Net.iOS`)

## Apa ini

Game Blitz.Net bisa berjalan di ponsel dan tablet lewat backend mobile Avalonia, memakai kontrol `BlitzView` yang
sama dengan host desktop. Lapisan mobile terdiri atas tiga paket:

- **`Blitz.Net.Mobile`** (`net10.0` biasa, kompatibel AOT, jalan di mana saja termasuk browser):
  - kontrol sentuh yang digambar dengan `SpriteBatch`: `VirtualJoystick` (tetap atau mengambang, dengan dead zone),
    `TouchButton`, dan `DPad`, semuanya terhubung ke aksi `InputMap` sehingga `Input.IsActionPressed("jump")`
    tetap berfungsi;
  - `GestureRecognizer` untuk ketuk, ketuk dua kali, tekan lama, usap, geser, dan cubit (skala dan rotasi);
  - `ScreenInfo` (inset safe area, kepadatan layar, orientasi) dan `AppLifecycle` (latar belakang/depan, jeda audio).
- **`Blitz.Net.Android`** (`net10.0-android`): `BlitzActivity<TApp>` (layar penuh imersif, layar tetap menyala,
  jeda saat ke latar belakang), `MobileGameView`, dan `AndroidAudioOutput` (`AudioTrack` float berlatensi rendah).
- **`Blitz.Net.iOS`** (`net10.0-ios`): `MobileGameView`, `BlitzIOS.ConfigureForGames()` (layar tetap menyala,
  siklus hidup), dan `AppleAudioOutput` (`AVAudioEngine` + `AVAudioSourceNode`).

`InputState` di core kini mendukung multi-touch. `Input.Touches` berisi setiap jari beserta id, posisi, posisi awal,
delta, dan fasenya. Jari pertama juga menggerakkan mouse, jadi game yang dikendalikan mouse langsung bisa dimainkan
di layar sentuh tanpa perubahan. `BlitzView` meneruskan pointer sentuh Avalonia lengkap dengan id-nya, termasuk
layar sentuh Windows.

![Demo kontrol sentuh](../images/demo-touch.png)

Berjalan di emulator Android (Pixel 6, API 35), build Release:

![Pemilih galeri Android](../images/mobile-android-gallery.png)
![Demo sentuh di Android](../images/mobile-android-touch.png)
![Platformer dengan kontrol sentuh di Android](../images/mobile-android-platformer.png)

## Mulai cepat

Buat proyek dari template. Isinya head Android, head iOS, head desktop untuk uji coba, dan proyek game bersama:

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-mobile -n StarRunner
cd StarRunner
dotnet run --project StarRunner.Desktop                                   # uji dengan mouse
dotnet build StarRunner.Android -t:Run -f net10.0-android                 # perangkat atau emulator
dotnet publish StarRunner.Android -c Release -f net10.0-android -p:AndroidPackageFormat=apk
```

Kontrol sentuh di dalam game:

```csharp
using Blitz.Net.Mobile;

public sealed class MyGame : Game
{
    private TouchControlsOverlay _touch = null!;

    protected override void Initialize()
    {
        _touch = new TouchControlsOverlay();
        _touch.Add(new VirtualJoystick());                                   // menggerakkan MoveVector() dan left/right/up/down
        _touch.Add(new TouchButton("JUMP", "jump") { Anchor = ControlAnchor.BottomRight, Offset = new(80, 80) });
    }

    protected override void Update(in GameTime time)
    {
        _touch.Update(this, time.Total);                                     // paling awal di Update
        var move = Input.MoveVector();                                       // keyboard, gamepad, dan joystick
        if (Input.IsActionPressed("jump")) Jump();
        if (_touch.Gestures.TryGet(GestureType.Swipe, out var swipe)) Dash(swipe.Direction);
        Camera.Zoom *= _touch.Gestures.PinchScale;
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        _touch.Draw(Batch, Framebuffer);                                     // paling akhir di Draw
    }
}
```

Hosting di Android (aplikasi Avalonia single-view):

```csharp
public sealed class App : Avalonia.Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MobileGameView { Game = new MyGame() };
        base.OnFrameworkInitializationCompleted();
    }
}

[Activity(MainLauncher = true, Theme = "@style/BlitzTheme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : BlitzActivity<App> { }
```

Untuk suara, pakai `AndroidAudioOutput.CreateOrFallback(mixer)` atau `AppleAudioOutput.CreateOrFallback(mixer)`.
Keduanya mendaftarkan output ke `MobilePlatform.Lifecycle`, jadi suara berhenti saat aplikasi ke latar belakang dan
menyala lagi saat kembali.

## Konsep utama

- **Fase sentuhan.** Di setiap frame, sebuah jari berada di fase `Began`, `Moved`, `Stationary`, `Ended`, atau
  `Canceled`. Ketukan yang lebih singkat dari satu frame tetap melaporkan `Began`, lalu `Ended` di frame berikutnya,
  jadi tidak ada ketukan yang hilang.
- **Jari yang ditangkap.** Overlay menawarkan setiap jari baru ke kontrol secara berurutan. Kontrol yang menerimanya
  memegang jari itu sampai diangkat. Jari yang tidak diambil kontrol mana pun diteruskan ke pengenal gestur.
- **Injeksi.** Kontrol menekan binding tombol pertama dari aksinya (atau binding gamepad/mouse) lewat
  `InputInjector`, dan joystick juga mengisi stik kiri. Input hasil injeksi baru terlihat di `BeginFrame` berikutnya,
  jadi ada latensi satu frame. Baca `VirtualJoystick.Value` atau `TouchButton.IsDown` langsung kalau satu frame itu
  penting.
- **Dip dan safe area.** Ukuran dan offset memakai satuan dip (piksel independen perangkat). `MobileGameView`
  melaporkan `ScreenInfo.PixelsPerDip` (piksel framebuffer per dip) dan inset safe area dalam piksel framebuffer,
  sehingga ukuran fisik joystick sama di semua ponsel dan tidak pernah tertutup notch. Tata letak dihitung ulang
  setiap frame, jadi rotasi dan perubahan resolusi tidak perlu kode tambahan.
- **Mouse sebagai jari.** Dengan `SimulateTouchWithMouse` (bawaan), tombol kiri mouse berperan sebagai jari (id `-1`)
  saat tidak ada sentuhan asli. Game sentuh jadi bisa dimainkan di desktop dan browser.
- **Siklus hidup.** `BlitzActivity` (Android) dan `BlitzIOS.ConfigureForGames` (iOS) memanggil
  `MobilePlatform.Lifecycle.NotifyEnteredBackground` / `NotifyEnteredForeground`. Setelah itu `MobileGameView`
  berhenti melakukan tick (`BlitzView.IsRunning = false`), melepas input, dan mereset overlay. Output audio yang
  terdaftar ikut berhenti. `MobileGameView` juga mendengarkan `IActivatableLifetime` milik Avalonia.
- **Overlay untuk game apa pun.** `MobileGameView.Overlay` menggambar dan memproses `TouchControlsOverlay` setelah
  setiap tick. Galeri mobile memakainya agar demo yang sudah ada, seperti platformer, bisa dimainkan tanpa mengubah
  kodenya.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `InputState.Touches`, `TouchCount`, `TryGetTouch`, `IsTouchPressed/Released`, `AnyTouchPressed` | Query multi-touch (core) |
| `InputState.TouchDown/Move/Up/Cancel`, `TouchEmulatesMouse` | Sisi host multi-touch (core) |
| `TouchPoint`, `TouchPhase` | Satu jari dalam satu frame (core) |
| `TouchControlsOverlay` | Memegang kontrol dan gestur, membagi jari, menyuntik input, menggambar |
| `VirtualJoystick`, `JoystickMode`, `JoystickMath` | Stik analog (tetap/mengambang, dead zone, aksi digital) |
| `TouchButton` | Tombol bulat yang terikat ke aksi dan/atau tombol keyboard; `IsDown`, `WasPressed`, `WasReleased` |
| `DPad` | Pad 4 atau 8 arah yang menggerakkan aksi arah |
| `GestureRecognizer`, `GestureEvent`, `GestureType`, `GestureSettings` | Ketuk, ketuk dua kali, tekan lama, usap, geser, cubit |
| `TouchCollector` | Mengumpulkan sentuhan plus jari tiruan dari mouse |
| `InputInjector` | Menahan aksi, tombol, dan stik di `InputState` |
| `ScreenInfo`, `SafeAreaInsets`, `ScreenOrientation` | Safe area, kepadatan, dan orientasi dalam piksel framebuffer |
| `AppLifecycle`, `MobilePlatform` | Latar belakang/depan, jeda audio, layanan tingkat proses |
| `MobileGameView` (Android, iOS) | View game layar penuh: inset, kepadatan, siklus hidup, overlay opsional |
| `BlitzActivity<TApp>` (Android) | Basis activity: imersif, layar tetap menyala, siklus hidup |
| `AndroidAudioOutput` (Android) | `AudioTrack` float, mode latensi rendah, `ByteBuffer` direct |
| `BlitzIOS`, `AppleAudioOutput` (iOS) | Layar tetap menyala dan siklus hidup; output `AVAudioEngine` |

## Contoh

- `TouchControlsDemo` (id galeri `touch`, kategori Mobile) berjalan di kedua galeri dan di browser. Sebelum Anda
  menyentuh layar, "hantu" yang sudah diskrip memainkan demonya.
- `samples/Blitz.Net.Mobile.Android` adalah galeri mobile: pemilih berbentuk kartu dengan sepuluh demo yang cocok
  untuk layar sentuh (touch, platformer, animation, particles, lighting, world, physics, ECS, sprites, audio),
  masing-masing dengan kontrol sentuh yang sesuai. Buka demo langsung dengan
  `adb shell am start -n com.gravicode.blitznet.gallery/com.gravicode.blitznet.gallery.MainActivity --es demo touch`.
- `samples/Blitz.Net.Mobile.iOS` adalah aplikasi yang sama untuk iOS. Kode UI-nya dipakai bersama aplikasi Android.

## Catatan performa

- Setiap frame, jalur sentuhan tidak melakukan alokasi: snapshot di `InputState`, overlay, kontrol, gestur, dan
  injector. Sebuah tes memastikan tidak ada byte yang dialokasikan selama 200 frame dalam kondisi stabil.
- `AndroidAudioOutput` merender langsung ke `ByteBuffer` direct, jadi tidak ada salinan dari managed ke Java dan
  tidak ada sampah per blok. `AppleAudioOutput` merender di thread real-time ke buffer yang sudah dialokasikan
  sebelumnya.
- Rendering masih memakai rasterizer CPU. Di emulator Pixel 6 x86_64, build Release menjalankan demo sentuh sekitar
  55–85 FPS dan platformer sekitar 40 FPS. Build Debug hanya sekitar 9 FPS karena berjalan tanpa AOT dan dengan hook
  debugger, jadi selalu ukur performa di build Release. Ponsel arm64 sungguhan biasanya lebih cepat daripada emulator.

## Keterbatasan

- **iOS tidak dijalankan atau di-link di Windows.** Library dan aplikasi iOS bisa dikompilasi di Windows dengan
  `-p:BlitzMobileIos=true`. Linking, penandatanganan, dan menjalankannya butuh macOS dengan Xcode, jadi gunakan job
  CI. Di mesin tanpa workload, proyek mobile dibangun sebagai placeholder `net10.0` kosong, sehingga `Blitz.Net.slnx`
  tetap bisa dibangun di sana.
- **Modul native Rust belum dibangun untuk Android/iOS.** `CreateOrFallback` memilih fisika dan partikel versi
  managed. Semuanya tetap berfungsi, hanya tanpa percepatan dari Rust.
- **Paket dan ukuran APK.** `Blitz.Net.Avalonia` mereferensikan `Avalonia.Desktop`, sehingga backend desktop ikut
  masuk ke aplikasi mobile. Ukuran APK saat ini sekitar 32 MB untuk satu ABI.
- **Event back Avalonia.** Dalam pengujian kami di Android, event ini tidak sampai ke `TopLevel.BackRequested`.
  Sebagai gantinya, galeri mencegat tombol BACK di `Activity.DispatchKeyEvent`, ditambah callback
  `OnBackPressedDispatcher` untuk navigasi gestur.
- **Gestur.** Cubit memakai dua jari bebas pertama. Gestur tidak melihat jari yang sedang dipegang kontrol.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.
