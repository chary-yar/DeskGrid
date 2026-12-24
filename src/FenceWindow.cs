using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Polygon = System.Windows.Shapes.Polygon;

namespace DeskGrid
{
    public class FenceWindow : Window
    {
        private const string MoveFormat = "DeskGrid.InternalMoveItem";
        // 折叠后胶囊的粗细（横向胶囊的高度 / 竖向胶囊的宽度）
        internal const double CapsuleSize = 44;
        // 判断是否贴住工作区边缘的容差（与吸附阈值一致）
        private const double DockTolerance = SnapHelper.DefaultThreshold;

        private readonly AppController _controller;
        public FenceConfig Config { get { return _config; } }
        private readonly FenceConfig _config;

        private Grid _layoutGrid;
        private Border _rootBorder;
        private Border _headerBorder;
        private Border _accentBar;
        private TextBlock _titleText;
        private Border _lockBadge;
        private TextBlock _lockText;
        private TextBlock _countText;
        private Border _countBadge;
        private System.Windows.Shapes.Path _collapseGlyph;
        private readonly List<System.Windows.Shapes.Path> _headerGlyphs = new List<System.Windows.Shapes.Path>();
        private Border _innerHighlight;
        private System.Windows.Shapes.Rectangle _fadeTop;
        private System.Windows.Shapes.Rectangle _fadeBottom;
        private SmoothScroller _smooth;
        private bool _collapseAnimating;
        private bool _fadeHiding;
        private Rect _preDragRect;
        private Rect _preResizeRect;
        private int _preDragEdge;
        private bool _preDragCollapsed;
        private DateTime _ignoreMouseClickUntil = DateTime.MinValue;
        private Grid _normalRoot;
        private Grid _vertCapsuleRoot;
        private TextBlock _vertTitleText;
        private Border _vertAccentPill;
        private Border _vertCountBadge;
        private TextBlock _vertCountText;
        private Button _vertExpandBtn;
        private System.Windows.Shapes.Path _vertExpandGlyph;
        private System.Windows.Threading.DispatcherTimer _autoScrollTimer;
        private System.Windows.Point _lastDragViewerPoint;
        private readonly Dictionary<string, TextBlock> _cardText = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _cardWarn = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, Image> _cardImage = new Dictionary<string, Image>();
        private readonly List<Button> _headerButtons = new List<Button>();
        private Grid _bodyGrid;
        private ScrollViewer _scrollViewer;
        private WrapPanel _itemsPanel;
        private StackPanel _compactPanel;
        private TextBlock _emptyHint;
        private Border _dropOverlay;
        private TextBlock _dropText;
        private Polygon _grip;
        private Border _gripArea;
        private ContextMenu _headerMenu;
        private MenuItem _miLock;
        private MenuItem _miTopmost;
        private MenuItem _miAutoHideFullscreen;
        private Slider _iconSizeSlider;
        private TextBlock _iconSizeValueText;
        private bool _syncingIconSlider;
        private double _iconWheelAccum;
        private MenuItem _miGrid;
        private MenuItem _miCompact;
        private MenuItem _miThemeDark;
        private MenuItem _miThemeLight;
        private MenuItem _miThemeSystem;
        private MenuItem _miBlur;
        private MenuItem _miGlassLight;
        private MenuItem _miGlassMedium;
        private MenuItem _miGlassStrong;
        private MenuItem _miSnap;
        private MenuItem _miLayoutSwitch;
        private MenuItem _miLayoutUpdate;
        private MenuItem _miLayoutDelete;
        private readonly List<KeyValuePair<int, MenuItem>> _miOpacityItems = new List<KeyValuePair<int, MenuItem>>();

        private readonly Dictionary<string, Border> _cardById = new Dictionary<string, Border>();
        private Border _selectedCard;
        private Point? _dragStart;
        private string _dragItemId;
        private bool _suppressSave = false;

        private bool _resizing = false;
        private System.Windows.Point _resizeStartMouse;
        private double _resizeStartW, _resizeStartH;

        private HwndSource _hwndSource;
        private bool _closing = false;

        private InsertionAdorner _insertAdorner;
        private Border _insertAdornerCard;

        public FenceWindow(FenceConfig config, AppController controller)
        {
            _config = config;
            _controller = controller;

            Backdrop.ConfigureWindow(this);
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = config.Topmost;
            bool startVertical = config.Collapsed && IsVerticalEdge(config.CollapseEdge);
            MinWidth = startVertical ? CapsuleSize : 230;
            MinHeight = CapsuleSize;
            if (startVertical)
            {
                // 贴在屏幕左/右侧折叠时，胶囊是竖着的细条（44 宽、保持展开时的高度）
                Width = CapsuleSize;
                Height = Math.Max(160, config.Height);
            }
            else
            {
                Width = Math.Max(230, config.Width);
                Height = config.Collapsed ? CapsuleSize : Math.Max(160, config.Height);
            }
            Left = config.Left;
            Top = config.Top;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 12;
            AllowDrop = true;

            BuildUi();
            RefreshTheme();
            SyncCollapsedState();
            RebuildItems();

            DragEnter += OnDragEnter;
            DragOver += OnDragOver;
            DragLeave += OnDragLeave;
            Drop += OnDrop;
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewMouseWheel += OnPreviewMouseWheel;
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Ctrl + 滚轮：连续调节图标大小（26 ~ 68 DIP，每格 2）
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            _iconWheelAccum += e.Delta;
            double steps = Math.Truncate(_iconWheelAccum / 120.0);
            if (steps == 0) return;
            _iconWheelAccum -= steps * 120.0;
            double cur = FenceConfig.NormalizeIconSize(_config.IconSize);
            double next = FenceConfig.NormalizeIconSize(cur + steps * FenceConfig.IconSizeStep);
            if (Math.Abs(next - cur) < 0.01)
            {
                _controller.ShowToast("「" + _config.Title + "」图标大小已达" +
                    (steps > 0 ? "最大 " : "最小 ") + ((int)(steps > 0 ? FenceConfig.MaxIconSize : FenceConfig.MinIconSize)));
                return;
            }
            SetIconSize(next);
            UpdateIconSizeLabel();
            _controller.ShowToast("「" + _config.Title + "」图标大小：" + ((int)next));
        }

        // ---- 图标大小（连续可调） ----
        private static double GridCardWidth(double icon)
        {
            // 由旧版三档 (30→78, 40→92, 58→112) 线性插值，保证缩放过程连续平滑
            if (icon <= 40) return Math.Round(78 + (icon - 30) * 1.4, 1);
            return Math.Round(92 + (icon - 40) * (20.0 / 18.0), 1);
        }

        private static double GridFontSize(double icon)
        {
            if (icon <= 40) return Math.Round(11 + (icon - 30) * 0.1, 2);
            return Math.Round(12 + (icon - 40) * (0.5 / 18.0), 2);
        }

        private static double GridTextMaxHeight(double icon)
        {
            return Math.Round(GridFontSize(icon) * 2.8);
        }

        private static double CompactIconSize(double icon)
        {
            double v = Math.Round(icon * 0.55);
            if (v < 16) v = 16;
            if (v > 36) v = 36;
            return v;
        }

        private static double CompactFontSize(double compactIcon)
        {
            double v = Math.Round(12.0 + (compactIcon - 16) * 0.08, 1);
            if (v < 12) v = 12;
            if (v > 13.5) v = 13.5;
            return v;
        }

        private void UpdateIconSizeLabel()
        {
            double cur = FenceConfig.NormalizeIconSize(_config.IconSize);
            if (_iconSizeValueText != null) _iconSizeValueText.Text = ((int)Math.Round(cur)).ToString();
            if (_iconSizeSlider != null && Math.Abs(_iconSizeSlider.Value - cur) > 0.01)
            {
                _syncingIconSlider = true;
                _iconSizeSlider.Value = cur;
                _syncingIconSlider = false;
            }
        }

        private void StepIconSize(double delta)
        {
            double cur = FenceConfig.NormalizeIconSize(_config.IconSize);
            double next = FenceConfig.NormalizeIconSize(cur + delta);
            if (Math.Abs(next - cur) < 0.01)
            {
                _controller.ShowToast("「" + _config.Title + "」图标大小已达" +
                    (delta > 0 ? "最大 " : "最小 ") + ((int)(delta > 0 ? FenceConfig.MaxIconSize : FenceConfig.MinIconSize)));
                return;
            }
            SetIconSize(next);
            UpdateIconSizeLabel();
            _controller.ShowToast("「" + _config.Title + "」图标大小：" + ((int)next));
        }

        private void ApplySlimScrollBarStyle()
        {
            Color ink = InkColor(85);
            Color scrollThumb = Color.FromArgb(85, ink.R, ink.G, ink.B);
            string thumbHex = string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", scrollThumb.A, scrollThumb.R, scrollThumb.G, scrollThumb.B);
            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>" +
                "<Setter Property='Width' Value='8'/>" +
                "<Setter Property='MinWidth' Value='8'/>" +
                "<Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Opacity' Value='0.35'/>" +
                "<Setter Property='Template'><Setter.Value>" +
                "<ControlTemplate TargetType='{x:Type ScrollBar}'>" +
                "<Grid Background='Transparent'>" +
                "<Track x:Name='PART_Track' IsDirectionReversed='True'>" +
                "<Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>" +
                "<Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>" +
                "<Track.Thumb><Thumb MinHeight='24'><Thumb.Template>" +
                "<ControlTemplate TargetType='{x:Type Thumb}'><Border CornerRadius='3' Background='" + thumbHex + "' Margin='1,0'/></ControlTemplate>" +
                "</Thumb.Template></Thumb></Track.Thumb>" +
                "</Track></Grid></ControlTemplate>" +
                "</Setter.Value></Setter>" +
                "<Style.Triggers>" +
                "<DataTrigger Binding='{Binding IsMouseOver, RelativeSource={RelativeSource AncestorType=ScrollViewer}}' Value='True'>" +
                "<Setter Property='Opacity' Value='1'/>" +
                "</DataTrigger>" +
                "</Style.Triggers>" +
                "</Style>";
            try
            {
                Style style = (Style)XamlReader.Parse(xaml);
                Resources[typeof(ScrollBar)] = style;
                _scrollViewer.Resources[typeof(ScrollBar)] = style;
            }
            catch (Exception ex)
            {
                AppController.WriteErrorLog(ex);
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
            exStyle &= ~NativeMethods.WS_EX_APPWINDOW;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null) _hwndSource.AddHook(WndProcHook);
            Backdrop.Attach(this);
            ApplyBackdropEffect();
        }

        private void ApplyBackdropEffect()
        {
            try
            {
                Backdrop.Apply(this, _controller.IsFrostedGlassEnabled, _controller.IsLightTheme, _controller.GlassLevel);
            }
            catch { }
        }

        protected override void OnClosed(EventArgs e)
        {
            _closing = true;
            if (_hwndSource != null)
            {
                try { _hwndSource.RemoveHook(WndProcHook); } catch { }
                _hwndSource = null;
            }
            base.OnClosed(e);
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_closing) return IntPtr.Zero;

            if (msg == NativeMethods.WM_SYSCOMMAND)
            {
                int cmd = wParam.ToInt32() & 0xFFF0;
                if (cmd == NativeMethods.SC_MINIMIZE)
                {
                    // 禁止被 Win+D / 最小化命令收起，保持“桌面分区”的常驻感
                    handled = true;
                    return IntPtr.Zero;
                }
            }
            else if (msg == NativeMethods.WM_WINDOWPOSCHANGING)
            {
                NativeMethods.WINDOWPOS wp = (NativeMethods.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(NativeMethods.WINDOWPOS));
                IntPtr want;
                if (_config.Topmost || _controller.IsDesktopMode) want = NativeMethods.HWND_TOPMOST;
                else if (_controller.AllowFenceAboveApps) want = NativeMethods.HWND_TOP;
                else want = NativeMethods.HWND_BOTTOM;

                // 目标层级是“置顶”时，只有在当前还不是置顶窗时才需要强行改写；
                // 否则 WPF 自身的普通定位消息（如输入法窗口的 z 序插入）会把分区重新提到置顶层最顶，
                // 盖住刚刚弹出的右键菜单（菜单弹出层虽然也置顶，但会被压到分区下面）。
                bool alreadyTopmost = (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;
                if (wp.hwndInsertAfter != want && !(want == NativeMethods.HWND_TOPMOST && alreadyTopmost))
                {
                    wp.hwndInsertAfter = want;
                    wp.flags &= ~NativeMethods.SWP_NOZORDER;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            else if (msg == NativeMethods.WM_ENTERSIZEMOVE)
            {
                _preDragRect = new Rect(Left, Top, Width, Height);
                _preDragEdge = _config.CollapseEdge;
                _preDragCollapsed = _config.Collapsed;
            }
            else if (msg == NativeMethods.WM_EXITSIZEMOVE)
            {
                _controller.HideSnapGuides();
                Rect now = new Rect(Left, Top, Width, Height);
                if (_config.Collapsed) RefreshCapsuleEdgeAfterDrag(now);
                if (Math.Abs(now.Left - _preDragRect.Left) > 0.5 || Math.Abs(now.Top - _preDragRect.Top) > 0.5)
                {
                    // 撤销记录统一用“展开态矩形”，这样折叠着被拖走也能正确撤销
                    Rect oldExpanded = _preDragCollapsed
                        ? ComputeExpandedRect(_preDragRect, _config.Width, _config.Height, _preDragEdge)
                        : _preDragRect;
                    Rect newExpanded = _config.Collapsed
                        ? ComputeExpandedRect(now, _config.Width, _config.Height, _config.CollapseEdge)
                        : now;
                    _controller.PushFenceMoveUndo(this, oldExpanded, newExpanded);
                    _controller.ClearActiveLayout();
                }
                UpdateCollapseGlyph();
            }
            else if (msg == NativeMethods.WM_MOVING)
            {
                try
                {
                    NativeMethods.RECT rc = (NativeMethods.RECT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.RECT));
                    double sx, sy;
                    GetDpiScale(out sx, out sy);
                    double left = rc.Left / sx;
                    double top = rc.Top / sy;
                    double w = (rc.Right - rc.Left) / sx;
                    double h = (rc.Bottom - rc.Top) / sy;
                    double snappedLeft = left, snappedTop = top;
                    Rect workDip = GetWorkAreaDip(rc, sx, sy);
                    List<GuideLine> guides = null;
                    if (_controller.SnapEnabled && !_controller.IsLocked)
                    {
                        List<Rect> others = _controller.GetOtherFenceRects(this);
                        SnapHelper.SnapMoveGuided(ref snappedLeft, ref snappedTop, w, h, others, workDip, SnapHelper.DefaultThreshold, out guides);
                        if (Math.Abs(snappedLeft - left) > 0.01 || Math.Abs(snappedTop - top) > 0.01)
                        {
                            rc.Left = (int)Math.Round(snappedLeft * sx);
                            rc.Top = (int)Math.Round(snappedTop * sy);
                            rc.Right = (int)Math.Round((snappedLeft + w) * sx);
                            rc.Bottom = (int)Math.Round((snappedTop + h) * sy);
                            Marshal.StructureToPtr(rc, lParam, false);
                        }
                    }
                    string tag = (int)Math.Round(snappedLeft) + ", " + (int)Math.Round(snappedTop);
                    _controller.ShowSnapGuides(guides, tag, new Rect(snappedLeft, snappedTop, w, h));
                }
                catch { }
            }
            return IntPtr.Zero;
        }

        private void GetDpiScale(out double sx, out double sy)
        {
            sx = 1; sy = 1;
            try
            {
                PresentationSource ps = PresentationSource.FromVisual(this);
                if (ps != null && ps.CompositionTarget != null)
                {
                    Matrix m = ps.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0.1) sx = m.M11;
                    if (m.M22 > 0.1) sy = m.M22;
                }
            }
            catch { }
        }

