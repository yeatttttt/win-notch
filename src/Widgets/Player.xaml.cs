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
            MediaRow.Height=new(active?58:48);SeekRow.Height=new(active?20:0);TimeRow.Height=new(active?13:0);
            TransportRow.Height=VolumeRow.Height=SonyRow.Height=new(0);
            Grid.SetRow(TransportStrip,0);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Right;
            TransportStrip.Width=132;
            TransportStrip.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            TransportButtons.VerticalAlignment=VerticalAlignment.Top;
            NowPlaying.Margin=new(0,0,active?142:0,0);
            CoverColumn.Width=new(58);CoverTile.Width=CoverTile.Height=46;
            Record.Visibility=Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            Title.FontSize=16;Artist.FontSize=12;Artist.Margin=new(0,2,0,0);
            SourceName.Margin=new(0,2,0,0);SonyCodec.Margin=new(6,2,0,0);
            Seek.Height=20;TimeStrip.Margin=new(0,-2,0,0);
            Seek.Visibility=TimeStrip.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            Meter.HorizontalAlignment=HorizontalAlignment.Center;Meter.VerticalAlignment=VerticalAlignment.Bottom;
            Meter.Height=18;Meter.MaxWidth=104;Meter.Margin=new(0);
            Previous.Width=Previous.Height=Next.Width=Next.Height=28;
            Toggle.Width=Toggle.Height=32;Toggle.Margin=new(6,0,6,0);
            VolumeStrip.Visibility=SonyControl.Visibility=Visibility.Collapsed;
            SonyCodec.Visibility=active&&SonyCodec.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            Height=(active?58+20+13:48)+14;
        }
        else
        {
            MediaRow.Height=new(80);SeekRow.Height=new(25);TimeRow.Height=new(13);TransportRow.Height=new(44);
            VolumeRow.Height=new(30);SonyRow.Height=GridLength.Auto;
            Grid.SetRow(TransportStrip,3);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Stretch;TransportStrip.Width=double.NaN;
            TransportStrip.Visibility=Seek.Visibility=TimeStrip.Visibility=VolumeStrip.Visibility=SonyControl.Visibility=Visibility.Visible;
            TransportButtons.VerticalAlignment=VerticalAlignment.Stretch;NowPlaying.Margin=new(0);
            CoverColumn.Width=new(88);CoverTile.Width=CoverTile.Height=74;
            Record.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=Visibility.Collapsed;
            Title.FontSize=19;Artist.FontSize=14;Artist.Margin=new(0,4,0,0);
            SourceName.Margin=new(0,6,0,0);SonyCodec.Margin=new(6,6,0,0);
            Seek.ClearValue(HeightProperty);TimeStrip.Margin=new(0,-7,0,0);
            Meter.HorizontalAlignment=HorizontalAlignment.Right;Meter.VerticalAlignment=VerticalAlignment.Center;
            Meter.Height=double.NaN;Meter.MaxWidth=double.PositiveInfinity;Meter.Margin=new(0,0,6,0);
            Previous.Width=Previous.Height=Next.Width=Next.Height=34;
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
        SonyCodec.Visibility = codec != null && (!sectionFirst || !NoSession) ? Visibility.Visible : Visibility.Collapsed;
    }
}
