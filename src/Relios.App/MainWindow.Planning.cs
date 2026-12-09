using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Relios.Core;

namespace Relios.App;

public partial class MainWindow
{
    private void LinkedClick(object sender,RoutedEventArgs e){if(Selected is {} r)OpenLinked(r.Id);}
    private void OpenLinked(long reminderId)=>Guard(()=>
    {
        if(store.Get(reminderId)?.LinkedNote is not long id || store.GetNote(id) is not {Deleted:false} n)
        {MessageBox.Show(this,"Bağlı not silinmiş veya çöp kutusunda.","Bağlı not");return;}
        OpenNotes();notesWindow?.OpenLinked(n);
    });

    private void MoveClick(object sender,RoutedEventArgs e)
    {
        if(TaskList.SelectedItem is not Row {Target:{} targetDate} row || busy)return;
        var r=row.Item;
        var original=targetDate.At.LocalDateTime;
        var dialog=new Window{Owner=this};Ui.Window(dialog,"Yalnız bu tarihi taşı",450,430);
        var body=Ui.Body(r.Title,"Planlanan tarih: "+original.ToString("dd.MM.yyyy HH:mm")+". Sonraki düzenli tekrarlar korunur.");
        var date=Ui.Input(original.ToString("dd.MM.yyyy"),10);
        var time=Ui.Input(original.ToString("HH:mm"),5);
        Ui.Field(body,"Yeni tarih",date);
        if(!r.DayOnly || r.DayAlert)Ui.Field(body,"Yeni saat",time);
        var error=Ui.Text("",13,"Bad");body.Children.Add(error);
        body.Children.Add(Ui.Button("Bu tarihi taşı",()=>
        {
            try
            {
                var target=Ui.ParseDate(date.Text).Add(Ui.ParseTime(time.Text));
                store.MoveOccurrence(r,target,DateTimeOffset.UtcNow,TimeZoneInfo.Local,targetDate);
                ClearUndo();Reload();worker?.Wake();dialog.DialogResult=true;
            }catch(Exception ex){error.Text=ex.Message;}
        },true));
        body.Children.Add(Ui.Button("Vazgeç",dialog.Close));dialog.Content=Ui.Scroll(body);dialog.ShowDialog();
    }
}