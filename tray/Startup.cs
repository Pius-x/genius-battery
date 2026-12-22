using System.Diagnostics;
using Microsoft.Win32;

namespace BloodBarTray;

/// <summary>开机自启（HKCU Run）</summary>
public static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BloodBarTray";

    /// <summary>读取 HKCU Run 中登记的命令行（未设置返回 null）</summary>
    public static string? GetCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsEnabled() => !string.IsNullOrEmpty(GetCommand());

    /// <summary>开启/关闭开机自启；返回是否成功，失败原因通过 error 返回（不抛异常）</summary>
    public static bool SetEnabled(bool on, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null)
            {
                error = "无法打开启动项注册表";
                return false;
            }
            if (on)
            {
                var exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(exe))
                {
                    error = "无法确定当前程序路径";
                    return false;
                }
                key.SetValue(ValueName, "\"" + exe + "\"");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
            return IsEnabled() == on;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>兼容旧调用：写入失败静默忽略</summary>
    public static void SetEnabled(bool on) => SetEnabled(on, out _);
}
