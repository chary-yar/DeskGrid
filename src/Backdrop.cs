using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskGrid
{
    /// <summary>
    /// 分区窗口的背景与圆角策略。
    /// Windows 11 22H2+（内部版本 22621 及以上）：使用 DWM 原生系统亚克力 + 原生圆角（窗口为普通硬件合成窗口，不再是分层透明窗口），
    /// 亚克力会沿着原生圆角轮廓被裁切，四角不会露出直角底色，同时拖动由 DWM 硬件合成，不卡顿。
    /// 更早的系统：回退到“分层透明窗口 + SetWindowCompositionAttribute 亚克力”的旧方案。
    /// </summary>
    public static class Backdrop
    {
        /// <summary>是否支持 DWM 系统背景（DWMWA_SYSTEMBACKDROP_TYPE，Win11 22621+）。</summary>
        public static readonly bool UseNative = NativeMethods.RealWindowsBuild() >= 22621;

        public const double NativeRadius = 8;    // DWM 原生圆角半径（DIP），面板圆角需与之一致
        public const double LegacyRadius = 14;   // 旧方案（分层窗口）的面板圆角

        public static double CornerRadius
        {
            get { return UseNative ? NativeRadius : LegacyRadius; }
        }

        /// <summary>窗口构造时调用：原生路径不使用分层窗口（AllowsTransparency=false）。</summary>
        public static void ConfigureWindow(Window w)
        {
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = !UseNative;
            w.Background = Brushes.Transparent;
        }

        /// <summary>窗口句柄创建后调用（OnSourceInitialized）：让 WPF 渲染表面透明、扩展玻璃帧并启用原生圆角。</summary>
        public static void Attach(Window w)
        {
            if (!UseNative) return;
            IntPtr hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                {
                    // 关键：WPF 默认会用不透明底色填满窗口，置为透明后 DWM 的系统背景才能透出来
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;
                }
                NativeMethods.MARGINS m = new NativeMethods.MARGINS();
                m.Left = -1; m.Right = -1; m.Top = -1; m.Bottom = -1;
                NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref m);

                int round = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                // 去掉 DWM 自带的 1px 外框线，轮廓由面板自己的描边控制
                int noBorder = NativeMethods.DWMWA_COLOR_NONE;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
            }
            catch { }
        }

        /// <summary>应用主题 / 毛玻璃开关（可反复调用）。level 0/1/2 主要影响面板底色（见 FenceWindow.GetPanelColor）。</summary>
        public static void Apply(Window w, bool frosted, bool light, int level)
        {
            IntPtr hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;

            if (UseNative)
            {
                try
                {
                    int dark = light ? 0 : 1;
                    NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                    int backdrop = frosted ? NativeMethods.DWMSBT_TRANSIENTWINDOW : NativeMethods.DWMSBT_NONE;
                    NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                }
                catch { }
                return;
            }

            if (!frosted)
            {
                NativeMethods.SetAcrylicBackdrop(hwnd, false, 0);
                return;
            }
            // 旧方案：AABBGGRR，给亚克力模糊层加一层很淡的底色，主体颜色仍由 WPF 面板底色控制
            byte tintAlpha = light
                ? (level == 0 ? (byte)0x24 : (level == 2 ? (byte)0x38 : (byte)0x30))
                : (level == 0 ? (byte)0x20 : (level == 2 ? (byte)0x30 : (byte)0x28));
            Color tint = light ? Color.FromRgb(244, 247, 255) : Color.FromRgb(18, 24, 36);
            uint gradient = ((uint)tintAlpha << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R;
            NativeMethods.SetAcrylicBackdrop(hwnd, true, gradient);
        }
    }
}