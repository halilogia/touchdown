# İniş (deneme sürümü)

Yazılan işi bilgisayarda **sonuna kadar** götürmeyi deneyen küçük Windows programı. Kısa komutlar için değil, uzun işler içindir.

## Kullanım

`src/Inis/bin/Release/net9.0-windows10.0.19041.0/Inis.exe` dosyasını aç, işi yaz, Enter'a bas. İlk işte OpenRouter anahtarını sorar; anahtar Windows hesabın için şifrelenip saklanır.

- **Durdurma:** Esc'ye iki kez bas.
- `anahtar`: yeni anahtar gir. `çıkış`: kapat.
- `--model <ad>`: başka model (varsayılan `anthropic/claude-haiku-5.5`).
- `--butce 1.00`: iş başına dolar sınırı (varsayılan 0.50).
- `--kare`: her adımın ekran görüntüsünü de sakla. Tüm ekran görünür, yalnız gerektiğinde kullan.

Derleme: `dotnet build -c Release`. Test: `dotnet test`.

## Nasıl çalışır?

1. Ekranın görüntüsü, görünen düğmeler ve önceki adımların notu modele gider.
2. Model adımları gönderir, program uygular.
3. Rakibin hamlesi gibi bir şey beklenecekse program ekranı kendisi izler, model çağrılmaz.
4. Model "bitti" derse ayrı bir kontrol yeni ekrana bakar. Kanıt yoksa iş sürer.
5. Model pes ederse bir kez kendi karar vermesi istenir. Ancak ikinci kez aynı şeyi söylerse durur.

Kolay adımda düşük, zor veya takılan adımda orta düşünme ayarı kullanılır. Sınırlar: 300 adım, 60 dakika, 0,50 dolar. Dolar sınırı her adımın başında bakıldığı için az miktarda aşılabilir.

## Güvenlik

- Silme, gönderme, paylaşma, satın alma ve ödeme düğmelerinde onay sorar. Adı okunamayan bir düğme, model riskli demezse yakalanmaz.
- Terminale ve parola alanına yazmaz, Win+R kullanmaz, yalnız http/https adresi açar.
- Çalışırken ana ekranın görüntüsü OpenRouter üzerinden modele gider. Özel pencereleri kapat.
- Kayıtlar yalnız bu bilgisayarda: `%LOCALAPPDATA%\Inis\logs`. Yazılan iş ve modelin ekranda gördükleri burada durur.

## Sınırlar

Yalnız ana ekran. Ses, ayar penceresi ve yönetici olarak açılmış pencereler desteklenmez. Çalışırken fareyi kullanırsan tıklamalar karışabilir.

## Devam kararı

Bir satranç maçı ve bir "üç sitede fiyat karşılaştır" işi ikişer kez denenir. Dört denemenin en az üçü sonuna kadar gitmezse proje büyütülmez.
