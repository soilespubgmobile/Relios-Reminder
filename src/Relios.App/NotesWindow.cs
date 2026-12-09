using Relios.Core;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Relios.App;

/// <summary>One plain-text editor with guarded saves. Failed saves never clear or switch its buffer.</summary>
internal sealed class NotesWindow : Window
{
    private readonly Store store;
    private readonly Action<Note> createReminder;
    private readonly ComboBox view = Ui.Choice(new[] { "Notlar", "Arşiv", "Çöp kutusu" }, "Notlar");
    private readonly TextBox search = Ui.Input("", 200);
    private readonly ListBox list = new() { BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox title = Ui.Input("", Note.MaxTitleLength);
    private readonly TextBox content = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        MaxLength = Note.MaxContentLength, UndoLimit = 100, Padding = new Thickness(12), MinHeight = 160
    };
    private readonly TextBlock count = Ui.Text("", 12, "Muted");
    private readonly TextBlock status = Ui.Text("Bir not seç veya yeni not oluştur.", 12, "Muted");
    private readonly TextBlock counter = Ui.Text("", 12, "Muted");
    private readonly TextBlock state = Ui.Text("", 12, "Muted");
    private readonly Button pin;
    private readonly Button archive;
    private readonly Button trash;
    private readonly Button restore;
    private readonly Button erase;
    private readonly Button remind;
    private readonly Button export;
    private readonly Button retry;
    private readonly Button reload;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Note? current;
    private NoteView currentView;
    private bool dirty;
    private bool loading;
    private bool refreshing;
    private bool changingView;
    private bool bulkExportRunning;

