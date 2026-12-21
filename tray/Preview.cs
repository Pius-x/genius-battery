using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BloodBarTray;

/// <summary>原型截图模式：--preview out.png [curve|stats|settings|icons] [light|dark]</summary>
internal static class Preview
{
    private static string Key(int off) => DateTime.Today.AddDays(-off).ToString("yyyy-MM-dd");
    private static long Ts(int off, int h, int m = 0) =>
        new DateTimeOffset(DateTime.Today.AddDays(-off).AddHours(h).AddMinutes(m)).ToUnixTimeMilliseconds();

    public static AppState DemoState()
    {
        var state = new AppState
        {
            Settings = new Settings { IntervalMin = 10, IconKeyId = "k1" },
            Groups = new List<GroupConfig>
            {
                new()
                {
                    Id = "g1",
                    Name = "Packy 主账号",
                    BaseUrl = "https://www.packyapi.net",
                    Adapter = "packy",
                    Keys = new List<KeyConfig>
                    {
                        new() { Id = "k1", Name = "令牌 A", Secret = "sk-demo-0000000000000000" },
                        new() { Id = "k2", Name = "令牌 B", Secret = "sk-demo-0000000000000000" },
                        new() { Id = "k3", Name = "旧令牌", Secret = "sk-demo-0000000000000000" },
                        new() { Id = "k4", Name = "备用令牌", Secret = "sk-demo-0000000000000000" },
                        new() { Id = "k5", Name = "测试令牌", Secret = "sk-demo-0000000000000000" },
                    },
                },
            },
            LastSampleAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        state.Latest["k1"] = new LatestRecord { Ok = true, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Today = 36.4, Day = Key(0), At = Ts(0, 11, 30), Err = null };
        state.Latest["k2"] = new LatestRecord { Ok = true, Used = 330.9, Total = 501, Remain = 170.1, Pct = 34, Today = 3.2, Day = Key(0), At = Ts(0, 11, 30), Err = null };
        state.Latest["k3"] = new LatestRecord { Ok = true, Exhausted = true, Used = 501, Total = 501, Remain = 0, Pct = 0, Today = 12, Day = Key(0), At = Ts(0, 11, 30), Err = null };
        state.Latest["k4"] = new LatestRecord { Ok = true, Used = 100, Total = 500, Remain = 400, Pct = 80, Today = 8.8, Day = Key(0), At = Ts(0, 11, 30), Err = null };
        state.Latest["k5"] = new LatestRecord { Ok = true, Used = 180, Total = 200, Remain = 20, Pct = 10, Today = 2.1, Day = Key(0), At = Ts(0, 11, 30), Err = null };

        state.History["k1"] = new Dictionary<string, List<HistoryPoint>>
        {
            [Key(0)] = new()
            {
                new() { T = Ts(0, 0, 0), Today = 0.567 },
                new() { T = Ts(0, 9, 0), Today = 25.2 },
                new() { T = Ts(0, 11, 30), Today = 36.4 },
            },
            [Key(1)] = new() { new() { T = Ts(1, 23, 0), Today = 20.0 } },
            [Key(2)] = new() { new() { T = Ts(2, 23, 0), Today = 12.0 } },
            [Key(3)] = new()
            {
                new() { T = Ts(3, 8, 0), Today = 3.2 },
                new() { T = Ts(3, 15, 0), Today = 5.6, Reset = true },
                new() { T = Ts(3, 23, 0), Today = 9.7 },
            },
        };
        state.History["k2"] = new() { [Key(0)] = new() { new() { T = Ts(0, 11, 30), Today = 3.2 } } };
        state.History["k3"] = new() { [Key(0)] = new() { new() { T = Ts(0, 11, 30), Today = 12.0 } } };
        return state;
    }

    private static void InitApp()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
    }

