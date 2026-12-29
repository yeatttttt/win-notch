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
                player.Width=portrait?410:620;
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
                Layout("active");
                Check(player.Height<=78&&player.Title.Text==title&&player.Previous.IsEnabled&&player.Toggle.IsEnabled&&player.Seek.IsEnabled&&
                    player.Seek.Visibility==Visibility.Visible&&player.TransportStrip.Visibility==Visibility.Visible&&player.VolumeStrip.Visibility==Visibility.Collapsed&&
                    player.SonyControl.Visibility==Visibility.Collapsed,"actual media controls only, no duplicate quick controls");
                var titleEnd=player.NowPlaying.TranslatePoint(new Point(player.NowPlaying.ActualWidth,0),player.PlayerLayout).X;
                var transportStart=player.TransportStrip.TranslatePoint(new Point(),player.PlayerLayout).X;
                Check(titleEnd+4<=transportStart&&player.Toggle.ActualHeight>=28&&player.Previous.ActualHeight>=24&&player.Next.ActualHeight>=24&&
                    player.CoverTile.ActualWidth<=36&&player.Seek.ActualHeight>=14,"title and transport do not overlap; compact real cover");
                foreach(var control in new FrameworkElement[]{player.Title,player.Artist,player.Seek,player.Toggle,player.Previous,player.Next})
                {
                    var p=control.TranslatePoint(new Point(),player);
                    Check(p.X>=-1&&p.Y>=-1&&p.X+control.ActualWidth<=player.ActualWidth+1&&p.Y+control.ActualHeight<=player.ActualHeight+1,
                        "rendered "+control.Name+" inside real player bounds");
                }
                player.Display(new Track());Layout("idle");
                Check(player.Height<=44&&player.NoSession&&player.Title.Text==Ui.Pick("Нет воспроизведения","Nothing playing")&&
                    player.TransportStrip.Visibility==Visibility.Collapsed&&player.Seek.Visibility==Visibility.Collapsed&&
                    player.VolumeStrip.Visibility==Visibility.Collapsed,"concise honest idle state");
            }
            Check(changes>=12,"actual media presence emits a height change notification");
            player.ConfigureSectionFirst(false);
            Check(player.Height==218&&player.VolumeStrip.Visibility==Visibility.Visible&&player.SonyControl.Visibility==Visibility.Visible&&
                player.Seek.Visibility==Visibility.Visible,"legacy player layout restored with existing controls");
            root.Child=null;
        }
    }
}
