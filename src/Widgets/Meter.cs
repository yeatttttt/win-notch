using WinNotch.Audio;

namespace WinNotch.Widgets;

internal sealed class Meter : FrameworkElement
{
    static readonly DependencyProperty AccentBrushProperty=DependencyProperty.Register(nameof(AccentBrush),typeof(Brush),typeof(Meter),
        new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
    Brush AccentBrush => (Brush)GetValue(AccentBrushProperty);
    readonly float[] bars = new float[5];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };

    internal Meter(AudioService audio)
    {
        SetResourceReference(AccentBrushProperty,"Accent");
        Width = 24;
        Height = 22;
        timer.Tick += (_,_) =>
        {
            bool redraw = false, receiving = audio.Receiving;
            for (int i=0;i<5;i++)
            {
                float target = receiving ? audio.Band(i) : 0;
                float delta = target - bars[i];
                if (Math.Abs(delta) < .003f) continue;
                bars[i] += delta * (delta > 0 ? .7f : .28f);
                redraw = true;
            }
            if (redraw) InvalidateVisual();
        };
    }

    internal void Run(bool on)
    {
        timer.IsEnabled = on;
        Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnRender(DrawingContext dc)
    {
        for (int i=0;i<5;i++)
        {
            double h = 3 + bars[i]*18;
            dc.DrawRoundedRectangle(AccentBrush, null, new(i*5,11-h/2,3,h),1.5,1.5);
        }
    }
}
