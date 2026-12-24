using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeskGrid
{
    public class AppController
    {
        private readonly List<FenceWindow> _windows = new List<FenceWindow>();
        private readonly HashSet<FenceWindow> _autoHiddenWindows = new HashSet<FenceWindow>();
        private AppConfig _config;
        private System.Windows.Forms.NotifyIcon _tray;
        private System.Windows.Forms.ContextMenuStrip _trayMenu;
        private System.Windows.Forms.ToolStripMenuItem _trayToggleItem;
        private System.Windows.Forms.ToolStripMenuItem _trayLockItem;
        private System.Windows.Forms.ToolStripMenuItem _trayAutoHideFullscreenItem;
        private System.Windows.Forms.ToolStripMenuItem _trayStartupItem;
        private System.Windows.Forms.ToolStripMenuItem _trayThemeDark;
        private System.Windows.Forms.ToolStripMenuItem _trayThemeLight;
        private System.Windows.Forms.ToolStripMenuItem _trayThemeSystem;
        private System.Windows.Forms.ToolStripMenuItem _trayBlurItem;
        private System.Windows.Forms.ToolStripMenuItem _trayGlassLight;
        private System.Windows.Forms.ToolStripMenuItem _trayGlassMedium;
        private System.Windows.Forms.ToolStripMenuItem _trayGlassStrong;
        private System.Windows.Forms.ToolStripMenuItem _traySnapItem;
        private System.Windows.Forms.ToolStripMenuItem _trayUndoItem;
        private System.Windows.Forms.ToolStripMenuItem _trayLayoutMenu;
        private System.Windows.Forms.ToolStripMenuItem _trayLayoutSwitch;
        private System.Windows.Forms.ToolStripMenuItem _trayLayoutUpdate;
        private System.Windows.Forms.ToolStripMenuItem _trayLayoutDelete;
        private readonly List<KeyValuePair<int, System.Windows.Forms.ToolStripMenuItem>> _trayOpacityItems =
            new List<KeyValuePair<int, System.Windows.Forms.ToolStripMenuItem>>();
        private DispatcherTimer _saveTimer;
        private DispatcherTimer _fullscreenTimer;
        private DispatcherTimer _displayChangeTimer;
        private DispatcherTimer _desktopRaiseTimer;
        private HwndSource _hotkeySource;
        private const int HotkeyId = 0x4752;
        private bool _hidden = false;
        private bool _exiting = false;
        private Icon _appIcon;
        private uint _ownPid;
        private bool _desktopMode = false;
        private DateTime _allowTopUntil = DateTime.MinValue;
        private IntPtr _fullscreenMonitor = IntPtr.Zero;
        private IntPtr _winEventHook = IntPtr.Zero;
        private NativeMethods.WinEventDelegate _winEventDelegate;
        private SnapGuideOverlay _guideOverlay;
        private readonly List<UndoAction> _undo = new List<UndoAction>();
        private const int UndoLimit = 30;

        public bool IsLocked { get { return _config != null && _config.Locked; } }
        public bool IsDesktopMode { get { return _desktopMode; } }
        public bool AllowFenceAboveApps
        {
            get { return _allowTopUntil != DateTime.MinValue && DateTime.UtcNow < _allowTopUntil; }
        }
        public bool IsFullscreenAutoHideEnabled
        {
            get { return _config == null ? true : (_config.FullscreenAutoHide ?? true); }
        }
        public bool SnapEnabled
        {
            get { return _config == null ? true : (_config.SnapEnabled ?? true); }
        }
        public bool IsFrostedGlassEnabled
        {
            get { return _config == null ? true : (_config.FrostedGlass ?? true); }
        }
        public int ThemeMode
        {
            get
            {
                if (_config == null) return 0;
                return Math.Max(0, Math.Min(2, _config.ThemeMode));
            }
        }
        public int OpacityPercent
        {
            get
            {
                int p = _config == null ? 85 : _config.OpacityPercent;
                if (p <= 0) p = 85;
                return Math.Max(45, Math.Min(100, p));
            }
        }
        public bool IsLightTheme
        {
            get
            {
                int mode = ThemeMode;
                if (mode == 1) return true;
                if (mode == 2) return ReadSystemUsesLightTheme();
                return false;
            }
        }
        public int GlassLevel
        {
            get
            {
                int lvl = _config == null ? 1 : _config.GlassLevel;
                return Math.Max(0, Math.Min(2, lvl));
            }
        }
        public string ActiveLayoutName
        {
            get { return _config == null ? null : _config.ActiveLayout; }
        }

        private static bool ReadSystemUsesLightTheme()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key == null) return false;
                    object val = key.GetValue("AppsUseLightTheme");
                    if (val is int) return (int)val != 0;
                    int parsed;
                    if (val != null && int.TryParse(val.ToString(), out parsed)) return parsed != 0;
                }
            }
            catch { }
            return false;
        }

        public void Start()
        {
            _ownPid = (uint)Process.GetCurrentProcess().Id;
            _config = Storage.LoadConfig();
            if (_config == null)
            {
                _config = CreateDefaultConfig();
                Storage.SaveConfig(_config);
            }
            ClampAllToScreen();
            Storage.PurgeOrphanLinks(_config);

            InitializeDesktopMode();

            _saveTimer = new DispatcherTimer();
            _saveTimer.Interval = TimeSpan.FromMilliseconds(700);
            _saveTimer.Tick += delegate(object s, EventArgs e) { _saveTimer.Stop(); SaveNow(); };

            foreach (FenceConfig fc in _config.Fences.ToList())
            {
                FenceWindow w = new FenceWindow(fc, this);
                _windows.Add(w);
                w.Show();
            }

            // 启动时短暂可见，随后自动沉到普通窗口之下（桌面层）
            _allowTopUntil = DateTime.UtcNow.AddSeconds(4);
            foreach (FenceWindow w in _windows) w.RaiseAboveDesktop();

            SetupTray();
            SetupHotkey();
            SetupWinEventHook();
            SetupFullscreenWatcher();
            SetupDisplayWatcher();
            System.Windows.Application.Current.DispatcherUnhandledException += OnDispatcherException;
        }

        private void InitializeDesktopMode()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) { _desktopMode = true; return; }
            if (NativeMethods.IsOwnProcessWindow(fg, _ownPid)) { _desktopMode = true; return; }
            _desktopMode = NativeMethods.IsDesktopWindowClass(fg);
        }

        private AppConfig CreateDefaultConfig()
        {
            AppConfig cfg = new AppConfig();
            Rect wa = SystemParameters.WorkArea;
            double fw = 340, fh = 300, gap = 24;
            double totalW = 3 * fw + 2 * gap;
            double startX = Math.Max(wa.Left + 24, Math.Min(wa.Left + 180, (wa.Width - totalW) / 2.0));
            if (wa.Width < 1100)
            {
                fw = Math.Min(340, wa.Width - 120);
            }

            string[] titles = new string[] { "常用软件", "办公效率", "影音游戏" };
            int[] colors = new int[] { 0, 1, 3 };
            for (int i = 0; i < 3; i++)
            {
                FenceConfig f = new FenceConfig();
                f.Title = titles[i];
                f.ColorIndex = colors[i];
                f.Width = fw;
                f.Height = fh;
                f.Left = startX + i * (fw + gap);
                f.Top = wa.Top + 64 + (wa.Width < 1100 ? i * 24 : 0);
                cfg.Fences.Add(f);
            }

            // 首次启动时复制一份桌面快捷方式到「常用软件」，原桌面图标完全不动
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desktop))
            {
                string[] lnks = Directory.GetFiles(desktop, "*.lnk").OrderBy(delegate(string p) { return p; }).Take(20).ToArray();
                foreach (string lnk in lnks)
                {
                    try
                    {
                        ItemConfig item = Storage.ImportPath(lnk);
                        if (item != null) cfg.Fences[0].Items.Add(item);
                    }
                    catch { }
                }
            }
            return cfg;
        }

        private void ClampAllToScreen()
        {
            Rect vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            Rect wa = SystemParameters.WorkArea;
            int index = 0;
            foreach (FenceConfig f in _config.Fences)
            {
                // 折叠后是胶囊：贴右侧的竖向胶囊只有 44 宽、贴底的横向胶囊只有 44 高，
                // 判断“是否跑出屏幕”要按胶囊的实际尺寸，不能用展开尺寸
                bool vert = f.Collapsed && (f.CollapseEdge == 2 || f.CollapseEdge == 3);
                double effW = f.Collapsed ? (vert ? FenceWindow.CapsuleSize : Math.Max(230, f.Width)) : Math.Max(230, f.Width);
                double effH = f.Collapsed ? (vert ? Math.Max(160, f.Height) : FenceWindow.CapsuleSize) : Math.Max(160, f.Height);
                bool outside = f.Left < vs.Left - 40 || f.Top < vs.Top - 10 ||
                               f.Left > vs.Right - Math.Min(60.0, effW) || f.Top > vs.Bottom - Math.Min(50.0, effH);
                if (outside)
                {
                    f.Left = wa.Left + 40 + (index % 5) * 32;
                    f.Top = wa.Top + 40 + (index % 5) * 32;
                    index++;
                }
                if (f.Width > vs.Width) f.Width = Math.Max(230, vs.Width - 40);
                if (f.Height > vs.Height - 20) f.Height = Math.Max(160, vs.Height - 64);
            }
        }

        // ---------------- 托盘 ----------------

        private void SetupTray()
        {
            _appIcon = IconHelper.CreateAppDrawingIcon();
            _trayMenu = new System.Windows.Forms.ContextMenuStrip();
            _trayMenu.Font = new Font("Microsoft YaHei UI", 9.5f);

            _trayToggleItem = new System.Windows.Forms.ToolStripMenuItem("隐藏所有分区（Ctrl+Alt+G）");
            _trayToggleItem.Click += delegate(object s, EventArgs e) { ToggleVisibility(); };
            _trayMenu.Items.Add(_trayToggleItem);

            _trayUndoItem = new System.Windows.Forms.ToolStripMenuItem("撤销上一步操作（Ctrl+Z）");
            _trayUndoItem.Click += delegate(object s, EventArgs e) { Undo(); };
            _trayMenu.Items.Add(_trayUndoItem);

            System.Windows.Forms.ToolStripMenuItem newItem = new System.Windows.Forms.ToolStripMenuItem("新建分区");
            newItem.Click += delegate(object s, EventArgs e) { CreateNewFence(); };
            _trayMenu.Items.Add(newItem);

            System.Windows.Forms.ToolStripMenuItem importNew = new System.Windows.Forms.ToolStripMenuItem("把未整理的桌面快捷方式放到新分区");
            importNew.Click += delegate(object s, EventArgs e) { ImportDesktopToNewFence(); };
            _trayMenu.Items.Add(importNew);

            System.Windows.Forms.ToolStripMenuItem tileItem = new System.Windows.Forms.ToolStripMenuItem("一键整齐排列所有分区");
            tileItem.Click += delegate(object s, EventArgs e) { TileFences(); };
            _trayMenu.Items.Add(tileItem);

            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            // 外观与主题
            System.Windows.Forms.ToolStripMenuItem appearanceMenu = new System.Windows.Forms.ToolStripMenuItem("外观与主题");
            _trayThemeDark = new System.Windows.Forms.ToolStripMenuItem("深色主题");
            _trayThemeDark.Click += delegate(object s, EventArgs e) { SetThemeMode(0); };
            _trayThemeLight = new System.Windows.Forms.ToolStripMenuItem("浅色主题");
            _trayThemeLight.Click += delegate(object s, EventArgs e) { SetThemeMode(1); };
            _trayThemeSystem = new System.Windows.Forms.ToolStripMenuItem("跟随系统");
            _trayThemeSystem.Click += delegate(object s, EventArgs e) { SetThemeMode(2); };
            appearanceMenu.DropDownItems.Add(_trayThemeDark);
            appearanceMenu.DropDownItems.Add(_trayThemeLight);
            appearanceMenu.DropDownItems.Add(_trayThemeSystem);
            appearanceMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());

            System.Windows.Forms.ToolStripMenuItem trayOpacityMenu = new System.Windows.Forms.ToolStripMenuItem("分区透明度");
            int[] trayOpacityPresets = new int[] { 100, 85, 75, 60, 45 };
            foreach (int preset in trayOpacityPresets)
            {
                int pct = preset;
                System.Windows.Forms.ToolStripMenuItem oi = new System.Windows.Forms.ToolStripMenuItem(GetOpacityLabel(pct));
                oi.Click += delegate(object s, EventArgs e) { SetOpacityPercent(pct); };
                trayOpacityMenu.DropDownItems.Add(oi);
                _trayOpacityItems.Add(new KeyValuePair<int, System.Windows.Forms.ToolStripMenuItem>(pct, oi));
            }
            appearanceMenu.DropDownItems.Add(trayOpacityMenu);
            appearanceMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());

            _trayBlurItem = new System.Windows.Forms.ToolStripMenuItem("毛玻璃背景（亚克力模糊）");
            _trayBlurItem.Click += delegate(object s, EventArgs e) { ToggleFrostedGlass(); };
            appearanceMenu.DropDownItems.Add(_trayBlurItem);

            System.Windows.Forms.ToolStripMenuItem trayGlassMenu = new System.Windows.Forms.ToolStripMenuItem("毛玻璃强度");
            _trayGlassLight = new System.Windows.Forms.ToolStripMenuItem("轻（更实）");
            _trayGlassLight.Click += delegate(object s, EventArgs e) { SetGlassLevel(0); };
            _trayGlassMedium = new System.Windows.Forms.ToolStripMenuItem("中（默认）");
            _trayGlassMedium.Click += delegate(object s, EventArgs e) { SetGlassLevel(1); };
            _trayGlassStrong = new System.Windows.Forms.ToolStripMenuItem("强（更透）");
            _trayGlassStrong.Click += delegate(object s, EventArgs e) { SetGlassLevel(2); };
            trayGlassMenu.DropDownItems.Add(_trayGlassLight);
            trayGlassMenu.DropDownItems.Add(_trayGlassMedium);
            trayGlassMenu.DropDownItems.Add(_trayGlassStrong);
            appearanceMenu.DropDownItems.Add(trayGlassMenu);
            _trayMenu.Items.Add(appearanceMenu);

            // 多套布局
            _trayLayoutMenu = new System.Windows.Forms.ToolStripMenuItem("多套布局");
            System.Windows.Forms.ToolStripMenuItem traySaveLayout = new System.Windows.Forms.ToolStripMenuItem("保存当前布局为新方案…");
            traySaveLayout.Click += delegate(object s, EventArgs e) { SaveLayoutInteractive(GetActiveOrFirstWindow()); };
            _trayLayoutMenu.DropDownItems.Add(traySaveLayout);
            _trayLayoutMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
            _trayLayoutSwitch = new System.Windows.Forms.ToolStripMenuItem("切换布局");
            _trayLayoutUpdate = new System.Windows.Forms.ToolStripMenuItem("用当前排列更新布局");
            _trayLayoutDelete = new System.Windows.Forms.ToolStripMenuItem("删除布局");
            _trayLayoutMenu.DropDownItems.Add(_trayLayoutSwitch);
            _trayLayoutMenu.DropDownItems.Add(_trayLayoutUpdate);
            _trayLayoutMenu.DropDownItems.Add(_trayLayoutDelete);
            _trayMenu.Items.Add(_trayLayoutMenu);

            _traySnapItem = new System.Windows.Forms.ToolStripMenuItem("拖动吸附对齐");
            _traySnapItem.Click += delegate(object s, EventArgs e) { SetSnapEnabled(!SnapEnabled); };
            _trayMenu.Items.Add(_traySnapItem);

            System.Windows.Forms.ToolStripMenuItem exportItem = new System.Windows.Forms.ToolStripMenuItem("导出配置…");
            exportItem.Click += delegate(object s, EventArgs e) { ExportConfigInteractive(GetActiveOrFirstWindow()); };
            _trayMenu.Items.Add(exportItem);

            System.Windows.Forms.ToolStripMenuItem importItem = new System.Windows.Forms.ToolStripMenuItem("导入配置…");
            importItem.Click += delegate(object s, EventArgs e) { ImportConfigInteractive(GetActiveOrFirstWindow()); };
            _trayMenu.Items.Add(importItem);

            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            _trayLockItem = new System.Windows.Forms.ToolStripMenuItem("锁定分区位置");
            _trayLockItem.Click += delegate(object s, EventArgs e) { ToggleLock(); };
            _trayMenu.Items.Add(_trayLockItem);

            _trayAutoHideFullscreenItem = new System.Windows.Forms.ToolStripMenuItem("全屏应用时自动隐藏分区");
            _trayAutoHideFullscreenItem.Click += delegate(object s, EventArgs e)
            {
                SetFullscreenAutoHide(!IsFullscreenAutoHideEnabled);
            };
            _trayMenu.Items.Add(_trayAutoHideFullscreenItem);

            _trayStartupItem = new System.Windows.Forms.ToolStripMenuItem("开机自动启动");
            _trayStartupItem.Click += delegate(object s, EventArgs e)
            {
                bool target = !Storage.IsStartupEnabled();
                Storage.SetStartupEnabled(target);
                _trayStartupItem.Checked = target;
                ShowToast(target ? "已开启开机自动启动" : "已关闭开机自动启动");
            };
            _trayMenu.Items.Add(_trayStartupItem);

            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            System.Windows.Forms.ToolStripMenuItem helpItem = new System.Windows.Forms.ToolStripMenuItem("使用说明");
            helpItem.Click += delegate(object s, EventArgs e) { InputDialog.ShowHelp(GetActiveOrFirstWindow()); };
            _trayMenu.Items.Add(helpItem);

            System.Windows.Forms.ToolStripMenuItem folderItem = new System.Windows.Forms.ToolStripMenuItem("打开数据与配置文件夹");
            folderItem.Click += delegate(object s, EventArgs e)
            {
                Storage.EnsureDirectories();
                Process.Start("explorer.exe", "\"" + Storage.DataRoot + "\"");
            };
            _trayMenu.Items.Add(folderItem);

            System.Windows.Forms.ToolStripMenuItem exitItem = new System.Windows.Forms.ToolStripMenuItem("退出桌面格子");
            exitItem.Click += delegate(object s, EventArgs e) { ExitApplication(); };
            _trayMenu.Items.Add(exitItem);

            _trayMenu.Opening += delegate
            {
                _trayToggleItem.Text = _hidden ? "显示所有分区（Ctrl+Alt+G）" : "隐藏所有分区（Ctrl+Alt+G）";
                _trayLockItem.Checked = IsLocked;
                _trayAutoHideFullscreenItem.Checked = IsFullscreenAutoHideEnabled;
                _trayStartupItem.Checked = Storage.IsStartupEnabled();
                _trayThemeDark.Checked = ThemeMode == 0;
                _trayThemeLight.Checked = ThemeMode == 1;
                _trayThemeSystem.Checked = ThemeMode == 2;
                _trayBlurItem.Checked = IsFrostedGlassEnabled;
                _trayGlassLight.Checked = GlassLevel == 0;
                _trayGlassMedium.Checked = GlassLevel == 1;
                _trayGlassStrong.Checked = GlassLevel == 2;
                _traySnapItem.Checked = SnapEnabled;
                _trayUndoItem.Enabled = CanUndo;
                foreach (KeyValuePair<int, System.Windows.Forms.ToolStripMenuItem> kv in _trayOpacityItems)
                    kv.Value.Checked = kv.Key == OpacityPercent;
                RebuildTrayLayoutSubmenus();
            };

            _tray = new System.Windows.Forms.NotifyIcon();
            _tray.Icon = _appIcon;
            _tray.Text = "桌面格子 - 分区整理你的桌面快捷方式";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate(object s, EventArgs e) { ShowAllFences(); };
        }

        private void SetupHotkey()
        {
            HwndSourceParameters p = new HwndSourceParameters("DeskGridHotkeyWindow");
            p.WindowStyle = 0;
            _hotkeySource = new HwndSource(p);
            _hotkeySource.AddHook(WndProc);
            NativeMethods.RegisterHotKey(_hotkeySource.Handle, HotkeyId, 0x0002 | 0x0001, (uint)System.Windows.Forms.Keys.G);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && wParam.ToInt32() == HotkeyId)
            {
                ToggleVisibility();
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ---------------- 桌面层模式 & 全屏隐藏 ----------------

        private void SetupWinEventHook()
        {
            try
            {
                _winEventDelegate = new NativeMethods.WinEventDelegate(WinEventProc);
                _winEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _winEventDelegate, 0, 0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            }
            catch (Exception ex) { WriteErrorLog(ex); }
        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_exiting) return;
            try
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(UpdateDesktopModeFromForeground));
            }
            catch { }
        }

        private void UpdateDesktopModeFromForeground()
        {
            if (_exiting) return;
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            if (NativeMethods.IsOwnProcessWindow(fg, _ownPid)) return;

            bool desk = NativeMethods.IsDesktopWindowClass(fg);
            if (desk == _desktopMode) return;
            _desktopMode = desk;
            if (desk)
            {
                RaiseVisibleFencesAboveDesktop();
                ScheduleDesktopRaise();
            }
            else
            {
                foreach (FenceWindow w in _windows) w.LowerToBottom();
            }
        }

        private void RaiseVisibleFencesAboveDesktop()
        {
            foreach (FenceWindow w in _windows)
                if (w.IsVisible && !_autoHiddenWindows.Contains(w)) w.RaiseAboveDesktop();
        }

        private void EnsureVisibleFencesAboveDesktop()
        {
            foreach (FenceWindow w in _windows)
                if (w.IsVisible && !_autoHiddenWindows.Contains(w) && !w.IsNativeTopmost) w.RaiseAboveDesktop();
        }

        // Explorer 在 Win+D / “显示桌面”收尾时会把 Progman 重新提到最上层，
        // 这里在桌面模式刚进入后再补一次置顶，确保分区盖在桌面之上而不是被桌面窗口盖住。
        private void ScheduleDesktopRaise()
        {
            if (_desktopRaiseTimer == null)
            {
                _desktopRaiseTimer = new DispatcherTimer();
                _desktopRaiseTimer.Interval = TimeSpan.FromMilliseconds(160);
                _desktopRaiseTimer.Tick += delegate
                {
                    _desktopRaiseTimer.Stop();
                    if (!_exiting && _desktopMode) EnsureVisibleFencesAboveDesktop();
                };
            }
            _desktopRaiseTimer.Stop();
            _desktopRaiseTimer.Start();
        }

        private void SetupFullscreenWatcher()
        {
            _fullscreenTimer = new DispatcherTimer();
            _fullscreenTimer.Interval = TimeSpan.FromMilliseconds(300);
            _fullscreenTimer.Tick += delegate { OnFullscreenTick(); };
            _fullscreenTimer.Start();
        }

        private void OnFullscreenTick()
        {
            if (_exiting) return;

            // 启动/新建后的短暂置顶到期后，沉回桌面层
            if (_allowTopUntil != DateTime.MinValue && DateTime.UtcNow >= _allowTopUntil)
            {
                _allowTopUntil = DateTime.MinValue;
                IntPtr fgNow = NativeMethods.GetForegroundWindow();
                if (!_desktopMode && !NativeMethods.IsOwnProcessWindow(fgNow, _ownPid) && !NativeMethods.IsDesktopWindowClass(fgNow))
                {
                    foreach (FenceWindow w in _windows) w.LowerToBottom();
                }
            }

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && !NativeMethods.IsOwnProcessWindow(fg, _ownPid))
            {
                bool deskNow = NativeMethods.IsDesktopWindowClass(fg);
                if (deskNow != _desktopMode)
                {
                    _desktopMode = deskNow;
                    if (deskNow)
                    {
                        RaiseVisibleFencesAboveDesktop();
                        ScheduleDesktopRaise();
                    }
                    else
                    {
                        foreach (FenceWindow w in _windows) w.LowerToBottom();
                    }
                }
                else if (deskNow)
                {
                    // 桌面模式下持续校验：若分区不在 topmost 层则补一次，避免被桌面窗口盖住；
                    // 已经在 topmost 层时不再重复置顶，防止盖住开始菜单等后弹出的顶层界面。
                    EnsureVisibleFencesAboveDesktop();
                }
            }

            if (!IsFullscreenAutoHideEnabled)
            {
                ApplyFullscreenMonitor(IntPtr.Zero);
                return;
            }
            if (fg == IntPtr.Zero) return;
            if (NativeMethods.IsOwnProcessWindow(fg, _ownPid)) return;

            IntPtr mon;
            bool fs = NativeMethods.IsFullscreenWindow(fg, out mon);
            ApplyFullscreenMonitor(fs ? mon : IntPtr.Zero);
        }

        private void ApplyFullscreenMonitor(IntPtr hmon)
        {
            if (hmon == _fullscreenMonitor) return;
            _fullscreenMonitor = hmon;

            foreach (FenceWindow w in _windows.ToList())
            {
                if (hmon != IntPtr.Zero && w.IsOnMonitor(hmon))
                {
                    if (w.IsVisible)
                    {
                        w.CancelFades();
                        w.Hide();
                        _autoHiddenWindows.Add(w);
                    }
                }
                else if (_autoHiddenWindows.Contains(w))
                {
                    _autoHiddenWindows.Remove(w);
                    if (!_hidden) { w.CancelFades(); w.RaiseAboveDesktop(); }
                }
            }
        }

        public void SetFullscreenAutoHide(bool enabled)
        {
            _config.FullscreenAutoHide = enabled;
            if (!enabled) ApplyFullscreenMonitor(IntPtr.Zero);
            ScheduleSave();
            ShowToast(enabled ? "已开启：全屏应用时自动隐藏分区" : "已关闭：全屏应用时不再隐藏分区");
        }

        // ---------------- 外观：主题 / 透明度 / 毛玻璃 / 吸附 ----------------

        public static string GetOpacityLabel(int pct)
        {
            switch (pct)
            {
                case 100: return "不透明（100%）";
                case 85: return "标准（85%）";
                case 75: return "通透（75%）";
                case 60: return "更通透（60%）";
                case 45: return "很通透（45%）";
                default: return pct + "%";
            }
        }

        public static int[] GetOpacityPresets()
        {
            return new int[] { 100, 85, 75, 60, 45 };
        }

        public void SetThemeMode(int mode)
        {
            mode = Math.Max(0, Math.Min(2, mode));
            _config.ThemeMode = mode;
            RefreshAllAppearance(false);
            ScheduleSave();
            string label = mode == 1 ? "浅色主题" : (mode == 2 ? "跟随系统主题" : "深色主题");
            ShowToast("已切换为" + label);
        }

        public void SetOpacityPercent(int percent)
        {
            percent = Math.Max(45, Math.Min(100, percent));
            _config.OpacityPercent = percent;
            RefreshAllAppearance(false);
            ScheduleSave();
            ShowToast("分区透明度：" + GetOpacityLabel(percent));
        }

        public void ToggleFrostedGlass()
        {
            bool target = !IsFrostedGlassEnabled;
            _config.FrostedGlass = target;
            RefreshAllAppearance(false);
            ScheduleSave();
            ShowToast(target ? "已开启毛玻璃背景（亚克力模糊）" : "已关闭毛玻璃背景");
        }

        public void SetSnapEnabled(bool enabled)
        {
            _config.SnapEnabled = enabled;
            ScheduleSave();
            ShowToast(enabled ? "已开启拖动/缩放吸附对齐" : "已关闭吸附对齐");
        }

        public void SetGlassLevel(int level)
        {
            level = Math.Max(0, Math.Min(2, level));
            _config.GlassLevel = level;
            RefreshAllAppearance(false);
            ScheduleSave();
            string label = level == 0 ? "轻" : (level == 2 ? "强" : "中");
            ShowToast("毛玻璃强度：" + label);
        }

        public void ClearActiveLayout()
        {
            if (_config != null && !string.IsNullOrEmpty(_config.ActiveLayout))
            {
                _config.ActiveLayout = null;
                ScheduleSave();
            }
        }

        // ---------------- 吸附参考线覆盖层 ----------------

        public void ShowSnapGuides(List<GuideLine> lines, string tagText, Rect anchor)
        {
            try
            {
                if (_guideOverlay == null) _guideOverlay = new SnapGuideOverlay();
                _guideOverlay.ShowGuides(lines, tagText, anchor);
            }
            catch { }
        }

        public void HideSnapGuides()
        {
            try { if (_guideOverlay != null) _guideOverlay.HideGuides(); }
            catch { }
        }

        public void RefreshAllAppearance(bool rebuildItems)
        {
            foreach (FenceWindow w in _windows.ToList())
            {
                w.RefreshTheme();
                if (rebuildItems) w.RebuildItems();
                else w.UpdateItemTheme();
            }
        }

        public List<Rect> GetOtherFenceRects(FenceWindow exclude)
        {
            List<Rect> list = new List<Rect>();
            foreach (FenceWindow w in _windows)
            {
                if (w == exclude || !w.IsVisible) continue;
                // 用窗口当前实际矩形（折叠时是胶囊的矩形）
                double l = double.IsNaN(w.Left) ? w.Config.Left : w.Left;
                double t = double.IsNaN(w.Top) ? w.Config.Top : w.Top;
                double ww = double.IsNaN(w.Width) ? Math.Max(230, w.Config.Width) : w.Width;
                double hh = double.IsNaN(w.Height) ? Math.Max(160, w.Config.Height) : w.Height;
                list.Add(new Rect(l, t, ww, hh));
            }
            return list;
        }

        // ---------------- 撤销（Ctrl+Z） ----------------

        private FenceConfig GetFenceById(string id)
        {
            return _config.Fences.FirstOrDefault(delegate(FenceConfig f) { return f.Id == id; });
        }

        private bool IsItemReferenced(ItemConfig item)
        {
            if (item == null) return false;
            foreach (FenceConfig f in _config.Fences)
                foreach (ItemConfig it in f.Items)
                    if (it.Id == item.Id || string.Equals(it.LaunchPath, item.LaunchPath, StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }

        private void PushUndo(UndoAction action)
        {
            if (action == null) return;
            _undo.Add(action);
            while (_undo.Count > UndoLimit)
            {
                UndoAction old = _undo[0];
                _undo.RemoveAt(0);
                if (old.Kind == UndoKind.RemoveItem && !IsItemReferenced(old.Item))
                    Storage.RemoveManagedFile(old.Item);
                else if (old.Kind == UndoKind.DeleteFence && old.DeletedFence != null)
                {
                    foreach (ItemConfig it in old.DeletedFence.Items)
                        if (!IsItemReferenced(it)) Storage.RemoveManagedFile(it);
                }
            }
        }

        public void PushReorderUndo(string fenceId, string itemId, int oldIndex, int newIndex)
        {
            if (oldIndex == newIndex) return;
            PushUndo(new UndoAction { Kind = UndoKind.Reorder, FenceId = fenceId, ItemId = itemId, OldIndex = oldIndex, NewIndex = newIndex });
        }

        public void PushMoveItemUndo(string sourceFenceId, string targetFenceId, ItemConfig item, int oldIndex, int newIndex)
        {
            PushUndo(new UndoAction
            {
                Kind = UndoKind.MoveItem,
                SourceFenceId = sourceFenceId,
                TargetFenceId = targetFenceId,
                Item = item,
                ItemId = item.Id,
                OldIndex = oldIndex,
                NewIndex = newIndex
            });
        }

        public void PushRemoveItemUndo(FenceConfig fence, int index, ItemConfig item)
        {
            PushUndo(new UndoAction { Kind = UndoKind.RemoveItem, FenceId = fence.Id, Item = item, ItemId = item.Id, OldIndex = index });
        }

        public void PushFenceMoveUndo(FenceWindow w, Rect oldRect, Rect newRect)
        {
            PushUndo(new UndoAction { Kind = UndoKind.MoveFence, FenceId = w.Config.Id, OldRect = oldRect, NewRect = newRect });
        }

        public void PushFenceResizeUndo(FenceWindow w, Rect oldRect, Rect newRect)
        {
            PushUndo(new UndoAction { Kind = UndoKind.ResizeFence, FenceId = w.Config.Id, OldRect = oldRect, NewRect = newRect });
        }

        public void PushDeleteFenceUndo(FenceConfig fence, int index)
        {
            PushUndo(new UndoAction { Kind = UndoKind.DeleteFence, DeletedFence = fence, DeletedIndex = index });
        }

        public void PushApplyLayoutUndo(List<FenceLayout> prevSlots)
        {
            PushUndo(new UndoAction { Kind = UndoKind.ApplyLayout, PrevSlots = prevSlots });
        }

        public bool CanUndo { get { return _undo.Count > 0; } }

        public void Undo()
        {
            if (_undo.Count == 0)
            {
                ShowToast("没有可撤销的操作");
                return;
            }
            UndoAction a = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            try
            {
                switch (a.Kind)
                {
                    case UndoKind.Reorder:
                        {
                            FenceConfig f = GetFenceById(a.FenceId);
                            if (f == null) break;
                            int cur = f.Items.FindIndex(delegate(ItemConfig x) { return x.Id == a.ItemId; });
                            if (cur < 0) break;
                            ItemConfig item = f.Items[cur];
                            f.Items.RemoveAt(cur);
                            int idx = Math.Max(0, Math.Min(a.OldIndex, f.Items.Count));
                            f.Items.Insert(idx, item);
                            RebuildFence(f);
                            ShowToast("已撤销排序");
                            break;
                        }
                    case UndoKind.MoveItem:
                        {
                            FenceConfig source = GetFenceById(a.SourceFenceId);
                            FenceConfig target = GetFenceById(a.TargetFenceId);
                            if (source == null || target == null) break;
                            int cur = target.Items.FindIndex(delegate(ItemConfig x) { return x.Id == a.ItemId; });
                            if (cur < 0) break;
                            ItemConfig item = target.Items[cur];
                            target.Items.RemoveAt(cur);
                            int idx = Math.Max(0, Math.Min(a.OldIndex, source.Items.Count));
                            source.Items.Insert(idx, item);
                            RebuildFence(source);
                            RebuildFence(target);
                            ShowToast("已把「" + item.DisplayName + "」移回「" + source.Title + "」");
                            break;
                        }
                    case UndoKind.RemoveItem:
                        {
                            FenceConfig f = GetFenceById(a.FenceId);
                            if (f == null || a.Item == null) break;
                            int idx = Math.Max(0, Math.Min(a.OldIndex, f.Items.Count));
                            f.Items.Insert(idx, a.Item);
                            RebuildFence(f);
                            ShowToast("已恢复「" + a.Item.DisplayName + "」");
                            break;
                        }
                    case UndoKind.MoveFence:
                    case UndoKind.ResizeFence:
                        {
                            FenceWindow w = GetWindowByConfigId(a.FenceId);
                            if (w == null) break;
                            FenceLayout slot = new FenceLayout
                            {
                                Id = a.FenceId,
                                Left = a.OldRect.Left,
                                Top = a.OldRect.Top,
                                Width = a.OldRect.Width,
                                Height = a.OldRect.Height,
                                Collapsed = w.Config.Collapsed
                            };
                            w.ApplyLayoutSlotAnimated(slot, null);
                            ShowToast(a.Kind == UndoKind.MoveFence ? "已撤销分区移动" : "已撤销分区缩放");
                            break;
                        }
                    case UndoKind.DeleteFence:
                        {
                            if (a.DeletedFence == null) break;
                            int idx = Math.Max(0, Math.Min(a.DeletedIndex, _config.Fences.Count));
                            _config.Fences.Insert(idx, a.DeletedFence);
                            FenceWindow w = new FenceWindow(a.DeletedFence, this);
                            _windows.Add(w);
                            _allowTopUntil = DateTime.UtcNow.AddSeconds(3);
                            w.ShowWithFade();
                            ShowToast("已恢复分区「" + a.DeletedFence.Title + "」");
                            break;
                        }
                    case UndoKind.ApplyLayout:
                        {
                            if (a.PrevSlots != null)
                            {
                                foreach (FenceLayout slot in a.PrevSlots)
                                {
                                    FenceWindow w = GetWindowByConfigId(slot.Id);
                                    if (w != null) w.ApplyLayoutSlotAnimated(slot, null);
                                }
                            }
                            _config.ActiveLayout = null;
                            ShowToast("已撤销布局切换");
                            break;
                        }
                }
            }
            catch (Exception ex) { WriteErrorLog(ex); }
            SaveNow();
        }

        private void RebuildFence(FenceConfig f)
        {
            FenceWindow w = GetWindowByConfigId(f.Id);
            if (w != null) w.RebuildItems();
        }

        // ---------------- 多套布局方案 ----------------

        public List<LayoutPreset> GetLayouts()
        {
            if (_config.Layouts == null) _config.Layouts = new List<LayoutPreset>();
            return _config.Layouts;
        }

        public bool SaveLayout(string name, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            name = name.Trim();
            LayoutPreset preset = new LayoutPreset();
            preset.Name = name;
            foreach (FenceWindow w in _windows)
            {
                FenceConfig f = w.Config;
                FenceLayout slot = new FenceLayout();
                slot.Id = f.Id;
                // 布局里统一记录展开态的位置与尺寸（折叠时也能准确还原）
                Rect er = w.GetExpandedRect();
                slot.Left = double.IsNaN(er.Left) ? f.Left : er.Left;
                slot.Top = double.IsNaN(er.Top) ? f.Top : er.Top;
                slot.Width = Math.Max(230, double.IsNaN(er.Width) ? f.Width : er.Width);
                slot.Height = Math.Max(160, er.Height);
                slot.Collapsed = f.Collapsed;
                preset.Fences.Add(slot);
            }

            List<LayoutPreset> layouts = GetLayouts();
            int existing = layouts.FindIndex(delegate(LayoutPreset p) { return string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase); });
            if (existing >= 0)
            {
                if (!overwrite) return false;
                string keepName = layouts[existing].Name;
                preset.Name = keepName;
                layouts[existing] = preset;
            }
            else
            {
                layouts.Add(preset);
            }
            SaveNow();
            return true;
        }

        public void SaveLayoutInteractive(Window owner)
        {
            string suggested = "布局 " + (GetLayouts().Count + 1);
            string name = InputDialog.Show("保存布局方案", "给这套排列起个名字（例如：办公、游戏、整洁）：", suggested, owner);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            bool exists = GetLayouts().Any(delegate(LayoutPreset p) { return string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase); });
            if (exists)
            {
                if (!Confirm(owner, "已有名为「" + name + "」的布局，是否用当前排列覆盖它？", "覆盖布局")) return;
                SaveLayout(name, true);
                ShowToast("已用当前排列更新布局「" + name + "」");
            }
            else
            {
                SaveLayout(name, false);
                ShowToast("已保存布局「" + name + "」（含 " + _windows.Count + " 个分区的位置与尺寸）");
            }
        }

        public void ApplyLayout(LayoutPreset preset)
        {
            if (preset == null) return;
            List<FenceLayout> prevSlots = CaptureCurrentSlots();
            int applied = 0, skipped = 0;
            foreach (FenceLayout slot in preset.Fences)
            {
                FenceWindow w = GetWindowByConfigId(slot.Id);
                if (w == null) { skipped++; continue; }
                w.ApplyLayoutSlotAnimated(slot, null);
                applied++;
            }
            _config.ActiveLayout = preset.Name;
            PushApplyLayoutUndo(prevSlots);
            SaveNow();
            string msg = "已切换到布局「" + preset.Name + "」（" + applied + " 个分区）";
            if (skipped > 0) msg += "，忽略已删除的 " + skipped + " 个分区";
            ShowToast(msg, true);
        }

        private List<FenceLayout> CaptureCurrentSlots()
        {
            List<FenceLayout> slots = new List<FenceLayout>();
            foreach (FenceWindow w in _windows)
            {
                FenceConfig f = w.Config;
                Rect er = w.GetExpandedRect();
                slots.Add(new FenceLayout
                {
                    Id = f.Id,
                    Left = double.IsNaN(er.Left) ? f.Left : er.Left,
                    Top = double.IsNaN(er.Top) ? f.Top : er.Top,
                    Width = Math.Max(230, double.IsNaN(er.Width) ? f.Width : er.Width),
                    Height = Math.Max(160, er.Height),
                    Collapsed = f.Collapsed
                });
            }
            return slots;
        }

        public void DeleteLayout(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            List<LayoutPreset> layouts = GetLayouts();
            int idx = layouts.FindIndex(delegate(LayoutPreset p) { return string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase); });
            if (idx < 0) return;
            layouts.RemoveAt(idx);
            SaveNow();
            ShowToast("已删除布局「" + name + "」");
        }

        private void RebuildTrayLayoutSubmenus()
        {
            if (_trayLayoutSwitch == null) return;
            _trayLayoutSwitch.DropDownItems.Clear();
            _trayLayoutUpdate.DropDownItems.Clear();
            _trayLayoutDelete.DropDownItems.Clear();
            string active = ActiveLayoutName;
            if (_trayLayoutMenu != null)
                _trayLayoutMenu.Text = string.IsNullOrEmpty(active) ? "多套布局" : "多套布局（当前：" + active + "）";
            _trayLayoutSwitch.Text = string.IsNullOrEmpty(active) ? "切换布局" : "切换布局（当前：" + active + "）";
            List<LayoutPreset> layouts = GetLayouts();
            if (layouts.Count == 0)
            {
                System.Windows.Forms.ToolStripMenuItem none1 = new System.Windows.Forms.ToolStripMenuItem("（还没有保存的布局）");
                none1.Enabled = false;
                _trayLayoutSwitch.DropDownItems.Add(none1);
                System.Windows.Forms.ToolStripMenuItem none2 = new System.Windows.Forms.ToolStripMenuItem("（还没有保存的布局）");
                none2.Enabled = false;
                _trayLayoutUpdate.DropDownItems.Add(none2);
                System.Windows.Forms.ToolStripMenuItem none3 = new System.Windows.Forms.ToolStripMenuItem("（还没有保存的布局）");
                none3.Enabled = false;
                _trayLayoutDelete.DropDownItems.Add(none3);
                return;
            }
            foreach (LayoutPreset preset in layouts)
            {
                LayoutPreset captured = preset;
                System.Windows.Forms.ToolStripMenuItem sw = new System.Windows.Forms.ToolStripMenuItem(captured.Name);
                sw.Checked = string.Equals(captured.Name, active, StringComparison.OrdinalIgnoreCase);
                sw.Click += delegate(object s, EventArgs e) { ApplyLayout(captured); };
                _trayLayoutSwitch.DropDownItems.Add(sw);

                System.Windows.Forms.ToolStripMenuItem up = new System.Windows.Forms.ToolStripMenuItem(captured.Name);
                up.Click += delegate(object s, EventArgs e)
                {
                    SaveLayout(captured.Name, true);
                    ShowToast("已用当前排列更新布局「" + captured.Name + "」");
                };
                _trayLayoutUpdate.DropDownItems.Add(up);

                System.Windows.Forms.ToolStripMenuItem del = new System.Windows.Forms.ToolStripMenuItem(captured.Name);
                del.Click += delegate(object s, EventArgs e)
                {
                    if (Confirm(GetActiveOrFirstWindow(), "确定删除布局「" + captured.Name + "」吗？（不影响分区和图标）", "删除布局"))
                        DeleteLayout(captured.Name);
                };
                _trayLayoutDelete.DropDownItems.Add(del);
            }
        }

        // ---------------- 配置导出 / 导入 ----------------

        public void ExportConfigInteractive(Window owner)
        {
            Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog();
            dlg.Title = "导出桌面格子配置";
            dlg.Filter = "桌面格子配置备份 (*.zip)|*.zip";
            dlg.DefaultExt = ".zip";
            dlg.AddExtension = true;
            dlg.FileName = "桌面格子配置_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".zip";
            try { dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } catch { }
            bool? ok = (owner != null && owner.IsVisible) ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            if (ok != true) return;

            string error;
            if (Storage.ExportBundle(dlg.FileName, _config, out error))
            {
                ShowToast("配置已导出：" + Path.GetFileName(dlg.FileName));
            }
            else
            {
                string msg = "导出配置失败：" + (error ?? "未知错误");
                if (owner != null && owner.IsVisible) MessageBox.Show(owner, msg, "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
                else MessageBox.Show(msg, "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void ImportConfigInteractive(Window owner)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "导入桌面格子配置";
            dlg.Filter = "桌面格子配置备份 (*.zip)|*.zip|所有文件 (*.*)|*.*";
            dlg.CheckFileExists = true;
            dlg.Multiselect = false;
            bool? ok = (owner != null && owner.IsVisible) ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            if (ok != true) return;

            if (!Confirm(owner, "导入配置会替换当前所有分区、布局与外观设置。\r\n\r\n不会删除你电脑上的任何原文件，是否继续？", "导入配置"))
                return;

            AppConfig imported;
            string error;
            if (!Storage.ImportBundle(dlg.FileName, out imported, out error))
            {
                string msg = "导入配置失败：" + (error ?? "未知错误");
                if (owner != null && owner.IsVisible) MessageBox.Show(owner, msg, "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
                else MessageBox.Show(msg, "桌面格子", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ApplyImportedConfig(imported);
            ShowToast("已导入配置：共 " + imported.Fences.Count + " 个分区、" + imported.Layouts.Count + " 套布局");
        }

        private void ApplyImportedConfig(AppConfig imported)
        {
            Storage.NormalizeConfig(imported);
            foreach (FenceWindow w in _windows.ToList())
            {
                _autoHiddenWindows.Remove(w);
                try { w.Close(); } catch { }
            }
            _windows.Clear();
            _autoHiddenWindows.Clear();
            _config = imported;
            _config.ActiveLayout = null;
            _hidden = false;
            _fullscreenMonitor = IntPtr.Zero;
            _undo.Clear();
            ClampAllToScreen();
            foreach (FenceConfig fc in _config.Fences.ToList())
            {
                FenceWindow w = new FenceWindow(fc, this);
                _windows.Add(w);
                w.Show();
            }
            _allowTopUntil = DateTime.UtcNow.AddSeconds(4);
            foreach (FenceWindow w in _windows) w.RaiseAboveDesktop();
            SaveNow();
        }

        private static bool Confirm(Window owner, string text, string caption)
        {
            MessageBoxResult r = (owner != null && owner.IsVisible)
                ? MessageBox.Show(owner, text, caption, MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBox.Show(text, caption, MessageBoxButton.YesNo, MessageBoxImage.Question);
            return r == MessageBoxResult.Yes;
        }

        // ---------------- 显示设置变化 ----------------

        private void SetupDisplayWatcher()
        {
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged; }
            catch (Exception ex) { WriteErrorLog(ex); }
            try { Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged; }
            catch (Exception ex) { WriteErrorLog(ex); }
        }

        private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (_exiting || ThemeMode != 2) return;
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General &&
                e.Category != Microsoft.Win32.UserPreferenceCategory.Color &&
                e.Category != Microsoft.Win32.UserPreferenceCategory.VisualStyle) return;
            try
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!_exiting && ThemeMode == 2) RefreshAllAppearance(false);
                }));
            }
            catch { }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_displayChangeTimer == null)
                    {
                        _displayChangeTimer = new DispatcherTimer();
                        _displayChangeTimer.Interval = TimeSpan.FromMilliseconds(700);
                        _displayChangeTimer.Tick += delegate
                        {
                            _displayChangeTimer.Stop();
                            ClampWindowsToVisibleArea();
                        };
                    }
                    _displayChangeTimer.Stop();
                    _displayChangeTimer.Start();
                }));
            }
            catch { }
        }

        private void ClampWindowsToVisibleArea()
        {
            if (_exiting) return;
            Rect vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            Rect wa = SystemParameters.WorkArea;
            int cascade = 0;
            bool changed = false;

            foreach (FenceWindow w in _windows)
            {
                FenceConfig f = w.Config;
                bool vert = w.IsCollapsedVertical;
                // 折叠时：竖向胶囊是 44 宽 × 展开高度；横向胶囊是 展开宽度 × 44 高
                double ww = f.Collapsed ? (vert ? FenceWindow.CapsuleSize : Math.Max(230, f.Width)) : Math.Max(230, f.Width);
                double hh = f.Collapsed ? (vert ? Math.Max(160, f.Height) : FenceWindow.CapsuleSize) : Math.Max(160, f.Height);
                double nl = f.Left, nt = f.Top, nw = f.Width, nh = f.Height;

                // 竖向胶囊只有 44 宽，判断“是否在可见范围内”的横向余量要按实际宽度收缩
                double visX = Math.Min(90.0, ww);
                bool inView = nl + visX > vs.Left + 1 && nl < vs.Right - visX + 1 && nt >= vs.Top - 4 && nt < vs.Bottom - 40;
                if (!inView)
                {
                    nl = wa.Left + 40 + (cascade % 6) * 34;
                    nt = wa.Top + 40 + (cascade % 6) * 34;
                    cascade++;
                    if (!f.Collapsed)
                    {
                        if (nw > wa.Width - 40) nw = Math.Max(230, wa.Width - 40);
                        if (nh > wa.Height - 40) nh = Math.Max(160, wa.Height - 40);
                    }
                }
                else
                {
                    if (nl < vs.Left) nl = vs.Left;
                    if (nt < vs.Top) nt = vs.Top;
                    if (nl + ww > vs.Right) nl = Math.Max(vs.Left, vs.Right - ww);
                    if (nt + hh > vs.Bottom) nt = Math.Max(vs.Top, vs.Bottom - hh);
                    if (!f.Collapsed)
                    {
                        if (nw > vs.Width) nw = Math.Max(230, vs.Width - 40);
                        if (nh > vs.Height - 44) nh = Math.Max(160, vs.Height - 64);
                    }
                }

                if (Math.Abs(nl - f.Left) > 0.5 || Math.Abs(nt - f.Top) > 0.5 ||
                    Math.Abs(nw - f.Width) > 0.5 || Math.Abs(nh - f.Height) > 0.5)
                {
                    changed = true;
                    f.Left = nl; f.Top = nt;
                    if (!f.Collapsed) { f.Width = nw; f.Height = nh; }
                    w.Left = nl;
                    w.Top = nt;
                    if (!f.Collapsed)
                    {
                        w.Width = nw;
                        w.Height = nh;
                        w.SyncCollapsedState();
                    }
                }
            }

            if (changed)
            {
                SaveNow();
                ShowToast("检测到显示设置变化，已自动把分区收回可见范围");
            }
        }

        // ---------------- 分区操作 ----------------

        public IEnumerable<FenceConfig> GetFences() { return _config.Fences; }

        private FenceWindow GetWindowByConfigId(string id)
        {
            foreach (FenceWindow w in _windows)
                if (w.Config.Id == id) return w;
            return null;
        }

        private FenceWindow GetActiveOrFirstWindow()
        {
            foreach (FenceWindow w in _windows) if (w.IsVisible) return w;
            return _windows.Count > 0 ? _windows[0] : null;
        }

        public void ScheduleSave()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public void SaveNow()
        {
            try { Storage.SaveConfig(_config); }
            catch (Exception ex) { WriteErrorLog(ex); }
        }

        public void ToggleLock()
        {
            _config.Locked = !_config.Locked;
            foreach (FenceWindow w in _windows) w.RefreshTheme();
            ScheduleSave();
            ShowToast(IsLocked ? "已锁定分区位置（拖动与缩放已关闭）" : "已解锁分区位置");
        }

        public void ToggleVisibility()
        {
            if (_hidden)
            {
                _hidden = false;
                _allowTopUntil = DateTime.UtcNow.AddSeconds(3);
                foreach (FenceWindow w in _windows)
                    if (!_autoHiddenWindows.Contains(w)) w.ShowWithFade();
            }
            else
            {
                foreach (FenceWindow w in _windows) w.HideWithFade();
                _hidden = true;
            }
        }

        public void ShowAllFences()
        {
            _hidden = false;
            _autoHiddenWindows.Clear();
            _allowTopUntil = DateTime.UtcNow.AddSeconds(3);
            foreach (FenceWindow w in _windows) w.ShowWithFade();
        }

        private string GetNextFenceTitle()
        {
            string baseName = "新分区";
            bool exists = _config.Fences.Any(delegate(FenceConfig f) { return f.Title == baseName; });
            if (!exists) return baseName;
            for (int i = 2; i < 1000; i++)
            {
                string candidate = baseName + " " + i;
                if (!_config.Fences.Any(delegate(FenceConfig f) { return f.Title == candidate; })) return candidate;
            }
            return baseName + " " + DateTime.Now.Second;
        }

        public FenceWindow CreateNewFence()
        {
            return CreateNewFence(true);
        }

        public FenceWindow CreateNewFence(bool promptRename)
        {
            Rect wa = SystemParameters.WorkArea;
            FenceConfig f = new FenceConfig();
            f.Title = GetNextFenceTitle();
            f.ColorIndex = _config.Fences.Count % IconHelper.AccentColors.Length;
            f.Width = 340;
            f.Height = 300;
            int offset = (_config.Fences.Count % 6) * 28;
            f.Left = wa.Left + (wa.Width - f.Width) / 2.0 + offset - 60;
            f.Top = wa.Top + (wa.Height - f.Height) / 2.0 + offset - 60;
            f.Topmost = false;
            _config.Fences.Add(f);

            FenceWindow w = new FenceWindow(f, this);
            _windows.Add(w);
            _autoHiddenWindows.Remove(w);
            _allowTopUntil = DateTime.UtcNow.AddSeconds(5);
            if (_hidden)
            {
                _hidden = false;
                foreach (FenceWindow other in _windows)
                    if (other != w) other.RaiseAboveDesktop();
            }
            w.Show();
            w.RaiseAboveDesktop();
            w.Activate();
            ClearActiveLayout();
            ScheduleSave();

            if (promptRename)
            {
                w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (!_exiting && _windows.Contains(w) && w.IsVisible) w.BeginRenameDialog();
                }));
            }
            return w;
        }

        public void DeleteFence(FenceWindow win)
        {
            int index = _config.Fences.IndexOf(win.Config);
            FenceConfig fc = win.Config;
            _config.Fences.Remove(fc);
            _windows.Remove(win);
            _autoHiddenWindows.Remove(win);
            win.Close();
            PushDeleteFenceUndo(fc, index);
            ClearActiveLayout();
            SaveNow();
            ShowToast("已删除分区「" + fc.Title + "」（图标副本已保留，可撤销）", true);
        }

        public void AddPathsToFence(FenceWindow target, IEnumerable<string> paths, bool showToast = true)
        {
            int added = 0, skipped = 0, failed = 0;
            foreach (string p in paths)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                bool exists = target.Config.Items.Any(delegate(ItemConfig x)
                {
                    return string.Equals(x.OriginalPath, p, StringComparison.OrdinalIgnoreCase);
                });
                if (exists) { skipped++; continue; }
                try
                {
                    ItemConfig item = Storage.ImportPath(p);
                    if (item != null)
                    {
                        target.Config.Items.Add(item);
                        added++;
                    }
                    else failed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    WriteErrorLog(ex);
                }
            }
            target.RebuildItems();
            target.RefreshTheme();
            SaveNow();
            if (showToast && (added > 0 || failed > 0 || skipped > 0))
            {
                string msg = "已向「" + target.Config.Title + "」添加 " + added + " 项";
                if (skipped > 0) msg += "，跳过重复 " + skipped + " 项";
                if (failed > 0) msg += "，失败 " + failed + " 项";
                ShowToast(msg);
            }
        }

        public void ImportDesktopShortcuts(FenceWindow target)
        {
            List<string> paths = GetDesktopShortcutPaths();
            int before = target.Config.Items.Count;
            AddPathsToFence(target, paths, false);
            int added = target.Config.Items.Count - before;
            if (added > 0)
                ShowToast("已复制 " + added + " 个桌面快捷方式到「" + target.Config.Title + "」（桌面原图标保持不变）");
            else
                ShowToast("桌面上的快捷方式都已经在该分区里了");
        }

        private List<string> GetDesktopShortcutPaths()
        {
            List<string> paths = new List<string>();
            string[] dirs = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };
            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                paths.AddRange(Directory.GetFiles(dir, "*.lnk"));
                paths.AddRange(Directory.GetFiles(dir, "*.url"));
            }
            return paths.Distinct().OrderBy(delegate(string p) { return p; }).ToList();
        }

        private void ImportDesktopToNewFence()
        {
            List<string> desktop = GetDesktopShortcutPaths();
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FenceConfig f in _config.Fences)
            {
                foreach (ItemConfig it in f.Items)
                {
                    if (!string.IsNullOrEmpty(it.OriginalPath)) used.Add(it.OriginalPath);
                }
            }
            List<string> pending = desktop.Where(delegate(string p) { return !used.Contains(p); }).ToList();
            if (pending.Count == 0)
            {
                ShowToast("桌面上的快捷方式都已经整理进分区了，没有新增项");
                return;
            }

            FenceWindow w = CreateNewFence(false);
            w.Config.Title = "桌面快捷方式";
            w.Config.ColorIndex = 4;
            w.RefreshTheme();
            w.RebuildItems();
            AddPathsToFence(w, pending, false);
            SaveNow();
            ShowToast("已新建分区并整理 " + pending.Count + " 个桌面快捷方式（桌面原图标保持不变）");
        }

        public void MoveItemBetweenFences(FenceConfig source, FenceConfig target, ItemConfig item)
        {
            MoveItemBetweenFences(source, target, item, -1);
        }

        public void MoveItemBetweenFences(FenceConfig source, FenceConfig target, ItemConfig item, int insertIndex)
        {
            if (source == null || target == null || source.Id == target.Id) return;
            int oldIndex = source.Items.IndexOf(item);
            source.Items.Remove(item);
            int newIndex;
            if (insertIndex < 0 || insertIndex > target.Items.Count)
            {
                target.Items.Add(item);
                newIndex = target.Items.Count - 1;
            }
            else
            {
                target.Items.Insert(insertIndex, item);
                newIndex = insertIndex;
            }
            FenceWindow sw = GetWindowByConfigId(source.Id);
            FenceWindow tw = GetWindowByConfigId(target.Id);
            if (sw != null) sw.RebuildItems();
            if (tw != null) tw.RebuildItems();
            PushMoveItemUndo(source.Id, target.Id, item, oldIndex, newIndex);
            SaveNow();
            ShowToast("已将「" + item.DisplayName + "」移到「" + target.Title + "」", true);
        }

        public void ReceiveMovedItem(string sourceFenceId, string itemId, FenceWindow target, int insertIndex)
        {
            FenceConfig source = _config.Fences.FirstOrDefault(delegate(FenceConfig f) { return f.Id == sourceFenceId; });
            if (source == null || source.Id == target.Config.Id) return;
            ItemConfig item = source.Items.FirstOrDefault(delegate(ItemConfig i) { return i.Id == itemId; });
            if (item == null) return;
            MoveItemBetweenFences(source, target.Config, item, insertIndex);
        }

        public void TileFences()
        {
            ShowAllFences();
            Rect wa = SystemParameters.WorkArea;
            double w = 340, h = 290, gap = 20;
            int count = Math.Max(1, _windows.Count);
            int cols = Math.Max(1, (int)((wa.Width - 48) / (w + gap)));
            if (cols > count) cols = count;

            for (int i = 0; i < _windows.Count; i++)
            {
                FenceWindow win = _windows[i];
                win.Config.Collapsed = false;
                win.Config.CollapseEdge = 0;
                win.Width = w;
                win.Height = h;
                win.Config.Width = w;
                win.Config.Height = h;
                int col = i % cols;
                int row = i / cols;
                win.Left = wa.Left + 24 + col * (w + gap);
                win.Top = wa.Top + 24 + row * (h + gap);
                if (win.Top + h > wa.Bottom - 12)
                {
                    win.Height = Math.Max(180, wa.Bottom - 12 - win.Top);
                    win.Config.Height = win.Height;
                }
                win.SyncCollapsedState();
                win.RaiseAboveDesktop();
            }
            _allowTopUntil = DateTime.UtcNow.AddSeconds(4);
            ClearActiveLayout();
            SaveNow();
        }

        public void ShowToast(string message)
        {
            ShowToast(message, false);
        }

        public void ShowToast(string message, bool undoable)
        {
            bool withUndo = undoable && CanUndo;
            Window toast = new Window();
            toast.WindowStyle = WindowStyle.None;
            toast.AllowsTransparency = true;
            toast.Background = System.Windows.Media.Brushes.Transparent;
            toast.ShowInTaskbar = false;
            toast.ShowActivated = false;
            toast.Topmost = true;
            toast.ResizeMode = ResizeMode.NoResize;
            toast.Width = withUndo ? 460 : 380;
            toast.Height = 50;
            toast.IsHitTestVisible = withUndo;
            toast.WindowStartupLocation = WindowStartupLocation.Manual;

            System.Windows.Controls.Border b = new System.Windows.Controls.Border();
            b.CornerRadius = new CornerRadius(12);
            b.Background = new System.Windows.Media.SolidColorBrush(IsLightTheme
                ? System.Windows.Media.Color.FromArgb(242, 248, 250, 255)
                : System.Windows.Media.Color.FromArgb(238, 28, 34, 48));
            b.BorderBrush = new System.Windows.Media.SolidColorBrush(IsLightTheme
                ? System.Windows.Media.Color.FromArgb(150, 59, 130, 246)
                : System.Windows.Media.Color.FromArgb(120, 59, 130, 246));
            b.BorderThickness = new Thickness(1);
            b.Padding = new Thickness(16, 0, 12, 0);

            System.Windows.Controls.TextBlock tb = new System.Windows.Controls.TextBlock();
            tb.Text = message;
            tb.Foreground = new System.Windows.Media.SolidColorBrush(IsLightTheme
                ? System.Windows.Media.Color.FromRgb(24, 32, 48)
                : System.Windows.Media.Colors.White);
            tb.FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
            tb.FontSize = 13;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.TextAlignment = withUndo ? TextAlignment.Left : TextAlignment.Center;
            tb.TextTrimming = TextTrimming.CharacterEllipsis;

            if (withUndo)
            {
                System.Windows.Controls.Grid grid = new System.Windows.Controls.Grid();
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                System.Windows.Controls.Grid.SetColumn(tb, 0);
                grid.Children.Add(tb);

                System.Windows.Controls.Button undoBtn = new System.Windows.Controls.Button();
                undoBtn.Content = "撤销";
                undoBtn.FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
                undoBtn.FontSize = 12.5;
                undoBtn.Cursor = System.Windows.Input.Cursors.Hand;
                undoBtn.Padding = new Thickness(12, 4, 12, 4);
                undoBtn.Margin = new Thickness(10, 0, 0, 0);
                undoBtn.VerticalAlignment = VerticalAlignment.Center;
                undoBtn.Foreground = System.Windows.Media.Brushes.White;
                undoBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 130, 246));
                undoBtn.BorderThickness = new Thickness(0);
                undoBtn.Template = MakeToastButtonTemplate();
                undoBtn.Click += delegate
                {
                    try { toast.Close(); } catch { }
                    Undo();
                };
                System.Windows.Controls.Grid.SetColumn(undoBtn, 1);
                grid.Children.Add(undoBtn);
                b.Child = grid;
            }
            else
            {
                b.Child = tb;
            }
            toast.Content = b;

            Rect wa = SystemParameters.WorkArea;
            toast.Left = wa.Right - toast.Width - 22;
            toast.Top = wa.Bottom - toast.Height - 22;
            toast.Show();

            DispatcherTimer timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(withUndo ? 4.5 : 2.6);
            timer.Tick += delegate(object s, EventArgs e) { timer.Stop(); try { toast.Close(); } catch { } };
            timer.Start();
        }

        private static System.Windows.Controls.ControlTemplate MakeToastButtonTemplate()
        {
            System.Windows.Controls.ControlTemplate tpl = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
            border.SetValue(System.Windows.Controls.Border.PaddingProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Control.PaddingProperty));
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
            cp.SetValue(System.Windows.Controls.ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(System.Windows.Controls.ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;
            Trigger hover = new Trigger { Property = System.Windows.UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty,
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235))));
            tpl.Triggers.Add(hover);
            return tpl;
        }

        public void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            try { SaveNow(); } catch { }
            try { if (_saveTimer != null) _saveTimer.Stop(); } catch { }
            try { if (_fullscreenTimer != null) _fullscreenTimer.Stop(); } catch { }
            try { if (_desktopRaiseTimer != null) _desktopRaiseTimer.Stop(); } catch { }
            try { if (_displayChangeTimer != null) _displayChangeTimer.Stop(); } catch { }
            try { if (_guideOverlay != null) _guideOverlay.Close(); } catch { }
            try { if (_winEventHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_winEventHook); } catch { }
            _winEventHook = IntPtr.Zero;
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
            try { NativeMethods.UnregisterHotKey(_hotkeySource.Handle, HotkeyId); } catch { }
            if (_hotkeySource != null) { _hotkeySource.Dispose(); _hotkeySource = null; }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            foreach (FenceWindow w in _windows.ToList()) w.Close();
            System.Windows.Application.Current.Shutdown();
        }

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            WriteErrorLog(e.Exception);
            e.Handled = true;
        }

        public static void WriteErrorLog(Exception ex)
        {
            try
            {
                Storage.EnsureDirectories();
                File.AppendAllText(Path.Combine(Storage.DataRoot, "error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex.ToString() + "\r\n\r\n");
            }
            catch { }
        }
    }

    public static class Program
    {
        private const string MutexName = "Local\\DeskGrid_Fences_SingleInstance_8C4A2F";

        [STAThread]
        public static void Main()
        {
            bool createdNew;
            Mutex mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                System.Windows.MessageBox.Show("「桌面格子」已经在运行中。\r\n\r\n你可以按 Ctrl+Alt+G 显示/隐藏分区，或在右下角系统托盘找到它。", "桌面格子");
                return;
            }

            try
            {
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    AppController.WriteErrorLog(e.ExceptionObject as Exception);
                };

                System.Windows.Application app = new System.Windows.Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                AppController controller = new AppController();
                controller.Start();
                app.Run();
                GC.KeepAlive(mutex);
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Close();
            }
        }
    }
}