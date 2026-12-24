# Touchdown

- Amaç: uzun işi yarıda bırakmamak. Kullanıcı istemeden yeni özellik ekleme. Çubuk ve konuşma kullanıcı isteğiyle eklendi.
- `TaskRunner` işin akışını, `EffortPolicy` düşünme ayarını, `SafetyRules` onayları, `WindowsDesktop` ekranı ve girdiyi, `UserInput` kullanıcının fare ve klavyesini, `OpenRouterModel` modeli, `UI/BarWindow` çubuğu, `UI/SettingsWindow` ayarları, `UI/Theme.xaml` ortak görünümü, `UI/DrawingLayer` ekrana çizimi yönetir. Karar kuralları modelden ve Windows'tan bağımsız test edilir.
- `Speech/`: `VoiceInput` mikrofonu, `SpeechModel` dillerin modellerini (Türkçe mihu, İngilizce Kroko), `SpeechRecognizer` yazıya çevirmeyi, `SpeechEnd` konuşmanın bittiğini yönetir. "Powered by mihu" ve Kroko yazıları kaldırılmaz, model dosyası commit edilmez. Ses kaydı saklama ekleme.
- Her metin `T("türkçe", "english")` ile iki dilde yazılır. README değişince `README.tr.md` de değişir.
- Gerçek kullanımda en az iki kez görülmeyen sorun için kod yazma. Siteye veya oyuna özel kural ekleme.
- Anahtar, kayıt, gerçek ekranın görüntüsü ve `.agents/` commit edilmez.
