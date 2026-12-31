using System.Windows.Controls;

namespace WinNotch.Widgets;

// Deliberately only a finite status fixture, not a queue owner or a
// transport projection. Unknown is never presented as a count of zero.
internal enum PhoneQueueStatusFixture { Unavailable, KnownEmpty }

internal sealed class ParallelConnectQueueStatusPage : StackPanel
{
    internal TextBlock StatusText { get; }
    internal ParallelConnectQueueStatusPage(PhoneQueueStatusFixture status)
    {
        Parallel.ApplySystem(Resources);
        System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Margin=new(0,0,0,4);
        var card=new StackPanel();
        card.Children.Add(Line(Ui.Pick("Отправка недоступна","Sending unavailable"),13,true));
        card.Children.Add(Line(Ui.Pick("Файлы на полке остаются локальными. Этот экран не отправляет файлы.",
            "Shelf files stay local. This screen does not send files."),12));
        StatusText=Line(status==PhoneQueueStatusFixture.KnownEmpty
            ?Ui.Pick("Нет заданий в тестовом снимке","No jobs in test snapshot")
            :Ui.Pick("Состояние очереди недоступно","Queue status unavailable"),12,true);
        card.Children.Add(StatusText);
        Children.Add(new Border{Child=card,Padding=new(10),CornerRadius=new(8),Background=Parallel.Fill});
    }
    static TextBlock Line(string value,double size,bool strong=false)=>new()
    {
        Text=value,FontSize=size,FontFamily=Parallel.Font,Foreground=strong?Parallel.Ink:Parallel.Muted,
        FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,5)
    };
}
