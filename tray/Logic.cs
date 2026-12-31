using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BloodBarTray;

public sealed record FetchResult(bool Ok, bool Exhausted, double Used, double Total, string? Err);

/// <summary>packy 用量接口适配器（与扩展 src/adapters.js 同口径）</summary>
public static class PackyAdapter
{
    private const double TokenPerYuan = 500000;
    private static readonly Regex ExhaustedRe = new("额度已用尽|RemainQuota\\s*=\\s*-", RegexOptions.Compiled);

    public static async Task<FetchResult> FetchUsageAsync(HttpClient http, string baseUrl, string secret)
    {
        var url = (baseUrl ?? "").TrimEnd('/') + "/api/usage/token/";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HttpResponseMessage res;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + secret);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            res = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new FetchResult(false, false, 0, 0, "请求超时（15 秒）");
        }
        catch (Exception ex)
        {
            return new FetchResult(false, false, 0, 0, ex.Message);
        }

        using (res)
        {
            string body;
            try
            {
                // net48 的 ReadAsStringAsync 不支持 CancellationToken；SendAsync 默认已读完响应体并受上面的 15 秒超时约束
                body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch
            {
                body = "";
            }

            JsonDocument? doc = null;
            try
            {
                if (body.Length > 0) doc = JsonDocument.Parse(body);
            }
            catch
            {
                doc = null;
            }

            using (doc)
            {
                var root = doc?.RootElement;
                var status = (int)res.StatusCode;

                bool codeTrue = root is { ValueKind: JsonValueKind.Object } r &&
                                r.TryGetProperty("code", out var code) &&
                                code.ValueKind == JsonValueKind.True;

                if (!res.IsSuccessStatusCode || root is null || !codeTrue)
                {
                    string? message = null;
                    if (root is { ValueKind: JsonValueKind.Object } r2)
                    {
                        if (r2.TryGetProperty("error", out var errEl) &&
                            errEl.ValueKind == JsonValueKind.Object &&
                            errEl.TryGetProperty("message", out var msgEl) &&
                            msgEl.ValueKind == JsonValueKind.String)
                        {
                            message = msgEl.GetString();
                        }

                        if (string.IsNullOrEmpty(message) &&
                            r2.TryGetProperty("message", out var m2) &&
                            m2.ValueKind == JsonValueKind.String)
                        {
                            message = m2.GetString();
                        }
                    }

                    var fallback = "HTTP " + status;
                    if (string.IsNullOrEmpty(message)) message = fallback;
                    var errStr = message == fallback ? message : "HTTP " + status + " " + message;
                    var exhausted = ExhaustedRe.IsMatch(message);
                    return new FetchResult(false, exhausted, 0, 0, errStr);
                }

                var data = root.Value.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                    ? d
                    : default;
                double granted = 0, available = 0;
                if (data.ValueKind == JsonValueKind.Object)
                {
                    if (data.TryGetProperty("total_granted", out var tg) && tg.TryGetDouble(out var tgv)) granted = tgv;
                    if (data.TryGetProperty("total_available", out var ta) && ta.TryGetDouble(out var tav))
                        available = tav;
                }

                return new FetchResult(
                    true,
                    false,
                    (granted - available) / TokenPerYuan,
                    granted / TokenPerYuan,
                    null);
            }
        }
    }
}

public enum IconKind
{
    Unconfigured,
    Ok,
    Exhausted,
    Failed,
}

public sealed record ActionState(IconKind Kind, string IconText, int ArcPct, int? Pct, double Remain, string Title);

/// <summary>全部密钥总剩余额度汇总（口径同扩展设置页：有有效总额的密钥才计入）</summary>
public readonly record struct UsageTotal(double Remain, double Total, bool HasData)
{
    internal double? Today { get; init; }
    internal double TodayInQuota { get; init; }
    internal string TodayText => Today.HasValue ? $"今日 ¥{Today.Value:0.00}" : "今日 —";

    public int Pct => Total > 0
        ? MathCompat.Clamp((int)Math.Round(Remain / Total * 100, MidpointRounding.AwayFromZero), 0, 100)
        : 0;
}

