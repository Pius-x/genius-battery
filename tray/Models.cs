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
    /// <summary>主题：system（跟随系统，默认）/ light / dark</summary>
    public string Theme { get; set; } = "system";
    /// <summary>任务栏监控组件开关（默认开启）</summary>
    public bool ShowWidget { get; set; } = true;
    /// <summary>托盘图标样式：app（应用图标，默认）/ ring（环形剩余百分比）</summary>
    public string TrayIconStyle { get; set; } = TrayIconStyles.App;
}

public sealed class KeyConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
}

public sealed class GroupConfig
{
    public string Id { get; set; } = "";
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
