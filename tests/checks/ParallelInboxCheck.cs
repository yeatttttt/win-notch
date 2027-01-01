using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;
using ListBox=System.Windows.Controls.ListBox;
using ListBoxItem=System.Windows.Controls.ListBoxItem;
using Brushes=System.Windows.Media.Brushes;

internal static class ParallelInboxCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel inbox: "+label);
        Console.WriteLine("OK Parallel inbox "+label);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }

    // Safe native WPF projection tests: no call to NotificationInbox.Start,
    // permission request, actual notification feed, or external settings.
    internal static void Run()
    {
        foreach(bool english in new[]{false,true})
        {
            using var inbox=new NotificationInbox();
            var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
            var page=new InboxPage(inbox,true);
            root.Child=page;
            var now=new DateTimeOffset(2026,12,29,15,5,0,TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026,12,29)));
            var first=new NotificationInbox.Entry("WinNotch",english?"Timer finished":"Таймер завершён","",now.AddMinutes(-2));
            var second=new NotificationInbox.Entry("WinNotch",english?"Battery low":"Низкий заряд","",now.AddMinutes(-12));
            var third=new NotificationInbox.Entry("WinNotch",english?"Recording saved":"Запись сохранена","",now.AddMinutes(-25));
            var external=new NotificationInbox.Entry("Fixture source",english?"Long example heading for a notification with full details":"Длинный заголовок проверочного уведомления с подробностями",
                english?"Synthetic notification body. No application or Windows notification has been accessed.":"Синтетическое содержимое уведомления. Доступ к настоящим уведомлениям не запрашивался.",now.AddMinutes(-1));
            void Layout(bool narrow,double dpi,string phase)
            {
                double width=narrow?306:620,height=narrow?300:250;
                VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                if(!Directory.Exists("artifacts"))return;
                var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=File.Create($"artifacts/parallel-inbox-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");
                png.Save(output);
            }
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                page.RenderSnapshot([],false,false,"fixture-unavailable",now);Layout(narrow,dpi,"empty");
                Check(page.SelectedEntry==null&&Find<TextBlock>(page).Any(t=>Shown(t)&&t.Text==(english?"No events":"Нет уведомлений")),"empty feed has no fabricated selection or event");
                Check(!Find<Button>(page).Any(b=>Shown(b)),"unsupported build offers no pretend permission action");
                page.RenderSnapshot([third,first,second],false,false,"fixture-unavailable",now);Layout(narrow,dpi,"local");
                var list=Find<ListBox>(page).Single();
                Check(page.SelectedEntry==first&&list.Items.Count==3,"local feed orders real entries newest first and selects latest");
                Check(list.ActualWidth>root.ActualWidth-50,"unavailable Windows uses full-width local feed instead of blank detail");
                var row=list.Items.OfType<ListBoxItem>().Single(i=>Equals(i.Tag,second));
                Check(AutomationProperties.GetName(row).Contains(second.Title),"real row exposes title to UI automation");
                Check(row.ActualHeight>=28&&list.ActualWidth>0&&row.ActualWidth<=list.ActualWidth+.5,"native row bounded in viewport");
                list.SelectedItem=row;Layout(narrow,dpi,"selected");
                Check(page.SelectedEntry==second,"selection targets actual entry");
                page.RenderSnapshot([external,third,first,second],true,true,"fixture-connected",now);Layout(narrow,dpi,"connected");
                Check(page.SelectedEntry==second&&list.Items.Count==4,"refresh retains a still-present selected entry");
                list.SelectedItem=list.Items.OfType<ListBoxItem>().Single(i=>Equals(i.Tag,external));Layout(narrow,dpi,"detail");
                Check(Find<TextBlock>(page).Any(t=>Shown(t)&&t.Text==external.Body),"selected detail renders only real supplied body");
                page.RenderSnapshot([third,second],true,false,english?"Windows denied notification access.":"Windows не предоставила доступ к уведомлениям.",now);Layout(narrow,dpi,"permission");
                Check(page.SelectedEntry==second&&list.Items.Count==2,"removed selection falls back to actual newest entry");
                Check(Find<Button>(page).Count(b=>Shown(b))==2,"supported disconnected view exposes real permission and settings actions only");
                Check(Find<TextBlock>(page).Any(t=>Shown(t)&&t.Text==(english?"Windows denied notification access.":"Windows не предоставила доступ к уведомлениям.")),"actual permission denial status is visible");
                Check(!Find<Button>(page).Any(b=>Shown(b)&&b.Content?.ToString()?.Contains(english?"Test":"Тест")==true),"test notification and fabricated event actions are absent");
            }
        }
    }
}
