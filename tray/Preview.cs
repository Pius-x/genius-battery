using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BloodBarTray;

/// <summary>原型截图模式：--preview out.png [curve|stats|settings|icons] [light|dark]</summary>
internal static class Preview
{
    private static string Key(int off) => DateTime.Today.AddDays(-off).ToString("yyyy-MM-dd");

    private static long Ts(int off, int h, int m = 0) =>
        new DateTimeOffset(DateTime.Today.AddDays(-off).AddHours(h).AddMinutes(m)).ToUnixTimeMilliseconds();

    /// <summary>距现在若干分钟前的时间戳（任务栏组件曲线为「最近 4 小时」滑窗，演示数据需落在窗口内）</summary>
    private static long Ago(int minutes) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - minutes * 60000L;

    private static void AddPoint(AppState state, string keyId, long ts, double today, bool? reset = null)
    {
        if (!state.History.TryGetValue(keyId, out var byDay))
        {
            byDay = new Dictionary<string, List<HistoryPoint>>();
            state.History[keyId] = byDay;
        }

        var day = Algorithms.LocalDayKey(ts);
        if (!byDay.TryGetValue(day, out var list))
        {
            list = new List<HistoryPoint>();
            byDay[day] = list;
        }

        list.Add(new HistoryPoint { T = ts, Today = today, Reset = reset });
    }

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
        state.Latest["k1"] = new LatestRecord
        {
            Ok = true, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Today = 36.4, Day = Key(0),
            At = Ts(0, 11, 30), Err = null
        };
        state.Latest["k2"] = new LatestRecord
        {
            Ok = true, Used = 330.9, Total = 501, Remain = 170.1, Pct = 34, Today = 3.2, Day = Key(0),
            At = Ts(0, 11, 30), Err = null
        };
        state.Latest["k3"] = new LatestRecord
        {
            Ok = true, Exhausted = true, Used = 501, Total = 501, Remain = 0, Pct = 0, Today = 12, Day = Key(0),
            At = Ts(0, 11, 30), Err = null
        };
        state.Latest["k4"] = new LatestRecord
        {
            Ok = true, Used = 100, Total = 500, Remain = 400, Pct = 80, Today = 8.8, Day = Key(0), At = Ts(0, 11, 30),
            Err = null
        };
        state.Latest["k5"] = new LatestRecord
        {
            Ok = true, Used = 180, Total = 200, Remain = 20, Pct = 10, Today = 2.1, Day = Key(0), At = Ts(0, 11, 30),
            Err = null
        };