        private Rect GetWorkAreaDip(NativeMethods.RECT physicalRect, double sx, double sy)
        {
            try
            {
                NativeMethods.RECT rc = physicalRect;
                IntPtr hmon = NativeMethods.MonitorFromRect(ref rc, NativeMethods.MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    NativeMethods.MONITORINFO mi = new NativeMethods.MONITORINFO();
                    mi.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFO));
                    if (NativeMethods.GetMonitorInfo(hmon, ref mi))
                    {
                        return new Rect(mi.rcWork.Left / sx, mi.rcWork.Top / sy,
                            (mi.rcWork.Right - mi.rcWork.Left) / sx, (mi.rcWork.Bottom - mi.rcWork.Top) / sy);
                    }
                }
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        private Rect GetWindowWorkAreaDip()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.RECT rc;
                    if (NativeMethods.GetWindowRect(hwnd, out rc))
                    {
                        double sx, sy;
                        GetDpiScale(out sx, out sy);
                        return GetWorkAreaDip(rc, sx, sy);
                    }
                }
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (!_suppressSave)
            {
                _config.Left = Left;
                _config.Top = Top;
                _controller.ScheduleSave();
            }
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            if (!_suppressSave && !_config.Collapsed)
            {
                _config.Width = Width;
                _config.Height = Height;
                _controller.ScheduleSave();
            }
        }

        private void BuildUi()
        {
            _layoutGrid = new Grid();
            Content = _layoutGrid;

            _rootBorder = new Border();
            _rootBorder.CornerRadius = new CornerRadius(Backdrop.CornerRadius);
            _rootBorder.BorderThickness = new Thickness(1);
            _rootBorder.Background = new SolidColorBrush(Color.FromArgb(218, 24, 30, 43));
            _rootBorder.MouseRightButtonDown += OnHeaderRightClick;

            Grid rootRows = new Grid();
            _normalRoot = rootRows;
            rootRows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CapsuleSize) });
            rootRows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 标题栏
            _headerBorder = new Border();
            _headerBorder.CornerRadius = new CornerRadius(Backdrop.CornerRadius, Backdrop.CornerRadius, 0, 0);
            _headerBorder.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
            _headerBorder.Cursor = Cursors.SizeAll;
            _headerBorder.MouseLeftButtonDown += OnHeaderMouseLeftDown;
            _headerBorder.MouseRightButtonDown += OnHeaderRightClick;
            _headerBorder.Height = 44;
            Grid.SetRow(_headerBorder, 0);

            Grid headerGrid = new Grid();
            _headerBorder.Child = headerGrid;

            _accentBar = new Border();
            _accentBar.Width = 4;
            _accentBar.Height = 22;
            _accentBar.CornerRadius = new CornerRadius(2);
            _accentBar.HorizontalAlignment = HorizontalAlignment.Left;
            _accentBar.VerticalAlignment = VerticalAlignment.Center;
            _accentBar.Margin = new Thickness(14, 0, 0, 0);
            headerGrid.Children.Add(_accentBar);

            Grid headerInner = new Grid();
            headerInner.Margin = new Thickness(28, 0, 8, 0);
            headerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.Children.Add(headerInner);

            Grid leftInfo = new Grid();
            leftInfo.VerticalAlignment = VerticalAlignment.Center;
            leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _titleText = new TextBlock();
            _titleText.Text = _config.Title;
            _titleText.Foreground = new SolidColorBrush(Color.FromRgb(245, 247, 252));
            _titleText.FontSize = 14;
            _titleText.FontWeight = FontWeights.SemiBold;
            _titleText.VerticalAlignment = VerticalAlignment.Center;
            _titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_titleText, 0);
            leftInfo.Children.Add(_titleText);

            _lockBadge = new Border();
            _lockBadge.Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            _lockBadge.CornerRadius = new CornerRadius(6);
            _lockBadge.Padding = new Thickness(5, 1, 5, 1);
            _lockBadge.Margin = new Thickness(7, 0, 0, 0);
            Grid.SetColumn(_lockBadge, 1);
            _lockText = new TextBlock();
            _lockText.Text = "已锁";
            _lockText.FontSize = 10;
            _lockText.Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255));
            _lockBadge.Child = _lockText;
            leftInfo.Children.Add(_lockBadge);

            _countText = new TextBlock();
            _countText.FontSize = 11;
            _countText.VerticalAlignment = VerticalAlignment.Center;
            _countText.Foreground = new SolidColorBrush(Color.FromArgb(175, 255, 255, 255));
            _countBadge = new Border();
            _countBadge.CornerRadius = new CornerRadius(8);
            _countBadge.Padding = new Thickness(7, 1, 7, 1);
            _countBadge.Margin = new Thickness(8, 0, 8, 0);
            _countBadge.VerticalAlignment = VerticalAlignment.Center;
            _countBadge.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
            _countBadge.Child = _countText;
            Grid.SetColumn(_countBadge, 2);
            leftInfo.Children.Add(_countBadge);
            Grid.SetColumn(leftInfo, 0);
            headerInner.Children.Add(leftInfo);

            StackPanel buttonsPanel = new StackPanel();
            buttonsPanel.Orientation = Orientation.Horizontal;
            buttonsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            buttonsPanel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(buttonsPanel, 1);

            Button addBtn = MakeHeaderButton("add", "添加应用 / 文件 / 快捷方式");
            addBtn.Click += delegate(object s, RoutedEventArgs e) { AddFilesDialog(); };
            buttonsPanel.Children.Add(addBtn);

            Button folderBtn = MakeHeaderButton("folder", "添加文件夹");
            folderBtn.ToolTip = "添加文件夹";
            folderBtn.Click += delegate(object s, RoutedEventArgs e) { AddFolderDialog(); };
            buttonsPanel.Children.Add(folderBtn);

            Button collapseBtn = MakeHeaderButton("collapse", "折叠 / 展开分区（也可双击标题栏）");
            _collapseGlyph = (System.Windows.Shapes.Path)collapseBtn.Tag;
            collapseBtn.Click += delegate(object s, RoutedEventArgs e) { ToggleCollapse(); };
            buttonsPanel.Children.Add(collapseBtn);

            Button moreBtn = MakeHeaderButton("more", "更多设置");
            moreBtn.Click += delegate(object s, RoutedEventArgs e) { OpenHeaderMenu(); };
            buttonsPanel.Children.Add(moreBtn);

            headerInner.Children.Add(buttonsPanel);
            rootRows.Children.Add(_headerBorder);

            // 内容区
            _bodyGrid = new Grid();
            Grid.SetRow(_bodyGrid, 1);
            _bodyGrid.MouseRightButtonDown += OnHeaderRightClick;

            _scrollViewer = new ScrollViewer();
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scrollViewer.Padding = new Thickness(6, 6, 4, 10);
            _scrollViewer.Background = Brushes.Transparent;
            _smooth = new SmoothScroller(_scrollViewer);
            _scrollViewer.ScrollChanged += OnScrollChanged;

            _itemsPanel = new WrapPanel();
            _itemsPanel.Orientation = Orientation.Horizontal;
            _compactPanel = new StackPanel();
            _compactPanel.Orientation = Orientation.Vertical;
            _compactPanel.Margin = new Thickness(0, 2, 0, 2);
            _scrollViewer.Content = _itemsPanel;
            _bodyGrid.Children.Add(_scrollViewer);

            _emptyHint = new TextBlock();
            _emptyHint.Text = "把快捷方式 / 软件 / 文件夹拖到这里\n或点击右上角 ＋ 添加";
            _emptyHint.TextAlignment = TextAlignment.Center;
            _emptyHint.Foreground = new SolidColorBrush(Color.FromArgb(150, 235, 240, 255));
            _emptyHint.FontSize = 12.5;
            _emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
            _emptyHint.VerticalAlignment = VerticalAlignment.Center;
            _emptyHint.IsHitTestVisible = false;
            _bodyGrid.Children.Add(_emptyHint);

            // 滚动区顶/底渐隐，暗示还有更多内容
            _fadeTop = new System.Windows.Shapes.Rectangle();
            _fadeTop.Height = 16;
            _fadeTop.VerticalAlignment = VerticalAlignment.Top;
            _fadeTop.IsHitTestVisible = false;
            _fadeTop.Visibility = Visibility.Collapsed;
            _bodyGrid.Children.Add(_fadeTop);

            _fadeBottom = new System.Windows.Shapes.Rectangle();
            _fadeBottom.Height = 18;
            _fadeBottom.VerticalAlignment = VerticalAlignment.Bottom;
            _fadeBottom.IsHitTestVisible = false;
            _fadeBottom.Visibility = Visibility.Collapsed;
            _bodyGrid.Children.Add(_fadeBottom);

            rootRows.Children.Add(_bodyGrid);
            _rootBorder.Child = rootRows;
            _layoutGrid.Children.Add(_rootBorder);

            // 内高光细描边：让分区边缘更有层次（不拦截鼠标）
            _innerHighlight = new Border();
            _innerHighlight.CornerRadius = new CornerRadius(Math.Max(0, Backdrop.CornerRadius - 1));
            _innerHighlight.BorderThickness = new Thickness(1);
            _innerHighlight.Margin = new Thickness(1);
            _innerHighlight.BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
            _innerHighlight.IsHitTestVisible = false;
            _layoutGrid.Children.Add(_innerHighlight);

            // 右下角缩放手柄
            _gripArea = new Border();
            _gripArea.Width = 22;
            _gripArea.Height = 22;
            _gripArea.Background = Brushes.Transparent;
            _gripArea.HorizontalAlignment = HorizontalAlignment.Right;
            _gripArea.VerticalAlignment = VerticalAlignment.Bottom;
            _gripArea.Margin = new Thickness(0, 0, 4, 4);
            _gripArea.Cursor = Cursors.SizeNWSE;

            _grip = new Polygon();
            _grip.Points = new PointCollection { new System.Windows.Point(5, 18), new System.Windows.Point(18, 5), new System.Windows.Point(18, 18) };
            _grip.Fill = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
            _grip.Stretch = Stretch.None;
            _grip.HorizontalAlignment = HorizontalAlignment.Right;
            _grip.VerticalAlignment = VerticalAlignment.Bottom;
            _grip.Margin = new Thickness(0, 0, 6, 6);
            _grip.IsHitTestVisible = false;
            _gripArea.Child = _grip;

            _gripArea.MouseLeftButtonDown += OnGripDown;
            _gripArea.MouseMove += OnGripMove;
            _gripArea.MouseLeftButtonUp += OnGripUp;
            _layoutGrid.Children.Add(_gripArea);

            // 拖入高亮遮罩
            _dropOverlay = new Border();
            _dropOverlay.CornerRadius = new CornerRadius(Backdrop.CornerRadius);
            _dropOverlay.BorderThickness = new Thickness(2.5);
            _dropOverlay.Background = new SolidColorBrush(Color.FromArgb(30, 59, 130, 246));
            _dropOverlay.IsHitTestVisible = false;
            _dropOverlay.Visibility = Visibility.Collapsed;

            _dropText = new TextBlock();
            _dropText.Text = "松开鼠标，放入「" + _config.Title + "」";
            _dropText.Foreground = new SolidColorBrush(Color.FromRgb(245, 247, 252));
            _dropText.FontSize = 16;
            _dropText.FontWeight = FontWeights.SemiBold;
            _dropText.HorizontalAlignment = HorizontalAlignment.Center;
            _dropText.VerticalAlignment = VerticalAlignment.Center;
            _dropOverlay.Child = _dropText;
            _layoutGrid.Children.Add(_dropOverlay);

            // 贴在屏幕左右两侧折叠时显示的竖向胶囊
            _vertCapsuleRoot = BuildVerticalCapsule();

            BuildHeaderMenu();
        }

        /// <summary>竖向胶囊（贴左/右侧折叠时显示）：顶部色条 + 竖排标题 + 数量 + 底部展开按钮。</summary>
        private Grid BuildVerticalCapsule()
        {
            Grid g = new Grid();
            g.Cursor = Cursors.SizeAll;
            g.MouseLeftButtonDown += OnHeaderMouseLeftDown;
            g.MouseRightButtonDown += OnHeaderRightClick;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _vertAccentPill = new Border();
            _vertAccentPill.Width = 18;
            _vertAccentPill.Height = 4;
            _vertAccentPill.CornerRadius = new CornerRadius(2);
            _vertAccentPill.HorizontalAlignment = HorizontalAlignment.Center;
            _vertAccentPill.Margin = new Thickness(0, 14, 0, 0);
            Grid.SetRow(_vertAccentPill, 0);
            g.Children.Add(_vertAccentPill);

            StackPanel mid = new StackPanel();
            mid.VerticalAlignment = VerticalAlignment.Center;
            mid.HorizontalAlignment = HorizontalAlignment.Center;

            _vertTitleText = new TextBlock();
            _vertTitleText.Text = _config.Title;
            _vertTitleText.FontSize = 13.5;
            _vertTitleText.FontWeight = FontWeights.SemiBold;
            _vertTitleText.TextAlignment = TextAlignment.Center;
            _vertTitleText.TextWrapping = TextWrapping.Wrap;
            _vertTitleText.Width = 20;
            _vertTitleText.HorizontalAlignment = HorizontalAlignment.Center;
            mid.Children.Add(_vertTitleText);

            _vertCountBadge = new Border();
            _vertCountBadge.CornerRadius = new CornerRadius(7);
            _vertCountBadge.Padding = new Thickness(5, 1, 5, 1);
            _vertCountBadge.Margin = new Thickness(0, 10, 0, 0);
            _vertCountBadge.HorizontalAlignment = HorizontalAlignment.Center;
            _vertCountText = new TextBlock();
            _vertCountText.FontSize = 10.5;
            _vertCountText.Text = _config.Items.Count.ToString();
            _vertCountBadge.Child = _vertCountText;
            mid.Children.Add(_vertCountBadge);
            Grid.SetRow(mid, 1);
            g.Children.Add(mid);

            _vertExpandBtn = new Button();
            _vertExpandBtn.Width = 30;
            _vertExpandBtn.Height = 30;
            _vertExpandBtn.Margin = new Thickness(0, 0, 0, 9);
            _vertExpandBtn.HorizontalAlignment = HorizontalAlignment.Center;
            _vertExpandBtn.VerticalAlignment = VerticalAlignment.Bottom;
            _vertExpandBtn.Background = Brushes.Transparent;
            _vertExpandBtn.BorderThickness = new Thickness(0);
            _vertExpandBtn.Foreground = new SolidColorBrush(InkColor(225));
            _vertExpandBtn.ToolTip = "展开分区（也可以双击）";
            _vertExpandBtn.Cursor = Cursors.Hand;
            _vertExpandBtn.Focusable = false;
            System.Windows.Shapes.Path vp = new System.Windows.Shapes.Path();
            vp.Data = Glyphs.Get("expand");
            vp.Width = 16;
            vp.Height = 16;
            vp.Stretch = Stretch.Uniform;
            vp.HorizontalAlignment = HorizontalAlignment.Center;
            vp.VerticalAlignment = VerticalAlignment.Center;
            vp.SnapsToDevicePixels = true;
            vp.Stroke = new SolidColorBrush(InkColor(225));
            vp.StrokeThickness = 1.6;
            vp.StrokeStartLineCap = PenLineCap.Round;
            vp.StrokeEndLineCap = PenLineCap.Round;
            vp.StrokeLineJoin = PenLineJoin.Round;
            vp.Tag = "expand";
            vp.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            _vertExpandGlyph = vp;
            _vertExpandBtn.Content = vp;
            _vertExpandBtn.Template = CreateHeaderButtonTemplate();
            _vertExpandBtn.Click += delegate(object s, RoutedEventArgs e) { ToggleCollapse(); };
            _vertExpandBtn.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            Grid.SetRow(_vertExpandBtn, 2);
            g.Children.Add(_vertExpandBtn);

            return g;
        }

        private Button MakeHeaderButton(string glyphKey, string tooltip)
        {
            Button b = new Button();
            b.Width = 30;
            b.Height = 28;
            b.Margin = new Thickness(2, 0, 1, 0);
            b.Background = Brushes.Transparent;
            b.BorderThickness = new Thickness(0);
            b.Foreground = new SolidColorBrush(InkColor(225));
            b.ToolTip = tooltip;
            b.Cursor = Cursors.Hand;
            b.Focusable = false;

            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Glyphs.Get(glyphKey);
            p.Width = 16;
            p.Height = 16;
            p.Stretch = Stretch.Uniform;
            p.HorizontalAlignment = HorizontalAlignment.Center;
            p.VerticalAlignment = VerticalAlignment.Center;
            p.SnapsToDevicePixels = true;
            if (Glyphs.IsFilled(glyphKey))
            {
                p.Fill = new SolidColorBrush(InkColor(225));
            }
            else
            {
                p.Stroke = new SolidColorBrush(InkColor(225));
                p.StrokeThickness = 1.6;
                p.StrokeStartLineCap = PenLineCap.Round;
                p.StrokeEndLineCap = PenLineCap.Round;
                p.StrokeLineJoin = PenLineJoin.Round;
            }
            p.Tag = glyphKey;
            b.Content = p;
            b.Tag = p;
            b.Template = CreateHeaderButtonTemplate();
            _headerGlyphs.Add(p);

            b.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            _headerButtons.Add(b);
            return b;
        }

        private ControlTemplate CreateHeaderButtonTemplate()
        {
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory factory = new FrameworkElementFactory(typeof(Border));
            factory.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            factory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            FrameworkElementFactory ct = new FrameworkElementFactory(typeof(ContentPresenter));
            ct.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            ct.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            factory.AppendChild(ct);
            tpl.VisualTree = factory;

            bool light = _controller.IsLightTheme;
            Trigger hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            Color hoverColor = light ? Color.FromArgb(30, 20, 30, 50) : Color.FromArgb(44, 255, 255, 255);
            hover.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(hoverColor)));
            tpl.Triggers.Add(hover);

            Trigger pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            Color pressedColor = light ? Color.FromArgb(52, 20, 30, 50) : Color.FromArgb(72, 255, 255, 255);
            pressed.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(pressedColor)));
            tpl.Triggers.Add(pressed);
            return tpl;
        }

        private void UpdateCollapseGlyph()
        {
            int edge;
            if (_config.Collapsed) edge = _config.CollapseEdge;
            else if (_collapseAnimating) edge = _config.CollapseEdge;
            else edge = DetectCollapseEdge(new Rect(Left, Top, Width, Height));

            // 统一用「∨」做底图再旋转：0° 朝下、90° 朝左、-90° 朝右、180° 朝上。
            // 折叠态箭头指向展开方向；展开态箭头指向收起方向（与展开方向相反）。
            double angle;
            if (_config.Collapsed)
            {
                if (edge == 1) angle = 180;
                else if (edge == 2) angle = -90;
                else if (edge == 3) angle = 90;
                else angle = 0;
            }
            else
            {
                if (edge == 1) angle = 0;
                else if (edge == 2) angle = 90;
                else if (edge == 3) angle = -90;
                else angle = 180;
            }
            if (_collapseGlyph != null)
            {
                _collapseGlyph.Data = Glyphs.Get("expand");
                _collapseGlyph.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                _collapseGlyph.RenderTransform = new RotateTransform(angle);
            }
            if (_vertExpandGlyph != null)
            {
                // 竖向胶囊：贴左侧 → 向右展开；贴右侧 → 向左展开
                double va = (_config.CollapseEdge == 2) ? -90 : 90;
                _vertExpandGlyph.RenderTransform = new RotateTransform(va);
            }
        }

        // ---------------- 贴边折叠方向（底部向上展开 / 左右两侧竖起来侧向展开） ----------------

        internal static bool IsVerticalEdge(int edge)
        {
            return edge == 2 || edge == 3;
        }

        /// <summary>当前是否处于「竖向胶囊」折叠态。</summary>
        public bool IsCollapsedVertical
        {
            get { return _config.Collapsed && IsVerticalEdge(_config.CollapseEdge); }
        }

        /// <summary>当前展开态（或折叠态对应的展开）几何矩形，供布局方案/撤销使用。</summary>
        public Rect GetExpandedRect()
        {
            if (!_config.Collapsed) return new Rect(Left, Top, Width, Height);
            return ComputeExpandedRect(new Rect(Left, Top, Width, Height), _config.Width, _config.Height, _config.CollapseEdge);
        }

        private Rect GetWorkAreaDipFor(Rect dipRect)
        {
            try
            {
                double sx, sy;
                GetDpiScale(out sx, out sy);
                NativeMethods.RECT rc;
                rc.Left = (int)Math.Round(dipRect.Left * sx);
                rc.Top = (int)Math.Round(dipRect.Top * sy);
                rc.Right = (int)Math.Round(dipRect.Right * sx);
                rc.Bottom = (int)Math.Round(dipRect.Bottom * sy);
                return GetWorkAreaDip(rc, sx, sy);
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        /// <summary>展开矩形贴住哪条边：0 默认/顶部；1 底边（向上展开）；2 左边（竖向）；3 右边（竖向）。</summary>
        private int DetectCollapseEdge(Rect expanded)
        {
            Rect wa = GetWorkAreaDipFor(expanded);
            double tol = DockTolerance;
            bool l = Math.Abs(expanded.Left - wa.Left) <= tol;
            bool r = Math.Abs(expanded.Right - wa.Right) <= tol;
            bool b = Math.Abs(expanded.Bottom - wa.Bottom) <= tol;
            bool t = Math.Abs(expanded.Top - wa.Top) <= tol;
            if ((l || r) && !(l && r)) return r ? 3 : 2;
            if (b && !t) return 1;
            return 0;
        }

        /// <summary>由展开矩形 + 贴边方式计算折叠后的胶囊矩形（贴边的那一侧保持不动）。</summary>
        private Rect ComputeCapsuleRect(Rect expanded, int edge)
        {
            double cs = CapsuleSize;
            if (IsVerticalEdge(edge))
                return new Rect(edge == 3 ? expanded.Right - cs : expanded.Left, expanded.Top, cs, expanded.Height);
            if (edge == 1)
                return new Rect(expanded.Left, expanded.Bottom - cs, expanded.Width, cs);
            return new Rect(expanded.Left, expanded.Top, expanded.Width, cs);
        }

        /// <summary>由当前胶囊矩形 + 展开尺寸 + 折叠方向计算展开后的矩形（从贴着的那一侧向外展开）。</summary>
        private Rect ComputeExpandedRect(Rect capsule, double expandedW, double expandedH, int edge)
        {
            double nw = Math.Max(230, expandedW);
            double nh = Math.Max(160, expandedH);
            Rect wa = GetWorkAreaDipFor(capsule);
            double tol = DockTolerance;
            double nl = capsule.Left, nt = capsule.Top;
            if (IsVerticalEdge(edge))
            {
                if (edge == 3 && Math.Abs(capsule.Right - wa.Right) <= tol) nl = wa.Right - nw;
                else if (edge == 2 && Math.Abs(capsule.Left - wa.Left) <= tol) nl = wa.Left;
            }
            else if (edge == 1 && Math.Abs(capsule.Bottom - wa.Bottom) <= tol)
            {
                nt = capsule.Bottom - nh;
            }
            nl = Math.Max(wa.Left, Math.Min(nl, wa.Right - nw));
            nt = Math.Max(wa.Top, Math.Min(nt, wa.Bottom - nh));
            return new Rect(nl, nt, nw, nh);
        }

        /// <summary>胶囊被拖动结束后，根据落点重新判断贴哪条边。</summary>
        private void RefreshCapsuleEdgeAfterDrag(Rect capsule)
        {
            Rect wa = GetWorkAreaDipFor(capsule);
            double tol = DockTolerance;
            int edge = _config.CollapseEdge;
            if (IsVerticalEdge(edge))
            {
                if (Math.Abs(capsule.Right - wa.Right) <= tol) edge = 3;
                else if (Math.Abs(capsule.Left - wa.Left) <= tol) edge = 2;
            }
            else
            {
                edge = (Math.Abs(capsule.Bottom - wa.Bottom) <= tol) ? 1 : 0;
            }
            _config.CollapseEdge = edge;
            UpdateCollapseGlyph();
            _controller.ScheduleSave();
        }

        /// <summary>直接落位（停掉残留动画后设置窗口矩形）。</summary>
        private void ApplyRectLocal(Rect r)
        {
            bool vertical = _config.Collapsed && IsVerticalEdge(_config.CollapseEdge);
            MinWidth = vertical ? CapsuleSize : 230;
            MinHeight = CapsuleSize;
            Left = r.Left;
            Top = r.Top;
            Width = r.Width;
            Height = r.Height;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateScrollFades();
        }

        private void UpdateScrollFades()
        {
            if (_fadeTop == null || _fadeBottom == null) return;
            bool canScroll = _scrollViewer.ScrollableHeight > 1;
            _fadeTop.Visibility = (canScroll && _scrollViewer.VerticalOffset > 2) ? Visibility.Visible : Visibility.Collapsed;
            _fadeBottom.Visibility = (canScroll && _scrollViewer.VerticalOffset < _scrollViewer.ScrollableHeight - 2) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildHeaderMenu()
        {
            _headerMenu = new ContextMenu();
            _headerMenu.FontFamily = new FontFamily("Microsoft YaHei UI");
            _headerMenu.FontSize = 13;
            _headerMenu.Placement = PlacementMode.MousePoint;
            UiFx.EnsureMenuOnTop(_headerMenu);

            MenuItem addItem = new MenuItem { Header = "添加应用 / 文件 / 快捷方式…" };
            addItem.Click += delegate(object s, RoutedEventArgs e) { AddFilesDialog(); };
            _headerMenu.Items.Add(addItem);

            MenuItem addFolderItem = new MenuItem { Header = "添加文件夹…" };
            addFolderItem.Click += delegate(object s, RoutedEventArgs e) { AddFolderDialog(); };
            _headerMenu.Items.Add(addFolderItem);

            MenuItem importDesk = new MenuItem { Header = "导入当前桌面快捷方式（复制到本分区）" };
            importDesk.Click += delegate(object s, RoutedEventArgs e) { _controller.ImportDesktopShortcuts(this); };
            _headerMenu.Items.Add(importDesk);

            _headerMenu.Items.Add(new Separator());

            MenuItem undoItem = new MenuItem { Header = "撤销上一步操作（Ctrl+Z）" };
            undoItem.Click += delegate { _controller.Undo(); };
            _headerMenu.Items.Add(undoItem);

            MenuItem renameItem = new MenuItem { Header = "重命名分区…" };
            renameItem.Click += delegate(object s, RoutedEventArgs e) { RenameFenceDialog(); };
            _headerMenu.Items.Add(renameItem);

            MenuItem colorMenu = new MenuItem { Header = "分区强调色" };
            string[] names = new string[] { "晴空蓝", "翡翠绿", "琥珀橙", "薰衣紫", "樱花粉", "冰川青" };
            for (int i = 0; i < names.Length; i++)
            {
                int idx = i;
                MenuItem ci = new MenuItem();
                StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
                TextBlock dot = new TextBlock { Text = "● ", Foreground = IconHelper.GetAccentBrush(i), FontSize = 14 };
                TextBlock lbl = new TextBlock { Text = names[i] };
                sp.Children.Add(dot);
                sp.Children.Add(lbl);
                ci.Header = sp;
                ci.Click += delegate(object s, RoutedEventArgs e)
                {
                    _config.ColorIndex = idx;
                    RefreshTheme();
                    RebuildItems();
                    _controller.ScheduleSave();
                };
                colorMenu.Items.Add(ci);
            }
            _headerMenu.Items.Add(colorMenu);

            MenuItem iconSizeMenu = new MenuItem { Header = "图标大小" };

            StackPanel sizePanel = new StackPanel();
            sizePanel.Width = 190;
            sizePanel.Margin = new Thickness(6, 2, 6, 4);
            Grid sizeTop = new Grid();
            sizeTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sizeTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock sizeTip = new TextBlock();
            sizeTip.Text = "Ctrl + 滚轮连续调节";
            sizeTip.FontSize = 11;
            sizeTip.Opacity = 0.75;
            Grid.SetColumn(sizeTip, 0);
            sizeTop.Children.Add(sizeTip);
            _iconSizeValueText = new TextBlock();
            _iconSizeValueText.Text = "40";
            _iconSizeValueText.FontSize = 11;
            _iconSizeValueText.FontWeight = FontWeights.SemiBold;
            _iconSizeValueText.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(_iconSizeValueText, 1);
            sizeTop.Children.Add(_iconSizeValueText);
            sizePanel.Children.Add(sizeTop);

            _iconSizeSlider = new Slider();
            _iconSizeSlider.Minimum = FenceConfig.MinIconSize;
            _iconSizeSlider.Maximum = FenceConfig.MaxIconSize;
            _iconSizeSlider.SmallChange = 1;
            _iconSizeSlider.LargeChange = FenceConfig.IconSizeStep * 2;
            _iconSizeSlider.TickFrequency = FenceConfig.IconSizeStep;
            _iconSizeSlider.IsSnapToTickEnabled = true;
            _iconSizeSlider.IsMoveToPointEnabled = true;
            _iconSizeSlider.Width = 180;
            _iconSizeSlider.Margin = new Thickness(0, 5, 0, 0);
            _iconSizeSlider.ValueChanged += delegate
            {
                if (_syncingIconSlider) return;
                SetIconSize(FenceConfig.NormalizeIconSize(_iconSizeSlider.Value));
                UpdateIconSizeLabel();
            };
            sizePanel.Children.Add(_iconSizeSlider);
            MenuItem sliderItem = new MenuItem { Header = sizePanel, StaysOpenOnClick = true };
            iconSizeMenu.Items.Add(sliderItem);

            MenuItem biggerSize = new MenuItem { Header = "增大图标" };
            biggerSize.Click += delegate { StepIconSize(FenceConfig.IconSizeStep); };
            iconSizeMenu.Items.Add(biggerSize);
            MenuItem smallerSize = new MenuItem { Header = "减小图标" };
            smallerSize.Click += delegate { StepIconSize(-FenceConfig.IconSizeStep); };
            iconSizeMenu.Items.Add(smallerSize);
            MenuItem resetSize = new MenuItem { Header = "恢复默认大小（" + (int)FenceConfig.DefaultIconSize + "）", IsCheckable = false };
            resetSize.Click += delegate
            {
                SetIconSize(FenceConfig.DefaultIconSize);
                UpdateIconSizeLabel();
                _controller.ShowToast("「" + _config.Title + "」图标大小已恢复默认");
            };
            iconSizeMenu.Items.Add(resetSize);
            _headerMenu.Items.Add(iconSizeMenu);

            MenuItem viewMenu = new MenuItem { Header = "显示样式" };
            _miGrid = new MenuItem { Header = "网格图标", IsCheckable = true };
            _miGrid.Click += delegate { SetCompact(false); };
            _miCompact = new MenuItem { Header = "紧凑列表（单行小图标）", IsCheckable = true };
            _miCompact.Click += delegate { SetCompact(true); };
            viewMenu.Items.Add(_miGrid);
            viewMenu.Items.Add(_miCompact);
            _headerMenu.Items.Add(viewMenu);

            MenuItem sizeMenu = new MenuItem { Header = "尺寸预设" };
            AddSizePreset(sizeMenu, "小巧（290 × 240）", 290, 240);
            AddSizePreset(sizeMenu, "标准（350 × 300）", 350, 300);
            AddSizePreset(sizeMenu, "宽敞（480 × 420）", 480, 420);
            _headerMenu.Items.Add(sizeMenu);

            _headerMenu.Items.Add(new Separator());

            MenuItem themeMenu = new MenuItem { Header = "外观主题" };
            _miThemeDark = new MenuItem { Header = "深色主题", IsCheckable = true };
            _miThemeDark.Click += delegate { _controller.SetThemeMode(0); };
            _miThemeLight = new MenuItem { Header = "浅色主题", IsCheckable = true };
            _miThemeLight.Click += delegate { _controller.SetThemeMode(1); };
            _miThemeSystem = new MenuItem { Header = "跟随系统", IsCheckable = true };
            _miThemeSystem.Click += delegate { _controller.SetThemeMode(2); };
            themeMenu.Items.Add(_miThemeDark);
            themeMenu.Items.Add(_miThemeLight);
            themeMenu.Items.Add(_miThemeSystem);
            _headerMenu.Items.Add(themeMenu);

            _miBlur = new MenuItem { Header = "毛玻璃背景（亚克力模糊）", IsCheckable = true };
            _miBlur.Click += delegate { _controller.ToggleFrostedGlass(); };
            _headerMenu.Items.Add(_miBlur);

            MenuItem glassMenu = new MenuItem { Header = "毛玻璃强度" };
            _miGlassLight = new MenuItem { Header = "轻（更实）", IsCheckable = true };
            _miGlassLight.Click += delegate { _controller.SetGlassLevel(0); };
            _miGlassMedium = new MenuItem { Header = "中（默认）", IsCheckable = true };
            _miGlassMedium.Click += delegate { _controller.SetGlassLevel(1); };
            _miGlassStrong = new MenuItem { Header = "强（更透）", IsCheckable = true };
            _miGlassStrong.Click += delegate { _controller.SetGlassLevel(2); };
            glassMenu.Items.Add(_miGlassLight);
            glassMenu.Items.Add(_miGlassMedium);
            glassMenu.Items.Add(_miGlassStrong);
            _headerMenu.Items.Add(glassMenu);

            MenuItem opacityMenu = new MenuItem { Header = "分区透明度" };
            foreach (int preset in AppController.GetOpacityPresets())
            {
                int pct = preset;
                MenuItem oi = new MenuItem { Header = AppController.GetOpacityLabel(pct), IsCheckable = true };
                oi.Click += delegate { _controller.SetOpacityPercent(pct); };
                opacityMenu.Items.Add(oi);
                _miOpacityItems.Add(new KeyValuePair<int, MenuItem>(pct, oi));
            }
            _headerMenu.Items.Add(opacityMenu);

            MenuItem layoutMenu = new MenuItem { Header = "多套布局" };
            MenuItem saveLayoutItem = new MenuItem { Header = "保存当前布局为新方案…" };
            saveLayoutItem.Click += delegate(object s, RoutedEventArgs e) { _controller.SaveLayoutInteractive(this); };
            layoutMenu.Items.Add(saveLayoutItem);
            layoutMenu.Items.Add(new Separator());
            _miLayoutSwitch = new MenuItem { Header = "切换布局" };
            _miLayoutUpdate = new MenuItem { Header = "用当前排列更新布局" };
            _miLayoutDelete = new MenuItem { Header = "删除布局" };
            layoutMenu.Items.Add(_miLayoutSwitch);
            layoutMenu.Items.Add(_miLayoutUpdate);
            layoutMenu.Items.Add(_miLayoutDelete);
            _headerMenu.Items.Add(layoutMenu);

            _miSnap = new MenuItem { Header = "拖动吸附对齐（靠近屏幕边缘或其他分区时对齐）", IsCheckable = true };
            _miSnap.Click += delegate { _controller.SetSnapEnabled(!_controller.SnapEnabled); };
            _headerMenu.Items.Add(_miSnap);

            MenuItem backupMenu = new MenuItem { Header = "配置备份" };
            MenuItem exportItem = new MenuItem { Header = "导出配置…" };
            exportItem.Click += delegate(object s, RoutedEventArgs e) { _controller.ExportConfigInteractive(this); };
            backupMenu.Items.Add(exportItem);
            MenuItem importItem = new MenuItem { Header = "导入配置…" };
            importItem.Click += delegate(object s, RoutedEventArgs e) { _controller.ImportConfigInteractive(this); };
            backupMenu.Items.Add(importItem);
            _headerMenu.Items.Add(backupMenu);

            _headerMenu.Items.Add(new Separator());

            _miLock = new MenuItem { Header = "锁定分区位置（禁止拖动/缩放）", IsCheckable = true };
            _miLock.Click += delegate(object s, RoutedEventArgs e) { _controller.ToggleLock(); };
            _headerMenu.Items.Add(_miLock);

            _miTopmost = new MenuItem { Header = "此分区总在最前", IsCheckable = true };
            _miTopmost.Click += delegate(object s, RoutedEventArgs e)
            {
                _config.Topmost = !_config.Topmost;
                Topmost = _config.Topmost;
                _controller.ScheduleSave();
            };
            _headerMenu.Items.Add(_miTopmost);

            _miAutoHideFullscreen = new MenuItem { Header = "全屏应用时自动隐藏分区（全局）", IsCheckable = true };
            _miAutoHideFullscreen.Click += delegate
            {
                _controller.SetFullscreenAutoHide(!_controller.IsFullscreenAutoHideEnabled);
            };
            _headerMenu.Items.Add(_miAutoHideFullscreen);

            MenuItem tileItem = new MenuItem { Header = "一键整齐排列所有分区" };
            tileItem.Click += delegate(object s, RoutedEventArgs e) { _controller.TileFences(); };
            _headerMenu.Items.Add(tileItem);

            _headerMenu.Items.Add(new Separator());

            MenuItem newFence = new MenuItem { Header = "新建分区" };
            newFence.Click += delegate(object s, RoutedEventArgs e) { _controller.CreateNewFence(); };
            _headerMenu.Items.Add(newFence);

            MenuItem deleteFence = new MenuItem { Header = "删除此分区…" };
            deleteFence.Click += delegate(object s, RoutedEventArgs e) { DeleteFenceConfirm(); };
            _headerMenu.Items.Add(deleteFence);

            MenuItem helpItem = new MenuItem { Header = "使用说明" };
            helpItem.Click += delegate(object s, RoutedEventArgs e) { InputDialog.ShowHelp(this); };
            _headerMenu.Items.Add(helpItem);

            _headerMenu.Opened += delegate
            {
                _miLock.IsChecked = _controller.IsLocked;
                _miTopmost.IsChecked = _config.Topmost;
                _miAutoHideFullscreen.IsChecked = _controller.IsFullscreenAutoHideEnabled;
                _syncingIconSlider = true;
                _iconSizeSlider.Value = FenceConfig.NormalizeIconSize(_config.IconSize);
                _iconSizeValueText.Text = ((int)Math.Round(FenceConfig.NormalizeIconSize(_config.IconSize))).ToString();
                _syncingIconSlider = false;
                _miGrid.IsChecked = !_config.Compact;
                _miCompact.IsChecked = _config.Compact;
                _miThemeDark.IsChecked = _controller.ThemeMode == 0;
                _miThemeLight.IsChecked = _controller.ThemeMode == 1;
                _miThemeSystem.IsChecked = _controller.ThemeMode == 2;
                _miBlur.IsChecked = _controller.IsFrostedGlassEnabled;
                _miGlassLight.IsChecked = _controller.GlassLevel == 0;
                _miGlassMedium.IsChecked = _controller.GlassLevel == 1;
                _miGlassStrong.IsChecked = _controller.GlassLevel == 2;
                _miSnap.IsChecked = _controller.SnapEnabled;
                foreach (KeyValuePair<int, MenuItem> kv in _miOpacityItems)
                    kv.Value.IsChecked = kv.Key == _controller.OpacityPercent;
                RebuildLayoutMenus();
            };
        }

        private void RebuildLayoutMenus()
        {
            if (_miLayoutSwitch == null) return;
            _miLayoutSwitch.Items.Clear();
            _miLayoutUpdate.Items.Clear();
            _miLayoutDelete.Items.Clear();
            string active = _controller.ActiveLayoutName;
            _miLayoutSwitch.Header = string.IsNullOrEmpty(active) ? "切换布局" : "切换布局（当前：" + active + "）";
            List<LayoutPreset> layouts = _controller.GetLayouts();
            if (layouts.Count == 0)
            {
                MenuItem n1 = new MenuItem { Header = "（还没有保存的布局）", IsEnabled = false };
                MenuItem n2 = new MenuItem { Header = "（还没有保存的布局）", IsEnabled = false };
                MenuItem n3 = new MenuItem { Header = "（还没有保存的布局）", IsEnabled = false };
                _miLayoutSwitch.Items.Add(n1);
                _miLayoutUpdate.Items.Add(n2);
                _miLayoutDelete.Items.Add(n3);
                return;
            }
            foreach (LayoutPreset preset in layouts)
            {
                LayoutPreset captured = preset;
                MenuItem sw = new MenuItem { Header = captured.Name, IsCheckable = true };
                sw.IsChecked = string.Equals(captured.Name, active, StringComparison.OrdinalIgnoreCase);
                sw.Click += delegate(object s, RoutedEventArgs e) { _controller.ApplyLayout(captured); };
                _miLayoutSwitch.Items.Add(sw);

                MenuItem up = new MenuItem { Header = captured.Name };
                up.Click += delegate(object s, RoutedEventArgs e)
                {
                    _controller.SaveLayout(captured.Name, true);
                    _controller.ShowToast("已用当前排列更新布局「" + captured.Name + "」");
                };
                _miLayoutUpdate.Items.Add(up);

                MenuItem del = new MenuItem { Header = captured.Name };
                del.Click += delegate(object s, RoutedEventArgs e)
                {
                    MessageBoxResult r = MessageBox.Show(this,
                        "确定删除布局「" + captured.Name + "」吗？（只删除保存的布局方案，不影响分区和图标）",
                        "删除布局", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r == MessageBoxResult.Yes) _controller.DeleteLayout(captured.Name);
                };
                _miLayoutDelete.Items.Add(del);
            }
        }

        private void SetIconSize(double size)
        {
            size = FenceConfig.NormalizeIconSize(size);
            if (Math.Abs(size - _config.IconSize) < 0.01) return;
            _config.IconSize = size;
            // 只调整现有卡片的尺寸与字号，不重建列表：Ctrl+滚轮连续缩放时不会闪烁，也不会重新解码图标
            UpdateItemSizes();
            _controller.ScheduleSave();
        }

        private void UpdateItemSizes()
        {
            double icon = FenceConfig.NormalizeIconSize(_config.IconSize);
            if (!_config.Compact)
            {
                double cardW = GridCardWidth(icon), fontSize = GridFontSize(icon), textMax = GridTextMaxHeight(icon);
                foreach (KeyValuePair<string, Border> kv in _cardById)
                {
                    if (kv.Value != null) kv.Value.Width = cardW;
                }
                foreach (KeyValuePair<string, Image> kv in _cardImage)
                {
                    if (kv.Value == null) continue;
                    kv.Value.Width = icon;
                    kv.Value.Height = icon;
                }
                foreach (KeyValuePair<string, TextBlock> kv in _cardText)
                {
                    if (kv.Value == null) continue;
                    kv.Value.FontSize = fontSize;
                    kv.Value.MaxHeight = textMax;
                }
            }
            else
            {
                double ci = CompactIconSize(icon), fs = CompactFontSize(ci);
                double gap = Math.Round(ci * 0.4);
                foreach (KeyValuePair<string, Image> kv in _cardImage)
                {
                    if (kv.Value == null) continue;
                    kv.Value.Width = ci;
                    kv.Value.Height = ci;
                    kv.Value.Margin = new Thickness(0, 0, gap, 0);
                }
                foreach (KeyValuePair<string, TextBlock> kv in _cardText)
                {
                    if (kv.Value == null) continue;
                    kv.Value.FontSize = fs;
                }
            }
        }

        private void SetCompact(bool compact)
        {
            if (_config.Compact == compact) return;
            _config.Compact = compact;
            RebuildItems();
            _controller.ScheduleSave();
        }

        private void AddSizePreset(MenuItem parent, string label, double w, double h)
        {
            MenuItem mi = new MenuItem { Header = label };
            mi.Click += delegate(object s, RoutedEventArgs e)
            {
                if (_config.Collapsed) { _config.Collapsed = false; SyncCollapsedState(); }
                Width = w;
                Height = h;
                _config.Width = w;
                _config.Height = h;
                _controller.ClearActiveLayout();
                _controller.ScheduleSave();
            };
            parent.Items.Add(mi);
        }

        private void OpenHeaderMenu()
        {
            _headerMenu.IsOpen = true;
        }

        private Color InkColor(byte alpha)
        {
            if (_controller.IsLightTheme) return Color.FromArgb(alpha, 22, 30, 46);
            return Color.FromArgb(alpha, 245, 247, 252);
        }

        private Color GetPanelColor()
        {
            bool light = _controller.IsLightTheme;
            int pct = _controller.OpacityPercent;
            bool blur = _controller.IsFrostedGlassEnabled;
            double factor = 1.0;
            if (blur)
            {
                // 开启毛玻璃时降低 WPF 底色不透明度，让 Windows 亚克力模糊透出来；
                // 强度档位（轻/中/强）控制底色保留多少，透明度档位仍控制整体通透程度
                double t = Math.Max(0.0, Math.Min(1.0, (pct - 45) / 55.0));
                int level = _controller.GlassLevel;
                if (level == 0) factor = 0.62 + 0.30 * t;
                else if (level == 2) factor = 0.24 + 0.30 * t;
                else factor = 0.40 + 0.36 * t;
            }
            int alpha = (int)Math.Round(255.0 * (pct / 100.0) * factor);
            if (alpha < 40) alpha = 40;
            if (alpha > 255) alpha = 255;
            return light
                ? Color.FromArgb((byte)alpha, 247, 249, 255)
                : Color.FromArgb((byte)alpha, 20, 26, 39);
        }

        public void RefreshTheme()
        {
            SolidColorBrush accent = IconHelper.GetAccentBrush(_config.ColorIndex);
            bool light = _controller.IsLightTheme;
            Color accentColor = accent.Color;
            _accentBar.Background = accent;
            if (_vertAccentPill != null) _vertAccentPill.Background = accent;
            UiFx.TweenBrush(_rootBorder, Border.BackgroundProperty, GetPanelColor(), 180);
            UiFx.TweenBrush(_rootBorder, Border.BorderBrushProperty,
                Color.FromArgb(light ? (byte)150 : (byte)120, accentColor.R, accentColor.G, accentColor.B), 180);
            LinearGradientBrush headerBg = new LinearGradientBrush();
            headerBg.StartPoint = new System.Windows.Point(0, 0);
            headerBg.EndPoint = new System.Windows.Point(1, 0);
            headerBg.GradientStops.Add(new GradientStop(Color.FromArgb(light ? (byte)52 : (byte)75, accentColor.R, accentColor.G, accentColor.B), 0));
            headerBg.GradientStops.Add(new GradientStop(Color.FromArgb(light ? (byte)8 : (byte)18, accentColor.R, accentColor.G, accentColor.B), 1));
            _headerBorder.Background = headerBg;
            _titleText.Text = _config.Title;
            UiFx.TweenBrush(_titleText, TextBlock.ForegroundProperty, InkColor(248), 180);
            UiFx.TweenBrush(_lockBadge, Border.BackgroundProperty,
                light ? Color.FromArgb(26, 20, 30, 48) : Color.FromArgb(40, 255, 255, 255), 180);
            UiFx.TweenBrush(_lockText, TextBlock.ForegroundProperty, InkColor(215), 180);
            UiFx.TweenBrush(_countBadge, Border.BackgroundProperty,
                light ? Color.FromArgb(22, 20, 30, 48) : Color.FromArgb(30, 255, 255, 255), 180);
            UiFx.TweenBrush(_countText, TextBlock.ForegroundProperty, InkColor(170), 180);
            if (_vertTitleText != null)
            {
                _vertTitleText.Text = _config.Title;
                UiFx.TweenBrush(_vertTitleText, TextBlock.ForegroundProperty, InkColor(248), 180);
                UiFx.TweenBrush(_vertCountBadge, Border.BackgroundProperty,
                    light ? Color.FromArgb(22, 20, 30, 48) : Color.FromArgb(30, 255, 255, 255), 180);
                UiFx.TweenBrush(_vertCountText, TextBlock.ForegroundProperty, InkColor(185), 180);
                UiFx.TweenBrush(_vertExpandGlyph, System.Windows.Shapes.Shape.StrokeProperty, InkColor(225), 180);
                UiFx.TweenBrush(_vertExpandBtn, Control.ForegroundProperty, InkColor(225), 180);
                _vertExpandBtn.Template = CreateHeaderButtonTemplate();
            }
            UiFx.TweenBrush(_emptyHint, TextBlock.ForegroundProperty, InkColor(150), 180);
            UiFx.TweenBrush(_grip, System.Windows.Shapes.Shape.FillProperty, InkColor(110), 180);
            UiFx.TweenBrush(_dropText, TextBlock.ForegroundProperty, InkColor(250), 180);
            UiFx.TweenBrush(_dropOverlay, Border.BackgroundProperty,
                Color.FromArgb(light ? (byte)24 : (byte)30, accentColor.R, accentColor.G, accentColor.B), 180);
            UiFx.TweenBrush(_innerHighlight, Border.BorderBrushProperty,
                light ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255), 180);

            foreach (System.Windows.Shapes.Path glyph in _headerGlyphs)
            {
                string key = glyph.Tag as string;
                if (Glyphs.IsFilled(key))
                    UiFx.TweenBrush(glyph, System.Windows.Shapes.Shape.FillProperty, InkColor(225), 180);
                else
                    UiFx.TweenBrush(glyph, System.Windows.Shapes.Shape.StrokeProperty, InkColor(225), 180);
            }
            foreach (Button btn in _headerButtons)
            {
                UiFx.TweenBrush(btn, Control.ForegroundProperty, InkColor(225), 180);
                btn.Template = CreateHeaderButtonTemplate();
            }

            // 滚动渐隐颜色跟随面板底色
            Color panel = GetPanelColor();
            Color transparent = Color.FromArgb(0, panel.R, panel.G, panel.B);
            LinearGradientBrush topFade = new LinearGradientBrush();
            topFade.StartPoint = new System.Windows.Point(0, 0);
            topFade.EndPoint = new System.Windows.Point(0, 1);
            topFade.GradientStops.Add(new GradientStop(panel, 0));
            topFade.GradientStops.Add(new GradientStop(transparent, 1));
            _fadeTop.Fill = topFade;
            LinearGradientBrush bottomFade = new LinearGradientBrush();
            bottomFade.StartPoint = new System.Windows.Point(0, 1);
            bottomFade.EndPoint = new System.Windows.Point(0, 0);
            bottomFade.GradientStops.Add(new GradientStop(panel, 0));
            bottomFade.GradientStops.Add(new GradientStop(transparent, 1));
            _fadeBottom.Fill = bottomFade;

            ApplySlimScrollBarStyle();
            _lockBadge.Visibility = _controller.IsLocked ? Visibility.Visible : Visibility.Collapsed;
            _gripArea.Visibility = (_config.Collapsed || _controller.IsLocked) ? Visibility.Collapsed : Visibility.Visible;
            _headerBorder.Cursor = _controller.IsLocked ? Cursors.Arrow : Cursors.SizeAll;
            if (_vertCapsuleRoot != null) _vertCapsuleRoot.Cursor = _controller.IsLocked ? Cursors.Arrow : Cursors.SizeAll;
            Topmost = _config.Topmost;
            ApplyBackdropEffect();
            UpdateScrollFades();
        }

        public void SyncCollapsedState()
        {
            _suppressSave = true;
            UiFx.StopAnimation(this, HeightProperty);
            UiFx.StopAnimation(this, WidthProperty);
            UiFx.StopAnimation(this, LeftProperty);
            UiFx.StopAnimation(this, TopProperty);
            bool vertical = _config.Collapsed && IsVerticalEdge(_config.CollapseEdge);
            ApplyCollapseVisual(_config.Collapsed, vertical);
            if (_config.Collapsed)
            {
                MinWidth = vertical ? CapsuleSize : 230;
                if (vertical)
                {
                    Width = CapsuleSize;
                    Height = Math.Max(160, _config.Height);
                }
                else
                {
                    Width = Math.Max(230, _config.Width);
                    Height = CapsuleSize;
                }
            }
            else
            {
                MinWidth = 230;
                Width = Math.Max(230, _config.Width);
                Height = Math.Max(160, _config.Height);
                _config.CollapseEdge = 0;
            }
            // 记录当前实际窗口位置（折叠时就是胶囊在屏幕上的位置）
            _config.Left = Left;
            _config.Top = Top;
            UpdateCollapseGlyph();
            _suppressSave = false;
            RefreshTheme();
        }

        /// <summary>切换「普通布局」与「竖向胶囊」视觉，并控制内容区显隐。</summary>
        private void ApplyCollapseVisual(bool collapsed, bool vertical)
        {
            if (collapsed && vertical)
            {
                _bodyGrid.Visibility = Visibility.Collapsed;
                if (_rootBorder.Child != _vertCapsuleRoot) _rootBorder.Child = _vertCapsuleRoot;
                _vertTitleText.Text = _config.Title;
                _vertCountText.Text = _config.Items.Count.ToString();
                _vertCapsuleRoot.ToolTip = "双击展开「" + _config.Title + "」（也可点底部箭头）";
            }
            else
            {
                if (_rootBorder.Child != _normalRoot) _rootBorder.Child = _normalRoot;
                _bodyGrid.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        public void ApplyLayoutSlot(FenceLayout slot)
        {
            if (slot == null) return;
            UiFx.StopAnimation(this, LeftProperty);
            UiFx.StopAnimation(this, TopProperty);
            UiFx.StopAnimation(this, WidthProperty);
            UiFx.StopAnimation(this, HeightProperty);
            _suppressSave = true;
            try
            {
                _config.Collapsed = slot.Collapsed;
                _config.Width = Math.Max(230, slot.Width);
                _config.Height = Math.Max(160, slot.Height);
                Rect expanded = new Rect(slot.Left, slot.Top, _config.Width, _config.Height);
                Rect win;
                if (slot.Collapsed)
                {
                    _config.CollapseEdge = DetectCollapseEdge(expanded);
                    win = ComputeCapsuleRect(expanded, _config.CollapseEdge);
                }
                else
                {
                    _config.CollapseEdge = 0;
                    win = expanded;
                }
                ApplyRectLocal(win);
                _config.Left = win.Left;
                _config.Top = win.Top;
            }
            finally
            {
                _suppressSave = false;
            }
            SyncCollapsedState();
        }

        public void ToggleCollapse()
        {
            if (_collapseAnimating) return;
            bool collapse = !_config.Collapsed;
            Rect cur = new Rect(Left, Top, Width, Height);
            Rect target;
            int edge;
            if (collapse)
            {
                // 展开态 → 胶囊：根据当前贴边情况决定收成横条（贴底向上展开）还是竖条（贴左右侧向展开）
                edge = DetectCollapseEdge(cur);
                target = ComputeCapsuleRect(cur, edge);
            }
            else
            {
                // 胶囊 → 展开：沿贴着的那一侧向外展开
                edge = _config.CollapseEdge;
                target = ComputeExpandedRect(cur, _config.Width, _config.Height, edge);
            }
            _config.Collapsed = collapse;
            _config.CollapseEdge = edge;
            UpdateCollapseGlyph();
            if (collapse) _ignoreMouseClickUntil = DateTime.MinValue;
            else _ignoreMouseClickUntil = DateTime.UtcNow.AddMilliseconds(350);
            if (UiFx.AnimationsEnabled && IsVisible && IsLoaded)
            {
                _collapseAnimating = true;
                _suppressSave = true;
                if (!collapse)
                {
                    // 展开：先切回普通布局，窗口向外撑开时直接露出内容
                    ApplyCollapseVisual(false, false);
                    _bodyGrid.Visibility = Visibility.Visible;
                }
                else if (IsVerticalEdge(edge))
                {
                    // 竖向折叠动画要缩到 44 宽，先把最小宽度放开
                    MinWidth = CapsuleSize;
                }
                Rect t = target;
                UiFx.AnimateDouble(this, LeftProperty, t.Left, 170, null);
                UiFx.AnimateDouble(this, TopProperty, t.Top, 170, null);
                UiFx.AnimateDouble(this, WidthProperty, t.Width, 170, null);
                UiFx.AnimateDouble(this, HeightProperty, t.Height, 170, delegate
                {
                    _collapseAnimating = false;
                    _suppressSave = true;
                    // 停掉动画再落终值，避免 FillBehavior=HoldEnd 把 Width/Height/Left/Top 锁死
                    UiFx.StopAnimation(this, LeftProperty);
                    UiFx.StopAnimation(this, TopProperty);
                    UiFx.StopAnimation(this, WidthProperty);
                    UiFx.StopAnimation(this, HeightProperty);
                    ApplyRectLocal(t);
                    SyncCollapsedState();
                    _controller.ScheduleSave();
                });
            }
            else
            {
                ApplyRectLocal(target);
                SyncCollapsedState();
                _controller.ScheduleSave();
            }
        }

        /// <summary>布局切换时把分区平滑移动/缩放到目标位置，结束后落位并回调。slot 里始终是展开态的几何尺寸。</summary>
        public void ApplyLayoutSlotAnimated(FenceLayout slot, EventHandler completed)
        {
            if (slot == null)
            {
                if (completed != null) completed(null, EventArgs.Empty);
                return;
            }
            if (!UiFx.AnimationsEnabled || !IsVisible || !IsLoaded)
            {
                ApplyLayoutSlot(slot);
                if (completed != null) completed(null, EventArgs.Empty);
                return;
            }
            double ew = Math.Max(230, slot.Width), eh = Math.Max(160, slot.Height);
            Rect expanded = new Rect(slot.Left, slot.Top, ew, eh);
            int edge = 0;
            Rect t;
            if (slot.Collapsed)
            {
                edge = DetectCollapseEdge(expanded);
                t = ComputeCapsuleRect(expanded, edge);
            }
            else t = expanded;

            _suppressSave = true;
            _config.Collapsed = slot.Collapsed;
            _config.CollapseEdge = edge;
            _config.Width = ew;
            _config.Height = eh;
            _config.Left = t.Left;
            _config.Top = t.Top;
            if (!slot.Collapsed)
            {
                ApplyCollapseVisual(false, false);
                _bodyGrid.Visibility = Visibility.Visible;
            }
            else if (IsVerticalEdge(edge))
            {
                MinWidth = CapsuleSize;
            }
            UiFx.AnimateDouble(this, LeftProperty, t.Left, 210, null);
            UiFx.AnimateDouble(this, TopProperty, t.Top, 210, null);
            UiFx.AnimateDouble(this, WidthProperty, t.Width, 210, null);
            UiFx.AnimateDouble(this, HeightProperty, t.Height, 210, delegate
            {
                _suppressSave = true;
                UiFx.StopAnimation(this, LeftProperty);
                UiFx.StopAnimation(this, TopProperty);
                UiFx.StopAnimation(this, WidthProperty);
                UiFx.StopAnimation(this, HeightProperty);
                ApplyRectLocal(t);
                SyncCollapsedState();
                if (completed != null) completed(null, EventArgs.Empty);
            });
        }

        public void RebuildItems()
        {
            RemoveInsertAdorner();
            _itemsPanel.Children.Clear();
            _compactPanel.Children.Clear();
            _cardById.Clear();
            _cardText.Clear();
            _cardWarn.Clear();
            _cardImage.Clear();
            _selectedCard = null;

            int n = _config.Items.Count;
            _countText.Text = n.ToString();
            if (_vertCountText != null) _vertCountText.Text = n.ToString();
            if (_vertTitleText != null) _vertTitleText.Text = _config.Title;
            _emptyHint.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
            _dropText.Text = "松开鼠标，放入「" + _config.Title + "」";
            _scrollViewer.Content = _config.Compact ? (UIElement)_compactPanel : (UIElement)_itemsPanel;

            foreach (ItemConfig item in _config.Items)
            {
                Border card = _config.Compact ? CreateCompactCard(item) : CreateGridCard(item);
                AttachCardEvents(card, item);
                _cardById[item.Id] = card;
                if (_config.Compact) _compactPanel.Children.Add(card);
                else _itemsPanel.Children.Add(card);
            }
        }

        private Border CreateGridCard(ItemConfig item)
        {
            double iconSize = FenceConfig.NormalizeIconSize(_config.IconSize);
            double cardW = GridCardWidth(iconSize), fontSize = GridFontSize(iconSize), textMax = GridTextMaxHeight(iconSize);

            string reason;
            bool valid = Storage.IsItemValid(item, out reason);

            Border card = new Border();
            card.Width = cardW;
            card.Margin = new Thickness(3);
            card.Padding = new Thickness(5, 8, 5, 6);
            card.CornerRadius = new CornerRadius(10);
            card.Background = new SolidColorBrush(Colors.Transparent);
            card.BorderBrush = new SolidColorBrush(Colors.Transparent);
            card.BorderThickness = new Thickness(1);
            card.Cursor = Cursors.Hand;
            card.Tag = item.Id;
            card.ToolTip = GetTooltipText(item, valid, reason);
            card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            card.RenderTransform = new ScaleTransform(1, 1);

            StackPanel sp = new StackPanel();
            Image img = new Image();
            img.Width = iconSize;
            img.Height = iconSize;
            img.Stretch = Stretch.Uniform;
            IconHelper.LoadIconDeferred(img, item.LaunchPath, item.DisplayName, _config.ColorIndex, Dispatcher);
            img.HorizontalAlignment = HorizontalAlignment.Center;
            img.Margin = new Thickness(0, 0, 0, 6);
            img.IsHitTestVisible = false;
            if (!valid) img.Opacity = 0.35;
            sp.Children.Add(img);
            _cardImage[item.Id] = img;

            TextBlock tb = new TextBlock();
            tb.Text = item.DisplayName;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.TextAlignment = TextAlignment.Center;
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
            tb.MaxHeight = textMax;
            tb.FontSize = fontSize;
            tb.Foreground = new SolidColorBrush(InkColor(valid ? (byte)240 : (byte)150));
            tb.IsHitTestVisible = false;
            sp.Children.Add(tb);
            _cardText[item.Id] = tb;

            if (!valid)
            {
                TextBlock warn = new TextBlock();
                warn.Text = "失效";
                warn.FontSize = 10;
                warn.HorizontalAlignment = HorizontalAlignment.Center;
                warn.Margin = new Thickness(0, 2, 0, 0);
                warn.Foreground = new SolidColorBrush(_controller.IsLightTheme ? Color.FromRgb(220, 38, 38) : Color.FromRgb(248, 113, 113));
                warn.IsHitTestVisible = false;
                sp.Children.Add(warn);
                _cardWarn[item.Id] = warn;
            }

            card.Child = sp;
            return card;
        }

        private Border CreateCompactCard(ItemConfig item)
        {
            string reason;
            bool valid = Storage.IsItemValid(item, out reason);

            Border card = new Border();
            card.Margin = new Thickness(4, 2, 4, 2);
            card.Padding = new Thickness(8, 5, 8, 5);
            card.CornerRadius = new CornerRadius(8);
            card.Background = new SolidColorBrush(Colors.Transparent);
            card.BorderBrush = new SolidColorBrush(Colors.Transparent);
            card.BorderThickness = new Thickness(1);
            card.Cursor = Cursors.Hand;
            card.Tag = item.Id;
            card.ToolTip = GetTooltipText(item, valid, reason);

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            double cIcon = CompactIconSize(FenceConfig.NormalizeIconSize(_config.IconSize));
            Image img = new Image();
            img.Width = cIcon;
            img.Height = cIcon;
            img.Stretch = Stretch.Uniform;
            img.VerticalAlignment = VerticalAlignment.Center;
            img.Margin = new Thickness(0, 0, Math.Round(cIcon * 0.4), 0);
            IconHelper.LoadIconDeferred(img, item.LaunchPath, item.DisplayName, _config.ColorIndex, Dispatcher);
            img.IsHitTestVisible = false;
            if (!valid) img.Opacity = 0.35;
            Grid.SetColumn(img, 0);
            g.Children.Add(img);
            _cardImage[item.Id] = img;

            TextBlock tb = new TextBlock();
            tb.Text = valid ? item.DisplayName : item.DisplayName + "（目标失效）";
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
            tb.TextWrapping = TextWrapping.NoWrap;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.FontSize = CompactFontSize(cIcon);
            tb.Foreground = new SolidColorBrush(InkColor(valid ? (byte)240 : (byte)150));
            tb.IsHitTestVisible = false;
            Grid.SetColumn(tb, 1);
            g.Children.Add(tb);
            _cardText[item.Id] = tb;

            card.Child = g;
            return card;
        }

        private void AttachCardEvents(Border card, ItemConfig item)
        {
            ItemConfig current = item;

            card.MouseEnter += delegate
            {
                if (_selectedCard != card)
                {
                    SolidColorBrush accent = IconHelper.GetAccentBrush(_config.ColorIndex);
                    UiFx.TweenBrush(card, Border.BackgroundProperty, _controller.IsLightTheme
                        ? Color.FromArgb(18, 20, 30, 48)
                        : Color.FromArgb(26, 255, 255, 255), 90);
                    UiFx.TweenBrush(card, Border.BorderBrushProperty,
                        Color.FromArgb(70, accent.Color.R, accent.Color.G, accent.Color.B), 90);
                    if (!_config.Compact) TweenCardScale(card, 1.04);
                }
            };
            card.MouseLeave += delegate
            {
                if (_selectedCard != card)
                {
                    UiFx.TweenBrush(card, Border.BackgroundProperty, Colors.Transparent, 120);
                    UiFx.TweenBrush(card, Border.BorderBrushProperty, Colors.Transparent, 120);
                    if (!_config.Compact) TweenCardScale(card, 1.0);
                }
            };
            card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                SelectCard(card);
                if (e.ClickCount >= 2)
                {
                    _dragStart = null;
                    // 刚展开分区时的连击不触发启动，避免双击胶囊按钮误开应用
                    if (DateTime.UtcNow < _ignoreMouseClickUntil) { e.Handled = true; return; }
                    LaunchItem(current);
                }
                else
                {
                    _dragStart = e.GetPosition(this);
                    _dragItemId = current.Id;
                }
                e.Handled = true;
            };
            card.MouseLeftButtonUp += delegate { _dragStart = null; };
            card.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    _dragStart = null;
                    return;
                }
                if (_dragStart.HasValue && !string.IsNullOrEmpty(_dragItemId))
                {
                    System.Windows.Point pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _dragStart.Value.X) > 9 || Math.Abs(pos.Y - _dragStart.Value.Y) > 9)
                    {
                        string id = _dragItemId;
                        _dragStart = null;
                        _dragItemId = null;
                        RemoveInsertAdorner();
                        DataObject data = new DataObject();
                        data.SetData(MoveFormat, _config.Id + "|" + id);
                        DragDrop.DoDragDrop(card, data, DragDropEffects.Move);
                        RemoveInsertAdorner();
                    }
                }
            };
            card.MouseRightButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                SelectCard(card);
                ContextMenu menu = BuildItemMenu(current);
                menu.PlacementTarget = card;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
                e.Handled = true;
            };
        }

        private string GetTooltipText(ItemConfig item, bool valid, string reason)
        {
            if (!valid)
                return "目标已失效：" + reason + "\n右键选择「重新定位目标」修复，或从格子移除。";
            string path = !string.IsNullOrEmpty(item.OriginalPath) ? item.OriginalPath : item.LaunchPath;
            return path + "\n双击打开；左键拖动可排序或移到其他分区；右键更多操作。";
        }

        private void TweenCardScale(Border card, double scale)
        {
            ScaleTransform st = card.RenderTransform as ScaleTransform;
            if (st == null) { st = new ScaleTransform(1, 1); card.RenderTransform = st; }
            UiFx.AnimateDouble(st, ScaleTransform.ScaleXProperty, scale, 110, null);
            UiFx.AnimateDouble(st, ScaleTransform.ScaleYProperty, scale, 110, null);
        }

        private void SelectCard(Border card)
        {
            if (_selectedCard != null)
            {
                _selectedCard.Effect = null;
                UiFx.TweenBrush(_selectedCard, Border.BackgroundProperty, Colors.Transparent, 120);
                UiFx.TweenBrush(_selectedCard, Border.BorderBrushProperty, Colors.Transparent, 120);
                TweenCardScale(_selectedCard, 1.0);
            }
            _selectedCard = card;
            if (card != null)
            {
                SolidColorBrush accent = IconHelper.GetAccentBrush(_config.ColorIndex);
                Color a = accent.Color;
                LinearGradientBrush bg = new LinearGradientBrush();
                bg.StartPoint = new System.Windows.Point(0, 0);
                bg.EndPoint = new System.Windows.Point(0, 1);
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(64, a.R, a.G, a.B), 0));
                bg.GradientStops.Add(new GradientStop(Color.FromArgb(30, a.R, a.G, a.B), 1));
                card.Background = bg;
                card.BorderBrush = accent;
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = a,
                    BlurRadius = 14,
                    ShadowDepth = 0,
                    Opacity = 0.45
                };
            }
        }

        /// <summary>主题/透明度变化时只刷新现有卡片的文字与状态，不重建图标，保证流畅。</summary>
        public void UpdateItemTheme()
        {
            foreach (ItemConfig item in _config.Items)
            {
                string reason;
                bool valid = Storage.IsItemValid(item, out reason);
                TextBlock tb;
                if (_cardText.TryGetValue(item.Id, out tb))
                {
                    UiFx.TweenBrush(tb, TextBlock.ForegroundProperty, InkColor(valid ? (byte)240 : (byte)150), 180);
                    if (_config.Compact) tb.Text = valid ? item.DisplayName : item.DisplayName + "（目标失效）";
                }
                TextBlock warn;
                if (_cardWarn.TryGetValue(item.Id, out warn))
                    UiFx.TweenBrush(warn, TextBlock.ForegroundProperty,
                        _controller.IsLightTheme ? Color.FromRgb(220, 38, 38) : Color.FromRgb(248, 113, 113), 180);
                Image img;
                if (_cardImage.TryGetValue(item.Id, out img)) img.Opacity = valid ? 1.0 : 0.35;
                Border card;
                if (_cardById.TryGetValue(item.Id, out card)) card.ToolTip = GetTooltipText(item, valid, reason);
            }
            if (_selectedCard != null) SelectCard(_selectedCard);
        }

        private ContextMenu BuildItemMenu(ItemConfig item)
        {
            ContextMenu menu = new ContextMenu();
            menu.FontFamily = new FontFamily("Microsoft YaHei UI");
            menu.FontSize = 13;
            UiFx.EnsureMenuOnTop(menu);

            string reason;
            bool valid = Storage.IsItemValid(item, out reason);

            MenuItem open = new MenuItem { Header = "打开", FontWeight = FontWeights.SemiBold };
            open.Click += delegate { LaunchItem(item); };
            menu.Items.Add(open);

            MenuItem openLoc = new MenuItem { Header = "打开所在位置" };
            openLoc.Click += delegate { OpenItemLocation(item); };
            menu.Items.Add(openLoc);

            menu.Items.Add(new Separator());

            if (!valid)
            {
                MenuItem fix = new MenuItem { Header = "重新定位目标（修复失效图标）…", FontWeight = FontWeights.SemiBold };
                fix.Click += delegate { RelocateItem(item); };
                menu.Items.Add(fix);
            }

            MenuItem sendDesk = new MenuItem { Header = "在桌面创建快捷方式" };
            sendDesk.IsEnabled = valid;
            sendDesk.Click += delegate { CreateDesktopShortcutForItem(item); };
            menu.Items.Add(sendDesk);

            if (valid)
            {
                MenuItem relocate = new MenuItem { Header = "重新定位目标…" };
                relocate.Click += delegate { RelocateItem(item); };
                menu.Items.Add(relocate);
            }

            menu.Items.Add(new Separator());

            MenuItem moveTo = new MenuItem { Header = "移动到分区" };
            foreach (FenceConfig other in _controller.GetFences())
            {
                if (other.Id == _config.Id) continue;
                FenceConfig target = other;
                MenuItem mi = new MenuItem { Header = target.Title };
                mi.Click += delegate { _controller.MoveItemBetweenFences(_config, target, item); };
                moveTo.Items.Add(mi);
            }
            if (moveTo.Items.Count == 0) moveTo.IsEnabled = false;
            menu.Items.Add(moveTo);

            MenuItem rename = new MenuItem { Header = "修改显示名称…" };
            rename.Click += delegate
            {
                string newName = InputDialog.Show("修改显示名称", "只修改格子里的显示名称，不影响原文件：", item.DisplayName, this);
                if (!string.IsNullOrWhiteSpace(newName))
                {
                    item.DisplayName = newName;
                    RebuildItems();
                    _controller.ScheduleSave();
                }
            };
            menu.Items.Add(rename);

            menu.Items.Add(new Separator());

            MenuItem remove = new MenuItem { Header = "从格子移除（不删除原文件）" };
            remove.Click += delegate { RemoveItem(item); };
            menu.Items.Add(remove);

            return menu;
        }

        private void LaunchItem(ItemConfig item)
        {
            string reason;
            if (!Storage.IsItemValid(item, out reason))
            {
                MessageBoxResult r = MessageBox.Show(this,
                    "无法打开「" + item.DisplayName + "」：\r\n" + reason +
                    "\r\n\r\n是否现在选择一个新位置来重新定位它？",
                    "桌面格子", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r == MessageBoxResult.Yes) RelocateItem(item);
                return;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(item.LaunchPath);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开「" + item.DisplayName + "」：\r\n" + ex.Message,
                    "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenItemLocation(ItemConfig item)
        {
            try
            {
                string path = item.OriginalPath;
                if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path)))
                {
                    if (item.LaunchPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        string resolved = Storage.ResolveShortcutTarget(item.LaunchPath);
                        if (!string.IsNullOrEmpty(resolved)) path = resolved;
                    }
                }
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + path + "\"");
                else
                    Process.Start(Storage.LinksDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开所在位置失败：" + ex.Message, "桌面格子");
            }
        }

        private void RelocateItem(ItemConfig item)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "重新定位「" + item.DisplayName + "」的目标（选择软件、文件或快捷方式）";
            dlg.Filter = "应用程序 (*.exe)|*.exe|快捷方式 (*.lnk;*.url)|*.lnk;*.url|所有文件 (*.*)|*.*";
            dlg.Multiselect = false;
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                ItemConfig fresh = Storage.ImportPath(dlg.FileName);
                if (fresh == null) return;
                Storage.RemoveManagedFile(item);
                item.LaunchPath = fresh.LaunchPath;
                item.OriginalPath = fresh.OriginalPath;
                RebuildItems();
                _controller.ScheduleSave();
                _controller.ShowToast("已重新定位「" + item.DisplayName + "」");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "重新定位失败：" + ex.Message, "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CreateDesktopShortcutForItem(ItemConfig item)
        {
            string error;
            string created = Storage.CreateDesktopShortcut(item, out error);
            if (!string.IsNullOrEmpty(created))
                _controller.ShowToast("已在桌面创建快捷方式：" + System.IO.Path.GetFileName(created));
            else
                MessageBox.Show(this, "无法创建桌面快捷方式：" + (error ?? "未知错误"), "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        public void RemoveItem(ItemConfig item)
        {
            int index = _config.Items.IndexOf(item);
            if (index < 0) return;
            _config.Items.RemoveAt(index);
            // 保留快捷方式副本以支持撤销；退出后由孤儿文件清理回收
            _controller.PushRemoveItemUndo(_config, index, item);
            RebuildItems();
            _controller.ScheduleSave();
            _controller.ShowToast("已从「" + _config.Title + "」移除「" + item.DisplayName + "」（原文件未受影响）", true);
        }

        private void RemoveSelected()
        {
            if (_selectedCard == null) return;
            string id = _selectedCard.Tag as string;
            ItemConfig found = _config.Items.FirstOrDefault(delegate(ItemConfig x) { return x.Id == id; });
            if (found != null) RemoveItem(found);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                _controller.Undo();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter && _selectedCard != null)
            {
                string id = _selectedCard.Tag as string;
                ItemConfig found = _config.Items.FirstOrDefault(delegate(ItemConfig x) { return x.Id == id; });
                if (found != null) LaunchItem(found);
                e.Handled = true;
            }
        }

        private void AddFilesDialog()
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "选择要放入「" + _config.Title + "」的项目（可多选）";
            dlg.Multiselect = true;
            dlg.Filter = "快捷方式 (*.lnk;*.url)|*.lnk;*.url|应用程序 (*.exe)|*.exe|所有文件 (*.*)|*.*";
            if (dlg.ShowDialog(this) == true)
                _controller.AddPathsToFence(this, dlg.FileNames);
        }

        private void AddFolderDialog()
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择要放入「" + _config.Title + "」的文件夹";
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                    _controller.AddPathsToFence(this, new string[] { dlg.SelectedPath });
            }
        }

        private void RenameFenceDialog()
        {
            string name = InputDialog.Show("重命名分区", "请输入分区名称：", _config.Title, this);
            if (!string.IsNullOrWhiteSpace(name))
            {
                _config.Title = name;
                _titleText.Text = name;
                RebuildItems();
                _controller.ScheduleSave();
            }
        }

        public void BeginRenameDialog()
        {
            if (!IsVisible) return;
            RenameFenceDialog();
        }

        private void DeleteFenceConfirm()
        {
            MessageBoxResult r = MessageBox.Show(this,
                "确定删除分区「" + _config.Title + "」吗？\r\n\r\n只会删除这个格子，不会删除你的任何原文件或原桌面图标。",
                "删除分区", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes) _controller.DeleteFence(this);
        }

        private void OnHeaderMouseLeftDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                // 刚展开的一瞬间（例如双击竖向胶囊的展开按钮），忽略紧随其后的第二次点击
                if (DateTime.UtcNow < _ignoreMouseClickUntil) { e.Handled = true; return; }
                ToggleCollapse();
                e.Handled = true;
                return;
            }
            if (_controller.IsLocked && (Keyboard.Modifiers & ModifierKeys.Alt) == 0) return;
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void OnHeaderRightClick(object sender, MouseButtonEventArgs e)
        {
            OpenHeaderMenu();
            e.Handled = true;
        }

        private void OnGripDown(object sender, MouseButtonEventArgs e)
        {
            if (_config.Collapsed || _controller.IsLocked) return;
            // 防御：若窗口上仍有未清掉的尺寸动画（如折叠/展开动画），先停掉，保证拖拽能真正改到宽高
            UiFx.StopAnimation(this, WidthProperty);
            UiFx.StopAnimation(this, HeightProperty);
            UiFx.StopAnimation(this, LeftProperty);
            UiFx.StopAnimation(this, TopProperty);
            _resizing = true;
            _preResizeRect = new Rect(Left, Top, Width, Height);
            System.Windows.Point p = GetCursorDip();
            _resizeStartMouse = p;
            _resizeStartW = Width;
            _resizeStartH = Height;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
        }

        private void OnGripMove(object sender, MouseEventArgs e)
        {
            if (!_resizing) return;
            System.Windows.Point p = GetCursorDip();
            double w = Math.Max(230, Math.Min(1200, _resizeStartW + (p.X - _resizeStartMouse.X)));
            double h = Math.Max(160, Math.Min(900, _resizeStartH + (p.Y - _resizeStartMouse.Y)));
            List<GuideLine> guides = new List<GuideLine>();
            if (_controller.SnapEnabled && !_controller.IsLocked)
            {
                Rect work = GetWindowWorkAreaDip();
                List<Rect> others = _controller.GetOtherFenceRects(this);
                GuideLine gx, gy;
                w = SnapHelper.SnapResizeWidthGuided(Left, w, others, work, SnapHelper.DefaultThreshold, 230, out gx);
                h = SnapHelper.SnapResizeHeightGuided(Top, h, others, work, SnapHelper.DefaultThreshold, 160, out gy);
                w = Math.Max(230, Math.Min(1200, w));
                h = Math.Max(160, Math.Min(900, h));
                if (gx != null) guides.Add(gx);
                if (gy != null) guides.Add(gy);
            }
            Width = w;
            Height = h;
            _config.Width = w;
            _config.Height = h;
            string tag = (int)Math.Round(w) + " × " + (int)Math.Round(h);
            _controller.ShowSnapGuides(guides, tag, new Rect(Left, Top, w, h));
        }

        private void OnGripUp(object sender, MouseButtonEventArgs e)
        {
            if (!_resizing) return;
            _resizing = false;
            ((UIElement)sender).ReleaseMouseCapture();
            _controller.HideSnapGuides();
            Rect now = new Rect(Left, Top, Width, Height);
            if (Math.Abs(now.Width - _preResizeRect.Width) > 0.5 || Math.Abs(now.Height - _preResizeRect.Height) > 0.5)
            {
                _controller.PushFenceResizeUndo(this, _preResizeRect, now);
                _controller.ClearActiveLayout();
            }
            _controller.ScheduleSave();
            UpdateCollapseGlyph();
            e.Handled = true;
        }

        private System.Windows.Point GetCursorDip()
        {
            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            PresentationSource ps = PresentationSource.FromVisual(this);
            if (ps != null && ps.CompositionTarget != null)
            {
                Matrix m = ps.CompositionTarget.TransformFromDevice;
                return m.Transform(new System.Windows.Point(pt.X, pt.Y));
            }
            return new System.Windows.Point(pt.X, pt.Y);
        }

        // ---------------- 拖放：文件导入 + 分区内排序 + 跨区移动 ----------------

        private bool IsFileDrop(DragEventArgs e)
        {
            return e.Data.GetDataPresent(DataFormats.FileDrop);
        }

        private void OnDragEnter(object sender, DragEventArgs e) { UpdateDragVisual(e); }
        private void OnDragOver(object sender, DragEventArgs e) { UpdateDragVisual(e); }

        private void UpdateDragVisual(DragEventArgs e)
        {
            string payload = e.Data.GetDataPresent(MoveFormat) ? e.Data.GetData(MoveFormat) as string : null;
            bool internalMove = !string.IsNullOrEmpty(payload);
            if (internalMove) e.Effects = DragDropEffects.Move;
            else if (IsFileDrop(e)) e.Effects = DragDropEffects.Copy;
            else e.Effects = DragDropEffects.None;

            bool ok = internalMove || IsFileDrop(e);
            _dropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            SolidColorBrush accent = IconHelper.GetAccentBrush(_config.ColorIndex);
            _dropOverlay.BorderBrush = accent;

            if (ok && internalMove)
            {
                _lastDragViewerPoint = e.GetPosition(_scrollViewer);
                UIElement panel = _config.Compact ? (UIElement)_compactPanel : (UIElement)_itemsPanel;
                int idx = ComputeInsertIndex(e.GetPosition(panel));
                UpdateInsertAdorner(idx);
                StartAutoScroll();
            }
            else
            {
                RemoveInsertAdorner();
                StopAutoScroll();
            }
            e.Handled = true;
        }

        private void StartAutoScroll()
        {
            if (_autoScrollTimer == null)
            {
                _autoScrollTimer = new System.Windows.Threading.DispatcherTimer();
                _autoScrollTimer.Interval = TimeSpan.FromMilliseconds(30);
                _autoScrollTimer.Tick += delegate { AutoScrollTick(); };
            }
            if (!_autoScrollTimer.IsEnabled) _autoScrollTimer.Start();
        }

        private void StopAutoScroll()
        {
            if (_autoScrollTimer != null) _autoScrollTimer.Stop();
        }

        private void AutoScrollTick()
        {
            if (_scrollViewer.ScrollableHeight <= 0) return;
            double y = _lastDragViewerPoint.Y;
            double h = _scrollViewer.ActualHeight;
            const double edge = 30;
            double dy = 0;
            if (y < edge) dy = -(edge - y) * 0.5;
            else if (y > h - edge) dy = (y - (h - edge)) * 0.5;
            if (Math.Abs(dy) < 0.5) return;
            _smooth.Nudge(dy);
            UIElement panel = _config.Compact ? (UIElement)_compactPanel : (UIElement)_itemsPanel;
            try
            {
                System.Windows.Point pt = _scrollViewer.TranslatePoint(_lastDragViewerPoint, panel);
                UpdateInsertAdorner(ComputeInsertIndex(pt));
            }
            catch { }
        }

        private int ComputeInsertIndex(System.Windows.Point pt)
        {
            List<ItemConfig> items = _config.Items;
            if (items.Count == 0) return 0;
            UIElement panel = _config.Compact ? (UIElement)_compactPanel : (UIElement)_itemsPanel;
            int index = items.Count;

            for (int i = 0; i < items.Count; i++)
            {
                Border card;
                if (!_cardById.TryGetValue(items[i].Id, out card)) continue;
                System.Windows.Point tl = card.TranslatePoint(new System.Windows.Point(0, 0), panel);
                double w = card.ActualWidth;
                double h = card.ActualHeight;
                if (h <= 0) h = 1;

                if (pt.Y < tl.Y) return i;
                if (pt.Y <= tl.Y + h)
                {
                    if (_config.Compact)
                    {
                        if (pt.Y < tl.Y + h / 2.0) return i;
                        index = i + 1;
                    }
                    else
                    {
                        if (pt.X < tl.X + w / 2.0) return i;
                        index = i + 1;
                    }
                }
            }
            return index;
        }

        private void UpdateInsertAdorner(int index)
        {
            List<ItemConfig> items = _config.Items;
            if (items.Count == 0) { RemoveInsertAdorner(); return; }

            Border target;
            bool after;
            if (index >= items.Count)
            {
                target = GetCard(items[items.Count - 1].Id);
                after = true;
            }
            else
            {
                target = GetCard(items[Math.Max(0, index)].Id);
                after = false;
            }
            if (target == null) { RemoveInsertAdorner(); return; }

            if (_insertAdorner != null && _insertAdornerCard == target && _insertAdorner.After == after)
            {
                _insertAdorner.InvalidateVisual();
                return;
            }
            RemoveInsertAdorner();

            AdornerLayer layer = AdornerLayer.GetAdornerLayer(target);
            if (layer == null) return;
            try
            {
                _insertAdorner = new InsertionAdorner(target, !_config.Compact, after, IconHelper.GetAccentBrush(_config.ColorIndex));
                _insertAdornerCard = target;
                layer.Add(_insertAdorner);
            }
            catch { _insertAdorner = null; _insertAdornerCard = null; }
        }

        private Border GetCard(string id)
        {
            Border b;
            if (_cardById.TryGetValue(id, out b)) return b;
            return null;
        }

        private void RemoveInsertAdorner()
        {
            if (_insertAdorner != null)
            {
                try
                {
                    AdornerLayer layer = AdornerLayer.GetAdornerLayer(_insertAdorner.AdornedElement);
                    if (layer != null) layer.Remove(_insertAdorner);
                }
                catch { }
                _insertAdorner = null;
                _insertAdornerCard = null;
            }
        }

        private void OnDragLeave(object sender, DragEventArgs e)
        {
            _dropOverlay.Visibility = Visibility.Collapsed;
            RemoveInsertAdorner();
            StopAutoScroll();
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            _dropOverlay.Visibility = Visibility.Collapsed;
            StopAutoScroll();

            if (e.Data.GetDataPresent(MoveFormat))
            {
                string payload = e.Data.GetData(MoveFormat) as string;
                UIElement panel = _config.Compact ? (UIElement)_compactPanel : (UIElement)_itemsPanel;
                int insertIndex = ComputeInsertIndex(e.GetPosition(panel));
                RemoveInsertAdorner();
                if (!string.IsNullOrEmpty(payload))
                {
                    string[] parts = payload.Split('|');
                    if (parts.Length == 2)
                    {
                        if (parts[0] == _config.Id)
                        {
                            ReorderItem(parts[1], insertIndex);
                            e.Effects = DragDropEffects.Move;
                        }
                        else
                        {
                            _controller.ReceiveMovedItem(parts[0], parts[1], this, insertIndex);
                            e.Effects = DragDropEffects.Move;
                        }
                    }
                    else
                    {
                        e.Effects = DragDropEffects.None;
                    }
                }
                e.Handled = true;
                return;
            }

            RemoveInsertAdorner();
            if (IsFileDrop(e))
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                // 明确设为 Copy，确保桌面原快捷方式不会被系统移动或删除
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                if (files != null && files.Length > 0)
                    _controller.AddPathsToFence(this, files);
            }
        }

        private void ReorderItem(string itemId, int insertIndex)
        {
            int oldIndex = _config.Items.FindIndex(delegate(ItemConfig x) { return x.Id == itemId; });
            if (oldIndex < 0) return;
            ItemConfig item = _config.Items[oldIndex];
            int target = Math.Max(0, Math.Min(insertIndex, _config.Items.Count));
            _config.Items.RemoveAt(oldIndex);
            if (target > oldIndex) target--;
            target = Math.Max(0, Math.Min(target, _config.Items.Count));
            _config.Items.Insert(target, item);
            _controller.PushReorderUndo(_config.Id, itemId, oldIndex, target);
            RebuildItems();
            _controller.ScheduleSave();
        }

        // ---------------- 桌面层定位与全屏隐藏辅助 ----------------

        public bool IsOnMonitor(IntPtr hmon)
        {
            if (hmon == IntPtr.Zero) return false;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;
            IntPtr winMon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            return winMon == hmon;
        }

        public bool IsNativeTopmost
        {
            get
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return false;
                return (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) != 0;
            }
        }

        public void ShowWithFade()
        {
            _fadeHiding = false;
            if (!IsVisible)
            {
                // 淡入淡出作用于内容层而不是窗口 Opacity：分层窗口会让 DWM 毛玻璃与原生圆角失效
                _layoutGrid.Opacity = 0;
                Show();
            }
            RaiseAboveDesktop();
            UiFx.AnimateDouble(_layoutGrid, UIElement.OpacityProperty, 1, 170, null);
        }

        public void HideWithFade()
        {
            if (!IsVisible) return;
            _fadeHiding = true;
            UiFx.AnimateDouble(_layoutGrid, UIElement.OpacityProperty, 0, 140, delegate
            {
                if (!_fadeHiding) return;
                _fadeHiding = false;
                Hide();
                _layoutGrid.Opacity = 1;
            });
        }

        /// <summary>立即取消显隐过渡（全屏自动隐藏等需要即时生效的场景）。</summary>
        public void CancelFades()
        {
            _fadeHiding = false;
            UiFx.StopAnimation(_layoutGrid, UIElement.OpacityProperty);
            _layoutGrid.Opacity = 1;
        }

        public void RaiseAboveDesktop()
        {
            if (!IsVisible) Show();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            IntPtr after;
            // 在 Windows 11 上，Win+D 后 Progman 会被提到普通窗口之上；
            // 桌面模式下分区需要临时处于 topmost 层，才能真正显示在桌面图标上方。
            if (_config.Topmost || _controller.IsDesktopMode) after = NativeMethods.HWND_TOPMOST;
            else if (_controller.AllowFenceAboveApps) after = NativeMethods.HWND_TOP;
            else after = NativeMethods.HWND_BOTTOM;
            NativeMethods.SetWindowPos(hwnd, after, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        public void LowerToBottom()
        {
            if (_config.Topmost) return;
            if (!IsVisible) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        public void BringAboveDesktop()
        {
            RaiseAboveDesktop();
        }
    }
}