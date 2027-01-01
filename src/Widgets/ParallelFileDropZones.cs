using System.Collections.Generic;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;
using static WinNotch.Integration.FileDropRouting;

namespace WinNotch.Widgets;

// Presentation only. Hit testing uses the three rendered tile geometries;
// no nearest-zone fallback, file metadata, receiver selection or network work.
internal sealed class ParallelFileDropZones : Grid
{
    sealed record Tile(Border Frame,TextBlock Icon,TextBlock Title,TextBlock Hint);
    readonly Dictionary<Zone,Tile> tiles=new();
    readonly TextBlock title=Wrap("",13,Parallel.Ink,true),feedback=Wrap("",10.5,Parallel.Muted);
    State state;
    Zone hovered;
    internal Zone Hovered=>hovered;
    internal TextBlock FeedbackText=>feedback;

    static TextBlock Wrap(string value,double font,Brush color,bool semibold=false)
    {
        var t=Parallel.Text(value,font,color,semibold);
        t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.TextAlignment=TextAlignment.Center;
        return t;
    }
    static string T(string ru,string en)=>Ui.Pick(ru,en);
    internal ParallelFileDropZones()
    {
        Margin=new(7,6,7,5);UseLayoutRounding=true;
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        RowDefinitions.Add(new());
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        title.Margin=new(0,0,0,5);Children.Add(title);
        var columns=new UniformGrid{Columns=3,Rows=1,Margin=new(0,0,0,3)};
        foreach(var (zone,glyph) in new[]{(Zone.Shelf,"\uE8B7"),(Zone.ShelfAndPhone,"\uE898"),(Zone.Phone,"\uE8EA")})
        {
            var content=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var icon=new TextBlock{Text=glyph,FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize=20,Foreground=Parallel.Muted,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,0,0,5)};
            var label=Wrap("",11.5,Parallel.Ink,true);var hint=Wrap("",10.5,Parallel.Muted);
            hint.Margin=new(0,3,0,0);content.Children.Add(icon);content.Children.Add(label);content.Children.Add(hint);
            var border=new Border{Child=content,CornerRadius=new(8),Background=Parallel.Fill,
                BorderBrush=Parallel.Track,BorderThickness=new(1),Margin=new(2,0,2,0),Padding=new(4,5,4,5),
                SnapsToDevicePixels=true};
            tiles.Add(zone,new(border,icon,label,hint));columns.Children.Add(border);
        }
        SetRow(columns,1);Children.Add(columns);
        feedback.Margin=new(0,0,0,2);feedback.Height=34;AutomationProperties.SetLiveSetting(feedback,AutomationLiveSetting.Polite);
        SetRow(feedback,2);Children.Add(feedback);
        Present(new(false,false,false,false,PhoneAvailability.Unavailable),Zone.None);
    }
    internal void Present(State current,Zone hit)
    {
        state=current;hovered=hit;title.Text=T("Куда поместить файлы?","Where should the files go?");
        foreach(var (zone,tile) in tiles)
        {
            var decision=Evaluate(current,zone);
            tile.Title.Text=zone switch
            {
                Zone.Shelf=>T("Полка","Shelf"),Zone.ShelfAndPhone=>T("Полка + телефон","Shelf + phone"),_=>T("Телефон","Phone")
            };
            tile.Hint.Text=decision.Feedback switch
            {
                Feedback.CopyToShelf=>T("Копия","Copy"),
                Feedback.ShelfPhoneUnavailable=>T("Только полка","Shelf only"),
                Feedback.ChooseRecipient=>T("Выбрать телефон","Choose phone"),
                Feedback.ConfirmRecipient=>T("Проверить телефон","Review phone"),
                Feedback.PrepareLocalCopy=>T("Локальная копия","Local copy"),
                Feedback.ShelfBusy=>T("Полка занята","Shelf busy"),
                Feedback.PhoneUnavailable=>T("Недоступно","Unavailable"),
                _=>zone==Zone.Phone?T("Недоступно","Unavailable"):T("Недоступно","Unavailable")
            };
            bool accepted=decision.Accepted;
            bool selected=hit==zone;
            tile.Frame.Opacity=accepted?1:.48;
            tile.Frame.Background=selected&&accepted?Parallel.Selected:Parallel.Fill;
            if(selected&&accepted)tile.Frame.SetResourceReference(Border.BorderBrushProperty,"Accent");
            else tile.Frame.BorderBrush=Parallel.Track;
            if(selected&&accepted)tile.Icon.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            else tile.Icon.Foreground=zone==Zone.ShelfAndPhone&&accepted?Parallel.Warning:Parallel.Muted;
            tile.Hint.Foreground=decision.Feedback==Feedback.ShelfPhoneUnavailable?Parallel.Warning:Parallel.Muted;
            AutomationProperties.SetName(tile.Frame,tile.Title.Text+" · "+tile.Hint.Text);
        }
        var active=Evaluate(current,hit);
        feedback.Text=active.Feedback switch
        {
            Feedback.CopyToShelf=>T("Отпустите, чтобы скопировать на полку.","Release to copy to Shelf."),
            Feedback.ShelfPhoneUnavailable=>T("Отпустите: копия на полку, без отправки.","Release: Shelf copy, no phone transfer."),
            // Pending intent is review only; the rendered route cannot assert
            // that a phone transfer is staged, authorized, or has started.
            Feedback.ChooseRecipient when active.SaveShelf=>T("Полка + выбор телефона, без отправки.","Shelf + choose phone, no send yet."),
            Feedback.ChooseRecipient=>T("Выберите телефон, без отправки.","Choose a phone, no send yet."),
            Feedback.ConfirmRecipient when active.SaveShelf=>T("Полка + проверка телефона, без отправки.","Shelf + review phone, no send yet."),
            Feedback.ConfirmRecipient=>T("Проверьте телефон, без отправки.","Review phone, no send yet."),
            Feedback.PrepareLocalCopy when active.SaveShelf=>T("Полка + подготовка копии, без отправки.","Shelf + local copy review, no send."),
            Feedback.PrepareLocalCopy=>T("Подготовить локальную копию, без отправки.","Review local copy, no send."),
            Feedback.PhoneUnavailable=>T("Отправка на телефон пока недоступна.","Phone sending is not available."),
            Feedback.ShelfBusy=>T("Дождитесь завершения операции на полке.","Wait for the Shelf operation to finish."),
            _=>T("Переместите файлы в зону · Esc отменяет","Move files into a zone · Esc cancels")
        };
        feedback.Foreground=active.Accepted?Parallel.Ink:Parallel.Muted;
    }
    internal Rect? Bounds(Zone zone,Visual ancestor)
    {
        if(!tiles.TryGetValue(zone,out var tile)||tile.Frame.ActualWidth<=0||tile.Frame.ActualHeight<=0)return null;
        try{return tile.Frame.TransformToAncestor(ancestor).TransformBounds(new Rect(new Point(),tile.Frame.RenderSize));}
        catch(InvalidOperationException){return null;}
    }
    internal Zone Hit(Point point,Visual ancestor)
    {
        foreach(var zone in new[]{Zone.Shelf,Zone.ShelfAndPhone,Zone.Phone})
        {
            if(Bounds(zone,ancestor) is not {} rect||!rect.Contains(point))continue;
            // Border corners are intentionally not part of the target.
            double r=Math.Min(8,Math.Min(rect.Width,rect.Height)/2);
            if(new RectangleGeometry(rect,r,r).FillContains(point))return zone;
        }
        return Zone.None;
    }
    internal string ZoneLabel(Zone zone)=>tiles[zone].Title.Text+" · "+tiles[zone].Hint.Text;
    internal bool ZoneAccepted(Zone zone)=>Evaluate(state,zone).Accepted;
}
