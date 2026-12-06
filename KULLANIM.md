# Relios Reminder 0.2.0 — Kullanım

Relios, çevrimdışı bir Windows hatırlatma uygulaması ve not defteridir. Hesap veya internet istemez. Kullanıcı dosyalarını taramaz; disk temizliği, disk sağlığı veya işletim sistemi bakım işlevi yoktur. Kendi veritabanını, yedeklerini ve sınırlı hata günlüğünü yönetir.

## Başlatma

Aday paket ZIP dosyasını tamamen çıkarın. `ReliosReminder.exe` uygulamayı normal veri klasörüyle açar. `Portable.cmd` dosyası, programın yanındaki `Data` klasörünü kullanan taşınabilir modu açar. Program klasöründe yazma izni gerekir. Uygulamayı doğrudan ZIP içinden açmayın.

Programın aynı Windows oturumunda ikinci kopyası açılmaz. Pencerenin X düğmesi programı saatin yanındaki simgeye küçültür. Tamamen çıkmak için o simgenin menüsündeki **Çıkış** kullanılır. Program kapalıyken veya bilgisayar kapalı/uykudayken alarm veremez; yeniden çalıştığında zamanı geçmiş kayıtları kontrol eder. Bilgisayarı uyandırmaz.

Windows ile açılması **Ayarlar → Windows oturumu açıldığında başlat** seçeneğiyle açılır. Bu tercih kendiliğinden etkinleşmez. Taşınabilir programın yerini taşırsanız başlangıç tercihini yeni konumdan yeniden kaydedin.

## Hatırlatmalar

**Yeni hatırlatma** ile başlık, tarih ve saat girin. Tarih `GG.AA.YYYY`, saat `SS:DD` biçimindedir. Beş, on beş, otuz dakika, bir saat sonrası ve yarın 09.00 düğmeleri hızlı tarih seçer.

Gelişmiş seçeneklerde kategori, öncelik, açıklama, ses, sabitleme, tekrar aralığı, bitiş tarihi ve atlanacak tarihler bulunur. Başlık 200, hatırlatma notu 12.000 karakterle sınırlıdır.

### Tekrarlama kuralları

- **Tek sefer:** bir kez çalışır.
- **Dakikalık / saatlik / günlük / haftalık:** ilk tarihe bağlı aralıklarla hesaplanır.
- **Aylık:** ilk gün korunur. Örneğin 31 Ocak → 28/29 Şubat → 31 Mart.
- **Yıllık:** 29 Şubat, artık olmayan yılda 28 Şubat olur; artık yılda 29 Şubat korunur.
- **Hafta içi:** pazartesi–cuma. İlk tarih hafta içi olmalıdır.
- **Seçili günler:** işaretlenen günler. İlk tarih seçili günlerden biri olmalıdır.
- **Ayın son günü:** ay uzunluğuna göre son gün. İlk tarih ayın son günü olmalıdır.
- **Ayın sıralı günü:** örneğin ikinci pazartesi veya beşinci cuma. Beşinci günün bulunmadığı ay atlanır.

Atlanacak tarihler virgül veya satırla ayrılır; belirtilen günün tüm tekrarları atlanır. En fazla 366 farklı gün tanımlanabilir. Bitiş günü dahildir. **Sonraki 10 zamanı göster**, alarm motorunun aynı hesaplama kuralını kullanır.

Zamanlar bilgisayarın yerel duvar saatine bağlıdır. Saat dilimi değişirse ileriye dönük plan da yeni yerel saate göre değerlendirilir. Yaz saati geçişinde bulunmayan yerel saat ilk geçerli dakikaya taşınır; iki kez yaşanan yerel saat ilk oluşumda değerlendirilir. Önceden oluşturulan bekleyen/ertelenen alarmlar mutlak UTC zamanıyla saklanır. Dakikalık tekrar, bilgisayar saatinden bağımsız kronometre değildir.

### Gecikme, erteleme ve tamamlama

Program kapalıyken kaçırılan çok sayıda tekrar, aynı serinin bir bekleyen uyarısında birleştirilir. Gelecekteki tekrar tarihi ileri alınır; geçmişteki her dakika için ayrı pencere açılmaz. Ertelenmiş alarmlar ayrı saklanır; yeni normal tekrarları engellemez.

Alarm merkezinde **Tamamla**, **Bu tekrarı atla** veya erteleme seçilir. Tamamlamak bir tekrarlı serinin tamamını bitirmez; ilgili oluşumu bitirir. Seriyi durdurmak için ana listeden **Duraklat** seçilir. Ana listeden zamanı gelmeden tamamlanan tekrarlı kayıt bir sonraki zamana ilerler.

Alarm penceresinin X düğmesi görevleri tamamlamaz; pencereyi bir dakika saklar. Yeni alarm gelirse tekrar görünür. **Sesi sustur**, mevcut alarmların tekrar sesini susturur; yeni gelen alarm ayrı değerlendirilir. Sessiz saatler yalnızca sesi etkiler, görünür uyarıyı kaldırmaz. Kritik alarmların sessiz saatleri aşması ayrı tercihtir. Sessiz saatlerin başlangıcı ve bitişi aynıysa tüm gün sessiz kabul edilir.

Zamanlama değişikliği, onayınızla eski bekleyen ve ertelenen alarmları kaldırır. Yalnızca başlık veya not değişikliği bunu yapmaz. Düzenleme sırasında motor kaydı değiştirmişse eski ekranın yeni durumu ezmesine izin verilmez; kayıt yeniden açılır.

## Not defteri

Sol menüdeki **Not defteri** bağımsız bir pencere açar. Aynı anda tek not penceresi kullanılır.

