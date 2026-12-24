<img src="assets/logo.png" width="96" alt="Touchdown logosu">

# Touchdown (deneme sürümü)

Yazılan işi bilgisayarda **sonuna kadar** götürmeyi deneyen küçük Windows programı. Kısa komutlar için değil, uzun işler içindir.

## Kullanım

`src/Touchdown/bin/Release/net9.0-windows10.0.19041.0/Touchdown.exe` dosyasını aç. Ekranın üst ortasında bir çubuk çıkar.

- Dişliden OpenRouter anahtarını gir. Anahtar Windows hesabın için şifrelenip saklanır.
- **Konuşarak:** Ctrl+Alt+Boşluk'a bas ve işi söyle. Yaklaşık 2 saniye susunca başlar; kısayola yeniden basarsan beklemeden başlar. Esc vazgeçer, yazıya tıklamak düzeltmeye açar.
- **Yazarak:** İşi yaz, Enter'a bas. Çubukta ne yaptığı, adım sayısı, süre ve maliyet görünür. Tıkladığı yerde sarı bir halka belirir.
- **Durdurma:** Durdur düğmesi veya iki kez Esc.
- Çalışırken aynı kısayol çubuğu gösterir veya küçültür. Çubuk boş yerinden tutulup taşınabilir.
- Ayarlar: kısayol (Skydive ile aynı Ctrl+Shift+Boşluk da seçilebilir), model, iş başına dolar sınırı, ekran görüntülerini saklama.

Çubuk ekran görüntülerine girmez ve ajanın tıklamaları altına geçer; ajan kendi onay düğmesine basamaz.

Derleme: `dotnet build -c Release`. Test: `dotnet test`.

## Nasıl çalışır?

1. Ekranın görüntüsü, görünen düğmeler ve önceki adımların notu modele gider.
2. Model adımları gönderir, program uygular.
3. Rakibin hamlesi gibi bir şey beklenecekse program ekranı kendisi izler, model çağrılmaz. Karşılaştırma modelin son gördüğü ekranla yapılır; model düşünürken gelen hamle kaçmaz. Sürekli hareket eden sayfada en çok 3 saniye durulma beklenir.
4. Model "bitti" derse ayrı bir kontrol yeni ekrana bakar. Kanıt yoksa iş sürer.
5. Model pes ederse bir kez kendi karar vermesi istenir. Ancak ikinci kez aynı şeyi söylerse durur.

Kolay adımda düşük, zor veya takılan adımda orta düşünme ayarı kullanılır. Sınırlar: 300 adım, 60 dakika, 0,50 dolar. Dolar sınırı her adımın başında bakıldığı için az miktarda aşılabilir.

## Konuşma

Türkçe konuşma bu bilgisayarda yazıya çevrilir; ses saklanmaz ve internete gitmez. Yalnız çıkan yazı iş olarak modele gider. Model ilk kullanımda yayıncısından bir kez iner (68 MB). Kullanıcının 15 kaydında 10 cümle birebir doğru çıktı; ufak yanlış duymaları işi okuyan model düzeltmeye çalışır.

Türkçe konuşma tanıma: **Powered by mihu** ([turkish-stt-66m-v2](https://huggingface.co/mihuai/turkish-stt-66m-v2), mihu Community License). Model dosyaları depoya konmaz.

## Güvenlik

- Silme, gönderme, paylaşma, satın alma ve ödeme düğmelerinde onay sorar. Adı okunamayan bir düğme, model riskli demezse yakalanmaz.
- Terminale, kendi çubuğuna ve parola alanına yazmaz, Win+R kullanmaz, yalnız http/https adresi açar.
- Çalışırken ana ekranın görüntüsü OpenRouter üzerinden modele gider. Özel pencereleri kapat.
- Kayıtlar yalnız bu bilgisayarda: `%LOCALAPPDATA%\Touchdown\logs`. Yazılan iş ve modelin ekranda gördükleri burada durur.

## Sınırlar

Yalnız ana ekran. Sesli onay, iş sürerken sesle yönlendirme, sesli cevap ve yönetici olarak açılmış pencereler desteklenmez. Çalışırken fareyi kullanırsan tıklamalar karışabilir.

## Devam kararı

Bir satranç maçı ve bir "üç sitede fiyat karşılaştır" işi ikişer kez denenir. Dört denemenin en az üçü sonuna kadar gitmezse proje büyütülmez.
