using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Animation;
using WinNotch.Integration;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using WinNotch.Media;
using static WinNotch.Capsule;
using Button=System.Windows.Controls.Button;
using MenuItem=System.Windows.Controls.MenuItem;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brush=System.Windows.Media.Brush;
using Color=System.Windows.Media.Color;
using ColorConverter=System.Windows.Media.ColorConverter;
using Parallel=WinNotch.Widgets.Parallel;

internal static class SectionShellCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(object source,string name)=>(T)source.GetType().GetField(name,Hidden)!.GetValue(source)!;
    static void SetProperty(object source,string name,object value)=>source.GetType().GetProperty(name,Hidden|BindingFlags.Public)!.SetValue(source,value);
    static void Check(bool success,string label)
    { if(!success)throw new InvalidOperationException("section shell: "+label);Console.WriteLine("OK section shell "+label); }
    static void Fold(Capsule shell){if(shell.Expanded)shell.Toggle();}
    static double Target(Capsule shell,string field)=>Field<Spring>(shell,field).Target;

    internal static void RunSettingsDestinations()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-settings-destinations-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();CheckSettingsDestinations(shell,en?"en":"ru",p,folder.FullName);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    static void CheckSettingsDestinations(Capsule shell,string lang,Preferences preferences,string folder)
    {
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        string file=Path.Combine(folder,$"settings-destinations-{lang}.json"),vaultFile=Path.Combine(folder,$"fixture-vault-{lang}.txt");
        var memory=preferences with{City="Fixture city",AutoClipboard=false};
        AwaitFixture(Preferences.QueueFileUpdate(file,_=>memory));
        int vaultWrites=0,cityWrites=0;bool vaultReadFailure=false;Options view=null!;
        void Open(Options.ReopenState? state=null)
        {
            var options=new Options(memory,shell.Feeds,startupReader:()=>Task.FromResult(false),autoApply:true,
                checkedPersist:(desired,before)=>Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,before,desired,rejectConflicts:true)),
                vaultReader:()=>vaultReadFailure?Task.FromException<WinNotch.Voice.ObsidianNotes.VaultSettingSnapshot>(new IOException("fixture read failure")):Task.Run(()=>WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile)),
                vaultPersist:(expected,path)=>Task.Run(()=>{vaultWrites++;return WinNotch.Voice.ObsidianNotes.SaveVaultIfUnchanged(expected,path);}),
                cityReader:async()=>{var latest=await Task.Run(()=>Preferences.LoadFile(file));memory=memory with{City=latest.City};shell.ApplyForecastCity(latest.City);return latest.City;},
                cityPersist:async(expected,desired)=>
                {cityWrites++;var saved=await Preferences.QueueFileUpdate(file,p=>Preferences.PatchCityIfUnchanged(p,expected,desired));memory=memory with{City=saved.City};shell.ApplyForecastCity(saved.City);return saved.City;});
            view=options;
            options.Applied+=(before,desired)=>
            {
                var carry=options.CaptureReopenState();memory=Preferences.MergeOptions(memory,before,desired);shell.Configure(memory);
                if(!ReferenceEquals(shell.PageScroll.Content,options))Open(carry);
            };
            if(state!=null)options.RestoreReopenState(state);AwaitFixture(options.ReadDestinationsAsync());shell.OpenPage("Settings",options);
            options.SelectCategory(Options.Category.Language);
        }
        try
        {
            shell.ApplyForecastCity(memory.City);vaultReadFailure=true;Open();
            Check(Field<Button>(view,"vaultReload").Visibility==Visibility.Visible&&view.VaultInput?.IsEnabled==false,"failed independent vault read exposes recovery only");
            vaultReadFailure=false;var recovered=view.ReadDestinationsAsync(true);AwaitFixture(recovered);
            Check(recovered.Result&&Field<Button>(view,"vaultReload").Visibility==Visibility.Collapsed&&Field<Button>(view,"cityReload").Visibility==Visibility.Collapsed,"successful re-read hides both recovery controls in normal state");
            Check(view.VaultInput?.IsEnabled==true&&view.VaultInput.Text==""&&!File.Exists(vaultFile)&&view.CityInput?.Text=="Fixture city"&&vaultWrites==0&&cityWrites==0,
                "real Settings shows local Notes and saved forecast query without writing either independent store");
            view.VaultInput!.Text=@"C:\Synthetic\Vault";view.CityInput!.Text=Ui.Pick("Казань, Россия","Kazan, Russia");string cityDraft=view.CityInput.Text;
            Check(view.HasDestinationDraft&&view.BlocksNavigation&&!view.ReadyForShutdown&&view.VaultApply?.IsEnabled==true&&view.CityApply?.IsEnabled==true&&
                !File.Exists(vaultFile)&&Preferences.LoadFile(file).City=="Fixture city","independent input edits never implicitly commit or permit discard through navigation");
            Check(Field<Button>(view,"vaultReload").Visibility==Visibility.Collapsed&&Field<Button>(view,"cityReload").Visibility==Visibility.Collapsed,"ordinary destination editing does not expose distracting reload actions");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-settings-destinations-{dpi*100:0}",true,dpi);
                Inside(shell,view.VaultInput,"actual explicit vault field");Inside(shell,view.CityInput,"actual explicit city field");
                Inside(shell,view.VaultApply!,"actual independent Apply path");Inside(shell,view.CityApply!,"actual independent Apply city");
                CheckInputLane(view.VaultInput,"Settings vault");CheckInputLane(view.CityInput,"Settings city");
            }
            shell.ClosePage();Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,view),"dirty independent destinations retain Settings on implicit close");
            var old=view;view.Locale.SelectedIndex=1-view.Locale.SelectedIndex;
            var locale=view.FlushAutosaveAsync();AwaitFixture(locale);
            Check(locale.Result&&view!=old&&view.CurrentCategory==Options.Category.Language&&view.VaultInput!.Text==@"C:\Synthetic\Vault"&&
                view.CityInput!.Text==cityDraft&&view.HasDestinationDraft,
                "ordinary locale rebuild carries independent path and city drafts with original baselines");
            Check(vaultWrites==0&&cityWrites==0&&!File.Exists(vaultFile),"locale commit cannot write unrelated destination stores");
            WinNotch.Voice.ObsidianNotes.SaveVaultIfUnchanged(WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile),@"C:\Other\Vault");
            var bytes=File.ReadAllBytes(vaultFile);var badVault=view.ApplyVaultAsync();AwaitFixture(badVault);
            Check(!badVault.Result&&File.ReadAllBytes(vaultFile).SequenceEqual(bytes)&&view.VaultInput!.Text==@"C:\Synthetic\Vault","vault exact external conflict preserves durable bytes and local draft");
            Check(Field<Button>(view,"vaultReload").Visibility==Visibility.Visible&&view.VaultApply?.IsEnabled==false,"vault conflict alone exposes clear recovery action and disables stale Apply");
            Capture(shell,$"{lang}-portrait-right-parallel-settings-vault-recovery-150",true,1.5);
            var reload=view.ReadDestinationsAsync(true);AwaitFixture(reload);
            Check(reload.Result&&view.VaultInput.Text==@"C:\Synthetic\Vault"&&Field<TextBlock>(view,"vaultStatus").Text.Contains(@"C:\Other\Vault")&&view.HasDestinationDraft&&Field<Button>(view,"vaultReload").Visibility==Visibility.Collapsed,"explicit saved-path reread reports new confirmed baseline, retains user draft, and hides recovery");
            view.VaultInput.Text=@"C:\Synthetic\Vault";var goodVault=view.ApplyVaultAsync();AwaitFixture(goodVault);
            Check(goodVault.Result&&WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile).Value==@"C:\Synthetic\Vault"&&Preferences.LoadFile(file).City=="Fixture city",
                "explicit path applies only its sidecar, no city/notes change");
            view.VaultInput.Text="";var local=view.ApplyVaultAsync();AwaitFixture(local);
            Check(local.Result&&WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile).Value==""&&File.Exists(vaultFile),"explicit empty uses Local Notes without deleting stored note data");
            AwaitFixture(Preferences.QueueFileUpdate(file,p=>p with{City="Newer fixture city"}));
            var invalid=view.ApplyCityAsync();AwaitFixture(invalid);
            Check(!invalid.Result&&Preferences.LoadFile(file).City=="Newer fixture city"&&shell.Feeds.City=="Fixture city"&&view.HasDestinationDraft,"city conflict never changes old active forecast query or newer durable query");
            // Actual Reload callback is isolated; user chooses whether to reload explicit stored city.
            Check(Field<Button>(view,"cityReload").Visibility==Visibility.Visible&&view.CityApply?.IsEnabled==false,"city conflict exposes its own recovery action and disables stale Apply");
            Capture(shell,$"{lang}-portrait-right-parallel-settings-city-recovery-150",true,1.5);
            Field<Button>(view,"cityReload").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var stop=System.Diagnostics.Stopwatch.StartNew();
            while(view.IsSaving&&stop.ElapsedMilliseconds<10000){shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);System.Threading.Thread.Sleep(1);}
            Check(view.CityInput!.Text==cityDraft&&shell.Feeds.City=="Newer fixture city"&&Field<TextBlock>(view,"cityStatus").Text.Contains("Newer fixture city")&&Field<Button>(view,"cityReload").Visibility==Visibility.Collapsed,"explicit saved-city reread aligns runtime with confirmed durable value and retains user draft");
            view.CityInput.Text="Berlin, Germany";var success=view.ApplyCityAsync();AwaitFixture(success);
            Check(success.Result&&Preferences.LoadFile(file).City=="Berlin, Germany"&&shell.Feeds.City=="Berlin, Germany"&&view.ReadyForShutdown&&
                WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile).Value=="","independent city success updates forecast once; local vault preference untouched");
            shell.ClosePage();
        }
        finally
        {
            if(shell.PageOpen&&view!=null&&view.BlocksNavigation){view.VaultInput!.Text=WinNotch.Voice.ObsidianNotes.ReadVaultSetting(vaultFile).Value;view.CityInput!.Text=memory.City;}
            if(shell.PageOpen)shell.ClosePage();shell.Configure(preferences);shell.ShowCompactTab(CompactTab.System,false,remember:false);
            System.Threading.SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    // Inspect the arranged canonical surface, not Style!=null or a screenshot
    // of legacy controls. Deliberate vertical scrolling and disabled-but-
    // visible choices remain valid; label ink must fit the actual local lane.
    static void ValidateCanonicalSurface(FrameworkElement scope,string route)
    {
        bool Shown(DependencyObject control)
        {
            for(DependencyObject? node=control;node!=null;node=VisualTreeHelper.GetParent(node))
                if(node is UIElement element&&element.Visibility!=Visibility.Visible)return false;
            return true;
        }
        void Require(bool good,System.Windows.Controls.Control control,string issue)
        {
            if(!good)throw new InvalidOperationException($"canonical surface {route}: {control.GetType().Name} {control.Name} {control.Tag}: {issue}");
        }
        int inspected=0;
        foreach(var control in Find<System.Windows.Controls.Control>(scope).Where(c=>Shown(c)&&(c is System.Windows.Controls.CheckBox or System.Windows.Controls.RadioButton or
            System.Windows.Controls.TextBox or System.Windows.Controls.ComboBox or System.Windows.Controls.Slider)))
        {
            inspected++;control.ApplyTemplate();
            var bounds=control.TransformToAncestor(scope).TransformBounds(new Rect(new Point(),control.RenderSize));
            Require(double.IsFinite(bounds.Width)&&bounds.Width>0&&double.IsFinite(bounds.Height)&&bounds.Height>0&&
                bounds.Left>=-.75&&bounds.Right<=scope.ActualWidth+.75,control,"invalid or horizontally clipped hitbox");
            switch(control)
            {
                case System.Windows.Controls.CheckBox box:
                    Require((box.Template.FindName("Track",box) is Border&&box.Template.FindName("Thumb",box) is FrameworkElement)||
                        (box.Template.FindName("Box",box) is Border&&box.Template.FindName("Tick",box) is FrameworkElement),box,"unbranded checkbox template");
                    Require(box.Content is string text&&!string.IsNullOrWhiteSpace(text),box,"missing localized label");
                    var label=Find<TextBlock>(box).FirstOrDefault(t=>Shown(t)&&t.Text==box.Content.ToString());
                    Require(label!=null&&label.ActualWidth>0&&label.ActualHeight>=10&&label.Foreground is SolidColorBrush fg&&fg.Color.A>0&&
                        Math.Max(fg.Color.R,Math.Max(fg.Color.G,fg.Color.B))>=120,box,"missing visible label ink");
                    var ink=new FormattedText(label!.Text,System.Globalization.CultureInfo.CurrentUICulture,label.FlowDirection,
                        new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),label.FontSize,label.Foreground,VisualTreeHelper.GetDpi(label).PixelsPerDip);
                    if(label.TextWrapping!=TextWrapping.NoWrap)ink.MaxTextWidth=label.ActualWidth;
                    Require(ink.WidthIncludingTrailingWhitespace<=label.ActualWidth+1.5&&ink.Height<=label.ActualHeight+1.5,box,"label ink does not fit its own lane");
                    break;
                case System.Windows.Controls.TextBox field:
                    Require(field.Template.FindName("Input",field) is Border&&field.Template.FindName("PART_ContentHost",field) is ScrollViewer,field,"missing canonical text field template");
                    var host=(ScrollViewer)field.Template.FindName("PART_ContentHost",field);
                    if(!field.AcceptsReturn)Require(host.ViewportHeight>=field.FontSize+1&&host.ScrollableHeight<.75,field,"single-line text viewport clips the caret lane");
                    break;
                case System.Windows.Controls.RadioButton radio:
                    Require(radio.Template.FindName("Face",radio) is Border&&Find<TextBlock>(radio).Any(t=>Shown(t)&&t.Text==radio.Content.ToString()&&t.ActualWidth>0),radio,"missing styled choice label");
                    break;
                case System.Windows.Controls.ComboBox choice:
                    Require(choice.Template.FindName("PART_Popup",choice)!=null&&
                        (choice.Template.FindName("Field",choice) is Border||choice.Template.FindName("LocaleToggle",choice)!=null),
                        choice,"missing branded selection field");
                    break;
                case System.Windows.Controls.Slider slider:
                    Require(slider.Template.FindName("ValueRail",slider) is SliderRail&&slider.Template.FindName("PART_Track",slider)!=null,slider,"missing custom slider rail");
                    break;
            }
        }
        Check(inspected>0,"canonical surface measured controls, branded template and visible localized label ink: "+route);
    }

    internal static void RunCanonicalMode()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-canonical-mode-");
        try
        {
            foreach(var (section,compact,en) in new[]{(false,false,false),(true,false,true),(false,true,false)})
            {
                var old=new Preferences(SectionFirst:section,Compact:compact,English:en,AutoClipboard:false,Accent:2,
                    City:"Fixture city",Position:new DockPosition("Synthetic",DockEdge.Right,true),PinnedUtility:PinnedUtility.Timer,
                    SectionHiddenTabs:0,StartupSection:CompactTab.System,LastSection:CompactTab.Player,Density:CollapsedDensity.Detailed,
                    Palette:compact?VisualPalette.Classic:VisualPalette.Impulse);
                var path=Path.Combine(folder.FullName,$"legacy-{section}-{compact}.json");
                string json=System.Text.Json.JsonSerializer.Serialize(old);json=json[..^1]+",\"unknownFutureField\":{\"v\":42}}";
                File.WriteAllText(path,json);byte[] bytes=File.ReadAllBytes(path);
                var runtime=Preferences.LoadRuntimeFile(path);var stored=Preferences.LoadFile(path);
                Check(!stored.SectionFirst==!section&&stored.Compact==compact&&runtime==(stored with{SectionFirst=true,Compact=true,Palette=VisualPalette.Classic}),
                    "old capsule combinations project only supported Parallel mode, preserve every other preference");
                Check(File.ReadAllBytes(path).SequenceEqual(bytes),"normal migration is read-only and preserves unknown legacy bytes");
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    shell.Configure(runtime);shell.CapsuleMode=CapsuleStyle.Notch;shell.Toggle();
                    Check(shell.SectionFirstMode&&shell.SelectedTab==CompactTab.System,"actual migrated startup uses Parallel System route");
                    var options=new Options(stored,shell.Feeds,startupReader:()=>Task.FromResult(false),autoApply:true,
                        checkedPersist:(_,_)=>throw new InvalidOperationException("migration fixture must not save"),
                        vaultReader:()=>Task.FromResult(WinNotch.Voice.ObsidianNotes.ReadVaultSetting(Path.Combine(folder.FullName,"fixture-vault.txt"))),
                        cityReader:()=>Task.FromResult(stored.City),canonicalUserMode:true);
                    options.ReadStartupAsync().GetAwaiter().GetResult();shell.OpenPage("Settings",options);
                    Capture(shell,$"canonical-mode-{(en?"en":"ru")}-{section}-{compact}-150",true,1.5);
                    options.SelectCategory(Options.Category.Behavior);Capture(shell,$"canonical-audio-label-{(en?"en":"ru")}-{section}-{compact}-150",true,1.5);
                    Check(options.Alerts.Content?.ToString()==Ui.Pick("Уведомления об изменениях звука","Audio change notifications")&&System.Windows.Automation.AutomationProperties.GetHelpText(options.Alerts).Contains(Ui.Pick("При свёрнутой капсуле","When collapsed"))&&options.CapturePreferences().Alerts==stored.Alerts,"audio alert label/help describes actual collapsed-volume and output notification without changing preference");
                    Check(Find<TextBlock>(options).Any(t=>t.Text.Contains(Ui.Pick("закройте настройки","close Settings"))),"actual Behavior explains close-first drag without suggesting an unsafe editor move");
                    options.SelectCategory(Options.Category.Collapsed);
                    foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            Capture(shell,$"canonical-details-{(en?"en":"ru")}-{section}-{compact}-{edge}-{Layout(portrait)}-{dpi*100:0}",portrait,dpi);
                            var details=options.DetailChoices.Children.OfType<System.Windows.Controls.CheckBox>().ToArray();
                            Check(details.Length==4&&details.All(d=>d.Content is string label&&label.Length>0),"all four localized extra detail choices are present in actual canonical Settings");
                            var tracks=details.Select(d=>d.Template.FindName("Track",d) as Border).ToArray();
                            Check(tracks.All(t=>t is {ActualWidth:>27,ActualHeight:>15}),"canonical additional details use branded track template rather than native white checkbox");
                            var centers=tracks.Append(options.CollapsedCodec.Template.FindName("Track",options.CollapsedCodec) as Border).Select(t=>t!.TranslatePoint(new Point(t.ActualWidth/2,0),options).X).ToArray();
                            Check(centers.Max()-centers.Min()<.75,"canonical additional detail switches share one right axis");
                            foreach(var detail in details)
                            {
                                var label=Find<TextBlock>(detail).Single(t=>t.Text==detail.Content.ToString());
                                Check(label.ActualHeight>=12&&label.ActualWidth>40&&label.Foreground is SolidColorBrush brush&&brush.Color.R>170,
                                    "canonical additional detail visible localized label and native content lane");
                            }
                        }
                    }
                    foreach(var category in Enum.GetValues<Options.Category>())
                    {
                        options.SelectCategory(category);
                        Capture(shell,$"canonical-surface-{(en?"en":"ru")}-{section}-{compact}-{category}-150",true,1.5);
                        ValidateCanonicalSurface(options,category.ToString());
                    }
                    options.SelectCategory(Options.Category.Appearance);
                    Check(options.ParallelPresentation&&options.SectionFirstMode.Visibility==Visibility.Collapsed&&options.Compact.Visibility==Visibility.Collapsed&&
                        !Find<System.Windows.Controls.CheckBox>(options).Contains(options.SectionFirstMode)&&!Find<System.Windows.Controls.CheckBox>(options).Contains(options.Compact),
                        "actual user Settings has neither legacy mode toggle in its accessible visual tree");
                    Check(!shell.ImpulsePaletteActive&&options.VisualPaletteChoices.Visibility==Visibility.Collapsed&&
                        !Find<WrapPanel>(options).Contains(options.VisualPaletteChoices)&&options.VisualPaletteChoices.Children.Count==0&&options.CapturePreferences().Palette==VisualPalette.Classic,
                        "both saved clipboard palettes project one canonical appearance without retired user choice");
                    options.SectionFirstMode.IsChecked=false;options.Compact.IsChecked=false;
                    var captured=options.CapturePreferences();
                    Check(captured.SectionFirst&&captured.Compact&&!options.HasChanges,"even stale hidden controls cannot restore legacy mode or create a write");
                    shell.ClosePage();shell.ShowCompactTab(CompactTab.Codex,false,explicitRoute:true);
                    Check(shell.SectionFirstMode&&!shell.PageOpen&&shell.SelectedTab==CompactTab.Codex,"actual migrated UI navigates directly to AI Usage without old header");
                    Check(File.ReadAllBytes(path).SequenceEqual(bytes),"actual navigation/migration never writes existing settings");
                    var patched=Preferences.QueueFileUpdate(path,p=>Preferences.MergeOptions(p,runtime,runtime with{Accent=4},rejectConflicts:true)).GetAwaiter().GetResult();
                    Check(patched.Palette==stored.Palette&&Preferences.LoadFile(path).Palette==stored.Palette&&patched.Accent==4,
                        "unrelated checked settings patch retains raw retired palette for rollback");
                }
                finally{shell.Tools?.Dispose();shell.StopFeeds();shell.Close();}
            }
            var corrupt=Path.Combine(folder.FullName,"corrupt-settings.json");File.WriteAllText(corrupt,"{invalid");
            byte[] original=File.ReadAllBytes(corrupt);var fallback=Preferences.LoadRuntimeFile(corrupt);
            Check(fallback.SectionFirst&&fallback.Compact&&File.ReadAllBytes(corrupt).SequenceEqual(original),"malformed existing file falls back to safe Parallel without overwrite");
            bool rejected=false;try{Preferences.QueueFileUpdate(corrupt,p=>p with{Accent=1}).GetAwaiter().GetResult();}catch{rejected=true;}
            Check(rejected&&File.ReadAllBytes(corrupt).SequenceEqual(original),"strict subsequent settings patch still rejects corrupted existing bytes");
        }
        finally{folder.Delete(true);}
    }

    internal static void RunSettingsAuto()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-settings-auto-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();CheckAutoSettingsShell(shell,en?"en":"ru",p,folder.FullName);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    static void CheckAutoSettingsShell(Capsule shell,string lang,Preferences preferences,string folder)
    {
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        string file=Path.Combine(folder,$"settings-auto-{lang}.json");
        var memory=preferences with{Theme=2,AutoClipboard=false,Accent=6};AwaitFixture(Preferences.QueueFileUpdate(file,_=>memory));
        int writes=0,applied=0,startupWrites=0;bool registered=false,fail=false,failRuntime=false;
        TaskCompletionSource? barrier=null;
        Options view=null!;
        async Task<Preferences> Persist(Preferences next,Preferences baseline)
        {
            writes++;if(barrier!=null)await barrier.Task;if(fail)throw new IOException("Synthetic disk failure");
            return await Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,baseline,next,rejectConflicts:true));
        }
        void Open(Options.ReopenState? state=null)
        {
            var options=new Options(memory,shell.Feeds,startupReader:()=>Task.FromResult(registered),autoApply:true,
                checkedPersist:Persist,startupPersist:(old,value)=>{startupWrites++;registered=value;return Task.FromResult(value);},checkedRead:()=>Task.Run(()=>Preferences.LoadFile(file)));
            view=options;
            options.Applied+=(before,desired)=>
            {
                applied++;if(failRuntime)throw new IOException("Synthetic runtime apply failure");var carry=options.CaptureReopenState();memory=Preferences.MergeOptions(memory,before,desired);shell.Configure(memory);
                if(!ReferenceEquals(shell.PageScroll.Content,options))Open(carry);
            };
            options.ReloadRequested+=state=>
            {
                options.BeginReload();var latest=Preferences.LoadFile(file);memory=Preferences.MergeOptions(memory,memory,latest);options.EndReload();
                shell.ClosePage();shell.Configure(memory);Open(state);
            };
            if(state!=null)options.RestoreReopenState(state);AwaitFixture(options.ReadStartupAsync());shell.OpenPage("Settings",options);
        }
        void Accent(int value)=>view.Palette.Children.OfType<Button>().Single(b=>Equals(b.Tag,value)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Flush()
        {var pending=view.FlushAutosaveAsync();AwaitFixture(pending);return pending.Result;}
        try
        {
            Open();
            Check(view.AutoApplyEnabled&&!view.HasChanges&&view.Save.Visibility==Visibility.Collapsed&&view.CancelChanges.Visibility==Visibility.Collapsed&&writes==0,
                "ordinary live Settings no Save/Cancel and no initial write");
            view.SelectCategory(Options.Category.Appearance);Accent(4);Accent(1);barrier=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=view.FlushAutosaveAsync();
            Check(!pending.IsCompleted&&view.IsSaving&&view.BlocksNavigation&&!view.ReadyForShutdown&&Preferences.LoadFile(file).Accent==6&&((SolidColorBrush)shell.Resources["Accent"]).Color==((SolidColorBrush)Oled.Accent(6)).Color,
                "latest rapid edit saved once; no actual runtime change before durable result");
            shell.Toggle();shell.ClosePage();shell.ShowCompactTab(CompactTab.Player,false);
            Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,view)&&!view.IsEnabled,"actual shell cannot dismiss in-flight ordinary draft");
            memory=memory with{LastSection=CompactTab.System,City="New fixture city",PinnedUtility=PinnedUtility.Color};
            AwaitFixture(Preferences.QueueFileUpdate(file,p=>p with{LastSection=memory.LastSection,City=memory.City,PinnedUtility=memory.PinnedUtility}));
            barrier.SetResult();AwaitFixture(pending);barrier=null;
            Check(pending.Result&&writes==1&&applied==1&&Preferences.LoadFile(file).Accent==1&&memory.City=="New fixture city"&&memory.PinnedUtility==PinnedUtility.Color&&
                ((SolidColorBrush)shell.Resources["Accent"]).Color==((SolidColorBrush)Oled.Accent(1)).Color&&view.ReadyForShutdown,
                "confirmed latest accent applies only after patch; runtime-owned values preserved");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-settings-auto-{dpi*100:0}",true,dpi);
                Check(view.Save.Visibility==Visibility.Collapsed&&view.CancelChanges.Visibility==Visibility.Collapsed,"native auto-applied visual Settings ordinary footer has no manual buttons");
            }
            view.SelectCategory(Options.Category.Language);view.AutoClipboard.IsChecked=true;var oldView=view;
            view.Locale.SelectedIndex=1-view.Locale.SelectedIndex;
            Check(view.HasExplicitChanges&&view.HasOrdinaryChanges,"explicit history opt-in is separate from ordinary locale edit");
            barrier=new(TaskCreationOptions.RunContinuationsAsynchronously);var localeFlight=view.FlushAutosaveAsync();
            var refused=SettingsShutdownGuard.AcquireAsync(()=>view);AwaitFixture(refused);
            Check(refused.Result==null&&!localeFlight.IsCompleted&&ReferenceEquals(view,oldView)&&view.AutoClipboard.IsChecked==true,
                "quit preflight refuses staged explicit draft BEFORE admission even while ordinary locale write is in flight");
            barrier.SetResult();AwaitFixture(localeFlight);barrier=null;
            Check(localeFlight.Result&&view!=oldView&&view.CurrentCategory==Options.Category.Language&&view.AutoClipboard.IsChecked==true&&view.HasExplicitChanges&&
                !Preferences.LoadFile(file).AutoClipboard&&Preferences.LoadFile(file).English!=preferences.English,
                "locale durable rebuild preserves same Settings category and uncommitted risky draft without enabling history");
            Check(!view.ReadyForShutdown&&view.Save.Visibility==Visibility.Visible,"unsafe draft has explicit Apply and blocks handoff until settled");
            view.CancelChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(view.CurrentCategory==Options.Category.Language&&view.AutoClipboard.IsChecked==false&&!view.HasChanges&&view.ReadyForShutdown,
                "explicit Discard reload restores actual durable values and category");
            var beforeLease=view;view.Locale.SelectedIndex=1-view.Locale.SelectedIndex;
            var leaseTask=SettingsShutdownGuard.AcquireAsync(()=>view);AwaitFixture(leaseTask);var lease=leaseTask.Result;
            Check(lease!=null&&view!=beforeLease&&!view.IsEnabled&&view.ReadyForShutdown&&view.BlocksNavigation,
                "ordinary-only quit preflight flushes locale before admission and owns new actual rebuilt Settings");
            shell.ClosePage();Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,view),"owned admission lease blocks actual page close");
            view.Alerts.IsChecked=view.Alerts.IsChecked!=true;Check(!view.ReadyForShutdown,"late programmatic draft invalidates handoff even under edit gate");
            lease!.Dispose();Check(view.IsEnabled&&view.HasOrdinaryChanges,"abort releases actual new Settings and retains late draft");
            Check(Flush()&&view.ReadyForShutdown,"late retained draft can commit after abort");
            view.SelectCategory(Options.Category.Appearance);Accent(2);fail=true;
            Check(!Flush()&&view.Error.Text.Length>0&&view.HasOrdinaryChanges&&view.BlocksNavigation&&view.Save.IsEnabled&&memory.Accent==1&&Preferences.LoadFile(file).Accent==1,
                "synthetic IO failure retains ordinary draft and old committed runtime, Retry visible");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));Capture(shell,$"{lang}-portrait-right-parallel-settings-auto-failed-150",true,1.5);
            fail=false;Check(Flush()&&memory.Accent==2&&view.ReadyForShutdown,"actual retry commits same intended draft once");
            AwaitFixture(Preferences.QueueFileUpdate(file,p=>p with{Accent=3}));
            // Commit a different ordinary field while the visible accent is stale.
            view.SelectCategory(Options.Category.Behavior);view.Visualizer.IsChecked=view.Visualizer.IsChecked!=true;
            Check(Flush()&&Preferences.LoadFile(file).Accent==3&&view.CapturePreferences().Accent==2&&memory.Accent==2,
                "unrelated successful ordinary write preserves external accent but does not advance unseen editor baseline");
            view.SelectCategory(Options.Category.Appearance);var bytes=File.ReadAllBytes(file);
            Accent(5);Check(!Flush()&&memory.Accent==2&&File.ReadAllBytes(file).SequenceEqual(bytes)&&view.HasOrdinaryChanges,
                "conflicting durable ordinary field is preserved; no runtime optimistic update");
            view.CancelChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(view.CurrentCategory==Options.Category.Appearance&&memory.Accent==3&&view.CapturePreferences().Accent==3&&!view.HasChanges,"Discard reloads latest confirmed conflicting value");
            failRuntime=true;Accent(4);int beforeRuntime=writes;
            Check(!Flush()&&Preferences.LoadFile(file).Accent==4&&memory.Accent==3&&!view.HasOrdinaryChanges&&view.Save.IsEnabled&&view.Error.Text.Length>0,
                "durable success plus runtime failure reports saved-not-applied separately and offers retry");
            failRuntime=false;var retryApply=view.SaveDraftAsync();AwaitFixture(retryApply);
            Check(retryApply.Result&&memory.Accent==4&&writes==beforeRuntime+1&&view.Error.Text.Length==0,"retry application only, no second file write");
            view.SelectCategory(Options.Category.Language);view.AutoClipboard.IsChecked=true;failRuntime=true;
            var explicitFailure=view.SaveDraftAsync();AwaitFixture(explicitFailure);
            Check(!explicitFailure.Result&&Preferences.LoadFile(file).AutoClipboard&&!memory.AutoClipboard&&view.Save.IsEnabled,"durable explicit opt-in runtime failure remains separately retryable");
            AwaitFixture(Preferences.QueueFileUpdate(file,p=>p with{AutoClipboard=false}));var revoked=File.ReadAllBytes(file);int written=writes,appliedBefore=applied;failRuntime=false;
            var rejectedRetry=view.SaveDraftAsync();AwaitFixture(rejectedRetry);
            Check(!rejectedRetry.Result&&writes==written&&applied==appliedBefore&&!memory.AutoClipboard&&File.ReadAllBytes(file).SequenceEqual(revoked),
                "runtime retry never re-enables externally revoked durable history capture or rewrites settings");
            view.CancelChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(view.AutoClipboard.IsChecked==false&&!memory.AutoClipboard,"explicit Reload restores current revoked setting");
            view.SelectCategory(Options.Category.Behavior);view.Startup.IsChecked=true;int beforeWrites=writes;bytes=File.ReadAllBytes(file);
            Check(!view.HasOrdinaryChanges&&view.HasExplicitChanges&&startupWrites==0,"startup remains explicit opt-in");
            var startup=view.SaveDraftAsync();AwaitFixture(startup);
            Check(startup.Result&&startupWrites==1&&registered&&writes==beforeWrites&&File.ReadAllBytes(file).SequenceEqual(bytes)&&view.ReadyForShutdown,
                "explicit independent startup commit never performs an ordinary JSON write");
            view.LockPosition.IsChecked=true;Check(view.HasExplicitChanges&&!view.HasOrdinaryChanges,"dock lock is explicit side effect");
            var locked=view.SaveDraftAsync();AwaitFixture(locked);
            Check(locked.Result&&memory.Position?.Locked==true&&Preferences.LoadFile(file).Position?.Locked==true&&startupWrites==1,"explicit JSON risk action commits its own patch only");
            shell.ClosePage();
        }
        finally
        {
            if(shell.PageOpen&&shell.PageScroll.Content is Options p&&p.BlocksNavigation)p.CancelChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(shell.PageOpen)shell.ClosePage();shell.Configure(preferences);shell.ShowCompactTab(CompactTab.System,false,remember:false);
            System.Threading.SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    internal static void RunSettings()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-settings-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();CheckParallelSettings(shell,en?"en":"ru",p);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    internal static void RunDisplays()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-display-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();CheckParallelDisplaysShell(shell,en?"en":"ru",p);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    internal static void Run()
    {
        Directory.CreateDirectory("artifacts");
        var folder=Directory.CreateTempSubdirectory("WinNotch-section-shell-");
        try
        {
            foreach(bool en in new[]{false,true})
            {
                var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
                try
                {
                    string lang=en?"en":"ru";
                    var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,Compact:false,AutoClipboard:false,English:en,Accent:6,
                        PinnedHome:HomeWidgets.Music|HomeWidgets.Codex);
                    shell.CapsuleMode=CapsuleStyle.Notch;
                    SetProperty(shell.Feeds,"CodexInstalled",true);
                    shell.Configure(p);
                    var windows=new CodexLimits.Window[]{
                        new(82,300,DateTimeOffset.Now.AddMinutes(40)),
                        new(54,10080,DateTimeOffset.Now.AddDays(3))};
                    var forecast=new Forecast(Ui.Pick("Казань · Россия","Kazan · Russia"),-9,3,7,60,
                        Enumerable.Range(0,5).Select(i=>new Forecast.Day(DateTime.Today.AddDays(i),3,-11+i,-6+i)).ToArray());
                    SetProperty(shell.Feeds,"Limits",windows);
                    SetProperty(shell.Feeds,"Weather",forecast);
                    shell.Toggle();
                    Check(shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,"real general opening selects ready Codex");
                    var usage=(UsagePage)shell.CurrentWidget!;
                    usage.RenderLimits(windows,DateTime.Now,false);
                    var navReference=new Dictionary<(bool,double),Point[]>();
                    foreach(bool portrait in new[]{false,true}) foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-codex-{dpi*100:0}",portrait,dpi);
                        CheckUsageInk(shell,usage,[AiUsageProviders.Codex]);
                        CheckCodexMeters(usage,3,0);
                        navReference[(portrait,dpi)]=CheckNav(shell,portrait,dpi,all:true);
                        Check(!Find<PetView>(usage).Any()&&Find<System.Windows.Controls.Border>(usage).Count(b=>Equals(b.Tag,"quota-window"))==2,
                            "expanded Usage has real quota cards and no mascot");
                        foreach(var quota in Find<System.Windows.Controls.Border>(usage).Where(b=>Equals(b.Tag,"quota-window")))Inside(shell,quota,"visible complete quota card");
                    }
                    foreach(var edge in new[]{DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-codex-{dpi*100:0}",portrait,dpi);
                            CheckNav(shell,portrait,dpi,all:true);
                            CheckUsageInk(shell,usage,[AiUsageProviders.Codex]);CheckCodexMeters(usage,3,0);
                            Check(Find<Border>(usage).Count(b=>Equals(b.Tag,"quota-window"))==2,"side AI stays upright with two real horizons");
                            foreach(var quota in Find<Border>(usage).Where(b=>Equals(b.Tag,"quota-window")))Inside(shell,quota,"side quota card");
                        }
                    }
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    foreach(string provider in new[]{AiUsageProviders.Claude,AiUsageProviders.Antigravity,AiUsageProviders.Cursor})
                    {
                        var column=Find<System.Windows.Controls.Border>(usage).Single(b=>Equals(b.Tag,provider));
                        Check(!Find<System.Windows.Controls.Border>(column).Any(b=>Equals(b.Tag,"quota-window"))&&
                            Find<TextBlock>(column).Any(t=>t.Text==Ui.Pick("Интеграция планируется","Integration planned")),
                            "future provider explicitly reports no fabricated quota "+provider);
                    }
                    // Asymmetric, zero, one missing horizon and stale snapshots use
                    // the very same WPF path as a real provider response.
                    var asymmetric=new CodexLimits.Window[]{new(0,300,DateTimeOffset.Now.AddMinutes(42)),new(12,10080,DateTimeOffset.Now.AddDays(1))};
                    usage.RenderLimits(asymmetric,DateTime.Now,false);
                    Capture(shell,$"{lang}-portrait-usage-critical-150",true,1.5);
                    CheckUsageInk(shell,usage,[AiUsageProviders.Codex]);CheckCodexMeters(usage,1,1);
                    var codex=Find<System.Windows.Controls.Border>(usage).Single(b=>Equals(b.Tag,AiUsageProviders.Codex));
                    Check(Find<TextBlock>(codex).Any(t=>t.Text=="0%")&&Find<TextBlock>(codex).Any(t=>t.Text=="12%"),"true zero and independent weekly quota");
                    usage.RenderLimits([asymmetric[1]],DateTime.Now,true);
                    Capture(shell,$"{lang}-portrait-usage-partial-stale-150",true,1.5);
                    CheckUsageInk(shell,usage,[]);CheckCodexMeters(usage,1,1);
                    codex=Find<System.Windows.Controls.Border>(usage).Single(b=>Equals(b.Tag,AiUsageProviders.Codex));
                    Check(Find<System.Windows.Controls.Border>(codex).Count(b=>Equals(b.Tag,"quota-window"))==1&&
                        Find<TextBlock>(codex).Any(t=>t.Text==Ui.Pick("Данные устарели","Data is stale")),"missing horizon stays absent; actual stale timestamp preserved");
                    var missing=Find<Border>(codex).Single(b=>Equals(b.Tag,"quota-missing-window"));
                    var weekly=Find<Border>(codex).Single(b=>Equals(b.Tag,"quota-window"));
                    Check(missing.TranslatePoint(new Point(),codex).X<weekly.TranslatePoint(new Point(),codex).X&&
                        Find<TextBlock>(missing).Any(t=>t.Text=="—")&&!Find<TextBlock>(missing).Any(t=>t.Text.Contains("%"))&&
                        Find<TextBlock>(weekly).Any(t=>t.Text=="12%"),"missing 5-hour stays in left lane as unknown; actual weekly is always right, no fake percentage or reset");
                    usage.RenderLimits([asymmetric[0]],DateTime.Now,false);
                    Capture(shell,$"{lang}-portrait-usage-primary-only-150",true,1.5);
                    CheckUsageInk(shell,usage,[AiUsageProviders.Codex]);CheckCodexMeters(usage,1,0);
                    codex=Find<Border>(usage).Single(b=>Equals(b.Tag,AiUsageProviders.Codex));
                    missing=Find<Border>(codex).Single(b=>Equals(b.Tag,"quota-missing-window"));
                    var primary=Find<Border>(codex).Single(b=>Equals(b.Tag,"quota-window"));
                    Check(primary.TranslatePoint(new Point(),codex).X<missing.TranslatePoint(new Point(),codex).X&&
                        Find<TextBlock>(primary).Any(t=>t.Text=="0%")&&Find<TextBlock>(missing).Any(t=>t.Text=="—"),
                        "real zero stays in primary lane; missing weekly remains right and unknown");
                    usage.RenderProvider(AiUsageProviders.CodexSnapshot(false,[],null,false));
                    Capture(shell,$"{lang}-portrait-usage-absent-150",true,1.5);
                    CheckUsageInk(shell,usage,[]);
                    Check(!Find<System.Windows.Controls.Border>(usage).Any(b=>Equals(b.Tag,"quota-window")),"disconnected provider clears previous actual quota cells");
                    usage.RenderProvider(AiUsageProviders.CodexSnapshot(true,[],null,false));
                    Capture(shell,$"{lang}-portrait-usage-loading-150",true,1.5);CheckUsageInk(shell,usage,[]);
                    usage.RenderLimits(windows,null,false);
                    Capture(shell,$"{lang}-wide-usage-unknown-freshness-100",false,1);CheckUsageInk(shell,usage,[]);
                    usage.RenderLimits(windows,DateTime.Now,false);
                    // Separate, explicitly named multi-provider visual fixture: production only Codex has a source.
                    var future=new[]{AiUsageProviders.ClaudeInfo,AiUsageProviders.AntigravityInfo,AiUsageProviders.CursorInfo};
                    foreach(var descriptor in future)usage.RenderProvider(new(descriptor with{Capabilities=AiUsageCapability.QuotaWindows},AiUsageStatus.Ready,
                        [new(67,300,DateTimeOffset.Now.AddHours(2)),new(41,10080,DateTimeOffset.Now.AddDays(3))],DateTime.Now));
                    foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        Capture(shell,$"{lang}-wide-{edge.ToString().ToLowerInvariant()}-usage-fixture-all-four-100",false,1);
                        CheckUsageInk(shell,usage,[AiUsageProviders.Codex,AiUsageProviders.Claude,AiUsageProviders.Antigravity,AiUsageProviders.Cursor]);
                    }
                    foreach(var descriptor in future)usage.RenderProvider(new(descriptor,AiUsageStatus.NotConfigured,[],null));
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    shell.ShowCompactTab(CompactTab.Calendar,false);
                    Check(shell.Body.Background is SolidColorBrush blackUsage&&blackUsage.Color==Colors.Black,"leaving AI immediately clears outer distant lights");
                    var calendar=(AgendaPage)shell.CurrentWidget!;
                    calendar.RenderEntries([new Agenda.Entry(Guid.NewGuid(),DateTime.Today.AddHours(9),"Fixture agenda")]);
                    foreach(bool portrait in new[]{false,true}) foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-calendar-{dpi*100:0}",portrait,dpi);
                        CompareNav(navReference[(portrait,dpi)],CheckNav(shell,portrait,dpi,all:true));
                        var caption=Find<TextBlock>(calendar).Single(t=>t.Text=="Fixture agenda");Inside(shell,caption,"actual agenda title reachable");
                        var month=Find<MonthWidget>(calendar).Single();
                        Check(portrait?month.Visibility==Visibility.Collapsed&&Find<Button>(calendar).Any(b=>b.Name=="OpenFullMonth"&&b.Visibility==Visibility.Visible)&&calendar.Height<210:
                            month.Visibility==Visibility.Visible&&calendar.Height==282,"actual calendar responsive compact month or week selector");
                    }
                    Capture(shell,$"{lang}-portrait-calendar-before-dialog-150",true,1.5);
                    var fullMonth=Find<Button>(calendar).Single(b=>b.Name=="OpenFullMonth");fullMonth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Capture(shell,$"{lang}-portrait-calendar-dialog-150",true,1.5);
                    Check(calendar.IsDialogOpen&&Find<MonthWidget>(calendar).Count()==2,"actual full-month opens within native calendar modal");
                    shell.ShowCompactTab(CompactTab.Tools,false);Check(shell.CurrentWidget==calendar&&calendar.IsDialogOpen,"tab switch cannot dismiss inline calendar draft");
                    shell.Toggle();Check(shell.Expanded&&calendar.IsDialogOpen,"collapse cannot discard active inline calendar modal");
                    var monthDialog=Find<MonthWidget>(calendar).Single(m=>m.Visibility==Visibility.Visible);
                    var todayCell=Find<Button>(monthDialog).Single(b=>b.Tag is DateTime day&&day.Date==DateTime.Today);todayCell.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!calendar.IsDialogOpen&&calendar.SelectedDate==DateTime.Today,"choosing actual date closes only inline modal");
                    var timed=new Agenda.Entry(Guid.NewGuid(),DateTime.Today.AddHours(10),"Fixture timed event",DateTime.Today.AddHours(11));
                    var span=new Agenda.Entry(Guid.NewGuid(),DateTime.Today.AddDays(-1),"Fixture multiday",DateTime.Today.AddDays(2),true);
                    calendar.RenderEntries([timed,span]);
                    foreach(var calendarEdge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",calendarEdge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            Capture(shell,$"{lang}-{Layout(portrait)}-{calendarEdge.ToString().ToLowerInvariant()}-parallel-calendar-spans-{dpi*100:0}",portrait,dpi);
                            CheckNav(shell,portrait,dpi,all:true);
                            foreach(var title in new[]{timed.Title,span.Title})Inside(shell,Find<TextBlock>(calendar).Single(t=>t.Text==title),"actual calendar interval title");
                            if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-760)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-(calendarEdge==DockEdge.Top?330:354))<.2,"actual calendar approved 760x330 geometry");
                        }
                    }
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    Capture(shell,$"{lang}-wide-parallel-calendar-before-edit-100",false,1);
                    var eventAction=Find<Button>(calendar).Single(b=>Equals(b.Tag,timed.Id)&&b.Content is Grid);
                    eventAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Capture(shell,$"{lang}-wide-parallel-calendar-detail-100",false,1);
                    var editAction=Find<Button>(calendar).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==Ui.Pick("Редактировать событие","Edit event"));
                    editAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Capture(shell,$"{lang}-wide-parallel-calendar-edit-100",false,1);CheckCalendarEditorText(calendar);
                    Check(calendar.IsDialogOpen&&Find<System.Windows.Controls.TextBox>(calendar).Any(t=>t.Text==timed.Title),"actual edit form uses existing event data");
                    Capture(shell,$"{lang}-portrait-parallel-calendar-edit-150",true,1.5);CheckCalendarEditorText(calendar);
                    shell.CloseFromOutside();Check(!calendar.IsDialogOpen,"outside click cancels edit without storage mutation");
                    calendar.Edit();Capture(shell,$"{lang}-portrait-parallel-calendar-add-150",true,1.5);
                    Check(calendar.IsDialogOpen&&Find<System.Windows.Controls.TextBox>(calendar).Any(t=>t.Text.Length==0),"actual add form remains distinct from edit");CheckCalendarEditorText(calendar);
                    foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-calendar-input-{dpi*100:0}",true,dpi);
                        CheckCalendarEditorText(calendar);
                    }
                    Check(calendar.TryCloseDialog(),"explicit cancellation leaves calendar accessible");
                    CheckCalendarPickersShell(shell,calendar,lang);
                    shell.ShowCompactTab(CompactTab.Tools,false);
                    Check(shell.Tools.DevicesButton.Visibility==Visibility.Collapsed&&shell.Tools.DisplayButton.Visibility==Visibility.Collapsed&&shell.Tools.SettingsButton.Visibility==Visibility.Collapsed,
                        "actual Tools route hides redundant timer shortcuts");
                    CheckParallelToolsShell(shell,lang,p,folder.FullName);
                    CheckParallelUtilityRoutes(shell,lang);
                    CheckParallelDictationShell(shell,lang);
                    CheckDictationNavigationShell(shell,lang,p);
                    CheckParallelNotesShell(shell,lang,folder.FullName);
                    CheckParallelCleanLink(shell,lang);
                    CheckParallelRecordingShell(shell,lang,p);
                    // Approved single-row 440×180 idle / 440×200 active.
                    // All configured sections remain reachable via native overflow.
                    Fold(shell);shell.OpenCollapsedSection(CompactTab.Player);
                    Check(shell.CurrentWidget is Viewbox&&shell.Player.NoSession&&shell.Player.Height==158,"actual route uses approved compact idle Player");
                    var playerNav=new Dictionary<(DockEdge,bool,double),Point[]>();
                    foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            string edgeName=edge==DockEdge.Top?"":edge.ToString().ToLowerInvariant()+"-";
                            Capture(shell,$"{lang}-{Layout(portrait)}-{edgeName}player-idle-{dpi*100:0}",portrait,dpi);
                            playerNav[(edge,portrait,dpi)]=CheckPlayerNav(shell,portrait,dpi);
                            CheckPlayerLayout(shell,false);
                        }
                    }
                    var cover=new DrawingGroup();
                    using(var dc=cover.Open())
                    {
                        dc.DrawRoundedRectangle(new LinearGradientBrush(System.Windows.Media.Color.FromRgb(41,36,77),System.Windows.Media.Color.FromRgb(210,144,122),90),null,new Rect(0,0,60,60),6,6);
                        dc.DrawEllipse(Oled.BrushFrom("#F1D4AA"),null,new Point(38,33),10,10);
                        dc.DrawGeometry(Oled.BrushFrom("#313852"),null,Geometry.Parse("M0 43 L16 29 L36 48 L48 39 L60 48 V60 H0 Z"));
                    }
                    cover.Freeze();var artwork=new DrawingImage(cover);
                    var meter=new Meter();meter.UpdateBands(new float[]{.35f,.7f,.5f,.9f,.4f});shell.Player.Meter.Content=meter;
                    var playing=new Track(Source:Ui.Pick("Браузер","Browser"),Title:Ui.Pick("Северный ветер","Northern wind"),Artist:Ui.Pick("Мира","Mira"),Art:artwork,
                        Playing:true,Previous:true,Toggle:true,Next:true,Seek:true,Position:84,End:236,Stamp:System.Diagnostics.Stopwatch.GetTimestamp(),SessionId:7);
                    shell.Player.Display(playing);
                    foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            string edgeName=edge==DockEdge.Top?"":edge.ToString().ToLowerInvariant()+"-";
                            Capture(shell,$"{lang}-{Layout(portrait)}-{edgeName}player-active-{dpi*100:0}",portrait,dpi);
                            CompareNav(playerNav[(edge,portrait,dpi)],CheckPlayerNav(shell,portrait,dpi));
                            CheckPlayerLayout(shell,true);
                        }
                    }
                    foreach(var (state,track) in new[]{("paused",playing with{Playing=false}),("long-title",playing with{Art=null,Title=Ui.Pick(
                        "Очень длинное название музыкальной композиции для проверки границ интерфейса","An exceptionally long track title that must stay within the metadata lane")})})
                    {
                        shell.Player.Display(track);
                        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                        {
                            shell.SetDock(new DockPosition("Synthetic",edge,true));
                            foreach(bool portrait in new[]{false,true})
                            {
                                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-player-{state}-150",portrait,1.5);
                                CompareNav(playerNav[(edge,portrait,1.5)],CheckPlayerNav(shell,portrait,1.5));
                                CheckPlayerLayout(shell,true);
                                Check(shell.Player.Meter.Visibility==(track.Playing?Visibility.Visible:Visibility.Collapsed)&&
                                    shell.Player.Title.Text==track.Title&&Equals(shell.Player.Title.ToolTip,track.Title),"playing/paused and long title remain honest with stable geometry");
                            }
                        }
                    }
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    Capture(shell,$"{lang}-wide-player-overflow-100",false,1);
                    var overflow=Field<Button>(shell,"compactOverflow");
                    CaptureOverflowMenu(overflow.ContextMenu!,lang);
                    var calendarItem=overflow.ContextMenu!.Items.OfType<MenuItem>().Single(i=>Equals(i.Tag,CompactTab.Calendar));
                    calendarItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Check(shell.SelectedTab==CompactTab.Calendar&&shell.CurrentWidget is AgendaPage,"actual overflow menu item navigates to existing section");
                    shell.ShowCompactTab(CompactTab.Player,false);
                    double active=Target(shell,"height");
                    shell.Player.Display(new Track());
                    Check(Math.Abs(Target(shell,"height")-active+18)<.1,"closing media shrinks same actual shell to approved idle exactly 18 DIP");
                    Fold(shell);
                    var hidden=p with{SectionHiddenTabs=1<<(int)CompactTab.Weather,LastSection=CompactTab.System,City="Fixture city"};
                    shell.Configure(hidden);
                    SetProperty(shell.Feeds,"Weather",forecast);SetProperty(shell.Feeds,"ForecastTime",DateTime.Now);
                    shell.OpenCollapsedSection(CompactTab.Weather);
                    Check(shell.SelectedTab==CompactTab.Weather&&shell.CurrentWidget is WeatherPage,"hidden widget opens actual Weather route");
                    var weatherPage=(WeatherPage)shell.CurrentWidget!;weatherPage.Render(forecast);
                    foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-weather-explicit-{dpi*100:0}",portrait,dpi);
                        CheckNav(shell,portrait,dpi,all:false);
                        Check(Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Weather].Visibility==Visibility.Collapsed,
                            "hidden weather never adds a navigation item");
                        Inside(shell,Field<TextBlock>(shell,"compactContextLabel"),"hidden route context label");
                    }
                    // The preceding hidden-route checks preserve user routing.
                    // The approved visual comparison uses Weather visible and active.
                    shell.Configure(hidden with{SectionHiddenTabs=0});shell.ShowCompactTab(CompactTab.Weather,false,remember:false);
                    weatherPage=(WeatherPage)shell.CurrentWidget!;
                    CheckParallelWeather(shell,weatherPage,forecast with{Code=2},lang);
                    shell.Configure(hidden);
                    Fold(shell);shell.Toggle();Check(shell.SelectedTab==CompactTab.System,"next implicit expansion uses saved System, not hidden Weather");
                    Check(shell.Body.Background is SolidColorBrush black&&black.Color==Colors.Black,"weather distant light is removed on route/close");
                    Fold(shell);
                    SetProperty(shell.Feeds,"CodexInstalled",false);SetProperty(shell.Feeds,"Limits",Array.Empty<CodexLimits.Window>());
                    shell.Configure(p with{StartupSection=CompactTab.Codex});
                    shell.Toggle();
                    Check(shell.CurrentWidget is PerformancePage&&shell.SelectedTab==CompactTab.System,"installed/unavailable fallback opens System, not empty Codex");
                    var system=(PerformancePage)shell.CurrentWidget!;
                    Check(system.IsParallel&&Enumerable.Range(0,3).All(i=>system.MetricValue(i)=="—"&&system.PointCount(i)==0),"empty Parallel system is unknown, not fake zero or history");
                    Capture(shell,$"{lang}-wide-parallel-system-empty-100",false,1);
                    for(int i=0;i<60;i++) shell.Feeds.RecordMetrics(new(24+i%11,51+i%7,32+i%15,null));
                    system.Render();
                    for(int j=0;j<16;j++) system.RenderDetails(new MonitorDetails.Snapshot(8UL<<30,16UL<<30,1048576+j*1000,220000+j*1000,210L<<30,480L<<30,[22,35,7,46,15,66,34,19],
                        Enumerable.Range(1,8).Select(i=>new MonitorDetails.App(i==1?"Fixture exceptionally long process name that must never cover CPU or memory":$"Fixture app {i}",i==1?100.0:12.0-i,i==1?132499741184L:500000000-i*22000000)).ToArray(),3UL<<30,
                        ProcessesAt:DateTimeOffset.Now,VramTotal:16UL<<30));
                    foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-system-fallback-{dpi*100:0}",portrait,dpi);
                        CheckNav(shell,portrait,dpi,all:false);
                        Check(system.Stacked==PerformancePage.NeedsStack(system.ActualWidth),"System uses full-width stacked layout only on narrow displays");
                        CheckProcessColumns(system);CheckParallelSystemLayout(shell,system);
                        var firstProcess=Find<System.Windows.Controls.RadioButton>(system).First(b=>b.Tag?.ToString()?.StartsWith("Fixture exceptionally")==true);
                        Check(Find<TextBlock>(firstProcess).Any(t=>Equals(t.Tag,"process-cpu")&&t.Text==(lang=="en"?"100.0%":"100,0%"))&&Find<TextBlock>(firstProcess).Any(t=>Equals(t.Tag,"process-ram")&&t.Text==(lang=="en"?"123.4 GB":"123,4 GB")),
                            "actual process CPU and RAM values use displayed UI locale");
                        if(system.Stacked)
                        {
                            var left=Field<StackPanel>(system,"left");var right=Field<DockPanel>(system,"right");
                            var scroll=system.ResponsiveScroll!;
                            Check(left.ActualWidth>=scroll.ViewportWidth-2&&right.ActualWidth>=scroll.ViewportWidth-2&&
                                scroll.ScrollableHeight>1,"metrics and real process list use full viewport with intentional scroll");
                            foreach(var text in Find<TextBlock>(left).Concat(Find<TextBlock>(right).Where(t=>t.Text==Ui.Pick("Приложения","Apps"))))
                            {
                                if(string.IsNullOrEmpty(text.Text)||text.Visibility!=Visibility.Visible)continue;
                                var formatted=new FormattedText(text.Text,System.Globalization.CultureInfo.CurrentUICulture,
                                    System.Windows.FlowDirection.LeftToRight,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),
                                    text.FontSize,System.Windows.Media.Brushes.White,VisualTreeHelper.GetDpi(text).PixelsPerDip);
                                if(text.TextWrapping==TextWrapping.Wrap)
                                { formatted.MaxTextWidth=Math.Max(1,text.ActualWidth); Check(text.ActualHeight>=formatted.Height-1.6,"wrapped metric text readable: "+text.Text); }
                                else Check(text.ActualWidth>=formatted.WidthIncludingTrailingWhitespace-1.6,"unclipped metric text: "+text.Text);
                            }
                            scroll.ScrollToEnd();shell.Body.UpdateLayout();
                            Check(scroll.VerticalOffset>1,"one scrolling surface reaches process list");
                            var last=Find<System.Windows.Controls.RadioButton>(right).Last();
                            Inside(shell,last,"last process selectable in narrow System");
                            Capture(shell,$"{lang}-{Layout(portrait)}-system-apps-{dpi*100:0}",portrait,dpi);
                            scroll.ScrollToTop();shell.Body.UpdateLayout();
                        }
                    }
                    foreach(var edge in new[]{DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-system-{dpi*100:0}",portrait,dpi);
                            CheckNav(shell,portrait,dpi,all:true);CheckProcessColumns(system);CheckParallelSystemLayout(shell,system);
                        }
                    }
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    var known=shell.Feeds.MonitorSnapshot!;
                    Find<Button>(system).Single(b=>Equals(b.Tag,"ram-sort")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var selected=Find<System.Windows.Controls.RadioButton>(system).First(b=>Equals(b.Tag,known.Apps[0].Name));
                    selected.IsChecked=true;
                    Capture(shell,$"{lang}-wide-parallel-system-selected-150",false,1.5);
                    Check(system.SortMemory&&system.SelectedApp==known.Apps[0].Name&&system.SelectionText.Contains("CPU")&&
                        selected.Background is SolidColorBrush selectedInk&&selectedInk.Color==((SolidColorBrush)WinNotch.Widgets.Parallel.Selected).Color,
                        "actual RAM sort and exclusive process selection retain real details, not animated geometry");
                    shell.Feeds.RecordMetrics(new(24,null,51,null));system.Render();
                    system.RenderDetails(known with{Vram=null,VramTotal=null});
                    Capture(shell,$"{lang}-wide-parallel-system-gpu-unavailable-150",false,1.5);
                    Check(system.MetricValue(1)=="—"&&system.PointCount(1)==0&&Field<TextBlock>(system,"vram").Text=="—"&&
                        system.PointCount(0)>0&&system.PointCount(2)>0,"missing GPU/VRAM never becomes 0%; other two real histories remain");
                    shell.Feeds.RecordMetrics(new(0,0,0,null));system.Render();
                    system.RenderDetails(known with{Vram=0,UsedRam=0,DiskUsed=0,Download=0,Upload=0});
                    Capture(shell,$"{lang}-wide-parallel-system-zero-150",false,1.5);
                    Check(Enumerable.Range(0,3).All(i=>system.MetricValue(i)=="0%")&&Field<TextBlock>(system,"vram").Text.StartsWith("0 /"),
                        "real zero reports numeric zero and actual capacity, distinct from unknown");
                    shell.Feeds.RecordMetrics(new(28,55,48,null));system.Render();system.RenderDetails(known);
                    system.SelectSort(false);system.SelectApp(null);
                    Capture(shell,$"{lang}-wide-1080-process-100",false,1,1080);
                    CheckProcessColumns(system);
                    CheckImpulsePalette(shell,p,lang,folder.FullName);
                    CheckParallelInbox(shell,lang);
                    CheckParallelSound(shell,lang,folder.FullName);
                    CheckParallelSonyDetails(shell,lang,folder.FullName);
                    CheckParallelDisplaysShell(shell,lang,p);
                    CheckParallelSettings(shell,lang,p);
                    CheckAutoSettingsShell(shell,lang,p,folder.FullName);
                    CheckSettingsDestinations(shell,lang,p,folder.FullName);
                    CheckParallelDevices(shell,lang);
                    Fold(shell);
                    // The compact screenshots use the real reading graph and only synthetic sources.
                    var readings=new Readings(shell.Feeds){Height=30,VerticalAlignment=VerticalAlignment.Top};
                    typeof(Capsule).GetField("readings",Hidden)!.SetValue(shell,readings);shell.Body.Children.Insert(0,readings);
                    SetProperty(shell.Feeds,"CodexInstalled",true);SetProperty(shell.Feeds,"Limits",windows);SetProperty(shell.Feeds,"Weather",forecast);
                    shell.Feeds.RecordDeviceCharges([new("fixture-critical","Fixture critical",4,1),new("fixture-low","Fixture low",12,2)]);
                    SetProperty(shell.Tools,"Active",true);shell.LiveTime.Text="25:00";shell.LiveIcon.Text="\uE916";
                    shell.Playing=true;shell.Caption.Text=Ui.Pick("Северный ветер","Northern wind");
                    shell.MiniCover.ImageSource=artwork;
                    foreach(var density in Enum.GetValues<CollapsedDensity>())
                    {
                        shell.Configure(p with { Density=density,Strip=StripWidgets.Codex|StripWidgets.Player|StripWidgets.Timer|StripWidgets.Clock|StripWidgets.Devices,
                            CollapsedQuotaReset=false });
                        readings.Update();
                        foreach(double dpi in new[]{1d,1.25,1.5})
                        {
                            Capture(shell,$"{lang}-collapsed-{density.ToString().ToLowerInvariant()}-{dpi*100:0}",false,dpi);
                            Check(shell.Live.Visibility==Visibility.Visible&&readings.VisibleBatteryAlerts==2,"timer and actual alerts remain in "+density);
                            Check(Math.Abs(Target(shell,"height")-32)<.01,"Parallel top collapsed is exactly 32 DIP at every density");
                            Check(Field<QuotaPair>(readings,"pair").Visibility==Visibility.Visible&&
                                ((TextBlock)Field<QuotaPair>(readings,"pair").Children[2]).Text=="54%","collapsed value is minimum known horizon, not arbitrary 5-hour");
                            CheckCollapsedQuotaInk(shell,Field<QuotaPair>(readings,"pair"),2,0);
                            CheckAlerts(shell,Field<StackPanel>(readings,"batteries"));

                        }
                    }
                    foreach(var edge in new[]{DockEdge.Left,DockEdge.Right})
                    {
                        shell.SetDock(new DockPosition("Synthetic",edge,true));
                        foreach(var density in Enum.GetValues<CollapsedDensity>())
                        {
                            shell.Configure(p with{Density=density,Strip=StripWidgets.Codex|StripWidgets.Player|StripWidgets.Timer|StripWidgets.Clock|StripWidgets.Devices,CollapsedQuotaReset=false});
                            readings.Update();
                            foreach(double dpi in new[]{1d,1.25,1.5})
                            {
                                Capture(shell,$"{lang}-{edge.ToString().ToLowerInvariant()}-collapsed-{density.ToString().ToLowerInvariant()}-{dpi*100:0}",false,dpi);
                                Check(Math.Abs(Target(shell,"height")-CollapsedLayout.SideDepth(density))<.01&&
                                    Field<QuotaPair>(readings,"sidePair").Visibility==Visibility.Visible&&
                                    Field<TextBlock>(readings,"sideTimer").Visibility==Visibility.Visible&&readings.VisibleBatteryAlerts==2,
                                    $"actual {edge} {density} has exact thickness, upright quota/timer and alerts");
                                CheckCollapsedQuotaInk(shell,Field<QuotaPair>(readings,"sidePair"),2,0);
                                CheckAlerts(shell,Field<StackPanel>(readings,"sideBatteries"));
                            }
                        }
                    }
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    SetProperty(shell.Feeds,"Limits",asymmetric);readings.Update();
                    Capture(shell,$"{lang}-collapsed-critical-150",false,1.5);CheckCollapsedQuotaInk(shell,Field<QuotaPair>(readings,"pair"),0,2);
                    SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{windows[1]});readings.Update();
                    Capture(shell,$"{lang}-collapsed-partial-150",false,1.5);CheckCollapsedQuotaInk(shell,Field<QuotaPair>(readings,"pair"),1,0);
                    SetProperty(shell.Tools,"Active",false);
                }
                finally{shell.Tools.Dispose();shell.StopFeeds();shell.Close();}
            }
        }
        finally{folder.Delete(true);}
    }

    static void CaptureOverflowMenu(System.Windows.Controls.ContextMenu menu,string lang)
    {
        // Native detached context-menu template only: no popup HWND shown,
        // no simulated physical click or keyboard takeover.
        menu.ApplyTemplate();menu.Measure(new Size(220,double.PositiveInfinity));
        var size=menu.DesiredSize;
        menu.Arrange(new Rect(0,0,Math.Max(1,size.Width),Math.Max(1,size.Height)));menu.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(Math.Max(1,menu.ActualWidth)),(int)Math.Ceiling(Math.Max(1,menu.ActualHeight)),96,96,PixelFormats.Pbgra32);
        bitmap.Render(menu);
        byte[] pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
        Check(Enumerable.Range(0,pixels.Length/4).Any(i=>pixels[4*i+3]>64&&(pixels[4*i]+pixels[4*i+1]+pixels[4*i+2])>200),
            "actual native overflow menu renders accessible labeled rows while detached");
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create("artifacts/section-player-"+lang+"-overflow-menu-100.png");png.Save(output);
    }

    static void CheckParallelInbox(Capsule shell,string lang)
    {
        shell.ShowCompactTab(CompactTab.Notifications,false,remember:false);
        var page=(InboxPage)shell.CurrentWidget!;
        var now=DateTimeOffset.Now;var first=new NotificationInbox.Entry("WinNotch", "Synthetic timer event","",now.AddMinutes(-2));
        var second=new NotificationInbox.Entry("WinNotch","Synthetic battery event","",now.AddMinutes(-12));
        var third=new NotificationInbox.Entry("Fixture source","Synthetic event with details", "A real supplied test body; no Windows notification feed was accessed.",now.AddMinutes(-1));
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                page.RenderSnapshot([first,second],false,false,"fixture-unavailable",now);
                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-inbox-local-{dpi*100:0}",portrait,dpi);
                CheckPlayerNav(shell,portrait,dpi,CompactTab.Notifications);
                var list=Find<System.Windows.Controls.ListBox>(page).Single();
                Check(list.Items.Count==2&&list.ActualWidth>=page.ActualWidth-24&&page.SelectedEntry!=null,
                    "actual local-only inbox uses full feed width, without fake permission actions");
                if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-(edge==DockEdge.Top?250:274))<.2,"actual roomy Inbox uses 620x250 Parallel shape");
                page.RenderSnapshot([third,first,second],true,true,"fixture-connected",now);
                list.SelectedItem=list.Items.OfType<System.Windows.Controls.ListBoxItem>().Single(i=>Equals(i.Tag,third));
                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-inbox-detail-{dpi*100:0}",portrait,dpi);
                Check(page.SelectedEntry==third&&Find<TextBlock>(page).Any(t=>t.Text==third.Body),"actual selected event shows only supplied detail");
                if(portrait&&dpi==1.5)Check(Field<ScrollViewer>(page,"detailScroll").ScrollableHeight<=1,"roomy narrow display fits actual detail without unnecessary clipping");
            }
        }
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        page.RenderSnapshot([],false,false,"fixture-unavailable",now);
        Capture(shell,$"{lang}-wide-parallel-inbox-empty-100",false,1);
        Check(page.SelectedEntry==null,"actual empty inbox has no synthetic event or selection");
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
    }


    static void AwaitFixture(Task task)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&clock.Elapsed<TimeSpan.FromSeconds(8))
        {
            var frame=new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!task.IsCompleted)throw new TimeoutException("native fixture timed out");
        task.GetAwaiter().GetResult();
    }

    internal static void RunRecording()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-recording-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();CheckParallelRecordingShell(shell,en?"en":"ru",p);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    static void CheckParallelRecordingShell(Capsule shell,string lang,Preferences preferences)
    {
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var displays=new CaptureSource[]{new((nint)1,null,Ui.Pick("Монитор 1","Display 1"),"2560 × 1440","synthetic-display-1"),
            new((nint)2,null,Ui.Pick("Монитор 2","Display 2"),"1080 × 1920","synthetic-display-2")};
        var windows=new CaptureSource[]{new((nint)3,42,Ui.Pick("Синтетическое длинное название окна редактора","Synthetic long editor window title"),"Editor","synthetic-window-1")};
        var opts=preferences with{VideoHeight=1440,VideoFps=24,VideoMbps=37,RecordSystem=false,RecordMic=true};
        int routeCalls=0,opens=0,starts=0;RecordingPlan? actualPlan=null;CaptureSource? exactTarget=null;
        TaskCompletionSource<ConfirmedRecordingSource>? pending=null;
        var operation=new RecordingSourceOperations(
            monitor=>Task.FromResult<IReadOnlyList<CaptureSource>>(monitor?displays:windows),
            target=>{opens++;exactTarget=target;return pending?.Task??Task.FromResult(new ConfirmedRecordingSource((plan,begin)=>begin(null!,plan)));},false);
        RecordingSetup Create()
        {
            var setup=new RecordingSetup(opts,true,operation);
            setup.Start+=(item,system,mic,height,fps,mbps)=>
            {
                Check(item==null,"only synthetic sentinel reached test-only subscriber");
                starts++;actualPlan=new RecordingPlan(system,mic,height,fps,mbps);
            };
            return setup;
        }
        void ToolRequest(){routeCalls++;shell.OpenRecordingSetup(Create());}
        try
        {
            shell.ShowCompactTab(CompactTab.Tools,false);shell.RecordRequested+=ToolRequest;
            Capture(shell,$"{lang}-wide-top-parallel-recording-origin-100",false,1);
            var shortcut=Find<Button>(shell.Tools).Single(b=>Equals(b.Tag,PinnedUtility.Recording)&&b.Visibility==Visibility.Visible);
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var setup=(RecordingSetup)shell.PageScroll.Content;var picker=setup.SourcePicker!;
            Check(routeCalls==1&&setup.ParallelPresentation&&shell.PageOpen&&shell.SelectedTab==CompactTab.Tools,"real recording utility button invokes native contextual setup");
            AwaitFixture(picker.LoadParallelAsync(true));
            Button Named(string value)=>Find<Button>(picker).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==value);
            var start=Field<Button>(setup,"startParallel");
            Check(!start.IsEnabled&&opens==0&&starts==0,"actual setup loads honest source metadata without opening capture");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));Capture(shell,$"{lang}-wide-top-parallel-recording-unselected-100",false,1);
            Named(displays[0].Name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(start.IsEnabled&&picker.SelectedSource==displays[0]&&opens==0,"actual source click only selects, never starts capture");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-recording-setup-{dpi*100:0}",portrait,dpi);
                    CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);Inside(shell,start,"real start recording action");
                    Inside(shell,setup.BackAction!,"actual contextual Back without duplicate header");
                    Inside(shell,Named(displays[0].Name),"actual selected display tile");
                    Check(picker.SelectedSource==displays[0]&&setup.CurrentPlan==new RecordingPlan(false,true,1440,24,37)&&starts==0,
                        "actual reflow preserves exact source and immutable requested options; no capture");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2,"approved recording setup width");
                }
            }
            AwaitFixture(picker.LoadParallelAsync(false));Check(!start.IsEnabled,"actual source mode switch requires new deliberate selection");
            Named(windows[0].Name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));Capture(shell,$"{lang}-portrait-right-parallel-recording-window-150",true,1.5);
            Inside(shell,start,"long window-title source leaves actual Start visible");
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var request=setup.RequestParallelRecordingAsync();
            Check(!start.IsEnabled&&opens==1&&ReferenceEquals(exactTarget,windows[0])&&starts==0,"actual explicit Start checks precisely selected source, no early Start");
            Capture(shell,$"{lang}-portrait-right-parallel-recording-opening-150",true,1.5);
            AwaitFixture(setup.RequestParallelRecordingAsync());Check(opens==1,"duplicate Start while pending is refused");
            pending.SetResult(new ConfirmedRecordingSource((plan,begin)=>begin(null!,plan)));AwaitFixture(request);pending=null;
            Check(starts==1&&actualPlan==new RecordingPlan(false,true,1440,24,37),"verified one-shot Start delivers exact draft to test-only callback");
            setup.BackAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(shell.SelectedTab==CompactTab.Tools&&!shell.PageOpen,"actual contextual Back restores Tools");
            AwaitFixture(setup.RequestParallelRecordingAsync());Check(starts==1&&opens==1,"closed setup cannot initiate later capture");
            shell.ShowCompactTab(CompactTab.System,false);var second=Create();shell.OpenRecordingSetup(second);
            Check(shell.SelectedTab==CompactTab.Tools&&ReferenceEquals(shell.PageScroll.Content,second),"tray entry from another section routes to real Tools setup");
            picker=second.SourcePicker!;AwaitFixture(picker.LoadParallelAsync(true));Named(displays[1].Name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var late=second.RequestParallelRecordingAsync();
            shell.ShowCompactTab(CompactTab.Player,false);
            Check(!shell.PageOpen&&shell.SelectedTab==CompactTab.Player,"leaving source selection closes it without capture");
            pending.SetResult(new ConfirmedRecordingSource((plan,begin)=>begin(null!,plan)));AwaitFixture(late);pending=null;
            Check(starts==1&&opens==2&&!picker.CanConfirm,"late result for retired selection never reaches actual Start callback");
            Fold(shell);var third=Create();shell.OpenRecordingSetup(third);
            Check(shell.Expanded&&shell.SelectedTab==CompactTab.Tools&&ReferenceEquals(shell.PageScroll.Content,third),"collapsed tray entry opens real Tools setup");
            picker=third.SourcePicker!;AwaitFixture(picker.LoadParallelAsync(true));Named(displays[0].Name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var rejected=third.RequestParallelRecordingAsync();
            pending.SetException(new IOException("Synthetic source unavailable"));AwaitFixture(rejected);pending=null;
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));Capture(shell,$"{lang}-wide-top-parallel-recording-source-error-100",false,1);
            Check(picker.PresentationState==SourceChooser.SourceState.Unavailable&&!picker.CanConfirm&&starts==1,"source failure truthfully blocks capture and preserves explicit refresh");
            shell.ClosePage();
        }
        finally
        {
            shell.RecordRequested-=ToolRequest;if(shell.PageOpen)shell.ClosePage();
            shell.ShowCompactTab(CompactTab.Tools,false,remember:false);
            System.Threading.SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    static void CheckParallelCleanLink(Capsule shell,string lang)
    {
        var ctx=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            const string original="https://example.test/article?q=tools&utm_source=newsletter&fbclid=z#details";
            const string cleaned="https://example.test/article?q=tools#details";
            string? pasteValue=original;var copies=new List<string>();int pastes=0;bool failCopy=false;
            TaskCompletionSource<string?>? pastePending=null;TaskCompletionSource? copyPending=null;
            var ops=new ParallelLinkOperations(()=>{pastes++;return pastePending?.Task??Task.FromResult<string?>(pasteValue);},
                value=>{copies.Add(value);return failCopy?Task.FromException(new IOException("fixture clipboard blocked")):copyPending?.Task??Task.CompletedTask;});
            shell.Tools.Toolbox.ShowLink(operations:ops);
            var view=(ParallelCleanLinkPage)shell.PageScroll.Content;
            Check(shell.PageOpen&&pastes==0&&copies.Count==0&&!view.CopyButton.IsEnabled&&view.Result.Visibility==Visibility.Collapsed,"opening native Clean Link is local and never reads/writes clipboard automatically");
            void Matrix(string state,bool result)
            {
                foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                {
                    shell.SetDock(new DockPosition("Synthetic",edge,true));
                    foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-link-{state}-{dpi*100:0}",portrait,dpi);
                        CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);
                        Inside(shell,view.Input,"actual local URL input");
                        Inside(shell,view.PasteButton,"explicit paste control");Inside(shell,view.CopyButton,"explicit clean URL copy");
                        if(result)Inside(shell,view.Result,"complete actual transformed URL");
                        foreach(var text in result?new[]{view.Input,view.Result}:new[]{view.Input})
                        {
                            text.ApplyTemplate();var viewport=(ScrollViewer)text.Template.FindName("PART_ContentHost",text)!;
                            Check(viewport.ViewportHeight>=12&&viewport.ScrollableHeight<1,"ordinary URL text fully wraps within measured field; no phantom scroll or clipped line");
                        }
                        if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-520)<.2,"actual nominal Clean Link width");
                    }
                }
            }
            Matrix("empty",false);
            view.Input.Text="not a URL";Check(!view.CopyButton.IsEnabled&&view.Status.Foreground==Parallel.Danger,"invalid URL shows truthful error, Copy disabled");
            Capture(shell,$"{lang}-portrait-right-parallel-link-invalid-150",true,1.5);
            var paste=view.PasteAsync();AwaitFixture(paste);
            Check(paste.Result&&pastes==1&&view.Input.Text==original&&view.Result.Text==cleaned&&copies.Count==0&&view.CopyButton.IsEnabled,"explicit Paste runs actual transformer preserving query and fragment, no implicit Copy");
            Matrix("cleaned",true);
            string longKeep=new string('x',600);view.Input.Text="https://example.test/article?keep="+longKeep+"&utm_source=mail#details";
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-link-long-150",true,1.5);
                var actualInput=(ScrollViewer)view.Input.Template.FindName("PART_ContentHost",view.Input)!;
                Check(actualInput.ScrollableHeight>0&&view.Input.ActualHeight<=79&&view.Result.Text=="https://example.test/article?keep="+longKeep+"#details","long URL uses deliberate bounded inner scroll, exact full transformed value retained");
                Inside(shell,view.CopyButton,"long URL copy remains reachable");
            }
            view.Input.Text=original;
            var copy=view.CopyAsync();AwaitFixture(copy);
            Check(copy.Result&&copies.SequenceEqual(new[]{cleaned})&&view.Status.Foreground==Parallel.Positive,"explicit Copy sends only exact transformed URL and confirmed status");
            view.Input.Text=cleaned;
            Check(view.Result.Text==cleaned&&view.Status.Foreground==Parallel.Muted&&view.CopyButton.IsEnabled,"valid unchanged URL honest no-tracking state");
            pastePending=new TaskCompletionSource<string?>();var late=view.PasteAsync();view.Input.Text="https://example.test/other?keep=1";
            pastePending.SetResult(original);AwaitFixture(late);pastePending=null;
            Check(!late.Result&&view.Input.Text=="https://example.test/other?keep=1","late paste cannot overwrite a newer input");
            pasteValue=new string('x',8193);var over=view.PasteAsync();AwaitFixture(over);
            Check(!over.Result&&view.Input.Text=="https://example.test/other?keep=1","oversized paste refuses rather than truncating a destination");
            copyPending=new TaskCompletionSource();var lateCopy=view.CopyAsync();Check(!view.CopyButton.IsEnabled,"in-flight Copy prevents duplicate");
            view.Input.Text="ftp://example.test/file";copyPending.SetResult();AwaitFixture(lateCopy);copyPending=null;
            Check(lateCopy.Result&&!view.CopyButton.IsEnabled&&view.Status.Foreground==Parallel.Danger&&copies.Last()=="https://example.test/other?keep=1","completed earlier explicit copy doesn't claim new invalid input is copied");
            view.Input.Text=original;failCopy=true;var rejected=view.CopyAsync();AwaitFixture(rejected);
            Check(!rejected.Result&&view.CopyButton.IsEnabled&&view.Status.Foreground==Parallel.Danger,"clipboard failure allows explicit retry without false success");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));Capture(shell,$"{lang}-wide-top-parallel-link-copy-failure-100",false,1);
            shell.ClosePage();Check(shell.CurrentWidget==shell.Tools,"native Clean Link Back restores actual utility workspace");
            var closed=view.CopyAsync();AwaitFixture(closed);Check(!closed.Result,"closed tool rejects late or new clipboard actions");
        }
        finally{if(shell.PageOpen)shell.ClosePage();System.Threading.SynchronizationContext.SetSynchronizationContext(ctx);}
    }

    static void CheckParallelNotesShell(Capsule shell,string lang,string folder)
    {
        var path=Path.Combine(folder,"fixture-parallel-notes-"+lang+".json");
        var first="Fixture project note\nOriginal content.";
        var second="Fixture daily note\nKeep this independent.";
        NoteBook.Write(path,[first,second,""]);
        var savedContext=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            NoteBook Open()
            {
                shell.Tools.Toolbox.ShowNotes(path);var note=(NoteBook)shell.PageScroll.Content;
                note.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                AwaitFixture(WinNotch.Voice.LocalNoteStore.Flush());
                var frame=new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                return note;
            }
            var book=Open();var index=Field<System.Windows.Controls.ListBox>(book,"index");var editor=Field<System.Windows.Controls.TextBox>(book,"editor");
            Check(shell.PageOpen&&book.ParallelPresentation&&book.BackAction!=null&&index.Items.Count==3&&editor.Text==first,
                "actual Notes route opens legacy string entries and explicit blank without metadata fabrication");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-notes-{dpi*100:0}",portrait,dpi);
                    CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);
                    Inside(shell,book.BackAction!,"contextual Back to Tools in Notes header");
                    Inside(shell,index,"actual Notes index viewport");Inside(shell,editor,"actual editable text viewport");
                    Check(book.NarrowParallel==(book.ActualWidth<420)&&editor.IsEnabled&&editor.VerticalScrollBarVisibility==ScrollBarVisibility.Auto&&editor.Text==first,
                        "responsive Notes preserves same real selected editor without clipping");
                    Check(shell.Page.RowDefinitions[0].Height.Value==0&&shell.PageScroll.ScrollableHeight<1,"one Notes header and no redundant outer scroll");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2,"actual nominal Notes width");
                }
            }
            var remove=Field<Button>(book,"remove");remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Capture(shell,$"{lang}-portrait-right-parallel-notes-delete-confirm-150",true,1.5);
            Check(book.DeleteConfirmationOpen&&index.Items.Count==3,"actual note deletion requires explicit second confirmation");
            shell.CloseFromOutside();Check(shell.PageOpen&&!book.DeleteConfirmationOpen&&index.Items.Count==3,"outside cancels Notes confirmation without changing legacy entries");
            editor.Text=first+"\nFixture edited before close.";
            book.BackAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AwaitFixture(WinNotch.Voice.LocalNoteStore.Flush());
            Check(!shell.PageOpen&&ReferenceEquals(shell.CurrentWidget,shell.Tools)&&NoteBook.Read(path,path+".legacy")[0].EndsWith("Fixture edited before close."),
                "actual Back flushes latest edit in synthetic legacy storage");
            var reopened=Open();var fresh=Field<System.Windows.Controls.TextBox>(reopened,"editor");
            Capture(shell,$"{lang}-wide-top-parallel-notes-reopened-100",false,1);
            Check(fresh.Text.EndsWith("Fixture edited before close.")&&Field<System.Windows.Controls.ListBox>(reopened,"index").Items.Count==3,"actual reopen retains updated text/protected blank and independent other note");
            reopened.BackAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));AwaitFixture(WinNotch.Voice.LocalNoteStore.Flush());
            Check(NoteBook.Read(path,path+".legacy")[1]==second,"fixture other note remains untouched");
        }
        finally
        {
            if(shell.PageOpen)shell.ClosePage();AwaitFixture(WinNotch.Voice.LocalNoteStore.Flush());
            System.Threading.SynchronizationContext.SetSynchronizationContext(savedContext);
        }
    }

    static void CheckParallelDictationShell(Capsule shell,string lang)
    {
        var session=new WinNotch.Voice.DictationSession();
        var voice=new WinNotch.Voice.VoiceNote(session,true);
        // Keep this detached synthetic view away from actual vault/settings and
        // microphone/model initialization. Presentation consumes the same snapshots.
        typeof(WinNotch.Voice.VoiceNote).GetField("ready",Hidden)!.SetValue(voice,true);
        int openedNotes=0;
        shell.Tools.ShowDictation(voice,()=>openedNotes++);
        Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,voice)&&voice.ParallelPresentation,"actual Tools dictation route opens native inline presentation");
        voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Ready);voice.RefreshSession();
        voice.Status.Text=Ui.Pick("Первый запуск может потребовать загрузку локальной модели.","The first recording may need to download the local model.");
        voice.VaultCaption.Text=WinNotch.Voice.VoiceNote.Describe(default);
        void Matrix(string state)
        {
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-dictation-{state}-{dpi*100:0}",portrait,dpi);
                    CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-460)<.2,"actual native Dictation nominal width");
                    Inside(shell,voice.Record,"complete native dictated note start/stop action");
                    if(state=="partial")
                    {
                        Inside(shell,voice.TranscriptFrame!,"actual whole transcript viewport");
                        Check(voice.ElapsedText?.Text=="00:17"&&voice.Result.Text=="Fixture partial transcript"&&
                            System.Windows.Automation.AutomationProperties.GetName(voice.Record)==Ui.Pick("Остановить диктовку","Stop dictation"),"real elapsed and whole provisional text, actual Stop action");
                    }
                    Check(session.Current.State==WinNotch.Voice.DictationSession.Phase.Idle,"synthetic presentation never starts microphone or recognizer");
                }
            }
        }
        Matrix("ready");
        // Actual native destination field, synthetic path only, never persisted.
        Field<Button>(voice,"vaultToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        voice.VaultPath.Text=@"C:\Synthetic\Vault";
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-dictation-vault-input-{dpi*100:0}",true,dpi);
            Inside(shell,voice.VaultPath,"actual Obsidian input");CheckInputLane(voice.VaultPath,"dictation vault path");
        }
        voice.VaultPath.Text="";Field<Button>(voice,"vaultToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Recording);voice.Record.IsEnabled=true;
        voice.PresentElapsed(TimeSpan.FromSeconds(17));voice.PresentTranscript("Fixture partial transcript");Matrix("partial");
        voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Finishing);
        Capture(shell,$"{lang}-portrait-right-parallel-dictation-finishing-150",true,1.5);
        Check(voice.ProgressTrack?.Visibility==Visibility.Visible&&voice.Record.Visibility!=Visibility.Visible,"finishing has actual indeterminate status and no false record action");
        voice.ShowResult(new WinNotch.Voice.VoiceNote.FinishedNote("Fixture final",new WinNotch.Voice.ObsidianNotes.SavedNote(false,null,true),null));
        Capture(shell,$"{lang}-wide-top-parallel-dictation-saved-100",false,1);
        Check(voice.OpenNotesButton?.Visibility==Visibility.Visible&&voice.Status.Foreground==Parallel.Warning,"confirmed local fallback exposes actual Notes action");
        voice.OpenNotesButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(openedNotes==1,"explicit successful local result action routes once, injected fixture");
        voice.ShowResult(new WinNotch.Voice.VoiceNote.FinishedNote("Fixture final",new WinNotch.Voice.ObsidianNotes.SavedNote(true,@"C:\Synthetic\note.md",false),null));
        Check(voice.OpenNotesButton.Visibility==Visibility.Collapsed&&openedNotes==1,"vault-only result never pretends local Notes navigation");
        var id=Guid.NewGuid();var failed=new WinNotch.Voice.VoiceNote.FinishedNote("Fixture unsaved",null,new IOException("fixture save failure"));
        typeof(WinNotch.Voice.DictationSession).GetField("state",Hidden)!.SetValue(session,new WinNotch.Voice.DictationSession.Snapshot(WinNotch.Voice.DictationSession.Phase.Failed,id,failed));
        voice.RefreshSession();voice.BeginParallelDiscard(id);
        Capture(shell,$"{lang}-portrait-top-parallel-dictation-discard-confirm-150",true,1.5);
        Inside(shell,voice.CancelDiscardButton!,"actual cancel discard");Inside(shell,voice.ConfirmDiscardButton!,"actual explicit discard target");
        shell.CloseFromOutside();Check(shell.PageOpen&&!voice.DiscardConfirmationOpen&&session.Current.Draft?.Text=="Fixture unsaved","outside input cancels only discard confirmation without losing unsaved transcript");
        shell.ClosePage();Check(shell.CurrentWidget==shell.Tools&&session.Current.State==WinNotch.Voice.DictationSession.Phase.Failed,"Back restores Tools, no implicit deletion of unsaved draft");
    }

    sealed class AbandonedNavigationView:Border,IDisposable
    {
        internal int Disposals;public void Dispose()=>Disposals++;
    }
    static void CheckDictationNavigationShell(Capsule shell,string lang,Preferences preferences)
    {
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            shell.ShowCompactTab(CompactTab.Tools,false);
            var session=new WinNotch.Voice.DictationSession();
            var voice=new WinNotch.Voice.VoiceNote(session,true);
            void Set(string name,object value)=>typeof(WinNotch.Voice.VoiceNote).GetField(name,Hidden)!.SetValue(voice,value);
            Set("ready",true);Set("busy",true);
            shell.Tools.ShowDictation(voice,()=>{});
            var token=session.Begin()!.Value;Set("recordingToken",token);
            voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Preparing);
            void Preserved(string label)=>Check(shell.Expanded&&shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,voice)&&
                session.Current.Id==token&&shell.DictationBlocksImplicitClose,label);
            shell.ShowCompactTab(CompactTab.Player,false);Preserved("active own preparation blocks explicit tab navigation");
            Check(voice.CloseConfirmationOpen,"actual tab leave opens safe confirmation");
            voice.CancelCloseConfirmation();
            Check(session.Recording(token),"owned fixture transitions to recording without native run");
            voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Recording);voice.Record.IsEnabled=true;
            voice.PresentTranscript("Owned provisional fixture");voice.PresentElapsed(TimeSpan.FromSeconds(19));
            shell.Toggle();Preserved("general collapse cannot silently discard owned provisional text");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));
            Capture(shell,$"{lang}-portrait-right-parallel-dictation-leave-confirm-150",true,1.5);
            Inside(shell,voice.StayRecordingButton!,"leave confirmation Stay visible");Inside(shell,voice.DiscardRecordingButton!,"leave confirmation Discard visible");
            shell.CloseFromOutside();Preserved("outside click dismisses confirmation, not owned recording");
            Check(!voice.CloseConfirmationOpen&&voice.Result.Text=="Owned provisional fixture","outside defaults Stay, exact transcript preserved");
            shell.CloseFromOutside();Preserved("ordinary outside click offers confirmation");voice.CancelCloseConfirmation();
            typeof(Capsule).GetMethod("BackTool",Hidden)!.Invoke(shell,null);Preserved("actual Back/Escape route offers confirmation");voice.CancelCloseConfirmation();
            shell.ClosePage();Preserved("direct ClosePage cannot tear down owned dictation");voice.CancelCloseConfirmation();
            var abandoned=new AbandonedNavigationView();shell.OpenTool("Unused",abandoned);Preserved("replacement content waits for explicit navigation choice");
            var duplicate=new AbandonedNavigationView();shell.OpenTool("Other",duplicate);
            Check(duplicate.Disposals==1&&abandoned.Disposals==0,"duplicate route disposes only its unused content");
            voice.CancelCloseConfirmation();Check(abandoned.Disposals==1&&voice.Result.Text=="Owned provisional fixture","Stay disposes unused first route, not capture");
            shell.Configure(preferences with{SectionFirst=false});Preserved("automatic workspace rebuild remains deferred while recording");
            shell.Configure(preferences);shell.SetGameActive(true);Preserved("fullscreen game policy cannot collapse active capture");
            shell.SetGameActive(false);shell.SetDesktopVisibility(false,false);Preserved("automatic visibility policy cannot hide the only Stop action");
            Check(!voice.CloseConfirmationOpen,"automatic changes do not solicit destructive confirmation");
            shell.ShowDropTarget();Preserved("file drop overlay cannot replace active dictation");
            shell.ShowCompactTab(CompactTab.Player,false);var barrier=new TaskCompletionSource<WinNotch.Voice.ObsidianNotes.Destination>(TaskCreationOptions.RunContinuationsAsynchronously);
            Set("preparingDestination",barrier.Task);var cancel=voice.ConfirmCloseCancellationAsync();
            Preserved("confirmed discard retains current view until authoritative cleanup finishes");
            shell.ShowCompactTab(CompactTab.System,false);Check(shell.SelectedTab==CompactTab.Tools,"duplicate navigation cannot overtake first discard route");
            barrier.SetResult(default);AwaitFixture(cancel);
            Check(session.Current.State==WinNotch.Voice.DictationSession.Phase.Idle&&shell.SelectedTab==CompactTab.Player&&!shell.PageOpen,
                "explicit discard after cleanup resumes first requested actual route exactly once");
            shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(shell.SectionFirstMode&&shell.Expanded&&shell.SelectedTab==CompactTab.Player,"deferred policy applies the latest settings without replaying older transition");
            shell.ShowCompactTab(CompactTab.Tools,false);
        }
        finally {System.Threading.SynchronizationContext.SetSynchronizationContext(prior);}
    }

    sealed class PinColorSession:IColorPickerSession
    {
        public event Action<BitmapSource,string>? Preview{add{}remove{}}
        public event Action<string>? Picked; public event Action? Cancelled{add{}remove{}}
        public Func<Point,bool>? Inside{set{}}
        public bool Start()=>true;public void Stop(){}public void Dispose(){}
        internal void Complete()=>Picked?.Invoke("#123456");
    }

    internal static void RunToolsPin()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-tools-pin-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try{var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();shell.ShowCompactTab(CompactTab.Tools,false);CheckParallelToolsShell(shell,en?"en":"ru",p,folder.FullName);}
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    static void CheckParallelToolsShell(Capsule shell,string lang,Preferences preferences,string folder)
    {
        var priorContext=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
        var file=Path.Combine(folder,"fixture-tool-pin.json");
        var bad=Path.Combine(folder,"fixture-invalid-tool-pin.json");
        File.WriteAllText(bad,System.Text.Json.JsonSerializer.Serialize(new Preferences(PinnedUtility:(PinnedUtility)999)));
        Check(Preferences.LoadFile(bad).PinnedUtility==PinnedUtility.Timer&&Preferences.LoadFile(Path.Combine(folder,"missing-tool-pin.json")).PinnedUtility==PinnedUtility.Timer,
            "old preference without pin and malformed enum both normalize to Timer");
        AwaitFixture(Preferences.QueueFileUpdate(file,_=>preferences));
        int writes=0;bool fail=false;
        shell.PersistUtilityPin=async pin=>
        {
            writes++;if(fail)return false;
            await Preferences.QueueFileUpdate(file,current=>Preferences.PatchPinnedUtility(current,pin));return true;
        };
        var tools=shell.Tools;
        var session=new WinNotch.Voice.DictationSession();
        WinNotch.Voice.VoiceNote? pinnedVoice=null;
        tools.PinnedViewFactory=pin=>{if(pin!=PinnedUtility.Dictation)throw new InvalidOperationException("unexpected fixture pin");
            var view=new WinNotch.Voice.VoiceNote(session,true);typeof(WinNotch.Voice.VoiceNote).GetField("ready",Hidden)!.SetValue(view,true);
            view.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Ready);pinnedVoice=view;return view;};
        Check(tools.CurrentPin==PinnedUtility.Timer,"real default pinned Timer");
        void Matrix(string state)
        {
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-tools-{state}-{dpi*100:0}",portrait,dpi);
                    if(Field<Button>(shell,"compactOverflow").Visibility==Visibility.Visible)CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);else CheckNav(shell,portrait,dpi,all:true);
                    var shortcuts=Find<Button>(tools).Where(b=>b.Tag is PinnedUtility&&b.Visibility==Visibility.Visible).ToArray();
                    Check(shortcuts.Length==8&&shortcuts.Select(b=>(PinnedUtility)b.Tag).Distinct().Count()==8&&shortcuts.All(b=>b.IsEnabled&&b.Focusable),
                        "actual Tools retains eight explicit utility routes");
                    foreach(var button in shortcuts)Inside(shell,button,"native Tools shortcut "+button.Tag);
                    Inside(shell,Field<Button>(tools,"pinChange"),"actual persisted pin chooser");
                    var scroll=Field<ScrollViewer>(tools,"parallelScroll");
                    Check(scroll.ScrollableHeight<1,"no phantom Tools scroll when real content fits");
                    if(!portrait){Check(Math.Abs(shell.Body.Clip.Bounds.Width-tools.PreferredParallelWidth)<.2,"actual nominal Tools width");
                        if(tools.CurrentPin==PinnedUtility.Dictation)Check(Field<System.Windows.Controls.Primitives.UniformGrid>(tools,"parallelShortcuts").Columns==3,"roomy actual 700-DIP pin avoids four-row shortcut rail");}
                }
            }
        }
        Matrix("timer");
        var toggle=Field<Button>(tools,"parallelToggle");toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(tools.Active&&!tools.Running,"actual native timer starts and pauses");
        var request=tools.RequestPinAsync(PinnedUtility.Dictation);AwaitFixture(request);
        Check(request.Result&&tools.CurrentPin==PinnedUtility.Dictation&&tools.Active&&!tools.Running&&writes==1&&Preferences.LoadFile(file).PinnedUtility==PinnedUtility.Dictation&&!shell.PageOpen,
            "confirmed pin persists exact utility without launching it or interrupting active timer");
        Matrix("dictation-pinned-timer-paused");
        Check(ReferenceEquals(shell.ActiveUtilityView,pinnedVoice)&&pinnedVoice!=null,"actual mounted pinned dictation, no placeholder route");
        var voice=pinnedVoice!;void Set(string field,object value)=>typeof(WinNotch.Voice.VoiceNote).GetField(field,Hidden)!.SetValue(voice,value);
        var token=session.Begin()!.Value;Set("recordingToken",token);Set("busy",true);session.Recording(token);
        voice.PresentStage(WinNotch.Voice.VoiceNote.DictationVisualStage.Recording);voice.PresentTranscript("Pinned provisional fixture");
        shell.ShowCompactTab(CompactTab.Tools,false);Check(!voice.CloseConfirmationOpen,"already selected Tools tab does not solicit destructive confirmation");
        int snips=0;tools.RequestSnipping(()=>snips++);Check(voice.CloseConfirmationOpen&&snips==0,"explicit Screenshot request waits for owned recording decision");voice.CancelCloseConfirmation();Check(snips==0,"Stay never launches competing Screenshot overlay");
        shell.Toggle();Check(shell.Expanded&&voice.CloseConfirmationOpen&&shell.DictationBlocksImplicitClose,"pinned owned recording blocks general collapse");
        shell.CloseFromOutside();Check(!voice.CloseConfirmationOpen&&voice.Result.Text=="Pinned provisional fixture","outside defaults Stay for actual pinned view");
        shell.ShowCompactTab(CompactTab.Player,false);Check(voice.CloseConfirmationOpen&&shell.SelectedTab==CompactTab.Tools,"pinned recording blocks direct route");voice.CancelCloseConfirmation();
        shell.Configure(preferences with{SectionFirst=false});shell.Configure(preferences with{PinnedUtility=PinnedUtility.Dictation});shell.SetGameActive(true);shell.SetGameActive(false);shell.SetDesktopVisibility(false,false);
        Check(shell.SectionFirstMode&&shell.Expanded&&shell.ActiveDictationView==voice&&!voice.CloseConfirmationOpen,"automatic transitions retain active pinned capture");
        // Detached visual fixture: do not execute actual desktop Show/Hide.
        typeof(Capsule).GetField("deferredDictationVisibility",Hidden)!.SetValue(shell,null);
        var timerButton=Find<Button>(tools).Single(b=>b.Tag is PinnedUtility.Timer);timerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(voice.CloseConfirmationOpen&&!shell.PageOpen,"timer detail navigation offers pinned recording choice");voice.CancelCloseConfirmation();
        Check(Field<FrameworkElement>(tools,"parallelTimer").Parent is not ToolsPanel.TimerDetail,"Stay restores sole timer host after refused detail");
        shell.ShowCompactTab(CompactTab.Player,false);var barrier=new TaskCompletionSource<WinNotch.Voice.ObsidianNotes.Destination>(TaskCreationOptions.RunContinuationsAsynchronously);
        Set("preparingDestination",barrier.Task);var cancel=voice.ConfirmCloseCancellationAsync();
        Check(shell.DictationBlocksImplicitClose&&shell.ActiveDictationView==voice,"pinned discard waits for authoritative cleanup");
        shell.ShowCompactTab(CompactTab.System,false);barrier.SetResult(default);AwaitFixture(cancel);
        Check(shell.SelectedTab==CompactTab.Player&&tools.ActivePinnedView==null&&session.Current.State==WinNotch.Voice.DictationSession.Phase.Idle,"authorized discard resumes first route once and retires pin");
        shell.ShowCompactTab(CompactTab.Tools,false);
        Check(shell.ActiveDictationView!=null&&!ReferenceEquals(shell.ActiveDictationView,voice),"reenter Tools mounts fresh actual pinned content");
        var loaded=Preferences.LoadFile(file);
        AwaitFixture(Preferences.QueueFileUpdate(file,current=>Preferences.MergeOptions(current,preferences,preferences with{Accent=2})));
        Check(Preferences.LoadFile(file).PinnedUtility==PinnedUtility.Dictation,"stale unrelated Settings save cannot overwrite pinned utility");
        fail=true;var rejected=tools.RequestPinAsync(PinnedUtility.Notes);AwaitFixture(rejected);
        Check(!rejected.Result&&tools.CurrentPin==PinnedUtility.Dictation&&Preferences.LoadFile(file).PinnedUtility==PinnedUtility.Dictation,"failed pin preserves actual previous saved selection");
        Capture(shell,$"{lang}-portrait-right-parallel-tools-pin-failure-150",true,1.5);
        shell.Configure(loaded);shell.ShowCompactTab(CompactTab.Tools,false,remember:false);
        Check(shell.Tools.CurrentPin==PinnedUtility.Dictation,"reloading stored preference restores pinned utility");
        shell.Tools.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        shell.Configure(preferences);shell.PersistUtilityPin=null;shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        shell.ShowCompactTab(CompactTab.Tools,false,remember:false);
        Check(shell.Tools.CurrentPin==PinnedUtility.Timer&&!shell.Tools.Active&&shell.Tools.ActivePinnedView==null,"fixture restores default tools without touching actual user preferences");
        shell.Tools.PinnedViewFactory=null;
        shell.PersistUtilityPin=_=>Task.FromResult(true);
        int recordingMounts=0,stops=0;bool recordingActive=false;
        shell.PinnedRecordingFactory=()=>{recordingMounts++;return Core.BuildPinnedRecording(recordingActive,()=>new RecordingSetup(preferences,true,new RecordingSourceOperations(_=>Task.FromResult<IReadOnlyList<CaptureSource>>([]),_=>throw new InvalidOperationException("fixture must not open capture"),false)),()=>stops++);};
        var recordingPin=tools.RequestPinAsync(PinnedUtility.Recording);AwaitFixture(recordingPin);
        Capture(shell,$"{lang}-wide-top-parallel-tools-recording-pin-100",false,1);
        Check(recordingPin.Result&&shell.ActiveUtilityView is RecordingSetup&&recordingMounts==1,"actual pinned recording uses injected source setup factory without starting capture");
        Check(Math.Abs(shell.Body.Clip.Bounds.Width-860)<.2,"actual large recording pin fits real panel width");
        recordingActive=true;shell.ShowRecording(true,false);shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));Capture(shell,$"{lang}-portrait-right-parallel-tools-recording-pin-150",true,1.5);
        Check(recordingMounts>=2&&shell.ActiveUtilityView is StackPanel,"recording status refresh reprojects actual in-flight Stop view");
        var stop=Find<Button>(shell.ActiveUtilityView!).Single(b=>Equals(b.Tag,"pinned-recording-stop"));Inside(shell,stop,"actual pinned Stop action");stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(stops==1,"actual pinned Stop dispatches one explicit callback");
        recordingActive=false;shell.ShowRecording(false,false);shell.ShowCompactTab(CompactTab.Player,false);
        Check(tools.ActivePinnedView==null,"hidden recording setup is retired without source action");
        shell.Configure(preferences);shell.PinnedRecordingFactory=null;
        shell.ShowCompactTab(CompactTab.Tools,false);
        var pickSession=new PinColorSession();var signal=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,0,255},4);
        shell.Tools.PinnedViewFactory=pin=>pin==PinnedUtility.Color?new PickerPreview(true,pickSession,_=>Task.CompletedTask,autoBegin:false):new ParallelImageReader(new ParallelOcrOperations(()=>Task.FromResult<BitmapSource?>(image),()=>Task.FromResult<BitmapSource?>(image),_=>Task.FromResult(image),_=>signal.Task,_=>Task.CompletedTask));
        AwaitFixture(tools.RequestPinAsync(PinnedUtility.Color));Capture(shell,$"{lang}-wide-top-parallel-tools-color-pin-100",false,1);
        var color=(PickerPreview)shell.ActiveUtilityView!;Check(color.State==PickerPreview.Stage.Idle,"pinned color initially idle");
        shell.CloseFromOutside();Check(!shell.Expanded,"idle pinned Color allows ordinary outside dismissal");
        shell.OpenCollapsedSection(CompactTab.Tools);Capture(shell,$"{lang}-wide-top-parallel-tools-color-pin-reopen-100",false,1);
        color=(PickerPreview)shell.ActiveUtilityView!;color.BeginSelection();shell.CloseFromOutside();Check(shell.Expanded&&color.State==PickerPreview.Stage.Picking,"actual ongoing sample protects outside click");
        pickSession.Complete();Check(color.State==PickerPreview.Stage.Selected,"synthetic selected color");shell.CloseFromOutside();Check(!shell.Expanded,"selected pinned Color dismisses normally");
        shell.OpenCollapsedSection(CompactTab.Tools);AwaitFixture(tools.RequestPinAsync(PinnedUtility.Ocr));Capture(shell,$"{lang}-wide-top-parallel-tools-ocr-pin-100",false,1);
        var ocr=(ParallelImageReader)shell.ActiveUtilityView!;shell.CloseFromOutside();Check(!shell.Expanded,"idle pinned OCR dismisses normally");
        shell.OpenCollapsedSection(CompactTab.Tools);Capture(shell,$"{lang}-wide-top-parallel-tools-ocr-pin-reopen-100",false,1);ocr=(ParallelImageReader)shell.ActiveUtilityView!;
        var pending=ocr.ReadAsync(()=>Task.FromResult<BitmapSource?>(image));shell.CloseFromOutside();Check(shell.Expanded&&ocr.IsBusy,"actual pending OCR protects outside click");
        signal.SetResult("Synthetic result");AwaitFixture(pending);Check(!ocr.IsBusy,"OCR result completes");shell.CloseFromOutside();Check(!shell.Expanded,"result pinned OCR dismisses normally");
        shell.Configure(preferences);shell.PersistUtilityPin=null;shell.Tools.PinnedViewFactory=null;shell.OpenCollapsedSection(CompactTab.Tools);
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(priorContext);}
    }

    static void CheckParallelSettings(Capsule shell,string lang,Preferences preferences)
    {
        shell.ShowCompactTab(CompactTab.Player,false,remember:false);var original=shell.CurrentWidget;
        int writes=0;bool fail=true;
        var options=new Options(preferences with{Theme=2},shell.Feeds,startupReader:()=>Task.FromException<bool>(new IOException("fixture startup unavailable")),persist:(next,baseline,startup)=>{writes++;return fail?Task.FromException(new IOException("fixture save blocked")):Task.CompletedTask;});
        options.Cancelled+=shell.ClosePage;options.ReadStartupAsync().GetAwaiter().GetResult();
        shell.OpenPage(Ui.Pick("Настройки","Settings"),options);
        Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,options)&&!options.HasChanges&&!options.Save.IsEnabled&&original!.Visibility==Visibility.Hidden,
            "actual embedded Settings opens without mutating draft, previous owner not interactable");
        Check(options.Themes.Children.Count==1&&options.Themes.Children[0] is TextBlock dark&&dark.Text==Ui.Pick("Тёмная","Dark")&&options.CapturePreferences().Theme==2,
            "Parallel exposes only Dark while retaining previously saved legacy Ocean value");
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                foreach(var category in Enum.GetValues<Options.Category>())
                {
                    options.SelectCategory(category);
                    string name=category.ToString().ToLowerInvariant();
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-settings-{name}-{dpi*100:0}",portrait,dpi);
                    CheckNav(shell,portrait,dpi,all:!portrait&&category==Options.Category.Collapsed);
                    Inside(shell,options.Footer,"pinned actual settings footer");Inside(shell,options.Save,"real settings save button");
                    Check(options.Footer.ActualHeight<56&&shell.Page.RowDefinitions[0].Height.Value==0&&shell.PageScroll.VerticalScrollBarVisibility==ScrollBarVisibility.Disabled,
                        "native settings has one compact footer and category-local scroll");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-options.SettingsWidth)<.2,"actual category nominal Parallel width");
                    if(category==Options.Category.Appearance)
                    {
                        int saved=options.CapturePreferences().Accent;var chosen=options.Palette.Children.OfType<Button>().Single(b=>Equals(b.Tag,4));
                        chosen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(options.CapturePreferences().Accent==4&&((SolidColorBrush)options.Resources["Accent"]).Color==((SolidColorBrush)Oled.Accent(4)).Color,
                            "actual accent selection previews selected color within Settings only");
                        options.Palette.Children.OfType<Button>().Single(b=>Equals(b.Tag,saved)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    if(category==Options.Category.Language)
                    {
                        Inside(shell,options.Locale,"actual localized selection control in Language category");
                        int prior=options.Locale.SelectedIndex;options.Locale.SelectedIndex=1-prior;
                        Check(options.CapturePreferences().English==(prior==0)&&options.HasChanges&&Equals(options.Locale.SelectionBoxItem,((ComboBoxItem)options.Locale.SelectedItem).Content),"actual language selection visibly changes only staged preference");
                        options.Locale.SelectedIndex=prior;
                    }
                    if(category==Options.Category.Behavior)
                    {
                        Check(!options.Startup.IsEnabled&&options.Alerts.IsEnabled,"launch registration not supported does not disable ordinary settings");
                        var tracks=new[]{options.Hover,options.LockPosition,options.Startup,options.Fullscreen,options.Alerts,options.Visualizer}.Select(box=>(Border)box.Template.FindName("Track",box)).ToArray();
                        var centers=tracks.Select(t=>t.TranslatePoint(new Point(t.ActualWidth/2,0),options).X).ToArray();
                        Check(centers.Max()-centers.Min()<.75&&tracks.All(t=>Math.Abs(t.ActualWidth-28)<.6),"all visible behavior switches on one exact right axis");
                    }
                    if(category==Options.Category.Game)
                    {
                        var field=options.Shortcut;field.ApplyTemplate();
                        var host=(ScrollViewer)field.Template.FindName("PART_ContentHost",field);
                        string prior=field.Text;
                        Check(host.ViewportHeight>=14&&host.ScrollableHeight<.5,"activation shortcut full text and caret viewport at actual DPI");
                        field.Text="Ctrl+Alt+Shift+F12";field.CaretIndex=field.Text.Length;
                        Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-settings-long-shortcut-{dpi*100:0}",portrait,dpi);
                        Check(host.ViewportHeight>=14&&host.ScrollableHeight<.5&&host.ScrollableWidth<.5&&
                            field.GetRectFromCharacterIndex(field.Text.Length-1,true).Bottom<=field.ActualHeight+.5,
                            "longer shortcut full character and caret lane, no vertical clipping");
                        field.Text=prior;
                    }
                }
            }
        }
        options.SelectCategory(Options.Category.Behavior);options.Alerts.IsChecked=!preferences.Alerts;
        Check(options.HasChanges&&options.Save.IsEnabled&&writes==0,"actual settings edit marks pending without write");
        options.SelectCategory(Options.Category.Appearance);Check(options.HasChanges&&options.Save.IsEnabled,"switching category retains draft and status");
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        Capture(shell,$"{lang}-wide-top-parallel-settings-pending-100",false,1);
        Check(!options.SaveDraftAsync().GetAwaiter().GetResult()&&writes==1&&options.HasChanges,"actual save failure leaves draft and retry");
        Capture(shell,$"{lang}-portrait-top-parallel-settings-error-150",true,1.5);
        shell.ClosePage();
        Check(!shell.PageOpen&&ReferenceEquals(shell.CurrentWidget,original)&&original!.Visibility==Visibility.Visible&&writes==1,
            "closing Settings restores original workspace without silent retry");
        shell.Configure(preferences with{Accent=4});Check(((SolidColorBrush)shell.Resources["Accent"]).Color==((SolidColorBrush)Oled.Accent(4)).Color,"actual committed accent updates capsule resource without changing semantic data colors");shell.Configure(preferences);
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
    }

    sealed class ShellMonitorAdapter(MonitorTopology original):IMonitorLayoutAdapter
    {
        internal MonitorTopology Current=original;internal int Writes,Persists,Reads;
        public MonitorTopology Read(){Reads++;return Current;}
        public void Validate(MonitorTopology expected,MonitorTopology desired)
        {if(!expected.SameLayout(Current))throw new MonitorTopologyChangedException("Synthetic topology changed");}
        public void Apply(MonitorTopology expected,MonitorTopology desired,bool persist)
        {
            Validate(expected,desired);Writes++;if(persist)Persists++;Current=desired;
        }
    }
    static void CheckParallelDisplaysShell(Capsule shell,string lang,Preferences preferences)
    {
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var main=new MonitorTile(new(1,1,1,1,"synthetic-main"),Ui.Pick("Монитор 1","Display 1"),new(0,0,2560,1440),MonitorRotation.Landscape,true,"main");
        var second=new MonitorTile(new(1,2,1,2,"synthetic-second"),Ui.Pick("Монитор 2","Display 2"),new(-1080,0,1080,1920),MonitorRotation.Portrait,false,"second",24.5);
        var original=new MonitorTopology([main,second]);var adapter=new ShellMonitorAdapter(original);
        var controller=new MonitorLayoutController(adapter,MonitorLayoutController.ConfirmationTime,(_,token)=>Task.Delay(System.Threading.Timeout.Infinite,token));
        int writes=0,level=62;bool unsupported=false,empty=false;
        shell.ReadBrightness=_=>Task.FromResult(empty?new List<MonitorBrightness.Entry>():new List<MonitorBrightness.Entry>{
            new(main.Name,level,value=>{writes++;level=value;return true;}),new(second.Name,40,unsupported?null:_=>{writes++;return true;})});
        shell.MonitorControllerFactory=()=>controller;
        var profileTemp=Directory.CreateTempSubdirectory("WinNotch-profile-shell-");
        var profileStore=new MonitorProfileStore(Path.Combine(profileTemp.FullName,"profiles.json"));
        void Idle()
        {
            var stop=System.Diagnostics.Stopwatch.StartNew();
            while(shell.PageScroll.Content is ParallelMonitorLayout view&&view.IsBusy)
            {
                if(stop.ElapsedMilliseconds>10000)throw new TimeoutException("display synthetic fixture busy");
                shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Thread.Sleep(1);
            }
        }
        try
        {
            shell.ShowCompactTab(CompactTab.Brightness,false,explicitRoute:true);
            var view=(BrightnessPanel)((ScrollViewer)shell.CurrentWidget!).Content;
            AwaitFixture(view.RefreshAsync());Check(view.ParallelPresentation&&view.ArrangementButton!=null,"real brightness tab uses native Parallel content and arrangement action");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-brightness-{dpi*100:0}",portrait,dpi);
                    CheckPlayerNav(shell,portrait,dpi,CompactTab.Brightness);
                    Inside(shell,view.ArrangementButton!,"actual arrangement target");
                    foreach(var slider in Find<Slider>(view))Inside(shell,slider,"actual brightness slider");
                    Check(Find<Slider>(view).Select(s=>s.Value).SequenceEqual(new[]{62d,40d})&&writes==0,"actual readable levels and no auto write");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-460)<.2,"approved compact 460-DIP brightness width");
                }
            }
            unsupported=true;AwaitFixture(view.RefreshAsync());
            Capture(shell,$"{lang}-portrait-right-parallel-brightness-unavailable-150",true,1.5);
            Check(Find<Slider>(view).Count()==1&&Find<TextBlock>(view).Any(t=>t.Text=="—"),"unavailable display is not a fake zero or writable slider");
            var sliderActive=Find<Slider>(view).Single();sliderActive.Value=32;sliderActive.Value=70;
            Field<System.Windows.Threading.DispatcherTimer>(view,"debounce").Stop();
            AwaitFixture((Task)typeof(BrightnessPanel).GetMethod("ApplyPending",Hidden)!.Invoke(view,null)!);
            Check(writes==1&&level==70,"synthetic explicit brightness gesture coalesces latest exact target");
            empty=true;AwaitFixture(view.RefreshAsync());shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));Capture(shell,$"{lang}-wide-top-parallel-brightness-empty-100",false,1);
            Check(!Find<Slider>(view).Any()&&writes==1,"empty display read no fabricated sliders");
            empty=false;unsupported=false;AwaitFixture(view.RefreshAsync());
            view.ArrangementButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var arrangement=(ParallelMonitorLayout)shell.PageScroll.Content;
            AwaitFixture(arrangement.InitializeAsync());Idle();
            Check(shell.PageOpen&&shell.SelectedTab==CompactTab.Brightness&&arrangement.Draft?.Tiles.Count==2&&adapter.Writes==0,"actual contextual arrangement opens injected read-only controller");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-displays-{dpi*100:0}",portrait,dpi);
                    CheckPlayerNav(shell,portrait,dpi,CompactTab.Brightness);
                    Inside(shell,arrangement.ApplyButton,"real display Apply");
                    Check(!arrangement.ApplyButton.IsEnabled&&arrangement.TileViews.Count==2&&adapter.Writes==0,"initial geometry actual and clean preview never writes");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2,"approved 620 DIP display arrangement width");
                }
            }
            arrangement.SelectDisplay(second.Id);Check(arrangement.RotateNext()&&arrangement.Draft?.Dirty==true&&adapter.Writes==0,
                "actual rotation changes preview only");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
            Capture(shell,$"{lang}-wide-top-parallel-displays-preview-100",false,1);
            AwaitFixture(arrangement.ApplyPreviewAsync());Idle();
            Check(controller.LastResult.Pending&&adapter.Writes==1&&adapter.Persists==0&&shell.MonitorBlocksNavigation,
                "explicit Apply creates one temporary synthetic transaction");
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));
            Capture(shell,$"{lang}-portrait-right-parallel-displays-pending-150",true,1.5);
            Inside(shell,arrangement.KeepButton,"actual Keep recovery control");Inside(shell,arrangement.RevertButton,"actual Revert recovery control");
            shell.Toggle();shell.ClosePage();shell.CloseFromOutside();shell.ShowCompactTab(CompactTab.Tools,false);shell.Configure(preferences with{SectionFirst=false});
            shell.Configure(preferences);shell.SetGameActive(true);shell.SetGameActive(false);shell.SetDesktopVisibility(false,false);
            Check(ReferenceEquals(shell.PageScroll.Content,arrangement)&&shell.Expanded&&controller.LastResult.Pending&&adapter.Writes==1&&adapter.Persists==0,
                "collapse, Back, outside, tab and automatic rebuild/game policy retain actual recovery access, no implicit Keep");
            Check(arrangement.BackAction?.IsEnabled==false,"contextual Back disabled while transaction recovery is mandatory");
            AwaitFixture(arrangement.RevertAsync());Idle();
            Check(controller.LastResult.Status==MonitorApplyStatus.Reverted&&adapter.Writes==2&&adapter.Persists==0&&original.SameLayout(adapter.Current),
                "explicit actual Revert restores exact synthetic original and unblocks nav");
            Check(arrangement.BackAction?.IsEnabled==true,"real contextual Back re-enabled after terminal result");
            arrangement.BackAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(!shell.PageOpen&&ReferenceEquals(((ScrollViewer)shell.CurrentWidget!).Content,view),
                "contextual Back restores same brightness owner after terminal outcome");
            shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            view.ArrangementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));arrangement=(ParallelMonitorLayout)shell.PageScroll.Content;
            AwaitFixture(arrangement.InitializeAsync());Idle();arrangement.SelectDisplay(second.Id);Check(arrangement.RotateNext(),"reopen reads actual restored layout");
            AwaitFixture(arrangement.ApplyPreviewAsync());Idle();AwaitFixture(arrangement.KeepAsync());Idle();
            Check(controller.LastResult.Status==MonitorApplyStatus.Confirmed&&adapter.Persists==1&&adapter.Writes==4,"only explicit Keep for displayed verified transaction persists synthetic layout once");
            shell.ClosePage();
            shell.MonitorProfileStoreFactory=()=>profileStore;
            view.ArrangementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));arrangement=(ParallelMonitorLayout)shell.PageScroll.Content;
            AwaitFixture(arrangement.InitializeAsync());Idle();arrangement.ProfilesButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Idle();
            Check(shell.PageOpen&&arrangement.ProfilesButton!=null&&arrangement.ProfileChoices.Items.Count==0&&adapter.Writes==4,
                "actual Brightness → Arrangement → Profiles route mounts only injected local profile store without native write");
            arrangement.ProfileName.Text=Ui.Pick("Рабочий","Desk");
            Check(shell.PlanKeyboardPointer(arrangement.ProfileName)?.Owner==arrangement,"actual profile name textbox uses explicit mounted keyboard input lease");
            arrangement.SaveProfileButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Idle();
            Check(profileStore.Read().Profiles.Count==1&&adapter.Writes==4,"actual shell Save current persists profile metadata only");
            arrangement.PreviewProfileButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Idle();
            Check(!arrangement.ApplyButton.IsEnabled&&adapter.Writes==4,"actual shell already-matching profile is no-op");
            shell.ClosePage();
        }
        finally
        {
            if(controller.LastResult.Token is Guid token&&controller.LastResult.Pending)AwaitFixture(controller.RevertAsync(token));
            if(shell.PageOpen)shell.ClosePage();shell.ReadBrightness=null;shell.MonitorControllerFactory=null;shell.MonitorProfileStoreFactory=null;
            profileTemp.Delete(true);
            shell.ShowCompactTab(CompactTab.System,false,remember:false);
            System.Threading.SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    static void CheckParallelSonyDetails(Capsule shell,string lang,string folder)
    {
        var field=typeof(WinNotch.Headphones.SonyHeadphoneProvider).GetField("current",Hidden)!;
        var old=(WinNotch.Headphones.SonyState)field.GetValue(shell.Sony)!;
        var baseline=new WinNotch.Headphones.SonyState(Seen:true,Connected:true,Ready:true,Noise:new(WinNotch.Headphones.NoiseMode.Ambient,12,false,0x17),
            Eq:new(0xa0,4,new int[]{3,2,1,0,-1,-2,-3,1,0,-1}),Dsee:true,Speak:true,Sensitivity:0,Timeout:1,Power:0x10,
            Wearing:true,BackgroundMusic:true,Room:1,Cinema:false,Sources:[new("111111111111","Synthetic PC",true,true),new("222222222222","Synthetic phone",true,false),
            new("333333333333","Synthetic laptop",false,false)],SourceSwitchEnabled:true,MaxConnections:2,Model:"WH-1000XM6",Firmware:"3.1.5",Codec:"AAC");
        try
        {
            field.SetValue(shell.Sony,baseline);shell.ShowCompactTab(CompactTab.Mixer,false,remember:false);var origin=(SoundAndDisplay)shell.CurrentWidget!;origin.RenderSony();
            int writes=0;
            var detail=new SonyPage(shell.Sony,true,ambientCommand:(_,_)=>{writes++;return Task.FromResult(false);},presetStorage:Path.Combine(folder,"synthetic-sony-presets.json"));
            shell.OpenSonyDetail(detail);
            Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,detail)&&origin.Visibility==Visibility.Hidden&&detail.BackAction!=null,"native contextual Sound detail owns the workspace, no hidden focused controls");
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-sony-detail-{dpi*100:0}",portrait,dpi);
                    if(portrait)CheckPlayerNav(shell,portrait,dpi,CompactTab.Mixer);else CheckNav(shell,portrait,dpi,all:true);
                    Inside(shell,detail.Header,"actual pinned Sony header");Inside(shell,detail.BackAction!,"actual contextual Back to Sound");
                    Check(detail.AmbientLevel.Value==12&&detail.AmbientLevel.IsEnabled&&detail.DetailScroller.ViewportHeight>0&&writes==0,"actual confirmed ambient controls native and no implicit device write");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-760)<.2&&detail.DetailScroller.ScrollableHeight<1,"roomy Sony detail fits its real content without phantom scroll");
                    else Check(Math.Abs(detail.DetailScroller.ScrollableHeight-Math.Max(0,detail.DetailScroller.ExtentHeight-detail.DetailScroller.ViewportHeight))<1,"narrow Sony scroll exists only when actual content exceeds measured viewport");
                }
            }
            foreach(int tab in new[]{1,2})
            {
                detail.SelectSection(tab);var name=tab==1?"eq":"multipoint";
                foreach(var edge in new[]{DockEdge.Top,DockEdge.Right})
                {
                    shell.SetDock(new DockPosition("Synthetic",edge,true));
                    foreach(bool portrait in new[]{false,true})
                    {
                        double dpi=portrait?1.5:1;Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-sony-{name}-{dpi*100:0}",portrait,dpi);
                        Inside(shell,detail.BackAction!,"Back stays in native Sony header across sections");
                        Check(Find<Border>(detail).Count(b=>Equals(b.Tag,"sony-detail-tab-marker")&&b.Visibility==Visibility.Visible)==1,"one selected actual Sony subtab");
                    }
                }
            }
            detail.SelectSection(0);field.SetValue(shell.Sony,baseline with{Busy=true});detail.RenderState();
            Capture(shell,$"{lang}-portrait-right-parallel-sony-waiting-150",true,1.5);Check(!detail.AmbientLevel.IsEnabled,"pending actual headphone confirmation disables new ambient interaction");
            field.SetValue(shell.Sony,new WinNotch.Headphones.SonyState(Seen:true,Model:"WH-1000XM6"));detail.RenderState();
            shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));Capture(shell,$"{lang}-wide-top-parallel-sony-disconnected-100",false,1);
            Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2&&shell.Body.Clip.Bounds.Height<300&&!detail.AmbientLevel.IsEnabled,"offline Sony uses measured compact page and no false enabled controls");
            detail.BackAction!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!shell.PageOpen&&ReferenceEquals(shell.CurrentWidget,origin)&&origin.Visibility==Visibility.Visible&&shell.SelectedTab==CompactTab.Mixer&&writes==0,
                "actual Back restores same Sound owner without a device command");
        }
        finally{if(shell.PageOpen)shell.ClosePage();field.SetValue(shell.Sony,old);shell.ShowCompactTab(CompactTab.System,false,remember:false);}
    }

    static void CheckParallelSound(Capsule shell,string lang,string folder)
    {
        var current=typeof(WinNotch.Headphones.SonyHeadphoneProvider).GetField("current",Hidden)!;
        var old=(WinNotch.Headphones.SonyState)current.GetValue(shell.Sony)!;
        var unknown=new WinNotch.Headphones.SonyState();
        var connected=new WinNotch.Headphones.SonyState(Seen:true,Connected:true,Ready:true,
            Noise:new(WinNotch.Headphones.NoiseMode.Ambient,12,false,0),Model:"WH-1000XM6");
        var levels=new WinNotch.Audio.AppMixer.Row[]{new("master",Ui.Pick("Общая громкость","Master volume"),64,MasterEndpointId:"synthetic-A"),new("app:web","Web player",62),
            new("app:browser","Fixture exceptionally long browser audio session name",45),new("app:voice","Voice call",80),new("system",Ui.Pick("Системные звуки","System sounds"),30)};
        current.SetValue(shell.Sony,unknown);
        shell.ShowCompactTab(CompactTab.Mixer,false,remember:false);var page=(SoundAndDisplay)shell.CurrentWidget!;
        page.RenderLevels(levels);page.RenderSony();
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                current.SetValue(shell.Sony,unknown);page.RenderSony();
                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-sound-{dpi*100:0}",portrait,dpi);
                CheckPlayerNav(shell,portrait,dpi,CompactTab.Mixer);
                Check(!page.HasSony&&!page.SoundSplit,"no recognized device leaves no empty Sony pane");
                Check(Find<Slider>(page).Count(s=>Equals(s.Tag,"master")&&s.Value==64)==1&&Field<Dictionary<string,WinNotch.Audio.AppMixer.WriteIntent>>(page,"pending").Count==0,
                    "actual rendered readings do not write audio on layout");
                foreach(var slider in Find<Slider>(page).Where(s=>s.Tag is string id&&levels.Any(l=>l.Key==id)))
                    Check(Inside(shell,slider,"actual mixer slider").Width>48&&slider.Cursor==System.Windows.Input.Cursors.Hand&&TrackDrag.GetEnabled(slider),"measured neutral rail is directly draggable");
                if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-(edge==DockEdge.Top?230:254))<.2,"actual 620x230 roomy Sound geometry");
                current.SetValue(shell.Sony,connected);page.RenderSony();
                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-sound-sony-{dpi*100:0}",portrait,dpi);
                if(portrait)CheckPlayerNav(shell,portrait,dpi,CompactTab.Mixer);else CheckNav(shell,portrait,dpi,all:true);
                Check(page.HasSony&&page.SoundSplit==!portrait,"supported actual Sony pane adapts to width");
                var ambient=Find<Slider>(page).Single(s=>Equals(s.Tag,"sony-ambient"));
                Check(ambient.Visibility==Visibility.Visible&&ambient.IsEnabled&&ambient.Value==12,"real reported ambient sound setting visible");
                var mode=Find<Button>(page).Single(b=>Equals(b.Tag,WinNotch.Headphones.NoiseMode.Ambient));
                var open=Find<Button>(page).Single(b=>Equals(b.Tag,"open-sony-sound"));
                Check(System.Windows.Automation.AutomationProperties.GetItemStatus(mode).Length>0&&open.IsEnabled,"actual selected mode and contextual full settings route");
                Inside(shell,open,"contextual Sony route is reachable");
                Check(!Find<TextBlock>(page).Any(t=>t.Text.Contains("LDAC")),"no unverified output codec");
                if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-760)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-(edge==DockEdge.Top?240:264))<.2,"actual Sony Sound 760x240 roomy geometry");
            }
        }
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        current.SetValue(shell.Sony,new WinNotch.Headphones.SonyState(Seen:true));page.RenderSony();
        Capture(shell,$"{lang}-wide-parallel-sound-sony-disconnected-100",false,1);
        Check(page.HasSony&&Find<Button>(page).Where(b=>b.Tag is WinNotch.Headphones.NoiseMode).All(b=>!b.IsEnabled)&&
            Find<Button>(page).Single(b=>Equals(b.Tag,"open-sony-sound")).IsEnabled,"offline compatible device still opens existing local presets, no live control writes");
        current.SetValue(shell.Sony,unknown);page.RenderSony();page.RenderLevels([levels[0]]);
        Capture(shell,$"{lang}-wide-parallel-sound-idle-100",false,1);
        Check(Find<Slider>(page).Count(s=>Equals(s.Tag,"master"))==1&&page.HasSnapshot&&!page.HasSessions&&Math.Abs(shell.Body.Clip.Bounds.Width-460)<.2,
            "actual idle master retained without fabricated active sessions");
        page.RenderLevels([]);
        Capture(shell,$"{lang}-wide-parallel-sound-no-output-100",false,1);
        Check(!Find<Slider>(page).Any(s=>Equals(s.Tag,"master")),"no default output never becomes a fake master zero");
        // Exercise the new route/click and latest-value writer using delegates
        // and a never-started synthetic Sony provider; no actual hardware writes.
        var applied=new List<(string,int)>();int opens=0;bool writeSucceeds=true;
        using(var mock=new WinNotch.Headphones.SonyHeadphoneProvider(System.Windows.Threading.Dispatcher.CurrentDispatcher,
            seenMarker:Path.Combine(folder,"synthetic-sony-seen")))
        {
            current.SetValue(mock,connected);
            var view=new SoundAndDisplay(parallel:true,sony:mock,openSony:()=>opens++,readMixer:()=>levels.ToList(),
                writeMixer:(target,value)=>{applied.Add((target.Key,value));return writeSucceeds;});
            var root=new Border{Child=view};root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Oled.Apply(root.Resources,6);view.RenderLevels(levels);
            root.Measure(new Size(712,200));root.Arrange(new Rect(0,0,712,200));root.UpdateLayout();
            var button=Find<Button>(view).Single(b=>Equals(b.Tag,"open-sony-sound"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(opens==1,"actual Sound contextual button invokes existing destination exactly once");
            var master=Find<Slider>(view).Single(s=>Equals(s.Tag,"master"));
            master.Value=21;master.Value=72;
            var queue=Field<Dictionary<string,WinNotch.Audio.AppMixer.WriteIntent>>(view,"pending");Check(queue.Count==1&&queue["master"].Percent==72&&queue["master"].Target.MasterEndpointId=="synthetic-A","drag changes coalesce to latest requested actual value");
            Field<System.Windows.Threading.DispatcherTimer>(view,"debounce").Stop();
            void DrainWrites()
            {
                var previous=System.Threading.SynchronizationContext.Current;
                System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
                try
                {
                    var task=(Task)typeof(SoundAndDisplay).GetMethod("Apply",Hidden)!.Invoke(view,null)!;var deadline=DateTime.UtcNow.AddSeconds(5);
                    while(!task.IsCompleted&&DateTime.UtcNow<deadline)
                    {var frame=new System.Windows.Threading.DispatcherFrame();System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));System.Windows.Threading.Dispatcher.PushFrame(frame);}
                    Check(task.IsCompleted,"synthetic writer settles within deterministic timeout");task.GetAwaiter().GetResult();
                }
                finally{System.Threading.SynchronizationContext.SetSynchronizationContext(previous);}
            }
            DrainWrites();
            Check(applied.SequenceEqual(new[]{("master",72)}),"synthetic writer receives only latest value for correct audio target");
            writeSucceeds=false;master.Value=15;Field<System.Windows.Threading.DispatcherTimer>(view,"debounce").Stop();DrainWrites();
            root.UpdateLayout();Check(Find<Slider>(view).Single(s=>Equals(s.Tag,"master")).Value==64&&Field<TextBlock>(view,"status").Visibility==Visibility.Visible,
                "failed synthetic write re-reads actual value instead of falsely presenting requested volume");
            root.Child=null;
        }
        current.SetValue(shell.Sony,old);page.RenderSony();
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
    }




    sealed class FixturePickerSession:IColorPickerSession
    {
        public event Action<BitmapSource,string>? Preview;
        public event Action<string>? Picked;
        public event Action? Cancelled;
        public Func<Point,bool>? Inside{set{}}
        internal int Starts,Stops;
        internal bool CanStart=true;
        public bool Start(){Starts++;return CanStart;}
        public void Stop(){Stops++;}
        public void Dispose()=>Stop();
        internal void Show(BitmapSource image,string hex)=>Preview?.Invoke(image,hex);
        internal void Pick(string hex)=>Picked?.Invoke(hex);
        internal void Cancel()=>Cancelled?.Invoke();
    }

    static void CheckParallelUtilityRoutes(Capsule shell,string lang)
    {
        var oldContext=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        void Drain(Task task)
        {
            var limit=DateTime.UtcNow.AddSeconds(6);
            while(!task.IsCompleted&&DateTime.UtcNow<limit)
            {
                var frame=new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
            Check(task.IsCompleted,"synthetic local utility operation settles within timeout");task.GetAwaiter().GetResult();
        }
        try
        {
            Check(shell.Tools.Toolbox.ParallelPresentation,"actual Tools route enables Parallel presentation");
            int copies=0,saves=0;
            BitmapSource? qrImage=null;
            var qrOps=new ParallelQrOperations(_=>{copies++;return Task.CompletedTask;},_=>{saves++;return Task.FromResult(true);},
                ()=>Task.FromResult(qrImage),()=>Task.FromResult(qrImage),_=>{copies++;return Task.CompletedTask;});
            shell.Tools.Toolbox.ShowQr(operations:qrOps);
            Check(shell.PageOpen&&shell.PageScroll.Content is ParallelQrPage,"actual Toolbox QR route opens native inline Parallel view");
            var qr=(ParallelQrPage)shell.PageScroll.Content;
            void ToolMatrix(string name,Action validate)
            {
                foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                {
                    shell.SetDock(new DockPosition("Synthetic",edge,true));
                    foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                    {
                        Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-tool-{name}-{dpi*100:0}",portrait,dpi);
                        CheckPlayerNav(shell,portrait,dpi,CompactTab.Tools);
                        var back=shell.Page.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single();
                        Check(back.Focusable&&Inside(shell,back,"actual utility Back").Width>=24,"native Back remains keyboard accessible");
                        validate();
                    }
                }
                shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
            }
            Capture(shell,$"{lang}-wide-parallel-tool-qr-idle-100",false,1);
            Check(!qr.GenerateButton.IsEnabled&&qr.Preview.Source==null,"actual empty QR no generated image or fake action");
            qr.Editor.Text="https://example.test/parallel";
            Drain(qr.GenerateAsync());qrImage=qr.Preview.Source as BitmapSource;
            Check(qrImage!=null&&copies==0&&saves==0,"actual QR generation creates genuine local image without auto copy or save");
            ToolMatrix("qr-generated",()=>{Inside(shell,qr.Editor,"actual QR editor");Inside(shell,qr.Preview,"whole generated QR image");Inside(shell,qr.CopyButton,"explicit QR copy");Inside(shell,qr.SaveButton,"explicit QR save");});
            qr.SetMode(true);
            var pending=new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var scan=qr.ScanAsync(()=>pending.Task);
            Check(qr.IsBusy,"actual QR pending local image selection represented honestly");
            shell.CloseFromOutside();Check(shell.PageOpen&&ReferenceEquals(shell.PageScroll.Content,qr),"outside image dialog cannot accidentally dismiss pending QR");
            pending.SetResult(qrImage);Drain(scan);
            Capture(shell,$"{lang}-portrait-parallel-tool-qr-scanned-150",true,1.5);
            Check(qr.Decoded.Text=="https://example.test/parallel"&&copies==0&&saves==0,"actual QR decode genuine and still no automatic clipboard action");
            Inside(shell,qr.CopyTextButton,"explicit decoded-text action");shell.ClosePage();
            Check(!shell.PageOpen&&shell.CurrentWidget==shell.Tools,"QR Back returns to actual utility panel");
            byte[] pixels=new byte[32*32*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=255;pixels[i+1]=185;pixels[i+2]=156;pixels[i+3]=255;}
            var sample=BitmapSource.Create(32,32,96,96,PixelFormats.Bgra32,null,pixels,128);sample.Freeze();
            bool recognize=true;
            var ocrOps=new ParallelOcrOperations(()=>Task.FromResult<BitmapSource?>(sample),()=>Task.FromResult<BitmapSource?>(sample),
                _=>Task.FromResult(sample),_=>recognize?Task.FromResult("Synthetic OCR result for layout testing."):Task.FromException<string>(new InvalidOperationException("fixture recognizer error")),
                _=>{copies++;return Task.CompletedTask;});
            shell.Tools.Toolbox.ShowImageTool(ocrOps);
            Check(shell.PageOpen&&shell.PageScroll.Content is ParallelImageReader,"actual Toolkit OCR route opens native Parallel image reader");
            var ocr=(ParallelImageReader)shell.PageScroll.Content;
            Capture(shell,$"{lang}-wide-parallel-tool-ocr-idle-100",false,1);
            Drain(ocr.ReadAsync(ocrOps.ChooseImage));Check(ocr.State==ParallelImageReader.Stage.Result&&ocr.Result.Text.StartsWith("Synthetic OCR result")&&copies==0,"actual injected OCR result only");
            ToolMatrix("ocr-result",()=>{Inside(shell,ocr.Preview,"real selected synthetic OCR image");Inside(shell,ocr.Result,"real OCR result viewport");Inside(shell,ocr.CopyButton,"explicit OCR copy");});
            recognize=false;Drain(ocr.ReadAsync(ocrOps.ChooseImage));Capture(shell,$"{lang}-portrait-parallel-tool-ocr-error-150",true,1.5);
            Check(ocr.State==ParallelImageReader.Stage.Error&&!ocr.CopyButton.IsEnabled,"actual OCR failed recognizer never fabricates text");
            shell.CloseFromOutside();Check(shell.PageOpen,"actual local OCR page remains available during external local chooser handling");
            shell.ClosePage();
            var picker=new FixturePickerSession();var color=new PickerPreview(true,picker,_=>{copies++;return Task.CompletedTask;});
            shell.OpenTool(Ui.Pick("Пипетка","Color picker"),color);
            Capture(shell,$"{lang}-wide-parallel-tool-color-idle-100",false,1);
            Check(picker.Starts==0&&color.State==PickerPreview.Stage.Idle,"safe detached native picker doesn't sample actual screen");
            color.BeginSelection();
            byte[] pix=new byte[13*13*4];for(int i=0;i<pix.Length;i+=4){pix[i]=255;pix[i+1]=185;pix[i+2]=156;pix[i+3]=255;}
            var swatch=BitmapSource.Create(13,13,96,96,PixelFormats.Bgra32,null,pix,52);swatch.Freeze();
            picker.Show(swatch,"#9CB9FF");picker.Pick("#9CB9FF");
            Check(color.SelectedHex=="#9CB9FF"&&color.Rgb.Text.Contains("156")&&copies==0,"actual selected synthetic pixel readback, no auto-copy");
            ToolMatrix("color-selected",()=>{Inside(shell,color.Preview,"actual selected sample image");Inside(shell,color.Hex,"actual complete HEX");Inside(shell,color.Rgb,"actual RGB");Inside(shell,color.PrimaryButton,"actual explicit color copy");});
            shell.ClosePage();Check(picker.Stops>=1&&copies==0,"closing color route stops injected session without clipboard write");
        }
        finally
        {
            if(shell.PageOpen)shell.ClosePage();shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
            System.Threading.SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    static void CheckInputLane(System.Windows.Controls.TextBox box,string label)
    {
        var host=box.Template.FindName("PART_ContentHost",box) as ScrollViewer;
        var caret=box.GetRectFromCharacterIndex(0);
        Check(host!=null&&host.ViewportHeight>=caret.Height-.5&&host.ScrollableHeight<.5&&caret.Top>=0&&caret.Bottom<=box.ActualHeight+.5,
            $"actual {label} full input/caret vertical viewport {host?.ViewportHeight:F2}/{caret.Height:F2}");
    }
    static void CheckCalendarEditorText(AgendaPage calendar)
    {
        var realized=Find<System.Windows.Controls.TextBox>(calendar).Where(t=>t.Visibility==Visibility.Visible&&t.ActualHeight>1&&t.Template?.FindName("PART_ContentHost",t) is ScrollViewer{ViewportHeight:>0}).ToArray();
        Check(realized.Any(t=>InputField.GetPlaceholder(t)==Ui.Pick("Название события","Event title")),"actual calendar title uses shared native placeholder");
        foreach(var box in realized.Where(t=>t.Text.Length>0))CheckInputLane(box,"calendar field");
        Check(Find<AgendaPickerField>(calendar).Count()==2&&!realized.Any(t=>t.ToolTip?.ToString()=="YYYY-MM-DD HH:mm"),"actual calendar uses native date/time selectors instead of textboxes");
        foreach(var field in Find<AgendaPickerField>(calendar))foreach(var button in new[]{field.DateAction,field.TimeAction}.Where(b=>b.Visibility==Visibility.Visible))
        {
            var label=Find<TextBlock>(button).Last();
            var expected=new FormattedText(label.Text,System.Globalization.CultureInfo.InvariantCulture,System.Windows.FlowDirection.LeftToRight,
                new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),label.FontSize,System.Windows.Media.Brushes.White,VisualTreeHelper.GetDpi(label).PixelsPerDip);
            Check(label.ActualWidth>=expected.WidthIncludingTrailingWhitespace-.5,"whole calendar selector date/time including minute digits fits actual narrow control");
        }
        foreach(var button in Find<Button>(calendar).Where(b=>b.Content is string title&&(title.StartsWith("30 ")||title.StartsWith("60 ")||title.StartsWith("120 "))))
        {
            var expected=new FormattedText((string)button.Content,System.Globalization.CultureInfo.InvariantCulture,System.Windows.FlowDirection.LeftToRight,
                new Typeface(button.FontFamily,button.FontStyle,button.FontWeight,button.FontStretch),button.FontSize,System.Windows.Media.Brushes.White,VisualTreeHelper.GetDpi(button).PixelsPerDip);
            Check(button.ActualWidth-button.Padding.Left-button.Padding.Right-button.BorderThickness.Left-button.BorderThickness.Right>=expected.WidthIncludingTrailingWhitespace,
                "whole actual duration preset label fits actual narrow hit target");
        }
    }

    internal static void RunCalendarPickers()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-calendar-picker-shell-");
        try{foreach(bool en in new[]{false,true})
        {
            var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try
            {
                var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6);
                shell.CapsuleMode=CapsuleStyle.Notch;shell.Configure(p);shell.Toggle();shell.ShowCompactTab(CompactTab.Calendar,false);
                var calendar=(AgendaPage)shell.CurrentWidget!;calendar.RenderEntries([]);CheckCalendarPickersShell(shell,calendar,en?"en":"ru");
            }
            finally{shell.Close();}
        }}finally{folder.Delete(true);}
    }

    static void CheckCalendarPickersShell(Capsule shell,AgendaPage calendar,string lang)
    {
        calendar.Edit();
        void Matrix(string state,Action inspect)
        {
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-calendar-{state}-{dpi*100:0}",portrait,dpi);
                    inspect();
                }
            }
        }
        var fields=Find<AgendaPickerField>(calendar).ToArray();Check(fields.Length==2,"actual picker form owns start and end selectors");
        var start=fields[0];var end=fields[1];var original=start.Value;var selectedDay=calendar.SelectedDate;
        Matrix("picker-editor",()=>
        {
            CheckCalendarEditorText(calendar);foreach(var field in fields){Inside(shell,field.DateAction,"actual calendar date selector reachable");Inside(shell,field.TimeAction,"actual calendar time selector reachable");}
            Check(Find<Button>(calendar).Count(x=>x.Tag is Agenda.EventColor)==6,"actual six event color actions in editor");
        });
        start.DateAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var chooser=Find<MonthWidget>(calendar).Last();
        Matrix("picker-date",()=>
        {
            var cells=Find<Button>(chooser).Where(x=>x.Tag is DateTime).ToArray();Check(cells.Length==42,"actual bounded date picker has 42 reachable cells");
            foreach(var cell in cells)Inside(shell,cell,"actual date picker day hit target");
        });
        Check(chooser.MovePicker(original.Date,System.Windows.Input.Key.Right)&&start.Value==original,"keyboard date arrow does not prematurely commit");
        Capture(shell,$"{lang}-wide-top-parallel-calendar-picker-date-keyboard-100",false,1);
        var nextDay=original.Date.AddDays(1);Find<Button>(chooser).Single(b=>b.Tag is DateTime day&&day==nextDay).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(calendar.IsDialogOpen&&start.Value.Date==nextDay&&calendar.SelectedDate==selectedDay,"actual picker date commits only draft, not underlying agenda selection");
        start.TimeAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));var time=Find<AgendaTimeChooser>(calendar).Single();
        Matrix("picker-time",()=>
        {
            Inside(shell,time.Hours,"actual hour selection lane");Inside(shell,time.Minutes,"actual minute selection lane");Inside(shell,time.Done,"actual confirm time hit target");
            Check(time.Hours.Items.Count==24&&time.Minutes.Items.Count==60,"actual complete hour/minute choices");
            foreach(var lane in new[]{time.Hours,time.Minutes})
            {var row=(ListBoxItem)lane.ItemContainerGenerator.ContainerFromIndex(lane.SelectedIndex);var scroll=Find<ScrollViewer>(lane).First();
                var bounds=row.TransformToAncestor(scroll).TransformBounds(new Rect(0,0,row.ActualWidth,row.ActualHeight));
                Check(bounds.Top>=-.5&&bounds.Bottom<=scroll.ViewportHeight+.5,"actual initial selected time row visible after deferred native reveal");}
        });
        time.Hours.SelectedIndex=23;time.Minutes.SelectedIndex=55;time.Done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(start.Value==nextDay.AddHours(23).AddMinutes(55)&&end.Value==nextDay.AddDays(1).AddMinutes(55),"actual time selection preserves duration across midnight");
        var all=Find<Button>(calendar).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==Ui.Pick("Событие на весь день","All-day event"));
        Find<Button>(calendar).Single(b=>Equals(b.Tag,Agenda.EventColor.Purple)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Matrix("picker-allday",()=>
        {
            Check(start.TimeAction.Visibility==Visibility.Collapsed&&end.TimeAction.Visibility==Visibility.Collapsed,"actual all-day editor hides both clock selectors");
            Inside(shell,start.DateAction,"all-day first date reachable");Inside(shell,end.DateAction,"all-day last date reachable");
            Check(System.Windows.Automation.AutomationProperties.GetItemStatus(Find<Button>(calendar).Single(b=>Equals(b.Tag,Agenda.EventColor.Purple)))==Ui.Pick("Выбрано","Selected"),"actual selected color survives all-day toggle");
        });
        Check(calendar.TryCloseDialog()&&!calendar.IsDialogOpen&&calendar.SelectedDate==selectedDay,"calendar picker shell cancellation preserves agenda and never saves synthetic draft");
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
    }
    static void CheckParallelDevices(Capsule shell,string lang)
    {
        shell.ShowCompactTab(CompactTab.Devices,false,remember:false);
        var scroll=(ScrollViewer)shell.CurrentWidget!;var page=(Batteries)scroll.Content;var rows=(DeviceRows)page.Children[1];
        Batteries.DeviceReading[] known=[new("mouse","Fixture mouse",82),new("keyboard","Wireless keyboard",48),new("sony","WH-1000XM6",9,Connected:true),
            new("usb","USB headset",null,Powered:true),new("controller","Controller",64,Charging:true)];
        Batteries.DeviceReading[] many=known.Concat(new Batteries.DeviceReading[]{new("phone","Phone",75),new("travel","Travel mouse",53),new("headset","Second headset",45)}).ToArray();
        void CaptureMatrix(Batteries.DeviceReading[] entries,string phase,bool compact)
        {
            page.RenderSnapshot(entries,[]);
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-devices-{phase}-{dpi*100:0}",portrait,dpi);
                    if(portrait)CheckPlayerNav(shell,portrait,dpi,CompactTab.Devices);else CheckNav(shell,portrait,dpi,all:true);
                    var cards=rows.Children.OfType<DeviceCard>().ToArray();
                    Check(cards.Length==entries.Length&&rows.Columns==(portrait?Math.Min(5,Math.Clamp((int)(rows.ActualWidth/92),1,5)):5),
                        "actual battery rows use measured responsive capacity");
                    Check(cards.All(c=>Find<Grid>(c).Any(g=>Equals(g.Tag,"device-ring")&&Math.Abs(g.ActualWidth-(compact?40:68))<.2)&&
                        !Find<Button>(c).Any(b=>Equals(b.Tag,"device-detail-action"))),"Parallel ring sizes exact; no duplicate Sony detail action on battery card");
                    Check(cards.Sum(c=>Find<Button>(c).Count(b=>Equals(b.Tag,"device-open-sony")))==entries.Count(d=>WinNotch.Headphones.SonyProtocol.IsXm6(d.Name)),"exact one contextual action per supported XM6, no alternate gear");
                    foreach(var card in cards)Inside(shell,card,"actual battery card");
                    Check(scroll.ScrollableHeight<=1,"all battery cards fit when work area permits without phantom scroll");
                    var positions=cards.Select(card=>card.TransformToAncestor(rows).TransformBounds(new Rect(new Point(),card.RenderSize))).GroupBy(r=>Math.Round(r.Top)).ToArray();
                    var last=positions.Last().ToArray();Check(Math.Abs((last.Min(r=>r.Left)+last.Max(r=>r.Right))/2-rows.ActualWidth/2)<=1.5,"actual final row centered");
                    if(!portrait)Check(Math.Abs(shell.Body.Clip.Bounds.Width-760)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-(compact?300:220)-(edge==DockEdge.Top?0:24))<.2,
                        "roomy battery shape matches approved normal/many dimensions");
                }
            }
        }
        CaptureMatrix(known,"normal",false);CaptureMatrix(many,"many",true);
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        page.RenderSnapshot([new("mouse","Fixture mouse",82),new("keyboard","Keyboard",null),new("sony","WH-1000XM6",100,Connected:false),
            new("usb","USB headset",null,Powered:true)],[]);
        Capture(shell,$"{lang}-wide-parallel-devices-unknown-100",false,1);
        var actual=rows.Children.OfType<DeviceCard>().ToArray();
        TextBlock Value(DeviceCard card)=>Find<TextBlock>(card).Single(t=>Equals(t.Tag,"device-value"));
        TextBlock Status(DeviceCard card)=>Find<TextBlock>(card).Single(t=>Equals(t.Tag,"device-status"));
        Check(Value(actual[0]).Text=="82%"&&Value(actual[1]).Text=="—"&&Value(actual[2]).Text=="—"&&Value(actual[3]).Text=="—"&&
            new[]{Status(actual[1]).Text,Status(actual[2]).Text,Status(actual[3]).Text}.Distinct().Count()==3,
            "unknown, disconnected with stale level, and explicitly powered state remain distinct and never fake zero");
        Check(Math.Abs(shell.Body.Clip.Bounds.Width-620)<.2&&shell.Body.Clip.Bounds.Height>=199.8&&shell.Body.Clip.Bounds.Height<=204,"small battery inventory remains 620x200 nominal with measured Sony affordance content "+shell.Body.Clip.Bounds);
        page.RenderSnapshot([new("zero","Fixture zero",0),new("warning","Fixture warning",20),new("normal","Fixture normal",50),new("charging","Fixture charging",9,Charging:true)],[]);
        Capture(shell,$"{lang}-wide-parallel-devices-thresholds-100",false,1);
        actual=rows.Children.OfType<DeviceCard>().ToArray();
        Check(Value(actual[0]).Text=="0%"&&Value(actual[0]).Foreground==WinNotch.Widgets.Parallel.Danger&&
            Value(actual[1]).Foreground==WinNotch.Widgets.Parallel.Warning&&Value(actual[2]).Foreground==WinNotch.Widgets.Parallel.Ink&&
            Value(actual[3]).Foreground==WinNotch.Widgets.Parallel.Positive,"measured zero and real 20/50/charging threshold colors");
        page.RenderSnapshot([],[]);
        Capture(shell,$"{lang}-wide-parallel-devices-empty-100",false,1);
        Check(rows.Children.OfType<DeviceCard>().Count()==0&&Math.Abs(shell.Body.Clip.Bounds.Width-460)<.2&&Math.Abs(shell.Body.Clip.Bounds.Height-160)<.2,
            "actual empty battery inventory has no fake powered devices or unnecessary space");
        shell.ShowCompactTab(CompactTab.System,false,remember:false);
    }

    static Point[] CheckPlayerNav(Capsule shell,bool portrait,double dpi,CompactTab expectedTab=CompactTab.Player)
    {
        var actual=CheckNav(shell,portrait,dpi,all:false);
        var buttons=Field<Button[]>(shell,"compactButtons");var more=Field<Button>(shell,"compactOverflow");
        var primary=Enumerable.Range(0,buttons.Length).Where(i=>buttons[i]?.Visibility==Visibility.Visible).Select(i=>(CompactTab)i).ToArray();
        var secondary=more.ContextMenu!.Items.OfType<MenuItem>().Select(i=>(CompactTab)i.Tag).ToArray();
        Check(primary.Contains(expectedTab)&&primary.Concat(secondary).Distinct().Count()==11&&
            SectionNavigation.Order.All(t=>primary.Contains(t)||secondary.Contains(t))&&secondary.Length>0&&
            more.ContextMenu.Items.OfType<MenuItem>().All(i=>i.IsEnabled&&i.Focusable),
            "all eleven configured routes reachable; active compact route visible, overflow menu real keyboard items");
        var bound=Inside(shell,more,"actual overflow target");
        var clock=Field<TextBlock>(shell,"compactClock");
        Check(!bound.IntersectsWith(Inside(shell,clock,"fixed Player clock"))&&
            buttons.Where(b=>b?.Visibility==Visibility.Visible).All(b=>!bound.IntersectsWith(Inside(shell,b,"primary Player target"))),
            "overflow target not occluding primary nav or clock");
        var context=Field<TextBlock>(shell,"compactContextLabel");
        if(expectedTab==CompactTab.Player&&!shell.Player.NoSession&&shell.Player.HeaderSource.Length>0)
        {
            Inside(shell,context,"actual source header label");
            Check(context.Text==shell.Player.HeaderSource&&Equals(context.ToolTip,shell.Player.HeaderSource),"actual provider source, no unsupported chooser");
        }
        return actual.Append(bound.TopLeft).ToArray();
    }
    static void CheckPlayerLayout(Capsule shell,bool active)
    {
        var b=shell.Body.Clip.Bounds;bool side=shell.Position.Edge is DockEdge.Left or DockEdge.Right;
        Check(Math.Abs(b.Height-(active?216:198)-(side?24:0))<.2,"Player active/idle nominal content height and side shoulders");
        if(Target(shell,"width")>=(side?440:416)-.1)Check(Math.Abs(b.Width-440)<.2,"roomy Player exact 440-DIP shape no giant empty width");
        var play=Inside(shell,shell.Player.Toggle,"actual center transport");
        Check(Math.Abs(play.Left+play.Width/2-(b.Left+b.Width/2))<.75,"Play/Pause remains centered regardless of state or edge");
        foreach(var element in new FrameworkElement[]{shell.Player.Title,shell.Player.Seek,shell.Player.Previous,shell.Player.Next})
            Inside(shell,element,"visible complete Player control "+element.Name);
        Check(shell.Player.VolumeStrip.Visibility==Visibility.Visible&&shell.Player.SonyControl.Visibility==Visibility.Collapsed&&
            !shell.Player.Volume.IsEnabled&&!shell.Player.Mute.IsEnabled&&shell.Player.Percent.Text=="—"&&
            shell.Player.Toggle.IsEnabled==active&&shell.Player.Seek.IsEnabled==active&&shell.Player.Previous.IsEnabled==active&&shell.Player.Next.IsEnabled==active,
            "actual media commands disabled when idle; distinct system volume visible but disabled without reported audio route");
        Inside(shell,shell.Player.VolumeStrip,"complete distinct volume strip");
    }

    static bool ExactBrush(Brush? brush,string hex)=>brush is SolidColorBrush solid&&solid.Color==(Color)ColorConverter.ConvertFromString(hex);
    static void CheckCodexMeters(UsagePage usage,int blue,int amber)
    {
        var codex=Find<Border>(usage).Single(b=>Equals(b.Tag,AiUsageProviders.Codex));
        Check(Find<Border>(codex).Count(b=>ExactBrush(b.Background,"#78A8FF"))==blue&&
            Find<Border>(codex).Count(b=>ExactBrush(b.Background,"#E5C890"))==amber,"Codex identity rail and healthy quota bars blue; actual warning gauge keeps amber");
        Check(ExactBrush(Parallel.Provider(AiUsageProviders.Claude),"#E5A385")&&ExactBrush(Parallel.Provider(AiUsageProviders.Antigravity),"#9CB9FF")&&
            ExactBrush(Parallel.Provider(AiUsageProviders.Cursor),"#D4D5DF")&&ExactBrush(Parallel.Positive,"#6CC892")&&ExactBrush(Parallel.Danger,"#E78284"),
            "other providers and green/red shared semantics unchanged");
    }
    // Real detached capsule, not the isolated quota pair: the reset label is
    // owned by Readings and its text baseline can diverge from both quota labels.
    internal static void RunCollapsedQuotaAlignment()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-quota-alignment-");
        var failures=new List<string>();
        try{foreach(bool en in new[]{false,true})
        {
            string lang=en?"en":"ru";var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try
            {
                shell.CapsuleMode=CapsuleStyle.Notch;
                var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,
                    Strip:StripWidgets.Codex|StripWidgets.Clock,CollapsedQuotaReset:true);
                shell.Configure(p);
                var readings=new Readings(shell.Feeds){Height=32,VerticalAlignment=VerticalAlignment.Top};
                typeof(Capsule).GetField("readings",Hidden)!.SetValue(shell,readings);shell.Body.Children.Insert(0,readings);
                SetProperty(shell.Feeds,"CodexInstalled",true);
                var reset=DateTimeOffset.UtcNow.AddDays(6).AddHours(10).AddMinutes(5);
                foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
                foreach(var density in new[]{CollapsedDensity.Compact,CollapsedDensity.Standard,CollapsedDensity.Detailed})
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    bool side=edge!=DockEdge.Top;int percentage=density==CollapsedDensity.Compact?12:69;
                    SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{new(84,300,DateTimeOffset.UtcNow.AddHours(4)),new(percentage,10080,reset)});
                    shell.SetDock(new DockPosition("Synthetic",edge,true));
                    shell.Configure(p with{Density=density});readings.Update();
                    string label=$"{lang}-{edge.ToString().ToLowerInvariant()}-{density.ToString().ToLowerInvariant()}-{dpi*100:0}";
                    Capture(shell,$"quota-reset-alignment-{label}",side,dpi);
                    var pair=Field<QuotaPair>(readings,side?"sidePair":"pair");
                    var time=Field<TextBlock>(readings,side?"sideReset":"countdown");
                    var quotaValue=(TextBlock)pair.Children[2];var quotaName=(TextBlock)pair.Children[1];
                    Check(time.Visibility==Visibility.Visible&&time.Text==(en?(side?"6d\n10h":"6d 10h"):(side?"6д\n10ч":"6д 10ч")),"actual long reset text "+label);
                    Inside(shell,time,"actual long reset hit and text target "+label);
                    var root=(FrameworkElement)shell.Content;
                    var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    bmp.Render(root);byte[] pixels=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(pixels,bmp.PixelWidth*4,0);
                    Rect Ink(TextBlock t)
                    {
                        var b=t.TransformToAncestor(root).TransformBounds(new Rect(new Point(),t.RenderSize));
                        int l=Math.Max(0,(int)Math.Floor(b.Left*dpi)),r=Math.Min(bmp.PixelWidth,(int)Math.Ceiling(b.Right*dpi));
                        int a=Math.Max(0,(int)Math.Floor(b.Top*dpi)),z=Math.Min(bmp.PixelHeight,(int)Math.Ceiling(b.Bottom*dpi));
                        int x0=r,y0=z,x1=-1,y1=-1;
                        for(int y=a;y<z;y++)for(int x=l;x<r;x++)
                        {
                            int i=(y*bmp.PixelWidth+x)*4;
                            if(Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]))<65||pixels[i+3]<120)continue;
                            x0=Math.Min(x0,x);y0=Math.Min(y0,y);x1=Math.Max(x1,x);y1=Math.Max(y1,y);
                        }
                        return x1<x0?Rect.Empty:new Rect(x0,y0,x1-x0+1,y1-y0+1);
                    }
                    var resetInk=Ink(time);Check(!resetInk.IsEmpty,"actual rendered reset ink "+label);
                    if(density==CollapsedDensity.Compact){Check(quotaValue.Visibility==Visibility.Collapsed,"critical S reset without fake percentage "+label);continue;}
                    var valueInk=Ink(quotaValue);Check(!valueInk.IsEmpty&&quotaValue.Text=="69%","rendered actual minimum "+label);
                    double Baseline(TextBlock t)=>t.TransformToAncestor(root).Transform(new Point(0,t.BaselineOffset)).Y*dpi;
                    double Center(Rect ink,bool alongX)=>alongX?ink.Left+ink.Width/2:ink.Top+ink.Height/2;
                    double inkDelta=Math.Abs(Center(resetInk,side)-Center(valueInk,side));
                    double baselineDelta=side?0:Math.Abs(Baseline(time)-Baseline(quotaValue));
                    // Side labels are upright in successive rows; constrain their
                    // actual optical x-centre, not their different row baselines.
                    // Top labels share a real line baseline and near optical centre.
                    string metrics=$"{label} baseline delta={baselineDelta:F2}px ink-centre delta={inkDelta:F2}px reset={resetInk} quota={valueInk} fonts={time.FontSize:F1}/{quotaValue.FontSize:F1}";
                    Console.WriteLine("MEASURE "+metrics);
                    if((!side&&baselineDelta>.15)||inkDelta>Math.Max(1.5,1.2*dpi))failures.Add(metrics);
                    if(density==CollapsedDensity.Detailed)
                    {
                        var nameInk=Ink(quotaName);Check(!nameInk.IsEmpty&&quotaName.Text=="Codex","rendered actual detailed label "+label);
                        if(!side&&Math.Abs(Baseline(time)-Baseline(quotaName))>.15)failures.Add(label+" reset/name baseline differs");
                    }
                }
            }
            finally{shell.StopFeeds();shell.Close();}
        }}
        finally{folder.Delete(true);}
        Check(failures.Count==0,"reset ink and baseline alignment: "+string.Join(" | ",failures));
    }

    internal static void RunCollapsedSpacing()=>RunCollapsedSpacing(false);
    internal static void RunCollapsedSpacing(bool compareOption)
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-quota-spacing-");
        try{foreach(bool en in new[]{false,true})
        {
            string lang=en?"en":"ru";var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
            try
            {
                shell.CapsuleMode=CapsuleStyle.Notch;
                var p=new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6,
                    Strip:StripWidgets.Codex|StripWidgets.Performance|StripWidgets.Devices|StripWidgets.Weather|StripWidgets.Clock,CollapsedQuotaReset:true);
                shell.Configure(p);
                var readings=new Readings(shell.Feeds){Height=32,VerticalAlignment=VerticalAlignment.Top};
                typeof(Capsule).GetField("readings",Hidden)!.SetValue(shell,readings);shell.Body.Children.Insert(0,readings);
                SetProperty(shell.Feeds,"CodexInstalled",true);
                var reset=DateTimeOffset.UtcNow.AddDays(6).AddHours(10).AddMinutes(5);
                SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{new(84,300,DateTimeOffset.UtcNow.AddHours(4)),new(69,10080,reset)});
                SetProperty(shell.Feeds,"Weather",new Forecast("Synthetic city",7,0,3,44,[]));
                SetProperty(shell.Feeds,"Load",new PerformanceSample.Values(28,57,46,3600));
                shell.Feeds.RecordDeviceCharges([new("fixture-critical","Fixture critical",4,1),new("fixture-low","Fixture low",12,2)]);
                foreach(var density in new[]{CollapsedDensity.Compact,CollapsedDensity.Standard,CollapsedDensity.Detailed})
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    shell.Configure(p with{Density=density});readings.Update();
                    string label=$"{lang}-{density.ToString().ToLowerInvariant()}-{dpi*100:0}";
                    Capture(shell,$"quota-spacing-{label}",false,dpi);
                    var pair=Field<QuotaPair>(readings,"pair");
                    var time=Field<TextBlock>(readings,"countdown");
                    var cpu=Field<Gauge>(readings,"cpu");var gpu=Field<Gauge>(readings,"gpu");var ram=Field<Gauge>(readings,"ram");
                    var batteries=Field<StackPanel>(readings,"batteries");var weather=Field<TextBlock>(readings,"weather");var clock=Field<TextBlock>(readings,"time");
                    Rect Box(FrameworkElement element)=>element.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),element.RenderSize));
                    double Gap(FrameworkElement a,FrameworkElement b)=>Box(b).Left-Box(a).Right;
                    var items=new List<(string name,FrameworkElement view)>{("quota",pair)};
                    if(time.Visibility==Visibility.Visible)items.Add(("reset",time));
                    items.AddRange([("cpu",cpu),("gpu",gpu),("ram",ram),("battery",batteries),("weather",weather),("clock",clock)]);
                    foreach(var item in items)Inside(shell,item.view,"actual populated "+item.name+" "+label);
                    var clip=shell.Body.Clip.Bounds;double left=Box(pair).Left-clip.Left,right=clip.Right-Box(clock).Right;
                    string gaps=string.Join(", ",items.Zip(items.Skip(1)).Select(q=>$"{q.First.name}/{q.Second.name}={Gap(q.First.view,q.Second.view):F1}"));
                    if(density==CollapsedDensity.Detailed)
                        gaps+=$", bars/name={Gap((FrameworkElement)pair.Children[0],(FrameworkElement)pair.Children[1]):F1}, name/value={Gap((FrameworkElement)pair.Children[1],(FrameworkElement)pair.Children[2]):F1}";
                    gaps+=$", battery/battery={Gap((FrameworkElement)batteries.Children[0],(FrameworkElement)batteries.Children[1]):F1}";
                    Console.WriteLine($"SPACING {label} width={clip.Width:F1} outerLeft={left:F1} outerRight={right:F1} leading={readings.LeadingWidth:F1}/{Field<StackPanel>(readings,"leadingPanel").ActualWidth:F1} trailing={readings.TrailingWidth:F1}/{Field<StackPanel>(readings,"trailingPanel").ActualWidth:F1} actualReadings={readings.ActualWidth:F1} {gaps}");
                    Check(items.Zip(items.Skip(1)).All(q=>Gap(q.First.view,q.Second.view)>=2.5),"no populated group overlap on first native frame "+label);
                    Check(Math.Abs(left-right)<1.1,"symmetric actual outer inset "+label);
                    double expectedGroup=density==CollapsedDensity.Detailed?10:8;
                    Check(Math.Abs(Gap(cpu,gpu)-expectedGroup)<.2&&Math.Abs(Gap(ram,batteries)-expectedGroup)<.2&&Math.Abs(Gap(weather,clock)-expectedGroup)<.2,"wide Large uses approved 10-DIP module gaps; S/M remain 8 DIP "+label);
                    double wideWidth=clip.Width;
                    Capture(shell,$"quota-spacing-{lang}-portrait-{density.ToString().ToLowerInvariant()}-{dpi*100:0}",true,dpi);
                    var narrowItems=items.Where(item=>item.view.Visibility==Visibility.Visible).ToArray();
                    Console.WriteLine($"NARROW {label} width={shell.Body.Clip.Bounds.Width:F1} monitor={510/dpi:F1} fit={Field<int>(readings,"topFit")}");
                    Check(shell.Body.Clip.Bounds.Width<=510/dpi+.1,"responsive actual strip fits narrow monitor "+label);
                    var stage=Field<int>(readings,"topFit");bool roomy=Field<bool>(readings,"wideDetailedSpacing");
                    double fitGap=roomy?10:stage>=7?4:stage>=6?6:8;
                    Check((!roomy||density==CollapsedDensity.Detailed&&stage==0)&&Math.Abs(Gap(cpu,gpu)-fitGap)<.2,"10-DIP treatment only with all Large details fitted; narrow fallback stays local "+label);
                    Check(narrowItems.Zip(narrowItems.Skip(1)).All(q=>Gap(q.First.view,q.Second.view)>=2.5),"no narrow populated groups overlap "+label);
                    foreach(var item in narrowItems)Inside(shell,item.view,"narrow visible route "+item.name);
                    Check(pair.Visibility==Visibility.Visible&&cpu.Visibility==Visibility.Visible&&gpu.Visibility==Visibility.Visible&&ram.Visibility==Visibility.Visible&&
                        weather.Visibility==Visibility.Visible&&clock.Visibility==Visibility.Visible&&batteries.Children.Count==2&&
                        Find<TextBlock>(batteries).Any(t=>t.Text=="4%")&&batteries.Children.OfType<FrameworkElement>().Any(e=>e.ToolTip?.ToString()?.Contains("12%")==true),
                        "all configured modules and both critical battery identities, 4% visible and 12% accessible "+label);
                    Check(pair.ToolTip?.ToString()?.Contains("69%")==true&&weather.ToolTip?.ToString()?.Contains("7°")==true,"all hidden optional data accessible in honest full tooltip "+label);
                    var saved=Field<Preferences>(shell,"sectionPreferences");
                    Check(saved.Density==density&&saved.CollapsedQuotaReset&&saved.CollapsedWeatherTemperature&&saved.CollapsedBatteryPercent,"responsive projection never overwrites saved density or toggles "+label);
                    Capture(shell,$"quota-spacing-{label}-restored",false,dpi);
                    Check(Math.Abs(shell.Body.Clip.Bounds.Width-wideWidth)<.2&&Field<int>(readings,"topFit")==0,"automatic wide restoration without preference rewrite "+label);
                    if(density==CollapsedDensity.Detailed&&dpi==1.5)
                    {
                        if(compareOption)
                        {
                            Capture(shell,$"quota-spacing-{lang}-option-current-10-150",false,dpi);
                            bool actualWide=Field<bool>(readings,"wideDetailedSpacing");
                            void SetWide(bool value)
                            {typeof(Readings).GetField("wideDetailedSpacing",Hidden)!.SetValue(readings,value);typeof(Readings).GetMethod("RecalculateLeading",Hidden)!.Invoke(readings,null);typeof(Readings).GetMethod("UpdateGaps",Hidden)!.Invoke(readings,null);typeof(Readings).GetMethod("UpdateTrailing",Hidden)!.Invoke(readings,[true]);}
                            SetWide(false);Capture(shell,$"quota-spacing-{lang}-option-baseline-8-150",false,dpi);
                            Console.WriteLine($"OPTION {lang} previous 8={shell.Body.Clip.Bounds.Width:F1} vs approved current 10={wideWidth:F1} DIP; fixed outer and intra details");
                            Check(Math.Abs(Gap(cpu,gpu)-8)<.2&&Math.Abs(Gap(ram,batteries)-8)<.2&&Math.Abs(Gap(weather,clock)-8)<.2,"fixture historical comparison renders actual 8-DIP module gaps");
                            SetWide(actualWide);
                        }
                        Capture(shell,$"quota-spacing-{lang}-portrait-detailed-side-transition-150",true,dpi);
                        shell.SetDock(new DockPosition("Synthetic",DockEdge.Right,true));Capture(shell,$"quota-spacing-{lang}-right-detailed-restored-150",true,dpi);
                        Check(Field<QuotaPair>(readings,"sidePair").Density==CollapsedDensity.Detailed&&Field<TextBlock>(readings,"sideReset").Text.Contains("10"+Ui.Pick("ч","h")),"side restores actual upright detail after top responsive projection");
                        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
                    }
                }
                // All nine independently enabled modules, including actual
                // synthetic active timer and media; never send native commands.
                shell.EnsureWorkspace();SetProperty(shell.Tools,"Active",true);shell.LiveTime.Text="25:00";shell.LiveIcon.Text="\uE916";
                shell.Playing=true;shell.Caption.Text="Synthetic long media title";
                shell.MiniCover.ImageSource=new DrawingImage(new GeometryDrawing(System.Windows.Media.Brushes.MediumPurple,null,new RectangleGeometry(new Rect(0,0,20,20))));
                shell.Configure(p with{Density=CollapsedDensity.Detailed,Strip=StripWidgets.All});readings.Update();
                Capture(shell,$"quota-spacing-{lang}-portrait-all-active-150",true,1.5);
                Console.WriteLine($"NARROW ALL {lang} width={shell.Body.Clip.Bounds.Width:F1} monitor=340 fit={Field<int>(readings,"topFit")}");
                Check(shell.Body.Clip.Bounds.Width<=340.1,"all enabled modules including active timer and media fit narrow monitor");
                Check(shell.Live.Visibility==Visibility.Visible&&readings.VisibleBatteryAlerts==2,"all-active fit preserves real timer and both battery signals");
                var activeTargets=new FrameworkElement[]{shell.MiniArt,Field<QuotaPair>(readings,"pair"),Field<Gauge>(readings,"cpu"),Field<Gauge>(readings,"gpu"),Field<Gauge>(readings,"ram"),shell.Live,Field<StackPanel>(readings,"batteries"),Field<TextBlock>(readings,"weather"),Field<TextBlock>(readings,"time")};
                var actualTargets=activeTargets.Select(t=>Inside(shell,t,"actual visible all-active module")).ToArray();
                Check(actualTargets.Zip(actualTargets.Skip(1)).All(q=>q.Second.Left-q.First.Right>=2.5),"no all-active target overlaps on narrow monitor");
                SetProperty(shell.Tools,"Active",false);shell.Playing=false;
            }
            finally{shell.Tools?.Dispose();shell.StopFeeds();shell.Close();}
        }}
        finally{folder.Delete(true);}
    }

    static void CheckCollapsedQuotaInk(Capsule shell,QuotaPair pair,int blue,int amber)
    {
        var fills=Field<Border[]>(pair,"fill");
        Check(fills.Count(b=>b.Height>0&&ExactBrush(b.Background,"#78A8FF"))==blue&&
            fills.Count(b=>ExactBrush(b.Background,"#E5C890"))==amber,"actual collapsed dual bars use blue and existing amber thresholds, no phantom fill");
        Check(shell.Body.Background is SolidColorBrush black&&black.Color==Colors.Black,"no provider glow in collapsed strip");
    }
    static void CheckUsageInk(Capsule shell,UsagePage usage,string[] active)
    {
        var bounds=shell.Body.Clip.Bounds;
        if(active.Length==0){Check(shell.Body.Background is SolidColorBrush black&&black.Color==Colors.Black,"missing, loading, failed/stale or unknown provider has strictly black outer backdrop");return;}
        var brush=shell.Body.Background as DrawingBrush;
        Check(brush is {Drawing:DrawingGroup}&&brush.Viewbox==bounds&&brush.Viewport==bounds&&brush.ViewboxUnits==BrushMappingMode.Absolute&&brush.ViewportUnits==BrushMappingMode.Absolute,
            "actual AI Rev2 light paints the outer existing geometry in absolute coordinates");
        var drawing=(DrawingGroup)brush!.Drawing;
        Check(drawing.Children.Count==active.Length+1&&drawing.Children[0] is GeometryDrawing floor&&ExactBrush(floor.Brush,"#000000"),
            "only actual fresh providers have independent lights over a single black capsule");
        var groups=usage.AmbientGroups(shell.Body);
        Check(groups.Select(g=>g.Id).SequenceEqual(active),"ambient source groups follow real visible fresh quota lanes");
        string[] inks=["#1C3154","#3B2618","#291C41","#303036"];
        string[] ids=[AiUsageProviders.Codex,AiUsageProviders.Claude,AiUsageProviders.Antigravity,AiUsageProviders.Cursor];
        for(int i=0;i<groups.Length;i++)
        {
            var lamp=(GeometryDrawing)drawing.Children[i+1];var ellipse=(EllipseGeometry)lamp.Geometry;var radial=(RadialGradientBrush)lamp.Brush;
            var color=(Color)ColorConverter.ConvertFromString(inks[Array.IndexOf(ids,active[i])]);
            var lane=groups[i].Bounds;bool wide=usage.FourColumns&&bounds.Width>=700;
            Check(Math.Abs(ellipse.Center.X-(lane.Left+lane.Width/2))<.1&&
                Math.Abs(ellipse.Center.Y-(wide?bounds.Top+125+(shell.Position.Edge==DockEdge.Top?0:12):lane.Top+lane.Height*.6))<.1&&
                Math.Abs(ellipse.RadiusX-(wide?104:Math.Min(104,lane.Width*.58)))<.1&&Math.Abs(ellipse.RadiusY-(wide?98:Math.Min(98,lane.Height*.86)))<.1,
                "approved wide light and measured reflowed portrait group remain upright");
            Check(radial.GradientStops.Select(x=>x.Offset).SequenceEqual(new[]{0d,.18,.45,.72,1d})&&
                radial.GradientStops.Select(x=>x.Color.A).SequenceEqual(new byte[]{173,158,83,21,0})&&
                radial.GradientStops.All(x=>x.Color.R==color.R&&x.Color.G==color.G&&x.Color.B==color.B),"exact dim Rev2 alpha falloff and provider-specific peak");
        }
    }

    static void CheckParallelWeather(Capsule shell,WeatherPage page,Forecast forecast,string lang)
    {
        void Brush(bool valid)
        {
            if(!valid){Check(!page.HasFreshAmbient&&shell.Body.Background is SolidColorBrush black&&black.Color==Colors.Black,"unknown/empty/loading/error/stale weather stays strictly black");return;}
            Check(page.HasFreshAmbient&&shell.Body.Background is RadialGradientBrush,"fresh known condition paints outer capsule, not inner panel");
            var ink=(RadialGradientBrush)shell.Body.Background;var b=shell.Body.Clip.Bounds;
            if(!page.WeatherStacked&&b.Width>=700)Check(Math.Abs(b.Width-760)<.1&&Math.Abs(b.Height-(shell.Position.Edge is DockEdge.Left or DockEdge.Right?264:240))<.1,
                "roomy Weather follows approved 760×240 content and 24-DIP side shoulders");
            var region=page.ObservationBounds(shell.Body);
            Check(ink.MappingMode==BrushMappingMode.Absolute&&ink.Center==ink.GradientOrigin&&
                Math.Abs(ink.Center.X-b.X-b.Width*.228)<.01&&
                (page.WeatherStacked&&!region.IsEmpty?
                    Math.Abs(ink.Center.Y-region.Top-region.Height*.4)<.05&&Math.Abs(ink.RadiusY-region.Height*.6)<.05&&
                        ink.Center.Y+ink.RadiusY<=region.Bottom+.1:
                    Math.Abs(ink.Center.Y-b.Y-b.Height*.451)<.01&&Math.Abs(ink.RadiusX-b.Width*.23)<.01&&Math.Abs(ink.RadiusY-b.Height*.64)<.01),
                "distant light maps to actual outer clip; portrait falloff ends before forecast without a separate mask");
            Check(ink.GradientStops.Select(x=>x.Offset).SequenceEqual(new[]{0d,.22,.50,.73,1})&&
                ink.GradientStops.Select(x=>x.Color).SequenceEqual(new[]{System.Windows.Media.Color.FromRgb(0x10,0x20,0x2C),System.Windows.Media.Color.FromRgb(0x0E,0x1A,0x25),System.Windows.Media.Color.FromRgb(0x08,0x10,0x18),System.Windows.Media.Color.FromRgb(0x02,0x06,0x0A),Colors.Black}),
                "exact Rev2.2 distant-light gradient stops with naturally black forecast falloff");
            Check(!Find<Border>(page).Any(x=>x.Name=="WeatherToday")&&Find<Grid>(page).Count(x=>Equals(x.Tag,"weather-forecast-day"))==4&&
                Find<Grid>(page).Count(x=>Equals(x.Tag,"weather-range"))==4,"no nested weather card; four real upcoming forecast rows and shared-range bars");
            var days=forecast.Days.Skip(1).Take(4).ToArray();double low=days.Min(d=>d.Low),high=days.Max(d=>d.High);
            var ranges=Find<Grid>(page).Where(x=>Equals(x.Tag,"weather-range")).ToArray();
            for(int i=0;i<ranges.Length;i++)Check(Math.Abs(ranges[i].ColumnDefinitions[0].Width.Value-(days[i].Low-low)/(high-low))<.0001&&Math.Abs(ranges[i].ColumnDefinitions[2].Width.Value-(high-days[i].High)/(high-low))<.0001,"each forecast day uses the one real temperature domain");
            foreach(var row in Find<Grid>(page).Where(x=>Equals(x.Tag,"weather-forecast-day")))Inside(shell,row,"real forecast row");
            foreach(var metric in Find<StackPanel>(page).Where(x=>x.Name is "WeatherHumidity" or "WeatherWind"))Inside(shell,metric,"real current observation "+metric.Name);
        }
        page.RenderParallelState(forecast,false,"Fixture city",DateTime.Now);
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-weather-{dpi*100:0}",portrait,dpi);
                Brush(true);CheckNav(shell,portrait,dpi,all:true);
            }
        }
        foreach(var (code,state) in new[]{(0,"clear"),(61,"rain"),(71,"snow")})
        {
            page.RenderParallelState(forecast with{Code=code},false,"Fixture city",DateTime.Now);
            foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
            {
                shell.SetDock(new DockPosition("Synthetic",edge,true));
                Capture(shell,$"{lang}-{edge.ToString().ToLowerInvariant()}-parallel-weather-{state}-100",false,1);
                Brush(true);
            }
        }
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));
        foreach(var (state,value,failed,city,at) in new (string,Forecast?,bool,string,DateTime)[]{
            ("unknown",forecast with{Code=999},false,"Fixture city",DateTime.Now),
            ("stale",forecast,true,"Fixture city",DateTime.Now.AddHours(-2)),
            ("empty",null,false,"",default),
            ("loading",null,false,"Fixture city",default),
            ("error",null,true,"Fixture city",default)})
        {
            page.RenderParallelState(value,failed,city,at);
            foreach(bool portrait in new[]{false,true})
            {
                Capture(shell,$"{lang}-{Layout(portrait)}-parallel-weather-{state}-150",portrait,1.5);
                Brush(false);
                if(value is null)Check(!Find<Grid>(page).Any(r=>Equals(r.Tag,"weather-forecast-day")),"empty/loading/error never fabricates future data");
            }
        }
        string longCity=Ui.Pick("Очень длинное название населённого пункта и региона для проверки обрезания","An exceptionally long city name and region for clipping validation");
        page.RenderParallelState(forecast with{Place=longCity},false,"Fixture city",DateTime.Now);
        foreach(bool portrait in new[]{false,true})
        {
            Capture(shell,$"{lang}-{Layout(portrait)}-parallel-weather-long-150",portrait,1.5);
            Brush(true);
            var city=Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity");
            Inside(shell,city,"long city action remains reachable");
            Check(System.Windows.Automation.AutomationProperties.GetName(city).Contains(longCity)&&
                Find<TextBlock>(city).Any(t=>Equals(t.ToolTip,longCity)&&t.TextTrimming==TextTrimming.CharacterEllipsis),"long city label elides without losing full accessible value");
        }
        page.RenderParallelState(forecast,false,"Fixture city",DateTime.Now,fetching:true);
        Capture(shell,$"{lang}-portrait-parallel-weather-refreshing-150",true,1.5);
        Check(Find<Button>(page).Any(b=>b.ToolTip?.ToString()==Ui.Pick("Обновляем прогноз","Updating forecast")&&!b.IsEnabled)&&
            Find<TextBlock>(page).Any(t=>t.Text.Contains(Ui.Pick("Обновляем…","Updating…"))),"real refresh-in-flight is explicit and repeat action disabled");
        page.RenderParallelState(null,true,"Fixture city",default,fetching:true);
        Capture(shell,$"{lang}-portrait-parallel-weather-retrying-150",true,1.5);
        Brush(false);Check(!Find<Button>(page).Any(b=>Equals(b.Content,Ui.Pick("Повторить","Retry"))),"retry in flight cannot launch duplicate work");
        page.RenderParallelState(forecast,false,"Fixture city",DateTime.Now);
        Capture(shell,$"{lang}-wide-parallel-weather-hover-rest-100",false,1);
        var idleInk=(RadialGradientBrush)shell.Body.Background;var idleGeometry=shell.Body.Clip.Bounds;
        var idleColors=idleInk.GradientStops.Select(x=>x.Color).ToArray();var glowArt=Find<System.Windows.Controls.Image>(page).Single(x=>Equals(x.Tag,"weather-hero-art"));
        var artworkBounds=glowArt.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),glowArt.RenderSize));
        page.PresentWeatherHover(true,false);Capture(shell,$"{lang}-wide-parallel-weather-hover-bright-100",false,1);
        Check(ReferenceEquals(shell.Body.Background,idleInk)&&idleInk.GradientStops[0].Color==Color.FromRgb(0x17,0x3B,0x5A)&&idleInk.GradientStops[^1].Color==Colors.Black&&
            !idleInk.GradientStops.Any(x=>x.HasAnimatedProperties)&&shell.Body.Clip.Bounds==idleGeometry&&glowArt.Opacity==.72&&
            glowArt.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),glowArt.RenderSize))==artworkBounds,
            "hover brightens the existing outer radial brush only; exact static clouds and geometry, reduced motion immediate");
        page.PresentWeatherHover(false,true);Check(idleInk.GradientStops.Any(x=>x.HasAnimatedProperties),"enabled hover leave animates outer glow, not artwork");
        page.PresentWeatherHover(false,false);Check(idleInk.GradientStops.Select(x=>x.Color).SequenceEqual(idleColors)&&!idleInk.GradientStops.Any(x=>x.HasAnimatedProperties),"hover leave returns to exact approved idle brush without clocks");
        // Same user-visible City button, real existing editor, cancel without
        // ever saving a city or invoking actual weather network activity.
        Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!shell.PageOpen&&page.CityEditing&&ReferenceEquals(shell.CurrentWidget,page),"actual city selector opens inline editor within Weather");
        var cityInput=Find<System.Windows.Controls.TextBox>(page).Single(b=>Equals(b.Tag,"weather-city-draft"));cityInput.Text=Ui.Pick("Казань, Россия","Kazan, Russia");
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            Capture(shell,$"{lang}-portrait-{edge.ToString().ToLowerInvariant()}-parallel-city-input-{dpi*100:0}",true,dpi);
            CheckInputLane(cityInput,"forecast city");
        }
        shell.CloseFromOutside();Check(!page.CityEditing&&shell.Expanded,"outside cancels inline city without leaving Weather");
        var clock=DateTimeOffset.UtcNow;var hourStart=new DateTimeOffset(clock.Year,clock.Month,clock.Day,clock.Hour,0,0,TimeSpan.Zero).AddHours(1);
        var hours=Enumerable.Range(0,24).Select(i=>new ForecastHour(hourStart.AddHours(i),hourStart.AddHours(i),i%4==0?null:7+i%5,i%4,null,48,20)).ToArray();
        var detail=new ForecastDetail("UTC",TimeSpan.Zero,true,DateOnly.FromDateTime(clock.UtcDateTime),clock,clock,hours);
        page.DetailClock=()=>clock;page.RenderParallelState(forecast with{Detail=detail},false,"Fixture city",DateTime.Now);
        Find<Button>(page).Single(b=>Equals(b.Tag,"weather-current-details")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {shell.SetDock(new DockPosition("Synthetic",edge,true));Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-weather-today-{dpi*100:0}",portrait,dpi);
            var chart=Find<WeatherHourlyChart>(page).Single();Check(page.DetailOpen&&!page.HasFreshAmbient&&chart.Entries.Count==24&&chart.Entries.Select(e=>e.Sample).SequenceEqual(detail.Next24Hours(clock))&&chart.VisibleIndices.Count<=24&&!shell.PageOpen&&chart.ActualWidth>0,"actual detail uses cached truthful 24h graph in width without outer glow");Inside(shell,chart,"actual compact hourly temperature chart");CheckNav(shell,portrait,dpi,all:true);}
        shell.CloseFromOutside();Check(!page.DetailOpen&&shell.Expanded,"outside returns from same Weather detail");
        Capture(shell,$"{lang}-portrait-right-parallel-weather-today-back-150",true,1.5);
        var priorContext=System.Threading.SynchronizationContext.Current;System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        int commits=0;var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.CommitForecastCity=(expected,desired)=>{Check(expected=="Fixture city"&&desired=="Other synthetic city","inline expected raw query and edited value reach durable callback");commits++;return pending.Task;};
        Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<System.Windows.Controls.TextBox>(page).Single(b=>Equals(b.Tag,"weather-city-draft")).Text="Other synthetic city";
        var save=page.CommitInlineCityAsync();Check(page.CitySaving&&commits==1,"actual inline explicit save awaits single durable callback");
        shell.Toggle();shell.ShowCompactTab(CompactTab.Player,false);shell.CloseFromOutside();Check(shell.Expanded&&shell.SelectedTab==CompactTab.Weather&&page.CitySaving,"city durable save cannot be abandoned by collapse, tab, or outside");
        pending.SetException(new IOException("fixture guarded save failure"));AwaitFixture(save);Check(!page.CitySaving&&page.CityEditing&&Find<System.Windows.Controls.TextBox>(page).Single(b=>Equals(b.Tag,"weather-city-draft")).Text=="Other synthetic city","failed city persistence preserves draft");
        shell.CommitForecastCity=null;page.TryCloseParallelDetailOrEdit();System.Threading.SynchronizationContext.SetSynchronizationContext(priorContext);
        page.RenderParallelState(forecast,false,"Fixture city",DateTime.Now);
    }

    static void CheckAlerts(Capsule shell,StackPanel group)
    {
        var badges=group.Children.OfType<FrameworkElement>().ToArray();
        Check(badges.Length==2,"both critical battery signals exist simultaneously");
        var bounds=badges.Select(b=>Inside(shell,b,"critical battery "+b.ToolTip)).ToArray();
        var overlap=Rect.Intersect(bounds[0],bounds[1]);
        Check((overlap.IsEmpty||overlap.Width<=.5||overlap.Height<=.5)&&badges[0].ToolTip?.ToString()?.Contains("4%")==true&&
            badges[1].ToolTip?.ToString()?.Contains("12%")==true&&System.Windows.Automation.AutomationProperties.GetName(badges[0]).Contains("4%")&&
            System.Windows.Automation.AutomationProperties.GetName(badges[1]).Contains("12%")&&
            badges.All(b=>Find<TextBlock>(b).Any(t=>t.Text.Length>0&&t.FontFamily.Source.Contains("Icons"))),
            "both alert icons are visible, separate hit targets with actual percentages via tooltip/UIA at every density");
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    static void CheckParallelSystemLayout(Capsule shell,PerformancePage page)
    {
        Check(page.IsParallel&&page.GraphCount==3&&Enumerable.Range(0,3).All(i=>page.PointCount(i)>0),"all CPU/GPU/RAM history traces retained in Parallel");
        var charts=Field<Grid[]>(page,"charts");var traces=Field<System.Windows.Shapes.Polyline[]>(page,"traces");
        var colors=new[]{WinNotch.Widgets.Parallel.Cpu,WinNotch.Widgets.Parallel.Gpu,WinNotch.Widgets.Parallel.Ram};
        var gauges=Field<Gauge[]>(page,"metricGauge");
        for(int i=0;i<3;i++)
        {
            Check(charts[i].ActualWidth>10&&charts[i].ActualHeight>=12&&traces[i].Stroke==colors[i],"real metric history uses its own distinct semantic ink and measured width");
            var arc=gauges[i].Children.OfType<System.Windows.Shapes.Ellipse>().Last();
            Check(arc.Visibility==Visibility.Visible&&((SolidColorBrush)arc.Stroke).Color==((SolidColorBrush)colors[i]).Color&&arc.StrokeDashArray[0]>0,
                "known metric ring shows the reported nonzero value in its semantic color");
        }
        Check(Find<Button>(page).Count(b=>Equals(b.Tag,"cpu-sort")||Equals(b.Tag,"ram-sort"))==2,
            "only actual supported per-process CPU/RAM sorts are shown");
        if(!page.Stacked)
        {
            var b=shell.Body.Clip.Bounds;bool side=shell.Position.Edge is DockEdge.Left or DockEdge.Right;
            if(Target(shell,"width")>=(side?760:736)-.1)Check(Math.Abs(b.Width-760)<.2&&Math.Abs(b.Height-(side?264:240))<.2,"roomy System exact Parallel 760x240");
            else Check(b.Width<=760.2&&b.Height>=240+(side?24:0),"work area capped System stays within reference width and natural height");
            Check(Field<ScrollViewer>(page,"leftPane").ScrollableHeight<=1&&Field<ScrollViewer>(page,"appsPane").ScrollableHeight<=1,
                "all known compact metrics and ranked processes fit without gratuitous wide scroll");
        }
    }

    static void CaptureLegacyImpulseSystem(LiveData source,string lang,bool portrait,double dpi)
    {
        // Preserve the actual historical palette renderer and its tests as
        // detached component evidence. The active Parallel shell is canonical;
        // it does not pretend the saved old palette is the new visual direction.
        var root=new Border{Background=System.Windows.Media.Brushes.Black,UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Oled.Apply(root.Resources,0);Oled.ApplyImpulse(root.Resources,true);
        var page=new PerformancePage(source,true,true,parallel:false);root.Child=page;
        var width=portrait?320:608;var height=portrait?390:328;
        VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
        var totals=Field<TextBlock[]>(page,"totals");var traces=Field<System.Windows.Shapes.Polyline[]>(page,"traces");
        var palette=new[]{Oled.BrushFrom("#189FFF"),Oled.BrushFrom("#FF63B0"),Oled.BrushFrom("#19D8DE")};
        for(int i=0;i<3;i++)Check(((SolidColorBrush)totals[i].Foreground).Color==palette[i].Color&&((SolidColorBrush)traces[i].Stroke).Color==palette[i].Color,
            "historical Impulse metric colors still render unchanged on its preserved renderer");
        CheckProcessColumns(page);Check(page.SelectionText==Ui.Pick("Выберите процесс","Select a process"),"historical selection footer still concise");
        if(portrait&&page.ResponsiveScroll is {} scroll){scroll.ScrollToEnd();root.UpdateLayout();}
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
        bmp.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create($"artifacts/section-system-legacy-{lang}-{Layout(portrait)}-impulse-{dpi*100:0}.png");png.Save(output);
        root.Child=null;
    }

    static void CheckImpulsePalette(Capsule shell,Preferences original,string lang,string folder)
    {
        bool IsColor(System.Windows.Media.Brush? brush,string hex)=>brush is SolidColorBrush solid&&solid.Color==(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        void Token(FrameworkElement element,string key,string hex)=>Check(IsColor(element.TryFindResource(key) as System.Windows.Media.Brush,hex),"actual Impulse resource "+key+" "+hex);
        var snapshot=shell.Feeds.MonitorSnapshot!;
        var classicSystemSize=shell.FitCompact();
        // Same user preferences, real section route and synthetic readings; only the
        // palette changes. Existing user accent remains independent of semantic ink.
        var impulse=original with{Palette=VisualPalette.Impulse,Accent=0,LastSection=CompactTab.System};
        shell.Configure(impulse);shell.ShowCompactTab(CompactTab.System,false);
        var system=(PerformancePage)shell.CurrentWidget!;
        system.RenderDetails(snapshot);
        Check(!shell.ImpulsePaletteActive&&system.IsParallel,"migrated System uses approved Parallel even with saved historical Impulse preference");
        Check(system.SelectionText==Ui.Pick("Выберите процесс","Select a process"),"Parallel process footer omits redundant read-only filler");
        system.SelectApp(snapshot.Apps[0].Name);
        Check(system.SelectionText.Contains(snapshot.Apps[0].Name)&&system.SelectionText.Contains("CPU"),"selected process retains actual details");
        system.SelectApp(null);
        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            Capture(shell,$"{lang}-{Layout(portrait)}-parallel-system-saved-impulse-{dpi*100:0}",portrait,dpi,portrait?510:1080);
            Token(system,"LinearSurface","#121212");Token(system,"LinearText","#F5F5F7");Token(system,"LinearMuted","#929298");Token(system,"LinearBorder","#171717");
            Token(system,"LinearPositive","#6CC892");
            var totals=Field<TextBlock[]>(system,"totals");var traces=Field<System.Windows.Shapes.Polyline[]>(system,"traces");
            foreach(var (i,color) in new[]{(0,"#0A84FF"),(1,"#FF8FB6"),(2,"#5BE0E2")})
                Check(IsColor(totals[i].Foreground,"#F5F5F7")&&IsColor(traces[i].Stroke,color),"Parallel truthful figures and semantic trace "+color);
            Check(IsColor(system.TryFindResource("Accent") as System.Windows.Media.Brush,Oled.Accents[impulse.Accent].Hex),"saved custom accent is unchanged by Parallel metrics");
            CheckProcessColumns(system);CheckNav(shell,portrait,dpi,all:true);CheckParallelSystemLayout(shell,system);
            if(!portrait&&dpi==1)Check(shell.FitCompact()==classicSystemSize,"saved historical palette does not change current Parallel geometry");
            CaptureLegacyImpulseSystem(shell.Feeds,lang,portrait,dpi);
        }
        var clips=Field<List<ClipBoardPage.Snippet>>(shell,"clips");
        clips.Clear();clips.Add(new("const count = 42;",0,false));clips.Add(new("https://example.org/project/releases",0,false));
        clips.Add(new("#86C9FF",0,false));clips.Add(new(Ui.Pick("Проверить сборку","Check build"),2,true));
        var pixels=new byte[320*180*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=190;pixels[i+1]=132;pixels[i+2]=92;pixels[i+3]=255;}
        var bitmap=BitmapSource.Create(320,180,96,96,PixelFormats.Bgra32,null,pixels,320*4);
        clips.Add(ClipBoardPage.FromImage(bitmap)!);
        shell.ShowCompactTab(CompactTab.Clipboard,false);
        var transfer=(TransferPage)shell.CurrentWidget!;
        var filesList=Field<System.Windows.Controls.ListBox>(transfer.Files,"list");
        var tiles=new[]{new FileShelf.Tile(Path.Combine(folder,"Overview.pdf"),"Overview.pdf","\uEA90","#FF7979","PDF"){Size="84 KB",CreatedAt=new DateTime(2026,12,26)},
            new FileShelf.Tile(Path.Combine(folder,"Cover.png"),"Cover.png","\uEB9F","#BF98FF","PNG"){Size="1.6 MB",CreatedAt=new DateTime(2026,12,28)},
            new FileShelf.Tile(Path.Combine(folder,"Report.txt"),"Report.txt","\uE8A5","#CED5E1","TXT"){Size="12 KB",CreatedAt=new DateTime(2026,12,29)}};
        filesList.ItemsSource=tiles;
        (double Width,double Height) impulseFilesSize=default;
        foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            transfer.SelectFiles(false);
            Capture(shell,$"{lang}-{Layout(portrait)}-impulse-clipboard-{dpi*100:0}",portrait,dpi,portrait?510:1080);
            Check(shell.ImpulsePaletteActive&&transfer.Clipboard.ActualWidth>0,"actual clipboard route uses scoped palette");
            if(!portrait&&dpi==1)impulseFilesSize=shell.FitCompact();
            Token(transfer,"LinearSurface","#101014");
            var rails=Find<System.Windows.Controls.Border>(transfer.Clipboard).Where(b=>Equals(b.Tag,"category-marker")).ToArray();
            Check(rails.Length==clips.Count&&rails.All(b=>b.Width==3&&b.Height==15),"actual rows use compact labeled semantic rails");
            string[] colors=["#AC60FF","#189FFF","#FF63B0","#FFB32A","#19D8DE"];
            for(int i=0;i<rails.Length;i++)Check(IsColor(rails[i].Background,colors[i])&&System.Windows.Automation.AutomationProperties.GetName(rails[i]).Length>0,
                "real clipboard marker has type/group ink and accessible name "+colors[i]);
            var dots=Find<System.Windows.Shapes.Ellipse>(transfer.Clipboard).Where(b=>Equals(b.Tag,"filter-category-marker")).ToArray();
            Check(colors.All(hex=>dots.Any(d=>IsColor(d.Fill,hex))),"filter dots match actual category rails");
            if(portrait)
            {
                transfer.SelectFiles(true);Capture(shell,$"{lang}-portrait-impulse-files-{dpi*100:0}",true,dpi,510);
            }
            var glyphs=Find<TextBlock>(transfer.Files).Where(t=>tiles.Any(tile=>tile.Glyph==t.Text)).ToArray();
            foreach(var tile in tiles)Check(glyphs.Any(g=>g.Text==tile.Glyph&&IsColor(g.Foreground,tile.ImpulseColor)),"file shelf keeps actual metadata and vivid type icon: "+tile.Name);
            Check(filesList.Items.Count==tiles.Length&&clips.Count==5&&tiles.All(t=>!File.Exists(t.FullName)),"palette fixture never creates/deletes or reads real clipboard/files");
        }
        // Unapproved pages and legacy mode keep their exact previous palette;
        // reverting in Settings changes color only, not captured stores.
        shell.ShowCompactTab(CompactTab.Player,false);
        Check(!shell.ImpulsePaletteActive&&IsColor(shell.CurrentWidget!.TryFindResource("LinearSurface") as System.Windows.Media.Brush,"#121214"),"unapproved Player unchanged while Impulse preference stays selected");
        shell.Configure(impulse with{Palette=VisualPalette.Classic});shell.ShowCompactTab(CompactTab.Clipboard,false);
        var rolledBack=(TransferPage)shell.CurrentWidget!;
        Capture(shell,$"{lang}-wide-impulse-rollback-100",false,1,1080);
        Check(shell.FitCompact()==impulseFilesSize,"Clipboard palette and rollback preserve exact geometry at 1080/100");
        Check(!shell.ImpulsePaletteActive&&rolledBack.Files==transfer.Files&&clips.Count==5&&
            IsColor(rolledBack.TryFindResource("LinearSurface") as System.Windows.Media.Brush,"#121212")&&
            Find<System.Windows.Controls.Border>(rolledBack.Clipboard).Count(b=>Equals(b.Tag,"category-marker"))==5,
            "Classic rollback restores approved Parallel rails and colors without replacing shelf or losing clipboard records");
        shell.Configure(original with{Palette=VisualPalette.Classic});shell.ShowCompactTab(CompactTab.Clipboard,false);
        CheckParallelTransfer(shell,(TransferPage)shell.CurrentWidget!,clips,tiles,lang);
        shell.Configure(impulse with{SectionFirst=false,Compact=true});shell.ShowCompactTab(CompactTab.System,false);
        Check(!shell.ImpulsePaletteActive&&IsColor(shell.CurrentWidget!.TryFindResource("LinearCpu") as System.Windows.Media.Brush,"#75BCFF"),"legacy opt-out remains unchanged even with stored Impulse choice");
        shell.Configure(original);shell.ShowCompactTab(CompactTab.System,false);clips.Clear();filesList.ItemsSource=Array.Empty<FileShelf.Tile>();
    }


    static void CheckParallelTransfer(Capsule shell,TransferPage page,List<ClipBoardPage.Snippet> clips,FileShelf.Tile[] tiles,string lang)
    {
        var list=Field<System.Windows.Controls.ListBox>(page.Files,"list");
        var catalog=Field<ClipboardGroupCatalog>(shell,"clipGroups");
        catalog.SetColor(ClipboardGroupCatalog.Work,"#98DBB0");
        var before=DateTimeOffset.UtcNow;
        for(int i=0;i<clips.Count;i++)clips[i]=clips[i] with{CapturedAt=before.AddMinutes(-2-i*3)};
        var work=new ClipBoardPage.Snippet("Synthetic work note",ClipboardGroupCatalog.Work,false,CapturedAt:before.AddMinutes(-18));
        clips.Add(work);page.Clipboard.Render();
        var captureProbe=new List<ClipBoardPage.Snippet>();ClipBoardPage.Remember(captureProbe,"Capture probe");
        Check(captureProbe.Single().CapturedAt is {} captured&&captured>=before&&captured<=DateTimeOffset.UtcNow,"actual capture path records timestamp only upon successful history insertion");
        Button Btn(string tag)=>Find<Button>(page.Clipboard).Single(b=>Equals(b.Tag,tag));
        Button Tab(int id)=>Find<Button>(page.Clipboard).Single(b=>Equals(b.Tag,id));
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Tab(ClipboardGroupCatalog.All));
        bool ColorIs(System.Windows.Media.Brush? brush,string hex)=>brush is SolidColorBrush solid&&solid.Color==(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        foreach(var edge in new[]{DockEdge.Top,DockEdge.Left,DockEdge.Right})
        {
            shell.SetDock(new DockPosition("Synthetic",edge,true));
            foreach(bool portrait in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
            {
                page.SelectFiles(false);Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-clipboard-{dpi*100:0}",portrait,dpi);
                CheckNav(shell,portrait,dpi,all:true);
                bool split=page.ActualWidth>=620;
                Check(page.SplitColumns==split&&page.Clipboard.ActualWidth>0,"Parallel transfer uses real width and responsive single/split layout");
                var marker=Find<System.Windows.Controls.Border>(page.Clipboard).Where(b=>Equals(b.Tag,"category-marker")).ToArray();
                var workDot=Find<System.Windows.Shapes.Ellipse>(Tab(ClipboardGroupCatalog.Work)).Single(b=>Equals(b.Tag,"filter-category-marker"));
                Check(marker.Length==clips.Count&&marker.Count(b=>ColorIs(b.Background,"#98DBB0"))==2&&ColorIs(workDot.Fill,"#98DBB0")&&
                    marker.All(b=>System.Windows.Automation.AutomationProperties.GetName(b).Length>0),"actual All category rails equal explicit assigned group and saved color");
                Check(Find<TextBlock>(page.Clipboard).Count(t=>Equals(t.Tag,"clip-age"))==clips.Count&&Find<TextBlock>(page.Clipboard).Any(t=>Equals(t.Tag,"clip-age")&&t.Text.Contains("2")),
                    "actual capture ages reflect seeded timestamps, not fabricated metadata");
                var selected=Tab(ClipboardGroupCatalog.All);selected.ApplyTemplate();
                Check(selected.Template.FindName("Underline",selected) is Border {Visibility:Visibility.Visible},"exactly one active flat category underline");
                foreach(var name in new[]{"new-group","group-overflow","clear-category"})Inside(shell,Btn(name),"reachable actual transfer action "+name);
                if(split)
                {
                    double total=page.Clipboard.ActualWidth+page.Files.ActualWidth;
                    Check(Math.Abs(page.Clipboard.ActualWidth/total-.6)<.04&&page.Files.ActualWidth>220,"wide transfer real 60/40 content split");
                    var mask=shell.Body.Clip.Bounds;Check(Math.Abs(mask.Width-760)<.2&&Math.Abs(mask.Height-(edge==DockEdge.Top?240:264))<.2,"roomy Clipboard exact Parallel reference geometry");
                    var scroller=Find<ScrollViewer>(list).First();Check(scroller.ScrollableHeight<=1,"three actual file rows fit without gratuitous shelf scroll");
                }
                else
                {
                    page.SelectFiles(true);Capture(shell,$"{lang}-{Layout(portrait)}-{edge.ToString().ToLowerInvariant()}-parallel-files-{dpi*100:0}",portrait,dpi);
                    Check(page.Files.ActualWidth>200,"narrow Files page remains directly reachable");
                }
                var glyphs=Find<TextBlock>(page.Files).Where(t=>tiles.Any(tile=>tile.Glyph==t.Text)).ToArray();
                foreach(var tile in tiles)Check(glyphs.Any(g=>g.Text==tile.Glyph&&ColorIs(g.Foreground,tile.ParallelColor)),"Parallel shelf icon uses only actual file type");
            }
        }
        shell.SetDock(new DockPosition("Synthetic",DockEdge.Top,true));page.SelectFiles(false);
        var overflow=page.Clipboard.BuildParallelGroupOverflowMenu();
        Check(overflow.Items.Count==catalog.FilterIds.Count&&overflow.Items.OfType<MenuItem>().All(item=>item.IsEnabled),"all group IDs reachable through actual overflow menu");
        var workItem=overflow.Items.OfType<MenuItem>().Single(m=>Equals(m.Tag,"overflow-group-"+ClipboardGroupCatalog.Work));
        workItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Capture(shell,$"{lang}-wide-parallel-clipboard-work-100",false,1);
        Check(Find<Button>(page.Clipboard).Count(b=>Equals(b.Tag,"clip-row"))==2,"explicit group filter opens its actual entries");
        Click(Btn("clear-category"));Capture(shell,$"{lang}-wide-parallel-clipboard-confirm-100",false,1);
        Check(page.Clipboard.ClearDialogOpen&&clips.Contains(work)&&Btn("confirm-clear").IsEnabled&&!Btn("clear-category").IsEnabled,"modal clear captures explicit scope without mutating data");
        shell.CloseFromOutside();Check(!page.Clipboard.ClearDialogOpen&&clips.Contains(work),"outside dismissal cancels captured clipboard clear");
        var recopy=work with{Text="Recopy after preview"};clips.Add(recopy);page.Clipboard.Render();
        Click(Btn("clear-category"));var late=work with{Text="New arrival",CapturedAt=before.AddSeconds(1)};clips.Insert(0,late);
        ClipBoardPage.Remember(clips,recopy.Text);page.Clipboard.Render();
        Check(ReferenceEquals(clips[0],recopy)&&recopy.CaptureRevision==1,"recopy retains real row identity and advances capture revision");
        Click(Btn("confirm-clear"));Check(!page.Clipboard.ClearDialogOpen&&!clips.Contains(work)&&clips.Contains(late)&&clips.Contains(recopy)&&clips.Any(c=>c.Favorite),"confirmed clear removes only captured unstarred records, never later arrivals or recopy");
        Click(Tab(ClipboardGroupCatalog.Favorites));Click(Btn("clear-category"));Capture(shell,$"{lang}-wide-parallel-clipboard-favorites-confirm-100",false,1);
        int count=clips.Count;Click(Btn("confirm-clear"));Check(clips.Count==count&&clips.All(c=>!c.Favorite),"favorite clear only unstars; actual history stays");
        Click(Tab(ClipboardGroupCatalog.All));list.SelectAll();Capture(shell,$"{lang}-wide-parallel-files-selected-100",false,1);
        Check(list.SelectedItems.Count==tiles.Length,"actual shelf multi-selection represented");
        shell.ShowCompactTab(CompactTab.Player,false,remember:false);Check(list.SelectedItems.Count==0&&tiles.All(t=>!File.Exists(t.FullName)),"leaving section clears transient selection, never touches files");
        shell.ShowCompactTab(CompactTab.Clipboard,false,remember:false);page=(TransferPage)shell.CurrentWidget!;
        clips.Clear();page.Clipboard.Render();list.ItemsSource=Array.Empty<FileShelf.Tile>();
        Capture(shell,$"{lang}-wide-parallel-transfer-empty-100",false,1);
        Check(!Find<Button>(page.Clipboard).Any(b=>Equals(b.Tag,"clip-row"))&&Find<TextBlock>(page.Files).Any(t=>Equals(t.Tag,"shelf-empty")&&t.Visibility==Visibility.Visible)&&!Find<Button>(page.Files).Single(b=>Equals(b.Tag,"select-all-files")).IsEnabled,"visible empty stores have honest empty state and no fake rows");
    }

    static void CheckProcessColumns(PerformancePage page)
    {
        var rows=Find<System.Windows.Controls.RadioButton>(page).Where(row=>row.Content is Grid).ToArray();
        Check(rows.Length==7,"ranked process rows are rendered");
        foreach(var row in rows)
        {
            var grid=(Grid)row.Content;
            var name=grid.Children.OfType<TextBlock>().Single(t=>Equals(t.Tag,"process-name"));
            var cpu=grid.Children.OfType<TextBlock>().Single(t=>Equals(t.Tag,"process-cpu"));
            var ram=grid.Children.OfType<TextBlock>().Single(t=>Equals(t.Tag,"process-ram"));
            Rect Bounds(TextBlock t)=>new(t.TranslatePoint(new Point(),grid),t.RenderSize);
            var n=Bounds(name);var c=Bounds(cpu);var r=Bounds(ram);
            Check(n.Right+3<=c.Left&&c.Right<=r.Left+.5&&r.Right<=grid.ActualWidth+.5&&n.Width>25,
                "process name and reserved numeric lanes do not overlap at actual shell width");
            Check(Math.Abs(n.Top+n.Height/2-c.Top-c.Height/2)<=1.2&&Math.Abs(c.Top+c.Height/2-r.Top-r.Height/2)<=1.2,
                "all three process columns share a vertically centered baseline");
            foreach(var reading in new[]{cpu,ram})
            {
                var text=new FormattedText(reading.Text,System.Globalization.CultureInfo.CurrentUICulture,System.Windows.FlowDirection.LeftToRight,
                    new Typeface(reading.FontFamily,reading.FontStyle,reading.FontWeight,reading.FontStretch),reading.FontSize,System.Windows.Media.Brushes.White,VisualTreeHelper.GetDpi(reading).PixelsPerDip);
                Check(reading.ActualWidth>=text.WidthIncludingTrailingWhitespace-1.6,"numeric process reading not clipped: "+reading.Text);
            }
            Check(name.TextTrimming==TextTrimming.CharacterEllipsis&&name.TextWrapping==TextWrapping.NoWrap&&Equals(name.ToolTip,name.Text),"long process name safely elides, full name available by tooltip");
        }
    }

    static string Layout(bool portrait)=>portrait?"portrait":"wide";
    static void Capture(Capsule shell,string name,bool portrait,double zoom,int? physicalWidth=null)
    {
        VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(zoom,zoom));
        // Emulate the intended physical work area at the target DPI even when the
        // detached Window itself carries the runner's default native DPI.
        var native=VisualTreeHelper.GetDpi(shell);
        int hostWidth=(int)Math.Round((physicalWidth??(portrait?510:1440))/zoom*native.DpiScaleX);
        int hostHeight=(int)Math.Round(1800/zoom*native.DpiScaleY);
        typeof(Capsule).GetField("dockScreen",Hidden)!.SetValue(shell,new Display("Synthetic",new System.Drawing.Rectangle(0,0,hostWidth,hostHeight),true));
        // Arrange the actual native root at its intended HWND extent, not
        // just the inner Body (its side placement is a real render transform).
        var root=(FrameworkElement)shell.Content;
        double depth=0;
        for(int i=0;i<3;i++)
        {
            shell.UpdateShape();
            foreach(string field in new[]{"width","height","radius","reveal","compact","attachment"})Field<Spring>(shell,field).Advance(2);
            typeof(Capsule).GetMethod("UpdateReveal",Hidden)!.Invoke(shell,null);
            typeof(Capsule).GetMethod("DrawMask",Hidden)!.Invoke(shell,null);
            typeof(Capsule).GetMethod("AlignDock",Hidden)!.Invoke(shell,null);
            depth=Target(shell,"height");
            var size=new Size(shell.Width,Math.Max(shell.Height,depth+4));
            root.Measure(size);root.Arrange(new Rect(new Point(),size));root.UpdateLayout();
            shell.Body.Measure(new Size(952,Math.Max(376,depth+4)));shell.Body.Arrange(new Rect(0,0,952,Math.Max(376,depth+4)));shell.Body.UpdateLayout();
        }
        if(name.Contains("parallel-calendar-picker-time",StringComparison.Ordinal)){shell.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);root.UpdateLayout();shell.Body.UpdateLayout();}
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*zoom),(int)Math.Ceiling(root.ActualHeight*zoom),96*zoom,96*zoom,PixelFormats.Pbgra32);
        bmp.Render(root);
        var bounds=shell.Body.TransformToAncestor(root).TransformBounds(shell.Body.Clip.Bounds);
        int left=Math.Max(0,(int)Math.Floor((bounds.Left-5)*zoom));
        int right=Math.Min(bmp.PixelWidth,(int)Math.Ceiling((bounds.Right+5)*zoom));
        int top=Math.Max(0,(int)Math.Floor((bounds.Top-5)*zoom));
        int bottom=Math.Min(bmp.PixelHeight,(int)Math.Ceiling((bounds.Bottom+5)*zoom));
        Check(right>left&&bottom>top,"actual shell clip projects into viewport");
        BitmapSource frame=new CroppedBitmap(bmp,new Int32Rect(left,top,right-left,bottom-top));
        var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
        Check(Enumerable.Range(0,pixels.Length/4).Any(i=>pixels[4*i+3]>64&&(pixels[4*i]+pixels[4*i+1]+pixels[4*i+2])>200),
            "actual WPF frame contains visible rendered ink: "+name);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
        using var output=File.Create("artifacts/section-shell-"+name+".png");png.Save(output);
    }
    static Rect Inside(Capsule shell,FrameworkElement element,string name)
    {
        Rect b=element.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),element.RenderSize));
        Check(element.Visibility==Visibility.Visible&&b.Width>0&&b.Height>0&&
            shell.Body.Clip.FillContains(new Point(b.Left+.5,b.Top+.5))&&shell.Body.Clip.FillContains(new Point(b.Right-.5,b.Bottom-.5)),
            name+" fully within actual capsule mask");
        return b;
    }
    static Point[] CheckNav(Capsule shell,bool portrait,double dpi,bool all)
    {
        var buttons=Field<Button[]>(shell,"compactButtons");
        var visible=buttons.Where(b=>b!=null&&b.Visibility==Visibility.Visible).ToArray();
        Check(buttons[(int)CompactTab.Home]==null&&Field<Button>(shell,"compactCustomize").Visibility==Visibility.Collapsed,"section header never includes Home/pin command");
        if(all)
            Check(visible.Length==11,"all eleven available tabs in actual header");
        var header=Field<Grid>(shell,"compactHeader");
        var clock=Field<TextBlock>(shell,"compactClock");
        var settings=header.Children.OfType<Button>().Single(b=>b.ToolTip?.ToString()==Ui.Pick("Настройки","Settings"));
        var viewport=header.TransformToAncestor(shell.Body).TransformBounds(new Rect(new Point(),header.RenderSize));
        var active=visible.Where(b=>((System.Windows.Controls.Border)((Grid)b.Content).Children[1]).Visibility==Visibility.Visible).ToArray();
        bool settingsActive=shell.PageScroll.Content is Options{ParallelPresentation:true};
        Check(active.Length==(settingsActive?0:buttons[(int)shell.SelectedTab]?.Visibility==Visibility.Visible?1:0)&&
            visible.All(b=>b.Background is SolidColorBrush brush&&brush.Color.A==0&&b.FocusVisualStyle!=null&&
                b.Template.FindName("KeyFocus",b)==null),"section navigation has only one underline and a separate keyboard-only focus adorner");
        var time=Inside(shell,clock,"clock");var gear=Inside(shell,settings,"settings");
        if(settingsActive)Check(Field<Border>(shell,"compactSettingsMark").Visibility==Visibility.Visible,"only global Settings gear is selected");
        if(shell.SelectedTab==CompactTab.Codex&&!settingsActive){var refresh=Field<Button>(shell,"compactRefresh");var r=Inside(shell,refresh,"AI refresh action");Check(!r.IntersectsWith(gear)&&!r.IntersectsWith(time),"refresh stays apart from clock and gear");}
        var bounds=visible.Select(b=>{var box=Inside(shell,b,"nav "+b.ToolTip);Check(box.Left>=viewport.Left-.5&&box.Right<=viewport.Right+.5&&
            box.Top>=viewport.Top-.5&&box.Bottom<=viewport.Bottom+.5&&Math.Abs(box.Width-box.Height)<.5&&b.Focusable,
            $"square keyboard-reachable {b.ToolTip} {box} inside viewport {viewport} at {dpi:P0}");return box;}).ToArray();
        foreach(var b in bounds)Check(!b.IntersectsWith(time)&&!b.IntersectsWith(gear),"nav does not cover clock or settings");
        if(portrait&&dpi==1.5&&all)
        {
            Check(bounds.Length==11,"all eleven tabs fit the narrow high-DPI viewport");
            foreach(var row in bounds.GroupBy(b=>Math.Round(b.Top)))
            {
                var ordered=row.OrderBy(b=>b.Left).ToArray();
                Check(ordered.Zip(ordered.Skip(1)).All(pair=>pair.Second.Left-pair.First.Right>=1.4),
                    "even compact navigation preserves distinct hit targets");
            }
        }
        return bounds.Select(b=>b.TopLeft).ToArray();
    }
    static void CompareNav(Point[] expected,Point[] actual)=>Check(expected.Length==actual.Length&&expected.Zip(actual).All(pair=>(pair.First-pair.Second).Length<1),
        "navigation positions do not jump when tab changes height");
}
