using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BloodBarTray;

internal static class Program
{
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--selftest"))
        {
            return SelfTest.Run();
        }

        var pvIdx = Array.IndexOf(args, "--preview");
        if (pvIdx >= 0)
        {
            var outPng = args.Length > pvIdx + 1 ? args[pvIdx + 1] : "popup.png";
            var tab = args.Length > pvIdx + 2 ? args[pvIdx + 2] : "curve";
            var light = args.Length > pvIdx + 3 && args[pvIdx + 3] == "light";
            return Preview.Run(outPng, tab, light);
        }

        using var mutex = new Mutex(true, "BloodBarTray_SingleInstance", out var created);
        if (!created)
        {
            // 已有实例在运行：通知它打开设置页，而不是静默退出（否则看起来像自己退出了）
            try
            {
                var msg = RegisterWindowMessage("BloodBarTray_ShowSettings");
                PostMessage(HwndBroadcast, msg, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
                // 忽略
            }
            return 0;
        }

        // 全局异常兜底：不让单个 UI 异常把托盘进程直接打崩
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => CrashLog.Write("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("Unhandled", e.ExceptionObject as Exception);

#if !NETFRAMEWORK
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
#endif
        // net48 的 PerMonitorV2 由 app.config 的 DpiAwareness 配置启用（见 tray/app.config）
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            Application.Run(new TrayContext());
        }
        catch (Exception ex)
        {
            CrashLog.Write("Run", ex);
            return 1;
        }
        return 0;
    }
}
