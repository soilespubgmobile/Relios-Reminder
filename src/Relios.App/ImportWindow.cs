using Relios.Core;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Relios.App;

internal sealed class ImportWindow : Window
{
    private readonly Store store;
    private readonly ImportPreview preview;
    private readonly ListBox list = new() { DisplayMemberPath = "Label" };
    private readonly ComboBox filter;
    private readonly CheckBox includeConflicts = Ui.Check("İçeriği farklı olanları ayrı, duraklatılmış kayıt olarak ekle", false);
    private readonly TextBox incoming = DetailsBox();
    private readonly TextBox existing = DetailsBox();
    private readonly TextBlock existingLabel = Ui.Text("Mevcut kayıt", 13, "Muted", true);
    private readonly TextBlock detailHint = Ui.Text("", 12, "Muted");
    private readonly TextBlock result = Ui.Text("", 13, "Muted");
    private readonly Button apply;
    private readonly Button close;
    private bool busy;
    internal ImportResult? Result { get; private set; }

    internal ImportWindow(Store store, ImportPreview preview)
    {
        this.store = store; this.preview = preview;
        Ui.Window(this, "İçe aktarma önizlemesi · Relios Reminder", 940, 720);
        MinWidth = 720; MinHeight = 560; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new StackPanel();
        heading.Children.Add(Ui.Text("İçe aktarma önizlemesi", 23, "Fg", true));
        heading.Children.Add(Ui.Text($"{preview.NewCount:N0} yeni · {preview.IdenticalCount:N0} aynı · {preview.ConflictCount:N0} farklı içerik", 14, "Fg", true));
        heading.Children.Add(Ui.Text("Mevcut kayıtlar korunur. Eklenen hatırlatmalar duraklatılmış olarak başlar. Aynı kayıtlar yeniden eklenmez.", 13, "Muted"));
        filter = Ui.Choice(new[] { "Tüm kayıtlar", "Yeni kayıtlar", "Farklı içerikler", "Aynı kayıtlar" }, preview.ConflictCount > 0 ? "Farklı içerikler" : "Tüm kayıtlar");
        Ui.Field(heading, "Göster", filter); root.Children.Add(heading);

        var workspace = new Grid { Margin = new Thickness(0, 4, 0, 12) };
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        list.Margin = new Thickness(0, 0, 14, 0);
        AutomationProperties.SetName(list, "Aktarılacak kayıtlar");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        workspace.Children.Add(list);
        var details = new Grid();
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.Children.Add(Ui.Text("Gelen kayıt", 13, "Muted", true));
        Grid.SetRow(incoming, 1); details.Children.Add(incoming);
        Grid.SetRow(existingLabel, 2); details.Children.Add(existingLabel);
        Grid.SetRow(existing, 3); details.Children.Add(existing);
        Grid.SetRow(detailHint, 4); details.Children.Add(detailHint);
        Grid.SetColumn(details, 1); workspace.Children.Add(details);
        Grid.SetRow(workspace, 1); root.Children.Add(workspace);

        var footer = new StackPanel();
        includeConflicts.Visibility = preview.ConflictCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        includeConflicts.Margin = new Thickness(0, 0, 0, 8);
        footer.Children.Add(includeConflicts); footer.Children.Add(result);
        var actions = new WrapPanel();
        apply = Ui.Button("İçe aktar", () => _ = ApplyAsync(), true);
        close = Ui.Button("Vazgeç", Close);
        actions.Children.Add(apply); actions.Children.Add(close); footer.Children.Add(actions);
        Grid.SetRow(footer, 2); root.Children.Add(footer); Content = root;
        filter.SelectionChanged += (_, _) => RefreshList();
        list.SelectionChanged += (_, _) => SelectRecord();
        includeConflicts.Checked += (_, _) => UpdateDecision();
        includeConflicts.Unchecked += (_, _) => UpdateDecision();
        Closing += OnClosing;
        RefreshList(); UpdateDecision();
    }

    private sealed record Row(ImportPreviewItem Item, string Label);

    private void RefreshList()
    {
        var items = preview.Items.Where(x => filter.SelectedIndex switch
        {
            1 => x.Kind == ImportItemKind.New,
            2 => x.Kind == ImportItemKind.Conflict,
            3 => x.Kind == ImportItemKind.Identical,
            _ => true
        });
        list.ItemsSource = items.Select(x => new Row(x, $"{KindName(x.Kind)} · {x.Incoming.Title}")).ToArray();
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        else { incoming.Text = "Bu grupta kayıt yok."; existing.Text = ""; detailHint.Text = ""; }
    }

