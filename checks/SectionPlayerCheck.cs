using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Widgets;
using WinNotch.Media;
using Border=System.Windows.Controls.Border;
using Size=System.Windows.Size;
using Point=System.Windows.Point;

internal static class SectionPlayerCheck
{
    static void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);Console.WriteLine("OK section Player "+label);}
    internal static void Run()
    {
        Directory.CreateDirectory("artifacts");
        foreach(bool english in new[]{false,true})
        {
            var root=new Border { Background=System.Windows.Media.Brushes.Black,UseLayoutRounding=true,Padding=new Thickness(10) };
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,1);
            var player=new Player();root.Child=player;player.ConfigureSectionFirst(true);
            int changes=0;player.SectionHeightChanged+=()=>changes++;
            foreach(bool portrait in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                player.Width=portrait?288:392;
                VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                var source=english?"Browser":"Браузер";var title=english?"A long synthetic track title":"Длинное название трека для проверки";
                player.Display(new Track(Source:source,Title:title,Artist:english?"Artist":"Исполнитель",Previous:true,Toggle:true,Next:true,
                    Seek:true,Position:84,End:236,SessionId:7));
                void Layout(string phase)
                {
                    root.Measure(new Size(player.Width+20,player.Height+20));root.Arrange(new Rect(0,0,player.Width+20,player.Height+20));root.UpdateLayout();
                    var png=new PngBitmapEncoder();
                    var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    image.Render(root);png.Frames.Add(BitmapFrame.Create(image));
                    using var output=File.Create($"artifacts/section-player-{(english?"en":"ru")}-{(portrait?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                }
                player.ShowVolume(new WinNotch.Audio.VolumeState(.55f,false,true));Layout("active");
                double originalHeight=player.Height,originalSeek=player.Seek.Value;
                foreach(var (accent,name) in new[]{(3,"green"),(6,"blue")})
                {
                    Oled.Apply(root.Resources,accent);Layout("accent-"+name);
                    var rail=(SliderRail)player.Seek.Template.FindName("ValueRail",player.Seek);
                    Check(ReferenceEquals(player.Seek.Foreground,root.Resources["Accent"])&&ReferenceEquals(rail.FillBrush,player.Seek.Foreground)&&
                        player.Height==originalHeight&&player.Seek.Value==originalSeek,
                        "actual seek rail dynamically follows the chosen "+name+" accent without moving or resetting playback");
                }
                Check(player.Height==176&&player.Title.Text==title&&player.Previous.IsEnabled&&player.Toggle.IsEnabled&&player.Seek.IsEnabled&&
                    player.Seek.Visibility==Visibility.Visible&&player.TransportStrip.Visibility==Visibility.Visible&&player.VolumeStrip.Visibility==Visibility.Visible&&
                    player.SonyControl.Visibility==Visibility.Collapsed,"actual media and real system volume only; no duplicate Sony quick controls");
                double metadataBottom=player.NowPlaying.TranslatePoint(new Point(0,player.NowPlaying.ActualHeight),player.PlayerLayout).Y;
                double seekTop=player.Seek.TranslatePoint(new Point(),player.PlayerLayout).Y;
                double transportTop=player.TransportStrip.TranslatePoint(new Point(),player.PlayerLayout).Y;
                double toggleCenter=player.Toggle.TranslatePoint(new Point(player.Toggle.ActualWidth/2,0),player.PlayerLayout).X;
                Check(metadataBottom<=seekTop+.5&&seekTop+player.Seek.ActualHeight<=transportTop+.5&&
                    Math.Abs(toggleCenter-player.PlayerLayout.ActualWidth/2)<=.5&&
                    player.Toggle.ActualHeight>=28&&player.Previous.ActualHeight>=24&&player.Next.ActualHeight>=24&&
                    player.CoverTile.ActualWidth==48&&player.Seek.ActualHeight>=14,
                    "separate metadata/seek/transport rows, actual Play remains centered and full controls fit approved compact size");
                Check(player.HeaderSource==source&&player.SourceName.Visibility==Visibility.Collapsed&&ReferenceEquals(player.Meter.Parent,player.NowPlaying),
                    "actual source label for header, existing visualizer host beside metadata");
                foreach(var control in new FrameworkElement[]{player.Title,player.Artist,player.Seek,player.Toggle,player.Previous,player.Next,player.Volume,player.Mute,player.Percent})
                {
                    var p=control.TranslatePoint(new Point(),player);
                    Check(p.X>=-1&&p.Y>=-1&&p.X+control.ActualWidth<=player.ActualWidth+1&&p.Y+control.ActualHeight<=player.ActualHeight+1,
                        "rendered "+control.Name+" inside real player bounds");
                }
                Check(player.Volume.IsEnabled&&player.Mute.IsEnabled&&player.Percent.Text==$"{.55f:P0}"&&player.Volume.Focusable&&player.Mute.Focusable&&Math.Abs(player.Volume.Value-.55)<.001,"actual shared output volume and keyboard controls rendered"); player.Display(new Track());Layout("idle");
                Check(player.Height==158&&player.NoSession&&player.Title.Text==Ui.Pick("Нет воспроизведения","No media playing")&&
                    player.TransportStrip.Visibility==Visibility.Visible&&player.Seek.Visibility==Visibility.Visible&&!player.Seek.IsEnabled&&
                    !player.Previous.IsEnabled&&!player.Toggle.IsEnabled&&!player.Next.IsEnabled&&
                    player.VolumeStrip.Visibility==Visibility.Visible&&player.Volume.IsEnabled&&player.Cover.ImageSource==null,"idle media disabled but actual system volume remains available, no fabricated media");
            }
            Check(changes>=12,"actual media presence emits a height change notification");
            player.ShowVolume(new WinNotch.Audio.VolumeState(0,false,false));Check(!player.Volume.IsEnabled&&!player.Mute.IsEnabled&&player.Percent.Text=="—"&&player.VolumeStrip.Visibility==Visibility.Visible,"unavailable system volume honestly disabled");player.ConfigureSectionFirst(false);
            Check(player.Height==218&&player.VolumeStrip.Visibility==Visibility.Visible&&player.SonyControl.Visibility==Visibility.Visible&&
                player.Seek.Visibility==Visibility.Visible,"legacy player layout restored with existing controls");
            root.Child=null;
        }
    }
}
