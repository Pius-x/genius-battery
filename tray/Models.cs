using System.Text.Json.Serialization;

namespace BloodBarTray;

public static class TrayIconStyles
{
    public const string App = "app";
    public const string Ring = "ring";

    public static string Normalize(string? style) => style == Ring ? Ring : App;
}

public sealed class Settings
{
    public int IntervalMin { get; set; } = 10;
    public string? IconKeyId { get; set; }

    /// <summary>主题：dark（默认）/ light / system（跟随系统）</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>旧版任务栏组件总开关（只用于迁移旧 state.json：false → 三项全关；新版本不再写出）</summary>
    public bool? ShowWidget { get; set; }

    /// <summary>任务栏组件内容：剩余百分比（默认开启）</summary>
    public bool WidgetPct { get; set; } = true;

    /// <summary>任务栏组件内容：今日消耗（默认开启）</summary>
    public bool WidgetToday { get; set; } = true;

    /// <summary>任务栏组件内容：曲线展示（默认开启）</summary>
    public bool WidgetCurve { get; set; } = true;

    /// <summary>三项全关即隐藏任务栏组件（只保留托盘图标）</summary>
    [JsonIgnore]
    public bool WidgetVisible => WidgetPct || WidgetToday || WidgetCurve;

    /// <summary>托盘图标样式：app（应用图标，默认）/ ring（环形剩余百分比）</summary>
    public string TrayIconStyle { get; set; } = TrayIconStyles.App;
}

public sealed class KeyConfig
{
    public string Id { get; set; } = "";
    public decimal? AlertLimit { get; set; }
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
}

public sealed class GroupConfig
{
    public string Id { get; set; } = "";
    public decimal? AlertLimit { get; set; }
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string Adapter { get; set; } = "packy";
    public List<KeyConfig> Keys { get; set; } = new();
}

public sealed class LatestRecord
{
    public bool Ok { get; set; }
    public bool Exhausted { get; set; }
    public double? Used { get; set; }
    public double? Total { get; set; }
    public double? Remain { get; set; }
    public double? Pct { get; set; }
    public double? Today { get; set; }
    public string Day { get; set; } = "";
    public long At { get; set; }
    public string? Err { get; set; }

    /// <summary>
    /// 是否有可展示的成功读数（含采样失败但保留了上次成功读数的记录）。
    /// 采样失败只把 Ok 置 false 并写入 Err / At，Used / Total / Remain / Pct / Today 仍是上次成功值，面板照常展示。
    /// </summary>
    [JsonIgnore]
    public bool HasData => Used is double && Total is double t && t > 0 && Pct is double;
}

public sealed class HistoryPoint
{
    public long T { get; set; }
    public double Today { get; set; }
    public bool? Reset { get; set; }
}

public sealed class AppState
{
    public Settings Settings { get; set; } = new();
    public List<GroupConfig> Groups { get; set; } = new();
    public Dictionary<string, LatestRecord> Latest { get; set; } = new();
    public Dictionary<string, Dictionary<string, List<HistoryPoint>>> History { get; set; } = new();
    public long LastSampleAt { get; set; }
}