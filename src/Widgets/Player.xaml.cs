using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class Player : UserControl
{
    bool sectionFirst;
    Headphones.SonyHeadphoneProvider? detailSony;
    internal event Action? SectionHeightChanged,SectionMetadataChanged;
    internal string HeaderSource=>NoSession?"":SourceName.Text;

    public Player() => InitializeComponent();

    internal void ConfigureSectionFirst(bool enabled)
    {
        sectionFirst=enabled;
        FontFamily=enabled?Parallel.Font:new FontFamily("Segoe UI Variable Text, Segoe UI");
        Seek.Focusable=Previous.Focusable=Toggle.Focusable=Next.Focusable=Volume.Focusable=Mute.Focusable=enabled;
        if(enabled)
        {
            Parallel.ApplyHeader(Resources);
            Seek.SetResourceReference(Control.ForegroundProperty,"Accent"); Volume.Foreground=Parallel.Ink;
            Toggle.Background=Brushes.Transparent;
            Toggle.Foreground=Parallel.Ink;
            Foreground=Parallel.Ink;
            Meter.Resources["Accent"]=Parallel.Media;
        }
        else
        {
            foreach(string key in new[]{"LinearText","LinearMuted","LinearBorder","LinearSurface","LinearHover","LinearPressed","LinearNavFocus"})Resources.Remove(key);
            SetResourceReference(Control.ForegroundProperty,"LinearText");
            Meter.Resources.Remove("Accent");
            Seek.SetResourceReference(Control.ForegroundProperty,"Accent");Volume.SetResourceReference(Control.ForegroundProperty,"Accent");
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
            if(!active){Title.Text=Ui.Pick("Нет воспроизведения","No media playing");Artist.Text=Ui.Pick("Включите музыку или видео","Play something to see it here");}
            // Parallel C keeps the metadata, seek, time, and centered
            // transport on separate rows. Reuse the same actual controls;
            // idle controls are honestly disabled, not fake media data.
            PlayerLayout.Margin=new(0,8,0,0);
            MediaRow.Height=new(active?68:50);SeekRow.Height=new(18);TimeRow.Height=new(14);
            TransportRow.Height=new(40);VolumeRow.Height=new(24);SonyRow.Height=new(0);
            Grid.SetRow(TransportStrip,3);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Stretch;TransportStrip.Width=double.NaN;
            TransportStrip.Visibility=Seek.Visibility=TimeStrip.Visibility=Visibility.Visible;
            TransportButtons.VerticalAlignment=VerticalAlignment.Center;
            NowPlaying.Margin=new(0);NowPlaying.Height=active?60:50;NowPlaying.VerticalAlignment=VerticalAlignment.Top;
            CoverColumn.Width=new(60);CoverTile.Width=CoverTile.Height=48;
            CoverTile.VerticalAlignment=VerticalAlignment.Center;
            ParallelCoverFallback.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            Record.Visibility=Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            Title.FontSize=19;Title.FontWeight=FontWeights.Normal;
            Artist.FontSize=12;Artist.Margin=new(0,2,0,0);
            MediaInfo.Margin=new(0,0,active?32:0,0);
            SourceName.FontSize=SonyCodec.FontSize=10.5;
            SourceName.Visibility=Visibility.Collapsed;
            SonyCodec.Margin=new(0,1,0,0);DockPanel.SetDock(SonyCodec,Dock.Left);
            EmptyMusicGlyph.FontSize=18;
            Seek.Height=18;Seek.Tag="section-first";TimeStrip.Margin=new(0);
            System.Windows.Documents.TextElement.SetFontSize(TimeStrip,10.5);
            // Move the existing meter host, not the meter/service itself;
            // actual playback and visualization keep a single controller.
            if(ReferenceEquals(Meter.Parent,TransportStrip)){TransportStrip.Children.Remove(Meter);NowPlaying.Children.Add(Meter);}
            Grid.SetColumn(Meter,1);Meter.HorizontalAlignment=HorizontalAlignment.Right;Meter.VerticalAlignment=VerticalAlignment.Center;
            Meter.Height=22;Meter.MaxWidth=28;Meter.Margin=new(0);
            Meter.Visibility=active&&track.Playing?Visibility.Visible:Visibility.Collapsed;
            Previous.Width=Previous.Height=Next.Width=Next.Height=34;
            Previous.FontSize=Next.FontSize=17;Toggle.FontSize=19;
            Toggle.Width=Toggle.Height=36;Toggle.Margin=new(46,0,46,0);
            SetTransportIcon(Previous,"previous");SetTransportIcon(Next,"next");SetTransportIcon(Toggle,track.Playing?"pause":"play");
            if(!active||track.Length<=0)Elapsed.Text=Duration.Text="—";
            VolumeStrip.Visibility=Visibility.Visible;SonyControl.Visibility=Visibility.Collapsed;Volume.Height=24;Volume.Tag="section-first";Mute.Width=26;Mute.Height=24;
            SonyCodec.Visibility=active&&SonyCodec.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            Height=active?176:158;
        }
        else
        {
            PlayerLayout.Margin=new(12,7,12,7);
            MediaRow.Height=new(80);SeekRow.Height=new(25);TimeRow.Height=new(13);TransportRow.Height=new(44);
            VolumeRow.Height=new(30);SonyRow.Height=GridLength.Auto;
            Grid.SetRow(TransportStrip,3);
            TransportStrip.HorizontalAlignment=HorizontalAlignment.Stretch;TransportStrip.Width=double.NaN;
            TransportStrip.Visibility=Seek.Visibility=TimeStrip.Visibility=VolumeStrip.Visibility=SonyControl.Visibility=Visibility.Visible;
            TransportButtons.VerticalAlignment=VerticalAlignment.Stretch;NowPlaying.Margin=new(0);NowPlaying.Height=double.NaN;NowPlaying.VerticalAlignment=VerticalAlignment.Stretch;
            CoverColumn.Width=new(88);CoverTile.Width=CoverTile.Height=74;CoverTile.VerticalAlignment=VerticalAlignment.Stretch;
            Record.Visibility=track.Art==null?Visibility.Visible:Visibility.Collapsed;
            EmptyMusicGlyph.Visibility=Visibility.Collapsed;
            Title.FontSize=19;Title.FontWeight=FontWeights.SemiBold;Artist.FontSize=14;Artist.Margin=new(0,4,0,0);
            MediaInfo.Margin=new(0,0,6,0);ParallelCoverFallback.Visibility=Visibility.Collapsed;SourceName.Visibility=NoSession?Visibility.Collapsed:Visibility.Visible;DockPanel.SetDock(SonyCodec,Dock.Right);
            SourceName.Margin=new(0,6,0,0);SonyCodec.Margin=new(6,6,0,0);
            SourceName.FontSize=SonyCodec.FontSize=11;EmptyMusicGlyph.FontSize=26;
            Seek.ClearValue(HeightProperty);Seek.ClearValue(TagProperty);Volume.ClearValue(HeightProperty);Volume.ClearValue(TagProperty);Mute.ClearValue(WidthProperty);Mute.ClearValue(HeightProperty);TimeStrip.Margin=new(0,-7,0,0);
            System.Windows.Documents.TextElement.SetFontSize(TimeStrip,11);
            if(ReferenceEquals(Meter.Parent,NowPlaying)){NowPlaying.Children.Remove(Meter);TransportStrip.Children.Add(Meter);}
            Grid.SetColumn(Meter,0);Meter.Visibility=Visibility.Visible;
            Meter.HorizontalAlignment=HorizontalAlignment.Right;Meter.VerticalAlignment=VerticalAlignment.Center;
            Meter.Height=double.NaN;Meter.MaxWidth=double.PositiveInfinity;Meter.Margin=new(0,0,6,0);
            Previous.Width=Previous.Height=Next.Width=Next.Height=34;
            Previous.FontSize=Next.FontSize=17;Toggle.FontSize=18;
            Toggle.Width=Toggle.Height=37;Toggle.Margin=new(10,0,10,0);
            Previous.Content="\uE892";Next.Content="\uE893";Toggle.Content=track.Playing?"\uE769":"\uE768";
            if(track.Length<=0)Elapsed.Text=Duration.Text="-:--";
            SonyCodec.Visibility=SonyCodec.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            var s=detailSony?.State;
            Height=218+(s is {Ready:true,Connected:true,Noise:not null}?(s.Noise.Mode==Headphones.NoiseMode.Ambient?82:50)+(s.Error=="confirm"||s.Noise.Mode==null?20:0):0);
        }
        if(sectionFirst&&Math.Abs(old-Height)>.1)SectionHeightChanged?.Invoke();
    }

    // Simple original solid transport glyphs using native WPF vectors.
    // The target size and center do not depend on glyph or playback state.
    static void SetTransportIcon(Button button,string role)
    {
        if(button.Content is System.Windows.Shapes.Path existing&&Equals(existing.Tag,role))return;
        var geometry=role switch
        {
            "previous"=>"M2,2 H4 V16 H2 Z M4,9 L15,2 V16 Z",
            "next"=>"M16,2 H14 V16 H16 Z M14,9 L3,2 V16 Z",
            "pause"=>"M4,1 H7 V17 H4 Z M11,1 H14 V17 H11 Z",
            _=>"M4,1 L16,9 L4,17 Z"
        };
        var icon=new System.Windows.Shapes.Path{Tag=role,Data=Geometry.Parse(geometry),Width=role is "play" or "pause"?18:16,
            Height=role is "play" or "pause"?18:16,Stretch=Stretch.Uniform,IsHitTestVisible=false};
        icon.SetBinding(System.Windows.Shapes.Shape.FillProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=button});
        button.Content=icon;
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
