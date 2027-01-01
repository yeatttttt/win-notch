using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinNotch.Widgets;

namespace WinNotch.Integration.Connect;

// Explicit unshipped smoke shell. It reuses the actual Connect page/controller but never
// instantiates the main Core, live capsule, clipboard, preferences, tray or update service.
internal static class ConnectSmokeShell
{
    [STAThread] static int Main()
    {
        using var mutex=new Mutex(true,@"Local\WinNotch.Connect.Smoke",out bool first);
        if(!first)return 1;
        var controller=ConnectReceiveController.FromExplicitEnvironment();
        if(controller==null)
        {
            MessageBox.Show("Запустите тестовый Connect через подготовленный сценарий с проверенными SHA-256.",
                "WinNotch Connect — тест",MessageBoxButton.OK,MessageBoxImage.Warning);
            return 2;
        }
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        var page=new ParallelConnectReceivePage(controller);
        var content=new Border{Background=Brushes.Black,Padding=new Thickness(14),UseLayoutRounding=true};
        content.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(content.Resources,false);Oled.Apply(content.Resources,3);
        content.Child=new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false};
        var window=new Window{Title="WinNotch Connect — изолированный тест",Width=500,Height=690,
            MinWidth=320,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.Black,Content=content};
        bool closing=false,allowClose=false,cleanupStarted=false;
        async void CloseSafely(object? sender,CancelEventArgs e)
        {
            if(allowClose)return;
            e.Cancel=true;
            if(closing||page.IsChoosingPath)return;
            if(controller.Snapshot.Ready.Count!=0&&MessageBox.Show(window,
                "Остались несохранённые файлы. При выходе они останутся в защищённом хранилище, а новый приём будет заблокирован до восстановления. Выйти?",
                "Незавершённый приём",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
            closing=true;page.IsEnabled=false;cleanupStarted=true;
            // Do not await page closure on the Dispatcher: controller first closes the exact
            // child/pipe, preserving anything accepted but not saved. Parent exit is EOF fallback.
            try{await controller.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(25));}
            catch(Exception){ }
            finally{page.Dispose();allowClose=true;window.Close();}
        }
        window.Closing+=CloseSafely;
        app.Exit+=(_,_)=>{
            if(!cleanupStarted)try{controller.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(25));}catch(Exception){}
        };
        return app.Run(window);
    }
}
