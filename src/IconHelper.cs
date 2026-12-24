using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;

namespace DeskGrid
{
    public static class IconHelper
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        private static readonly Dictionary<string, ImageSource> LetterCache = new Dictionary<string, ImageSource>();

        public static readonly string[] AccentColors = new string[]
        {
            "#3B82F6", "#10B981", "#F59E0B", "#8B5CF6", "#EC4899", "#06B6D4"
        };

        public static SolidColorBrush GetAccentBrush(int index)
        {
            if (index < 0 || index >= AccentColors.Length) index = 0;
            Color c = (Color)System.Windows.Media.ColorConverter.ConvertFromString(AccentColors[index]);
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static ImageSource GetItemIcon(string launchPath, string displayName, int colorIndex)
        {
            string key = (launchPath ?? "") + "|" + colorIndex;
            ImageSource cached;
            if (Cache.TryGetValue(key, out cached) && (File.Exists(launchPath) || System.IO.Directory.Exists(launchPath))) return cached;

            ImageSource icon = TryExtractShellIcon(launchPath);
            if (icon == null) icon = CreateLetterIcon(displayName, colorIndex);
            Cache[key] = icon;
            return icon;
        }

        /// <summary>
        /// 分批延迟加载：先用首字母占位图立即出界面，再在后台优先级逐个补齐真实图标，
        /// 避免大量快捷方式时启动/重建卡顿。命中缓存则直接同步返回。
        /// </summary>
        public static void LoadIconDeferred(System.Windows.Controls.Image img, string launchPath, string displayName,
            int colorIndex, System.Windows.Threading.Dispatcher dispatcher)
        {
            string key = (launchPath ?? "") + "|" + colorIndex;
            ImageSource cached;
            if (Cache.TryGetValue(key, out cached) && (File.Exists(launchPath) || System.IO.Directory.Exists(launchPath)))
            {
                img.Source = cached;
                return;
            }
            img.Source = CreateLetterIcon(displayName, colorIndex);
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(delegate
            {
                try { img.Source = GetItemIcon(launchPath, displayName, colorIndex); }
                catch { }
            }));
        }

        private static ImageSource TryExtractShellIcon(string path)
        {
            if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !System.IO.Directory.Exists(path))) return null;
            try
            {
                NativeMethods.SHFILEINFO shfi = new NativeMethods.SHFILEINFO();
                IntPtr res = NativeMethods.SHGetFileInfo(path, 0, ref shfi,
                    (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFO)),
                    NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using (Icon tmp = Icon.FromHandle(shfi.hIcon))
                        using (Icon clone = (Icon)tmp.Clone())
                        using (Bitmap bmp = clone.ToBitmap())
                        using (MemoryStream ms = new MemoryStream())
                        {
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            ms.Position = 0;
                            BitmapImage bi = new BitmapImage();
                            bi.BeginInit();
                            bi.CacheOption = BitmapCacheOption.OnLoad;
                            bi.StreamSource = ms;
                            bi.EndInit();
                            bi.Freeze();
                            return bi;
                        }
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(shfi.hIcon);
                    }
                }
            }
            catch { }
            return null;
        }

        private static ImageSource CreateLetterIcon(string displayName, int colorIndex)
        {
            string text = string.IsNullOrEmpty(displayName) ? "?" : displayName.Substring(0, 1).ToUpperInvariant();
            string lkey = text + "|" + colorIndex;
            ImageSource cached;
            if (LetterCache.TryGetValue(lkey, out cached)) return cached;
            SolidColorBrush bg = GetAccentBrush(colorIndex);
            DrawingVisual dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, 64, 64), 15, 15);
                Typeface tf = new Typeface("Microsoft YaHei");
                FormattedText ft = new FormattedText(text, CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, tf, 30, Brushes.White, 1.0);
                dc.DrawText(ft, new Point((64 - ft.Width) / 2.0, (64 - ft.Height) / 2.0));
            }
            RenderTargetBitmap rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            LetterCache[lkey] = rtb;
            return rtb;
        }

        public static Icon CreateAppDrawingIcon()
        {
            Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush bg = new SolidBrush(System.Drawing.Color.FromArgb(255, 27, 34, 48)))
                    g.FillRectangle(bg, 0, 0, 32, 32);
                System.Drawing.Color[] colors = new System.Drawing.Color[]
                {
                    System.Drawing.Color.FromArgb(255, 59, 130, 246),
                    System.Drawing.Color.FromArgb(255, 16, 185, 129),
                    System.Drawing.Color.FromArgb(255, 245, 158, 11),
                    System.Drawing.Color.FromArgb(255, 139, 92, 246)
                };
                int[] xs = new int[] { 4, 18, 4, 18 };
                int[] ys = new int[] { 4, 4, 18, 18 };
                for (int i = 0; i < 4; i++)
                {
                    using (SolidBrush b = new SolidBrush(colors[i]))
                        g.FillRectangle(b, xs[i], ys[i], 10, 10);
                }
            }
            IntPtr hIcon = bmp.GetHicon();
            Icon cloned = (Icon)Icon.FromHandle(hIcon).Clone();
            NativeMethods.DestroyIcon(hIcon);
            bmp.Dispose();
            return cloned;
        }
    }
}
