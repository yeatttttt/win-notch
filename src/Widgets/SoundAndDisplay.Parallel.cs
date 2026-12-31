using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Audio;
using WinNotch.Headphones;

namespace WinNotch.Widgets;

internal sealed partial class SoundAndDisplay
{
    internal static readonly Style ParallelAudioSlider=(Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
               xmlns:w="clr-namespace:WinNotch.Widgets;assembly=WinNotch" TargetType="Slider">
          <Setter Property="Cursor" Value="Hand"/><Setter Property="ForceCursor" Value="True"/>
          <Setter Property="Height" Value="22"/><Setter Property="IsMoveToPointEnabled" Value="False"/>
          <Setter Property="FocusVisualStyle" Value="{DynamicResource SectionNavFocus}"/>
          <Setter Property="w:TrackDrag.Enabled" Value="True"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
            <Grid Background="Transparent">
              <w:SliderRail Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" Value="{TemplateBinding Value}"
                ThumbSize="10" Thickness="4" ThumbCenteredEnds="True" RailBrush="#323232" FillBrush="#F5F5F7" IsHitTestVisible="False"/>
              <Track x:Name="PART_Track">
                <Track.DecreaseRepeatButton><RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton><RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False"><RepeatButton.Template><ControlTemplate><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
                <Track.Thumb><Thumb Width="10" Height="10"><Thumb.Template><ControlTemplate TargetType="Thumb"><Ellipse Fill="#F5F5F7" Stroke="#22FFFFFF" StrokeThickness="1"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
              </Track>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".45"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
    Grid? soundPanes;
    StackPanel? soundAudio;
    Border? soundDivider;
    ParallelHeadphonePane? headphonePane;
    ParallelMicrophonePane? microphonePane;
    internal bool HasMicrophone=>microphonePane!=null;
    internal void RetireMicrophone()=>microphonePane?.Retire();
    bool soundSplit;
    internal bool HasSony=>headphonePane?.Visibility==Visibility.Visible;
    internal bool SoundSplit=>soundSplit;
    bool lastSony;

    void BuildParallelSound(SonyHeadphoneProvider? provider,Action? open,MicrophoneController? microphone,Func<bool>? microphoneRouteSafe)
    {
        Parallel.ApplySystem(Resources);System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Margin=new(0);
        soundPanes=new Grid();
        soundAudio=new StackPanel();
        var header=new DockPanel{Height=28};
        refresh.SetResourceReference(StyleProperty,"LinearNav");refresh.Width=24;refresh.Height=24;
        DockPanel.SetDock(refresh,Dock.Right);header.Children.Add(refresh);
        var heading=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        heading.Children.Add(Parallel.Text(Ui.Pick("Звук","Sound"),15,Parallel.Ink,true));
        var defaultOutput=Parallel.Text(Ui.Pick("Системная громкость","System volume"),10.5,Parallel.Muted);
        defaultOutput.Margin=new(8,0,0,0);defaultOutput.VerticalAlignment=VerticalAlignment.Center;heading.Children.Add(defaultOutput);
        header.Children.Add(heading);soundAudio.Children.Add(header);
        if(microphone!=null&&microphoneRouteSafe!=null){microphonePane=new(microphone,microphoneRouteSafe);soundAudio.Children.Add(microphonePane);}
        soundAudio.Children.Add(audioRows);
        status.FontFamily=Parallel.Font;status.Foreground=Parallel.Muted;status.FontSize=11;status.TextWrapping=TextWrapping.Wrap;
        status.Margin=new(0,6,0,0);status.Text=Ui.Pick("Получение аудиосеансов…","Reading audio sessions…");soundAudio.Children.Add(status);
        soundPanes.Children.Add(soundAudio);
        soundDivider=new Border{Background=Parallel.Hairline,Visibility=Visibility.Collapsed};
        soundPanes.Children.Add(soundDivider);
        if(provider!=null&&open!=null)
        {
            headphonePane=new ParallelHeadphonePane(provider,open);
            soundPanes.Children.Add(headphonePane);
            headphonePane.LayoutChanged+=()=>
            {
                FitSound(soundPanes.ActualWidth);
                if(lastSony!=HasSony){lastSony=HasSony;contentChanged?.Invoke();}
            };
            lastSony=HasSony;
        }
        soundPanes.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitSound(e.NewSize.Width);};
        Children.Add(Oled.Scroll(soundPanes));
        FitSound(700);
    }

