# İniş (deneme sürümü)

Yazılan işi bilgisayarda **sonuna kadar** götürmeyi deneyen küçük Windows programı. Kısa komutlar için değil, uzun işler içindir.

## Kullanım

`src/Inis/bin/Release/net9.0-windows10.0.19041.0/Inis.exe` dosyasını aç. Ekranın üst ortasında bir çubuk çıkar.

- Dişliden OpenRouter anahtarını gir. Anahtar Windows hesabın için şifrelenip saklanır.
- İşi yaz, Enter'a bas. Çubukta ne yaptığı, adım sayısı, süre ve maliyet görünür. Tıkladığı yerde sarı bir halka belirir.
- **Durdurma:** Durdur düğmesi veya iki kez Esc.
- **Göster / küçült:** Ctrl+Alt+Boşluk. Çubuk boş yerinden tutulup taşınabilir.
- Ayarlar: model, iş başına dolar sınırı, ekran görüntülerini saklama.

Çubuk ekran görüntülerine girmez ve ajanın tıklamaları altına geçer; ajan kendi onay düğmesine basamaz.

Derleme: `dotnet build -c Release`. Test: `dotnet test`.

## Nasıl çalışır?

1. Ekranın görüntüsü, görünen düğmeler ve önceki adımların notu modele gider.
2. Model adımları gönderir, program uygular.
3. Rakibin hamlesi gibi bir şey beklenecekse program ekranı kendisi izler, model çağrılmaz. Karşılaştırma modelin son gördüğü ekranla yapılır; model düşünürken gelen hamle kaçmaz. Sürekli hareket eden sayfada en çok 3 saniye durulma beklenir.
4. Model "bitti" derse ayrı bir kontrol yeni ekrana bakar. Kanıt yoksa iş sürer.
5. Model pes ederse bir kez kendi karar vermesi istenir. Ancak ikinci kez aynı şeyi söylerse durur.

Kolay adımda düşük, zor veya takılan adımda orta düşünme ayarı kullanılır. Sınırlar: 300 adım, 60 dakika, 0,50 dolar. Dolar sınırı her adımın başında bakıldığı için az miktarda aşılabilir.

## Güvenlik

- Silme, gönderme, paylaşma, satın alma ve ödeme düğmelerinde onay sorar. Adı okunamayan bir düğme, model riskli demezse yakalanmaz.
- Terminale, kendi çubuğuna ve parola alanına yazmaz, Win+R kullanmaz, yalnız http/https adresi açar.
- Çalışırken ana ekranın görüntüsü OpenRouter üzerinden modele gider. Özel pencereleri kapat.
- Kayıtlar yalnız bu bilgisayarda: `%LOCALAPPDATA%\Inis\logs`. Yazılan iş ve modelin ekranda gördükleri burada durur.

## Sınırlar

Yalnız ana ekran. Ses ve yönetici olarak açılmış pencereler desteklenmez. Çalışırken fareyi kullanırsan tıklamalar karışabilir.

## Devam kararı

Bir satranç maçı ve bir "üç sitede fiyat karşılaştır" işi ikişer kez denenir. Dört denemenin en az üçü sonuna kadar gitmezse proje büyütülmez.