/// <summary>
/// 任务栏组件曲线的 Y 轴范围（不固定从 0 开始）：按窗口内 [最小值, 最大值] 上下各留 padRatio 余量，
/// 曲线落在中间约 1/(1+2·padRatio) 的高度；金额轴下界不小于 0，平线 / 单点标记 Flat。
/// </summary>
public readonly record struct CurveAxis(double Lo, double Hi, bool Flat);

public static class Algorithms
{
    /// <summary>设置菜单和两个面板统一显示采样间隔。</summary>
    internal static string IntervalLabel(int minutes)
    {
        if (minutes is 60 or 120) return "每 " + minutes / 60 + " 小时";
        return "每 " + minutes + " 分钟";
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static double Round6(double v) => Math.Round(v, 6, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 任务栏组件曲线 Y 轴自适应范围（不从 0 起算）：lo = min、hi = max、span = hi − lo，
    /// 上下各留 padRatio × span；下界限制为不小于 0（金额不为负）；span &lt; 0.01（平线 / 单点）时 Flat = true。
    /// </summary>
    public static CurveAxis CurveAxisOf(IReadOnlyList<double> values, double padRatio = 0.10)
    {
        if (values == null || values.Count == 0) return new CurveAxis(0, 1, true);
        double lo = values[0], hi = values[0];
        for (var i = 1; i < values.Count; i++)
        {
            var v = values[i];
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }

        var span = hi - lo;
        if (span < 0.01) return new CurveAxis(lo - 1, hi + 1, true);
        var pad = span * padRatio;
        var yLo = lo - pad;
        if (yLo < 0) yLo = 0;
        return new CurveAxis(yLo, hi + pad, false);
    }

    /// <summary>
    /// 全部密钥总剩余额度汇总（口径同扩展设置页）：有有效 total 的密钥才计入——采样失败但保留上次成功数据的计入、
    /// 已用尽 exhausted 剩余计 0 且总额照算、从未采样不计入。
    /// </summary>
    public static UsageTotal SumUsage(AppState? state) =>
        state == null ? default : SumUsage(state, state.Groups.SelectMany(group => group.Keys));

    public static UsageTotal SumUsage(AppState state, IEnumerable<KeyConfig> keys)
    {
        double remain = 0, total = 0;
        double? today = null;
        double todayInQuota = 0;
        foreach (var key in keys)
        {
            if (!state.Latest.TryGetValue(key.Id, out var record)) continue;
            var usage = UsageOf(record);
            remain += usage.Remain;
            total += usage.Total;
            if (usage.Today.HasValue) today = (today ?? 0) + usage.Today.Value;
            todayInQuota += usage.TodayInQuota;
        }

        return new UsageTotal(remain, total, total > 0) { Today = today, TodayInQuota = todayInQuota };
    }

    public static UsageTotal UsageOf(LatestRecord? record)
    {
        if (record?.Total is not double total || total <= 0) return default;
        var balance = record.Exhausted ? 0 : Math.Max(0, record.Remain ?? (total - (record.Used ?? 0)));
        double? today = null;
        if (record.Day == LocalDayKey(DateTime.Today) && record.Today is double spent && spent >= 0)
            today = spent;
        // 同日重置会保留累计消耗，逐个密钥截取灰段，避免占用其他密钥的历史用量。
        return new UsageTotal(balance, total, true)
        {
            Today = today,
            TodayInQuota = Math.Min(today ?? 0, Math.Max(0, total - balance))
        };
    }

    public static bool IsLow(UsageTotal usage, decimal? limit) =>
        usage.HasData && limit >= 0 &&
        Math.Round(usage.Remain, 2, MidpointRounding.AwayFromZero) <= (double)limit.Value;

    public static IEnumerable<(GroupConfig Group, KeyConfig? Key, UsageTotal Usage)> Alerts(AppState state)
    {
        foreach (var group in state.Groups)
        {
            var groupUsage = SumUsage(state, group.Keys);
            if (IsLow(groupUsage, group.AlertLimit)) yield return (group, null, groupUsage);
            foreach (var key in group.Keys)
            {
                state.Latest.TryGetValue(key.Id, out var record);
                var usage = UsageOf(record);
                if (IsLow(usage, key.AlertLimit)) yield return (group, key, usage);
            }
        }
    }

    public static string LocalDayKey(DateTime d) =>
        d.Year.ToString("0000", Inv) + "-" + d.Month.ToString("00", Inv) + "-" + d.Day.ToString("00", Inv);

    public static string LocalDayKey(long ms) =>
        LocalDayKey(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime);

    public static string FmtMoney(double n)
    {
        if (double.IsNaN(n) || double.IsInfinity(n)) return "—";
        if (n >= 100) return n.ToString("F1", Inv);
        if (n >= 1) return n.ToString("F2", Inv);
        return n.ToString("F3", Inv);
    }

    public static string FmtTick(double v) =>
        (Math.Round(v * 100, MidpointRounding.AwayFromZero) / 100).ToString("0.##", Inv);

    public static string Hm(double h)
    {
        var hh = (int)Math.Floor(h);
        var mm = (int)Math.Round((h - hh) * 60, MidpointRounding.AwayFromZero);
        if (mm == 60)
        {
            hh += 1;
            mm = 0;
        }

        return hh.ToString("00", Inv) + ":" + mm.ToString("00", Inv);
    }

    public static string HmFromTs(long ms)
    {
        var d = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        return d.Hour.ToString("00", Inv) + ":" + d.Minute.ToString("00", Inv);
    }

    public static double NiceStep(double maxV)
    {
        var raw = (maxV > 0 ? maxV : 1) / 4.0;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw > 0 ? raw : 1)));
        var n = raw / p;
        var step = n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10;
        return step * p;
    }

    /// <summary>计算本次成功采样的今日累计消耗（同天重置不回落，标记 reset）</summary>
    public static (double Today, bool Reset) ComputeToday(LatestRecord? prev, double used, string day)
    {
        var hasPrev = prev != null && prev.Used is double && !string.IsNullOrEmpty(prev.Day);
        if (!hasPrev) return (Round6(used), false);

        var prevUsed = prev!.Used!.Value;
        var prevToday = prev.Today is double pt && !double.IsNaN(pt) ? pt : 0;

        if (used < prevUsed - 1e-9)
        {
            if (prev.Day == day)
            {
                // 同一天内重置：保留重置前今天已用的部分
                return (Round6(Math.Max(0, prevToday) + used), true);
            }

            // 跨天后回落：新的一天从本次读数起算
            return (Round6(used), false);
        }

        if (prev.Day == day) return (Round6(prevToday + (used - prevUsed)), false);
        return (Round6(Math.Max(0, used - prevUsed)), false);
    }

    public static LatestRecord RecordSample(AppState state, string keyId, FetchResult res, long now)
    {
        var day = LocalDayKey(now);
        state.Latest.TryGetValue(keyId, out var prev);

        if (!res.Ok)
        {
            if (res.Exhausted)
            {
                // 额度用尽：正常业务状态，记为 ok:true + exhausted:true，剩余归零，保留上次成功字段
                var r = new LatestRecord
                {
                    Ok = true,
                    Exhausted = true,
                    Used = prev?.Used,
                    Total = prev?.Total,
                    Remain = 0,
                    Pct = 0,
                    Today = prev?.Today,
                    Day = !string.IsNullOrEmpty(prev?.Day) ? prev!.Day : day,
                    At = now,
                    Err = null,
                };
                state.Latest[keyId] = r;
                return r;
            }

            var err = string.IsNullOrEmpty(res.Err) ? "采样失败" : res.Err;
            if (prev != null)
            {
                var r = new LatestRecord
                {
                    Ok = false,
                    Exhausted = false,
                    Used = prev.Used,
                    Total = prev.Total,
                    Remain = prev.Remain,
                    Pct = prev.Pct,
                    Today = prev.Today,
                    Day = prev.Day,
                    At = now,
                    Err = err,
                };
                state.Latest[keyId] = r;
                return r;
            }

            var empty = new LatestRecord
            {
                Ok = false,
                Exhausted = false,
                Used = null,
                Total = null,
                Remain = null,
                Pct = null,
                Today = null,
                Day = day,
                At = now,
                Err = err,
            };
            state.Latest[keyId] = empty;
            return empty;
        }

        var used = Round6(res.Used);
        var total = Round6(res.Total);
        var (today, reset) = ComputeToday(prev, used, day);
        var remain = Round6(Math.Max(0, total - used));
        var pct = total > 0
            ? Math.Max(0, Math.Min(100, (int)Math.Round(remain / total * 100, MidpointRounding.AwayFromZero)))
            : 0;

        var rec = new LatestRecord
        {
            Ok = true,
            Exhausted = false,
            Used = used,
            Total = total,
            Remain = remain,
            Pct = pct,
            Today = Round6(Math.Max(0, today)),
            Day = day,
            At = now,
            Err = null,
        };
        state.Latest[keyId] = rec;

        AppendHistoryPoint(state, keyId, day, new HistoryPoint
        {
            T = now,
            Today = rec.Today ?? 0,
            Reset = reset ? true : null,
        });
        return rec;
    }

    public static void AppendHistoryPoint(AppState state, string keyId, string day, HistoryPoint point)
    {
        if (!state.History.TryGetValue(keyId, out var byDay))
        {
            byDay = new Dictionary<string, List<HistoryPoint>>();
            state.History[keyId] = byDay;
        }

        if (!byDay.TryGetValue(day, out var arr))
        {
            arr = new List<HistoryPoint>();
            byDay[day] = arr;
        }

        var idx = arr.FindIndex(p => p.T == point.T);
        if (idx >= 0) arr[idx] = point;
        else arr.Add(point);
        arr.Sort((a, b) => a.T.CompareTo(b.T));
    }

    /// <summary>含今天（今天为工作日则包含今天）到月底的剩余工作日数；仅按周一至周五计</summary>
    public static int WorkdaysFromToday(DateTime date)
    {
        var y = date.Year;
        var m = date.Month;
        var lastDay = DateTime.DaysInMonth(y, m);
        var left = 0;
        for (var d = date.Day; d <= lastDay; d++)
        {
            var dow = new DateTime(y, m, d).DayOfWeek;
            if (dow != DayOfWeek.Saturday && dow != DayOfWeek.Sunday) left++;
        }

        return left;
    }

    /// <summary>
    /// 今日上限 =（当前剩余 + 今日已用）÷ 含今天剩余工作日数。
    /// 采样失败但保留上次成功读数（used / total）时仍按旧读数计算，不因失败把参考线弄没。
    /// </summary>
    public static (double Daily, int WorkdaysLeft)? ExpectedDaily(LatestRecord? rec, DateTime date)
    {
        if (rec == null || rec.Exhausted) return null;
        if (rec.Total is not double total || total <= 0) return null;
        var left = WorkdaysFromToday(date);
        if (left <= 0) return null;
        var remain = rec.Remain is double r ? Math.Max(0, r) : Math.Max(0, total - (rec.Used ?? 0));
        var today = rec.Today is double t ? Math.Max(0, t) : 0;
        return ((remain + today) / left, left);
    }

    /// <summary>当日曲线参考线可见性：仅当 ymax 已覆盖今日上限时返回，否则 null（不拉大 Y 轴）</summary>
    public static (double Daily, int WorkdaysLeft)? VisibleExpectedDaily(LatestRecord? rec, double ymax, DateTime date)
    {
        var exp = ExpectedDaily(rec, date);
        if (exp is not { } e || !(e.Daily > 0)) return null;
        if (double.IsNaN(ymax) || double.IsInfinity(ymax) || e.Daily > ymax) return null;
        return e;
    }

    public static ActionState ComputeActionState(AppState state)
    {
        GroupConfig? iconGroup = null;
        KeyConfig? iconKey = null;
        var iconKeyId = state.Settings.IconKeyId;
        if (!string.IsNullOrEmpty(iconKeyId))
        {
            foreach (var g in state.Groups)
            {
                foreach (var k in g.Keys)
                {
                    if (k.Id == iconKeyId)
                    {
                        iconKey = k;
                        iconGroup = g;
                        break;
                    }
                }

                if (iconKey != null) break;
            }
        }

        state.Latest.TryGetValue(iconKey?.Id ?? "", out var rec);
        var hasData = rec != null && rec.HasData;
        int? pct = hasData
            ? Math.Max(0, Math.Min(100, (int)Math.Round(rec!.Pct!.Value, MidpointRounding.AwayFromZero)))
            : null;
        var remain = hasData
            ? (rec!.Remain is double rm ? Math.Max(0, rm) : Math.Max(0, rec.Total!.Value - rec.Used!.Value))
            : 0;

        var iconFailed = rec != null && rec.Ok == false;
        var iconExhausted = rec != null && rec.Ok == true && rec.Exhausted;

        var kind = IconKind.Unconfigured;
        if (iconKey == null) kind = IconKind.Unconfigured;
        else if (iconFailed) kind = IconKind.Failed;
        else if (iconExhausted) kind = IconKind.Exhausted;
        else if (hasData) kind = IconKind.Ok;

        var iconText = "";
        if (kind == IconKind.Failed) iconText = "!";
        else if (kind == IconKind.Exhausted) iconText = "0";
        else if (kind == IconKind.Ok) iconText = pct!.Value.ToString(Inv);

        var arcPct = kind == IconKind.Ok ? pct!.Value : kind == IconKind.Failed && hasData ? pct!.Value : 0;

        var title = "Genius Battery";
        if (iconKey != null && iconGroup != null && (hasData || iconFailed || iconExhausted))
        {
            title = "Genius Battery · " + iconGroup.Name + "/" + iconKey.Name;
            if (iconExhausted)
            {
                title += " · 已用尽";
                if (rec!.Total is double t2 && t2 > 0)
                    title += "（剩余 ¥0 / ¥" + FmtMoney(t2) + "）";
            }
            else if (hasData)
            {
                title += " · 剩余 ¥" + FmtMoney(remain) + " / ¥" + FmtMoney(rec!.Total!.Value) +
                         "（" + pct!.Value.ToString(Inv) + "%）";
            }
        }

        if (iconFailed) title += " · ⚠ 采样失败";

        return new ActionState(kind, iconText, arcPct, pct, remain, title);
    }
}

