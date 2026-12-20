using System.Windows.Forms;

namespace BloodBarTray;

internal static class Program
{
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
        if (!created) return 0;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayContext());
        return 0;
    }
}
