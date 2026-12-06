# Relios Reminder 0.4.0 — Windows doğrulama kapsamı

## Otomatik ve zorunlu kapılar

GitHub Actions `windows-2025` üzerinde şu sırayı yürütür:

1. Kaynak/XML/WAV ve SQLite geçiş senaryoları.
2. Sabit SDK, paket sürümleri ve kilit dosyalarıyla geri yükleme; paket güvenlik uyarıları başarısızlık sayılır.
3. Gerçek C# konsol testleri: takvim uçları, yaz saati, gecikme birleştirme, erteleme, yeniden açılış, eşzamanlılık, yedek, şema geçişi, ayar doğrulama, not revizyonları ve bakım hatasından sonra alarm/yeniden deneme. Yeni aktarım, geri yükleme ve yedekleme senaryoları aşağıdadır.
4. WPF yayımlama ve yeni geçici veritabanında gerçek uygulama süreci. Pencereler açılır; arama, duraklatma/geri alma, not kayıt/çatışma, alarm erteleme/tamamlama düğmeleri çalıştırılır. Temaların metin karşıtlığı ölçülür; binding hataları başarısızlık sayılır. Yeni ekranların gerçekten yürütülen kontrolleri `wpf-smoke-win-x64.txt` içindeki satırlardan okunur; yalnızca pencere kodunun derlenmesi etkileşim testi sayılmaz.
5. Bağımsız x64 tek EXE ve SHA-256 üretimi. Yayımlama klasöründe yalnızca EXE bulunması zorunludur. Bu EXE yeni, boş bir klasörde ve boş bir yerel bileşen önbelleğiyle çalıştırılır; test sonunda dosyanın özeti ve yan dosya oluşmaması denetlenir. Test raporları ve gerçek WPF ekranları ayrı çıktıdır.

WPF adımı 60 saniyede bitmezse başarısız olur. Kullanıcının gerçek verisi, başlangıç ayarı, saati ve ses aygıtları değiştirilmez. Test sesi kapalıdır. ARM64 çapraz paketinin x64 sistemde yayımlanması ARM64 çalışma testi yerine geçmez.

## Korunan veri ve mantık regresyon alanları

Bu liste kaynakta eklenen denetimlerin amacını açıklar. Başarılı sayılmaları için aynı kaynak değişikliğine ait gerçek çalışmanın raporunda geçmeleri gerekir.

| Alan | Denetlenen davranış |
|---|---|
| Ayrı bakım görevi | Bakım görevi bekletilirken yeni alarm taraması ve teslimi sürer; aynı anda ikinci bakım görevi açılmaz; kapanış görevi iptal edip sonlandırır. |
| Gerçek SQLite kopyası | Native kopya bir ara adımda bekletilirken yeni hatırlatma yazılır ve alarm hazırlanır; yedek tek bir tutarlı kaynak görüntüsünü içerir. |
| İptal | Kopya ortasında iptal, tamamlanmamış dosyayı nihai adla yayımlamaz; sonraki deneme çalışabilir. |
| Yedek saklama | Bozuk aynı gün kopyası yeniden kullanılmaz; saat geriye alınırken yeni başarılı kopya korunur; ilgisiz dosyalar bırakılır. |
| Geri yükleme kuşağı | Geri yüklenen veri için aynı tarihte yeni günlük kopya alınır. |
| İçe aktarma | Tamamen aynı tanımlar yinelenmez; farklı açıklama ve tercihler açık çakışma olarak görünür; ayrı ekleme kararı duraklatılmış kayıt üretir; eski önizleme ve bozuk içerik yarım işlem yapmaz. |
| Toplu not aktarımı | Tüm etkin notlar, seçilen arşiv/çöp kapsamı ve Türkçe metinler aktarılır; liste sınırı/aramanın aktarımı daraltmaması, aynı başlıklı dosyalar, iptal ve mevcut dosyayı koruma sınanır. |
| Tam geri yükleme | Eski biçimler ayrı kopyada dönüştürülür; mevcut durum son anda ayrıca korunur; etkin kayıtlar duraklatılır; bozuk/değişmiş/uyumsuz yedekler reddedilir; kesinti noktaları için geri dönüş durumu doğrulanır. |

