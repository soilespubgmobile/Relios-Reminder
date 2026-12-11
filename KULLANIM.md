# Relios Reminder 0.6.8 — Kullanım

Relios, çevrimdışı bir Windows hatırlatma uygulaması ve not defteridir. Hesap veya internet istemez. Kullanıcı dosyalarını taramaz; disk temizliği, disk sağlığı veya işletim sistemi bakım işlevi yoktur. Kendi veritabanını, yedeklerini ve sınırlı hata günlüğünü yönetir.

## Başlatma

Uygulama **tek EXE dosyası** olarak dağıtılır. `ReliosReminder.exe` dosyasına çift tıklayın; kurulum veya ayrıca .NET yüklemek gerekmez. GitHub çıktısından ZIP içinde indirdiyseniz önce EXE’yi normal bir klasöre çıkarın. Doğrudan verilen EXE için arşiv açma adımı yoktur.

Tek EXE, uygulamanın kendi verilerini dosyaya kaydetmesini engellemez. Hatırlatmalar ve notlar aşağıdaki veri klasöründe tutulur; çalışma zamanının yerel bileşenleri ilk açılışta Windows geçici klasörü altında otomatik açılır. Gömülü alarm sesi gerektiğinde programın kendi `Cache` klasörüne yazılır. Bunlar için ayrı dosya indirmeniz gerekmez.

Taşınabilir veri modu gerekiyorsa kısayolun hedefinin sonuna `--portable` ekleyin; örneğin `"C:\Relios\ReliosReminder.exe" --portable`. Bu mod EXE’nin yanındaki `Data` klasörünü kullanır ve program klasöründe yazma izni ister. Normal kullanım için bu parametre gerekli değildir.

Programın aynı Windows oturumunda ikinci kopyası açılmaz. Simgeyi yeniden açtığınızda çalışan pencere öne getirilir; ikinci alarm motoru başlatılmaz. Pencerenin X düğmesi programı saatin yanındaki simgeye küçültür. Tamamen çıkmak için o simgenin menüsündeki **Çıkış** kullanılır. Program kapalıyken veya bilgisayar kapalı/uykudayken alarm veremez; yeniden çalıştığında zamanı geçmiş kayıtları kontrol eder. Bilgisayarı uyandırmaz.

Windows ile açılması **Ayarlar → Windows oturumu açıldığında başlat** seçeneğiyle açılır. Bu tercih kendiliğinden etkinleşmez. Taşınabilir programın yerini taşırsanız başlangıç tercihini yeni konumdan yeniden kaydedin.

## Hatırlatmalar

**Yeni hatırlatma** ile başlık, tarih ve saat girin. Tarih `GG.AA.YYYY`, saat `SS:DD` biçimindedir. Beş, on beş, otuz dakika, bir saat sonrası ve yarın 09.00 düğmeleri hızlı tarih seçer.

Gelişmiş seçeneklerde kategori, öncelik, açıklama, ses, sabitleme, tekrar aralığı, bitiş tarihi ve atlanacak tarihler bulunur. Başlık 200, hatırlatma notu 12.000 karakterle sınırlıdır.

**Çoğalt**, seçili hatırlatmanın bilgileriyle yeni bir taslak açar. Kaydedene kadar yeni kayıt veya alarm oluşmaz. Başlangıç tarihi, tekrar kuralı, açıklama ve tercihler taslağa gelir; tarih/saat değiştirilmezse başlangıcın saniye bilgisi de korunur. Bekleyen alarmlar, ertelemeler ve geçmiş taşınmaz. Tarihi gözden geçirerek kaydedin; zamanı geçmiş bir taslak için normal zamanlama uyarısı geçerlidir.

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

Bildirim kartı ana ekranın sağ alt köşesinde, görev çubuğunun üstünde açılır. Kartta hatırlatmanın adı, saati ve varsa notu görünür. **Tamamla** veya **5 dk ertele** ile işlem yapabilirsin. Diğer süreler, özel erteleme, sessize alma ve atlama için **Diğer** düğmesini kullan. Birden fazla alarm varsa listeden seçim yapabilirsin. Açıkken pencereyi sürükleyebilirsin. Bir sonraki açılışta sağ alt köşeye döner.

