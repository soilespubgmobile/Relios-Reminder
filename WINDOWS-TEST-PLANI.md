# Windows doğrulama kapsamı

## Otomatik ve zorunlu kapılar

GitHub Actions `windows-2025` üzerinde şu sırayı yürütür:

1. Kaynak/XML/WAV ve SQLite geçiş senaryoları.
2. Sabit SDK, paket sürümleri ve kilit dosyalarıyla geri yükleme; paket güvenlik uyarıları başarısızlık sayılır.
3. Gerçek C# konsol testleri: takvim uçları, yaz saati, gecikme birleştirme, erteleme, yeniden açılış, eşzamanlılık, yedek, migration, ayar doğrulama, not revizyonları ve bakım hatasından sonra alarm/yeniden deneme.
4. WPF yayımlama ve yeni geçici veritabanında gerçek uygulama süreci. Pencereler açılır; arama, duraklatma/geri alma, not kayıt/çatışma, alarm erteleme/tamamlama düğmeleri çalıştırılır. Temaların metin karşıtlığı ölçülür; binding hataları başarısızlık sayılır.
5. Bağımsız x64 ZIP ve SHA-256 üretimi. Test raporları ve örnek ekranlar ayrı çıktıdır.

WPF adımı 60 saniyede bitmezse başarısız olur. Kullanıcının gerçek verisi, başlangıç ayarı, saati ve ses aygıtları değiştirilmez. Test sesi kapalıdır. ARM64 çapraz paketinin x64 sistemde yayımlanması ARM64 çalışma testi yerine geçmez.

## Gerçek cihaz doğrulaması gerektiren sınırlar

Bunlar CI başarısından çıkarılamaz; kullanıcıdan bu çalışmada yapması istenen işler değildir:

| Konu | İlerideki cihaz kontrolü |
|---|---|
| Ses | Sessiz saatler, sıfır ses, cihaz değişimi, MediaPlayer hata durumunda sistem sesi |
| Uyku | Gerçek uyku/hibernasyon sonrası bir gecikmiş uyarı, sıradaki tekrarın doğru ilerlemesi |
| Saat | Windows saati/saat dilimi değişimi, yinelenen yerel saat, ileri/geri sıçrama |
| Ekran | %100–200 ölçek, çoklu monitör, düşük çözünürlük, klavye ve ekran okuyucu |
| Kapanış | Windows oturum kapatma sırasında kaydedilmemiş not; kayıt hatasının görünür kalması |
| Donanım | Gerçek ani kesinti, dosya sistemi/donanım arızası, virüs koruma müdahalesi |
| Süre | Günler/haftalar süren çalışmada kaynak kullanımı ve yedek bakımının gözlemlenmesi |

Sonuçlar çalıştırılan commit ve raporla birlikte değerlendirilir. Otomatik bir senaryonun geçmesi, bu tablodaki gerçek cihaz kontrollerini geçmiş yapmaz.
