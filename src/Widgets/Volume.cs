using WinNotch.Audio;

namespace WinNotch.Widgets;

public partial class Player
{
    bool adjusting;

    internal void BindAudio(AudioService audio)
    {
        Drag(Volume, v => Percent.Text = $"{v:P0}", v => { audio.SetLevel((float)v);return Task.CompletedTask; }, active => adjusting = active);
        Mute.Click += (_,_) => audio.ToggleMute();
    }

    internal void ShowVolume(VolumeState state)
    {
        Volume.IsEnabled = Mute.IsEnabled = state.Available;
        Mute.Content = state.Muted || state.Level == 0 ? "\uE74F" : "\uE767";
        if (adjusting) return;
        Volume.Value = state.Level;
        Percent.Text = state.Available ? $"{state.Level:P0}" : "—";
    }
}
