using System.Windows.Controls;
using System.Windows.Documents;

namespace WinNotch.Widgets;

// Native WPF palette for the approved Parallel C vertical slice. Keep separate
// from the historical palettes: no automatic mutation of the user's Accent.
internal static class Parallel
{
    internal static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    internal static readonly Brush Ink=Oled.BrushFrom("#F5F5F7"), Muted=Oled.BrushFrom("#929298"), Subtle=Oled.BrushFrom("#818186"),
        Hairline=Oled.BrushFrom("#171717"), Track=Oled.BrushFrom("#323232"), Fill=Oled.BrushFrom("#121212"), Selected=Oled.BrushFrom("#242424"),
        Cpu=Oled.BrushFrom("#0A84FF"), Ram=Oled.BrushFrom("#5BE0E2"), Gpu=Oled.BrushFrom("#FF8FB6"),
        Codex=Oled.BrushFrom("#98DBB0"), Claude=Oled.BrushFrom("#E5A385"), Antigravity=Oled.BrushFrom("#9CB9FF"), Cursor=Oled.BrushFrom("#D4D5DF"),
        Positive=Oled.BrushFrom("#6CC892"), Warning=Oled.BrushFrom("#E5C890"), Danger=Oled.BrushFrom("#E78284"), Media=Oled.BrushFrom("#C07BC1");
    internal static Brush Provider(string id)=>id switch
    {
        "codex"=>Codex,"claude"=>Claude,"antigravity"=>Antigravity,"cursor"=>Cursor,_=>Muted
    };
    internal static TextBlock Text(string text,double size=12,Brush? color=null,bool semibold=false)
    {
        var label=new TextBlock{Text=text,FontFamily=Font,FontSize=size,Foreground=color??Ink,
            FontWeight=semibold?FontWeights.SemiBold:FontWeights.Normal,
            TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap};
        Typography.SetNumeralAlignment(label,FontNumeralAlignment.Tabular);
        return label;
    }
    internal static void ApplyHeader(ResourceDictionary resources)
    {
        resources["LinearText"]=Ink;resources["LinearMuted"]=Muted;
        resources["LinearBorder"]=Hairline;resources["LinearSurface"]=Fill;
        resources["LinearHover"]=Fill;resources["LinearPressed"]=Selected;
        resources["LinearNavFocus"]=Muted;
    }
}
