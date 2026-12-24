using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Line = System.Windows.Shapes.Line;

namespace DeskGrid
{
    public class GuideLine
    {
        public bool Vertical;
        public double Position;
        public double From;
        public double To;
        public string Label;
    }

    /// <summary>
    /// 拖动/缩放吸附时的参考线 + 位置/尺寸标签。
    /// 性能要点：拆成两个很小的分层窗口，而不是每帧重画整块全屏透明窗口——
    /// 参考线层大小只包住参考线的包围盒，且仅在参考线集合变化时才重画（图元复用）；
    /// 标签层是个固定小窗，自由拖动时每帧只更新它。
    /// </summary>
    public class SnapGuideOverlay
    {
        private const int MaxGuides = 6;
        private const double LineThickness = 1.4;
        private const double Pad = 8;
        private const double TagWindowW = 150;
        private const double TagWindowH = 30;

        private static readonly System.Windows.Media.Brush GuideBrush = MakeBrush();

        private static System.Windows.Media.Brush MakeBrush()
        {
            SolidColorBrush b = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            b.Freeze();
            return b;
        }

        // ---- 参考线层 ----
        private Window _lineWin;
        private Canvas _lineCanvas;
        private readonly Line[] _lines = new Line[MaxGuides];
        private readonly Border[] _tags = new Border[MaxGuides];
        private readonly TextBlock[] _tagTexts = new TextBlock[MaxGuides];
        private string _lastLineKey;
        private double _lastLineL = double.NaN, _lastLineT = double.NaN, _lastLineW = double.NaN, _lastLineH = double.NaN;

        // ---- 标签层 ----
        private Window _tagWin;
        private TextBlock _posTagText;
        private string _lastTagText;
        private double _lastTagL = double.NaN, _lastTagT = double.NaN;

        private static Window MakeOverlayWindow()
        {
            Window w = new Window();
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = System.Windows.Media.Brushes.Transparent;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.Topmost = true;
            w.ResizeMode = ResizeMode.NoResize;
            w.Focusable = false;
            w.IsHitTestVisible = false;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            return w;
        }