Alarm merkezinde **Tamamla**, **Bu tekrarı atla** veya erteleme seçilir. Tamamlamak bir tekrarlı serinin tamamını bitirmez; ilgili oluşumu bitirir. Seriyi durdurmak için ana listeden **Duraklat** seçilir. Ana listeden zamanı gelmeden tamamlanan tekrarlı kayıt bir sonraki zamana ilerler.

Alarm penceresinin X düğmesi görevleri tamamlamaz; pencereyi bir dakika saklar. Yeni alarm gelirse tekrar görünür. **Sesi sustur**, mevcut alarmların tekrar sesini susturur; yeni gelen alarm ayrı değerlendirilir. Sessiz saatler yalnızca sesi etkiler, görünür uyarıyı kaldırmaz. Kritik alarmların sessiz saatleri aşması ayrı tercihtir. Sessiz saatlerin başlangıcı ve bitişi aynıysa tüm gün sessiz kabul edilir.

Zamanlama değişikliği, onayınızla eski bekleyen ve ertelenen alarmları kaldırır. Yalnızca başlık veya not değişikliği bunu yapmaz. Düzenleme sırasında motor kaydı değiştirmişse eski ekranın yeni durumu ezmesine izin verilmez; kayıt yeniden açılır.

## Alarm sesi ve ses seviyesi

**Ayarlar → Alarm sesi** bölümünde 10 seçenek bulunur: Yumuşak Tını, Sıcak Tuşlar, Ahşap Tını, Sakin Melodi, Hafif Arp, Yuvarlak Ton, Nazik Vuruş, Gün Işığı, Sıcak Akor ve İki Nota. Sesler programın içine gömülüdür; ayrı dosya veya internet gerekmez.

Varsayılan **Yumuşak Tını**, yavaşça yükselip sönen yaklaşık 2,8 saniyelik bir sestir. Ani siren veya keskin bip kullanılmaz. Seslerin kişide yarattığı etki değişebilir; belirli bir psikolojik etkiyi engelleme garantisi verilmez.

Yeni veya sıfırlanmış ayarlarda ses seviyesi **%40**, otomatik ses tekrarı **kapalıdır**. Önceden özellikle kaydedilmiş geçerli bir ses seviyesi güncellemede korunur. Seviyeyi 0–100 arasında değiştirebilirsiniz; 0 sesi kapatır. Bu ayar yalnızca Relios sesini değiştirir, Windows'un genel ses seviyesini değiştirmez. Duyulan düzey ayrıca Windows ve ses aygıtı ayarlarına bağlıdır.

**Sesi dinle**, o an seçili sesi ve ekranda yazılı seviyeyi bir kez dinletir. Bu açık kullanıcı isteği, otomatik bildirim sesi veya sessiz saatler kapalı/açık olsa da önizleme yapar. Kaydetmeden dinlemek ayarları, hatırlatmaları, notları veya geçmişi değiştirmez. **Durdur** ile kesilebilir; ses veya seviye değişince, ayarlar kaydedilince ya da pencere kapanınca önizleme durur. Geçersiz seviye veya 0 için ses başlatılmaz.

**Kaydet**, ses seçimini diğer tercihlerle birlikte saklar. **Varsayılan ayarlar**, ses seçimini Yumuşak Tını ve seviyeyi %40'a döndürür; kişisel kayıtları silmez. Tam veri yedekleri ses tercihini de içerir.

Normal alarmlarda sesli bildirimlerin kapalı olması, hatırlatmanın sessiz işaretlenmesi veya ses seviyesinin 0 olması dikkate alınır. Sessiz saatler başlangıcı dahil, bitişi hariç uygulanır. Başlangıç ve bitiş eşitse tüm gün sessizdir; kritik öncelik istisnası ayrıca açılır. Kritik istisna genel ses kapatma, sıfır ses veya mevcut alarmı susturma isteğini geçersiz kılmaz; yeni sesli alarmın mevcut susturmayı kaldırma davranışı korunur.

