<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**PC'nizin tekrarlayan işlerini otomatik pilota alın**

Oturum açınca uygulamalarınızı otomatik başlatın · zamanlı hatırlatıcılar · tek dokunuşla koca bir rutini çalıştırın

**[⬇ Windows için indir](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · **Türkçe** · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Paylaşılan eylemlere başvuran Clockwork başlangıç listesi](../../assets/screenshot.png)

## Neler yapar

- 🚀 **Başlangıç listesi** — oturum açınca günlük uygulamalarınızı sırayla açar; her adımda gecikme, hafta günü koşulu ve pencere stili verilebilir, bu arada pencere kapatır, öne getirir veya sesi kapatır. Adımlar makinenin durumuna da bağlanabilir: yalnızca bir uygulama çalışırken (ya da çalışmıyorken), yalnızca prizdeyken veya yalnızca pildeyken, yalnızca bir dosya ya da klasör varken.
- ⏰ **Zamanlanmış görevler** — Hatırlatıcı planlayın veya paylaşılan bir eylemi ya da görevle birlikte kaydedilen düzenlenebilir bir eylemi çalıştırın. **Evet** sonrasında da aynı seçenekler kullanılabilir. Saat ya da kilit açma, uyanma veya boşta kalma gibi olayları kullanın; yeni görevler varsayılan olarak bir kez çalışır. Tepsideki hızlı hatırlatıcılar 5–60 dakika sunar.
- 🎛️ **Eylemler** — ana liste kitaplıktaki paylaşılan tanımları gösterir. Bileşik eylemler oluşturun, düzenleyin, kopyalayın veya başvurularla birleştirin. Paneller, kısayollar, başlangıç ve zamanlanmış görevler aynı çalışma zamanını kullanır; tepsi menüsünde göstermek bağımsız giriş ekler. Değişkenler, parametre bağlamaları, If/Else ve döngüler veri akışını sağlar. Şablonlar dahildir.
- 🧹 **Sistem başlangıç öğeleri** — PC'nizde kendiliğinden başlayan her şey tek listede: ihtiyacınız olmayanı kapatın (silinmez, devre dışı bırakılır) ya da kendi başlangıç listenize devralın.
- 🔌 **Portlar** — dinlenen her TCP portu, onu tutan işlem ve geldiği proje ile yan yana: bir satıra çift tıklayarak `localhost:3000` adresini tarayıcıda açın, sağ tıklayarak portu serbest bırakın — portu tutan tüm işlemler alt işlemleriyle birlikte sonlandırılır. Varsayılan olarak yalnızca kendi proje klasörlerinizden başlatılan hizmetler görünür; böylece kapatmayı unuttuğunuz dev sunucusu sohbet uygulamaları ve sistem hizmetleri altında kaybolmaz.
- ⚡ **Hızlı panel** — tek bir kısayol (varsayılan `Ctrl+Alt+Space`) farenin zaten bulunduğu yerde bir kutu ızgarası açar: kendi eylemleriniz, ayrıca listeyi yeniden çalıştır, durdur, rahatsız etme ve pencereyi aç. Bir kutuya tıklayın ya da ok tuşlarıyla gidip Enter'a basın; **Esc** veya başka bir yere tıklamak paneli kapatır. Tepsi menüsünde de var, yani kısayolu silmek kısayolu kapatır, özelliği değil. Fareyi mi tercih edersiniz? **Orta düğmeyi basılı tutma**yı açın, klavyeye hiç dokunmadan açılsın — normal orta tık çalışmaya devam eder. Panel sayfalarını panel yöneticisinde kendiniz oluşturup kendiniz dizersiniz ve bir sayfadaki her karo tek bir işlemdir: ekranı kilitle, sesi kapat, uygulama aç, URL aç ve «bütün bir eylem grubunu çalıştır» böylece yan yana durur. Sayfalar çoğalınca gruplayın: **üst sıra bir kategori seçer, soldaki sütun o kategorinin sayfalarını listeler**; ikisini de sürükleyerek sıralarsınız. Hiçbir şey kategorilenmemişse hepsi *Kategorisiz* altında toplanır ve kategori sırası hiç görünmez. Hiç kullanmayacak mısınız? **Ayarlar → Hızlı paneli kullan** özelliğin kendisini kapatır; kısayol ve orta düğme birlikte.
- 🖱️ **Fare hareketleri** — sekiz yönlü ortak şekiller, genel veya program sahnelerinde kitaplık eylemlerine başvurur. Şekli çizin, eylemi bağlayın ve kaydedin. Program kuralları devralmayı değiştirebilir veya engelleyebilir; silmek genel kuralı geri getirir. Ana anahtar başlangıçta kapalıdır. İz ayarları, program dışlamaları ve dinleyici durumu sunulur. Sağ tuşla sürüklemeden önce yaklaşık 0,2 sn bekleyin.

> **İstediğin an durdur** — sekme çubuğunun sağ ucundaki durdurma düğmesi (yalnızca bir şey çalışırken görünür), tepsi → **Çalışan eylemleri durdur** ya da genel acil durdurma kısayolu (varsayılan `Ctrl+Alt+Q`). Uzun beklemeler beklenmez, kesilir.

## Gereksinimler

