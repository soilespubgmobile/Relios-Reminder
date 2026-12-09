using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Relios.Core;

namespace Relios.App;

/// <summary>Prepares a private snapshot; only the owner can stop the app and apply it.</summary>
internal sealed class RestoreWindow : Window
{
    private readonly string activePath;
    private readonly TextBlock source, status;
    private readonly StackPanel preview;
    private readonly Button choose, restore, cancel;
    private CancellationTokenSource? preparation;
    private PreparedRestore? candidate;
    private bool accepted, closeRequested;
    internal PreparedRestore? Prepared { get; private set; }
    internal string StatusMessage=>status.Text;
    internal RestorePreview? CurrentPreview => candidate?.Preview;

    private readonly bool rescue;
    internal RestoreWindow(string activePath,bool rescue=false)
    {
        this.activePath = activePath;this.rescue=rescue;
        Ui.Window(this, "Relios Reminder · Yedekten geri yükle", 610, 620);
        var body = Ui.Body("Yedekten geri yükle", "Daha önce oluşturulmuş bir Relios tam yedeğini seç. Önce içeriği doğrulanır ve özeti gösterilir.");
        source = Ui.Text("Henüz yedek seçilmedi.", 13, "Muted");
        body.Children.Add(source);
        choose = Ui.Button("Tam yedek seç", Choose);
        body.Children.Add(choose);
        preview = new StackPanel { Margin = new Thickness(0, 12, 0, 12) };
        body.Children.Add(preview);
        body.Children.Add(Ui.Text(rescue?"Kurtarılan veri ayrı bir veritabanında açılır. Önceki dosyalar yerlerinde korunur.":"Geri yükleme, programdaki hatırlatmaları, notları, ayarları ve geçmişi seçilen yedekteki durumla değiştirir. Mevcut durum, işlemden önce ayrı bir tam yedekte korunur.", 13, "Muted"));
        body.Children.Add(Ui.Text("Geri yüklenen etkin hatırlatmalar duraklatılır. Bekleyen ve ertelenen alarmlar korunur; hatırlatmayı yeniden etkinleştirdiğinde çalışabilir. Geri yükleme sonrasında Duraklatılmış bölümünü gözden geçir.", 13, "Muted"));
        status = Ui.Text("", 13, "Muted");
        body.Children.Add(status);
        var actions = new WrapPanel();
        restore = Ui.Button("Bu yedeği geri yükle", Confirm, true);
        restore.IsEnabled = false;
        cancel = Ui.Button("Vazgeç", Close);
        actions.Children.Add(restore); actions.Children.Add(cancel);
        body.Children.Add(actions);
        Content = Ui.Scroll(body);
        Closing += BeforeClose;
        Closed += (_, _) => { if (!accepted) candidate?.Dispose(); };
    }

    private async void Choose()
    {
        if (preparation is not null) return;
        var dialog = new OpenFileDialog
        { Title = "Relios tam yedeğini seç", Filter = "Relios veritabanı (*.db)|*.db", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        await PreparePathAsync(dialog.FileName);
    }

    internal async Task PreparePathAsync(string path)
    {
        if (preparation is not null) return;
        candidate?.Dispose(); candidate = null;
        preview.Children.Clear(); restore.IsEnabled = false; choose.IsEnabled = false;
        source.Text = System.IO.Path.GetFileName(path);
        status.Text = "Yedek doğrulanıyor. Mevcut kayıtların korunuyor…";
        using var cancellation = new CancellationTokenSource();
        preparation = cancellation;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var zone = TimeZoneInfo.Local;
            candidate = await Task.Run(() => Recovery.Prepare(path, activePath, now, zone, cancellation.Token));
            if (closeRequested) return;
            ShowPreview(candidate.Preview);
            status.Text = "Yedek doğrulandı. Henüz mevcut verilerde değişiklik yapılmadı.";
            restore.IsEnabled = true;
        }
        catch (OperationCanceledException) { status.Text = "Yedek hazırlığı iptal edildi. Mevcut veriler değişmedi."; }
        catch (Exception ex) { status.Text = "Yedek kullanılamadı: "+ex.Message; if (!closeRequested) Ui.Error(this, ex); }
        finally
        {
            preparation = null;
            choose.IsEnabled = true;
            if (closeRequested) Close();
        }
    }

    private void ShowPreview(RestorePreview value)
    {
        preview.Children.Clear();
        preview.Children.Add(Ui.Text("Seçilen yedeğin içeriği", 18, "Fg", true));
        preview.Children.Add(Ui.Text("Dosya değiştirilme tarihi: " + value.SourceModifiedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ui.Tr), 13, "Muted"));
        preview.Children.Add(Ui.Text($"{value.ReminderCount} hatırlatma · {value.NoteCount} not", 16, "Fg", true));
        preview.Children.Add(Ui.Text($"Notların {value.ArchivedNoteCount} tanesi arşivde, {value.TrashedNoteCount} tanesi çöp kutusunda.", 13, "Muted"));
        preview.Children.Add(Ui.Text($"{value.ActiveReminderCount} etkin hatırlatma duraklatılacak. {value.PendingAlarmCount} bekleyen/ertelenen alarm kaydı var.", 13, "Muted"));
        if (value.OverdueReminderCount > 0)
            preview.Children.Add(Ui.Text($"Yedekte zamanı gelmiş {value.OverdueReminderCount} etkin hatırlatma var. Yeniden etkinleştirmeden önce tarihlerini gözden geçir.", 13, "Fg"));
        if (value.SourceSchemaVersion < 5)
            preview.Children.Add(Ui.Text("Eski yedek, bu sürüme uygun biçime ayrı bir kopyada dönüştürüldü. Seçtiğin özgün yedek korundu.", 13, "Muted"));
    }

    private void Confirm()
    {
        if (preparation is not null || candidate is null) return;
        var value = candidate.Preview;
        if (MessageBox.Show(this,
            rescue?$"Ayrı bir veri dosyasında {value.ReminderCount} hatırlatma ve {value.NoteCount} not kurtarılsın mı? Eski dosyalar korunur.":$"Mevcut veriler, seçilen yedekteki {value.ReminderCount} hatırlatma ve {value.NoteCount} notla birlikte değiştirilsin mi?\n\nMevcut durumun tam yedeği korunacak. Etkin hatırlatmalar duraklatılmış olarak açılacak.",
            "Yedekten geri yükle", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        accepted = true;
        Prepared = candidate;
        DialogResult = true;
    }

    private void BeforeClose(object? sender, CancelEventArgs e)
    {
        if (preparation is null) return;
        closeRequested = true;
        e.Cancel = true;
        cancel.IsEnabled = false;
        status.Text = "Yedek hazırlığı durduruluyor…";
        preparation.Cancel();
    }
}
