using System.Diagnostics;
using System.Globalization;

namespace BloodBarTray;

/// <summary>一次可用更新：Release tag、版本号（X.Y.Z）、托盘安装包下载地址与 Release 页面。</summary>
public sealed record UpdateInfo(string Tag, string Version, string DownloadUrl, string PageUrl);

/// <summary>
/// 自动检查更新：请求 github.com 的 releases/latest 重定向拿到最新 tag（不调用 GitHub API，不受匿名 60 次/小时限流影响），
/// 与当前程序集版本比较；有新版本时提供安装包下载与启动安装。
/// 本地开发构建（版本 0.0.0）不参与检查；正式构建由 CI 通过 -p:Version=&lt;tag&gt; 注入版本号。
/// </summary>
public static class UpdateChecker
{
    public const string RepoUrl = "https://github.com/Pius-x/genius-battery";
    public const string LatestPageUrl = RepoUrl + "/releases/latest";
    public const int CheckIntervalMinutes = 60;

    // 检查：关掉自动重定向，只读 302 的 Location 头（/releases/tag/vX.Y.Z），不下载整个 Release 页面
    private static readonly HttpClient Http = CreateHttp(followRedirects: false);

    // 下载：安装包地址会 302 到 release-assets.githubusercontent.com，需要跟随重定向
    private static readonly HttpClient DownloadHttp = CreateHttp(followRedirects: true);

    private static HttpClient CreateHttp(bool followRedirects)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = followRedirects };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GeniusBattery");
        return http;
    }

    /// <summary>当前程序集版本（三段）；0.0.0 表示本地开发构建（见 csproj 的 Version 条件默认值）</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateChecker).Assembly.GetName().Version;
            if (v == null) return new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static bool IsDevBuild => CurrentVersion == new Version(0, 0, 0);

    /// <summary>界面展示用版本号：正式构建 "v0.4.3"，本地开发构建 "dev"</summary>
    public static string DisplayVersion
    {
        get
        {
            var v = CurrentVersion;
            return v == new Version(0, 0, 0) ? "dev" : "v" + v.Major + "." + v.Minor + "." + v.Build;
        }
    }

    /// <summary>解析 "v0.4.2" / "0.4.2" 为三段版本号；格式不合法（含预发布后缀等）返回 null</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text!.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        var parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 3) return null;
        var nums = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) return null;
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i])) return null;
        }

        return new Version(nums[0], nums[1], nums[2]);
    }

    /// <summary>
    /// 解析 releases/latest 的 302 Location（如 https://github.com/.../releases/tag/v0.5.0）：
    /// 取出 tag，严格大于 current 才返回更新信息；下载地址按发布约定拼出
    /// （genius-battery-tray-&lt;tag&gt;-setup.exe，与 build-release.yml 的产物名一致）。
    /// </summary>
    public static UpdateInfo? ParseLatestLocation(string? location, Version current)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        var s = location!.Trim();
        var cut = s.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) s = s.Substring(0, cut);
        s = s.TrimEnd('/');
        var slash = s.LastIndexOf('/');
        if (slash < 0 || slash == s.Length - 1) return null;
        var tag = s.Substring(slash + 1);
        var version = ParseVersion(tag);
        if (version == null || version.CompareTo(current) <= 0) return null;
        // 只认规范的 vX.Y.Z tag（避免把非版本 tag 当成更新）
        if (tag.Length < 2 || (tag[0] != 'v' && tag[0] != 'V')) return null;
        var download = RepoUrl + "/releases/download/" + tag + "/genius-battery-tray-" + tag + "-setup.exe";
        var page = RepoUrl + "/releases/tag/" + tag;
        return new UpdateInfo(tag, version.ToString(), download, page);
    }

    public static async Task<UpdateInfo?> CheckAsync(HttpClient? http = null, Version? current = null,
        CancellationToken ct = default)
    {
        var result = await CheckResultAsync(http, current, ct).ConfigureAwait(false);
        return result.Info;
    }

    internal static async Task<(UpdateInfo? Info, string Message)> CheckResultAsync(
        HttpClient? http = null, Version? current = null, CancellationToken ct = default)
    {
        var cur = current ?? CurrentVersion;
        if (cur == new Version(0, 0, 0)) return (null, "开发版本不检查更新");
        try
        {
            using var response = await (http ?? Http)
                .GetAsync(LatestPageUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            var location = response.Headers.Location?.ToString();
            if (code < 300 || code >= 400 || string.IsNullOrEmpty(location))
                return (null, "无法获取版本信息，请稍后重试");
            var latest = ParseLatestLocation(location, new Version(0, 0, 0));
            if (latest == null) return (null, "无法识别最新版本");
            if (ParseVersion(latest.Version)!.CompareTo(cur) <= 0) return (null, "已是最新版本");
            return (latest, "发现新版本 " + latest.Tag);
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException)
        {
            return (null, "检查更新失败，请检查网络");
        }
    }

    /// <summary>下载安装包到 %TEMP%\BloodBarTray-update\&lt;文件名&gt;，完成后返回本地路径；onProgress 回调 0..1</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, Action<double>? onProgress = null,
        CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "BloodBarTray-update");
        Directory.CreateDirectory(dir);
        var fileName = Path.GetFileName(new Uri(info.DownloadUrl).AbsolutePath);
        if (string.IsNullOrEmpty(fileName)) fileName = "genius-battery-tray-" + info.Tag + "-setup.exe";
        var path = Path.Combine(dir, fileName);
        var tmp = path + ".part";

        using (var resp = await DownloadHttp.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                   .ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? -1;
            using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var dst = File.Create(tmp);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                done += read;
                if (total > 0) onProgress?.Invoke(Math.Min(1.0, (double)done / total));
            }
        }

        FileCompat.MoveReplace(tmp, path);
        onProgress?.Invoke(1.0);
        return path;
    }

    /// <summary>
    /// 退出后拉起安装包：延迟约 1 秒再启动，给当前进程留出退出时间，
    /// 避免安装器启动检测到程序仍在运行而要求用户手动关闭。
    /// 用 ping 而不是 timeout 延时：无控制台的隐藏 cmd 里 timeout 会立即失败（输入被重定向）。
    /// </summary>
    public static void LaunchInstaller(string installerPath)
    {
        var args = "/c ping -n 2 127.0.0.1 >nul & start \"\" \"" + installerPath + "\"";
        Process.Start(new ProcessStartInfo("cmd.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}