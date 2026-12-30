using System.Windows.Automation;
using System.Windows.Controls;

namespace WinNotch.Widgets;

internal sealed record ParallelLinkOperations(Func<Task<string?>> Paste,Func<string,Task> Copy)
{
    internal static ParallelLinkOperations Native()=>new(
        ()=>ClipBoardPage.OnSta(()=>Clipboard.ContainsText()?Clipboard.GetText():null),
        async value=>{await ClipBoardPage.OnSta(()=>{Clipboard.SetText(value);return true;});});
}

// Real local transformation only, no request, visit, automatic clipboard read
// or copy. Explicit async actions capture one revision, never overwrite a later edit.
internal sealed class ParallelCleanLinkPage : Grid,IDisposable
{
    readonly ParallelLinkOperations operations;
    readonly TextBox input=new(){MaxLength=8192,AcceptsReturn=true,MinHeight=30,MaxHeight=78,Height=double.NaN,FontSize=12,Padding=new(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Stretch,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBox result=new(){IsReadOnly=true,AcceptsReturn=true,MinHeight=30,MaxHeight=90,Height=double.NaN,FontSize=12,Padding=new(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Stretch,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBlock status=Parallel.Text("",11,Parallel.Muted);
    readonly Button paste=new(),copy=new();
    string? clean;
    int revision;
    bool pending,closed;
    internal TextBox Input=>input;
    internal TextBox Result=>result;
    internal Button CopyButton=>copy;
    internal Button PasteButton=>paste;
    internal TextBlock Status=>status;
    internal bool Pending=>pending;
    internal ParallelCleanLinkPage(ParallelLinkOperations? ops=null)
    {
        operations=ops??ParallelLinkOperations.Native();
        Parallel.ApplyHeader(Resources);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Margin=new(0,4,0,0);MinHeight=120;
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new());
        var line=new DockPanel{Margin=new(0,0,0,6)};
        paste.Content="\uE77F";paste.FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets");paste.FontSize=14;
        paste.Width=28;paste.Height=30;paste.Margin=new(5,0,0,0);paste.Padding=new(0);paste.Foreground=Parallel.Muted;
        paste.ToolTip=Ui.Pick("Вставить ссылку","Paste link");AutomationProperties.SetName(paste,paste.ToolTip.ToString());
        DockPanel.SetDock(paste,Dock.Right);line.Children.Add(paste);
        input.ToolTip=Ui.Pick("Исходная ссылка","Original URL");AutomationProperties.SetName(input,input.ToolTip.ToString());
        line.Children.Add(input);Children.Add(line);
        AutomationProperties.SetName(result,Ui.Pick("Очищенная ссылка","Clean URL"));result.Margin=new(0,0,0,7);
        SetRow(result,1);Children.Add(result);
        status.TextWrapping=TextWrapping.Wrap;status.TextTrimming=TextTrimming.None;status.Margin=new(0,0,0,8);
        SetRow(status,2);Children.Add(status);
        copy.Content=Ui.Pick("Копировать ссылку","Copy clean URL");copy.MinHeight=26;copy.HorizontalAlignment=HorizontalAlignment.Right;copy.VerticalAlignment=VerticalAlignment.Bottom;
        copy.Background=Brushes.White;copy.Foreground=Brushes.Black;copy.Padding=new(10,4,10,4);
        AutomationProperties.SetName(copy,Ui.Pick("Копировать очищенную ссылку","Copy clean URL"));SetRow(copy,3);Children.Add(copy);
        input.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter)e.Handled=true;};
        input.TextChanged+=(_,_)=>Preview();
        paste.Click+=async(_,_)=>await PasteAsync();
        copy.Click+=async(_,_)=>await CopyAsync();
        Preview();
    }
    void Message(string text,Brush ink){status.Text=text;status.Foreground=ink;}
    void SyncActions()
    {
        paste.IsEnabled=!pending&&!closed;
        copy.IsEnabled=!pending&&!closed&&clean!=null;
    }
    void Preview()
    {
        revision++;clean=null;result.Clear();result.Visibility=Visibility.Collapsed;
        if(string.IsNullOrWhiteSpace(input.Text))
            Message(Ui.Pick("Вставьте URL. Метки отслеживания удаляются без смены адреса назначения.","Paste a URL to remove tracking tags without changing its destination."),Parallel.Muted);
        else
        {
            try
            {
                if(input.Text.Trim().IndexOfAny(['\r','\n'])>=0)throw new FormatException(Ui.Pick("Введите одну ссылку HTTP или HTTPS.","Enter a single HTTP or HTTPS link."));
                clean=Toolbox.CleanLink(input.Text);
                result.Text=clean;result.Visibility=Visibility.Visible;
                Message(clean==input.Text.Trim()?Ui.Pick("Метки отслеживания не найдены.","No recognized tracking tags found."):
                    Ui.Pick("Метки удалены. Остальные параметры и фрагмент сохранены.","Tracking tags removed. Other parameters and fragment preserved."),Parallel.Muted);
            }
            catch(FormatException ex){Message(ex.Message,Parallel.Danger);}
        }
        SyncActions();
    }
    internal async Task<bool> PasteAsync()
    {
        if(pending||closed)return false;pending=true;SyncActions();int observed=revision;
        try
        {
            string? text=await operations.Paste();
            if(closed||observed!=revision)return false;
            if(string.IsNullOrWhiteSpace(text)){Message(Ui.Pick("В буфере обмена нет текста.","Clipboard has no text."),Parallel.Muted);return false;}
            if(text.Length>input.MaxLength){Message(Ui.Pick("Ссылка слишком длинная (максимум 8192 символа).","Link too long (maximum 8192 characters)."),Parallel.Danger);return false;}
            if(input.Text==text)Preview();else input.Text=text;return true;
        }
        catch(Exception){if(!closed&&observed==revision)Message(Ui.Pick("Не удалось вставить ссылку.","Could not paste link."),Parallel.Danger);return false;}
        finally{pending=false;if(!closed)SyncActions();}
    }
    internal async Task<bool> CopyAsync()
    {
        if(pending||closed||clean is not string value)return false;pending=true;SyncActions();int observed=revision;
        try
        {
            await operations.Copy(value);
            if(!closed&&observed==revision)Message(Ui.Pick("Ссылка скопирована.","Link copied."),Parallel.Positive);
            return true;
        }
        catch(Exception){if(!closed&&observed==revision)Message(Ui.Pick("Не удалось скопировать ссылку.","Could not copy link."),Parallel.Danger);return false;}
        finally{pending=false;if(!closed)SyncActions();}
    }
    public void Dispose(){closed=true;revision++;SyncActions();}
}
