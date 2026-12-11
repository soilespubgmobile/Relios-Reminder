# Relios Reminder

Çevrimdışı çalışan, Türkçe arayüzlü Windows hatırlatma uygulaması ve sade not defteri.

**Sürüm 0.6.8 · Windows x64.** Tamamlamaya bağlı tekrar, tek tarihi taşıma, gün bazlı ön uyarılar, tamamlamayı geri alma, gün içinde işler, not bağlantısı, kategoriye ara verme, Türkçe TXT ajanda ve açılışta yedekten kurtarma içerir. Eski veri dosyaları ilk açılışta yedeklenerek yükseltilir. Yerel Windows derlemesi test raporlarını `artifacts/` altına yazar. GitHub üzerinden yürütülen derlemelerin sonuçları [Actions](https://github.com/soilespubgmobile/Relios-Reminder/actions/workflows/windows-ci.yml) sayfasındadır. Raporu değerlendirirken kaynak sürümü ve EXE’nin SHA-256 özetini karşılaştır.

## Kapsam

- Tek seferlik ve tekrarlanan hatırlatmalar; hafta içi, seçili günler, ay sonu ve ayın sıralı günü.
- Bağımsız erteleme, açılışta gecikmiş alarmları yakalama, kalıcı alarm kuyruğu.
- Atlanacak tarihler, tekrar bitiş tarihi ve sonraki 10 zamanın önizlemesi.
- Alarm merkezi, sessiz saatler, isteğe bağlı ses tekrarı ve kritik öncelik.
- EXE içinde 10 özgün alarm sesi; seçilebilir yumuşak tınılar, kaydetmeden dinleme ve varsayılan %40 uygulama ses seviyesi.
- Otomatik kaydedilen düz metin notlar; Türkçe arama, sabitleme, arşiv, çöp kutusu, tek not veya toplu TXT/ZIP aktarımı ve nottan hatırlatma.
- Alarm taramasından ayrı, iptal edilebilir tam yedekleme; son başarılı yedek zamanı ve sıra numarasına göre son 30 günlük kopya.
- İçerik önizlemeli tam yedek geri yükleme; işlem öncesi güncel verinin korunması, eski yedeklerin ayrı kopyada dönüştürülmesi ve geri yüklenen etkin hatırlatmaların duraklatılması.
- JSON içe aktarmada yeni, aynı ve içeriği farklı kayıtların önizlemesi; açık tercih olmadan farklı içeriklerin aktarılmaması.
- Hatırlatmayı düzenlenebilir yeni taslak olarak çoğaltma; ikinci açılışta çalışan pencereyi öne getirme.
- Tamamlama/duraklatma/silme/geri yükleme için güvenli tek adım geri alma; sınırlı işlem geçmişi.
- Tutarlı renkler, vektör simgeler, sade liste ve bağlamsal işlemler; beş görünüm seçeneği, klavye odağı ve sistem yüksek karşıtlık desteği.
- Tek EXE dağıtımı; gömülü çalışma zamanı, SQLite ve alarm sesi, ayrı .NET kurulumu gerektirmez.

Uygulama hesabı, internet bağlantısı veya sunucu gerektirmez. Reklam, telemetri, bulut eşitlemesi, disk temizleme ve sistem bakım araçları içermez. GitHub yalnızca kaynak kod, derleme ve test için kullanılır.

## Kullanım

Windows x64 için uygulama **tek `ReliosReminder.exe` dosyasıdır**. İlgili kaynak değişikliğinin başarılı Actions çalışmasındaki `Relios-win-x64-candidate` çıktısı bu EXE ile isteğe bağlı doğrulama için SHA-256 metnini içerir. GitHub çıktıyı ZIP içinde sunar; EXE’yi normal bir klasöre çıkarıp çift tıklayın. EXE doğrudan indirildiyse ayrıca arşiv açmak gerekmez.

Hatırlatmalar ve notlar normal kullanımda `%LOCALAPPDATA%\ReliosReminder` altında saklanır. Program kendi veri, yedek, günlük ve ses önbelleği dosyalarını oluşturur; yerel çalışma zamanı bileşenleri Windows geçici klasörüne otomatik açılır. Taşınabilir veri modu için EXE `--portable` parametresiyle açılır. Tek uygulama dosyası dağıtımı, verilerin EXE içine yazıldığı anlamına gelmez.

Ayrı .NET kurulumu gerektirmeyen paket oluşturulur. Kaynak kodun derlenmesi için `global.json` içindeki SDK ve derleme sırasında paket kaynaklarına erişim gerekir. Programın normal çalışması çevrimdışıdır.

- [Kullanım, veri konumu ve kurtarma](KULLANIM.md)
- [Test kapsamı ve gerçek cihaz sınırları](WINDOWS-TEST-PLANI.md)
- [Doğrulama sonuçlarının nasıl okunacağı](TEST-SONUCLARI.txt)

## Kaynaktan derleme

```powershell
.\Build-Windows.ps1
```

Betik kilitli bağımlılıklarla geri yükler, C# testlerini çalıştırır ve bağımsız tek EXE üretir. Yayımlama klasöründe yalnızca EXE bulunmasını zorunlu tutar. Aynı EXE’yi yeni, boş bir klasöre kopyalar; boş bir yerel bileşen önbelleğiyle gerçek WPF ve SQLite senaryolarını çalıştırır. EXE’nin değişmediğini, yanına bağımlılık dosyası gerekmediğini ve SHA-256 özetini denetler. Çıktı klasörü zaten varsa üzerine yazmaz.

Bağımlılık değişikliğinde geliştirici `-UpdateLockFiles` ile kilitleri bilinçli olarak yeniler ve sonuçları inceler. Önceden geri yüklenmiş paketlerle `-OfflineBuild` kullanılabilir. ARM64 çapraz derlemesi mümkün olsa da x64 üzerinde ARM64 çalıştırma testi yapıldığı anlamına gelmez.

## Uzun süreli bakım yaklaşımı

Kaynak kod, sürümlü veri şeması, geri dönüş için yükseltme öncesi yedekler, sabitlenmiş araçlar ve tekrarlanabilir testler korunur. Windows ve .NET desteği değiştikçe bakım gerekir. Elektrik kesintisi, donanım arızası, kullanıcı tarafından silinen veri veya işletim sisteminin uygulamayı durdurması için mutlak güvence verilemez.
