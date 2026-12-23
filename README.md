# Surability Launcher

Mod manager + launcher Valheim khusus grup server **Surability**. Satu file `.exe`, tanpa installer, tanpa login. Pengganti r2modman + file `.r2z` + zip plugin manual.

- Profil terpisah di `Documents\Surability-Valheim\profiles\<Profil>\`. Folder Valheim di Steam tetap bersih: launcher tidak menyalin apa pun ke sana.
- **Sync**: samakan mod di PC-mu dengan daftar resmi server (manifest), satu klik.
- **Main Surability**: shortcut desktop yang membuka launcher dengan profilmu dan langsung cek update. Main lewat tombol **▶ Main Surability**.
- **Notifikasi update**: manifest baru, plugin custom, versi baru di Thunderstore, dan versi launcher baru. Dicek saat dibuka dan tiap 30 menit.
- Pasang plugin tambahan cukup drag & drop `.zip`/`.dll`.
- Cek log setelah main: plugin mana yang termuat, gagal, atau error.

## Unduh

Ambil `SurabilityLauncher-win-x64.exe` dari halaman **[Releases](https://github.com/mfsuada/surability-launcher/releases/latest)**. Windows 10/11 64-bit.

Simpan di folder tetap, misalnya `Documents\Surability-Launcher\` (jangan di Downloads kalau sering dibersihkan, karena shortcut menunjuk ke file ini).

> Windows SmartScreen bisa bilang "Windows protected your PC" karena exe ini belum ditandatangani. Klik **More info → Run anyway**.
>
> Di Windows 11 dengan **Smart App Control** aktif, exe yang belum ditandatangani bisa diblokir ("An Application Control policy has blocked this file"). Biasanya ini hanya terjadi saat pertama dibuka setelah diunduh: tunggu sebentar lalu buka lagi. Kalau tetap diblokir, unduh ulang ke folder lain atau kabari admin (solusi permanen = exe bertanda tangan).

## Pertama kali

1. Pastikan **Steam sudah jalan** dan Valheim sudah terpasang.
2. Buka `SurabilityLauncher-win-x64.exe`.
3. Buka tab **Pengaturan**: folder Valheim dan `steam.exe` biasanya sudah terdeteksi otomatis. Kalau kosong, klik **Deteksi otomatis** atau **Pilih…**, lalu **Simpan pengaturan**.
4. Klik **Sync** di kanan atas. Muncul preview daftar yang akan dipasang, klik **Terapkan Sync**. Path of Valheiman ±180 MB, total unduhan pertama bisa beberapa ratus MB, tunggu sampai selesai.
5. Klik **▶ Main Surability**. Kalau Steam belum jalan, launcher membukanya dulu (tunggu sampai login). Valheim lalu dibuka dengan mod dari profilmu. Join server Surability seperti biasa.

## Shortcut "Main Surability"

Tab **Profil → Buat shortcut Main (profil aktif)** membuat `Main Surability.lnk` di desktop (target: `SurabilityLauncher-win-x64.exe --profile "Surability"`). Klik shortcut = launcher terbuka dengan profil itu dan langsung cek update. Kalau ada banner update, klik **Sync** dulu, lalu **▶ Main Surability**. Game hanya jalan lewat tombol **Main**.

- Shortcut lama (v0.1.0/v0.1.1) masih pakai `--play` = langsung Sync lalu main. Buat ulang shortcut-nya kalau mau perilaku baru.
- Mau tetap sekali klik langsung main? Ubah target shortcut ke `... --play "Surability"`.
- Kalau profil di shortcut sudah tidak ada, launcher tetap terbuka (profil aktif) dengan peringatan oranye di atas.
- Kalau exe dipindah ke folder lain, buat ulang shortcut-nya.

## Notifikasi update

Dicek otomatis saat launcher dibuka dan tiap 30 menit selama terbuka. Tombol **Cek update** mengecek ulang sekarang (tanpa cache); angka oranye di tombol itu = jumlah hal yang perlu dilihat. Kalau internet putus, baris kecil di kanan bawah menulis `Cek update gagal: …` dan launcher tetap jalan.

- **Manifest baru** (banner oranye di atas): "Manifest rN tersedia — profil masih rM", catatan admin, daftar perubahan (mod yang di-update, plugin custom seperti PovEpicRings/PovLevelStars, config wajib, mod yang dikeluarkan dari manifest) dan tombol **Sync**.
- **Thunderstore**: semua mod Thunderstore di profilmu dibandingkan dengan versi terbaru di Thunderstore.
  - Mod dari manifest tetap di versi manifest (= versi server; server menolak versi lain). Muncul info "versi baru ada di Thunderstore, menunggu admin update server", tanpa tombol update.
  - Mod tambahanmu (di luar manifest) punya tombol **Update**: satu mod, dengan konfirmasi, tidak pernah otomatis. Tutup Valheim dulu.
  - Mode admin: mod manifest juga punya tombol **Update** (plus **Update semua**), tapi hanya memasang versi baru di profil admin. Teman baru dapat setelah admin update server dan publish manifest (lihat [Untuk admin](#untuk-admin)).
- **Launcher baru**: banner biru "Launcher vX tersedia" dengan tombol **Unduh** (buka unduhan exe di browser). Tutup launcher, ganti file exe lama dengan yang baru (nama file sama), buka lagi.
- **Main** saat profil belum di-Sync ke manifest terbaru: muncul peringatan "Manifest belum di-sync (profil rM, manifest rN)" dengan pilihan **Sync dulu / Tetap main / Batal**.

Hasil cek Thunderstore dan GitHub disimpan 30 menit di `cache\update-check.json` supaya buka-tutup launcher tidak membebani server. Kalau `cache\thunderstore-index.json` (dari tab **Cari mod**) masih kurang dari sehari, versi diambil dari situ; selain itu satu request per mod ke API Thunderstore.

## Sync dan badge "Ada update"

- Admin mempublish daftar mod resmi (manifest). Saat aplikasi dibuka atau klik **Cek update**, aplikasi membandingkan profilmu dengan manifest. Badge merah **Ada update rN** muncul kalau ada revisi baru.
- **Sync** memasang mod yang kurang, mengganti versi yang beda, mengaktifkan yang mati, dan menerapkan config wajib. Selalu ada preview sebelum diterapkan.
- Mod tambahan milikmu ada di grup **Di luar manifest**. Sync **tidak pernah** menghapus atau menonaktifkannya. Hapus manual dengan tombol **Hapus** (ada konfirmasi).
- Config mode `force` (mis. config Path of Valheiman) ditimpa tiap Sync; config lamamu dicadangkan sekali sebagai `<file>.bak-<waktu>`.
- Tanpa internet aplikasi tetap jalan dengan manifest terakhir yang tersimpan.

## Pasang plugin tambahan

Tarik file `.zip` atau `.dll` ke jendela aplikasi, atau klik **Pasang file…** di tab **Mod**. Aplikasi menaruhnya di `BepInEx\plugins\<Nama>\` dengan struktur yang benar:

| Isi file | Hasil |
|---|---|
| Zip format Thunderstore (`manifest.json`, `plugins/…`) | `BepInEx\plugins\<nama dari manifest>\…` |
| Zip berisi folder `Nama/Nama.dll` | `BepInEx\plugins\Nama\…` (bisa beberapa folder sekaligus) |
| Zip berisi dll lepas | `BepInEx\plugins\<nama zip>\…` |
| File `.dll` saja | `BepInEx\plugins\<nama dll>\<nama>.dll` |

Jangan pernah menyalin apa pun ke folder Valheim di Steam.

## Aktif/nonaktif dan config

- Saklar di kiri tiap mod = aktif/nonaktif (cara r2modman: file diganti nama jadi `.old`).
- Tab **Config**: pilih file `.cfg`, ubah nilai, **Simpan**. Komentar dan urutan tetap. Kebanyakan config baru terbaca saat game dijalankan ulang.

## Cek log setelah main

Tab **Cek log** membaca `BepInEx\LogOutput.log` profil:
- plugin yang termuat (dengan versi),
- masalah load (`Skipping`, dependensi kurang, versi tidak cocok),
- mod yang aktif tapi tidak termuat,
- baris Error/Fatal dikelompokkan per mod (3 contoh pertama per kelompok).

Tab **Profil → Salin diagnosa ke clipboard** menyalin ringkasan untuk ditempel di chat saat minta bantuan.

## Import dari r2modman

Tab **Profil**:
- **Import file .r2z…**: mod di dalamnya diunduh ulang dari Thunderstore pada versi yang sama, config ikut disalin.
- **Import folder profil r2modman…**: pilih folder profil (yang berisi `mods.yml`, biasanya `%AppData%\r2modmanPlus-local\Valheim\profiles\<nama>`). Isinya disalin; folder r2modman tidak diubah sama sekali.

## Cari mod

Tab **Cari mod** mencari di Thunderstore (Valheim) dan memasang beserta dependensinya. Mod yang bukan dari manifest masuk grup **Di luar manifest**; pastikan server mengizinkannya.

## FAQ

**Game jalan tapi tanpa mod (vanilla).**
Pastikan kamu klik **Main Surability** (atau shortcut-nya), bukan Play dari Steam. Launcher menjalankan `valheim.exe` langsung dan memuat BepInEx dari profil; cara lama ala r2modman (lewat `winhttp.dll` di folder game) tidak lagi jalan di sebagian Windows 11 terbaru. Kalau tetap vanilla, buka tab **Cek log** dan **Profil → Salin diagnosa**, kirim ke admin. Antivirus yang mengkarantina `winhttp.dll` di folder profil juga bisa jadi penyebab.

**Klik Main tapi tidak terjadi apa-apa / "Steam belum siap".**
Steam harus login. Launcher membuka Steam sendiri dan menunggu sampai 2 menit; kalau Steam minta login, login dulu lalu klik Main lagi.

**Cara launch lama (lewat Steam).**
Tambahkan `"launchMode": "steam"` di `Documents\Surability-Valheim\launcher.json` untuk memakai `steam.exe -applaunch` + `winhttp.dll` di folder game seperti r2modman.

**Sync lama sekali.**
Unduhan pertama besar (Path of Valheiman ±180 MB, Epic Loot, Therzie, dst.). File yang sudah diunduh disimpan di `Documents\Surability-Valheim\cache\` dan dipakai ulang.

**"Valheim sudah berjalan".**
Tutup game dulu sebelum Sync, ganti mod, atau Main lagi.

**Ditolak server / disconnect karena mod.**
Klik **Sync** lalu cek tab **Cek log**. Mod tambahan di grup "Di luar manifest" yang menambah item bisa membuat server menolak; nonaktifkan dulu.

**Di mana datanya?**
`%USERPROFILE%\Documents\Surability-Valheim\` → `launcher.json`, `profiles\`, `cache\`, `logs\launcher.log`.

## Untuk admin

- Manifest dan cara meregenerasinya: [docs/manifest.md](docs/manifest.md).
- Mode admin (khusus PC admin): **Pengaturan → Mode admin**, token GitHub disimpan di Windows Credential Manager. Tiap mod punya saklar **Publish/Pribadi**; tombol **Siapkan publish…** di tab **Admin** menampilkan diff lalu minta konfirmasi **Ya, publish**.

### Alur update mod (admin)

1. **Cek update** — daftar "Update di Thunderstore" menampilkan semua mod yang punya versi lebih baru, termasuk mod manifest.
2. **Update** (satu mod) atau **Update semua** (semua mod manifest yang tertinggal) — dengan konfirmasi; Valheim harus ditutup. Versi baru hanya dipasang di profil admin yang aktif. Mod yang sudah di-update tapi belum dipublish diberi tanda **belum dipublish** ("versi lokal 7.6.6, manifest 7.6.3 — belum dipublish") di tab **Mod**, dan tab **Admin** menampilkan banner **Ada N perubahan siap publish**.
3. **Update server** (Raznar) ke versi yang sama persis. Pemain dengan versi beda ditolak server.
4. **Siapkan publish…** di tab **Admin** — diff harus berisi versi-versi baru tadi. Sebelum publish selalu muncul peringatan "Pastikan server sudah memakai versi yang sama". Kalau diff kosong, muncul peringatan kedua "Tidak ada perubahan isi — yakin publish revisi kosong?" dengan tombol default **Batal**: biasanya itu tanda langkah 2 terlewat.
5. **Ya, publish** — teman mendapat versi baru saat Sync berikutnya.

Catatan:
- Mode teman tidak berubah: mod manifest tetap terkunci di versi manifest (= server).
- Sync di profil admin akan menurunkan versi yang belum dipublish kembali ke manifest; preview Sync memberi peringatan dulu.
- Cek versi Thunderstore memakai indeks komunitas (`cache\thunderstore-index.json`, sama dengan "Cari mod") selama umurnya < 1 hari, kalau tidak diunduh sekali. Hanya paket yang tidak ada di indeks dicek satu per satu (maks. 2 sekaligus, menunggu sesuai `Retry-After` kalau kena HTTP 429).
- Uji publish tanpa mengirim apa pun ke GitHub: jalankan launcher dengan variabel lingkungan `SURABILITY_PUBLISH_DRYRUN=1`.

## Baris perintah

```
SurabilityLauncher.exe --profile <profil>         # buka launcher dengan profil itu (dipakai shortcut Main)
SurabilityLauncher.exe --play [profil]            # langsung main: cek manifest, Sync bila perlu, lalu Valheim jalan
SurabilityLauncher.exe --check-updates [profil]   # cek update (manifest, plugin, Thunderstore, launcher)
SurabilityLauncher.exe --sync <profil> [--yes]    # tanpa --yes hanya preview
SurabilityLauncher.exe --install <file> --profile <profil>
SurabilityLauncher.exe --toggle <profil> <mod> on|off
SurabilityLauncher.exe --check-log <profil>
SurabilityLauncher.exe --import-r2 <folder|file.r2z> <profil>
SurabilityLauncher.exe --create-shortcut [profil] [--dir <folder>]   # default di desktop
SurabilityLauncher.exe --help
```

## Build dari source

```
dotnet test tests/SurabilityLauncher.Core.Tests
dotnet publish src/SurabilityLauncher -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist/win-x64
```

.NET 8 + Avalonia 11. `src/SurabilityLauncher.Core` = logika tanpa UI (profil, Thunderstore, sync manifest, pasang zip, parser log, launch, publish admin), `src/SurabilityLauncher` = UI Avalonia + CLI. Release otomatis lewat GitHub Actions saat tag `v*` di-push.
