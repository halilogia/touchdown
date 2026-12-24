# İniş

- Amaç: uzun işi yarıda bırakmamak. Devam kararı README'de; o karar verilmeden ses veya yeni özellik ekleme. Çubuk kullanıcı isteğiyle eklendi.
- `TaskRunner` işin akışını, `EffortPolicy` düşünme ayarını, `SafetyRules` onayları, `WindowsDesktop` ekranı ve girdiyi, `OpenRouterModel` modeli, `UI/BarWindow` çubuğu yönetir. Karar kuralları modelden ve Windows'tan bağımsız test edilir.
- Gerçek kullanımda en az iki kez görülmeyen sorun için kod yazma. Siteye veya oyuna özel kural ekleme.
- Anahtar, kayıt, ekran görüntüsü ve `.agents/` commit edilmez.
