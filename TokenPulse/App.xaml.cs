using System.Windows;
using System.Runtime.InteropServices;

namespace TokenPulse;
public partial class App : Application
{
    Mutex? gate;
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        gate = new Mutex(true, @"Local\TokenPulse.monitor.v1", out var first);
        if (!first)
        {
            var h = FindWindow(null, "Codex Token 监控");
            if (h != IntPtr.Zero) { if (IsIconic(h)) ShowWindow(h, 9); SetForegroundWindow(h); }
            Shutdown(); return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
