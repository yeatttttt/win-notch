using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class PetView : FrameworkElement
{
    readonly PetLibrary pets;
    readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    // Frame durations in milliseconds for the two Codex idle sheet layouts.
    static readonly int[] StandardIdle = [1680,660,660,840,840,1920];
    static readonly int[] ExtendedIdle = [2010,990,1260,2340];
    ImageSource[]? reaction;
    int index, repeats;
    static readonly DrawingImage[] pixel = [Draw(0),Draw(1),Draw(2),Draw(3)];
    static readonly DrawingImage[] blue = [Monitor(0),Monitor(1),Monitor(2),Monitor(3)];
    ImageSource[] Frames => reaction ?? (Width <= 30 ? pets.Current.Compact : null) ?? (pets.Current.Frames.Length > 0 ? pets.Current.Frames :
        pets.Current.Name == "Blue · WinNotch" ? blue : pixel);

    internal PetView(PetLibrary source, double size)
    {
        pets = source;
        Width = Height = size;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        timer.Tick += (_,_) =>
        {
            timer.Stop();
            if (!IsVisible) return;
            if (!SystemParameters.ClientAreaAnimation) { Reset(); return; }
            if (++index >= Frames.Length)
            {
                index = 0;
                if (reaction != null && --repeats <= 0) reaction = null;
            }
            InvalidateVisual();
            Schedule();
        };
        // Track the actual visual consumer, not a feature flag or the existence
        // of a PetView object in a hidden/detached template.
        Loaded += (_,_) => pets.SetViewVisible(this,IsVisible);
        Unloaded += (_,_) => pets.SetViewVisible(this,false);
        IsVisibleChanged += (_,_) =>
        {
            pets.SetViewVisible(this,IsLoaded&&IsVisible);
            pets.Changed -= Reset;
            if (IsVisible) { pets.Changed += Reset; Reset(); }
            else { timer.Stop(); reaction = null; }
        };
    }

    void Reset()
    {
        timer.Stop();
        reaction = null;
        index = 0;
        if (Width > 48) Greet();
        InvalidateVisual();
        Schedule();
    }

    internal void Greet() => Play(pets.Current.Wave);
    internal void Jump() => Play(pets.Current.Jump);

    void Play(ImageSource[]? frames)
    {
        if (!IsVisible || !SystemParameters.ClientAreaAnimation || frames is not { Length: > 0 }) return;
        timer.Stop();
        reaction = frames;
        repeats = 3;
        index = 0;
        InvalidateVisual();
        Schedule();
    }

    void Schedule()
    {
        if (!SystemParameters.ClientAreaAnimation || Frames.Length == 1) return;
        var pet = pets.Current;
        bool last = index == Frames.Length - 1;
        int ms = reaction != null
            ? reaction == pet.Jump && pet.Extended ? last ? 315 : 175 : last ? 280 : 140
            : pet.Frames.Length > 0 ? (pet.Extended ? ExtendedIdle : StandardIdle)[index]
            : index == 0 ? Random.Shared.Next(2800,6400) : 150;
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.Start();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var frames = Frames;
        var image = frames[index % frames.Length];
        double scale = Math.Min(ActualWidth/image.Width,ActualHeight/image.Height);
        double w = image.Width * scale, h = image.Height * scale;
        dc.DrawImage(image,new Rect((ActualWidth-w)/2,(ActualHeight-h)/2,w,h));
    }

    static DrawingImage Monitor(int pose)
    {
        var art = new DrawingGroup();
        using (var d = art.Open())
        {
            var shell = Oled.BrushFrom("#D6E2FE");
            var steel = Oled.BrushFrom("#8394CD");
            var dark = Oled.BrushFrom("#263563");
            var screen = Oled.BrushFrom("#1950DB");
            var glint = Oled.BrushFrom("#81EAFF");
            void Box(Brush b,double x,double y,double w,double h,double r = 0) =>
                d.DrawRoundedRectangle(b,null,new Rect(x,y,w,h),r,r);
            Box(Brushes.Transparent,0,0,24,24);
            Box(steel,5,18,5,5,1.5);
            Box(steel,14,18,5,5,1.5);
            Box(shell,4,21,6,2,1);
            Box(shell,14,21,6,2,1);
            d.PushTransform(new TranslateTransform(0,pose == 2 ? 1 : 0));
            Box(steel,1,2,22,18,4);
            Box(shell,1,1,22,18,4);
            Box(dark,2.5,2.5,19,14,3);
            Box(screen,3.5,3.5,17,12,2);
            Box(glint,5,5,4,0.6,0.3);
            foreach (int x in new[] { 7,15 })
                Box(Brushes.White,x,pose == 2 ? 10 : 7,2,pose == 2 ? 1 : 4,0.8);
            Box(glint,10,12,4,1,0.5);
            Box(steel,5,17,5,1,0.5);
            Box(pose == 0 ? Brushes.MediumSpringGreen : Brushes.Gold,17,17,2,1,0.5);
            d.Pop();
        }
        var result = new DrawingImage(art);
        result.Freeze();
        return result;
    }

    // Original sleeping kitten. All poses are frozen once, outside the frame callback.
    static DrawingImage Draw(int pose)
    {
        var art = new DrawingGroup();
        var fur = Oled.BrushFrom("#BAA2FF");
        var shadow = Oled.BrushFrom("#7960BD");
        var ink = Oled.BrushFrom("#211936");
        var pink = Oled.BrushFrom("#FF9FB8");
        var cream = Oled.BrushFrom("#FFF1DB");
        using (var d = art.Open())
        {
            void Block(Brush b,double x,double y,double w,double h) => d.DrawRectangle(b,null,new Rect(x,y,w,h));
            Block(Brushes.Transparent,0,0,24,24);
            Block(shadow,6,12,12,10);
            Block(shadow,16,19,6,2);
            int tail = pose == 2 ? 11 : pose == 1 ? 12 : 14;
            Block(shadow,21,tail,2,6 + 14-tail);
            Block(cream,21,tail,2,2);
            Block(fur,7,13,9,8);
            Block(cream,9,16,5,5);
            Block(cream,5,20,5,2);
            Block(cream,13,20,5,2);
            d.PushTransform(new TranslateTransform(0,pose == 2 ? 1 : 0));
            foreach (int x in new[] { 3,14 })
            {
                Block(fur,x,3,5,5);
                Block(fur,x+1,2,3,1);
                Block(pink,x+1,4,3,3);
            }
            Block(fur,2,7,18,6);
            Block(fur,3,6,16,8);
            Block(fur,5,5,12,10);
            Block(cream,8,12,6,3);
            Block(ink,10,12,2,1);
            foreach (int x in new[] { 6,14 })
            {
                if (pose == 2) Block(ink,x-1,11,4,1);
                else
                {
                    Block(ink,x,8,2,4);
                    Block(Brushes.White,x,8,1,1);
                }
            }
            Block(pink,4,12,3,1);
            Block(pink,15,12,3,1);
            d.Pop();
        }
        var result = new DrawingImage(art);
        result.Freeze();
        return result;
    }
}