Seçilen ses oynatılamazsa hatırlatma görünür kalır ve ses hatası gösterilir. Farklı seviyede bir Windows sistem sesi çalınmaz. Gömülü ses dosyasının kendi önbelleği eksik veya bozuksa özgün içerikten yeniden oluşturulur.

## Not defteri

Sol menüdeki **Not defteri** bağımsız bir pencere açar. Aynı anda tek not penceresi kullanılır.

- Düz metin, en fazla 200 karakter başlık ve 100.000 karakter içerik.
- Yazma durduktan yaklaşık 750 ms sonra otomatik kayıt.
- Başka nota geçmeden, not penceresi kapanmadan ve uygulamadan çıkmadan önce kayıt.
- Görünür kayıt durumu; kayıt başarısızsa açık metin korunur, geçiş/kapanış durdurulur.
- Sabitleme, arşiv, çöp kutusu ve geri yükleme; kalıcı silme ayrıca onay ister.
- Başlık ve metinde Türkçe arama. Büyük listelerde en fazla 500 özet gösterilir; toplam sayı belirtilir.
- **Metne aktar**, kaydedilemeyen mevcut editör metnini de dışa aktarabilir.
- **Hatırlatma oluştur**, notun kopyasıyla yeni hatırlatma ekranı açar. Bağlı not alanı bu notu seçer. Açıklamadaki kopya kaydedildiği haliyle kalır. Not 12.000 karakteri aşıyorsa hatırlatma metnini kısaltmak için onay istenir; tam not korunur.

### Bütün notları dışa aktarma

**Tüm notları dışa aktar**, notları normal UTF-8 metin dosyaları içeren bir ZIP paketine yazar. Etkin notların tamamı dahildir; arşiv başlangıçta seçilidir, çöp kutusu ancak ayrıca seçilirse eklenir. Arama filtresi ve listedeki 500 sonuç sınırı bu aktarımı daraltmaz. Başlıklar ve içerikler korunur; aynı adlı notlar birbirinin üzerine yazılmaz.

Önce açık notun kaydı tamamlanır. Başarısız bir kayıt varsa toplu aktarıma geçilmez; açık metni tek not aktarımıyla koruyabilirsiniz. Aktarım sırasında iptal kullanılabilir. Tamamlanmamış paket nihai adla kaydedilmez ve var olan hedef dosyanın üzerine yazılmaz. Toplu aktarım sürerken programdan çıkış veya geri yükleme için işlem tamamlanmalı ya da aktarım penceresinden iptal edilmelidir.

Bu paket Relios olmadan okunabilir. Tam yedek geri yükleme dosyası değildir; metin paketinden uygulamaya toplu not içe aktarma özelliği yoktur.

Ani güç kesintisinde veya süreç sonlandırılmasında son otomatik kayıttan sonraki kısa yazma aralığı kaybolabilir. “Kaydedildi” durumu veritabanı işlemi tamamlandıktan sonra gösterilir. Notlar şifreli kasa değildir; Windows hesabı ve bilgisayar güvenliği geçerlidir.

## Arama, geri alma ve görünüm

Ana listede **Ctrl+N** yeni hatırlatma, **Ctrl+F** arama açar. Not penceresi kendi arama ve yeni not kısayollarını kullanır. Metin alanındayken Ctrl+Z normal metin geri alma davranışını korur.

Ana listede **Geri al / Ctrl+Z**, son tamamlama, duraklatma, çöp kutusuna taşıma veya geri yükleme işlemini geri alır. Bu işlemden sonra kayıt değiştiyse üzerine yazmaz. Düzenleme, kalıcı silme ve uygulama yeniden başlatma için genel işlem geri alma değildir.

