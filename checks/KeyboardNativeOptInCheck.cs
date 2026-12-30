using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WinNotch.Windowing;
using TextBox=System.Windows.Controls.TextBox;

// Explicit isolated/manual consent ONLY. No SendInput, no real app keypress.
// This probe uses two fixture-owned top-level HWNDs and tests actual native
// foreground and GetFocus + WPF keyboard focus after lease admission/release.
internal static class KeyboardNativeOptInCheck
{
    [DllImport("user32.dll")] static extern nint GetFocus();
    static void Idle()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);
    }
    static void Check(bool state,string label)
    {if(!state)throw new InvalidOperationException("Native focus fixture: "+label);Console.WriteLine("OK native focus fixture "+label);}
    internal static int Run()
    {
        if(Environment.GetEnvironmentVariable("WINNOTCH_ALLOW_NATIVE_FOCUS_TEST")!="1")
        {Console.Error.WriteLine("Requires explicitly dedicated Windows desktop/foreground test consent. No windows created.");return 2;}
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var first=new Window{Title="Synthetic prior focus host",Width=320,Height=130,Content=new TextBox{Text="Fixture only"}};
        var editor=new TextBox{Text="Synthetic editable target"};var owner=new object();
        var target=new Window{Title="Synthetic passive focus host",Width=320,Height=130,ShowActivated=false,Content=editor};
        try
        {
            first.Show();first.Activate();Idle();var prior=new WindowInteropHelper(first).Handle;
            if(Host.GetForegroundWindow()!=prior){Console.Error.WriteLine("Inconclusive: fixture prior did not get foreground. No input will be sent.");return 3;}
            target.Show();Idle();var current=new WindowInteropHelper(target).Handle;
            Host.PassMouseThrough(target,true);Host.PassMouseThrough(target,false);Idle();
            Check(Host.GetForegroundWindow()==prior,"passive target leaves owned prior foreground");
            Check(Host.Input(target,true,owner),"verified activation of own fixture HWND");editor.Focus();Idle();
            Check(Host.GetForegroundWindow()==current&&GetFocus()==current&&ReferenceEquals(Keyboard.FocusedElement,editor),"native foreground/GetFocus and actual WPF textbox agree");
            Host.Input(target,false,owner);Idle();Check(Host.GetForegroundWindow()==prior,"intentional release restores only owned prior HWND");
            Console.WriteLine("Native focus ownership verified. No physical keyboard events were injected.");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        finally{Host.ReleaseKeyboardInput(target);target.Close();first.Close();app.Shutdown();}
    }
}
