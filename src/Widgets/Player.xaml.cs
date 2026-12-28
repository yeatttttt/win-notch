using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class Player : UserControl
{
    public Player() => InitializeComponent();
    internal void BindSony(Headphones.SonyHeadphoneProvider provider, Action open)
    {
        if (SonyControl.Content != null) return;
        var quick = new SonyQuick(provider, open);
        SonyControl.Content = quick;
        void Space()
        {
            var s=provider.State;
            Height=254+(s.Ready&&s.Connected&&s.Noise!=null?(s.Noise.Mode==Headphones.NoiseMode.Ambient?76:50)+(s.Error=="confirm"||s.Noise.Mode==null?20:0):0);
        }
        provider.Changed += Space;
        Space();
    }
    internal void ShowSonyCodec(string? codec)
    {
        SonyCodec.Text = codec ?? "";
        SonyCodec.Visibility = codec != null ? Visibility.Visible : Visibility.Collapsed;
    }
}
