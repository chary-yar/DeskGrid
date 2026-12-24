using System;
using System.Collections.Generic;

namespace DeskGrid
{
    public class AppConfig
    {
        public List<FenceConfig> Fences { get; set; }
        public bool Locked { get; set; }
        public bool? FullscreenAutoHide { get; set; }
        // 0 = 深色（默认）, 1 = 浅色, 2 = 跟随系统
        public int ThemeMode { get; set; }
        // 分区不透明度百分比：45 ~ 100，默认 85
        public int OpacityPercent { get; set; }
        // 毛玻璃（Windows 亚克力模糊）；null 视为开启
        public bool? FrostedGlass { get; set; }
        // 拖动/缩放吸附对齐；null 视为开启
        public bool? SnapEnabled { get; set; }
        public List<LayoutPreset> Layouts { get; set; }
        // 毛玻璃强度：0 = 轻, 1 = 中（默认）, 2 = 强
        public int GlassLevel { get; set; }
        // 当前正在使用的布局方案名；手动拖动/缩放后清空
        public string ActiveLayout { get; set; }

        public AppConfig()
        {
            Fences = new List<FenceConfig>();
            Locked = false;
            FullscreenAutoHide = null;
            ThemeMode = 0;
            OpacityPercent = 85;
            FrostedGlass = null;
            SnapEnabled = null;
            Layouts = new List<LayoutPreset>();
            GlassLevel = 1;
            ActiveLayout = null;
        }
    }

    public class FenceConfig
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public int ColorIndex { get; set; }
        public bool Collapsed { get; set; }
        // 折叠方向（贴边方式）：0 = 默认（顶部对齐，向下展开）；1 = 贴底边（向上展开）；
        // 2 = 贴左边（竖向胶囊，向右展开）；3 = 贴右边（竖向胶囊，向左展开）
        public int CollapseEdge { get; set; }
        public bool Topmost { get; set; }
        // 图标大小（DIP，连续可调：26 ~ 68，默认 40）；旧版配置里的 0/1/2（中/小/大预设）读取时会自动换算
        public double IconSize { get; set; }
        // true = 紧凑列表（单行小图标）；false = 网格图标
        public bool Compact { get; set; }
        public List<ItemConfig> Items { get; set; }

        public const double DefaultIconSize = 40;
        public const double MinIconSize = 26;
        public const double MaxIconSize = 68;
        public const double IconSizeStep = 2;

        /// <summary>规范化图标大小：兼容旧版三档预设值（0 中 / 1 小 / 2 大），其余夹在 Min~Max 之间并取整。</summary>
        public static double NormalizeIconSize(double v)
        {
            if (double.IsNaN(v)) return DefaultIconSize;
            if (v >= -0.5 && v <= 2.5)
            {
                if (v >= 1.5) return 58;   // 旧版「大」
                if (v >= 0.5) return 30;   // 旧版「小」
                return DefaultIconSize;    // 旧版「中」
            }
            if (v < MinIconSize) return MinIconSize;
            if (v > MaxIconSize) return MaxIconSize;
            return Math.Round(v);
        }

        public FenceConfig()
        {
            Id = Guid.NewGuid().ToString("N");
            Title = "新分区";
            Width = 340;
            Height = 300;
            Left = 200;
            Top = 80;
            ColorIndex = 0;
            Collapsed = false;
            CollapseEdge = 0;
            Topmost = false;
            IconSize = DefaultIconSize;
            Compact = false;
            Items = new List<ItemConfig>();
        }
    }

    public class ItemConfig
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string LaunchPath { get; set; }
        public string OriginalPath { get; set; }

        public ItemConfig()
        {
            Id = Guid.NewGuid().ToString("N");
        }
    }

    // 一套“布局方案”：记录每个分区的摆放位置、尺寸和折叠状态（不复制图标内容）
    public class LayoutPreset
    {
        public string Name { get; set; }
        public List<FenceLayout> Fences { get; set; }

        public LayoutPreset()
        {
            Name = "";
            Fences = new List<FenceLayout>();
        }
    }

    public class FenceLayout
    {
        public string Id { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Collapsed { get; set; }
    }
}