    internal void RenderSony()=>headphonePane?.Render();
    internal double HeightAt(double width){if(soundPanes==null)return 0;FitSound(width);soundPanes.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));return soundPanes.DesiredSize.Height;}

    void FitSound(double width)
    {
        if(soundPanes==null||soundAudio==null||soundDivider==null)return;
        soundSplit=HasSony&&width>=590;
        bool sony=HasSony;
        soundPanes.RowDefinitions.Clear();soundPanes.ColumnDefinitions.Clear();
        soundPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        soundPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(soundSplit?2:1,GridUnitType.Star)});
        Grid.SetRow(soundAudio,0);Grid.SetColumn(soundAudio,0);soundAudio.Margin=new(0);
        soundDivider.Visibility=sony?Visibility.Visible:Visibility.Collapsed;
        if(sony&&headphonePane!=null)
        {
            if(soundSplit)
            {
                soundPanes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
                soundPanes.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetRow(soundDivider,0);Grid.SetColumn(soundDivider,1);Grid.SetRow(headphonePane,0);Grid.SetColumn(headphonePane,2);
                soundDivider.Width=1;soundDivider.Height=double.NaN;soundDivider.Margin=new(0,0,0,0);
                soundAudio.Margin=new(0,0,12,0);headphonePane.Margin=new(12,0,0,0);
            }
            else
            {
                soundPanes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
                soundPanes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                Grid.SetColumn(soundDivider,0);Grid.SetRow(soundDivider,1);Grid.SetColumn(headphonePane,0);Grid.SetRow(headphonePane,2);
                soundDivider.Width=double.NaN;soundDivider.Height=1;soundDivider.Margin=new(0);
                soundAudio.Margin=new(0,0,0,12);headphonePane.Margin=new(0,12,0,0);
            }
        }
        double audioWidth=soundSplit?Math.Max(220,width*2/3-14):width;
        foreach(var row in audioRows.Children.OfType<Grid>())if(row.ColumnDefinitions.Count==3)
        {
            row.ColumnDefinitions[0].Width=new GridLength(audioWidth<430?Math.Clamp(audioWidth*.46,126,150):Math.Clamp(audioWidth*.30,90,150));
            if(row.Children.OfType<DockPanel>().FirstOrDefault()?.Children.OfType<TextBlock>().FirstOrDefault(t=>Equals(t.Tag,"master-name")) is {} masterName)
                masterName.Text=audioWidth<430?Ui.Pick("Громкость","Volume"):masterName.ToolTip?.ToString()??masterName.Text;
        }
    }

    void RenderParallelLevels(IReadOnlyList<AppMixer.Row> levels,long revision)
    {
        audioRows.Children.Clear();
        bool master=levels.Any(row=>row.Key=="master");
        foreach(var entry in levels.OrderBy(row=>row.Key=="master"?0:1))
        {
            if(embedded&&entry.Key=="master")continue;
            var row=new Grid{Height=28,Tag="audio-row"};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(144)});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(42)});
            var label=new DockPanel{Margin=new(0,0,8,0)};
            FrameworkElement glyph=entry.Icon!=null?new Image{Source=entry.Icon,Width=16,Height=16}:
                new TextBlock{Text="\uE767",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=14,Width=16,Foreground=Parallel.Ink};
            glyph.VerticalAlignment=VerticalAlignment.Center;glyph.Margin=new(0,0,8,0);DockPanel.SetDock(glyph,Dock.Left);label.Children.Add(glyph);
            var name=Parallel.Text(entry.Name,12,Parallel.Ink,true);name.VerticalAlignment=VerticalAlignment.Center;name.ToolTip=entry.Name;if(entry.Key=="master")name.Tag="master-name";label.Children.Add(name);row.Children.Add(label);
            var reading=Parallel.Text($"{entry.Percent}%",11.5,Parallel.Ink,true);reading.TextAlignment=TextAlignment.Right;reading.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(reading,2);row.Children.Add(reading);
            var slider=new Slider{Minimum=0,Maximum=100,Value=Math.Clamp(entry.Percent,0,100),TickFrequency=1,IsSnapToTickEnabled=true,
                Style=ParallelAudioSlider,Tag=entry.Key,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(slider,Ui.Pick("Громкость · ","Volume · ")+entry.Name);
            slider.ValueChanged+=(_,_)=>{int value=(int)slider.Value;if(QueueWrite(entry.Target,value,revision))reading.Text=$"{value}%";};
            Grid.SetColumn(slider,1);row.Children.Add(slider);audioRows.Children.Add(row);
            if(entry.Key=="master"&&levels.Count>1)audioRows.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,0,0,1)});
        }
        status.Text=!master?Ui.Pick("Нет активного устройства вывода по умолчанию.","No active default output."):
            !HasSessions?Ui.Pick("Нет активных сеансов. Приложения появятся при воспроизведении звука.","No active sessions. Apps appear when they play audio."):"";
        status.Visibility=status.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(soundPanes!=null)FitSound(soundPanes.ActualWidth>0?soundPanes.ActualWidth:700);
    }
}