Graphite, Soft Slate, Midnight, Warm Paper ve Sistem görünümleri vardır. Ana ekranın menüsü, listesi, araması, durum etiketleri ve diğer pencerelerdeki alanlar aynı renk düzenini kullanır. İşlem çubuğu bir kayıt seçildiğinde veya geri alınabilecek bir işlem olduğunda görünür. Dar pencerede işlemler satıra sığacak biçimde bölünür; uzun içerik kaydırılabilir. Klavye odağı görünür bir çerçeveyle belirtilir. Windows yüksek karşıtlık açıkken sistem renkleri kullanılır. Sabitlenen kayıtlar listede önce gelir. Ayarları sıfırlamak hatırlatmaları, notları veya geçmişi silmez; Windows başlangıç tercihini değiştirmez.

## Veri ve yedek

Normal veri klasörü: `%LOCALAPPDATA%\ReliosReminder`

Taşınabilir veri klasörü: programın yanındaki `Data`.

Ana veri dosyası `reminders.db` dosyasıdır. SQLite çalışırken `-wal` ve `-shm` yardımcı dosyaları bulunabilir. Program çalışırken yalnızca ana dosyayı kopyalayarak tam yedek aldığınızı varsaymayın; uygulamadaki **Tam veri yedeği** işlevini kullanın.

Günlük yedekler kendi `Backups` klasörüne yazılır. En yeni yedek aynı güne, veri şemasına ve geri yükleme durumuna aitse dosyanın sağlamlığı kontrol edilerek yeniden kullanılır. Gün içinde daha sonra yaptığınız değişiklikler bu ilk kopyada bulunmayabilir; güncel kopya için **Tam veri yedeği** kullanın. Ayarlardaki **Son başarılı yedek** bilgisi, kaydedilmiş son başarılı işlemin zamanını gösterir.

Yeni günlük adlar artan sıra numarası ve tarih içerir: `Relios-Daily-00000000000000000001-20261207.db` gibi. Saklama sırası yalnızca bilgisayar tarihine bağlı değildir; saat geriye alındığında yeni oluşturulan kopya en eski sanılarak silinmez. Önceki sürümün tarihli dosyaları da tanınır ve özgün adlarıyla korunur; toplam son 30 yönetilen günlük kopya tutulur. Şema yükseltmesi öncesi `Before-v...` ve geri yükleme öncesi yedekler günlük temizliğe dahil değildir. İlgisiz kullanıcı dosyaları temizlenmez.

Yedekleme bağımsız bağlantı ve ayrı bakım göreviyle küçük adımlarda ilerler; uzun kopya boyunca alarm motorunun ortak veri kilidini tutmaz. Yedek önce geçici dosyada tamamlanır ve bütünlük kontrolünden sonra nihai adıyla görünür. Elle yedekleme sürerken ayarlar penceresinin X düğmesi iptal ister ve güvenli durmayı bekler. Yedek bakımı hata verirse ana pencerede uyarı görünür; alarmlar çalışmayı sürdürür ve on dakika sonra bakım yeniden denenir. Başarılı bakım sonrası uyarı kalkar.

Tam yedek; hatırlatmalar, notlar (arşiv/çöp dahil), bekleyen alarmlar, ayarlar ve geçmişi içerir. JSON yalnızca etkin/duraklatılmış hatırlatma tanımlarını taşır; not defteri, bekleyen alarmlar, ayarlar ve geçmiş tam veri yedeğinin kapsamındadır.

### JSON içe aktarma

**Ayarlar → JSON içe aktar** ile dosya seçildikten sonra önizleme açılır. Yeni kayıtlar, tamamen aynı tanımlar ve aynı başlık/takvimde farklı içerikler ayrı sayılır. Kayıt seçildiğinde gelen ve mevcut bilgiler görülebilir.

Yeni kayıtlar duraklatılmış olarak eklenir. Tamamen aynı tanımlar yeniden eklenmez. İçeriği farklı olanlar başlangıçta eklenmez; **İçeriği farklı olanları ayrı, duraklatılmış kayıt olarak ekle** seçeneğiyle bunların da ayrı kayıt oluşturması seçilebilir. Mevcut kayıtların üzerine yazılmaz. Sonuç, eklenen ve atlanan kayıtları ayrı bildirir. Önizleme açıkken ilgili tanımlar değişmişse işlem uygulanmaz; yeni önizleme gerekir. Geçersiz dosyada yarım aktarım yapılmaz.

