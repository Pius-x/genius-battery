#if NETFRAMEWORK
// .NET Framework 4.8 没有 .NET Core 的少量新 API / 编译器所需类型：这里集中提供最小 polyfill，
// 不改变任何行为，让同一份 C#（选择 latest 语言版本）可以在 net48 与 net10 上编译。

using System.Drawing;
using System.Runtime.InteropServices;

namespace System.Runtime.CompilerServices
{
    /// <summary>record / init 访问器在 net48 上编译所需的编译器标记类型（无运行时逻辑）。</summary>
    internal static class IsExternalInit
    {
    }
}

namespace System
{
    /// <summary>
    /// C# 8 索引（<c>^1</c>）在 net48 上编译所需的 Index 类型（仅实现数组 / 列表索引会用到的 GetOffset）。
    /// </summary>
    public readonly struct Index
    {
        public Index(int value, bool fromEnd = false)
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
            IsFromEnd = fromEnd;
        }

        public int Value { get; }
        public bool IsFromEnd { get; }

        public static Index Start => new(0);
        public static Index End => new(0, true);

        public static implicit operator Index(int value) => new(value);

        public int GetOffset(int length) => IsFromEnd ? length - Value : Value;

        public override string ToString() => IsFromEnd ? "^" + Value : Value.ToString();
    }
}

namespace BloodBarTray
{
    /// <summary>Math.Clamp 在 .NET Framework 4.8 上不存在：提供同语义重载（int / long / float / double）。</summary>
    internal static class MathCompat
    {
        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        public static long Clamp(long value, long min, long max) => value < min ? min : value > max ? max : value;

        public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;

        public static double Clamp(double value, double min, double max) => value < min ? min : value > max ? max : value;
    }

    /// <summary>MathF 在 .NET Framework 4.8 上不存在：图标绘制只用 PI / Sin / Cos，提供同语义 polyfill。</summary>
    internal static class MathF
    {
        public const float PI = (float)Math.PI;

        public static float Cos(float x) => (float)Math.Cos(x);

        public static float Sin(float x) => (float)Math.Sin(x);
    }

    /// <summary>File.Move 的覆盖重载在 net48 上不存在：目标存在时用 File.Replace 原子替换，否则直接移动。</summary>
    internal static class FileCompat
    {
        public static void MoveReplace(string source, string destination)
        {
            if (File.Exists(destination))
                File.Replace(source, destination, null);
            else
                File.Move(source, destination);
        }
    }

    /// <summary>
    /// 无内边距文本宽度：net48 的 TextRenderer.MeasureText 会忽略 TextFormatFlags.NoPadding（多算 ~7~13px），
    /// 这里按 net10 的内部实现（FontCache.FromFont 建 HFONT → DrawTextEx(DT_CALCRECT) 零边距）复刻一份，
    /// 让 tab 宽度、日期导航等布局在两种运行时下逐像素一致（含 net10 字号取整的浮点细节）。
    /// </summary>
    internal static class TextCompat
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DRAWTEXTPARAMS
        {
            public uint CbSize;
            public int ITabLength;
            public int ILeftMargin;
            public int IRightMargin;
            public uint UiLengthDrawn;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct LOGFONT
        {
            public int LfHeight;
            public int LfWidth;
            public int LfEscapement;
            public int LfOrientation;
            public int LfWeight;
            public byte LfItalic;
            public byte LfUnderline;
            public byte LfStrikeOut;
            public byte LfCharSet;
            public byte LfOutPrecision;
            public byte LfClipPrecision;
            public byte LfQuality;
            public byte LfPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string LfFaceName;
        }

        private const uint DT_CALCRECT = 0x0400;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DrawTextExW")]
        private static extern int DrawTextEx(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint dwDTFormat, ref DRAWTEXTPARAMS lpDTParams);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFontIndirect(ref LOGFONT lf);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        public static int MeasureWidthNoPadding(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int dpi = (int)GetDpiForSystem();
            if (dpi <= 0) dpi = 96;
            // 与 net10 的 FontCache.FromFont 完全一致：int * float 的浮点结果再向上取整（如 14px@120dpi → 15）
            var pixelsY = (int)Math.Ceiling(dpi * font.SizeInPoints / 72);
            var face = font.FontFamily.Name;
            if (face.Length > 1 && face[0] == '@') face = face.Substring(1);
            var style = font.Style;
            var lf = new LOGFONT
            {
                LfHeight = -pixelsY,
                LfWeight = (style & FontStyle.Bold) == FontStyle.Bold ? 700 : 400,
                LfItalic = (byte)((style & FontStyle.Italic) == FontStyle.Italic ? 1 : 0),
                LfUnderline = (byte)((style & FontStyle.Underline) == FontStyle.Underline ? 1 : 0),
                LfStrikeOut = (byte)((style & FontStyle.Strikeout) == FontStyle.Strikeout ? 1 : 0),
                LfCharSet = (byte)font.GdiCharSet,
                LfOutPrecision = 3, // OUT_TT_PRECIS，与 net10 FontCache 相同
                LfQuality = 0,      // DEFAULT_QUALITY
                LfFaceName = face,
            };
            var hfont = CreateFontIndirect(ref lf);
            using var screen = Graphics.FromHwnd(IntPtr.Zero);
            var hdc = screen.GetHdc();
            try
            {
                var old = SelectObject(hdc, hfont);
                try
                {
                    var rect = new RECT { Right = 1000, Bottom = 100 };
                    var dtParams = new DRAWTEXTPARAMS { CbSize = (uint)Marshal.SizeOf<DRAWTEXTPARAMS>() };
                    DrawTextEx(hdc, text, text.Length, ref rect, DT_CALCRECT, ref dtParams);
                    return rect.Right - rect.Left;
                }
                finally
                {
                    SelectObject(hdc, old);
                }
            }
            finally
            {
                screen.ReleaseHdc(hdc);
                DeleteObject(hfont);
            }
        }
    }
}
#endif