| Konu | Ayrıntı |
| --- | --- |
| **Sistem** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Kurulum** | x64 yükleyicisi veya x64 ve ARM64 için taşınabilir ZIP |
| **Yönetici hakkı** | Yalnızca «Oturum açılışında başlat» ve **yönetici olarak çalıştır** diye işaretlediğiniz adımlar için |
| **Ayarlarınız** | exe'nin yanındaki `clockwork.settings.json` + `clockwork.actions.json` (ilk çalıştırmada o klasör salt okunursa; sonrasında bulunduğu yerde kalır `%APPDATA%\Clockwork\`) — hiçbir şey makineden çıkmaz |
| **Arayüz** | 18 dil ve koyu / açık tema. Dil ilk çalıştırmada Windows’u izler; tema koyu başlar ve Windows’u izleyecek şekilde ayarlanabilir |

**Bilinen sınırlar.** Kurulu kopyayı güncellemek için yeni yükleyiciyi çalıştırın. Taşınabilir sürüm için Clockwork’ü kapatın ve yürütülebilir dosyayı yenisiyle değiştirin. Clockwork taşınabilir güncellemeyi indirebilir (varsayılan olarak kapalı; **Ayarlar** sekmesinde **Başlangıçta güncellemeleri denetle**'yi işaretleyin). Sandbox başlatıcılar tuş gönderme, fare eylemleri, pencere işlemleri, çalışıyorsa-etkinleştir ve ses düzeyini engeller (net bir uyarı alırsınız; düz «program başlat» yine çalışır). Tuş yeniden atama ve metin genişletme kapsam dışıdır — o, AutoHotkey'in işidir.

## Başlarken

1. [Releases](https://github.com/rockbenben/Clockwork/releases) sayfasında ilgili sürümün dosyaları arasından uygun paketi seçin.
   - **`Clockwork-<sürüm>-setup.exe`** — Clockwork’ü x64 sistemde geçerli kullanıcı için kurar. .NET çalışma zamanı dahildir.
   - **`Clockwork-<sürüm>-win-{x64,arm64}.zip`** — Çalışma zamanı dahildir. Mimarinize uygun ZIP dosyasını indirip açın.
   - **`Clockwork-<sürüm>-win-{x64,arm64}-needs-dotnet10.zip`** — Daha küçük ZIP dosyasıdır. Önce mimarinize uygun [.NET 10 Masaüstü Çalışma Zamanı](https://dotnet.microsoft.com/download/dotnet/10.0) paketini kurun.
2. Ayarları açmak için çift tıklayın. Örnek hatırlatıcılar ve fare hareketlerinin ana anahtarı başlangıçta kapalıdır. Kitaplıkta veya şablonlardan eylem oluşturun, ardından çalıştırma girişlerini yapılandırın.
3. Her açılışta çalıştırmak için: **Ayarlar** sekmesinde **Oturum açılışında başlat**'ı işaretleyin (yönetici haklarıyla bir zamanlanmış görev kaydeder, böylece açılışta yığınla UAC istemi olmaz).

Sonrasında tepside durur: simgeye çift tıklayınca pencere açılır, pencerenin kapat düğmesi ise onu yalnızca yeniden gizler. Gerçekten çıkmak için tepsinin sağ tık menüsündeki **Çıkış**'ı kullanın.

> [!IMPORTANT]
> **exe kod imzalı değil**, bu yüzden ilk çalıştırmada SmartScreen «Windows bilgisayarınızı korudu» der — **Daha fazla bilgi → Yine de çalıştır**'a tıklayın. Antivirüs de tepki verebilir: kayıt defteri Run anahtarları ve zamanlanmış görevler yazmak, bir başlangıç yöneticisinin tam olarak yaptığı iştir — ve aynı zamanda kötü amaçlı yazılımın yaptığı iştir; dışarıdan ayırt edilemez. Bunu güvene dayanarak kabul etmek istemiyorsanız, [kendiniz derleyin](../../CONTRIBUTING.md) — aynı sonuç, kendi ikili dosyanız. Her sürümde ayrıca bir `SHA256SUMS.txt` ve GitHub derleme kanıtı bulunur: `gh attestation verify <dosya> -R rockbenben/Clockwork`, indirilen dosyanın birinin dizüstü bilgisayarında değil, bu deponun CI'ında derlendiğini kanıtlar.

**Tam kılavuz** — her alan, her uç durum: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## İpuçları

- **Kayıtlı eylemleri düzenleyin:** eylem sayfasından tanımı açın. Hatırlatıcılar ortak tanım veya özel içerik kullanır.
- **Satırları sürükleyerek sıralayın.** Adımları ve blokları birleşik düzenleyicinin taşıma komutlarıyla yerleştirin.
- **Kaydetmeden önce taslağı deneyin.** Kitaplığı kaydetmek, tanımı ortak girişlerde yayımlar.
- **Çoğaltmak bağımsız içerik oluşturur.** Panel, kısayol, başlangıç ve hareket başvuruları ayrı ayrı kaldırılır; tanım silinmeden önce bağımlılıklar gösterilir.
- `Clockwork.exe`'ye çift tıklamak yalnızca pencereyi açar; başlangıç listesini yeniden **çalıştırmaz**. Bunun için tepsinin **Başlangıç listesini yeniden çalıştır**'ını kullanın. — önce sorar ve bu çalıştırmanın neleri tekrarlayacağını gösterir.

## 365 Açık Kaynak Planı hakkında

[365 Açık Kaynak Planı](https://github.com/rockbenben/365opensource) kapsamındaki **#020** numaralı proje — bir kişi + yapay zeka, bir yılda 300'den fazla açık kaynak proje.

[Fikrinizi paylaşın →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
