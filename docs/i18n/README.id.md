<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Jalankan bagian-bagian berulang di PC Anda secara otomatis**

Luncurkan aplikasi otomatis saat login · pengingat terjadwal · satu ketukan untuk menjalankan seluruh rutinitas

**[⬇ Unduh untuk Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · **Bahasa Indonesia** · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Daftar startup Clockwork dengan referensi ke aksi bersama](../../assets/screenshot.png)

## Apa yang bisa dilakukannya

- 🚀 **Daftar startup** — membuka aplikasi sehari-hari Anda secara berurutan saat login, dengan penundaan, syarat hari, dan gaya jendela per langkah; sekalian menutup, memfokuskan, atau membisukan sesuatu di sepanjang jalan. Langkah juga bisa dikaitkan dengan keadaan mesin: hanya saat sebuah aplikasi berjalan (atau tidak), hanya saat terhubung listrik atau hanya saat memakai baterai, hanya bila sebuah berkas atau folder ada.
- ⏰ **Tugas terjadwal** — Jadwalkan pengingat atau jalankan aksi bersama maupun aksi yang dapat diedit dan disimpan bersama tugas. Pilihan aksi yang sama tersedia setelah **Ya**. Gunakan waktu atau peristiwa seperti membuka kunci, bangun dari tidur, atau tidak aktif; tugas baru dijalankan sekali secara bawaan. Pengingat cepat di baki menyediakan 5–60 menit.
- 🎛️ **Aksi** — daftar utama menampilkan definisi bersama dari pustaka aksi. Buat, edit, salin, atau gabungkan aksi komposit sebagai referensi. Panel, pintasan, startup, dan tugas terjadwal memakai runtime yang sama; tampilkan di menu baki untuk menambah entri terpisah. Variabel, pengikatan parameter, If/Else, dan loop membentuk aliran data. Templat tersedia.
- 🧹 **Item startup sistem** — semua yang berjalan otomatis di PC Anda dalam satu daftar: matikan yang tidak diperlukan (dinonaktifkan, bukan dihapus) atau ambil alih ke daftar startup Anda sendiri.
- 🔌 **Port** — setiap port TCP yang sedang didengarkan, beserta proses yang memakainya dan proyek asalnya: klik ganda sebuah baris untuk membuka `localhost:3000` di peramban, klik kanan untuk membebaskan port, mengakhiri semua proses yang memakainya beserta proses anaknya. Secara bawaan hanya muncul layanan yang dijalankan dari direktori proyek Anda sendiri, sehingga dev server yang lupa Anda tutup tidak terkubur di bawah aplikasi chat dan layanan sistem.
- ⚡ **Panel cepat** — satu tombol pintasan (bawaan `Ctrl+Alt+Space`) memunculkan kisi kotak tepat di posisi kursor: tindakan Anda sendiri, ditambah jalankan ulang daftar, hentikan, jangan ganggu, dan buka jendela. Klik sebuah kotak, atau capai dengan tombol panah lalu tekan Enter; **Esc** atau klik di tempat lain akan menutupnya. Ada juga di menu baki, jadi mengosongkan pintasan mematikan tombolnya, bukan fiturnya. Lebih suka mouse? Nyalakan **tahan tombol tengah** dan panel terbuka tanpa menyentuh papan ketik — klik tengah biasa tetap berfungsi. Halaman panel Anda buat dan Anda atur sendiri di pengelola panel, dan setiap ubin pada sebuah halaman adalah satu operasi: kunci layar, bisukan, buka aplikasi, buka URL, dan «jalankan satu grup penuh» pun berdampingan. Begitu halamannya banyak, kelompokkan: **baris atas memilih kategori, kolom kiri mendaftar halaman kategori itu**, keduanya diurutkan dengan menyeret; bila tidak ada yang dikategorikan, semuanya berada di *Tanpa kategori* dan baris kategori tidak muncul sama sekali. Tidak memakainya sama sekali? **Pengaturan → Gunakan panel cepat** mematikan fiturnya sendiri, pintasan dan tombol tengah sekaligus.
- 🖱️ **Gestur mouse** — bentuk bersama dengan delapan arah merujuk tindakan pustaka pada adegan global atau program. Gambar, kaitkan tindakan, lalu simpan. Aturan program dapat menimpa atau memblokir pewarisan; menghapusnya memulihkan aturan global. Sakelar utama awalnya mati; gaya, pengecualian program, dan status pendengar tersedia. Jeda sekitar 0,2 d sebelum menyeret dengan tombol kanan.

> **Hentikan kapan saja** — tombol hentikan di ujung kanan bilah tab (hanya muncul saat ada yang berjalan), baki → **Hentikan aksi berjalan**, atau tombol pintas darurat global (bawaan `Ctrl+Alt+Q`). Penantian panjang dipotong, bukan ditunggui.

## Persyaratan

