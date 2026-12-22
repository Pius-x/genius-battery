using System.Net;
using System.Text;

namespace BloodBarTray;

/// <summary>无 UI 自检：dotnet run --project tray -- --selftest</summary>
internal static class SelfTest
{
    private static int _fail;
    private static int _pass;

    private static void Assert(bool cond, string name)
    {
        if (cond) _pass++;
        else
        {
            _fail++;
            Console.WriteLine("FAIL " + name);
        }
    }

    private static void Eq<T>(T actual, T expected, string name)
    {
        if (Equals(actual, expected)) _pass++;
        else
        {
            _fail++;
            Console.WriteLine("FAIL " + name + " actual=" + actual + " expected=" + expected);
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(_fn(request));
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json)
    {
        return new HttpResponseMessage(code)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    private static readonly DateTime D1218 = new(2026, 12, 18);
    private static readonly DateTime D1219 = new(2026, 12, 19);
    private static readonly DateTime D1231 = new(2026, 12, 31);

    public static int Run()
    {
        TestToday();
        TestRecordSample();
        TestWorkdaysAndLimit();
        TestActionState();
        TestFormats();
        TestStorageHelpers();
        TestTheme();
        TestDefaults();
        TestSumUsage();
        TestCurveAxis();
        TestWidgetSize();
        TestAdapter();

        Console.WriteLine((_fail == 0 ? "ALL PASS " : "FAILED ") + _pass + " passed, " + _fail + " failed");
        return _fail == 0 ? 0 : 1;
    }

    private static void TestToday()
    {
        var r = Algorithms.ComputeToday(null, 5.09, "2026-12-18");
        Eq(r.Today, 5.09, "today: 首次成功");
        Eq(r.Reset, false, "today: 首次 reset=false");

        var prev = new LatestRecord { Ok = true, Used = 5.09, Today = 5.09, Day = "2026-12-18" };
        r = Algorithms.ComputeToday(prev, 6.0, "2026-12-18");
        Eq(r.Today, 6.0, "today: 同天递增");

        prev = new LatestRecord { Ok = true, Used = 185.4, Today = 12.3, Day = "2026-12-17" };
        r = Algorithms.ComputeToday(prev, 190, "2026-12-18");
        Eq(r.Today, 4.6, "today: 跨天递增");
        Eq(r.Reset, false, "today: 跨天递增 reset=false");

        prev = new LatestRecord { Ok = true, Used = 185.4, Today = 20, Day = "2026-12-17" };
        r = Algorithms.ComputeToday(prev, 2.77, "2026-12-18");
        Eq(r.Today, 2.77, "today: 跨天回落");
        Eq(r.Reset, false, "today: 跨天回落 reset=false");

        prev = new LatestRecord { Ok = true, Used = 185.4, Today = 12.3, Day = "2026-12-18" };
        r = Algorithms.ComputeToday(prev, 1.2, "2026-12-18");
        Eq(r.Today, 13.5, "today: 同天重置累加");
        Eq(r.Reset, true, "today: 同天重置 reset=true");
    }

    private static void TestRecordSample()
    {
        var state = new AppState();
        var t1 = new DateTimeOffset(new DateTime(2026, 12, 18, 10, 0, 0)).ToUnixTimeMilliseconds();
        var rec = Algorithms.RecordSample(state, "k1", new FetchResult(true, false, 5.0, 501, null), t1);
        Assert(rec.Ok, "record: 成功 ok");
        Eq(rec.Remain, 496.0, "record: remain");
        Eq(rec.Pct, 99.0, "record: pct");
        Eq(rec.Today, 5.0, "record: today");
        Eq(rec.Day, "2026-12-18", "record: day");

        // 失败保留上次成功字段
        var t2 = t1 + 60000;
        rec = Algorithms.RecordSample(state, "k1", new FetchResult(false, false, 0, 0, "HTTP 401 无效的令牌"), t2);
        Eq(rec.Ok, false, "record: 失败 ok=false");
        Eq(rec.Used, 5.0, "record: 失败保留 used");
        Eq(rec.Total, 501.0, "record: 失败保留 total");
        Eq(rec.Today, 5.0, "record: 失败保留 today");
        Eq(rec.Err, "HTTP 401 无效的令牌", "record: 失败 err");

        // 额度用尽：ok:true + exhausted:true，保留旧值，不追加 history
        var t3 = t2 + 60000;
        rec = Algorithms.RecordSample(state, "k1", new FetchResult(false, true, 0, 0, "HTTP 401 该令牌额度已用尽"), t3);
        Eq(rec.Ok, true, "exhausted: ok=true");
        Eq(rec.Exhausted, true, "exhausted: exhausted=true");
        Eq(rec.Remain, 0.0, "exhausted: remain=0");
        Eq(rec.Pct, 0.0, "exhausted: pct=0");
        Eq(rec.Used, 5.0, "exhausted: 保留 used");
        Eq(rec.Today, 5.0, "exhausted: 保留 today");
        Eq(rec.Err, null, "exhausted: err=null");
        Eq(state.History["k1"]["2026-12-18"].Count, 1, "exhausted: 不追加 history");

        // 从未成功过的密钥直接额度用尽
        var state2 = new AppState();
        rec = Algorithms.RecordSample(state2, "k9", new FetchResult(false, true, 0, 0, "HTTP 401"), t1);
        Eq(rec.Ok, true, "exhausted 无历史: ok=true");
        Eq(rec.Exhausted, true, "exhausted 无历史: exhausted=true");
        Eq(rec.Total, null, "exhausted 无历史: total=null");
    }

    private static void TestWorkdaysAndLimit()
    {
        Eq(Algorithms.WorkdaysFromToday(D1218), 10, "workdays 12-18 周五 = 10");
        Eq(Algorithms.WorkdaysFromToday(D1219), 9, "workdays 12-19 周六 = 9");
        Eq(Algorithms.WorkdaysFromToday(D1231), 1, "workdays 12-31 周四 = 1");
        Eq(Algorithms.WorkdaysFromToday(new DateTime(2027, 1, 2)), 20, "workdays 2027-01-02 周六 = 20");

        var rec = new LatestRecord { Ok = true, Total = 501, Used = 185.4, Remain = 315.6, Today = 12.3 };
        var exp = Algorithms.ExpectedDaily(rec, D1218);
        Assert(exp != null, "expectedDaily 有值");
        Eq(exp!.Value.WorkdaysLeft, 10, "expectedDaily left=10");
        Eq(Math.Round(exp.Value.Daily, 2, MidpointRounding.AwayFromZero), 32.79, "expectedDaily = (315.6+12.3)/10");

        // 同一天内继续消费：上限不变
        var later = new LatestRecord { Ok = true, Total = 501, Used = 199.8, Remain = 301.2, Today = 26.7 };
        Eq(Math.Round(Algorithms.ExpectedDaily(later, D1218)!.Value.Daily, 2, MidpointRounding.AwayFromZero), 32.79, "expectedDaily 同天固定");

        // 跨天重算
        var next = new LatestRecord { Ok = true, Total = 501, Used = 200, Remain = 301, Today = 0 };
        Eq(Math.Round(Algorithms.ExpectedDaily(next, D1219)!.Value.Daily, 2, MidpointRounding.AwayFromZero), 33.44, "expectedDaily 跨天重算");

        Assert(Algorithms.ExpectedDaily(new LatestRecord { Ok = false }, D1218) == null, "expectedDaily: 失败态 null");
        Assert(Algorithms.ExpectedDaily(new LatestRecord { Ok = true, Exhausted = true, Total = 501, Remain = 0, Pct = 0 }, D1218) == null, "expectedDaily: exhausted null");
        Assert(Algorithms.ExpectedDaily(rec, new DateTime(2026, 5, 31)) == null, "expectedDaily: 月末周末无工作日 null");

        // 参考线可见性
        Assert(Algorithms.VisibleExpectedDaily(rec, 15, D1218) == null, "visible: ymax 15 不显示");
        Assert(Algorithms.VisibleExpectedDaily(rec, 30, D1218) == null, "visible: ymax 30 不显示");
        Assert(Algorithms.VisibleExpectedDaily(rec, 40, D1218) != null, "visible: ymax 40 显示");
        Assert(Algorithms.VisibleExpectedDaily(rec, double.NaN, D1218) == null, "visible: NaN null");
    }

    private static void TestActionState()
    {
        var state = new AppState
        {
            Settings = new Settings { IconKeyId = "k1" },
            Groups = new List<GroupConfig>
            {
                new() { Name = "Packy 主账号", Keys = new List<KeyConfig> { new() { Id = "k1", Name = "令牌 A" }, new() { Id = "k2", Name = "令牌 B" } } },
            },
        };
        state.Latest["k1"] = new LatestRecord { Ok = true, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63 };
        state.Latest["k2"] = new LatestRecord { Ok = true, Used = 330.9, Total = 501, Remain = 170.1, Pct = 34 };

        var st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Ok, "action: ok");
        Eq(st.IconText, "63", "action: text 63");
        Eq(st.ArcPct, 63, "action: arc 63");
        Assert(st.Title == "Genius Battery · Packy 主账号/令牌 A · 剩余 ¥315.6 / ¥501.0（63%）", "action: title " + st.Title);

        // 非图标密钥失败不影响
        state.Latest["k2"] = new LatestRecord { Ok = false, Err = "HTTP 401" };
        st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Ok, "action: 非图标密钥失败不影响");

        // 图标密钥失败 → '!' 红环，沿用上次成功 pct
        state.Latest["k1"] = new LatestRecord { Ok = false, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Err = "HTTP 401" };
        st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Failed, "action: failed");
        Eq(st.IconText, "!", "action: failed text !");
        Eq(st.ArcPct, 63, "action: failed arc 沿用 pct");
        Assert(st.Title.Contains("⚠ 采样失败"), "action: failed title");

