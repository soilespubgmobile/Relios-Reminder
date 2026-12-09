using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Relios.Core;

namespace Relios.App;

internal sealed class EditorWindow : Window
{
    private readonly Reminder? original;
    private readonly DateTime? duplicateAnchor;
    private readonly Func<Reminder, bool, bool> save;
    private readonly TextBox title, date, time, notes, category, interval, end, exceptions;
    private readonly ComboBox repeat, priority;
    private readonly CheckBox sound, pinned, afterCompletion, dayOnly, dayAlert;
    private readonly TextBox leadDays;
    private readonly ComboBox linkedNote;
    private sealed record NoteOption(long? Id,string Title);
    private readonly CheckBox[] days;
    private readonly StackPanel advanced, weekdays;
    private readonly TextBlock error, ruleHint;
    private bool dirty, committed;
    private static readonly string[] RepeatNames = { "Tek sefer", "Dakikalık", "Saatlik", "Günlük", "Haftalık", "Aylık", "Yıllık", "Hafta içi", "Seçili günler", "Ayın son günü", "Ayın sıralı günü" };

    internal EditorWindow(Reminder? item, Func<Reminder, bool, bool> save, Reminder? template = null, bool duplicate = false, IReadOnlyList<(long Id,string Title)>? noteChoices=null)
    {
        original = item;
        duplicateAnchor = duplicate ? template?.Anchor : null;
        this.save = save;
        var data = item ?? template;
        Ui.Window(this, item == null ? "Yeni hatırlatma" : "Hatırlatmayı düzenle", 520, 700);
        var root = Ui.Body(Title, duplicate ? "Kopya henüz kaydedilmedi. Tarih, saat ve tekrar bitişini gözden geçir. Geçmiş ve ertelemeler kopyalanmaz." : "Başlık, tarih ve saat yeterli. Diğer seçenekler isteğe bağlı.");
        // Keep the recurrence anchor when duplicating (31st, leap day, nth weekday).
        // A past anchor is displayed honestly and requires the normal explicit confirmation.
        var initial = item?.Anchor ?? (duplicate && template!=null ? template.Anchor : template?.Anchor > DateTime.Now ? template.Anchor : DateTime.Now.AddMinutes(10));
        title = Ui.Input(data?.Title ?? "");
        date = Ui.Input(initial.ToString("dd.MM.yyyy"), 10);
        time = Ui.Input(initial.ToString("HH:mm"), 5);
        Ui.Field(root, "Hatırlatma başlığı", title);
        var quick = new WrapPanel();
        foreach (int n in new[] { 5, 15, 30, 60 })
            quick.Children.Add(Ui.Button(n < 60 ? $"{n} dk sonra" : "1 saat sonra", () => SetDate(DateTime.Now.AddMinutes(n))));
        quick.Children.Add(Ui.Button("Yarın 09:00", () => SetDate(DateTime.Today.AddDays(1).AddHours(9))));
        root.Children.Add(quick);
        var when = new Grid();
        when.ColumnDefinitions.Add(new ColumnDefinition());
        when.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        Ui.Field(left, "Tarih · GG.AA.YYYY", date);
        when.Children.Add(left);
        var right = new StackPanel();
        Ui.Field(right, "Saat · SS:DD", time);
        Grid.SetColumn(right, 1);
        when.Children.Add(right);
        root.Children.Add(when);
        dayOnly=Ui.Check("Gün içinde yapılacak iş",data?.DayOnly==true);
        dayAlert=Ui.Check("Bitmediyse seçili saatte hatırlat",data?.DayAlert==true);
        root.Children.Add(dayOnly);root.Children.Add(dayAlert);
        void UpdateDay()
        {
            dayAlert.Visibility=dayOnly.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            time.IsEnabled=dayOnly.IsChecked!=true || dayAlert.IsChecked==true;
        }
        dayOnly.Checked+=(_,_)=>UpdateDay();dayOnly.Unchecked+=(_,_)=>UpdateDay();
        dayAlert.Checked+=(_,_)=>UpdateDay();dayAlert.Unchecked+=(_,_)=>UpdateDay();UpdateDay();
        repeat = Ui.Choice(RepeatNames, RepeatNames[(int)(data?.Repeat ?? RepeatKind.Once)]);
        Ui.Field(root, "Tekrarlama", repeat);
        interval = Ui.Input((data?.Interval ?? 1).ToString(), 3);
        ruleHint = Ui.Text("", 12, "Muted");
        root.Children.Add(ruleHint);
        advanced = new StackPanel { Visibility = data != null ? Visibility.Visible : Visibility.Collapsed };
        root.Children.Add(Ui.Button("Gelişmiş seçenekler", () => advanced.Visibility = advanced.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible));
        root.Children.Add(advanced);
        Ui.Field(advanced, "Tekrar aralığı (1–365)", interval);
        afterCompletion=Ui.Check("Tekrarı tamamladığım tarihten say",data?.AfterCompletion==true);
        advanced.Children.Add(afterCompletion);
        leadDays=Ui.Input(data?.LeadDays??"",120);
        Ui.Field(advanced,"Ön uyarılar · kaç gün önce? (örn. 30, 7, 1)",leadDays);
        linkedNote=new ComboBox{DisplayMemberPath="Title",SelectedValuePath="Id",Margin=new Thickness(0,0,0,12)};
        linkedNote.Items.Add(new NoteOption(null,"Bağlı not yok"));
        foreach(var n in noteChoices??Array.Empty<(long,string)>())linkedNote.Items.Add(new NoteOption(n.Id,n.Title));
        if(data?.LinkedNote is {} existing && !linkedNote.Items.Cast<NoteOption>().Any(x=>x.Id==existing))
            linkedNote.Items.Add(new NoteOption(existing,"Çöp kutusundaki not"));
        linkedNote.SelectedIndex=0;
        if(data?.LinkedNote is {} selected)linkedNote.SelectedValue=selected;
        Ui.Field(advanced,"Bağlı not",linkedNote);
        weekdays = new StackPanel();
        weekdays.Children.Add(Ui.Text("Haftanın günleri", 13, "Muted"));
        var dayRow = new WrapPanel();
        days = new CheckBox[7];
        string[] dayNames = { "Paz", "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt" };
        foreach (int i in new[] { 1, 2, 3, 4, 5, 6, 0 })
        {
            days[i] = Ui.Check(dayNames[i], ((data?.WeekMask ?? 62) & (1 << i)) != 0);
            days[i].Margin = new Thickness(0, 2, 8, 6);
            dayRow.Children.Add(days[i]);
        }
        weekdays.Children.Add(dayRow);
        advanced.Children.Add(weekdays);
        end = Ui.Input(data?.EndDate?.ToString("dd.MM.yyyy") ?? "", 10);
        Ui.Field(advanced, "Tekrar bitiş tarihi (boş = sınırsız)", end);
        exceptions = Ui.Input(string.Join(", ", Schedule.ParseExceptions(data?.Exceptions ?? "").OrderBy(x => x).Select(x => x.ToString("dd.MM.yyyy"))), 5000);
        exceptions.AcceptsReturn = true;
        exceptions.TextWrapping = TextWrapping.Wrap;
        Ui.Field(advanced, "Atlanacak tarihler (örn. 01.01.2027, 02.01.2027)", exceptions);
        advanced.Children.Add(Ui.Button("Sonraki 10 zamanı göster", Preview));
        category = Ui.Input(data?.Category ?? "Kişisel", 80);
        Ui.Field(advanced, "Kategori", category);
        priority = Ui.Choice(new[] { "Düşük", "Normal", "Yüksek", "Kritik" }, data?.Priority ?? "Normal");
        Ui.Field(advanced, "Öncelik", priority);
        notes = Ui.Input(data?.Notes ?? "", 12000);
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.MinHeight = 90;
        notes.MaxHeight = 220;
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Ui.Field(advanced, "Hatırlatma notu", notes);
        sound = Ui.Check("Sesli alarm", data?.Sound ?? true);
        advanced.Children.Add(sound);
        pinned = Ui.Check("Listenin üstüne sabitle", data?.Pinned ?? false);
        advanced.Children.Add(pinned);
        error = Ui.Text("", 13, "Bad");
        root.Children.Add(error);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = Ui.Button("İptal", Close);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        var ok = Ui.Button("Kaydet", Commit, true);
        ok.IsDefault = true;
        actions.Children.Add(ok);
        root.Children.Add(actions);
        Content = Ui.Scroll(root);
        repeat.SelectionChanged += (_, _) => RuleChanged();
        RuleChanged();
        foreach (var field in new[] { title, date, time, notes, category, interval, end, exceptions, leadDays }) field.TextChanged += (_, _) => dirty = true;
        foreach (var choice in new[] { repeat, priority, linkedNote }) choice.SelectionChanged += (_, _) => dirty = true;
        foreach (var check in days.Concat(new[] { sound, pinned, afterCompletion, dayOnly, dayAlert }))
        {
            check.Checked += (_, _) => dirty = true;
            check.Unchecked += (_, _) => dirty = true;
        }
        Loaded += (_, _) => title.Focus();
        Closing += ConfirmClose;
    }

