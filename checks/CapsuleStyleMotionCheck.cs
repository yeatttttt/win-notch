using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Animation;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;
using Point=System.Windows.Point;

// Detached actual capsule clip geometry; no HWND, mouse or real screen.
internal static class CapsuleStyleMotionCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Style motion: "+label);checks++;Console.WriteLine("OK style motion "+label);}
    static double Difference(Geometry a,Geometry b)=>Geometry.Combine(a,b,GeometryCombineMode.Xor,null).GetArea();
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden)!.GetValue(source)!;
    static void SetProperty(object source,string name,object value)=>source.GetType().GetProperty(name,Hidden|BindingFlags.Public)!.SetValue(source,value);
    static double Gap(Capsule shell)=>Field<Spring>(shell,"styleGap").Value;
    static double Attached(Capsule shell)=>Field<Spring>(shell,"attachment").Value;
    static Matrix Placement(Capsule shell)=>Field<MatrixTransform>(shell,"placement").Matrix;
    static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    static void Arrange(Capsule shell)
    {
        var root=(FrameworkElement)shell.Content;
        double depth=Field<Spring>(shell,"height").Value;
        var size=new Size(shell.Width,Math.Max(shell.Height,depth+4));
        root.Measure(size);root.Arrange(new Rect(new Point(),size));root.UpdateLayout();
        shell.Body.Measure(new Size(952,Math.Max(376,depth+4)));shell.Body.Arrange(new Rect(0,0,952,Math.Max(376,depth+4)));shell.Body.UpdateLayout();
        Idle();root.UpdateLayout();shell.Body.UpdateLayout();
    }
    static void Settle(Capsule shell)
    {
        for(int i=0;i<3;i++){shell.UpdateShape();shell.AdvancePresentationFrame(2);Arrange(shell);}
    }
    sealed record Sample(Geometry Clip,Matrix Placement,double Gap,double Attachment,double ReadingTop,double PanelTop,bool Hit,object? Header);
    static Sample Observe(Capsule shell,Readings readings)=>new(shell.Body.Clip.Clone(),Placement(shell),Gap(shell),Attached(shell),
        readings.Margin.Top,shell.Panel.Margin.Top,shell.Panel.IsHitTestVisible,Field<FrameworkElement?>(shell,"compactHeader"));
    static bool Same(Sample a,Sample b)=>Difference(a.Clip,b.Clip)<.1&&a.Placement==b.Placement&&Math.Abs(a.Gap-b.Gap)<.001&&
        Math.Abs(a.Attachment-b.Attachment)<.001&&Math.Abs(a.ReadingTop-b.ReadingTop)<.001&&Math.Abs(a.PanelTop-b.PanelTop)<.001&&a.Hit==b.Hit&&ReferenceEquals(a.Header,b.Header);
    static bool Inside(Capsule shell,FrameworkElement element)
    {
        var r=element.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),element.RenderSize));
        return r.Width>0&&r.Height>0&&shell.Body.Clip.FillContains(new Point(r.Left+.6,r.Top+.6))&&shell.Body.Clip.FillContains(new Point(r.Right-.6,r.Bottom-.6));
    }
    static FrameworkElement[] Targets(Capsule shell,Readings readings,DockEdge edge)
    {
        if(!shell.Expanded)
        {
            bool side=edge is DockEdge.Left or DockEdge.Right;
            FrameworkElement[] targets=[Field<FrameworkElement>(readings,side?"sidePair":"pair"),Field<FrameworkElement>(readings,side?"sideClock":"time")];
            if(shell.RecordingStop.Visibility==Visibility.Visible)targets=[..targets,shell.RecordingStop];
            return targets;
        }
        var header=Field<FrameworkElement>(shell,"compactHeader");
        var buttons=Field<Button[]>(shell,"compactButtons").Where(b=>b!=null&&b.Visibility==Visibility.Visible).ToArray();
        return [..buttons,..((System.Windows.Controls.Grid)header).Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible)];
    }
    static void CheckTargets(Capsule shell,Readings readings,DockEdge edge,string label)
    {
        var actual=Targets(shell,readings,edge);
        Check(actual.Length>=2&&actual.All(e=>e.Visibility==Visibility.Visible&&e.IsHitTestVisible&&Inside(shell,e)),
            "actual current navigation/readings hit targets stay inside moving clip "+label);
    }
    static void Capture(Capsule shell,double dpi,string name)
    {
        var root=(FrameworkElement)shell.Content;var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
        bmp.Render(root);
        var bounds=shell.Body.TransformToAncestor(root).TransformBounds(shell.Body.Clip.Bounds);
        int left=Math.Max(0,(int)Math.Floor((bounds.Left-5)*dpi)),right=Math.Min(bmp.PixelWidth,(int)Math.Ceiling((bounds.Right+5)*dpi));
        int top=Math.Max(0,(int)Math.Floor((bounds.Top-5)*dpi)),bottom=Math.Min(bmp.PixelHeight,(int)Math.Ceiling((bounds.Bottom+5)*dpi));
        Check(right>left&&bottom>top,"native moving clip projects into viewport "+name);
        BitmapSource frame=new CroppedBitmap(bmp,new Int32Rect(left,top,right-left,bottom-top));
        var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
        Check(Enumerable.Range(0,pixels.Length/4).Any(i=>pixels[4*i+3]>64&&(pixels[4*i]+pixels[4*i+1]+pixels[4*i+2])>200),"native moving frame has actual readable ink "+name);
        Directory.CreateDirectory("artifacts");var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
        using var output=File.Create("artifacts/section-shell-style-motion-"+name+".png");png.Save(output);
    }
    static void CheckOldEndpoint(Capsule shell,CapsuleStyle style,DockEdge edge,string name)
    {
        // Verify the settled mask against the exact pre-fix formulas. No new
        // shape, no change to the original 12 DIP attached-side inset.
        double w=Field<Spring>(shell,"width").Value,h=Field<Spring>(shell,"height").Value,r=Field<Spring>(shell,"radius").Value,x=(952-w)/2;
        bool side=edge is DockEdge.Left or DockEdge.Right;
        Geometry expected;
        if(style==CapsuleStyle.Island||Attached(shell)<=.001)expected=new RectangleGeometry(new(x,style==CapsuleStyle.Island?8:0,w,h),r,r);
        else if(shell.Expanded&&side&&h>24)
        {
            var old=Capsule.AttachedNotch(12,h-24,w,r,1,Attached(shell)).Clone();
            old.Transform=new MatrixTransform(edge==DockEdge.Left?new Matrix(0,-1,1,0,x,h):new Matrix(0,1,-1,0,x+w,0));expected=old;
        }
        else expected=Capsule.AttachedNotch(x,w,h,r,Field<Spring>(shell,"reveal").Value,Attached(shell));
        Check(Difference(expected,shell.Body.Clip)<.1&&Math.Abs(Gap(shell)-(style==CapsuleStyle.Island?8:0))<.001,
            "settled outline matches exact previous target formula "+name);
        // Independent restatement of the pre-fix local placement. Nothing
        // moves the actual native window in this fixture.
        double gap=style==CapsuleStyle.Island?8:0,depth=h+2*gap,center=shell.Body.Width/2;
        var oldPlacement=Matrix.Identity;
        if(side&&!shell.Expanded)
        {
            oldPlacement.RotateAt(edge==DockEdge.Left?-90:90,center,0);
            oldPlacement.Translate((edge==DockEdge.Left?0:shell.Width)-center,shell.Height/2);
        }
        else if(side)
        {
            double offset=(shell.Width-w)/2-gap;oldPlacement.Translate(edge==DockEdge.Left?-offset:offset,(shell.Height-depth)/2);
        }
        else if(edge==DockEdge.Bottom)oldPlacement.Translate(0,shell.Height-depth);
        var display=Field<Display>(shell,"dockScreen");var nativeDpi=VisualTreeHelper.GetDpi(shell);
        double available=(side&&!shell.Expanded?display.WorkArea.Height:display.WorkArea.Width)/nativeDpi.DpiScaleX;
        double scale=Math.Min(1,available/(w+16));
        if(scale<1)oldPlacement.ScaleAt(scale,scale,side?(edge==DockEdge.Left?0:shell.Width):center,side?shell.Height/2:edge==DockEdge.Bottom?shell.Height:0);
        Check(oldPlacement==Placement(shell),"settled local dock placement matches exact previous formula "+name);
    }
    static void Transition(Capsule shell,Readings readings,DockEdge edge,double dpi,string key,CapsuleStyle next,bool capture)
    {
        var before=Observe(shell,readings);var selected=shell.SelectedTab;var position=shell.Position;
        shell.SetCapsuleMode(next,animate:true);Arrange(shell);
        var first=Observe(shell,readings);
        Check(Same(before,first),$"style assignment preserves actual current silhouette and offsets before first tick {key}, XOR={Difference(before.Clip,first.Clip):0.##}");
        double prior=first.Gap;bool intermediate=false;
        for(int i=1;i<=18;i++)
        {
            shell.AdvancePresentationFrame(1d/60);Arrange(shell);var frame=Observe(shell,readings);
            intermediate|=frame.Gap>.05&&frame.Gap<7.95;
            Check(frame.Gap>=-.001&&frame.Gap<=8.001&&Math.Abs(frame.Gap-prior)<2.7&&
                  Math.Abs(frame.ReadingTop-frame.Gap)<.001&&(!shell.Expanded||Math.Abs(frame.PanelTop-(edge is DockEdge.Left or DockEdge.Right?12:frame.Gap))<.001),
                "bounded frame gap and same visual lane "+key+" tick "+i);
            if(i is 1 or 5 or 12 or 18)
            {
                CheckTargets(shell,readings,edge,key+"-tick"+i);
                if(capture&&i is 5 or 12)Capture(shell,dpi,key+"-tick"+i);
            }
            prior=frame.Gap;
        }
        shell.AdvancePresentationFrame(2);Arrange(shell);
        Check(intermediate&&shell.SelectedTab==selected&&shell.Position==position&&ReferenceEquals(first.Header,Observe(shell,readings).Header)&&first.Hit==shell.Panel.IsHitTestVisible,
            "smooth real transition reaches target without workspace, docking or input-route change "+key);
        CheckOldEndpoint(shell,next,edge,key);CheckTargets(shell,readings,edge,key+"-settled");
        if(capture)Capture(shell,dpi,key+"-settled");
    }
    internal static void Run()
    {
        checks=0;var folder=Directory.CreateTempSubdirectory("WinNotch-style-motion-fixture-");
        var app=System.Windows.Application.Current;var oldShutdown=app?.ShutdownMode;if(app!=null)app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        bool oldLanguage=Ui.English;
        try
        {
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right,DockEdge.Bottom})foreach(double dpi in new[]{1d,1.25,1.5})foreach(bool expanded in new[]{false,true})
            {
                if(edge==DockEdge.Bottom&&dpi!=1.5)continue;
                bool en=dpi==1||edge==DockEdge.Right&&dpi==1.25;
                string key=$"{(en?"en":"ru")}-{edge.ToString().ToLowerInvariant()}-{(expanded?"expanded":"collapsed")}-{dpi*100:0}";
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    var root=(FrameworkElement)shell.Content;VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                    var native=VisualTreeHelper.GetDpi(shell);int physicalWidth=edge is DockEdge.Left or DockEdge.Right?510:1440;
                    typeof(Capsule).GetField("dockScreen",Hidden)!.SetValue(shell,new Display("Synthetic",new System.Drawing.Rectangle(0,0,
                        (int)Math.Round(physicalWidth/dpi*native.DpiScaleX),(int)Math.Round(1800/dpi*native.DpiScaleY)),true));
                    var prefs=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,Strip:StripWidgets.Codex|StripWidgets.Clock,
                        StartupSection:Capsule.CompactTab.Codex,CollapsedQuotaReset:true);
                    SetProperty(shell.Feeds,"CodexInstalled",true);
                    SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{new(84,300,DateTimeOffset.UtcNow.AddHours(4)),new(69,10080,DateTimeOffset.UtcNow.AddDays(6))});
                    var readings=new Readings(shell.Feeds){Height=32,VerticalAlignment=VerticalAlignment.Top};
                    typeof(Capsule).GetField("readings",Hidden)!.SetValue(shell,readings);shell.Body.Children.Insert(0,readings);
                    shell.SetDock(new DockPosition("Synthetic",edge,true));shell.Configure(prefs);readings.Update();shell.SetCapsuleMode(CapsuleStyle.Notch,animate:false);
                    if(expanded)shell.Toggle();
                    else if(dpi==1.5)shell.ShowRecording(true,false); // synthetic Stop target only, no capture/session
                    Settle(shell);
                    var notch=Observe(shell,readings);CheckOldEndpoint(shell,CapsuleStyle.Notch,edge,key+"-notch");CheckTargets(shell,readings,edge,key+"-notch");
                    Capture(shell,dpi,key+"-notch-start");
                    Transition(shell,readings,edge,dpi,key+"-to-island",CapsuleStyle.Island,capture:true);
                    var island=Observe(shell,readings);

                    shell.SetCapsuleMode(CapsuleStyle.Notch,animate:true);for(int i=0;i<5;i++){shell.AdvancePresentationFrame(1d/60);Arrange(shell);}
                    var partial=Observe(shell,readings);shell.SetCapsuleMode(CapsuleStyle.Island,animate:true);Arrange(shell);
                    Check(partial.Gap>0&&partial.Gap<8&&Same(partial,Observe(shell,readings)),"mid-flight reversal is continuous without restarting geometry "+key);
                    CheckTargets(shell,readings,edge,key+"-reversal");Capture(shell,dpi,key+"-reversal");
                    shell.AdvancePresentationFrame(2);Arrange(shell);Check(Same(island,Observe(shell,readings)),"reversal converges to exact prior Island endpoint "+key);

                    Transition(shell,readings,edge,dpi,key+"-to-notch",CapsuleStyle.Notch,capture:false);
                    Check(Same(notch,Observe(shell,readings)),"round trip restores exact original Notch silhouette, visual offsets and mounted controls "+key);
                    shell.SetCapsuleMode(CapsuleStyle.Island,animate:false);
                    Check(Math.Abs(Gap(shell)-8)<.001&&Attached(shell)==0,"reduced motion applies terminal gap and no shoulder immediately "+key);
                    Check(!shell.AdvancePresentationFrame(2),"reduced-motion first frame settles without residual spring or second loop "+key);Arrange(shell);
                    Check(Same(island,Observe(shell,readings)),"reduced motion reaches same exact Island outline and route "+key);
                    shell.SetCapsuleMode(CapsuleStyle.Notch,animate:false);shell.AdvancePresentationFrame(2);Arrange(shell);
                    Check(Same(notch,Observe(shell,readings)),"reduced motion also restores original Notch "+key);
                    Check(PresentationSource.FromVisual(shell)==null&&!shell.IsVisible&&!shell.OutsideHookActive&&!shell.DockAnimating&&!Field<bool>(shell,"animating"),"no HWND, external input hook or new animation loop "+key);
                }
                finally{shell.Close();}
            }
        }
        finally{Ui.Apply(new ResourceDictionary(),oldLanguage);if(app!=null&&oldShutdown.HasValue)app.ShutdownMode=oldShutdown.Value;foreach(var file in folder.GetFiles())file.Delete();folder.Delete();}
        Console.WriteLine($"OK {checks} style motion checks (actual detached WPF; no physical screen or pointer)");
    }
}