    internal NotesWindow(Store store, Action<Note> createReminder)
    {
        this.store = store;
        this.createReminder = createReminder;
        Ui.Window(this, "Notlar · Relios Reminder", 1040, 720);
        MinWidth = 800; MinHeight = 560;
        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var heading = new StackPanel();
        heading.Children.Add(Ui.Text("Notlar", 24, "Fg", true));
        heading.Children.Add(Ui.Text("Düz metin, otomatik kayıt ve çevrimdışı arama.", 13, "Muted"));
        root.Children.Add(heading);
        var workspace = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(workspace, 1); root.Children.Add(workspace);

        var sidebar = new DockPanel { Margin = new Thickness(0, 0, 18, 0) };
        var navigation = new StackPanel();
        navigation.Children.Add(Ui.Button("+ Yeni not", NewNote, true));
        navigation.Children.Add(Ui.Button("Tüm notları dışa aktar", ExportAll));
        Ui.Field(navigation, "Görünüm", view);
        Ui.Field(navigation, "Başlıkta ve metinde ara", search);
        navigation.Children.Add(count);
        DockPanel.SetDock(navigation, Dock.Top); sidebar.Children.Add(navigation);
        sidebar.Children.Add(list); workspace.Children.Add(sidebar);

        var editor = new Grid();
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(editor, 1); workspace.Children.Add(editor);
        editor.Children.Add(state);
        var titlePanel = new StackPanel(); Ui.Field(titlePanel, "Başlık", title);
        Grid.SetRow(titlePanel, 1); editor.Children.Add(titlePanel);
        Grid.SetRow(content, 2); editor.Children.Add(content);
        counter.Margin = new Thickness(0, 5, 0, 5);
        Grid.SetRow(counter, 3); editor.Children.Add(counter);
        var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 3) };
        pin = Ui.Button("Sabitle", () => ChangeState(n => n with { Pinned = !n.Pinned }, false));
        archive = Ui.Button("Arşivle", () => ChangeState(n => n with { Archived = !n.Archived }, true));
        trash = Ui.Button("Çöpe taşı", () => ChangeState(n => n with { Deleted = true }, true));
        restore = Ui.Button("Geri yükle", () => ChangeState(n => n with { Deleted = false }, true));
        erase = Ui.Button("Kalıcı sil", DeleteCurrent);
        remind = Ui.Button("Hatırlatma oluştur", CreateReminder);
        export = Ui.Button("Metin olarak dışa aktar", ExportCurrent);
        foreach (var button in new[] { pin, archive, trash, restore, erase, remind, export }) actions.Children.Add(button);
        Grid.SetRow(actions, 4); editor.Children.Add(actions);
        var footer = new StackPanel();
        footer.Children.Add(status);
        var recovery = new WrapPanel();
        retry = Ui.Button("Tekrar kaydet", () => TrySavePending());
        reload = Ui.Button("Son kaydı yükle", ReloadCurrent);
        retry.Visibility = Visibility.Collapsed; reload.Visibility = Visibility.Collapsed;
        recovery.Children.Add(retry); recovery.Children.Add(reload); footer.Children.Add(recovery);
        Grid.SetRow(footer, 5); editor.Children.Add(footer);
        Content = root;

        title.TextChanged += (_, _) => Changed();
        content.TextChanged += (_, _) => Changed();
        search.TextChanged += (_, _) => { if (!changingView) { searchTimer.Stop(); searchTimer.Start(); } };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); RefreshList(current?.Id); };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); TrySavePending(); };
        list.SelectionChanged += (_, _) => SelectFromList();
        view.SelectionChanged += (_, _) => ChangeView();
        Closing += OnClosing;
        Closed += (_, _) => { saveTimer.Stop(); searchTimer.Stop(); };
        PreviewKeyDown += OnKeyDown;
        SetEditor(null);
        RefreshList();
        SelectFirst();
    }

    private void Changed()
    {
        if (loading || current is null || current.Deleted) return;
        dirty = true;
        status.Text = "Değişiklikler kaydediliyor…";
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        counter.Text = $"{content.Text.Length:N0} / {Note.MaxContentLength:N0} karakter";
        saveTimer.Stop(); saveTimer.Start();
    }

    // Called by main-window exit BEFORE disposing Store. False keeps the draft alive in this window.
    internal bool TrySavePending()
    {
        saveTimer.Stop();
        if (bulkExportRunning)
        {
            status.Text = "Toplu aktarım sürüyor. Tamamlanmasını bekle veya aktarım penceresinden iptal et.";
            return false;
        }
        if (!dirty || current is null) return true;
        try
        {
            var saved = store.SaveNote(current with
            {
                Title = string.IsNullOrWhiteSpace(title.Text) ? "Adsız not" : title.Text,
                Content = content.Text
            });
            current = saved; dirty = false;
            SavedStatus(); RefreshList(current.Id);
            return true;
        }
        catch (Exception ex) { ShowSaveError(ex); return false; }
    }

    private void SavedStatus()
    {
        status.Text = current is null ? "Bir not seç veya yeni not oluştur." :
            "Kaydedildi · " + current.UpdatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", Ui.Tr);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        retry.Visibility = Visibility.Collapsed; reload.Visibility = Visibility.Collapsed;
    }

    private void ShowSaveError(Exception ex)
    {
        App.Log(ex);
        status.Text = "Kaydedilemedi. Metnin bu pencerede korunuyor; tekrar kaydetmeyi veya metin olarak dışa aktarmayı deneyebilirsin. " + ex.Message;
        status.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
        retry.Visibility = Visibility.Visible; reload.Visibility = Visibility.Visible;
    }

    private void SetEditor(Note? note)
    {
        loading = true;
        try
        {
            current = note; dirty = false; saveTimer.Stop();
            title.Text = note?.Title ?? ""; content.Text = note?.Content ?? "";
            title.IsEnabled = content.IsEnabled = note is not null;
            title.IsReadOnly = content.IsReadOnly = note?.Deleted == true;
            // WPF clears the undo stack when undo is disabled; never carry edits between notes.
            foreach (var field in new[] { title, content })
            {
                bool undoEnabled = field.IsUndoEnabled;
                field.IsUndoEnabled = false;
                field.IsUndoEnabled = undoEnabled;
            }
            bool has = note is not null, deleted = note?.Deleted == true;
            foreach (var button in new[] { pin, archive, trash, restore, erase, remind, export }) button.IsEnabled = has;
            pin.Visibility = archive.Visibility = trash.Visibility = remind.Visibility = deleted ? Visibility.Collapsed : Visibility.Visible;
            restore.Visibility = erase.Visibility = deleted ? Visibility.Visible : Visibility.Collapsed;
            pin.Content = note?.Pinned == true ? "Sabitlemeyi kaldır" : "Sabitle";
            archive.Content = note?.Archived == true ? "Arşivden çıkar" : "Arşivle";
            state.Text = deleted ? "Çöp kutusu · geri yükleyebilir veya dışa aktarabilirsin." : note?.Archived == true ? "Arşiv · metni düzenleyebilirsin." : "";
            counter.Text = has ? $"{content.Text.Length:N0} / {Note.MaxContentLength:N0} karakter" : "";
            SavedStatus();
        }
        finally { loading = false; }
    }

    private bool RefreshList(long? selectedId = null)
    {
        try
        {
            var result = store.FindNotes(currentView, search.Text);
            refreshing = true;
            try
            {
                list.Items.Clear();
                foreach (var note in result.Items)
                {
                    var panel = new StackPanel { Margin = new Thickness(3, 5, 3, 5) };
                    panel.Children.Add(Ui.Text((note.Pinned ? "• " : "") + note.Title, 14, "Fg", true));
                    if (note.Preview.Length > 0)
                    {
                        var preview = Ui.Text(note.Preview, 12, "Muted");
                        preview.MaxHeight = 36; preview.TextTrimming = TextTrimming.CharacterEllipsis;
                        panel.Children.Add(preview);
                    }
                    panel.Children.Add(Ui.Text(note.UpdatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ui.Tr), 11, "Muted"));
                    var item = new ListBoxItem { Content = panel, Tag = note, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                    list.Items.Add(item);
                    if (note.Id == selectedId) list.SelectedItem = item;
                }
                count.Text = result.Total == 0 ? "Bu görünümde not bulunamadı." : result.Total > result.Items.Count
                    ? $"{result.Total:N0} not · ilk {result.Items.Count:N0} gösteriliyor. Aramayı daraltabilirsin."
                    : $"{result.Total:N0} not";
            }
            finally { refreshing = false; }
            return true;
        }
        catch (Exception ex) { ShowSaveError(ex); return false; }
    }

    private void SelectFromList()
    {
        if (refreshing || list.SelectedItem is not ListBoxItem item || item.Tag is not NoteSummary selected || selected.Id == current?.Id) return;
        long id = selected.Id;
        if (!TrySavePending()) { RestoreSelection(); return; }
        try
        {
            var note = store.GetNote(id);
            if (note is null) { RefreshList(current?.Id); return; }
            SetEditor(note); RestoreSelection();
        }
        catch (Exception ex) { ShowSaveError(ex); RestoreSelection(); }
    }

    internal void OpenLinked(Note n)
    {
        if(!TrySavePending())return;
        view.SelectedIndex=(int)(n.Archived?NoteView.Archived:NoteView.Active);
        search.Text="";RefreshList(n.Id);SetEditor(store.GetNote(n.Id));RestoreSelection();
    }

    private void RestoreSelection()
    {
        refreshing = true;
        try { list.SelectedItem = list.Items.Cast<ListBoxItem>().FirstOrDefault(i => ((NoteSummary)i.Tag).Id == current?.Id); }
        finally { refreshing = false; }
    }

    private void SelectFirst()
    {
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        else SetEditor(null);
    }

    private void ChangeView()
    {
        if (changingView) return;
        var next = (NoteView)Math.Max(0, view.SelectedIndex);
        if (next == currentView) return;
        if (!TrySavePending())
        {
            changingView = true; view.SelectedIndex = (int)currentView; changingView = false; return;
        }
        currentView = next;
        if (RefreshList()) { SetEditor(null); SelectFirst(); }
    }

    private void NewNote()
    {
        if (!TrySavePending()) return;
        try
        {
            var note = store.SaveNote(new Note());
            changingView = true;
            try { currentView = NoteView.Active; view.SelectedIndex = 0; search.Text = ""; }
            finally { changingView = false; }
            searchTimer.Stop(); SetEditor(note); RefreshList(note.Id);
            title.Focus(); title.SelectAll();
        }
        catch (Exception ex) { ShowSaveError(ex); }
    }

    private void ChangeState(Func<Note, Note> change, bool leaveView)
    {
        if (!TrySavePending() || current is null) return;
        try
        {
            var saved = store.SaveNote(change(current));
            SetEditor(saved);
            if (RefreshList(leaveView ? null : saved.Id) && leaveView) { SetEditor(null); SelectFirst(); }
        }
        catch (Exception ex) { ShowSaveError(ex); }
    }

    private void DeleteCurrent()
    {
        if (current is not { Deleted: true } note) return;
        if (MessageBox.Show(this, "Bu not kalıcı olarak silinsin mi? Bu işlem geri alınamaz.", "Notu kalıcı sil", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { store.DeleteNote(note); SetEditor(null); if (RefreshList()) SelectFirst(); }
        catch (Exception ex) { ShowSaveError(ex); }
    }

    private void CreateReminder()
    {
        if (!TrySavePending() || current is null || current.Deleted) return;
        try { createReminder(current); }
        catch (Exception ex) { Ui.Error(this, ex); }
    }

    private void ReloadCurrent()
    {
        if (current is null) return;
        if (dirty && MessageBox.Show(this, "Penceredeki kaydedilmemiş değişiklikler bırakılıp son kayıt yüklensin mi? İstersen önce metin olarak dışa aktarabilirsin.", "Son kaydı yükle", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { var note = store.GetNote(current.Id); SetEditor(note); RefreshList(note?.Id); }
        catch (Exception ex) { ShowSaveError(ex); }
    }

    private void ExportCurrent()
    {
        if (current is null) return;
        // Export the visible buffer even when the database cannot currently be written.
        var name = string.IsNullOrWhiteSpace(title.Text) ? "Adsız not" : title.Text;
        var safeName = new string(name.Take(60).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ');
        var dialog = new SaveFileDialog { Title = "Notu metin olarak dışa aktar", Filter = "Metin dosyası (*.txt)|*.txt", DefaultExt = ".txt", AddExtension = true, FileName = safeName + ".txt", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        string temporary = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, ".Relios-note-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(file, new UTF8Encoding(false), 1024, leaveOpen: true);
                writer.Write(name); writer.Write(Environment.NewLine); writer.Write(Environment.NewLine); writer.Write(content.Text);
                writer.Flush(); file.Flush(true);
            }
            // A completed file is installed once; existing files are never overwritten.
            File.Move(temporary, dialog.FileName);
            MessageBox.Show(this, "Not metin dosyasına aktarıldı.", "Dışa aktarım tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (IOException ex) when (File.Exists(dialog.FileName))
        {
            Ui.Error(this, new IOException("Dosya zaten var veya yazılamadı. Mevcut dosyayı değiştirmemek için farklı bir ad seç. " + ex.Message, ex));
        }
        catch (Exception ex) { Ui.Error(this, ex); }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception ex) { App.Log(ex); } }
    }

    private void ExportAll()
    {
        if (!TrySavePending()) return;
        var dialog = new BulkExportWindow(store, active => bulkExportRunning = active) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            status.Text = $"{dialog.ExportedCount:N0} not okunabilir metin dosyaları olarak ZIP paketine aktarıldı.";
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }
    }

    private sealed class BulkExportWindow : Window
    {
        private readonly Store store;
        private readonly Action<bool> setRunning;
        private readonly CheckBox includeArchive = Ui.Check("Arşivdeki notları dahil et", true);
        private readonly CheckBox includeTrash = Ui.Check("Çöp kutusundaki notları da dahil et", false);
        private readonly TextBlock progress = Ui.Text("", 13, "Muted");
        private readonly Button start;
        private readonly Button cancel;
        private CancellationTokenSource? cancellation;
        private bool running;
        private bool closeRequested;
        internal int ExportedCount { get; private set; }

        internal BulkExportWindow(Store store, Action<bool> setRunning)
        {
            this.store = store; this.setRunning = setRunning;
            Ui.Window(this, "Notları dışa aktar · Relios Reminder", 510, 370);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var body = Ui.Body("Tüm notları dışa aktar", "Notların tamamı başlıkları ve metinleri korunarak normal metin dosyalarına aktarılır. ZIP paketini Relios olmadan da açabilirsin.");
            body.Children.Add(Ui.Text("Arama filtresi ve listedeki gösterim sınırı aktarımı kısıtlamaz. Etkin notların tamamı dahil edilir.", 12, "Muted"));
            body.Children.Add(includeArchive); body.Children.Add(includeTrash); body.Children.Add(progress);
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            start = Ui.Button("Dışa aktar", () => _ = ExportAsync(), true);
            cancel = Ui.Button("Vazgeç", RequestClose);
            actions.Children.Add(start); actions.Children.Add(cancel); body.Children.Add(actions);
            Content = Ui.Scroll(body);
            Closing += (_, args) =>
            {
                if (!running) return;
                args.Cancel = true; closeRequested = true; cancellation?.Cancel();
                progress.Text = "Aktarım iptal ediliyor…";
            };
        }

        private void RequestClose()
        {
            if (!running) { Close(); return; }
            closeRequested = true; cancellation?.Cancel(); progress.Text = "Aktarım iptal ediliyor…";
        }

        private async Task ExportAsync()
        {
            if (running) return;
            var picker = new SaveFileDialog
            {
                Title = "Notları topluca dışa aktar", Filter = "Not paketi (*.zip)|*.zip", DefaultExt = ".zip",
                AddExtension = true, FileName = $"Relios-Notlar-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false
            };
            if (picker.ShowDialog(this) != true) return;
            bool archive = includeArchive.IsChecked == true, trash = includeTrash.IsChecked == true;
            cancellation = new CancellationTokenSource(); var token = cancellation.Token;
            running = true; setRunning(true); closeRequested = false;
            start.IsEnabled = includeArchive.IsEnabled = includeTrash.IsEnabled = false;
            cancel.Content = "İptal et"; progress.Text = "Notlar aktarılıyor…";
            progress.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            try
            {
                var updates = new Progress<int>(count => progress.Text = $"{count:N0} not aktarıldı…");
                ExportedCount = await Task.Run(() => store.ExportNotesZip(picker.FileName, archive, trash, token, updates));
                running = false; setRunning(false); DialogResult = true;
            }
            catch (OperationCanceledException) { progress.Text = "Aktarım iptal edildi. Tamamlanmamış bir paket kaydedilmedi."; }
            catch (Exception)
            {
                progress.Text = File.Exists(picker.FileName)
                    ? "Bu dosya zaten var. Mevcut dosya değiştirilmedi; farklı bir ad seç."
                    : "Notlar aktarılamadı. Yazılabilir bir konum ve farklı bir dosya adı seçip tekrar dene. Notların programda korunuyor.";
                progress.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            }
            finally
            {
                running = false; setRunning(false); cancellation.Dispose(); cancellation = null;
                start.IsEnabled = includeArchive.IsEnabled = includeTrash.IsEnabled = true;
                cancel.Content = "Kapat";
                if (closeRequested) Close();
            }
        }
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (!TrySavePending()) { args.Cancel = true; content.Focus(); }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.N) { NewNote(); e.Handled = true; }
        else if (e.Key == Key.S) { TrySavePending(); e.Handled = true; }
        else if (e.Key == Key.F) { search.Focus(); search.SelectAll(); e.Handled = true; }
    }

    // Runs only from the isolated Windows smoke-test command against its temporary database.
    internal void RunSmokeScenario()
    {
        NewNote();
        if (current is null) throw new InvalidOperationException("Not oluşturulamadı.");
        title.Text = "İş planı"; content.Text = "Çevrimdışı not\nİkinci satır ığüşöç";
        if (!TrySavePending() || store.GetNote(current.Id)?.Content != content.Text) throw new InvalidOperationException("Not kaydı doğrulanamadı.");
        var id = current.Id;
        title.SelectAll(); title.SelectedText = "İş planı güncel";
        content.Select(content.Text.Length, 0); content.SelectedText = "\nDüzenleme";
        if (!title.CanUndo || !content.CanUndo) throw new InvalidOperationException("Not düzenlemesinin geri alma geçmişi oluşmadı.");
        if (!TrySavePending()) throw new InvalidOperationException("Not geçişinden önce kayıt başarısız.");
        var savedTitle = title.Text; var savedContent = content.Text;
        var other = store.SaveNote(new Note { Title = "Ayrı not", Content = "Başka kaydın metni" });
        RefreshList(id);
        list.SelectedItem = list.Items.Cast<ListBoxItem>().Single(x => ((NoteSummary)x.Tag).Id == other.Id);
        if (current?.Id != other.Id || title.CanUndo || content.CanUndo || title.Undo() || content.Undo() ||
            title.Text != other.Title || content.Text != other.Content)
            throw new InvalidOperationException("Önceki notun geri alma geçmişi farklı bir nota taşındı.");
        list.SelectedItem = list.Items.Cast<ListBoxItem>().Single(x => ((NoteSummary)x.Tag).Id == id);
        if (current?.Id != id || title.Text != savedTitle || content.Text != savedContent)
            throw new InvalidOperationException("Notlar arasında geçişte kayıtlı metin korunamadı.");
        ChangeState(n => n with { Pinned = true }, false);
        if (store.GetNote(id)?.Pinned != true) throw new InvalidOperationException("Not sabitlenemedi.");
        ChangeState(n => n with { Archived = true }, true);
        currentView = NoteView.Archived; RefreshList(); SetEditor(null); SelectFirst();
        if (current?.Id != id) throw new InvalidOperationException("Arşiv notu bulunamadı.");
        ChangeState(n => n with { Deleted = true }, true);
        currentView = NoteView.Trash; RefreshList(); SetEditor(null); SelectFirst();
        if (current?.Id != id) throw new InvalidOperationException("Çöp kutusundaki not bulunamadı.");
        ChangeState(n => n with { Deleted = false, Archived = false }, true);
        if (store.GetNote(id) is not { Deleted: false, Archived: false }) throw new InvalidOperationException("Not geri yüklenemedi.");
        currentView = NoteView.Active; search.Text = "İKİNCİ"; RefreshList(); SetEditor(null); SelectFirst();
        if (current?.Id != id) throw new InvalidOperationException("Türkçe not araması başarısız.");
        var external = store.SaveNote(current with { Content = "Başka işlemde kaydedilmiş metin" });
        content.Text = "Pencerede korunması gereken taslak";
        var draft = content.Text;
        if (TrySavePending() || content.Text != draft || !dirty || store.GetNote(id)?.Content != external.Content)
            throw new InvalidOperationException("Not çakışmasında taslak korunamadı.");
        var close = new CancelEventArgs(); OnClosing(this, close);
        if (!close.Cancel || content.Text != draft) throw new InvalidOperationException("Kayıt hatasında pencere kapanması engellenemedi.");
        // Preserve the draft against the newly loaded revision so the isolated test can close cleanly.
        current = external;
        if (!TrySavePending() || store.GetNote(id)?.Content != draft) throw new InvalidOperationException("Not kaydı yeniden denenemedi.");
    }
}