    private void ConfirmClose(object? sender, CancelEventArgs e)
    {
        if (!committed && dirty && MessageBox.Show(this, "Kaydedilmemiş değişikliklerden vazgeçilsin mi?", "Değişiklikleri kaydetmedin", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    private void SetDate(DateTime value)
    {
        date.Text = value.ToString("dd.MM.yyyy");
        time.Text = value.ToString("HH:mm");
    }

    private void RuleChanged()
    {
        var mode = (RepeatKind)Math.Max(0, repeat.SelectedIndex);
        afterCompletion.IsEnabled=mode is RepeatKind.Minutes or RepeatKind.Hours or RepeatKind.Daily or RepeatKind.Weekly or RepeatKind.Monthly or RepeatKind.Yearly;
        weekdays.Visibility = mode == RepeatKind.SelectedWeekdays ? Visibility.Visible : Visibility.Collapsed;
        interval.IsEnabled = mode is not (RepeatKind.Once or RepeatKind.Weekdays or RepeatKind.SelectedWeekdays);
        end.IsEnabled = mode != RepeatKind.Once;
        ruleHint.Text = mode switch
        {
            RepeatKind.MonthEnd => "İlk tarih ayın son günü olmalı.",
            RepeatKind.MonthlyNthWeekday => "İlk tarih sıralı günü belirler (ör. ikinci pazartesi). Beşinci gün olmayan aylar atlanır.",
            RepeatKind.Monthly => "Ay kısa olduğunda son gün kullanılır, sonraki ay asıl gün korunur.",
            RepeatKind.Yearly => "29 Şubat, artık olmayan yıllarda 28 Şubat olur.",
            RepeatKind.SelectedWeekdays => "Gelişmiş seçeneklerden günleri seç.",
            _ => ""
        };
        if (mode == RepeatKind.SelectedWeekdays) advanced.Visibility = Visibility.Visible;
    }

    private (Reminder Result, bool Changed) Build()
    {
        var priorAnchor = original?.Anchor ?? duplicateAnchor;
        var noTime=dayOnly.IsChecked==true && dayAlert.IsChecked!=true;
        var anchor = noTime ? Ui.ParseDate(date.Text) : priorAnchor is {} precise && date.Text.Trim() == precise.ToString("dd.MM.yyyy") && time.Text.Trim() == precise.ToString("HH:mm")
            ? precise
            : Ui.ParseDate(date.Text).Add(Ui.ParseTime(time.Text));
        var mode = (RepeatKind)repeat.SelectedIndex;
        int step = 1;
        if (interval.IsEnabled && (!int.TryParse(interval.Text, out step) || step < 1 || step > 365))
            throw new ArgumentException("Tekrar aralığı 1–365 olmalı.");
        int mask = 0;
        for (int i = 0; i < days.Length; i++) if (days[i].IsChecked == true) mask |= 1 << i;
        if (mask == 0 && mode != RepeatKind.SelectedWeekdays) mask = 62;
        DateTime? until = mode == RepeatKind.Once || string.IsNullOrWhiteSpace(end.Text) ? null : Ui.ParseDate(end.Text);
        var excluded = Schedule.FormatExceptions(exceptions.Text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Ui.ParseDate));
        bool relative=afterCompletion.IsEnabled&&afterCompletion.IsChecked==true;
        bool allDay=dayOnly.IsChecked==true, alert=allDay&&dayAlert.IsChecked==true;
        string leads=Schedule.NormalizeLeads(leadDays.Text);
        bool changed = original == null || relative!=original.AfterCompletion || allDay!=original.DayOnly || alert!=original.DayAlert || anchor != original.Anchor || mode != original.Repeat || step != original.Interval || mask != original.WeekMask || until != original.EndDate || excluded != original.Exceptions;
        var result = (original ?? new Reminder()) with
        {
            AfterCompletion=relative,DayOnly=allDay,DayAlert=alert,LeadDays=leads,LinkedNote=(linkedNote.SelectedItem as NoteOption)?.Id,
            Title = title.Text.Trim(), Notes = notes.Text,
            Category = string.IsNullOrWhiteSpace(category.Text) ? "Diğer" : category.Text.Trim(),
            Priority = Ui.Selected(priority), Anchor = anchor,
            Due = changed ? anchor : original!.Due,
            Repeat = mode, Interval = step, WeekMask = mask, EndDate = until, Exceptions = excluded,
            Sound = sound.IsChecked == true, Pinned = pinned.IsChecked == true,
            Scheduled = changed || original!.Scheduled,
            SnoozeUntil = changed ? null : original!.SnoozeUntil,
            State = changed && original?.State != ReminderState.Paused ? ReminderState.Active : original?.State ?? ReminderState.Active
        };
        if (changed)
            result = result with { Due = Schedule.FirstEligible(result, TimeZoneInfo.Local) ?? throw new ArgumentException("Bu kurallarla çalışabilecek bir tarih kalmıyor. Bitiş tarihini veya atlanacak tarihleri düzelt.") };
        Schedule.Validate(result);
        return (result, changed);
    }

    private void Preview()
    {
        try
        {
            var result = Build().Result;
            var times = Schedule.Preview(result, TimeZoneInfo.Local,result.AfterCompletion?1:10);
            var text = times.Count == 0 ? "Yeni planlanmış tekrar yok. Bekleyen veya ertelenen alarm varsa alarm merkezinde görünür." : string.Join("\n", times.Select(x => x.ToString("dd.MM.yyyy dddd HH:mm", Ui.Tr)));
            if(result.AfterCompletion)text+="\nDaha sonraki tarih, işi tamamladığında hesaplanır.";
            MessageBox.Show(this, text, "Sonraki zamanlar · bilgisayarın yerel saati", MessageBoxButton.OK, MessageBoxImage.Information);
            error.Text = "";
        }
        catch (Exception ex) { error.Text = ex.Message; }
    }

    internal static string? PastDateWarning(Reminder reminder,DateTime now)
    {
        if (reminder.DayOnly && !reminder.DayAlert)
            return reminder.Due.Date < now.Date ? "Bu saatsiz iş geçmiş bir güne kaydedilecek. Devam edilsin mi?" : null;
        return reminder.Due < now.AddMinutes(-1) ? "Tarih geçmişte. Etkin bir hatırlatmaysa gecikmiş alarm olarak gösterilir. Devam edilsin mi?" : null;
    }

    private void Commit()
    {
        try
        {
            var (result, changed) = Build();
            if (changed && original != null && MessageBox.Show(this, "Zamanlama değişirse eski bekleyen ve ertelenen alarmlar kaldırılır. Yeni zamanlama kaydedilsin mi?", "Zamanlamayı değiştir", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (changed && PastDateWarning(result,DateTime.Now) is string warning && MessageBox.Show(this,warning,"Geçmiş tarih",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (save(result, changed)) { committed = true; Close(); }
        }
        catch (Exception ex) { error.Text = ex.Message; }
    }
}