        // 额度用尽 → 0 红环，不是失败
        state.Latest["k1"] = new LatestRecord { Ok = true, Exhausted = true, Used = 229.6, Total = 501, Remain = 0, Pct = 0, Today = 229.6 };
        st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Exhausted, "action: exhausted");
        Eq(st.IconText, "0", "action: exhausted text 0");
        Eq(st.ArcPct, 0, "action: exhausted arc 0");
        Assert(st.Title.Contains("已用尽") && !st.Title.Contains("采样失败"), "action: exhausted title");

        // 未配置
        state.Settings.IconKeyId = null;
        st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Unconfigured, "action: unconfigured");
        Eq(st.Title, "Genius Battery", "action: unconfigured title");
    }

    private static void TestFormats()
    {
        Eq(Algorithms.FmtMoney(501), "501.0", "fmtMoney 501");
        Eq(Algorithms.FmtMoney(315.6), "315.6", "fmtMoney 315.6");
        Eq(Algorithms.FmtMoney(12.3), "12.30", "fmtMoney 12.3");
        Eq(Algorithms.FmtMoney(0.567), "0.567", "fmtMoney 0.567");
        Eq(Algorithms.NiceStep(12.3), 5.0, "niceStep 12.3");
        Eq(Algorithms.Hm(11.5), "11:30", "hm 11.5");
        Eq(Algorithms.Hm(24), "24:00", "hm 24");
    }

    private static void TestStorageHelpers()
    {
        Eq(Storage.MaskSecret("sk-65kN1234567890V8ve"), "sk-65k••••••••••V8ve", "maskSecret");
        Eq(Storage.MaskSecret("short"), "•••••", "maskSecret short");
        Eq(Storage.MaskSecret(""), "", "maskSecret empty");

        var state = new AppState
        {
            Groups = new List<GroupConfig> { new() { Id = "g", Keys = new List<KeyConfig> { new() { Id = "k1" } } } },
            Latest = new Dictionary<string, LatestRecord> { ["k1"] = new(), ["k2"] = new() },
            History = new Dictionary<string, Dictionary<string, List<HistoryPoint>>>
            {
                ["k1"] = new()
                {
                    ["2026-11-18"] = new() { new HistoryPoint { T = 1, Today = 1 } },
                    ["2026-11-19"] = new() { new HistoryPoint { T = 2, Today = 2 } },
                    ["2026-12-18"] = new() { new HistoryPoint { T = 3, Today = 3 } },
                },
                ["k2"] = new() { ["2026-10-01"] = new() { new HistoryPoint { T = 4, Today = 4 } } },
            },
        };
        var now = new DateTimeOffset(new DateTime(2026, 12, 18, 12, 0, 0)).ToUnixTimeMilliseconds();
        Storage.PruneHistory(state, now, 30);
        Assert(state.History["k1"].Keys.OrderBy(x => x).SequenceEqual(new[] { "2026-11-19", "2026-12-18" }), "pruneHistory 保留 30 天");
        Assert(!state.History.ContainsKey("k2"), "pruneHistory 清空空 key");

        Storage.PruneOrphans(state);
        Assert(state.Latest.Keys.SequenceEqual(new[] { "k1" }), "pruneOrphans latest");
        Assert(state.History.Keys.SequenceEqual(new[] { "k1" }), "pruneOrphans history");
    }

    private static void TestTheme()
    {
        Eq(Palette.NormalizeTheme(null), Palette.ThemeDark, "theme: null -> dark");
        Eq(Palette.NormalizeTheme(""), Palette.ThemeDark, "theme: 空 -> dark");
        Eq(Palette.NormalizeTheme("weird"), Palette.ThemeDark, "theme: 非法 -> dark");
        Eq(Palette.NormalizeTheme("light"), Palette.ThemeLight, "theme: light");
        Eq(Palette.NormalizeTheme("dark"), Palette.ThemeDark, "theme: dark");
        Eq(Palette.NormalizeTheme("system"), Palette.ThemeSystem, "theme: system");

        var state = new AppState();
        state.Settings.Theme = "weird";
        Storage.Normalize(state);
        Eq(state.Settings.Theme, Palette.ThemeDark, "theme: Normalize 修正非法值");
        Eq(new Settings().Theme, Palette.ThemeDark, "theme: 默认深色");
    }

    private static void TestDefaults()
    {
        // 首次安装默认值：除密钥（空 Secret）外全部预置
        var def = Storage.DefaultState();
        Eq(def.Groups.Count, 1, "default: 1 个默认分组");
        Eq(def.Groups[0].Name, "默认分组", "default: 分组名");
        Eq(def.Groups[0].BaseUrl, "https://www.packyapi.net", "default: BaseUrl");
        Eq(def.Groups[0].Adapter, "packy", "default: 适配器");
        Eq(def.Groups[0].Keys.Count, 1, "default: 1 条空密钥");
        Eq(def.Groups[0].Keys[0].Name, "主账号", "default: 密钥名");
        Eq(def.Groups[0].Keys[0].Secret, "", "default: Secret 留空");
        Eq(def.Settings.IntervalMin, 10, "default: 采样周期 10");
        Eq(def.Settings.Theme, Palette.ThemeDark, "default: 主题默认深色");
        Eq(def.Settings.ShowWidget, true, "default: 任务栏组件开启");
        Eq(def.Settings.TrayIconStyle, TrayIconStyles.App, "default: 托盘图标应用图标");

        var st = new Settings { TrayIconStyle = "weird" };
        Storage.Normalize(new AppState { Settings = st });
        Eq(st.TrayIconStyle, TrayIconStyles.App, "trayIconStyle: 非法回退 app");
        Eq(TrayIconStyles.Normalize("ring"), TrayIconStyles.Ring, "trayIconStyle: ring");
        Eq(TrayIconStyles.Normalize(null), TrayIconStyles.App, "trayIconStyle: null -> app");

        // 环形图标按扩展口径可绘制（32px 位图，不抛异常）
        using var ring = IconPainter.DrawRingBitmap(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"), 32);
        Eq(ring.Width, 32, "ring icon: 32px");
        using var ringFail = IconPainter.DrawRingBitmap(new ActionState(IconKind.Failed, "!", 63, 63, 315.6, "failed"), 32);
        Eq(ringFail.Height, 32, "ring icon: failed 32px");
    }

    private static void TestSumUsage()
    {
        // 总剩余额度口径：有效 total 计入；失败沿用上次成功；已用尽剩余 0 总额照算；从未采样不计入
        var state = new AppState
        {
            Groups = new List<GroupConfig>
            {
                new()
                {
                    Keys = new List<KeyConfig>
                    {
                        new() { Id = "a" }, new() { Id = "b" }, new() { Id = "c" }, new() { Id = "d" },
                    },
                },
            },
        };
        state.Latest["a"] = new LatestRecord { Ok = true, Total = 501, Used = 185.4, Remain = 315.6, Pct = 63 };
        state.Latest["b"] = new LatestRecord { Ok = true, Exhausted = true, Total = 501, Used = 501, Remain = 0, Pct = 0 };
        state.Latest["c"] = new LatestRecord { Ok = false, Total = 200, Used = 50, Remain = 150, Pct = 75, Err = "HTTP 500" };
        state.Latest["d"] = new LatestRecord { Ok = false, Err = "HTTP 401" };
        var u = Algorithms.SumUsage(state);
        Eq(u.HasData, true, "sumUsage: hasData");
        Eq(Math.Round(u.Total, 2), 1202.0, "sumUsage: total");
        Eq(Math.Round(u.Remain, 2), 465.6, "sumUsage: remain");
        Eq(u.Pct, 39, "sumUsage: pct");

        var none = Algorithms.SumUsage(new AppState());
        Eq(none.HasData, false, "sumUsage: 无数据 hasData=false");
        Eq(none.Pct, 0, "sumUsage: 无数据 pct=0");
        Eq(Algorithms.SumUsage(null).HasData, false, "sumUsage: null 安全");
    }

    private static void TestCurveAxis()
    {
        // 常规：窗口内 [22.6, 36.4] → 上下各留 10% (1.38) → [21.22, 37.78]
        var a = Algorithms.CurveAxisOf(new[] { 22.6, 30.0, 36.4 });
        Eq(Math.Round(a.Lo, 2), 21.22, "curveAxis: 常规 lo");
        Eq(Math.Round(a.Hi, 2), 37.78, "curveAxis: 常规 hi");
        Eq(a.Flat, false, "curveAxis: 常规 flat=false");

        // 下界不小于 0（金额不为负）：[0.2, 36.4] → span 36.2, pad 3.62 → lo 钳到 0, hi 40.02
        a = Algorithms.CurveAxisOf(new[] { 0.2, 0.5, 36.4 });
        Eq(a.Lo, 0.0, "curveAxis: lo 钳到 0");
        Eq(Math.Round(a.Hi, 2), 40.02, "curveAxis: hi 40.02");
        Eq(a.Flat, false, "curveAxis: 低起点 flat=false");

        // 跨零点：窗口含前一天高位 + 当天低位 → hi 取整个窗口最大值，span 变大 → 曲线等比缩小
        a = Algorithms.CurveAxisOf(new[] { 36.4, 0.2, 0.5, 0.8 });
        Eq(a.Lo, 0.0, "curveAxis: 跨零点 lo=0");
        Eq(Math.Round(a.Hi, 2), 40.02, "curveAxis: 跨零点 hi=40.02");

        // 平线 / 单点：Flat=true（画在 50% 高度）
        a = Algorithms.CurveAxisOf(new[] { 30.0, 30.0, 30.0 });
        Eq(a.Flat, true, "curveAxis: 平线 flat=true");
        a = Algorithms.CurveAxisOf(new[] { 36.4 });
        Eq(a.Flat, true, "curveAxis: 单点 flat=true");

        // 空列表 / null 安全
        Eq(Algorithms.CurveAxisOf(Array.Empty<double>()).Flat, true, "curveAxis: 空 flat=true");
        Eq(Algorithms.CurveAxisOf(null!).Flat, true, "curveAxis: null flat=true");
    }

    private static void TestWidgetSize()
    {
        // 横向任务栏：窗口铺满任务栏高度；40px（96 DPI 基准）→ 宽 176+8=184、高 40
        var s = TaskbarWidget.ComputeWidgetSize(false, 1920, 40, 96);
        Eq(s.Width, 184, "widgetSize: 横向 40 宽");
        Eq(s.Height, 40, "widgetSize: 横向 40 高");
        // 横向变高：48px → k=(48-8)/32=1.25 → 宽 round(176*1.25+8)=228、高 48
        s = TaskbarWidget.ComputeWidgetSize(false, 1920, 48, 96);
        Eq(s.Width, 228, "widgetSize: 横向 48 宽");
        Eq(s.Height, 48, "widgetSize: 横向 48 高");
        // 横向变矮（32px）→ k=(32-8)/32=0.75 → 宽 round(176*0.75+8)=140、高 32
        s = TaskbarWidget.ComputeWidgetSize(false, 1920, 32, 96);
        Eq(s.Width, 140, "widgetSize: 横向 32 宽");
        Eq(s.Height, 32, "widgetSize: 横向 32 高");
        // 竖向任务栏：窗口铺满任务栏宽度；120px（96 DPI 基准）→ 宽 120、高 60+8=68
        s = TaskbarWidget.ComputeWidgetSize(true, 120, 1080, 96);
        Eq(s.Width, 120, "widgetSize: 竖向 120 宽");
        Eq(s.Height, 68, "widgetSize: 竖向 120 高");
        // 竖向变宽：160px → k=(160-8)/112=1.3571 → 高 round(60*1.3571+8)=89、宽 160
        s = TaskbarWidget.ComputeWidgetSize(true, 160, 1080, 96);
        Eq(s.Width, 160, "widgetSize: 竖向 160 宽");
        Eq(s.Height, 89, "widgetSize: 竖向 160 高");
        // 120 DPI：40 逻辑 px 厚的横向任务栏（物理 50px）→ 高 50，宽 round(184*1.25)=230
        s = TaskbarWidget.ComputeWidgetSize(false, 2560, 50, 120);
        Eq(s.Height, 50, "widgetSize: 横向 120DPI 高");
        Eq(s.Width, 230, "widgetSize: 横向 120DPI 宽");
    }

    private static void TestAdapter()
    {
        var http = new HttpClient(new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == "https://www.packyapi.net/api/usage/token/" &&
                req.Headers.Authorization?.ToString() == "Bearer sk-test")
            {
                return Json(HttpStatusCode.OK,
                    "{\"code\":true,\"data\":{\"total_granted\":250500000,\"total_available\":248000000}}");
            }
            if (req.RequestUri!.AbsoluteUri.Contains("/401bad"))
            {
                return Json(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"[sk-xxxx] 无效的令牌\"}}");
            }
            if (req.RequestUri!.AbsoluteUri.Contains("/401"))
            {
                return Json(HttpStatusCode.Unauthorized,
                    "{\"error\":{\"code\":\"\",\"message\":\"[sk-65kN****V8ve] 该令牌额度已用尽 !token.UnlimitedQuota && token.RemainQuota = -161754\"}}");
            }
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }));

        var r = PackyAdapter.FetchUsageAsync(http, "https://www.packyapi.net/", "sk-test").GetAwaiter().GetResult();
        Assert(r.Ok, "adapter: 200 ok");
        Eq(r.Total, 501.0, "adapter: total 501");
        Eq(r.Used, 5.0, "adapter: used 5");

        r = PackyAdapter.FetchUsageAsync(http, "https://x.test/401", "s").GetAwaiter().GetResult();
        Eq(r.Ok, false, "adapter: 401 !ok");
        Eq(r.Exhausted, true, "adapter: 401 额度用尽 -> exhausted");
        Assert(r.Err!.StartsWith("HTTP 401 "), "adapter: 401 err 前缀");

        r = PackyAdapter.FetchUsageAsync(http, "https://x.test/401bad", "s").GetAwaiter().GetResult();
        Eq(r.Exhausted, false, "adapter: 其它 401 不算 exhausted");

        r = PackyAdapter.FetchUsageAsync(http, "https://x.test/500", "s").GetAwaiter().GetResult();
        Eq(r.Ok, false, "adapter: 500 失败");
        Eq(r.Err, "HTTP 500", "adapter: 500 无 body -> HTTP 500");
    }
}