İşlem geçmişinde son 1.000 kayıt görünür; veritabanında en fazla 5.000 işlem saklanır. Sınırsız denetim arşivi değildir. Hata günlüğü sınırlandırılmış iki dosya halinde tutulur. Tanılama raporu başlık, içerik, kullanıcı adı ve dosya yolu içermez; otomatik gönderim yapmaz.

**Kayıtları doğrula** ve **Tanılama raporu**, ana kayıt bağlantısını uzun süre kilitlemeden ayrı bir okuma bağlantısı kullanır. İşlem sürerken ayarlar penceresini kapatmak iptal ister; bağlantının güvenli kapanması beklenir. Bu denetimler yalnızca Relios verisine yöneliktir.

### Tam yedekten geri dönüş

1. **Ayarlar → Yedekten geri yükle → Tam yedek seç** yoluyla bir Relios `.db` yedeği seçin.
2. Dosya doğrulanır. Hatırlatma/not sayıları, arşiv ve çöp bilgileri, bekleyen alarmlar ve dosyanın değiştirilme tarihi gösterilir. Bu tarih yedeğin içerdiği son düzenlemenin garantisi değildir.
3. **Bu yedeği geri yükle** düğmesi ve son onay işlemi başlatır. Onaydan önce mevcut kayıtlar değiştirilmez.
4. Uygulama açık notu kaydeder, alarm çalışanını ve veri bağlantılarını kapatır. Tam o andaki mevcut veriyi ayrı tam yedekte korur; seçilen durumu kontrollü biçimde uygular.
5. Yeni ana pencere **Duraklatılanlar** bölümünde açılır. Yedekte etkin olan tüm hatırlatmalar duraklatılmıştır. Tarihlerini ve açıklamalarını inceleyerek istediklerinizi etkinleştirin.

Bekleyen ve ertelenen alarm kayıtları korunur; ilgili hatırlatma yeniden etkinleştirilince çalışabilir. Geri yükleme, yedekteki kayıtları mevcut kayıtlarla birleştirmez: programın veri durumunu yedekteki durumla değiştirir. Önceki durumun yedeği ayrıca korunur.

Eski veri biçimi 1, 2 veya 3 olan yedekler ayrı geçici kopyada güncel biçime dönüştürülür; seçilen özgün yedek değiştirilmez. Daha yeni veya uyumsuz biçim, bozuk içerik, geçersiz kayıt ilişkileri ve beklenmeyen şema reddedilir. İşlem yarıda kalırsa başlangıç denetimi tamamlanmış geri yüklemeyi veya işlem öncesi korunan durumu belirler; sessizce boş bir veritabanı açıp devam edilmez. İptal isteği tamamlanmış bir işlemi geriye sarma garantisi değildir; uygulama son kesin durumu bildirir.

Geri yükleme sonrası yeni bir günlük yedek gerekirse aynı günün işlem öncesi kopyası yeniden kullanılmaz. Yedekler programın kendi verilerine aittir; bu bölüm sistem veya disk bakım aracı değildir.

Daha yeni şemayı eski programla açma denemesi reddedilir. Eski sürüme dönmeniz gerekirse o sürüme uygun yükseltme öncesi yedeği kullanın. Otomatik sürüm düşürme veya sessizce boş veritabanıyla devam etme yapılmaz.

## 0.6.8’de içe aktarma ve kategori arası açıklaması

- JSON içe aktarmada başlıklar büyük/küçük harf ve Türkçe ı/i/İ farkı gözetilmeden eşleştirilir. “Su faturası” ile “SU FATURASI” gibi yalnız harfleri farklı kayıtlar “Farklı içerik” olarak gösterilir ve varsayılan seçimle yeniden eklenmez.
- Kategori arasında alınmış tam yedeği geri yükledikten sonra bir hatırlatmayı elle etkinleştirip yeniden duraklatırsan, aradaki ilk kaçan tekrarı korunur. Hatırlatmayı daha sonra etkinleştirdiğinde bu tekrar bir kez gecikmiş alarm olarak gelir. Aradaki tekrarların atlanmasını istiyorsan hatırlatmayı ara bitene kadar etkin bırak: kategori arası sürerken alarm vermez, dönüşte aradaki tekrarlar atlanır.

