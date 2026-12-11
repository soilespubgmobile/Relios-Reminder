# Relios Reminder · Claude için çalışma notu

## Buradan başla

11 Aralık 2026’da kurulu 0.6.7’nin son kapsamlı incelemesi tamamlandı ([GitHub issue #3](https://github.com/soilespubgmobile/Relios-Reminder/issues/3)). İki düşük önemli bulgudan biri gerçek hataydı: JSON içe aktarmada Türkçe ı/İ harfleri başlık eşleşmesini bozuyor, yalnız harf farkı olan kayıt yeni sayılıp yinelenen kopya ekleniyordu. **0.6.8** bunu düzeltir ve kalıcı test ekler. Diğer bulgu, kategori arasında geri yüklenip elle yeniden duraklatılan hatırlatmanın aradaki ilk tekrarı korumasıdır. Bu, 0.6.7’de bilerek kurulan ve testle doğrulanan davranıştır. Kod değiştirilmedi, KULLANIM.md’de açıklandı. Sıradaki iş 0.6.8’i Actions’ta ve PC’de sınamak, ardından kullanıcının onayıyla kurmak.

0.6.8 dalı `relios-0.6.8`, inceleme dalı `inceleme/0.6.7-devir` üzerinden açıldı. O dal da 0.6.7 kaynak commit’i `ffaa54f879583f048430a3e60d7a628a83948119` üzerindedir. 0.6.7’nin [sürüm PR’ı #2](https://github.com/soilespubgmobile/Relios-Reminder/pull/2) açık, `main` daha eski. Temiz bir çalışma klasörü edinmek için:

```powershell
git clone --branch relios-0.6.8 https://github.com/soilespubgmobile/Relios-Reminder.git Relios-Reminder-0.6.8
Set-Location Relios-Reminder-0.6.8
git rev-parse HEAD
```

## Windows’ta testleri çalıştır

Windows x64, `global.json` ile sabitlenmiş .NET SDK 10.0.404 ve Python 3.13 kullanılıyor. Aşağıdaki komutları temiz checkout’un kökünde sırayla çalıştır. Derleme betiği kilitli bağımlılıkları geri yükler, çekirdek testlerini çalıştırır, tek EXE yayımlar ve onu geçici klasörde gerçek WPF kontrolleriyle sınar. Betik önceki bir `dist/Relios-win-x64` klasörü bulursa yeni bir checkout kullan.

```powershell
python tools/verify_source.py
if ($LASTEXITCODE) { throw 'Kaynak veya SQLite denetimi başarısız.' }
./Build-Windows.ps1 -Runtime win-x64
python tools/test_offline_windows.py dist/Relios-win-x64/ReliosReminder.exe artifacts/wpf-offline-win-x64.txt
if ($LASTEXITCODE) { throw 'AppContainer testi başarısız.' }
```

0.6.8 kurulana kadar kullanıcının PC’sinde dağıtılan dosya `Downloads\Yeni klasör\ReliosReminder-0.6.7.exe` altında. Yerel testte bu dosyayı da dene. `--smoke-test` geçici bir veritabanı oluşturur. Komutlar aşağıda test için ayrı bir rapor klasörü açar.

```powershell
$exe = Join-Path $env:USERPROFILE 'Downloads\Yeni klasör\ReliosReminder-0.6.7.exe'
$expected = '26608e2050248be114fc6d4ffa0aa1652c0115cea459bb2fdb3af56eb8410072'
if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $expected) { throw 'Dağıtım dosyasının kimliği farklı.' }
$dir = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('Relios-review-' + [guid]::NewGuid().ToString('N')))
$ui = Join-Path $dir.FullName 'wpf.txt'
$p = Start-Process -FilePath $exe -ArgumentList @('--smoke-test', ('"{0}"' -f $ui)) -PassThru -Wait
if ($p.ExitCode -ne 0) { throw 'Kurulu EXE arayüz testinde hata verdi.' }
Select-String -LiteralPath $ui -Pattern '^RESULT'
python tools/test_offline_windows.py "$exe" (Join-Path $dir.FullName 'offline.txt')
if ($LASTEXITCODE) { throw 'Kurulu EXE çevrimdışı testte hata verdi.' }
```

**GitHub Actions.** Actions sekmesinde **Windows quality gate → Run workflow** yolunu kullan ve dal olarak `relios-0.6.8` seç. GitHub CLI kullanılıyorsa eşdeğer komut `gh workflow run windows-ci.yml --ref relios-0.6.8`. GitHub'da çalıştırma yetkisi ve yerel PC erişimi ayrı ayrı gerekir. Bulut koşusu ile kullanıcının PC’sindeki çalıştırmanın sonuçlarını ayrı raporla. [İş akışı](.github/workflows/windows-ci.yml) · [0.6.7 sürüm koşusu](https://github.com/soilespubgmobile/Relios-Reminder/actions/runs/48441207868)

## İncelenecek kod

| Davranış | Uygulama kodu | Mevcut testler |
|---|---|---|
| Tarih taşıma, erteleme, tamamlama, geri alma, saat değişimi | `src/Relios.Core/Store.Planning.cs`, `Store.Completion.cs`, `Store.cs`, `Reminder.cs` | `tests/Relios.Tests/Program.cs`, `WorkerTests.cs` |
| Yedek, kategori arası ve eski veriler | `src/Relios.Core/Recovery.cs`, `Store.Backup.cs` | `tests/Relios.Tests/RecoveryTests.cs`, `BackupTests.cs` |
| JSON farkları, TXT ajanda ve Windows kapanışı | `src/Relios.App/ImportWindow.cs`, `SettingsWindow.cs`, `MainWindow.xaml.cs`, `src/Relios.Core/Store.Planning.cs` | `src/Relios.App/FeatureSmokeTests.cs`, `tests/Relios.Tests/TransferTests.cs` |

Sürüm kurulurken kurulu 0.6.7 ile eski 0.6.0 ve 0.6.6 EXE’leri ayrı bir ağsız ortamda aynı geçici veriyle açıldı. Yeni incelemede bir hata aranırken bu senaryoyu tekrarla. Alarmın bir kez teslim edildiğini geçmiş kaydından doğrula. Windows uyku/uyanma ve fiziksel ses için hangi gözlemin gerçekten yapıldığını belirt.

## Proje kuralları ve teslim

- Uygulama tüm işlevlerini çevrimdışı gerçekleştirmeli. Uygulama koduna ağ istemcisi, telemetri veya çevrimiçi güncelleme eklenmemeli. Dağıtım tek, kendine yeterli Windows x64 EXE. Veri, yedek ve çalışma önbelleği yerel diskte.
- Eski kayıtlar, not bağlantıları, ertelemeler, tercihler ve geçmiş korunmalı. 0.6.7 ve 0.6.8’in SQLite şeması 5. Denemelerde geçici kayıt kullan. Kişisel veritabanını, yedekleri veya özel günlükleri herkese açık depoya gönderme.
- Bu incelemenin teslimi Türkçe bir rapor. Kod değişikliği sonraki görev olarak istendiğinde her doğrulanmış hataya kalıcı test ekle ve GitHub Actions ile PC testlerini tekrarla.
- Bir sonraki sürüme geçiş istendiğinde Actions’ın ürettiği EXE’nin SHA-256 özetini doğrula, aynı dosyayı PC’de test et, tutarlı SQLite yedeği al ve sürümlü EXE’yi aynı klasöre koy. Ardından çalışan işlem, Windows başlangıç yolu ve veri bütünlüğünü kontrol et.

[Kullanım kılavuzu](KULLANIM.md) · [Windows test planı](WINDOWS-TEST-PLANI.md)
