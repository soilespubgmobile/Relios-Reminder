# Relios Reminder

Çevrimdışı çalışan, Türkçe arayüzlü Windows hatırlatma uygulaması ve sade not defteri.

**Sürüm: 0.3.0 aday.** Windows derleme ve test sonuçları [Actions](https://github.com/soilespubgmobile/Relios-Reminder/actions/workflows/windows-ci.yml) sayfasında, çalıştırılan kaynak değişikliğiyle birlikte görülebilir. Bu sürüm için gerçek C# ve WPF sonuçları ancak ilgili çalışmanın raporlarıyla doğrulanır; önceki sürümün başarılı sonucu yeni kaynak değişikliğine taşınmaz.

## Kapsam

- Tek seferlik ve tekrarlanan hatırlatmalar; hafta içi, seçili günler, ay sonu ve ayın sıralı günü.
- Bağımsız erteleme, açılışta gecikmiş alarmları yakalama, kalıcı alarm kuyruğu.
- Atlanacak tarihler, tekrar bitiş tarihi ve sonraki 10 zamanın önizlemesi.
- Alarm merkezi, sessiz saatler, isteğe bağlı ses tekrarı ve kritik öncelik.
- Otomatik kaydedilen düz metin notlar; Türkçe arama, sabitleme, arşiv, çöp kutusu, tek not veya toplu TXT/ZIP aktarımı ve nottan hatırlatma.
- Alarm taramasından ayrı, iptal edilebilir tam yedekleme; son başarılı yedek zamanı ve sıra numarasına göre son 30 günlük kopya.
- İçerik önizlemeli tam yedek geri yükleme; işlem öncesi güncel verinin korunması, eski yedeklerin ayrı kopyada dönüştürülmesi ve geri yüklenen etkin hatırlatmaların duraklatılması.
- JSON içe aktarmada yeni, aynı ve içeriği farklı kayıtların önizlemesi; açık tercih olmadan farklı içeriklerin aktarılmaması.
- Hatırlatmayı düzenlenebilir yeni taslak olarak çoğaltma; ikinci açılışta çalışan pencereyi öne getirme.
- Duraklatma/silme/geri yükleme için güvenli tek adım geri alma; sınırlı işlem geçmişi.
- Beş görünüm seçeneği; klavye kullanımı, sistem yüksek karşıtlık desteği.

Uygulama hesabı, internet bağlantısı veya sunucu gerektirmez. Reklam, telemetri, bulut eşitlemesi, disk temizleme ve sistem bakım araçları içermez. GitHub yalnızca kaynak kod, derleme ve test için kullanılır.

## Kullanım

Windows x64 için aday paket, ilgili kaynak değişikliğinin başarılı Actions çalışmasındaki `Relios-win-x64-candidate` çıktısında bulunur. İndirilen dış ZIP içindeki `Relios-win-x64.zip` dosyasını da tamamen çıkarıp `ReliosReminder.exe` çalıştırılır. Taşınabilir kullanım için `Portable.cmd` açılır. Uygulamayı ZIP içinden çalıştırmayın.

Ayrı .NET kurulumu gerektirmeyen paket oluşturulur. Kaynak kodun derlenmesi için `global.json` içindeki SDK ve derleme sırasında paket kaynaklarına erişim gerekir. Programın normal çalışması çevrimdışıdır.

- [Kullanım, veri konumu ve kurtarma](KULLANIM.md)
- [Test kapsamı ve gerçek cihaz sınırları](WINDOWS-TEST-PLANI.md)
- [Doğrulama sonuçlarının nasıl okunacağı](TEST-SONUCLARI.txt)

## Kaynaktan derleme

```powershell
.\Build-Windows.ps1
```

Betik kilitli bağımlılıklarla geri yükler, C# testlerini çalıştırır, uygulamayı bağımsız paketler, gerçek WPF sürecinde arayüz senaryolarını yürütür ve ZIP ile SHA-256 dosyasını üretir. Çıktı klasörü zaten varsa üzerine yazmaz.

Bağımlılık değişikliğinde geliştirici `-UpdateLockFiles` ile kilitleri bilinçli olarak yeniler ve sonuçları inceler. Önceden geri yüklenmiş paketlerle `-OfflineBuild` kullanılabilir. ARM64 çapraz derlemesi mümkün olsa da x64 üzerinde ARM64 çalıştırma testi yapıldığı anlamına gelmez.

## Uzun süreli bakım yaklaşımı

Kaynak kod, sürümlü veri şeması, geri dönüş için yükseltme öncesi yedekler, sabitlenmiş araçlar ve tekrarlanabilir testler korunur. Windows ve .NET desteği değiştikçe bakım gerekir. Elektrik kesintisi, donanım arızası, kullanıcı tarafından silinen veri veya işletim sisteminin uygulamayı durdurması için mutlak güvence verilemez.
