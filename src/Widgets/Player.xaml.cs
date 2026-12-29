using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class Player : UserControl
{
    bool sectionFirst;
    Headphones.SonyHeadphoneProvider? detailSony;
    internal event Action? SectionHeightChanged;

    public Player() => InitializeComponent();

    internal void ConfigureSectionFirst(bool enabled)
    {
        sectionFirst=enabled;
        FontFamily=enabled?Instrument.Font:new FontFamily("Segoe UI Variable Text, Segoe UI");
        Seek.Focusable=Previous.Focusable=Toggle.Focusable=Next.Focusable=enabled;
        if(enabled)
        {
            Seek.Foreground=Instrument.Text;
            Toggle.Background=Instrument.Text;
            Toggle.Foreground=Brushes.Black;
        }
        else
        {
            Seek.SetResourceReference(Control.ForegroundProperty,"Accent");
            Toggle.SetResourceReference(Control.BackgroundProperty,"LinearSurface");
            Toggle.SetResourceReference(Control.ForegroundProperty,"Accent");
        }
        RefreshDetailLayout();
    }

    // Section-first uses the actual media view, not a second media controller or Home.
    // The global mixer/display and model-specific headphone controls stay in their own tabs.
    void RefreshDetailLayout()
    {
        double old=Height;
        if(sectionFirst)
        {
            bool active=!NoSession;
            // Compact real media: retain all controls and readable hit targets, remove
            // redundant padding and exaggerated transport reserve across display sizes.
            PlayerLayout.Margin=new(8,4,8,4);
            MediaRow.Height=new(active?44:34);SeekRow.Height=new(active?14:0);TimeRow.Height=new(active?12:0);
            TransportRow.Height=VolumeRow.Height=SonyRow.Height=new(0);
            Grid.SetRow(TransportStrip,0);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Right;
            TransportStrip.Width=98;
            TransportStrip.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            TransportButtons.VerticalAlignment=VerticalAlignment.Top;
            NowPlaying.Margin=new(0,0,active?106:0,0);
            CoverColumn.Width=new(44);CoverTile.Width=CoverTile.Height=active?36:30;
            CoverTile.VerticalAlignment=VerticalAlignment.Center;
            Record.Visibility=Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            Title.FontSize=13.5;Artist.FontSize=11;Artist.Margin=new(0,0,0,0);
            SourceName.FontSize=SonyCodec.FontSize=10.5;
            SourceName.Margin=new(0,0,0,0);SonyCodec.Margin=new(4,0,0,0);
            EmptyMusicGlyph.FontSize=18;
            Seek.Height=14;Seek.Tag="section-first";TimeStrip.Margin=new(0,0,0,0);
            System.Windows.Documents.TextElement.SetFontSize(TimeStrip,10.5);
            Seek.Visibility=TimeStrip.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            Meter.HorizontalAlignment=HorizontalAlignment.Center;Meter.VerticalAlignment=VerticalAlignment.Bottom;
            Meter.Height=12;Meter.MaxWidth=92;Meter.Margin=new(0);
            Previous.Width=Previous.Height=Next.Width=Next.Height=24;
            Previous.FontSize=Next.FontSize=14;Toggle.FontSize=16;
            Toggle.Width=Toggle.Height=28;Toggle.Margin=new(6,0,6,0);
            VolumeStrip.Visibility=SonyControl.Visibility=Visibility.Collapsed;
            SonyCodec.Visibility=active&&SonyCodec.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            Height=(active?44+14+12:34)+8;
        }
        else
        {
            PlayerLayout.Margin=new(12,7,12,7);
            MediaRow.Height=new(80);SeekRow.Height=new(25);TimeRow.Height=new(13);TransportRow.Height=new(44);
            VolumeRow.Height=new(30);SonyRow.Height=GridLength.Auto;
            Grid.SetRow(TransportStrip,3);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Stretch;TransportStrip.Width=double.NaN;
            TransportStrip.Visibility=Seek.Visibility=TimeStrip.Visibility=VolumeStrip.Visibility=SonyControl.Visibility=Visibility.Visible;
            TransportButtons.VerticalAlignment=VerticalAlignment.Stretch;NowPlaying.Margin=new(0);
            CoverColumn.Width=new(88);CoverTile.Width=CoverTile.Height=74;CoverTile.VerticalAlignment=VerticalAlignment.Stretch;
            Record.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=Visibility.Collapsed;
            Title.FontSize=19;Artist.FontSize=14;Artist.Margin=new(0,4,0,0);
            SourceName.Margin=new(0,6,0,0);SonyCodec.Margin=new(6,6,0,0);
            SourceName.FontSize=SonyCodec.FontSize=11;EmptyMusicGlyph.FontSize=26;
            Seek.ClearValue(HeightProperty);Seek.ClearValue(TagProperty);TimeStrip.Margin=new(0,-7,0,0);
            System.Windows.Documents.TextElement.SetFontSize(TimeStrip,11);
            Meter.HorizontalAlignment=HorizontalAlignment.Right;Meter.VerticalAlignment=VerticalAlignment.Center;
            Meter.Height=double.NaN;Meter.MaxWidth=double.PositiveInfinity;Meter.Margin=new(0,0,6,0);
            Previous.Width=Previous.Height=Next.Width=Next.Height=34;
            Previous.FontSize=Next.FontSize=17;Toggle.FontSize=18;
            Toggle.Width=Toggle.Height=37;Toggle.Margin=new(10,0,10,0);
            SonyCodec.Visibility=SonyCodec.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            var s=detailSony?.State;
            Height=218+(s is {Ready:true,Connected:true,Noise:not null}?(s.Noise.Mode==Headphones.NoiseMode.Ambient?82:50)+(s.Error=="confirm"||s.Noise.Mode==null?20:0):0);
        }
        if(sectionFirst&&Math.Abs(old-Height)>.1)SectionHeightChanged?.Invoke();
    }

    internal void BindSony(Headphones.SonyHeadphoneProvider provider, Action open)
    {
        if (SonyControl.Content != null) return;
        detailSony=provider;
        SonyControl.Content = new SonyQuick(provider, open);
        provider.Changed += RefreshDetailLayout;
        RefreshDetailLayout();
    }
    internal void ShowSonyCodec(string? codec)
    {
        SonyCodec.Text = codec ?? "";
        SonyCodec.ToolTip=SonyCodec.Text;
        SonyCodec.Visibility = codec != null && (!sectionFirst || !NoSession) ? Visibility.Visible : Visibility.Collapsed;
    }
}