        private static void ApplyClickThrough(Window w)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero) return;
                int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
                ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
                ex &= ~NativeMethods.WS_EX_APPWINDOW;
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex);
            }
            catch { }
        }

        private static Border MakeTag(out TextBlock textBlock)
        {
            Border b = new Border();
            b.CornerRadius = new CornerRadius(6);
            b.Background = new SolidColorBrush(Color.FromArgb(235, 28, 34, 48));
            b.BorderBrush = GuideBrush;
            b.BorderThickness = new Thickness(1);
            b.Padding = new Thickness(7, 2, 7, 2);
            b.IsHitTestVisible = false;
            TextBlock t = new TextBlock();
            t.Foreground = System.Windows.Media.Brushes.White;
            t.FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
            t.FontSize = 11;
            b.Child = t;
            textBlock = t;
            return b;
        }

        private void EnsureLineWindow()
        {
            if (_lineWin != null) return;
            Window w = MakeOverlayWindow();
            _lineCanvas = new Canvas();
            _lineCanvas.IsHitTestVisible = false;
            for (int i = 0; i < MaxGuides; i++)
            {
                Line ln = new Line();
                ln.Stroke = GuideBrush;
                ln.StrokeThickness = LineThickness;
                ln.Opacity = 0.95;
                ln.IsHitTestVisible = false;
                ln.Visibility = Visibility.Collapsed;
                _lineCanvas.Children.Add(ln);
                _lines[i] = ln;

                TextBlock tb;
                Border tag = MakeTag(out tb);
                tag.Visibility = Visibility.Collapsed;
                _lineCanvas.Children.Add(tag);
                _tags[i] = tag;
                _tagTexts[i] = tb;
            }
            w.Content = _lineCanvas;
            w.SourceInitialized += delegate { ApplyClickThrough(w); };
            _lineWin = w;
        }

        private void EnsureTagWindow()
        {
            if (_tagWin != null) return;
            Window w = MakeOverlayWindow();
            w.Width = TagWindowW;
            w.Height = TagWindowH;
            TextBlock tb;
            Border b = MakeTag(out tb);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.VerticalAlignment = VerticalAlignment.Top;
            w.Content = b;
            w.SourceInitialized += delegate { ApplyClickThrough(w); };
            _tagWin = w;
            _posTagText = tb;
        }

        private static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private static string BuildKey(List<GuideLine> lines)
        {
            StringBuilder sb = new StringBuilder(96);
            int n = Math.Min(lines.Count, MaxGuides);
            for (int i = 0; i < n; i++)
            {
                GuideLine g = lines[i];
                sb.Append(g.Vertical ? 'V' : 'H');
                sb.Append((int)Math.Round(g.Position));
                sb.Append(',');
                // 线两端按 2 DIP 粒度合并重绘，沿吸附轴拖动时不必每个像素都重画参考线层
                sb.Append((int)Math.Round(g.From / 2.0));
                sb.Append(',');
                sb.Append((int)Math.Round(g.To / 2.0));
                sb.Append(',');
                sb.Append(g.Label);
                sb.Append(';');
            }
            return sb.ToString();
        }

        public void ShowGuides(List<GuideLine> lines, string tagText, Rect anchor)
        {
            double vx = SystemParameters.VirtualScreenLeft;
            double vy = SystemParameters.VirtualScreenTop;
            double vw = Math.Max(1, SystemParameters.VirtualScreenWidth);
            double vh = Math.Max(1, SystemParameters.VirtualScreenHeight);

            // 1) 参考线层：仅在参考线集合变化时重画
            if (lines == null || lines.Count == 0)
            {
                if (_lineWin != null && _lineWin.IsVisible) _lineWin.Hide();
                _lastLineKey = null;
            }
            else
            {
                string key = BuildKey(lines);
                if (key != _lastLineKey)
                {
                    _lastLineKey = key;
                    try { RenderLines(lines, vx, vy, vw, vh); }
                    catch { }
                }
            }

            // 2) 位置 / 尺寸标签层：小窗，随时更新都很便宜
            try { UpdatePosTag(tagText, anchor, vx, vy, vw, vh); }
            catch { }
        }

        private void RenderLines(List<GuideLine> lines, double vx, double vy, double vw, double vh)
        {
            EnsureLineWindow();
            double vx2 = vx + vw, vy2 = vy + vh;
            int n = Math.Min(lines.Count, MaxGuides);

            bool[] vis = new bool[MaxGuides];
            bool[] hasTag = new bool[MaxGuides];
            double[] ax1 = new double[MaxGuides], ay1 = new double[MaxGuides], ax2 = new double[MaxGuides], ay2 = new double[MaxGuides];
            double[] tx = new double[MaxGuides], ty = new double[MaxGuides];

            double bx0 = double.MaxValue, by0 = double.MaxValue, bx1 = double.MinValue, by1 = double.MinValue;
            int visible = 0;

            for (int i = 0; i < n; i++)
            {
                GuideLine g = lines[i];
                double x1, y1, x2, y2;
                if (g.Vertical)
                {
                    if (g.Position < vx - 1 || g.Position > vx2 + 1) continue;
                    double f = Clamp(g.From, vy, vy2), t = Clamp(g.To, vy, vy2);
                    if (t - f < 1) continue;
                    x1 = x2 = Clamp(g.Position, vx, vx2); y1 = f; y2 = t;
                }
                else
                {
                    if (g.Position < vy - 1 || g.Position > vy2 + 1) continue;
                    double f = Clamp(g.From, vx, vx2), t = Clamp(g.To, vx, vx2);
                    if (t - f < 1) continue;
                    y1 = y2 = Clamp(g.Position, vy, vy2); x1 = f; x2 = t;
                }
                vis[i] = true;
                visible++;
                ax1[i] = x1; ay1[i] = y1; ax2[i] = x2; ay2[i] = y2;
                if (x1 < bx0) bx0 = x1;
                if (y1 < by0) by0 = y1;
                if (x2 > bx1) bx1 = x2;
                if (y2 > by1) by1 = y2;

                if (!string.IsNullOrEmpty(g.Label))
                {
                    Border tag = _tags[i];
                    _tagTexts[i].Text = g.Label;
                    tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double w = tag.DesiredSize.Width, h = tag.DesiredSize.Height;
                    double px, py;
                    if (g.Vertical)
                    {
                        px = x1 + 6;
                        if (px + w > vx2 - 2) px = x1 - 6 - w;
                        py = (y1 + y2) / 2 - h / 2;
                    }
                    else
                    {
                        px = (x1 + x2) / 2 - w / 2;
                        py = y1 + 6;
                        if (py + h > vy2 - 2) py = y1 - 6 - h;
                    }
                    px = Clamp(px, vx + 2, Math.Max(vx + 2, vx2 - 2 - w));
                    py = Clamp(py, vy + 2, Math.Max(vy + 2, vy2 - 2 - h));
                    hasTag[i] = true;
                    tx[i] = px; ty[i] = py;
                    if (px < bx0) bx0 = px;
                    if (py < by0) by0 = py;
                    if (px + w > bx1) bx1 = px + w;
                    if (py + h > by1) by1 = py + h;
                }
            }

            if (visible == 0)
            {
                if (_lineWin.IsVisible) _lineWin.Hide();
                return;
            }

            double L = Math.Max(vx, Math.Floor(bx0 - Pad));
            double T = Math.Max(vy, Math.Floor(by0 - Pad));
            double R = Math.Min(vx2, Math.Ceiling(bx1 + Pad));
            double B = Math.Min(vy2, Math.Ceiling(by1 + Pad));
            double W = Math.Max(4, R - L), H = Math.Max(4, B - T);

            if (L != _lastLineL || T != _lastLineT)
            {
                _lineWin.Left = L; _lineWin.Top = T;
                _lastLineL = L; _lastLineT = T;
            }
            if (W != _lastLineW || H != _lastLineH)
            {
                _lineWin.Width = W; _lineWin.Height = H;
                _lastLineW = W; _lastLineH = H;
            }

            for (int i = 0; i < MaxGuides; i++)
            {
                Line ln = _lines[i];
                Border tag = _tags[i];
                if (i < n && vis[i])
                {
                    ln.Visibility = Visibility.Visible;
                    ln.X1 = ax1[i] - L; ln.X2 = ax2[i] - L;
                    ln.Y1 = ay1[i] - T; ln.Y2 = ay2[i] - T;
                    if (hasTag[i])
                    {
                        tag.Visibility = Visibility.Visible;
                        Canvas.SetLeft(tag, tx[i] - L);
                        Canvas.SetTop(tag, ty[i] - T);
                    }
                    else
                    {
                        tag.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    ln.Visibility = Visibility.Collapsed;
                    tag.Visibility = Visibility.Collapsed;
                }
            }

            if (!_lineWin.IsVisible) _lineWin.Show();
        }

        private void UpdatePosTag(string tagText, Rect anchor, double vx, double vy, double vw, double vh)
        {
            if (string.IsNullOrEmpty(tagText))
            {
                if (_tagWin != null && _tagWin.IsVisible) _tagWin.Hide();
                _lastTagText = null;
                return;
            }
            double lx = anchor.Right - 74;
            double ly = anchor.Bottom + 8;
            if (ly + TagWindowH > vy + vh - 2) ly = anchor.Top - TagWindowH - 4;
            double maxX = vx + vw - TagWindowW - 4;
            double maxY = vy + vh - TagWindowH - 4;
            lx = Math.Round(Math.Max(vx + 4, Math.Min(maxX, lx)));
            ly = Math.Round(Math.Max(vy + 4, Math.Min(maxY, ly)));

            if (_tagWin != null && _tagWin.IsVisible && tagText == _lastTagText &&
                Math.Abs(lx - _lastTagL) < 0.5 && Math.Abs(ly - _lastTagT) < 0.5)
                return;

            EnsureTagWindow();
            if (tagText != _lastTagText)
            {
                _posTagText.Text = tagText;
                _lastTagText = tagText;
            }
            if (lx != _lastTagL || ly != _lastTagT)
            {
                _tagWin.Left = lx; _tagWin.Top = ly;
                _lastTagL = lx; _lastTagT = ly;
            }
            if (!_tagWin.IsVisible) _tagWin.Show();
        }

        public void HideGuides()
        {
            if (_lineWin != null && _lineWin.IsVisible) _lineWin.Hide();
            if (_tagWin != null && _tagWin.IsVisible) _tagWin.Hide();
            _lastLineKey = null;
            _lastTagText = null;
            _lastTagL = double.NaN; _lastTagT = double.NaN;
        }

        /// <summary>退出程序时关闭两个覆盖层窗口。</summary>
        public void Close()
        {
            try { if (_lineWin != null) _lineWin.Close(); } catch { }
            try { if (_tagWin != null) _tagWin.Close(); } catch { }
            _lineWin = null;
            _tagWin = null;
        }
    }
}