/// <summary>采样编排：与扩展 background.js 同口径（采样完成后重读最新状态，只合并在存的密钥）</summary>
public static class SamplingEngine
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static async Task<AppState> SampleAllAsync()
    {
        var startedAt = NowMs();
        var config = Storage.Load();
        var results = new List<(string KeyId, FetchResult Res, long At)>();

        var jobs = new List<Task>();
        foreach (var g in config.Groups)
        {
            foreach (var k in g.Keys)
            {
                // 首次安装预置的空密钥（Secret 未填写）不参与采样，避免无谓的失败记录
                if (string.IsNullOrWhiteSpace(k.Secret)) continue;
                var keyId = k.Id;
                var baseUrl = g.BaseUrl;
                var secret = k.Secret;
                jobs.Add(Task.Run(async () =>
                {
                    var res = await PackyAdapter.FetchUsageAsync(Http, baseUrl, secret).ConfigureAwait(false);
                    lock (results) results.Add((keyId, res, NowMs()));
                }));
            }
        }

        await Task.WhenAll(jobs).ConfigureAwait(false);

        // 采样期间配置可能已变化：重读最新状态，只合并仍存在的密钥
        var fresh = Storage.Update(latest =>
        {
            var live = latest.Groups.SelectMany(group => group.Keys).Select(key => key.Id).ToHashSet();
            foreach (var result in results)
            {
                if (live.Contains(result.KeyId)) Algorithms.RecordSample(latest, result.KeyId, result.Res, result.At);
            }

            latest.LastSampleAt = startedAt;
            Storage.PruneHistory(latest, startedAt);
            Storage.PruneOrphans(latest);
        });
        return fresh;
    }
}