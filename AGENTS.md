# Touchdown

- Amaç: uzun işi yarıda bırakmamak. Devam kararı README'de; o karar verilmeden yeni özellik ekleme. Çubuk ve Türkçe konuşma kullanıcı isteğiyle eklendi.
- `TaskRunner` işin akışını, `EffortPolicy` düşünme ayarını, `SafetyRules` onayları, `WindowsDesktop` ekranı ve girdiyi, `OpenRouterModel` modeli, `UI/BarWindow` çubuğu yönetir. Karar kuralları modelden ve Windows'tan bağımsız test edilir.
- `Speech/`: `VoiceInput` mikrofonu, `TurkishRecognizer` mihu modelini, `SpeechEnd` konuşmanın bittiğini yönetir. "Powered by mihu" yazısı kaldırılmaz, model dosyası commit edilmez. Ses kaydı saklama ekleme.
- Gerçek kullanımda en az iki kez görülmeyen sorun için kod yazma. Siteye veya oyuna özel kural ekleme.
- Anahtar, kayıt, ekran görüntüsü ve `.agents/` commit edilmez.