    public static int Run(string outPng, string tab, bool light)
    {
        if (tab == "icons") return RunIcons(outPng, light);
        if (tab == "settings") return RunSettings(outPng, light);
        if (tab == "widget-h") return RunWidget(outPng, false, light);
        if (tab == "widget-v") return RunWidget(outPng, true, light);

        // 临时把演示状态写入 state.json，结束后恢复
        var path = Storage.StatePath;
        var backup = path + ".preview-bak";
        var hadState = File.Exists(path);
        if (hadState) File.Copy(path, backup, true);

        Palette.ForceLight = light;
        var demo = DemoState();
        if (tab.EndsWith("-exhausted"))
        {
            demo.Latest["k1"] = new LatestRecord { Ok = true, Exhausted = true, Used = 185.4, Total = 501, Remain = 0, Pct = 0, Today = 36.4, Day = Key(0), At = Ts(0, 11, 30) };
            tab = tab[..^"-exhausted".Length];
        }
        else if (tab.EndsWith("-failed"))
        {
            demo.Latest["k1"] = new LatestRecord { Ok = false, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Today = 36.4, Day = Key(0), At = Ts(0, 11, 30), Err = "HTTP 401 无效的令牌" };
            tab = tab[..^"-failed".Length];
        }
        Storage.Save(demo);

        InitApp();

        var ctx = new TrayContext();
        var popup = ctx.ShowPopupAt(new Point(80, 80));
        popup.SetTab(tab);
        for (var i = 0; i < 30; i++)
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }

        using (var bmp = new Bitmap(popup.Width, popup.Height))
        {
            popup.DrawToBitmap(bmp, new Rectangle(0, 0, popup.Width, popup.Height));
            bmp.Save(outPng, ImageFormat.Png);
        }
        Console.WriteLine("saved " + outPng + " size=" + popup.Width + "x" + popup.Height);

        // 恢复真实状态
        try
        {
            if (hadState) File.Copy(backup, path, true);
            else if (File.Exists(path)) File.Delete(path);
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch { }

        Environment.Exit(0);
        return 0;
    }

    private static int RunWidget(string outPng, bool vertical, bool light)
    {
        Palette.ForceLight = light;
        InitApp();
        var state = DemoState();
        using var widget = new TaskbarWidget(() => state);
        widget.StartPosition = FormStartPosition.Manual;
        widget.Location = new Point(60, 60);
        widget.SetPreviewOrientation(vertical);
        widget.Show();
        var scale = widget.DeviceDpi > 0 ? widget.DeviceDpi / 96.0 : 1.0;
        widget.Size = vertical
            ? new Size((int)Math.Round(118 * scale), (int)Math.Round(68 * scale))
            : new Size((int)Math.Round(124 * scale), (int)Math.Round(40 * scale));
        widget.UpdateState(state);
        for (var i = 0; i < 10; i++)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
        using (var bmp = new Bitmap(widget.Width, widget.Height))
        {
            widget.DrawToBitmap(bmp, new Rectangle(0, 0, widget.Width, widget.Height));
            bmp.Save(outPng, ImageFormat.Png);
        }
        Console.WriteLine("saved " + outPng + " size=" + widget.Width + "x" + widget.Height);
        widget.Close();
        Environment.Exit(0);
        return 0;
    }

    private static int RunSettings(string outPng, bool light)
    {
        Palette.ForceLight = light;
        InitApp();
        using var form = new SettingsForm(DemoState(), _ => { });
        form.Show();
        for (var i = 0; i < 20; i++)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
        using (var bmp = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
            bmp.Save(outPng, ImageFormat.Png);
        }
        Console.WriteLine("saved " + outPng + " size=" + form.Width + "x" + form.Height);
        form.Close();
        Environment.Exit(0);
        return 0;
    }

    private static int RunIcons(string outPng, bool light)
    {
        Palette.ForceLight = light;
        InitApp();
        var states = new[]
        {
            new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"),
            new ActionState(IconKind.Ok, "34", 34, 34, 170.1, "warn"),
            new ActionState(IconKind.Ok, "8", 8, 8, 40, "low"),
            new ActionState(IconKind.Exhausted, "0", 0, 0, 0, "exhausted"),
            new ActionState(IconKind.Failed, "!", 0, null, 0, "failed"),
            new ActionState(IconKind.Unconfigured, "", 0, null, 0, "unconfigured"),
        };
        using var bmp = new Bitmap(states.Length * 104 + 8, 112);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(0x2b, 0x2f, 0x38)); // 模拟任务栏底色
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            for (var i = 0; i < states.Length; i++)
            {
                using var ic = IconPainter.Create(states[i]);
                using var ib = ic.ToBitmap();
                g.DrawImage(ib, 8 + i * 104, 8, 96, 96);
            }
        }
        bmp.Save(outPng, ImageFormat.Png);
        Console.WriteLine("saved " + outPng);
        Environment.Exit(0);
        return 0;
    }
}