## 0.6.7’de alarm ve veri davranışı

- **Bu tarihi taşı** gösterilmiş bir alarmın ön uyarılarını yeni tarihe göre kurar. **Ertele** ise yalnızca ana alarmı erteler.
- Tam yedek önizlemesi kategori dönüşünde atlanacak tekrarları zamanı gelmiş sayısından çıkarır. Geri yüklenmiş bir hatırlatmayı elle etkinleştirip yeniden duraklatırsan son kararın korunur.
- Tamamlamadan itibaren dakika ve saat tekrarları, saatin geri alındığı gün de seçilen süre dolduğunda çalışır.
- JSON karşılaştırmasında ön uyarılar, gün içi iş, saatli uyarı ve tekrarın başlangıç tercihi görünür. TXT ajanda ayın sıralı günü için kaç ayda bir tekrarlandığını yazar.
- Değişiklik yapılmamış Ayarlar penceresi Windows oturumunun kapanmasına izin verir. Kaydedilmemiş tercihler ve devam eden veri işlemleri korunur.

## 0.6.6’da kategori araları ve veri aktarımı

- Kategoriye ara verdiğinde, ekranda kısa süre kalan eski karttan alarmı tamamlamak, atlamak veya ertelemek mümkün olmaz. Tek seferlik alarm dönüş gününde yeniden görünür.
- Ara sırasında alınan tam yedeği geri yüklediğinde, araya denk gelen tekrarlar atlanır. Geri yüklemenin duraklattığı hatırlatmaları yine kendin etkinleştirirsin.
- Tam yedek önizlemesindeki zamanı gelmiş hatırlatma sayısı, süresi dolmuş ertelemeleri de içerir. Aynı hatırlatma bir kez sayılır.
- JSON dosyası en fazla 128 MiB ve 10.000 hatırlatma içerebilir. Sınır dışa ve içe aktarımda denetlenir. Daha büyük arşivleri taşımak için tam veritabanı yedeğini kullan.
- Bugüne saatsiz iş kaydederken geçmiş tarih onayı çıkmaz. Geçmiş bir güne saatsiz iş eklediğinde onay metni bunun saatsiz bir iş olduğunu belirtir.

## 0.6.5’te alarm ve gün listesi

- Açık bir alarmı başka tarihe taşırsan eski bildirim kartındaki düğmeler yeni tarihteki alarmı değiştiremez.
- Bir tamamlamayı geri aldığında, sonraki tekrar için kapattığın veya ertelediğin ön uyarı kararın korunur.
- Saatsiz bir işi **Bu tarihi taşı** ile bugüne alabilirsin. İş **Bugün** listesine girer ve sessiz kalır.
- **Ertelendi** etiketi listede görünen tarihe aittir. Saatli uyarısı geçen bir günlük iş **Gecikenler** listesinde **Gecikti** olarak görünür.

## 0.6.1 zamanlama düzeltmeleri

- Kategoriye ara verdiğinde başlangıç anı kaydedilir. O andan önce beklemeye giren ve zamanı gelmiş alarmlar dönüşte yeniden görünür. 0.6.0 yalnızca başlangıç gününü kaydettiği için, önceden açılmış bir aranın ilk gününde bekleyen kayıtlar korunur.
- **Bu tarihi taşı** ve **Tamamla**, seçilen listede gördüğün tarihe uygulanır. Aynı tarihi yeniden taşıdığında sonraki haftanın planı korunur.
- Taşınan ana alarm sonradan ertelenirse o iş için yeni bir ön uyarı üretilmez.
- Saatsiz tekrarlı işlerde bugünün ve önceki günün açık işleri ayrı tutulur. **Bugün** ekranından tamamlama önceki günü kapatmaz.
- 0.6.0 veri dosyası ilk açılışta `Backups/Before-v5-….db` olarak yedeklenir. Daha eski biçimlerin kendi yükseltme yedekleri de korunur.

