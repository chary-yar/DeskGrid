using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DeskGrid
{
    /// <summary>轻量过渡动画与平滑滚动。系统关闭动画时全部自动退化为即时切换。</summary>
    public static class UiFx
    {
        public static bool AnimationsEnabled
        {
            get
            {
                try { return SystemParameters.ClientAreaAnimation; }
                catch { return true; }
            }
        }

        private static IEasingFunction EaseOut()
        {
            return new CubicEase { EasingMode = EasingMode.EaseOut };
        }

        /// <summary>对 SolidColorBrush 的颜色做缓动；画刷被冻结、动画关闭或元素尚未加载时直接替换。</summary>
        public static void TweenBrush(DependencyObject target, DependencyProperty prop, Color to, int ms)
        {
            if (target == null) return;
            SolidColorBrush current = target.GetValue(prop) as SolidColorBrush;
            FrameworkElement fe = target as FrameworkElement;
            bool loaded = fe == null || fe.IsLoaded;
            if (!AnimationsEnabled || current == null || current.IsFrozen || ms <= 0 || !loaded)
            {
                target.SetValue(prop, new SolidColorBrush(to));
                return;
            }
            ColorAnimation anim = new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut() };
            current.BeginAnimation(SolidColorBrush.ColorProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        /// <summary>对 double 依赖属性做缓动；动画关闭时立即赋值并触发 completed。</summary>
        public static void AnimateDouble(DependencyObject target, DependencyProperty prop, double to, int ms, EventHandler completed)
        {
            if (target == null) return;
            FrameworkElement fe = target as FrameworkElement;
            bool loaded = fe == null || fe.IsLoaded;
            if (!AnimationsEnabled || ms <= 0 || !loaded)
            {
                target.SetValue(prop, to);
                if (completed != null) completed(null, EventArgs.Empty);
                return;
            }
            DoubleAnimation anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut() };
            if (completed != null) anim.Completed += completed;
            if (target is UIElement)
                ((UIElement)target).BeginAnimation(prop, anim, HandoffBehavior.SnapshotAndReplace);
            else if (target is Animatable)
                ((Animatable)target).BeginAnimation(prop, anim, HandoffBehavior.SnapshotAndReplace);
            else
                target.SetValue(prop, to);
        }

        public static void StopAnimation(DependencyObject target, DependencyProperty prop)
        {
            try
            {
                if (target is UIElement) ((UIElement)target).BeginAnimation(prop, null);
                else if (target is Animatable) ((Animatable)target).BeginAnimation(prop, null);
            }
            catch { }
        }

        /// <summary>
        /// 让右键菜单及其子菜单的弹出窗口也处于置顶层（排在分区窗口之上）。
        /// 分区在「桌面模式」或勾选「此分区总在最前」时是置顶窗口，而 WPF 菜单弹出层默认会排在它下面，
        /// 导致右键菜单被分区窗口挡住一部分、点不到。挂在 Opened / SubmenuOpened 上把弹出层提到最顶。
        /// </summary>
        public static void EnsureMenuOnTop(ContextMenu menu)
        {
            if (menu == null) return;
            menu.Opened += delegate
            {
                Dispatcher d = menu.Dispatcher;
                d.BeginInvoke(new Action(delegate { PopupToTop(menu, 0); }), DispatcherPriority.Input);
                menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e)
                {
                    MenuItem mi = (s as MenuItem) ?? (e.OriginalSource as MenuItem);
                    if (mi == null) return;
                    d.BeginInvoke(new Action(delegate
                    {
                        Popup popup = null;
                        try { if (mi.Template != null) popup = mi.Template.FindName("PART_Popup", mi) as Popup; }
                        catch { }
                        if (popup != null && popup.Child != null) PopupToTop(popup.Child, 0);
                    }), DispatcherPriority.Input);
                }), true);
            };
        }

        private static void PopupToTop(Visual visual, int attempt)
        {
            if (visual == null) return;
            try
            {
                HwndSource src = PresentationSource.FromVisual(visual) as HwndSource;
                if (src != null && src.Handle != IntPtr.Zero)
                {
                    NativeMethods.SetWindowPos(src.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                    return;
                }
                // 弹出层刚创建时偶尔还拿不到 HwndSource，退后一点再试几次
                if (attempt < 4 && visual.Dispatcher != null)
                {
                    visual.Dispatcher.BeginInvoke(new Action(delegate { PopupToTop(visual, attempt + 1); }), DispatcherPriority.Loaded);
                }
            }
            catch { }
        }
    }

    /// <summary>滚轮平滑滚动：目标偏移 + 指数趋近，尊重系统动画开关。</summary>
    public class SmoothScroller
    {
        private readonly ScrollViewer _sv;
        private readonly DispatcherTimer _timer;
        private double _target;
        private bool _selfScrolling;

        public SmoothScroller(ScrollViewer sv)
        {
            _sv = sv;
            _target = sv.VerticalOffset;
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _timer.Tick += OnTick;
            sv.PreviewMouseWheel += OnWheel;
            sv.ScrollChanged += OnScrollChanged;
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) return; // Ctrl+滚轮交给图标大小
            if (!UiFx.AnimationsEnabled) return; // 关闭动画时用系统默认滚动
            if (_sv.ScrollableHeight <= 0) return;
            _target = Clamp(_target - e.Delta * 0.85);
            if (!_timer.IsEnabled) _timer.Start();
            e.Handled = true;
        }

        private void OnTick(object sender, EventArgs e)
        {
            double cur = _sv.VerticalOffset;
            double diff = _target - cur;
            if (Math.Abs(diff) < 0.6)
            {
                _selfScrolling = true;
                _sv.ScrollToVerticalOffset(_target);
                _selfScrolling = false;
                _timer.Stop();
                return;
            }
            _selfScrolling = true;
            _sv.ScrollToVerticalOffset(cur + diff * 0.28);
            _selfScrolling = false;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // 用户拖动滚动条 / 内容变化时同步目标，避免回跳
            if (!_selfScrolling && Math.Abs(e.VerticalChange) > 0.01)
                _target = Clamp(_sv.VerticalOffset);
            if (e.ExtentHeightChange != 0) _target = Clamp(_target);
        }

        /// <summary>拖拽自动滚动等场景直接微调偏移。</summary>
        public void Nudge(double dy)
        {
            _target = Clamp(_sv.VerticalOffset + dy);
            _selfScrolling = true;
            _sv.ScrollToVerticalOffset(_target);
            _selfScrolling = false;
        }

        public void Reset()
        {
            _target = _sv.VerticalOffset;
            _timer.Stop();
        }

        private double Clamp(double v)
        {
            return Math.Max(0, Math.Min(_sv.ScrollableHeight, v));
        }
    }
}