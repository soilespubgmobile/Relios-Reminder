using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace Relios.App;

internal static class Ui
{
    internal static readonly CultureInfo Tr=CultureInfo.GetCultureInfo("tr-TR");
    internal static TextBlock Text(string value,double size=14,string color="Fg",bool bold=false)
    {
        var t=new TextBlock{Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)};
        t.SetResourceReference(TextBlock.ForegroundProperty,color);if(bold)t.FontWeight=FontWeights.SemiBold;return t;
    }
    internal static TextBox Input(string value="",int max=200)=>new(){Text=value,MaxLength=max,Margin=new Thickness(0,0,0,12)};
    internal static Button Button(string title,Action action,bool primary=false)
    {
        var b=new Button{Content=title,Margin=new Thickness(0,0,7,5)};
        if(primary)b.SetResourceReference(FrameworkElement.StyleProperty,"Primary");b.Click+=(_,_)=>action();return b;
    }
    internal static ComboBox Choice(IEnumerable<string> choices,string selected)
    {
        var box=new ComboBox{Margin=new Thickness(0,0,0,12)};foreach(var c in choices)box.Items.Add(c);
        box.SelectedItem=selected;if(box.SelectedIndex<0)box.SelectedIndex=0;return box;
    }
    internal static CheckBox Check(string title,bool value)=>new(){Content=title,IsChecked=value};
    internal static void Field(Panel panel,string label,FrameworkElement input)
    {
        AutomationProperties.SetName(input,label);var t=new Label{Content=label,Target=input,Padding=new Thickness(0,0,0,4)};t.SetResourceReference(Control.ForegroundProperty,"Muted");panel.Children.Add(t);panel.Children.Add(input);
    }
    internal static StackPanel Body(string heading,string? description=null)
    {
        var p=new StackPanel{Margin=new Thickness(22)};p.Children.Add(Text(heading,23,"Fg",true));if(description!=null)p.Children.Add(Text(description,13,"Muted"));return p;
    }
    internal static ScrollViewer Scroll(FrameworkElement body)=>new(){Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    internal static void Window(Window w,string title,double width,double height)
    {
        w.Title=title;w.Width=width;w.Height=height;w.MinWidth=Math.Min(width,400);w.MinHeight=300;w.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        w.SetResourceReference(Control.BackgroundProperty,"Bg");w.SetResourceReference(Control.ForegroundProperty,"Fg");w.FontFamily=new FontFamily("Segoe UI");w.FontSize=14;w.UseLayoutRounding=true;
    }
    internal static string Selected(ComboBox b)=>b.SelectedItem as string??"";
    internal static DateTime ParseDate(string value)
    {
        if(!DateTime.TryParseExact(value.Trim(),"dd.MM.yyyy",Tr,DateTimeStyles.None,out var d)||d.Year<1900||d.Year>9998)throw new ArgumentException("Tarihi GG.AA.YYYY biçiminde yaz.");return d.Date;
    }
    internal static TimeSpan ParseTime(string value)
    {
        if(!TimeSpan.TryParseExact(value.Trim(),@"hh\:mm",CultureInfo.InvariantCulture,out var t)||t.TotalHours>=24)throw new ArgumentException("Saati SS:DD biçiminde yaz (örn. 09:30).");return t;
    }
    internal static void Error(Window w,Exception ex){App.Log(ex);MessageBox.Show(w,ex.Message,"İşlem tamamlanamadı",MessageBoxButton.OK,MessageBoxImage.Warning);}
}