    private void SelectRecord()
    {
        if (list.SelectedItem is not Row row) return;
        incoming.Text = Describe(row.Item.Incoming);
        existing.Text = row.Item.Existing is null ? "Bu başlık ve takvimde mevcut kayıt bulunmuyor." : Describe(row.Item.Existing);
        existingLabel.Text = row.Item.Existing?.Id == 0 ? "Dosyadaki önceki kayıt" : "Mevcut kayıt";
        detailHint.Text = row.Item.Kind == ImportItemKind.Conflict
            ? "Başlık ve takvim eşleşiyor; metin veya diğer tercihler farklı. " + (row.Item.MatchingDefinitions > 1 ? "Birden fazla tanım var; ilk eşleşen gösteriliyor. " : "") + "Ayrı ekleme seçilirse mevcut tanımlar korunur."
            : row.Item.Kind == ImportItemKind.Identical ? "Tanımın bütün alanları aynı. Aynı dosyada veya uygulamada bulunan bu kayıt yeniden eklenmeyecek." : "Bu kayıt duraklatılmış olarak eklenecek.";
    }

    private void UpdateDecision()
    {
        int added = preview.NewCount + (includeConflicts.IsChecked == true ? preview.ConflictCount : 0);
        int skipped = includeConflicts.IsChecked == true ? 0 : preview.ConflictCount;
        result.Text = $"{added:N0} kayıt eklenecek · {preview.IdenticalCount:N0} aynı kayıt atlanacak" + (skipped > 0 ? $" · {skipped:N0} farklı içerik seçimin gereği atlanacak." : ".");
        apply.IsEnabled = !busy && added > 0;
    }

    private async Task ApplyAsync()
    {
        if (busy) return;
        bool addConflicts = includeConflicts.IsChecked == true;
        busy = true; apply.IsEnabled = close.IsEnabled = includeConflicts.IsEnabled = false;
        result.Text = "Kayıtlar aktarılıyor…";
        try
        {
            Result = await Task.Run(() => store.ApplyImport(preview, addConflicts));
            busy = false; DialogResult = true;
        }
        catch (Exception ex)
        {
            // This window handles user files. Do not put their contents into diagnostics.
            result.Text = ex is ArgumentException or InvalidOperationException ? ex.Message : "Aktarım tamamlanamadı. Mevcut kayıtlar korundu; dosyayı yeniden açıp tekrar deneyebilirsin.";
            result.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            busy = false; close.IsEnabled = true; close.Content = "Kapat";
            // A failed/stale preview cannot be re-applied without being regenerated.
        }
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (busy) { args.Cancel = true; result.Text = "Aktarımın tamamlanması bekleniyor…"; }
    }

    private static string KindName(ImportItemKind kind) => kind switch
    { ImportItemKind.New => "Yeni", ImportItemKind.Identical => "Aynı", _ => "Farklı" };

    private static TextBox DetailsBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 8)
    };

    private static string Describe(Reminder r)
    {
        var text = new StringBuilder();
        text.AppendLine(r.Title);
        text.AppendLine($"İlk tarih: {r.Anchor:dd.MM.yyyy HH:mm:ss}");
        string repeat = r.Repeat switch
        {
            RepeatKind.Once => "Bir kez", RepeatKind.Minutes => "Dakikada", RepeatKind.Hours => "Saatte",
            RepeatKind.Daily => "Günlük", RepeatKind.Weekly => "Haftalık", RepeatKind.Monthly => "Aylık",
            RepeatKind.Yearly => "Yıllık", RepeatKind.Weekdays => "Hafta içi", RepeatKind.SelectedWeekdays => "Seçilen günler",
            RepeatKind.MonthEnd => "Ay sonu", RepeatKind.MonthlyNthWeekday => "Ayın seçilen haftasında", _ => ""
        };
        text.AppendLine($"Tekrar: {repeat} · Aralık: {r.Interval}");
        if (r.Repeat != RepeatKind.Once)
            text.AppendLine("Tekrar başlangıcı: " + (r.AfterCompletion ? "Tamamladığım tarih" : "İlk planlanan tarih"));
        text.AppendLine("Gün içinde yapılacak iş: " + (r.DayOnly ? "Evet" : "Hayır"));
        if (r.DayOnly) text.AppendLine("Bitmediyse seçili saatte hatırlat: " + (r.DayAlert ? "Evet" : "Hayır"));
        text.AppendLine("Ön uyarılar (gün önce): " + (r.LeadDays.Length == 0 ? "Yok" : r.LeadDays));
        if (r.Repeat == RepeatKind.SelectedWeekdays)
            text.AppendLine("Günler: " + string.Join(", ", Enumerable.Range(0, 7).Where(d => (r.WeekMask & (1 << d)) != 0).Select(d => Ui.Tr.DateTimeFormat.GetDayName((DayOfWeek)d))));
        if (r.EndDate is DateTime end) text.AppendLine($"Bitiş: {end:dd.MM.yyyy}");
        if (r.Exceptions.Length > 0) text.AppendLine("Atlanacak tarihler: " + r.Exceptions);
        text.AppendLine($"Kategori: {r.Category} · Öncelik: {r.Priority}");
        text.AppendLine($"Ses: {(r.Sound ? "Açık" : "Kapalı")} · Sabit: {(r.Pinned ? "Evet" : "Hayır")}");
        text.AppendLine(); text.Append(r.Notes);
        return text.ToString();
    }
}
