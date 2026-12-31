<p align="center"><img src="assets/logo.png" width="112" alt="Touchdown logosu"></p>
<h1 align="center">Touchdown</h1>
<p align="center"><b>Windows bilgisayarına bir iş ver, bittiği kanıtlanana kadar çalışsın.</b></p>
<p align="center"><a href="README.md">English</a> · Türkçe</p>

<p align="center"><img src="screenshots/v0.9.0/bar-tr.png" width="620" alt="Touchdown çubuğu: iş bekliyor, onay soruyor ve çalışıyor"></p>

Touchdown ekranın üstünde duran küçük bir çubuktur. İşi yazarsın veya söylersin; ekrana bakar, tıklar, yazar ve her adımı süresi ve maliyetiyle gösterir. Kendi [OpenRouter](https://openrouter.ai) anahtarınla ucuz bulut modellerini kullanır.

> **Erken sürüm.** Gerçek işlerde çalışıyor ama az sayıda denendi. Çalışırken başında dur.

## Neden?

Bilgisayar kullanan ajanlar uzun işi yarıda bırakıp "bitti" diyebiliyor. Touchdown bu sorun için yapıldı:

- **"Bitti" demek yetmez.** Ayrı bir kontrol yeni ekrana bakar. Kanıt yoksa iş sürer.
- **Gerektiğinde düşünür.** İşe yarayan bir adımdan sonraki kolay adıma Haiku düşünmeden karar verir. Oyun hamlelerinde ve beklenmedik bir şeyden sonra yine düşünür. Ayarlar → Model bölümünden kapatılabilir.
- **Oyunlar için daha güçlü model.** Varsayılan Haiku 5.5'tir. GPT-6.1 Terra, Ayarlar → Model bölümünde tek tıkla seçilir: skydive-game-bench'ten beş strateji oyunu birer kez oynandığında Terra 4'ünü (0,34 $), Haiku 1'ini (0,18 $) geçti.
- **Planını güncel tutar.** Uzun işte ikinci bir istek her 10 adımda bir işe uzaktan bakar ve stratejiyi yeniler, adımlar bu sırada sürer. Bunun küçük bir ek maliyeti vardır.
- **Düğmelerin ne yaptığını unutmaz.** Her tıklamanın amacını yazar ve düğmelerin gerçekte ne yaptığını bir listede tutar, böylece aynı yanlış tıklamayı tekrarlamamaya çalışır.
- **Aynı oturumda kalır ve kapatsan bile hatırlar.** Bir iş bitince oturum kapanmaz; programı kapatana veya mikrofonu susturana kadar seni dinlemeye devam eder. Öğrenilen tercihler ve bilgiler, son oturum notları, son 12 iş ve her programda öğrendiği düğmeler bu bilgisayardaki `memory.json` dosyasında saklanır ve programı kapatsan bile sonraki açılışta hatırlanır. Ayarlar → Kişisel bölümünden kapatabilir veya silebilirsin.
- **Kalıcı isteklerine uyar.** Ayarlar → Kişisel bölümüne bir kez yaz, örneğin "E-posta için Gmail kullan".
- **Okuduğunu unutmaz.** Uzun sayfa veya sohbette kaydırmadan önce her ekranda yazanı not eder, cevabı hepsinden çıkarır.
- **Beklemek ücretsiz.** Sayfa açılırken veya rakip düşünürken ekranı program izler, model çağrılmaz.
- **Eski ekrana göre adım atılmaz.** Model düşünürken karşı taraf bir şey yaptıysa eskiyen adım atılır, yeniden karar verilir.
- **Kendi imleci ve isteğe bağlı fare duraklatması.** Touchdown çalışırken kendi sarı imlecini gösterir; tıklama, sürükleme ve kaydırma bitince gerçek fareni bıraktığın yere geri koyar. Varsayılan olarak fare veya klavyeye dokununca iş duraklamaz; istersen Ayarlar → Genel bölümünden açabilirsin. Durdur düğmesi veya iki kez Esc çalışan işi bitirir, oturumu kapatmaz.
- **Kesin sınır.** Her iş senin dolar sınırında, günlük harcama sınırında (`spend.json`), 300 adımda veya 60 dakikada durur ve aynı miktar kadar daha sürsün mü diye sorar.
- **Daha hızlı ve isabetli çalışma.** Yavaş yönetilen UIA yerine doğrudan native COM UI Automation (`IUIAutomation2` / `CUIAutomation8`) kullanır; güvenli adımları akış gelirken yürütür, küçük JSON hatalarını onarır, küçük yazılar için 2× `closeup` kırpması gönderir ve `DoneGate` ile yeni beliren onay düğmelerini kaçırmaz.
- **Yerel gizlilik kalkanı.** API anahtarlarını, JWT/PEM anahtarlarını, kart numaralarını (Luhn) ve şifre kutularını yerelde gizler; şifre yöneticisi ve banka pencerelerinin gerçek görüntüsünü API'ye göndermez.
- **Ödünç fare ve arka plan tarayıcısı.** Fareni oynatmadığın sürece tıklama sonrası imleci bıraktığın yere geri koyar. Görevin başına `arka planda ` yazarak (veya menüden) farene hiç dokunmadan izole köşe WebView2 penceresinde web görevleri çalıştırabilirsin.
- **Arka plan pencere izleyici.** `izle: ` ön ekiyle (veya menüden) açık bir pencereyi yalnızca görüntü değiştiğinde model sorarak düşük maliyetle izler ve koşul sağlanınca bildirir.
- **OpenRouter veya ChatGPT Plus/Pro.** Ayarlar → Model bölümünden OpenRouter anahtarıyla (DeepSeek için sıfır veri saklama yönlendirmeli) veya PKCE OAuth ile doğrudan ChatGPT Plus/Pro planınla kullanabilirsin.

## Kullanım

64 bit Windows 10 (2004 ve sonrası) veya 11 ve bir OpenRouter anahtarı gerekir.

1. [Son sürümden](https://github.com/halilogia/touchdown/releases/latest) `Touchdown-Setup.exe` dosyasını indirip çalıştır (taşınabilir zip de bulunur). Program imzalı olmadığı için Windows yayıncının bilinmediğini söyleyebilir. Sürümleri buradaki koddan [GitHub Actions](.github/workflows/release.yml) derler.
2. Touchdown gizli simgelerde (sistem tepsisinde) görünür ve yeni sürümleri otomatik algılayarak tek tıkla güncellenir.
3. Menüden (…) Ayarlar → Model bölümünü aç, anahtarını yapıştır, dili seç ve bir iş ver.

Kendin derlemek istersen [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) ile:

```powershell
git clone https://github.com/halilogia/touchdown.git
cd touchdown
dotnet run --project src/Touchdown -c Release
```

| | |
|---|---|
| **Ctrl+Alt+Boşluk** | Çubuğu açar ve dinler. Yeniden basınca hemen başlar. |
| **Enter** | Yazılan işi başlatır veya çalışırken yazdığın yönlendirmeyi gönderir |
| **Tab** | Sorduğu adıma izin verir (soru çıktıktan bir saniye sonra). "Evet" demek de olur. |
| **Esc** | Dinlemekten vazgeçer, çizimleri siler |
| **İki kez Esc** | Çalışan işi durdurur |

Kısayol ayarlardan Ctrl+Shift+Boşluk yapılabilir, fare de oradan yavaşlatılıp hızlandırılabilir.

## Ekranda cevap

Gördüğün bir şeyi sor, örneğin "boyutu nereden değiştiririm?". Senin yerine tıklamak yerine ekranın üstüne baloncuk, ok, çerçeve ve daireyle cevap verir. Çizimler dururken çalışmaya devam edebilirsin. Baloncuğu sürükleyip taşıyabilir, × ile kapatabilirsin; taşıdığın baloncuk sen kapatana kadar kalır. **Esc** hepsini siler, sözle de sildirebilirsin; silmezsen okuyacak kadar durup kendiliğinden kaybolur.

<p align="center"><img src="screenshots/v0.8.0/drawing-tr.png" width="680" alt="Bir satranç maçında örnek: atın neden kaybedildiği sorulunca ok ve baloncuk korunan kareyi gösteriyor"></p>

## Konuşma

**Türkçe veya İngilizce** konuşabilirsin; çubuktaki TR/EN düğmesi dili değiştirir. Ses bu bilgisayarda yazıya çevrilir, saklanmaz ve gönderilmez; modele yalnız çıkan yazı gider. Her dilin konuşma modeli (68 MB) ilk kullanımda iner.

Türkçe: **Powered by mihu** ([turkish-stt-66m-v2](https://huggingface.co/mihuai/turkish-stt-66m-v2), mihu Community License). İngilizce: Banafo'nun [Kroko ASR](https://huggingface.co/Banafo/Kroko-ASR) topluluk modeli (CC BY-SA). Modeller bu depoda bulunmaz.

**Çalışırken de iş bitince de dinlemeye devam eder**, işi yazarak başlatsan bile; yeter ki dilinin konuşma modeli inmiş olsun. Bir tuşa basmadan konuş. "Bu sefer d4 oyna" dersen model düşünmeyi bırakır, sözünü okur ve yönünü değiştirir. İş bitince oturum kapanmaz; programı kapatana kadar sonraki sözlü veya yazılı isteğini aynı bağlamda bekler. Yalnız "dur" dersen modele sormadan o anki işi hemen durdurur. Çubuktaki alana yazarak da yön verebilirsin; sen yazarken bekler. Dinlemenin maliyeti yoktur. Bilgisayarın kendi çaldığı konuşma (video, oyun koçu) da bu bilgisayarda yazıya çevrilip duyduklarından çıkarılır; saklanmaz ve gönderilmez. Odadaki başkasını yine duyabilir; mikrofon düğmesi kapatıp açar.

## Gizlilik ve güvenlik

- İş sürerken **aktif veya seçili ekranın görüntüsü OpenRouter üzerinden modele gider**. Özel pencereleri önce kapat.
- Gönderme, silme, yayınlama, satın alma ve ödeme düğmelerinden önce sorar. Bu bir garanti değildir: adı okunamayan düğme yalnız model riskli derse yakalanır.
- Terminale ve parola alanına yazmaz, parola yöneticilerine dokunmaz, kendi onay düğmesine basamaz.
- Söylenen "evet" adıma izin verir ve kimin sesi olduğunu ayıramaz. Odada başkaları varsa mikrofonu kapat.
- Anahtarın Windows hesabın için şifrelenir. Kayıtlar `%LOCALAPPDATA%\Touchdown\logs` içinde kalır; verdiğin işleri ve modelin gördüklerini içerir. Hafıza yanlarındaki `memory.json` dosyasındadır.

## Benchmark (`Touchdown.Bench`)

`tools/Touchdown.Bench` Touchdown'ı bağımsız olarak ölçmek ve sürümler arası A/B karşılaştırması yapmak için kullanılır:

- **`screenspot`**: [`likaixin/ScreenSpot-Pro`](https://huggingface.co/datasets/likaixin/ScreenSpot-Pro) (MIT) veri setinden 10 masaüstü uygulamasına yayılmış sabit 50 görevlik (25 metin / 25 ikon) alt kümeyi isteğe bağlı indirip önbelleğe alır; masaüstüne dokunmadan `standard` ve 2× `CloseUp` kullanan iki aşamalı `cascade` modlarını kıyaslar.
- **`windows`**: `benchmarks/windows-suite.json` içindeki WAA uyumlu 15 yalıtılmış sandbox Windows görevini deterministik dosya doğrulayıcılarıyla çalıştırır.
- **`compare`**: İki JSON raporunu ortak görevler üzerinden doğruluk, hız, maliyet, yeni geçen ve gerileyen görev bazında karşılaştırır.

```powershell
dotnet run --project tools/Touchdown.Bench -c Release -- list
dotnet run --project tools/Touchdown.Bench -c Release -- screenspot --limit 50 --mode standard --tag base
dotnet run --project tools/Touchdown.Bench -c Release -- screenspot --limit 50 --mode cascade --tag cascade
dotnet run --project tools/Touchdown.Bench -c Release -- compare benchmarks/results/base.json benchmarks/results/cascade.json
```

## Sınırlar

Çoklu monitör destekler (varsayılan olarak aktif ekranı izler, Ayarlar'dan belirli bir ekran seçilebilir). Sesli cevap vermez. Yönetici olarak açılmış pencereler kullanılamaz.

## Lisans

[GPL-3.0](LICENSE). [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0), [NAudio](https://github.com/naudio/NAudio) (MIT), Microsoft WebView2 SDK ve [kenveroworks/benson](https://github.com/kenveroworks/benson) (MIT) bileşenlerini kullanır; ayrıntılar için [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
