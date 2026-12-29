using WinNotch.Audio;

namespace WinNotch.Widgets;

internal sealed class Meter : FrameworkElement
{
    static readonly DependencyProperty AccentBrushProperty=DependencyProperty.Register(nameof(AccentBrush),typeof(Brush),typeof(Meter),
        new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
    Brush AccentBrush => (Brush)GetValue(AccentBrushProperty);
    readonly float[] bars = new float[5];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };

    internal Meter()
    {
        SetResourceReference(AccentBrushProperty,"Accent");
        Width = 24;
        Height = 22;
    }

    internal Meter(AudioService audio) : this()
    {
        timer.Tick += (_,_) =>
        {
            Span<float> levels = stackalloc float[5];
            if (audio.Receiving)
                for (int i = 0; i < levels.Length; i++) levels[i] = audio.Band(i);
            else levels.Clear();
            UpdateBands(levels);
        };
    }

    internal void UpdateBands(ReadOnlySpan<float> levels)
    {
        bool redraw = false;
        for (int i = 0; i < bars.Length; i++)
        {
            float delta = levels[i] - bars[i];
            if (Math.Abs(delta) < .003f) continue;
            bars[i] += delta * (delta > 0 ? .7f : .28f);
            redraw = true;
        }
        if (redraw) InvalidateVisual();
    }

    internal void SetHomeLayout(bool home)
    {
        Width = home ? 92 : 24;
        Height = home ? 40 : 22;
        Margin = home ? new(28,0,0,0) : new(0);
    }

    internal void Run(bool on)
    {
        timer.IsEnabled = on;
        Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Width == 92)
        {
            // Mirror the five measured bands, interpolating between adjacent envelopes.
            for (int i = -5; i <= 5; i++)
            {
                double position = Math.Abs(i) * .8;
                int band = (int)position;
                double level = bars[band] + (bars[Math.Min(4, band + 1)] - bars[band]) * (position - band);
                double height = 4 + level * 36;
                dc.DrawRoundedRectangle(Math.Abs(i) <= 2 ? AccentBrush : Brushes.DimGray, null,
                    new(44 + i * 8.6, 20 - height / 2, 3.4, height), 1.7, 1.7);
            }
            return;
        }
        for (int i=0;i<5;i++)
        {
            double h = 3 + bars[i]*18;
            dc.DrawRoundedRectangle(AccentBrush, null, new(i*5,11-h/2,3,h),1.5,1.5);
        }
    }
}
