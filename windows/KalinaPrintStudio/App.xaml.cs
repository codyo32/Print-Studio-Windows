using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace KalinaPrintStudio
{
    public partial class App : Application
    {
        static System.Threading.Mutex? single;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

        protected override void OnStartup(StartupEventArgs e)
        {
            // One window only. A second launch (the Photoshop script, a double-clicked file) hands its file to the
            // running app and brings it forward. Files from the Photoshop script arrive through the inbox anyway.
            single = new System.Threading.Mutex(true, "KalinaPrintStudio.SingleInstance", out bool first);
            if (!first)
            {
                var arg = e.Args.FirstOrDefault(File.Exists);
                if (arg != null) InboxWatcher.HandOver(Path.GetFullPath(arg));
                var me = System.Diagnostics.Process.GetCurrentProcess();
                var other = System.Diagnostics.Process.GetProcessesByName(me.ProcessName)
                    .FirstOrDefault(p => p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero);
                if (other != null)
                {
                    if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9);   // SW_RESTORE
                    SetForegroundWindow(other.MainWindowHandle);
                }
                Shutdown();
                return;
            }
            base.OnStartup(e);
            DispatcherUnhandledException += (_, ex) =>
            {
                try { AppState.Shared.LogLine("Error: " + ex.Exception.Message); } catch { }
                ex.Handled = true;
            };
            Theme.Apply(AppState.Shared.IsSafelight);
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
            InboxWatcher.Start(path =>
            {
                var s = AppState.Shared;
                s.Tab = AppTab.Print;
                if (s.HasImage) s.NewPrint();
                s.Load(path);
                w.BringToFront();
            });
            var file = e.Args.FirstOrDefault(File.Exists);
            if (file != null) AppState.Shared.Load(file);
        }
    }
}
