using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BloodBarTray;

public static class Storage
{
    public static readonly int[] Intervals = { 5, 10, 20, 30, 60, 120 };
    public const int HistoryDays = 30;

    // 采样线程与 UI 线程都可能读写 state.json，统一进程内加锁，避免并发写坏文件
    private static readonly object Gate = new();

    // 预览模式可重定向数据目录，避免 --preview 写入真实 %APPDATA%\BloodBarTray\state.json
    private static string? _dataDirOverride;

    public static void SetDataDirOverride(string? dir) => _dataDirOverride = dir;

    public static string DataDir =>
        _dataDirOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BloodBarTray");

    public static string StatePath => Path.Combine(DataDir, "state.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ShortDoubleConverter() },
    };

    /// <summary>
    /// net48 的 System.Text.Json 用 G17 写 double（185.4 → 185.40000000000001）；
    /// 改用 .NET Framework 的 "R" 往返格式输出简洁数值，state.json 里保持 185.4 这样干净的写法。
    /// </summary>
    private sealed class ShortDoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                writer.WriteNumberValue(value);
                return;
            }

            writer.WriteRawValue(value.ToString("R", CultureInfo.InvariantCulture), skipInputValidation: false);
        }
    }

    public static AppState Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(StatePath)) return DefaultState();
                var json = File.ReadAllText(StatePath);
                var state = JsonSerializer.Deserialize<AppState>(json, JsonOpts) ?? DefaultState();
                return Normalize(state);
            }
            catch
            {
                // 文件损坏时保留现场，从空白状态开始
                try
                {
                    FileCompat.MoveReplace(StatePath, StatePath + ".bad");
                }
                catch
                {
                }

                return DefaultState();
            }
        }
    }

    /// <summary>
    /// 全新安装的默认状态：除密钥外全部预置好——默认分组（packy 适配器 + 默认 Base URL）
    /// 与一条名称为「主账号」的空密钥，用户只需在设置页粘贴 Secret 并保存。
    /// </summary>
    public static AppState DefaultState() => new()
    {
        Groups = new List<GroupConfig>
        {
            new()
            {
                Id = NewId(),
                Name = "默认分组",
                BaseUrl = "https://www.packyapi.net",
                Adapter = "packy",
                Keys = new List<KeyConfig>
                {
                    new() { Id = NewId(), Name = "主账号", Secret = "" },
                },
            },
        },
    };

    internal static AppState Update(Action<AppState> apply)
    {
        lock (Gate)
        {
            var state = Load();
            apply(state);
            Save(state);
            return state;
        }
    }

    public static void Save(AppState state)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(DataDir);
            var json = JsonSerializer.Serialize(state, JsonOpts);
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, json);
            FileCompat.MoveReplace(tmp, StatePath);
        }
    }

    public static AppState Clone(AppState state) =>
        JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(state, JsonOpts), JsonOpts) ?? new AppState();

    public static AppState Normalize(AppState state)
    {
        state.Settings ??= new Settings();
        state.Groups ??= new List<GroupConfig>();
        state.Latest ??= new Dictionary<string, LatestRecord>();
        state.History ??= new Dictionary<string, Dictionary<string, List<HistoryPoint>>>();
        if (!Intervals.Contains(state.Settings.IntervalMin)) state.Settings.IntervalMin = 10;
        state.Settings.Theme = Palette.NormalizeTheme(state.Settings.Theme);
        state.Settings.TrayIconStyle = TrayIconStyles.Normalize(state.Settings.TrayIconStyle);
        // 旧版「任务栏组件」总开关迁移：showWidget:false → 三项全关；迁移后不再写 showWidget
        if (state.Settings.ShowWidget == false)
        {
            state.Settings.WidgetPct = false;
            state.Settings.WidgetToday = false;
            state.Settings.WidgetCurve = false;
        }

        state.Settings.ShowWidget = null;
        foreach (var g in state.Groups)
        {
            g.Keys ??= new List<KeyConfig>();
            if (string.IsNullOrEmpty(g.Adapter)) g.Adapter = "packy";
        }

        return state;
    }

    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        return secret!.Length <= 12
            ? "********"
            : secret.Substring(0, 6) + "********" + secret.Substring(secret.Length - 4);
    }

    public static string NewId() => Guid.NewGuid().ToString();

    /// <summary>裁剪 history 中早于「今天 - (keepDays - 1)」的日期；删空的 key</summary>
    public static void PruneHistory(AppState state, long nowMs, int keepDays = HistoryDays)
    {
        var today = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).LocalDateTime.Date;
        var cutoffKey = Algorithms.LocalDayKey(today.AddDays(-(keepDays - 1)));
        foreach (var keyId in state.History.Keys.ToList())
        {
            var days = state.History[keyId];
            foreach (var day in days.Keys.ToList())
            {
                if (string.CompareOrdinal(day, cutoffKey) < 0) days.Remove(day);
            }

            if (days.Count == 0) state.History.Remove(keyId);
        }
    }

    /// <summary>清理已删除密钥对应的 latest / history</summary>
    public static void PruneOrphans(AppState state)
    {
        var live = new HashSet<string>();
        foreach (var g in state.Groups)
        foreach (var k in g.Keys)
            live.Add(k.Id);
        foreach (var id in state.Latest.Keys.ToList())
            if (!live.Contains(id))
                state.Latest.Remove(id);
        foreach (var id in state.History.Keys.ToList())
            if (!live.Contains(id))
                state.History.Remove(id);
    }
}