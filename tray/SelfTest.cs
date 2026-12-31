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
        TestThresholds();
        TestCurveAxis();
        TestWidgetSize();
        TestHoverLocation();
        TestAdapter();
        TestUpdateChecker();
        TestFailureHelpers();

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
        Eq(rec.Pct, 99.0, "record: 失败保留 pct");
        Assert(rec.HasData, "record: 失败保留旧数据 HasData=true");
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
        Eq(Math.Round(Algorithms.ExpectedDaily(later, D1218)!.Value.Daily, 2, MidpointRounding.AwayFromZero), 32.79,
            "expectedDaily 同天固定");

        // 跨天重算
        var next = new LatestRecord { Ok = true, Total = 501, Used = 200, Remain = 301, Today = 0 };
        Eq(Math.Round(Algorithms.ExpectedDaily(next, D1219)!.Value.Daily, 2, MidpointRounding.AwayFromZero), 33.44,
            "expectedDaily 跨天重算");

        Assert(Algorithms.ExpectedDaily(new LatestRecord { Ok = false }, D1218) == null, "expectedDaily: 失败态 null");
        // 失败但保留了上次成功读数：仍按旧读数计算今日上限，不因失败把参考线弄没
        var failedOld = new LatestRecord
            { Ok = false, Total = 501, Used = 185.4, Remain = 315.6, Pct = 63, Today = 12.3, Err = "HTTP 500" };
        var failedExp = Algorithms.ExpectedDaily(failedOld, D1218);
        Assert(failedExp != null, "expectedDaily: 失败保留旧数据仍计算");
        Eq(Math.Round(failedExp!.Value.Daily, 2, MidpointRounding.AwayFromZero), 32.79, "expectedDaily: 失败保留旧数据值");
        Assert(
            Algorithms.ExpectedDaily(new LatestRecord { Ok = true, Exhausted = true, Total = 501, Remain = 0, Pct = 0 },
                D1218) == null, "expectedDaily: exhausted null");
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
                new()
                {
                    Name = "Packy 主账号",
                    Keys = new List<KeyConfig>
                        { new() { Id = "k1", Name = "令牌 A" }, new() { Id = "k2", Name = "令牌 B" } }
                },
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
        state.Latest["k1"] = new LatestRecord
            { Ok = false, Used = 185.4, Total = 501, Remain = 315.6, Pct = 63, Err = "HTTP 401" };
        st = Algorithms.ComputeActionState(state);
        Eq(st.Kind, IconKind.Failed, "action: failed");
        Eq(st.IconText, "!", "action: failed text !");
        Eq(st.ArcPct, 63, "action: failed arc 沿用 pct");
        Assert(st.Title.Contains("⚠ 采样失败"), "action: failed title");

        // 额度用尽 → 0 红环，不是失败
        state.Latest["k1"] = new LatestRecord
            { Ok = true, Exhausted = true, Used = 229.6, Total = 501, Remain = 0, Pct = 0, Today = 229.6 };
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
        Eq(Storage.MaskSecret("sk-65kN1234567890V8ve"), "sk-65k********V8ve", "maskSecret");
        Eq(Storage.MaskSecret("short"), "********", "maskSecret short");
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
        Assert(state.History["k1"].Keys.OrderBy(x => x).SequenceEqual(new[] { "2026-11-19", "2026-12-18" }),
            "pruneHistory 保留 30 天");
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
        Eq(Algorithms.IntervalLabel(30), "每 30 分钟", "采样间隔：分钟");
        Eq(Algorithms.IntervalLabel(60), "每 1 小时", "采样间隔：一小时");
        Eq(Algorithms.IntervalLabel(120), "每 2 小时", "采样间隔：两小时");
        Eq(def.Settings.Theme, Palette.ThemeDark, "default: 主题默认深色");
        Eq(def.Settings.WidgetPct, true, "default: 组件剩余百分比开启");
        Eq(def.Settings.WidgetToday, true, "default: 组件今日消耗开启");
        Eq(def.Settings.WidgetCurve, true, "default: 组件曲线展示开启");
        Eq(def.Settings.WidgetVisible, true, "default: 组件可见");
        Eq(def.Settings.ShowWidget, null, "default: 不再写旧 showWidget");
        Eq(def.Settings.TrayIconStyle, TrayIconStyles.App, "default: 托盘图标应用图标");

        // 旧版 showWidget:false → 三项全关迁移；showWidget:true → 三项保持默认开且清掉旧字段
        var legacyOff = new Settings { ShowWidget = false };
        Storage.Normalize(new AppState { Settings = legacyOff });
        Eq(legacyOff.WidgetPct, false, "migrate: showWidget:false -> pct false");
        Eq(legacyOff.WidgetToday, false, "migrate: showWidget:false -> today false");
        Eq(legacyOff.WidgetCurve, false, "migrate: showWidget:false -> curve false");
        Eq(legacyOff.WidgetVisible, false, "migrate: showWidget:false -> 组件隐藏");
        Eq(legacyOff.ShowWidget, null, "migrate: 清理 showWidget");
        var legacyOn = new Settings { ShowWidget = true };
        Storage.Normalize(new AppState { Settings = legacyOn });
        Eq(legacyOn.WidgetVisible, true, "migrate: showWidget:true -> 组件可见");
        Eq(legacyOn.ShowWidget, null, "migrate: showWidget:true 清理旧字段");
        Eq(new Settings { WidgetPct = false, WidgetToday = false, WidgetCurve = false }.WidgetVisible, false,
            "widgetVisible: 三项全关");

        var st = new Settings { TrayIconStyle = "weird" };
        Storage.Normalize(new AppState { Settings = st });
        Eq(st.TrayIconStyle, TrayIconStyles.App, "trayIconStyle: 非法回退 app");
        Eq(TrayIconStyles.Normalize("ring"), TrayIconStyles.Ring, "trayIconStyle: ring");
        Eq(TrayIconStyles.Normalize(null), TrayIconStyles.App, "trayIconStyle: null -> app");

        // 环形图标按扩展口径可绘制（32px 位图，不抛异常）
        using var ring = IconPainter.DrawRingBitmap(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"), 32);
        Eq(ring.Width, 32, "ring icon: 32px");
        using var ringFail =
            IconPainter.DrawRingBitmap(new ActionState(IconKind.Failed, "!", 63, 63, 315.6, "failed"), 32);
        Eq(ringFail.Height, 32, "ring icon: failed 32px");
    }

    private static void TestThresholds()
    {
        var state = Storage.DefaultState();
        var group = state.Groups[0];
        var key = group.Keys[0];
        key.AlertLimit = 10m;
        group.AlertLimit = 10m;
        Eq(Algorithms.Alerts(state).Count(), 0, "无数据不告警");
        var record = new LatestRecord { Total = 100, Remain = 10 };
        state.Latest[key.Id] = record;
        Eq(Algorithms.Alerts(Storage.Clone(state)).Count(), 2, "阈值持久化且包含等值");
        record.Remain = 10.01;
        Eq(Algorithms.Alerts(state).Count(), 0, "恢复后清除告警");
        record.Exhausted = true;
        key.AlertLimit = 0;
        group.AlertLimit = null;
        Eq(Algorithms.Alerts(state).Single().Key?.Id, key.Id, "零额度告警");
        Eq(Storage.MaskSecret("1234567890"), "********", "短密钥不泄露");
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
        state.Latest["b"] = new LatestRecord
            { Ok = true, Exhausted = true, Total = 501, Used = 501, Remain = 0, Pct = 0 };
        state.Latest["c"] = new LatestRecord
            { Ok = false, Total = 200, Used = 50, Remain = 150, Pct = 75, Err = "HTTP 500" };
        state.Latest["d"] = new LatestRecord { Ok = false, Err = "HTTP 401" };
        var u = Algorithms.SumUsage(state);
        Eq(u.HasData, true, "sumUsage: hasData");
        Eq(Math.Round(u.Total, 2), 1202.0, "sumUsage: total");
        Eq(Math.Round(u.Remain, 2), 465.6, "sumUsage: remain");
        Eq(u.Pct, 39, "sumUsage: pct");
        Eq(u.Today.HasValue, false, "未采样今日消耗时不显示零");
        var day = Algorithms.LocalDayKey(DateTime.Today);
        state.Latest["a"].Day = day;
        state.Latest["a"].Today = 210;
        state.Latest["b"].Day = day;
        state.Latest["b"].Today = 12;
        state.Latest["c"].Day = Algorithms.LocalDayKey(DateTime.Today.AddDays(-1));
        state.Latest["c"].Today = 30;
        var group = Algorithms.SumUsage(state);
        Eq(group.Today, (double?)222, "累计当日消耗保留重置前金额，排除昨日数据");
        Eq(Math.Round(group.TodayInQuota, 2), 197.4, "按密钥限制灰段宽度，用尽后仍显示今日消耗");
        Eq(Algorithms.UsageOf(state.Latest["c"]).TodayInQuota, 0d, "过期采样无今日灰段");
        state.Latest["a"].Today = 0;
        Eq(Algorithms.UsageOf(state.Latest["a"]).Today, (double?)0, "零消耗与无数据分开");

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

    private static void TestHoverLocation()
    {
        var screen = new Rectangle(-1920, 0, 1920, 1080);
        var size = new Size(460, 435);
        var bottom = new Rectangle(-1920, 0, 1920, 1040);
        Eq(TrayContext.HoverLocation(new Rectangle(-220, 1040, 160, 40), screen, bottom, size, false),
            new Point(-520, 597), "负坐标显示器底部任务栏按缩放后尺寸定位");
        var top = new Rectangle(-1920, 40, 1920, 1040);
        Eq(TrayContext.HoverLocation(new Rectangle(-1920, 0, 160, 40), screen, top, size, false),
            new Point(-1912, 48), "顶部任务栏靠左不越界");
        var left = new Rectangle(-1860, 0, 1860, 1080);
        Eq(TrayContext.HoverLocation(new Rectangle(-1920, 820, 60, 160), screen, left, size, true),
            new Point(-1852, 545), "左侧任务栏从工作区内侧展开");
        var right = new Rectangle(-1920, 0, 1860, 1080);
        Eq(TrayContext.HoverLocation(new Rectangle(-60, 0, 60, 160), screen, right, size, true),
            new Point(-528, 8), "右侧任务栏贴近顶部不越界");
    }

    private static void TestWidgetSize()
    {
        // 横向 K1：底板高 = 任务栏高 − 8；窗口高铺满任务栏高
        var s = TaskbarWidget.ComputeWidgetSize(false, 1920, 40, 96);
        Eq(s.Height, 40, "widgetSize: 横向 40 高");
        var l = TaskbarWidget.ComputeTileLayout(false, 0, 32, true, true, true, "63%", "+¥36.40");
        // K1 全开：底板宽 = 7 + pctW + 3 + todayW + 3 + 36 + 5
        Eq(Math.Round(l.TileW, 2), Math.Round(l.PctW + l.TodayW + 54f, 2), "widgetLayout: K1 底板宽公式");
        Eq(Math.Round(l.CurveW, 2), 36.0, "widgetLayout: K1 曲线固定 36");
        Eq(s.Width, (int)Math.Round(l.TileW + 8f), "widgetSize: 横向 40 窗口宽 = 底板 + 8");
        Eq(Math.Round(l.PctFont, 2), 14.5, "widgetLayout: K1 63% 14.5px");
        Eq(Math.Round(l.TodayFont, 2), 10.5, "widgetLayout: K1 今日 10.5px");
        Assert(s.Width < 160, "widgetSize: K1 比旧 156 更紧凑（窄于 H1 全开）");

        // 横向 48：k=1.25 → 底板高 40、字号 ×1.25、曲线 45、窗口高 48
        var l48 = TaskbarWidget.ComputeTileLayout(false, 0, 40, true, true, true, "63%", "+¥36.40");
        Eq(Math.Round(l48.K, 2), 1.25, "widgetLayout: 横向 48 k=1.25");
        Eq(Math.Round(l48.PctFont, 3), 18.125, "widgetLayout: 横向 48 字号 ×1.25");
        Eq(Math.Round(l48.CurveW, 2), 45.0, "widgetLayout: 横向 48 曲线 45");
        Eq(TaskbarWidget.ComputeWidgetSize(false, 1920, 48, 96).Height, 48, "widgetSize: 横向 48 高");
        // 横向 32：k=0.75
        var l32 = TaskbarWidget.ComputeTileLayout(false, 0, 24, true, true, true, "63%", "+¥36.40");
        Eq(Math.Round(l32.K, 2), 0.75, "widgetLayout: 横向 32 k=0.75");
        Eq(Math.Round(l32.CurveW, 2), 27.0, "widgetLayout: 横向 32 曲线 27");

        // 横向：关某项只收缩底板，曲线仍固定 36k（不放大）
        var lNoToday = TaskbarWidget.ComputeTileLayout(false, 0, 32, true, false, true, "63%", "+¥36.40");
        Eq(Math.Round(lNoToday.CurveW, 2), 36.0, "widgetLayout: 去今日曲线仍 36");
        Assert(lNoToday.TileW < l.TileW, "widgetLayout: 去今日底板收缩");
        Eq(Math.Round(lNoToday.TileW, 2), Math.Round(l.PctW + 51f, 2), "widgetLayout: 去今日底板公式");
        var lNoPct = TaskbarWidget.ComputeTileLayout(false, 0, 32, false, true, true, "63%", "+¥36.40");
        Eq(Math.Round(lNoPct.CurveW, 2), 36.0, "widgetLayout: 去剩余曲线仍 36");
        Assert(lNoPct.TileW < l.TileW, "widgetLayout: 去剩余底板收缩");
        var lCurveOnly = TaskbarWidget.ComputeTileLayout(false, 0, 32, false, false, true, "63%", "+¥36.40");
        Eq(Math.Round(lCurveOnly.TileW, 2), 48.0, "widgetLayout: 仅曲线底板 7+36+5=48");
        Eq(Math.Round(lCurveOnly.CurveW, 2), 36.0, "widgetLayout: 仅曲线 36");
        // 横向：关曲线 → 底板 = 7 + 文字宽 + 5
        var lNoCurve = TaskbarWidget.ComputeTileLayout(false, 0, 32, true, true, false, "63%", "+¥36.40");
        Eq(lNoCurve.ShowCurve, false, "widgetLayout: 横向曲线开关关闭");
        Eq(Math.Round(lNoCurve.CurveW, 2), 0.0, "widgetLayout: 无曲线 CurveW=0");
        Eq(Math.Round(lNoCurve.TileW, 2), Math.Round(l.PctW + l.TodayW + 15f, 2), "widgetLayout: 无曲线底板公式");
        // 横向：4 位金额 → 曲线仍 36、底板随文字变宽
        var l4 = TaskbarWidget.ComputeTileLayout(false, 0, 32, true, true, true, "63%", "+¥1234.5");
        Eq(Math.Round(l4.CurveW, 2), 36.0, "widgetLayout: 4 位金额曲线仍 36");
        Assert(l4.TileW > l.TileW, "widgetLayout: 4 位金额底板变宽");
        // 横向：三项全关 → 底板仅左右边距 12（实际会被隐藏）
        var lNone = TaskbarWidget.ComputeTileLayout(false, 0, 32, false, false, false, "63%", "+¥36.40");
        Eq(Math.Round(lNone.TileW, 2), 12.0, "widgetLayout: 三项全关底板 12");

        // 竖向 V2：标准 120 逻辑宽 → 底板 112×60、窗口 120×68
        s = TaskbarWidget.ComputeWidgetSize(true, 120, 1080, 96);
        Eq(s.Width, 120, "widgetSize: 竖向 120 宽");
        Eq(s.Height, 68, "widgetSize: 竖向 120 高");
        l = TaskbarWidget.ComputeTileLayout(true, 112, 60, true, true, true, "63%", "+¥36.40");
        Eq(Math.Round(l.TileH, 2), 60.0, "widgetLayout: 竖向 112 底板高 60");
        Eq(Math.Round(l.PctFont, 3), 16.464, "widgetLayout: 竖向 112 63% 字号");
        Eq(Math.Round(l.TodayFont, 2), 11.5, "widgetLayout: 竖向 112 今日 11.5px");
        Eq(l.ShowCurve, true, "widgetLayout: 竖向 112 保留曲线");
        Eq(Math.Round(l.CurveW, 2), 96.0, "widgetLayout: 竖向 112 曲线宽 96");

        // 竖向阈值：底板宽 ≥ 88 保留曲线；< 88 去曲线
        l = TaskbarWidget.ComputeTileLayout(true, 88, 47, true, true, true, "63%", "+¥1234.5");
        Eq(l.ShowCurve, true, "widgetLayout: 竖向底板 88 保留曲线");
        l = TaskbarWidget.ComputeTileLayout(true, 80, 43, true, true, true, "63%", "+¥1234.5");
        Eq(l.ShowCurve, false, "widgetLayout: 竖向底板 80 去曲线");
        l = TaskbarWidget.ComputeTileLayout(true, 112, 60, true, true, false, "63%", "+¥1234.5");
        Eq(l.ShowCurve, false, "widgetLayout: 竖向曲线开关关闭");
        Eq(l.ShowPct && l.ShowToday, true, "widgetLayout: 竖向去曲线仍保留文字");
        // 竖向 V2 下限：窄底板不再等比缩到看不清（高 ≥ 46、63% ≥ 12.5、今日 ≥ 9）
        l = TaskbarWidget.ComputeTileLayout(true, 80, 43, true, true, true, "63%", "+¥1234.5");
        Eq(Math.Round(l.TileH, 2), 46.0, "widgetLayout: 竖向 80 底板高下限 46");
        Eq(Math.Round(l.PctFont, 2), 12.5, "widgetLayout: 竖向 80 63% 下限 12.5");
        Eq(Math.Round(l.TodayFont, 2), 9.0, "widgetLayout: 竖向 80 今日下限 9");
        l = TaskbarWidget.ComputeTileLayout(true, 64, 34, true, true, true, "63%", "+¥1234.5");
        Eq(Math.Round(l.TileH, 2), 46.0, "widgetLayout: 竖向 64 底板高下限 46");
        Eq(Math.Round(l.PctFont, 2), 12.5, "widgetLayout: 竖向 64 63% 下限 12.5");
        Eq(Math.Round(l.TodayFont, 2), 9.0, "widgetLayout: 竖向 64 今日下限 9");
        l = TaskbarWidget.ComputeTileLayout(true, 56, 30, true, true, true, "63%", "+¥36.40");
        Eq(Math.Round(l.TileH, 2), 46.0, "widgetLayout: 竖向 56 底板高下限 46");
        Eq(Math.Round(l.PctFont, 2), 12.5, "widgetLayout: 竖向 56 63% 下限 12.5");

        // 竖向窗口尺寸随宽度变化（V2）：88 逻辑宽 → 底板 80×46、窗口 88×54；高上限 60（160 宽也是 68 高）
        s = TaskbarWidget.ComputeWidgetSize(true, 88, 1080, 96);
        Eq(s.Width, 88, "widgetSize: 竖向 88 宽");
        Eq(s.Height, 54, "widgetSize: 竖向 88 高（46+8）");
        s = TaskbarWidget.ComputeWidgetSize(true, 160, 1080, 96);
        Eq(s.Width, 160, "widgetSize: 竖向 160 宽");
        Eq(s.Height, 68, "widgetSize: 竖向 160 高（上限 60+8）");
        // 120 DPI 横向：40 逻辑高（物理 50）→ 窗口高 50
        s = TaskbarWidget.ComputeWidgetSize(false, 2560, 50, 120);
        Eq(s.Height, 50, "widgetSize: 横向 120DPI 高");
        // 120 DPI 竖向：120 逻辑宽（物理 150）→ 窗口 150×85
        s = TaskbarWidget.ComputeWidgetSize(true, 150, 1440, 120);
        Eq(s.Width, 150, "widgetSize: 竖向 120DPI 宽");
        Eq(s.Height, 85, "widgetSize: 竖向 120DPI 高");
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

    private static void TestUpdateChecker()
    {
        Eq(UpdateChecker.ParseVersion("v0.4.2"), new Version(0, 4, 2), "update: ParseVersion v0.4.2");
        Eq(UpdateChecker.ParseVersion("0.4.2"), new Version(0, 4, 2), "update: ParseVersion 0.4.2");
        Eq(UpdateChecker.ParseVersion("v1.0"), new Version(1, 0, 0), "update: ParseVersion 两段");
        Eq(UpdateChecker.ParseVersion("v0.4.2-beta"), null, "update: ParseVersion 预发布后缀不接受");
        Eq(UpdateChecker.ParseVersion("abc"), null, "update: ParseVersion 非数字");
        Eq(UpdateChecker.ParseVersion(""), null, "update: ParseVersion 空串");
        Eq(UpdateChecker.ParseVersion(null), null, "update: ParseVersion null");

        const string loc = "https://github.com/Pius-x/genius-battery/releases/tag/v0.5.0";
        var info = UpdateChecker.ParseLatestLocation(loc, new Version(0, 4, 1));
        Assert(info != null, "update: 新版本解析成功");
        Eq(info?.Version, "0.5.0", "update: 版本号");
        Eq(info?.Tag, "v0.5.0", "update: tag");
        Eq(info?.DownloadUrl,
            "https://github.com/Pius-x/genius-battery/releases/download/v0.5.0/genius-battery-tray-v0.5.0-setup.exe",
            "update: 下载地址");
        Eq(info?.PageUrl, "https://github.com/Pius-x/genius-battery/releases/tag/v0.5.0", "update: Release 页面");
        Eq(UpdateChecker.ParseLatestLocation("/Pius-x/genius-battery/releases/tag/v0.5.0", new Version(0, 4, 1))?.Tag,
            "v0.5.0", "update: 相对路径 Location 也能解析");
        Eq(UpdateChecker.ParseLatestLocation(loc + "?x=1", new Version(0, 4, 1))?.Tag, "v0.5.0", "update: 去掉查询串");
        Eq(UpdateChecker.ParseLatestLocation(loc, new Version(0, 5, 0)), null, "update: 同版本不提示");
        Eq(UpdateChecker.ParseLatestLocation(loc, new Version(0, 6, 0)), null, "update: 更高版本不提示");
        Eq(UpdateChecker.ParseLatestLocation("https://github.com/Pius-x/genius-battery/releases", null!), null,
            "update: 非 tag Location");
        Eq(
            UpdateChecker.ParseLatestLocation("https://github.com/Pius-x/genius-battery/releases/tag/nightly",
                new Version(0, 4, 1)), null, "update: 非版本 tag 忽略");
        Eq(UpdateChecker.ParseLatestLocation(null, new Version(0, 4, 1)), null, "update: 空 Location 返回 null");

        var fakeHttp = new HttpClient(new FakeHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri(loc);
            return r;
        }));
        var viaHttp = UpdateChecker.CheckAsync(fakeHttp, new Version(0, 4, 1)).GetAwaiter().GetResult();
        Eq(viaHttp?.Version, "0.5.0", "update: CheckAsync 通过 302 Location 拿到新版本");
        var currentResult = UpdateChecker.CheckResultAsync(fakeHttp, new Version(0, 5, 0)).GetAwaiter().GetResult();
        Eq(currentResult.Message, "已是最新版本", "手动检查当前版本");
        var badHttp = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        Eq(UpdateChecker.CheckAsync(badHttp, new Version(0, 4, 1)).GetAwaiter().GetResult(), null,
            "update: CheckAsync 非重定向静默返回 null");
        var okHttp = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        Eq(UpdateChecker.CheckAsync(okHttp, new Version(0, 4, 1)).GetAwaiter().GetResult(), null,
            "update: 没有重定向（无更新）返回 null");

        Eq(UpdateChecker.CheckAsync(null, new Version(0, 0, 0)).GetAwaiter().GetResult(), null,
            "update: 开发构建（0.0.0）不检查");
    }

    private static void TestFailureHelpers()
    {
        // HasData：有成功读数（含采样失败保留旧值）为 true；从未成功过的失败记录为 false
        Assert(new LatestRecord { Ok = false, Used = 5, Total = 501, Pct = 99 }.HasData, "hasData: 失败保留旧值 true");
        Assert(!new LatestRecord { Ok = false, Err = "HTTP 401" }.HasData, "hasData: 失败无旧值 false");
        Assert(new LatestRecord { Ok = true, Used = 5, Total = 501, Pct = 99 }.HasData, "hasData: 正常 true");
        Assert(!new LatestRecord { Ok = true, Used = 0, Total = 0, Pct = 0 }.HasData, "hasData: total=0 false");

        // 错误气泡折行：短文本一行；保留原文换行；超宽折成多行；maxLines 截断加省略号
        using var f = DrawUtil.Font(12f);
        Eq(DrawUtil.WrapLines("短文本", f, 200f).Count, 1, "wrap: 短文本一行");
        Eq(DrawUtil.WrapLines("第一行\n第二行", f, 200f).Count, 2, "wrap: 保留原文换行");
        Assert(DrawUtil.WrapLines(new string('测', 40), f, 100f).Count > 1, "wrap: 超宽折成多行");
        var clamp = DrawUtil.WrapLines("a\nb\nc\nd", f, 200f, 2);
        Eq(clamp.Count, 2, "wrap: maxLines 限制行数");
        Assert(clamp[1].EndsWith("…"), "wrap: 末行加省略号");
    }
}