## Planlama ve kurtarma

- **Tekrarı tamamladığım tarihten say** gelişmiş seçeneklerdedir. Dakika, saat, gün, hafta, ay ve yıl aralıkları için kullanılabilir. Alarm beklerken sonraki tarih oluşmaz. Tamamlandığında gün ve daha uzun aralıklar seçili saati korur. Eski kayıtlar ilk tarihe bağlı kalır.
- **Bu tarihi taşı** ana listedeki seçili hatırlatmanın sıradaki planlı tarihini tek seferlik değiştirir. Diğer tekrarlar ilk takvimde kalır. Taşınan uyarı ve tarihi TXT ajandada da görünür.
- **Ön uyarılar** alanına en fazla on farklı gün sayısı girilebilir (örneğin `30, 7, 1`). Sıradaki planlanmış tarih ve taşınmış tarihler için çalışır. Program birden fazla eşiği kapalı geçirdiyse en yakın ön uyarıyı gösterir. Ön uyarıyı kapatmak ana işi bitirmez.
- **Gün içinde yapılacak iş** seçilince saat zorunluluğu kalkar. İş Bugün listesinde görünür. **Bitmediyse seçili saatte hatırlat** açılırsa o gün için ayrıca saat belirlenebilir.
- **Tamamlamayı geri al** son tamamlamayı ve ilgili tarihi aynı oturumda geri getirir. Son alarm tamamlandığında düğme kısa süre alarm merkezinde görünür. Ana penceredeki **Geri al** ya da Ctrl+Z de kullanılabilir. Sonradan değişen kaydın üstüne yazılmaz.
- **Bağlı not** mevcut bir notu seçer. Ana listeden veya alarm penceresinden güncel not açılabilir. Not silinirse hatırlatma korunur.
- **Ayarlar → Kategoriye ara ver** seçili kategorideki işleri ve dönüş gününü gösterir. Dönüş günü dahildir: alarmlar o gün yeniden başlar. Ara sırasında kaçan tek seferlik işler alarm merkezinde birlikte gösterilir; tekrarlılar sonraki olağan tarihlerinden ilerler.
- **Ayarlar → Ajandayı TXT olarak aktar** çöp kutusu dışındaki hatırlatmaları, tekrarlarını, ön uyarıları, taşınan tarihleri ve bekleyen ertelemeleri okunabilir Türkçe metin olarak kaydeder. Tam geri yükleme için SQLite tam yedeğini kullan.
- **Yedekten kurtar** veri dosyası açılmadığında başlangıçta sunulur. Yedek önce doğrulanır ve kayıt sayıları gösterilir. Onayla birlikte ayrı bir veritabanı etkinleştirilir. Önceki dosya ve SQLite yan dosyaları aynı konumda kalır. İlk açılışta geri dönen hatırlatmalar duraklatılmıştır.
- Eski biçim 3 için ilk yükseltmede `Backups/Before-v4-….db` oluşturulur. 0.5.0'a dönmek gerekirse bu eski biçim kopyasını kullan. 0.6.0 ile oluşturulan tam yedekler not bağlantılarını ve kategori aralarını da taşır. JSON aktarımında başka bir veritabanındaki numaranın yanlış nota bağlanmaması için not bağlantısı aktarılmaz.

## Test ve destek sınırı

Otomatik kontroller kaynak/SQL yapısını, gerçek .NET mantığını ve Windows üzerinde WPF pencere/etkileşimlerini ayrı ayrı sınar. Test raporları hangi kaynak değişikliğinde çalıştığını gösterir. Gerçek hoparlör sesi, belirli bir bilgisayarın uyku davranışı, her DPI/ekran düzeni ve yıllarca kesintisiz çalışma için aynı kapsamda kanıt oluşturmaz.

Programın kaynakları ve veri aktarım yolu korunur; işletim sistemi ve bağımlılıklar değiştikçe bakım gerekir. Temel amaç sade, kontrol edilebilir ve uzun süre bakımı yapılabilir bir uygulamadır.