- Düz metin, en fazla 200 karakter başlık ve 100.000 karakter içerik.
- Yazma durduktan yaklaşık 750 ms sonra otomatik kayıt.
- Başka nota geçmeden, not penceresi kapanmadan ve uygulamadan çıkmadan önce kayıt.
- Görünür kayıt durumu; kayıt başarısızsa açık metin korunur, geçiş/kapanış durdurulur.
- Sabitleme, arşiv, çöp kutusu ve geri yükleme; kalıcı silme ayrıca onay ister.
- Başlık ve metinde Türkçe arama. Büyük listelerde en fazla 500 özet gösterilir; toplam sayı belirtilir.
- **Metne aktar**, kaydedilemeyen mevcut editör metnini de dışa aktarabilir.
- **Hatırlatma oluştur**, notun kopyasıyla yeni hatırlatma ekranı açar. İki kayıt birbirine bağlı değildir. Not 12.000 karakteri aşıyorsa hatırlatma metnini kısaltmak için onay istenir; tam not korunur.

Ani güç kesintisinde veya süreç sonlandırılmasında son otomatik kayıttan sonraki kısa yazma aralığı kaybolabilir. “Kaydedildi” durumu veritabanı işlemi tamamlandıktan sonra gösterilir. Notlar şifreli kasa değildir; Windows hesabı ve bilgisayar güvenliği geçerlidir.

## Arama, geri alma ve görünüm

Ana listede **Ctrl+N** yeni hatırlatma, **Ctrl+F** arama açar. Not penceresi kendi arama ve yeni not kısayollarını kullanır. Metin alanındayken Ctrl+Z normal metin geri alma davranışını korur.

Ana listede **Geri al / Ctrl+Z**, son duraklatma, çöp kutusuna taşıma veya geri yükleme işlemini geri alır. Bu işlemden sonra kayıt değiştiyse üzerine yazmaz. Tamamlama, düzenleme, kalıcı silme ve uygulama yeniden başlatma için genel işlem geri alma değildir.

Graphite, Soft Slate, Midnight, Warm Paper ve Sistem görünümleri vardır. Windows yüksek karşıtlık açıkken sistem renkleri kullanılır. Sabitlenen kayıtlar listede önce gelir. Ayarları sıfırlamak hatırlatmaları, notları veya geçmişi silmez; Windows başlangıç tercihini değiştirmez.

## Veri ve yedek

Normal veri klasörü: `%LOCALAPPDATA%\ReliosReminder`

Taşınabilir veri klasörü: programın yanındaki `Data`.

Ana veri dosyası `reminders.db` dosyasıdır. SQLite çalışırken `-wal` ve `-shm` yardımcı dosyaları bulunabilir. Program çalışırken yalnızca ana dosyayı kopyalayarak tam yedek aldığınızı varsaymayın; uygulamadaki **Tam veri yedeği** işlevini kullanın.

Günlük yedekler kendi `Backups` klasörüne yazılır. Son 30 geçerli günlük yedek saklanır. Şema yükseltmesi öncesi oluşturulan `Before-v...` yedekleri günlük temizliğe dahil değildir. Yedek önce geçici dosyada tamamlanır ve bütünlük kontrolünden sonra nihai adıyla görünür. Yedekleme hata verirse alarmlar çalışmayı sürdürür, ana pencerede uyarı görünür ve on dakika sonra bakım yeniden denenir. Başarılı yedekten sonra uyarı kalkar.

Tam yedek; hatırlatmalar, notlar (arşiv/çöp dahil), bekleyen alarmlar, ayarlar ve geçmişi içerir. JSON yalnızca etkin/duraklatılmış hatırlatma tanımlarını taşır. JSON içe aktarılan kayıtlar istenmeyen alarm vermemesi için duraklatılır; aynı başlık ve tekrar kuralıyla gelen tanımlar yinelenmez.

İşlem geçmişinde son 1.000 kayıt görünür; veritabanında en fazla 5.000 işlem saklanır. Sınırsız denetim arşivi değildir. Hata günlüğü sınırlandırılmış iki dosya halinde tutulur. Tanılama raporu başlık, içerik, kullanıcı adı ve dosya yolu içermez; otomatik gönderim yapmaz.

### Tam yedekten geri dönüş

1. Relios'u saatin yanındaki menüden tamamen kapatın.
2. Mevcut veri klasörünü ayrı bir yerde koruyun; `reminders.db` ile varsa `-wal` ve `-shm` dosyalarını birlikte saklayın.
3. Çalışılacak veri klasöründe eski veritabanı ve eski yardımcı dosyaları bırakmadan, seçtiğiniz sağlam tam yedeğin **kopyasını** `reminders.db` adıyla yerleştirin.
4. Relios'u açın. Gecikmiş alarmlar yeniden değerlendirilebilir.

Daha yeni şemayı eski programla açma denemesi reddedilir. Eski sürüme dönmeniz gerekirse o sürüme uygun yükseltme öncesi yedeği kullanın. Otomatik sürüm düşürme veya sessizce boş veritabanıyla devam etme yapılmaz.

## Test ve destek sınırı

Otomatik kontroller kaynak/SQL yapısını, gerçek .NET mantığını ve Windows üzerinde WPF pencere/etkileşimlerini ayrı ayrı sınar. Test raporları hangi kaynak değişikliğinde çalıştığını gösterir. Gerçek hoparlör sesi, belirli bir bilgisayarın uyku davranışı, her DPI/ekran düzeni ve yıllarca kesintisiz çalışma için aynı kapsamda kanıt oluşturmaz.

Programın kaynakları ve veri aktarım yolu korunur; işletim sistemi ve bağımlılıklar değiştikçe bakım gerekir. Temel amaç sade, kontrol edilebilir ve uzun süre bakımı yapılabilir bir uygulamadır.