| Aspek | Detail |
| --- | --- |
| **Sistem** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Instalasi** | Penginstal x64 atau ZIP portabel untuk x64 dan ARM64 |
| **Hak admin** | Hanya untuk «Jalankan saat masuk» dan langkah yang Anda tandai **Jalankan sebagai administrator** |
| **Pengaturan Anda** | `clockwork.settings.json` + `clockwork.actions.json` di samping exe (atau `%APPDATA%\Clockwork\` bila pada penjalanan pertama folder itu hanya-baca; setelah itu tetap di tempat yang sudah terpilih) — tidak ada yang meninggalkan mesin |
| **Antarmuka** | 18 bahasa serta tema terang / gelap. Bahasa mengikuti Windows saat pertama dijalankan; tema dimulai gelap dan bisa diatur mengikuti Windows |

**Batasan.** Untuk memperbarui salinan yang terpasang, jalankan penginstal versi baru. Untuk versi portabel, tutup Clockwork lalu ganti berkas programnya. Clockwork dapat mengunduh pembaruan portabel (mati secara bawaan; centang **Periksa pembaruan saat mulai** di tab **Pengaturan**). Peluncur sandbox memblokir kirim-tombol, aksi tetikus, aksi jendela, aktifkan-jika-berjalan, dan volume (Anda akan mendapat pemberitahuan yang jelas; «luncurkan program» biasa tetap berfungsi). Pemetaan ulang tombol dan ekspansi teks di luar cakupan — itu pekerjaan AutoHotkey.

## Memulai

1. Pilih paket yang sesuai dari daftar berkas rilis di [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<versi>-setup.exe`** — Memasang Clockwork untuk pengguna saat ini pada sistem x64, dengan runtime .NET disertakan.
   - **`Clockwork-<versi>-win-{x64,arm64}.zip`** — Runtime sudah disertakan. Unduh dan ekstrak ZIP yang sesuai dengan arsitektur perangkat Anda.
   - **`Clockwork-<versi>-win-{x64,arm64}-needs-dotnet10.zip`** — ZIP berukuran lebih kecil. Pasang terlebih dahulu [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) untuk arsitektur perangkat Anda.
2. Klik dua kali untuk membuka Pengaturan. Contoh pengingat dan sakelar utama gestur mouse awalnya nonaktif. Buat aksi di pustaka atau dari templat, lalu atur entrinya.
3. Agar berjalan setiap boot: pada tab **Pengaturan**, centang **Jalankan saat masuk** (mendaftarkan tugas terjadwal dengan hak admin, sehingga tidak ada tumpukan prompt UAC saat boot).

Setelah itu ia bertengger di tray: klik dua kali ikonnya untuk membuka jendela, dan tombol tutup hanya menyembunyikannya lagi. Untuk benar-benar keluar, klik kanan tray lalu pilih **Keluar**.

> [!IMPORTANT]
> **File exe tidak ditandatangani**, jadi pada jalankan pertama SmartScreen menampilkan «Windows protected your PC» — klik **More info → Run anyway**. Antivirus pun bisa ikut memperingatkan: menulis kunci Run di registry dan tugas terjadwal memang persis pekerjaan sebuah pengelola startup — dan juga yang biasa dilakukan malware; dari luar keduanya tak terbedakan. Kalau tak mau menerimanya atas dasar percaya saja, [bangun sendiri](../../CONTRIBUTING.md) — hasilnya sama, binernya milik Anda. Setiap rilis juga menyertakan `SHA256SUMS.txt` dan atestasi build GitHub: `gh attestation verify <berkas> -R rockbenben/Clockwork` membuktikan bahwa unduhan dibangun oleh CI repositori ini, bukan di laptop seseorang.

**Panduan lengkap** — setiap kolom, setiap kasus pinggir: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Tips

- **Edit tindakan tersimpan** dari halaman tindakan. Pengingat memakai definisi bersama atau isi privat.
- **Urutkan baris dengan menyeretnya.** Pindahkan langkah dan blok melalui kontrol editor gabungan.
- **Uji draf sebelum menyimpan.** Simpan pustaka agar definisi baru berlaku pada entri bersama.
- **Duplikasi membuat isi mandiri.** Referensi panel, pintasan, startup, dan gestur dapat dihapus terpisah; dependensi ditampilkan sebelum definisi dihapus.
- Mengklik dua kali `Clockwork.exe` hanya membuka jendela; ia **tidak** menjalankan ulang daftar startup. Gunakan **Jalankan ulang daftar startup** di tray untuk itu. — ia meminta lebih dulu dan menunjukkan apa yang akan diulang oleh proses ini.

## Tentang 365 Open Source Plan

Proyek **#020** dari [365 Open Source Plan](https://github.com/rockbenben/365opensource) — satu orang + AI, 300+ proyek open-source dalam setahun.

[Ajukan ide Anda →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