Denetim programı kontrollü hatalar ve geçici veritabanları kullanır. Bunlar fiziksel güç kesintisi, bütün depolama aygıtları veya işletim sisteminin bütün kapanış yollarıyla eşdeğer değildir.

## 0.4.0 görünüm ve tek EXE kontrolleri

- Beş temada gerçek metin ve giriş alanı karşıtlığı; ana pencere, not defteri, düzenleyici, ayarlar, içe aktarma ve geri yükleme önizlemesi.
- Ana düğme, etkin menü ve arama alanında boyutu değiştirmeyen görünür klavye odağı.
- Masaüstü fare girdisi kullanılabiliyorsa gerçek üzerine gelme durumları; kullanılamıyorsa raporda açıkça `NOT RUN` yazılır.
- İşaret kutusunun seçili/seçili olmayan çizgileri, kaydırma başparmağı ve içerik sonuna erişim.
- Asgari pencere boyutunda ana işlemler, arama, oluşturma ve kaydırarak düzenleme/ayar düğmelerine erişim.
- Sekiz örnek hatırlatma ile varsayılan boyutta koyu/açık ana ekran; küçük pencere, boş durum, not defteri, düzenleyici ve ayar ekran görüntüleri.
- EXE içindeki simgenin yüklenmesi ve gömülü WAV’ın doğru yazılması, tekrar kullanılması, aynı uzunlukta bozulunca düzeltilmesi ve silinince yeniden oluşması. Hoparlörden ses çalınmaz.
- Teslim edilen EXE’nin kendisinden, yeni boş uygulama klasörü ve önbellekle tam WPF/SQLite testinin yürütülmesi. Kanıt: `artifacts/single-file-win-x64.txt`.

Yüksek karşıtlık için sistem renklerine geçiş kodu korunur; CI işletim sisteminin yüksek karşıtlık ayarı değiştirilmez. Bu yolun gerçek aygıtla sınandığı iddia edilmez.

## Gerçek cihaz doğrulaması gerektiren sınırlar

Bunlar CI başarısından çıkarılamaz; kullanıcıdan bu çalışmada yapması istenen işler değildir:

| Konu | İlerideki cihaz kontrolü |
|---|---|
| Ses | Sessiz saatler, sıfır ses, cihaz değişimi, MediaPlayer hata durumunda sistem sesi |
| Uyku | Gerçek uyku/hibernasyon sonrası bir gecikmiş uyarı, sıradaki tekrarın doğru ilerlemesi |
| Saat | Gerçek Windows saat/saat dilimi olaylarının uygulamaya iletilmesi; takvim hesapları ve kontrollü saat sıçramaları ayrıca otomatik sınanır. |
| Ekran | %100–200 ölçek, çoklu monitör, düşük çözünürlük, klavye ve ekran okuyucu |
| Kapanış | Windows oturum kapatma sırasında kaydedilmemiş not; kayıt hatasının görünür kalması |
| Donanım | Gerçek ani kesinti, dosya sistemi/donanım arızası, virüs koruma müdahalesi |
| Süre | Günler/haftalar süren çalışmada kaynak kullanımı ve yedek bakımının gözlemlenmesi |

Sonuçlar çalıştırılan commit ve raporla birlikte değerlendirilir. Otomatik bir senaryonun geçmesi, bu tablodaki gerçek cihaz kontrollerini geçmiş yapmaz.

## Raporların okunması

`artifacts/core-tests.txt`, C# testlerinin tek tek sonuçlarını ve gerçek toplamını içerir. `artifacts/wpf-smoke-win-x64.txt`, yayımlanmış uygulamanın gerçek WPF denetimlerini içerir. Kaynak kontrolünün çıktısı Actions adım günlüğündedir. Aday paket için ilgili çalışmanın tamamı başarılı olmalı; yalnızca dosyanın oluşması yeterli değildir. Eski bir başarılı çalışmanın sayıları yeni sürüme aktarılmaz.
