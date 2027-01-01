using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle=System.Drawing.Rectangle;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Brushes=System.Windows.Media.Brushes;
using WinNotch;
using WinNotch.Widgets;
using WinNotch.Windowing;

internal static class ParallelMonitorLayoutCheck
{
    static int checks;
    static void Check(bool value,string label){if(!value)throw new InvalidOperationException("Parallel Displays: "+label);checks++;Console.WriteLine("OK Parallel Displays "+label);}
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T hit)yield return hit;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }
    static bool Within(FrameworkElement item,FrameworkElement root)
    {
        if(item.ActualHeight<=0||item.ActualWidth<=0)return false;
        var r=item.TransformToAncestor(root).TransformBounds(new Rect(new Point(),item.RenderSize));
        return r.Left>=-1&&r.Top>=-1&&r.Right<=root.ActualWidth+1&&r.Bottom<=root.ActualHeight+1;
    }
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);
    }
    static void Until(Func<bool> done,string reason,int ms=10000)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(!done()&&clock.ElapsedMilliseconds<ms){Pump();Thread.Sleep(1);}
        if(!done())throw new TimeoutException(reason);
    }
    static void Wait(Task task){Until(()=>task.IsCompleted,"fixture task timeout");task.GetAwaiter().GetResult();}
    static void Snap(FrameworkElement view,string name,double dpi)
    {
        Directory.CreateDirectory("artifacts");
        var frame=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*dpi),(int)Math.Ceiling(view.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        frame.Render(view);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(frame));
        using var output=File.Create(Path.Combine("artifacts","parallel-displays-"+name+".png"));enc.Save(output);
    }
    static void Click(Button b)
    {
        if(!b.IsEnabled||!Shown(b))throw new InvalidOperationException("Disabled fixture action "+AutomationProperties.GetName(b));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    static MonitorTile Tile(int index,Rectangle bounds,MonitorRotation rotation,bool primary,double? inches=null)=>
        new(new(1,(uint)index,1,(uint)index,"synthetic-monitor-"+index),"Synthetic display "+index,bounds,rotation,primary,"fixed-signal-"+index,inches);
    static MonitorTopology Original()=>new([Tile(1,new(0,0,2560,1440),MonitorRotation.Landscape,true),Tile(2,new(-1080,-240,1080,1920),MonitorRotation.Portrait,false,24.5)]);
    sealed class Adapter:IMonitorLayoutAdapter
    {
        readonly object gate=new();
        readonly MonitorTopology initial; MonitorTopology current;
        internal Adapter(MonitorTopology initial){this.initial=initial;current=initial;}
        internal int Reads,Validates,Writes,Persists;
        internal bool FailRead,FailRestore;
        internal ManualResetEventSlim? BlockRead;
        internal MonitorTopology Current {get{lock(gate)return current;}set{lock(gate)current=value;}}
        public MonitorTopology Read()
        {
            Interlocked.Increment(ref Reads);var snapshot=Current;
            var block=BlockRead;if(block!=null){BlockRead=null;block.Wait(TimeSpan.FromSeconds(5));}
            if(FailRead)throw new IOException("Synthetic read failure");
            return snapshot;
        }
        public void Validate(MonitorTopology expected,MonitorTopology desired)
        {
            Interlocked.Increment(ref Validates);
            if(!expected.SameLayout(Current))throw new MonitorTopologyChangedException("Synthetic topology changed");
        }
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)
        {
            Interlocked.Increment(ref Writes);if(persist)Interlocked.Increment(ref Persists);
            if(FailRestore&&!persist&&initial.SameLayout(desired))throw new IOException("Synthetic rollback unavailable");
            lock(gate){if(!expected.SameLayout(current))throw new MonitorTopologyChangedException("Synthetic topology changed");current=desired;}
        }
    }
    sealed class TimeoutClock
    {
        readonly object gate=new();
        TaskCompletionSource<bool>? next;
        internal Task Wait(TimeSpan _,CancellationToken token)
        {
            TaskCompletionSource<bool> source=new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock(gate)next=source;
            return source.Task.WaitAsync(token);
        }
        internal void Expire(){TaskCompletionSource<bool>? value;lock(gate)value=next;if(value==null)throw new InvalidOperationException("No synthetic timeout");value.TrySetResult(true);}
    }

    static Border Host(bool english)
    {
        var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);return root;
    }

    static void Layout(Border root,ParallelMonitorLayout page,double width,double dpi,string? snap=null)
    {
        var h=page.HeightAt(width);if(!double.IsFinite(h)||h<=0)throw new InvalidOperationException("Invalid monitor page desired height.");
        root.InvalidateMeasure();root.Measure(new Size(width+20,h+20));root.Arrange(new Rect(0,0,width+20,h+20));root.UpdateLayout();Pump();root.UpdateLayout();
        if(snap!=null){ var viewer=Find<ScrollViewer>(root).First(Shown); Check(viewer.ScrollableHeight<=.5,snap+" no redundant scroll "+viewer.ExtentHeight+"/"+viewer.ViewportHeight); Snap(root,snap,dpi); }
    }
    static MonitorTile Selected(ParallelMonitorLayout page)=>page.Draft!.Tiles.Single(t=>t.Id==page.SelectedId);
    static void Settled(ParallelMonitorLayout page)=>Until(()=>!page.IsBusy&&page.Draft!=null,"actual topology reload did not settle");

    static void NamedProfileRoutes()
    {
        foreach(bool english in new[]{false,true})foreach(bool narrow in new[]{false,true})
        {
            string label=(english?"en":"ru")+"-"+(narrow?"portrait":"wide");
            double width=narrow?302:572,dpi=narrow?1.5:1;
            var original=Original();var second=original.Tiles[1];
            var horizontal=new MonitorTopology([original.Tiles[0],second with{Bounds=new Rectangle(2560,0,1920,1080),Rotation=MonitorRotation.Landscape}]);
            var temp=Directory.CreateTempSubdirectory("WinNotch-profiles-ui-");
            var file=Path.Combine(temp.FullName,"profiles.json");var store=new MonitorProfileStore(file);
            var adapter=new Adapter(original);var clock=new TimeoutClock();var controller=new MonitorLayoutController(adapter,TimeSpan.FromSeconds(15),clock.Wait);
            var root=Host(english);
            using var page=new ParallelMonitorLayout(controller,store);root.Child=page;
            void Idle()=>Until(()=>!page.IsBusy,"named profile operation did not settle");
            void Preview(){Click(page.PreviewProfileButton!);Idle();}
            try
            {
                Wait(page.InitializeAsync());Settled(page);Layout(root,page,width,dpi);
                Check(!File.Exists(file)&&adapter.Writes==0,label+" opening monitor layout never activates or creates profiles");
                Click(page.ProfilesButton!);Idle();Layout(root,page,width,dpi);
                Check(!File.Exists(file)&&page.ProfileChoices.Items.Count==0,label+" opening actual profile drawer reads metadata only");
                page.ProfileName.Text=english?"Work":"Работа";
                Click(page.SaveProfileButton!);Idle();var saved=store.Read();
                var profile=saved.Profiles.Single();Check(profile.Placements.Count==2&&adapter.Writes==0&&page.ProfileChoices.Items.Count==1,label+" explicit Save current reads fresh stable geometry without display write");
                page.ProfileName.Text=profile.Name.ToUpperInvariant();Click(page.SaveProfileButton!);Idle();
                Check(store.Read().Revision==saved.Revision&&adapter.Writes==0,label+" duplicate name leaves metadata unchanged");
                page.ProfileName.Clear();
                adapter.Current=horizontal;Wait(page.RefreshAsync());Settled(page);Layout(root,page,width,dpi);
                Check(adapter.Writes==0&&!page.Draft!.Dirty,label+" profile selection/reload never applies saved geometry");
                Preview();Layout(root,page,width,dpi,label+"-named-profile-preview-"+(int)(dpi*100));
                Check(page.NamedPreviewActive&&page.Draft!.Dirty&&page.Draft.Preview.SameLayout(original)&&page.ProfileDiff.Children.Count==1&&page.ApplyButton.IsEnabled&&adapter.Writes==0,
                    label+" actual profile Preview stages exact geometry with current/desired diff and zero writes");
                Preview();Check(page.NamedPreviewActive&&page.Draft!.Preview.SameLayout(original)&&adapter.Writes==0,label+" repeated profile preview remains pure");
                page.SelectDisplay(second.Id);Check(page.RotateNext()&&!page.NamedPreviewActive&&store.Read().Revision==saved.Revision,label+" manual edit becomes custom preview without altering saved profile");
                Check(!page.PreviewProfileButton!.IsEnabled&&!page.SaveProfileButton!.IsEnabled,label+" dirty custom preview blocks saving or replacing it");
                Click(page.ResetButton);Preview();Click(page.ApplyButton);
                Until(()=>page.PendingVisible&&!page.IsBusy&&page.KeepButton.IsEnabled,"named temporary apply did not verify");
                Check(adapter.Writes==1&&adapter.Persists==0&&adapter.Current.SameLayout(original)&&!page.ProfilesButton!.IsEnabled&&!page.SaveProfileButton!.IsEnabled,
                    label+" separate explicit Apply writes exactly one temporary full layout; profile actions locked");
                clock.Expire();Until(()=>controller.LastResult.Status==MonitorApplyStatus.TimedOutReverted&&page.DisplayedResult?.Status==MonitorApplyStatus.TimedOutReverted&&!page.PendingVisible&&!page.IsBusy&&page.Draft?.Original.SameLayout(horizontal)==true,"named timeout did not restore");
                Check(adapter.Current.SameLayout(horizontal)&&adapter.Persists==0&&adapter.Writes==2,label+" profile timeout restores exact prior layout without persistence");
                Preview();Click(page.ApplyButton);Until(()=>page.PendingVisible&&!page.IsBusy&&page.KeepButton.IsEnabled,"named second Apply not verified");
                Click(page.KeepButton);Until(()=>controller.LastResult.Status==MonitorApplyStatus.Confirmed&&page.DisplayedResult?.Status==MonitorApplyStatus.Confirmed&&!page.PendingVisible&&!page.IsBusy&&page.Draft?.Original.SameLayout(original)==true,"named Keep did not settle");
                Check(adapter.Writes==4&&adapter.Persists==1&&adapter.Current.SameLayout(original),label+" profile Keep persists only verified displayed transaction");
                Preview();Check(!page.NamedPreviewActive&&!page.Draft!.Dirty&&!page.ApplyButton.IsEnabled&&adapter.Writes==4,label+" already matching profile is an honest no-op");

                var newTarget=new MonitorTopology([horizontal.Tiles[0],horizontal.Tiles[1] with{Id=new MonitorId(1,2,1,7,"synthetic-replacement")}]);
                adapter.Current=newTarget;Wait(page.RefreshAsync());Settled(page);Preview();
                Check(!page.NamedPreviewActive&&!page.ApplyButton.IsEnabled&&adapter.Writes==4&&page.ProfileStatus.Text.Contains(Ui.Pick("мониторов","displays"),StringComparison.OrdinalIgnoreCase),
                    label+" replacement/hotplug is rejected without remapping by name");
                adapter.Current=horizontal;Wait(page.RefreshAsync());Settled(page);Preview();Check(page.NamedPreviewActive,label+" valid fresh topology can preview again");
                adapter.Current=newTarget;Click(page.ApplyButton);
                Until(()=>controller.LastResult.Status==MonitorApplyStatus.Stale&&page.DisplayedResult?.Status==MonitorApplyStatus.Stale&&!page.IsBusy&&page.Draft?.Original.SameLayout(newTarget)==true,"stale profile apply did not settle");
                Check(adapter.Writes==4&&!page.NamedPreviewActive&&!page.ApplyButton.IsEnabled,label+" fresh native stale check prevents a post-preview hotplug write");

                adapter.Current=horizontal;Wait(page.RefreshAsync());Settled(page);Preview();Check(page.NamedPreviewActive,label+" explicit fresh proof requalifies old terminal stale outcome");
                store.Remove(store.Read(),profile.Id);Click(page.ApplyButton);Idle();
                Check(adapter.Writes==4&&!page.NamedPreviewActive&&!page.ApplyButton.IsEnabled,label+" profile deletion/revision conflict invalidates staged Apply");
                Click(page.ReloadProfileButton!);Idle();Check(page.ProfileChoices.Items.Count==0,label+" explicit reload observes removed profile");
                page.ProfileName.Text=english?"Desk":"Стол";Click(page.SaveProfileButton!);Idle();
                int writes=adapter.Writes;
                Click(page.DeleteProfileButton!);Idle();Check(store.Read().Profiles.Count==1,label+" first Delete requests confirmation only");
                Click(page.DeleteProfileButton!);Idle();Check(store.Read().Profiles.Count==0&&adapter.Writes==writes,label+" confirmed Delete changes only profile metadata");
                page.ProfileName.Text=english?"Desk":"Стол";Click(page.SaveProfileButton!);Idle();
                page.Dispose();
                var secondRoot=Host(english);using var reopened=new ParallelMonitorLayout(controller,store);secondRoot.Child=reopened;
                Wait(reopened.InitializeAsync());Settled(reopened);Layout(secondRoot,reopened,width,dpi);Click(reopened.ProfilesButton!);
                Until(()=>!reopened.IsBusy,"reopened profile metadata read failed");
                Check(reopened.ProfileChoices.Items.Count==1&&!reopened.NamedPreviewActive&&reopened.Draft!.Original.SameLayout(adapter.Current)&&adapter.Writes==writes,
                    label+" reopening recovers persistent names and authoritative current geometry, never applies");
            }
            finally
            {
                if(controller.LastResult.Pending&&controller.LastResult.Token is Guid token)Wait(controller.RevertAsync(token));
                page.Dispose();temp.Delete(true);
            }
        }
    }

    static void NamedProfileExternalAndDetached()
    {
        var original=Original();var second=original.Tiles[1];
        var horizontal=new MonitorTopology([original.Tiles[0],second with{Bounds=new Rectangle(2560,0,1920,1080),Rotation=MonitorRotation.Landscape}]);
        var profile=MonitorLayoutProfile.Capture(Guid.NewGuid(),"Fixture",new(original),new(MonitorApplyStatus.Unchanged),false).Profile!;
        var temp=Directory.CreateTempSubdirectory("WinNotch-profiles-disconnect-");
        var store=new MonitorProfileStore(Path.Combine(temp.FullName,"profiles.json"));store.Add(store.Read(),profile);
        var adapter=new Adapter(horizontal);var clock=new TimeoutClock();var controller=new MonitorLayoutController(adapter,TimeSpan.FromSeconds(15),clock.Wait);
        var root=Host(true);using var page=new ParallelMonitorLayout(controller,store);root.Child=page;
        try
        {
            Wait(page.InitializeAsync());Settled(page);Layout(root,page,572,1);Click(page.ProfilesButton!);
            Until(()=>!page.IsBusy,"profile list failed");Click(page.PreviewProfileButton!);Until(()=>!page.IsBusy,"profile preview failed");
            Click(page.ApplyButton);Until(()=>page.PendingVisible&&!page.IsBusy&&page.KeepButton.IsEnabled,"profile temp apply failed");
            var disconnected=new MonitorTopology([horizontal.Tiles[0]]);adapter.Current=disconnected;
            clock.Expire();
            Until(()=>controller.LastResult.Status==MonitorApplyStatus.ExternalChange&&page.DisplayedResult?.Status==MonitorApplyStatus.ExternalChange&&!page.IsBusy&&page.Draft!=null,"disconnect outcome not shown");
            Check(adapter.Writes==1&&adapter.Persists==0&&adapter.Current.SameLayout(disconnected)&&!page.ProfilesButton!.IsEnabled,
                "disconnection during temporary profile prevents blind rollback and keeps outcome notice");
            Layout(root,page,302,1.5,"en-portrait-profile-external-change-150");
            var close=Find<Button>(root).Single(b=>Shown(b)&&AutomationProperties.GetName(b)==Ui.Pick("Закрыть","Close"));
            Click(close);Click(page.PreviewProfileButton!);Until(()=>!page.IsBusy,"disconnected preview failed");
            Check(!page.NamedPreviewActive&&!page.ApplyButton.IsEnabled&&adapter.Writes==1,
                "acknowledged external change cannot remap a missing monitor");
            adapter.Current=horizontal;Wait(page.RefreshAsync());Settled(page);
            using var block=new ManualResetEventSlim(false);adapter.BlockRead=block;int reads=adapter.Reads;
            var held=page.PreviewProfileAsync();Until(()=>adapter.Reads>reads,"delayed profile read did not start");
            page.Dispose();block.Set();Wait(held);
            Check(!page.NamedPreviewActive&&adapter.Writes==1,"disposed profile route rejects late discovery and never executes saved layout");
        }
        finally
        {
            if(controller.LastResult.Pending&&controller.LastResult.Token is Guid token)Wait(controller.RevertAsync(token));
            page.Dispose();temp.Delete(true);
        }
    }

    internal static void RunNamedProfiles()
    {
        checks=0;var prior=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{NamedProfileRoutes();NamedProfileExternalAndDetached();}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
        Console.WriteLine("Named monitor profiles passed: "+checks+" (synthetic only)");
    }

    internal static void Run()
    {
        checks=0;var saved=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool en in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                string prefix=(en?"en":"ru")+"-"+(narrow?"portrait":"wide"),suffix="-"+((int)Math.Round(dpi*100));
                double width=narrow?302:572;
                var original=Original();var adapter=new Adapter(original);var clock=new TimeoutClock();
                var controller=new MonitorLayoutController(adapter,TimeSpan.FromSeconds(15),clock.Wait);
                var root=Host(en);using var page=new ParallelMonitorLayout(controller);root.Child=page;
                Wait(page.InitializeAsync());Settled(page);
                void Frame(string? state=null)=>Layout(root,page,width,dpi,state==null?null:prefix+"-"+state+suffix);
                void VerifyBezel(MonitorBezel edge)
                {
                    var tile=Selected(page);var visual=page.TileViews[tile.Id];
                    var bezel=Find<Border>(visual).Single(b=>b.Tag is MonitorBezel);
                    Check(tile.Bezel==edge&&(MonitorBezel)bezel.Tag==edge,prefix+" physical bezel "+edge);
                    Check(edge switch{MonitorBezel.Top=>bezel.VerticalAlignment==VerticalAlignment.Top,MonitorBezel.Bottom=>bezel.VerticalAlignment==VerticalAlignment.Bottom,
                        MonitorBezel.Left=>bezel.HorizontalAlignment==System.Windows.HorizontalAlignment.Left,_=>bezel.HorizontalAlignment==System.Windows.HorizontalAlignment.Right},prefix+" actual bezel painted on physical edge "+edge);
                }
                Frame();
                Check(new System.Windows.Controls.Control[]{page.ApplyButton,page.ResetButton,page.RotationPicker,page.DisplayPicker}.All(control=>ReferenceEquals(control.FocusVisualStyle,root.FindResource("SectionNavFocus"))&&!control.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsKeyboardFocusedProperty||t.Property==UIElement.IsKeyboardFocusWithinProperty)),"actual display actions and selectors use one keyboard-only neutral focus cue");
                void VerifyRotationCaption(int degrees,string ru,string eng)
                {
                    var picker=page.RotationPicker;
                    string caption=$"{degrees}° · {(en?eng:ru)}";
                    var item=(ComboBoxItem)picker.SelectedItem;
                    var full=item.ToolTip as string;
                    Check((string)item.Content==caption&&full!=null&&full.Contains($"{degrees}°")&&
                        (degrees<180||full.Contains(en?"flipped":"перевёрнутая"))&&
                        AutomationProperties.GetName(item)==full&&Equals(picker.ToolTip,full)&&
                        AutomationProperties.GetName(picker).Contains(full),
                        prefix+" exact degree-first label and full accessible orientation "+degrees);
                    var text=Find<TextBlock>(picker).First(x=>x.Text==caption);
                    var measure=new FormattedText(caption,System.Globalization.CultureInfo.GetCultureInfo(en?"en-US":"ru-RU"),
                        System.Windows.FlowDirection.LeftToRight,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),
                        text.FontSize,Brushes.White,dpi);
                    Check(measure.WidthIncludingTrailingWhitespace<=Math.Min(text.ActualWidth,picker.ActualWidth-35)+1,
                        prefix+" selected orientation text fits native viewport "+degrees);
                }
                Check(original.Editable&&page.Draft!.Editable&&!page.Draft.Dirty&&adapter.Writes==0&&adapter.Validates==0&&adapter.Reads>=1,prefix+" discovery is read-only");
                page.DisplayPicker.SelectedItem=page.DisplayPicker.Items.OfType<ComboBoxItem>().Single(x=>x.Tag is MonitorId id&&id==original.Tiles[1].Id);
                Frame("orientation-90");
                Check(page.Split==!narrow&&page.TileViews.Count==2&&page.SelectedId==original.Tiles[1].Id,prefix+" responsive geometry and stable opaque selected identity");
                var a=page.TileViews[original.Tiles[0].Id];var b=page.TileViews[original.Tiles[1].Id];
                Check(Math.Abs(a.Width/original.Tiles[0].Bounds.Width-b.Width/original.Tiles[1].Bounds.Width)<1e-9&&b.TranslatePoint(new Point(),root).X<a.TranslatePoint(new Point(),root).X,prefix+" uniform projected pixels and negative relative coordinates");
                Check(Find<Button>(b).Any(x=>x.Focusable&&AutomationProperties.GetName(x).Contains("Synthetic display 2"))&&Within(page.RotationPicker,root)&&Within(page.ApplyButton,root),prefix+" keyboard-selectable tile identity and visible controls");
                VerifyBezel(MonitorBezel.Left);VerifyRotationCaption(90,"Портретная","Portrait");
                Check(!page.ApplyButton.IsEnabled&&!page.ResetButton.IsEnabled&&page.RotationPicker.IsEnabled,prefix+" clean draft cannot apply");
                root.InvalidateMeasure();root.Measure(new Size(width+20,110));root.Arrange(new Rect(0,0,width+20,110));root.UpdateLayout();Check(Find<ScrollViewer>(root).First(Shown).ScrollableHeight>1,prefix+" truly short viewport keeps real scroll");Frame();
                b=page.TileViews[original.Tiles[1].Id];var rotate=Find<Button>(b).Single(x=>AutomationProperties.GetName(x)==(en?"Rotate 90° clockwise":"Повернуть на 90°"));
                Click(rotate);Frame("orientation-180");VerifyBezel(MonitorBezel.Top);VerifyRotationCaption(180,"Альбомная","Landscape");
                Check(Selected(page).Bounds.Size==new System.Drawing.Size(1920,1080)&&page.Draft!.Dirty&&adapter.Writes==0&&page.ApplyButton.IsEnabled,prefix+" direct 90° pure rotate preview, no writes");
                page.RotationPicker.SelectedItem=page.RotationPicker.Items.OfType<ComboBoxItem>().Single(x=>x.Tag is MonitorRotation.InvertedPortrait);
                Frame("orientation-270");VerifyBezel(MonitorBezel.Right);VerifyRotationCaption(270,"Портретная","Portrait");
                page.RotationPicker.SelectedItem=page.RotationPicker.Items.OfType<ComboBoxItem>().Single(x=>x.Tag is MonitorRotation.Landscape);
                Frame("orientation-0");VerifyBezel(MonitorBezel.Bottom);VerifyRotationCaption(0,"Альбомная","Landscape");
                Check(page.MovePreview(Selected(page).Id,2700,70)&&page.Draft!.Dirty&&adapter.Writes==0,prefix+" drag/keyboard coordinate route is pure preview");
                Click(page.ResetButton);Frame();
                Check(!page.Draft!.Dirty&&original.SameLayout(page.Draft.Preview)&&adapter.Writes==0,prefix+" reset pure original geometry");
                Check(page.RotateNext(),prefix+" choose actual change");
                Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);Frame("keep-revert");
                var token=controller.LastResult.Token;
                Check(page.PendingVisible&&page.BlocksNavigation&&token.HasValue&&page.KeepButton.IsEnabled&&page.RevertButton.IsEnabled&&!page.ApplyButton.IsEnabled&&Within(page.KeepButton,root)&&Within(page.RevertButton,root)&&adapter.Writes==1&&adapter.Persists==0,prefix+" exact preview applied only by explicit Apply; confirm actions visible");
                Wait(page.RevertAsync());Settled(page);Frame();
                Check(controller.LastResult.Status==MonitorApplyStatus.Reverted&&!page.BlocksNavigation&&!page.Draft!.Dirty&&original.SameLayout(adapter.Current)&&adapter.Writes==2&&adapter.Persists==0,prefix+" revert restores original via controller");
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);Wait(page.KeepAsync());Settled(page);Frame("confirmed");
                Check(controller.LastResult.Status==MonitorApplyStatus.Confirmed&&adapter.Persists==1&&!page.Draft!.Dirty&&page.Draft.Preview.SameLayout(adapter.Current),prefix+" Keep verified persistence then actual reload");
                var confirmed=adapter.Current;
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);
                clock.Expire();Until(()=>controller.LastResult.Status==MonitorApplyStatus.TimedOutReverted,"synthetic timeout did not revert");
                Until(()=>page.DisplayedResult?.Status==MonitorApplyStatus.TimedOutReverted&&!page.IsBusy&&page.Draft!=null,"timeout UI did not refresh");Frame("timeout");
                Check(!page.PendingVisible&&confirmed.SameLayout(adapter.Current)&&!page.Draft!.Dirty,prefix+" timeout belongs to controller, restores without UI write");
            }

            // Rollback pending, topology conflict, read-only and stale-read
            // protections are exercised without the Windows adapter or hardware.
            foreach(bool en in new[]{false,true})
            {
                string lang=en?"en":"ru";var original=Original();var adapter=new Adapter(original);var clock=new TimeoutClock();
                var controller=new MonitorLayoutController(adapter,TimeSpan.FromSeconds(15),clock.Wait);
                var root=Host(en);using var page=new ParallelMonitorLayout(controller);root.Child=page;Wait(page.InitializeAsync());Settled(page);
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);adapter.FailRestore=true;
                var token=controller.LastResult.Token;Wait(page.RevertAsync());Layout(root,page,302,1.5,lang+"-portrait-rollback-pending-150");
                Check(controller.LastResult.Status==MonitorApplyStatus.RollbackPending&&controller.LastResult.Token==token&&page.PendingVisible&&page.KeepButton.Visibility==Visibility.Collapsed&&page.RevertButton.IsEnabled&&Within(page.RevertButton,root),lang+" rollback-only error retains exact token, Retry Revert only");
                adapter.FailRestore=false;Wait(page.RevertAsync());Settled(page);Check(original.SameLayout(adapter.Current),lang+" explicit retry restores");
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);adapter.FailRestore=true;
                var timedToken=controller.LastResult.Token;clock.Expire();Until(()=>controller.LastResult.Status==MonitorApplyStatus.RollbackFailed,"synthetic rollback retry limit",12000);
                Until(()=>page.DisplayedResult?.Status==MonitorApplyStatus.RollbackFailed,"rollback failure UI missing");
                Layout(root,page,302,1.5,lang+"-portrait-rollback-failed-150");
                Check(page.PendingVisible&&controller.LastResult.Token==timedToken&&page.KeepButton.Visibility==Visibility.Collapsed&&page.RevertButton.IsEnabled,lang+" bounded timeout rollback failure keeps explicit retry token");
                adapter.FailRestore=false;Wait(page.RevertAsync());Settled(page);Check(original.SameLayout(adapter.Current),lang+" retry after automatic rollback failure restores");
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();var staleExternal=Original().WithTiles([original.Tiles[0],Tile(3,new(2560,0,1920,1080),MonitorRotation.Landscape,false)]);
                adapter.Current=staleExternal;int staleWrites=adapter.Writes;Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);Settled(page);
                Check(controller.LastResult.Status==MonitorApplyStatus.Stale&&adapter.Writes==staleWrites&&page.Draft!.Preview.SameLayout(staleExternal),lang+" stale draft never writes and fresh topology reloads");
                adapter.Current=original;Wait(page.RefreshAsync());Settled(page);
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());if(controller.LastResult.Pending)Settled(page);
                var external=Original().WithTiles([original.Tiles[0],Tile(3,new(2560,0,1920,1080),MonitorRotation.Landscape,false)]);
                adapter.Current=external;int before=adapter.Writes;Wait(page.RevertAsync());Settled(page);Layout(root,page,572,1,lang+"-wide-topology-conflict-100");
                Check(controller.LastResult.Status==MonitorApplyStatus.ExternalChange&&adapter.Writes==before&&external.SameLayout(adapter.Current),lang+" topology change no blind rollback");
                var close=Find<Button>(root).Single(b=>Shown(b)&&AutomationProperties.GetName(b)==(en?"Close":"Закрыть"));
                Check(Within(close,root),lang+" topology error visible and close reachable");Click(close);
                adapter.FailRead=true;Wait(page.RefreshAsync());Layout(root,page,302,1.5,lang+"-portrait-read-error-150");
                Check(page.Draft==null&&!page.ApplyButton.IsEnabled&&page.StatusText.Text.Contains(en?"Could not read":"Не удалось прочитать"),lang+" read error not fabricated layout");
                adapter.FailRead=false;adapter.Current=new MonitorTopology([original.Tiles[0],original.Tiles[1] with {Rotation=null}],false,"Synthetic unsupported orientation");
                Wait(page.RefreshAsync());Layout(root,page,302,1.5,lang+"-portrait-readonly-150");
                Check(page.Draft is {Editable:false}&&!page.ApplyButton.IsEnabled&&!page.RotateNext()&&adapter.Writes==before,lang+" unsupported orientation read-only, no native write");
            }

            // A visible confirmation can lag a process-wide transaction event.
            // Simulate A being replaced by B while the dispatcher is unpumped:
            // neither stale Keep nor stale Revert may act on B, even though
            // B is already authoritative in the controller.
            foreach(bool staleKeep in new[]{true,false})
            {
                var original=Original();var adapter=new Adapter(original);var clock=new TimeoutClock();
                var controller=new MonitorLayoutController(adapter,TimeSpan.FromSeconds(15),clock.Wait);
                var root=Host(true);using var page=new ParallelMonitorLayout(controller);root.Child=page;
                Wait(page.InitializeAsync());Settled(page);
                page.SelectDisplay(original.Tiles[1].Id);page.RotateNext();Wait(page.ApplyPreviewAsync());Settled(page);
                var a=controller.LastResult;var aGeometry=page.Draft!.Preview;
                Check(a.CanConfirm&&a.Token.HasValue&&page.KeepButton.Tag is Guid shownA&&shownA==a.Token&&page.RevertButton.Tag is Guid revertA&&revertA==a.Token,"visible modal A binds the actual displayed transaction token");
                var reverted=controller.RevertAsync(a.Token!.Value).GetAwaiter().GetResult();
                Check(reverted.Status==MonitorApplyStatus.Reverted,"background replaces A without pumping UI");
                var bDraft=new MonitorLayoutDraft(original).Rotate(original.Tiles[1].Id).Rotate(original.Tiles[1].Id);
                var b=controller.ApplyAsync(bDraft).GetAwaiter().GetResult();
                Check(b.CanConfirm&&b.Token!=a.Token&&page.DisplayedResult?.Token==a.Token&&page.Draft!.Preview.SameLayout(aGeometry),"B authoritative while visible modal and geometry still A");
                int writes=adapter.Writes,persists=adapter.Persists;
                using var delayedRead=new ManualResetEventSlim(false);
                adapter.BlockRead=delayedRead;
                var stale=staleKeep?page.KeepAsync():page.RevertAsync();Wait(stale);
                Check(controller.LastResult.Token==b.Token&&adapter.Writes==writes&&adapter.Persists==persists,
                    (staleKeep?"stale Keep":"stale Revert")+" cannot act on newer B, zero native writes");
                Check(page.DisplayedResult?.Token==b.Token&&page.Draft==null&&!page.KeepButton.IsEnabled,
                    "new token invalidates A geometry immediately and gates Keep until authoritative read");
                Wait(page.KeepAsync());
                Check(adapter.Writes==writes&&adapter.Persists==persists,"Keep during B geometry loading performs no native write");
                Layout(root,page,302,1.5,staleKeep?"en-portrait-new-token-loading-150":null);
                if(!staleKeep)adapter.FailRead=true;
                delayedRead.Set();
                if(staleKeep)
                {
                    Settled(page);
                    Check(page.PendingVisible&&page.Draft!.Preview.SameLayout(adapter.Current)&&page.Draft.Preview.SameLayout(bDraft.Preview)&&page.KeepButton.IsEnabled&&page.KeepButton.Tag is Guid shownB&&shownB==b.Token,
                        "B actual geometry reread before legitimate Keep becomes available");
                    Wait(page.KeepAsync());Settled(page);
                    Check(controller.LastResult.Status==MonitorApplyStatus.Confirmed&&adapter.Persists==persists+1,"explicit new B Keep persists only after coherent geometry display");
                }
                else
                {
                    Until(()=>!page.IsBusy&&page.Draft==null&&page.PendingVisible,"new-token failed read did not settle");
                    Layout(root,page,302,1.5,"en-portrait-new-token-read-error-150");
                    Check(!page.KeepButton.IsEnabled&&page.RevertButton.IsEnabled&&page.RevertButton.Tag is Guid shownB&&shownB==b.Token,
                        "failed B geometry read forbids Keep but preserves safe Revert for displayed authoritative token");
                    Wait(page.KeepAsync());Check(adapter.Writes==writes&&adapter.Persists==persists,"failed read Keep cannot persist B");
                    adapter.FailRead=false;Wait(page.RevertAsync());Settled(page);
                    Check(controller.LastResult.Status==MonitorApplyStatus.Reverted&&original.SameLayout(adapter.Current)&&adapter.Persists==persists,
                        "legitimate displayed B Revert recovers after read failure without persistence");
                }
            }
            NamedProfileRoutes();NamedProfileExternalAndDetached();
            // Force a background read to finish before UI delivery, then a
            // newer authoritative result; the stale snapshot must be ignored.
            var fixture=Original();var blocked=new Adapter(fixture);var manual=new TimeoutClock();
            var shared=new MonitorLayoutController(blocked,TimeSpan.FromSeconds(15),manual.Wait);
            using var block=new ManualResetEventSlim(false);blocked.BlockRead=block;
            var firstRoot=Host(true);using var first=new ParallelMonitorLayout(shared);firstRoot.Child=first;
            var initialize=first.InitializeAsync();Until(()=>blocked.Reads>0,"blocked read never started");Check(!first.BlocksNavigation,"ordinary discovery read never blocks navigation");
            block.Set();
            var desired=new MonitorLayoutDraft(fixture).Rotate(fixture.Tiles[1].Id);
            var applied=shared.ApplyAsync(desired).GetAwaiter().GetResult(); // no dispatcher pump before newer result
            Check(applied.CanConfirm,"background authoritative newer pending transaction");
            Wait(initialize);Until(()=>first.PendingVisible&&!first.IsBusy&&first.Draft!=null,"stale read was not replaced");
            Check(first.Draft!.Preview.SameLayout(blocked.Current)&&first.Draft.Preview.SameLayout(desired.Preview),"late original read never overwrites newer applied state");
            first.Dispose();
            var reopenedRoot=Host(false);using var reopened=new ParallelMonitorLayout(shared);reopenedRoot.Child=reopened;Wait(reopened.InitializeAsync());Settled(reopened);
            Layout(reopenedRoot,reopened,302,1.5,"ru-portrait-reopen-pending-150");
            Check(reopened.PendingVisible&&reopened.DisplayedResult?.Token==applied.Token&&reopened.KeepButton.IsEnabled,"reopen rehydrates controller-owned token; disposal did not stop transaction");
            Wait(reopened.RevertAsync());Settled(reopened);Check(fixture.SameLayout(blocked.Current),"reopened page can safely revert");
            var shutdown=shared.BeginShutdownAsync();Wait(shutdown);using(shutdown.Result.Lease)
            {
                int writes=blocked.Writes;reopened.SelectDisplay(fixture.Tiles[1].Id);
                Check(!reopened.RotateNext(),"shutdown blocks new edits");Wait(reopened.ApplyPreviewAsync());Wait(reopened.KeepAsync());
                Check(blocked.Writes==writes,"shutdown admission blocks Apply/Keep writes");
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(saved);}
        Console.WriteLine("Parallel Displays passed: "+checks+" (synthetic only)");
    }
}