        // k1 当日曲线：最近 4 小时窗口内有连续点（任务栏组件 4 小时滑窗预览需要），另保留更早与历史日
        AddPoint(state, "k1", Ago(400), 12.4);
        AddPoint(state, "k1", Ago(230), 24.8);
        AddPoint(state, "k1", Ago(165), 29.6);
        AddPoint(state, "k1", Ago(100), 32.7);
        AddPoint(state, "k1", Ago(45), 34.9);
        AddPoint(state, "k1", Ago(4), 36.4);
        // 历史日（用 2~4 天前，避开「昨天」——刚过零点时昨天的点会落进 4 小时滑窗、且覆盖 AddPoint 写入的当日列表）
        AddPoint(state, "k1", Ts(2, 23, 0), 20.0);
        AddPoint(state, "k1", Ts(3, 23, 0), 12.0);
        AddPoint(state, "k1", Ts(4, 8, 0), 3.2);
        AddPoint(state, "k1", Ts(4, 15, 0), 5.6, true);
        AddPoint(state, "k1", Ts(4, 23, 0), 9.7);
        state.History["k2"] = new() { [Key(0)] = new() { new() { T = Ts(0, 11, 30), Today = 3.2 } } };
        state.History["k3"] = new() { [Key(0)] = new() { new() { T = Ts(0, 11, 30), Today = 12.0 } } };
        return state;
    }

    private static void InitApp()
    {
        // PerMonitorV2 由 app.config 的 DpiAwareness 配置启用（见 tray/app.config）
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
    }

    /// <summary>按预览场景名构造状态：支持 long（长名称/大金额）/ empty（无采样）/ single（单密钥）/ many（密钥多）/ failed / exhausted</summary>
    private static AppState BuildState(string tab)
    {
        if (tab.Contains("first")) return Storage.DefaultState();
        if (tab.Contains("empty")) return EmptyState();
        if (tab.Contains("single")) return SingleState();
        if (tab.Contains("long")) return LongState();
        if (tab.Contains("many")) return ManyState();
        var demo = DemoState();
        if (tab.Contains("groups"))
        {
            var first = demo.Groups[0];
            demo.Groups.Add(new GroupConfig { Id = "secondary", Name = "备用账号", Keys = first.Keys.Skip(3).ToList() });
            first.Keys = first.Keys.Take(3).ToList();
        }

        if (tab.Contains("limit"))
        {
            var today = demo.Latest["k1"];
            var workdays = Algorithms.WorkdaysFromToday(DateTime.Today);
            today.Remain = Math.Max(0, 39.0 * workdays - (today.Today ?? 0));
            today.Total = today.Remain + today.Used;
            today.Pct = Math.Round(100 * today.Remain.Value / today.Total!.Value);
        }

        if (tab.Contains("alerts") && !tab.Contains("noalerts"))
        {
            demo.Groups[0].AlertLimit = 600m;
            demo.Groups[0].Keys[0].AlertLimit = 350m;
        }

        if (tab.Contains("exhausted"))
        {
            demo.Latest["k1"] = new LatestRecord
            {
                Ok = true, Exhausted = true, Used = 185.4, Total = 501, Remain = 0, Pct = 0, Today = 36.4, Day = Key(0),
                At = Ts(0, 11, 30)
            };
        }
        else if (tab.Contains("failed"))
        {
            demo.Latest["k1"] = new LatestRecord
            {
                Ok = false, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Today = 36.4, Day = Key(0),
                At = Ts(0, 11, 30), Err = "HTTP 401 无效的令牌"
            };
        }

        return demo;
    }

    /// <summary>首次配置后尚未采样：有密钥但无 latest / history</summary>
    private static AppState EmptyState()
    {
        var state = DemoState();
        state.Latest.Clear();
        state.History.Clear();
        // 预览里用「刚采样过」避免 TrayContext 在 DoEvents 期间发起后台采样（界面仍无 latest → 显示无采样态）
        state.LastSampleAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return state;
    }

    /// <summary>只有一个密钥（验证大面板隐藏顶栏密钥切换按钮、主体全宽）</summary>
    private static AppState SingleState()
    {
        var state = DemoState();
        state.Groups[0].Keys = new List<KeyConfig>
            { new() { Id = "k1", Name = "令牌 A", Secret = "sk-demo-0000000000000000" } };
        state.Latest = new Dictionary<string, LatestRecord> { ["k1"] = state.Latest["k1"] };
        state.History = new Dictionary<string, Dictionary<string, List<HistoryPoint>>> { ["k1"] = state.History["k1"] };
        return state;
    }

    /// <summary>超长名称 + 大金额（验证文本截断与 Y 轴大刻度）</summary>
    private static AppState LongState()
    {
        var state = DemoState();
        state.Groups[0].Name = "Packy 生产环境主账号（华东区）";
        state.Groups[0].Keys[0].Name = "超长令牌名称用于检查文本截断与省略号显示是否正确";
        state.Latest["k1"] = new LatestRecord
        {
            Ok = true, Used = 87654.4, Total = 100000, Remain = 12345.6, Pct = 12, Today = 1234.5, Day = Key(0),
            At = Ts(0, 11, 30), Err = null
        };
        state.History["k1"] = new Dictionary<string, List<HistoryPoint>>();
        AddPoint(state, "k1", Ago(210), 480.4);
        AddPoint(state, "k1", Ago(140), 760.7);
        AddPoint(state, "k1", Ago(80), 1020.2);
        AddPoint(state, "k1", Ago(30), 1180.6);
        AddPoint(state, "k1", Ago(4), 1234.5);
        AddPoint(state, "k1", Ts(2, 23, 0), 850.0);
        return state;
    }

    /// <summary>多密钥（14 条，验证浮窗滚动条与列表裁剪）</summary>
    private static AppState ManyState()
    {
        var state = DemoState();
        var keys = state.Groups[0].Keys;
        for (var i = 6; i <= 14; i++)
        {
            var id = "k" + i;
            keys.Add(new KeyConfig { Id = id, Name = "批量令牌 " + i, Secret = "sk-demo-0000000000000000" });
            state.Latest[id] = new LatestRecord
            {
                Ok = true, Used = 100 + i * 10, Total = 500, Remain = 400 - i * 10, Pct = 80 - i * 2, Today = i * 0.7,
                Day = Key(0), At = Ts(0, 11, 30)
            };
        }

        return state;
    }

    public static int Run(string outPng, string tab, bool light)
    {
        // 预览使用独立临时数据目录：不读写用户真实的 %APPDATA%\BloodBarTray\state.json
        // （防止异常退出 / 后台采样把真实配置覆盖成演示数据）
        var previewDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BloodBarTrayPreview");
        try
        {
            if (Directory.Exists(previewDir)) Directory.Delete(previewDir, true);
        }
        catch
        {
        }

        Directory.CreateDirectory(previewDir);
        Storage.SetDataDirOverride(previewDir);

        if (tab == "icons") return RunIcons(outPng, light);
        if (tab.StartsWith("settings")) return RunSettings(outPng, tab, light);
        if (tab.StartsWith("widget")) return RunWidget(outPng, tab, light);
        if (tab.StartsWith("dashboard")) return RunDashboard(outPng, tab, light);
        return RunPopup(outPng, tab, light);
    }

    private static int RunPopup(string outPng, string tab, bool light)
    {
        Palette.ForceLight = light;
        Storage.Save(BuildState(tab));

        InitApp();

        var ctx = new TrayContext();
        if (tab.Contains("update")) ctx.SetUpdateForPreview("v0.4.2");
        var popup = ctx.ShowPopupAt(new Point(80, 80));

        for (var i = 0; i < 30; i++)
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }

        if (tab.Contains("errhover")) popup.SetErrorHoverForPreview(true);

        using (var bmp = new Bitmap(popup.Width, popup.Height))
        {
            popup.DrawToBitmap(bmp, new Rectangle(0, 0, popup.Width, popup.Height));
            bmp.Save(outPng, ImageFormat.Png);
        }

        Console.WriteLine("saved " + outPng + " size=" + popup.Width + "x" + popup.Height);

        Environment.Exit(0);
        return 0;
    }

    private static int RunDashboard(string outPng, string tab, bool light)
    {
        Palette.ForceLight = light;
        Storage.Save(BuildState(tab));
        InitApp();

        var ctx = new TrayContext();
        if (tab.Contains("update")) ctx.SetUpdateForPreview("v0.4.2");
        var dash = ctx.ShowDashboard();
        dash.SetTab(tab.Contains("stats") ? "stats" : "curve");
        if (tab.Contains("prev")) dash.SetDayOffset(3);
        if (tab.Contains("flyout"))
        {
            for (var i = 0; i < 20; i++)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }

            dash.SetFlyoutOpen(true);
        }

        if (tab.Contains("alerts")) dash.OpenFlyout(true);
        if (tab.Contains("sidehover")) dash.SetSideHoverForPreview(true);
        for (var i = 0; i < 30; i++)
        {
            Application.DoEvents();
            Thread.Sleep(30);
        }

        if (tab.Contains("errhover")) dash.SetErrorHoverForPreview(true);
        using (var bmp = new Bitmap(dash.Width, dash.Height))
        {
            dash.DrawToBitmap(bmp, new Rectangle(0, 0, dash.Width, dash.Height));
            // DrawToBitmap 不保证重叠子控件的 z-order：浮窗预览单独合成到主窗位图上
            if (tab.Contains("flyout") || tab.Contains("alerts")) dash.DrawFlyoutForPreview(bmp);
            bmp.Save(outPng, ImageFormat.Png);
        }

        Console.WriteLine("saved " + outPng + " size=" + dash.Width + "x" + dash.Height);

        Environment.Exit(0);
        return 0;
    }

    /// <summary>任务栏组件曲线虚拟数据场景（点 = 距现在 N 分钟前的当日累计消耗）：覆盖常规上升 / 尾段拉升 / 放缓 / 台阶 / 平稳 / 跨零点回落 / 2 点 / 单点 / 无数据 / 大金额</summary>
    private static readonly (string Key, string Name, string Desc, (int Min, double V)[] Pts)[] WidgetScenes =
    {
        ("rise", "① 持续上升（常规）", "22.6 → 36.4 缓慢爬升 · Y 轴 21.22–37.78",
            new[] { (58, 22.6), (46, 25.1), (34, 27.2), (24, 30.8), (14, 33.4), (4, 36.4) }),
        ("late", "② 尾段拉升", "20.0 横盘 → 尾段冲到 36.4",
            new[] { (58, 20.0), (44, 20.1), (32, 20.2), (22, 20.3), (14, 21.0), (9, 27.5), (4, 36.4) }),
        ("slowdown", "③ 先升后平（放缓）", "10.0 → 34.0 快速上涨后横向 36.4",
            new[] { (58, 10.0), (42, 22.0), (28, 34.0), (14, 36.2), (4, 36.4) }),
        ("step", "④ 中途台阶（跳升）", "两段跳升 + 中间平台",
            new[] { (58, 18.0), (48, 18.1), (42, 26.0), (30, 26.1), (22, 31.5), (10, 31.6), (4, 36.4) }),
        ("flat", "⑤ 基本平稳", "26.2 → 26.5 · 小幅波动会被自适应放大", new[] { (58, 26.2), (40, 26.3), (22, 26.4), (4, 26.5) }),
        ("drop", "⑥ 跨零点（只画当天）", "昨天 36.4 不画 → 今天 0.2→0.8 从 0 重新开始", new[] { (58, 0.2), (30, 0.5), (4, 0.8) }),
        ("two", "⑦ 仅 2 个点", "25.0 → 36.4 两点连线", new[] { (48, 25.0), (4, 36.4) }),
        ("one", "⑧ 单点", "只有 1 个采样点：画在 50% 高度", new[] { (24, 36.4) }),
        ("none", "⑨ 无数据", "窗口内无采样点：只画底部基线", Array.Empty<(int, double)>()),
        ("big", "⑩ 大金额", "480.4 → 1234.5（4 位消耗金额，Y 轴 ±10% 同样成立）",
            new[] { (58, 480.4), (44, 760.7), (30, 1020.2), (16, 1180.6), (4, 1234.5) }),
    };

    /// <summary>按场景 key 构造任务栏组件预览状态；未知 key 返回 null（交给 BuildState）</summary>
    private static AppState? WidgetSceneState(string key)
    {
        for (var i = 0; i < WidgetScenes.Length; i++)
        {
            if (WidgetScenes[i].Key != key) continue;
            var state = DemoState();
            state.History = new Dictionary<string, Dictionary<string, List<HistoryPoint>>>();
            foreach (var (min, v) in WidgetScenes[i].Pts) AddPoint(state, "k1", Ago(min), v);
            // 跨零点场景：补一个昨天 23:30 的高位点——方案 2 零点后只画当天，它不会被画出来（也不参与 Y 轴）
            if (WidgetScenes[i].Key == "drop") AddPoint(state, "k1", Ts(1, 23, 30), 36.4);
            if (WidgetScenes[i].Pts.Length > 0) state.Latest["k1"].Today = WidgetScenes[i].Pts[^1].V;
            return state;
        }

        return null;
    }

    /// <summary>任务栏组件虚拟数据拼图：每行一个场景（名称 + 说明 + 竖向 120×68 + 横向 K1 紧凑约 129×40，窗口含四周 4px 透明边距）</summary>
    private static int RunWidgetShowcase(string outPng, bool light)
    {
        Palette.ForceLight = light;
        InitApp();
        var state0 = WidgetSceneState(WidgetScenes[0].Key)!;
        using var widget = new TaskbarWidget(() => state0);
        widget.StartPosition = FormStartPosition.Manual;
        widget.Location = new Point(60, 60);
        widget.SetPreviewMode();
        widget.SetPreviewBackdrop(light ? ColorTranslator.FromHtml("#e9ecf0") : ColorTranslator.FromHtml("#17181c"));
        widget.Show();
        Application.DoEvents();
        var scale = widget.DeviceDpi > 0 ? widget.DeviceDpi / 96.0 : 1.0;
        var vSize = TaskbarWidget.ComputeWidgetSize(true, 120, 1080, 96);
        var hSize = TaskbarWidget.ComputeWidgetSize(false, 1920, 40, 96);
        var wv = (int)Math.Round(vSize.Width * scale);
        var hv = (int)Math.Round(vSize.Height * scale);
        var wh = (int)Math.Round(hSize.Width * scale);
        var hh = (int)Math.Round(hSize.Height * scale);
        var rowH = Math.Max(hv, hh) + (int)Math.Round(24 * scale);
        var textX = (int)Math.Round(18 * scale);
        var textW = (int)Math.Round(292 * scale);
        var vX = (int)Math.Round(318 * scale);
        var hX = vX + wv + (int)Math.Round(28 * scale);
        var width = hX + wh + (int)Math.Round(18 * scale);
        var top = (int)Math.Round(14 * scale);
        var height = top + WidgetScenes.Length * rowH + (int)Math.Round(10 * scale);
        var pal = Palette.Current();
        using var bmp = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bmp))
        {
            DrawUtil.InitGraphics(g);
            g.Clear(light ? ColorTranslator.FromHtml("#e9ecf0") : ColorTranslator.FromHtml("#17181c"));
            using var fName = DrawUtil.Font(14f * (float)scale, FontStyle.Bold);
            using var fDesc = DrawUtil.Font(11.5f * (float)scale);
            using var bName = new SolidBrush(pal.Text);
            using var bDesc = new SolidBrush(pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            for (var i = 0; i < WidgetScenes.Length; i++)
            {
                var scene = WidgetScenes[i];
                var state = WidgetSceneState(scene.Key)!;
                var y = top + i * rowH;
                var cy = y + Math.Max(hv, hh) / 2f;
                g.DrawString(scene.Name, fName, bName,
                    new RectangleF(textX, cy - 16f * (float)scale, textW, 24f * (float)scale), sf);
                g.DrawString(scene.Desc, fDesc, bDesc,
                    new RectangleF(textX, cy + 8f * (float)scale, textW, 20f * (float)scale), sf);

                widget.SetPreviewOrientation(true);
                widget.Size = new Size(wv, hv);
                widget.UpdateState(state);
                Application.DoEvents();
                using (var vb = new Bitmap(wv, hv))
                {
                    widget.DrawToBitmap(vb, new Rectangle(0, 0, wv, hv));
                    g.DrawImage(vb, vX, y + (Math.Max(hv, hh) - hv) / 2);
                }

                widget.SetPreviewOrientation(false);
                widget.Size = new Size(wh, hh);
                widget.UpdateState(state);
                Application.DoEvents();
                using (var hb = new Bitmap(wh, hh))
                {
                    widget.DrawToBitmap(hb, new Rectangle(0, 0, wh, hh));
                    g.DrawImage(hb, hX, y + (Math.Max(hv, hh) - hh) / 2);
                }
            }
        }

        bmp.Save(outPng, ImageFormat.Png);
        Console.WriteLine("saved " + outPng + " size=" + width + "x" + height);
        widget.Close();
        Environment.Exit(0);
        return 0;
    }

    private static int RunWidget(string outPng, string tab, bool light)
    {
        if (tab == "widgets" || tab == "widget-showcase") return RunWidgetShowcase(outPng, light);
        var vertical = tab.Contains("-v");
        Palette.ForceLight = light;
        InitApp();
        var key = tab.Split('-')[^1];
        var state = WidgetSceneState(key) ?? BuildState(tab);
        using var widget = new TaskbarWidget(() => state);
        widget.StartPosition = FormStartPosition.Manual;
        widget.Location = new Point(60, 60);
        widget.SetPreviewOrientation(vertical);
        widget.SetPreviewBackdrop(light ? ColorTranslator.FromHtml("#e9ecf0") : ColorTranslator.FromHtml("#17181c"));
        widget.Show();
        var scale = widget.DeviceDpi > 0 ? widget.DeviceDpi / 96.0 : 1.0;
        var size = vertical
            ? TaskbarWidget.ComputeWidgetSize(true, 120, 1080, 96)
            : TaskbarWidget.ComputeWidgetSize(false, 1920, 40, 96);
        widget.Size = new Size((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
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

    private static int RunSettings(string outPng, string tab, bool light)
    {
        Palette.ForceLight = light;
        InitApp();
        var demo = BuildState(tab);
        using var form = new SettingsForm(demo, _ => { });
        form.Show();
        if (tab.Contains("alerts")) form.EditAlert(demo.Groups[0].Id, demo.Groups[0].Keys[0].Id);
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
        form.Hide();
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
        using var bmp = new Bitmap(states.Length * 104 + 8, 224);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(0x2b, 0x2f, 0x38)); // 模拟任务栏底色
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            for (var i = 0; i < states.Length; i++)
            {
                // 第一行：应用图标（默认）；第二行：环形剩余百分比
                using var app = IconPainter.Create(states[i], null, 128);
                using var appBmp = app.ToBitmap();
                g.DrawImage(appBmp, 8 + i * 104, 8, 96, 96);
                using var ring = IconPainter.DrawRingBitmap(states[i], 32);
                g.DrawImage(ring, 8 + i * 104, 120, 96, 96);
            }
        }

        bmp.Save(outPng, ImageFormat.Png);
        Console.WriteLine("saved " + outPng);
        Environment.Exit(0);
        return 0;
    }
}