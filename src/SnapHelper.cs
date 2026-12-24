using System;
using System.Collections.Generic;
using System.Windows;

namespace DeskGrid
{
    /// <summary>
    /// 分区拖动 / 缩放时的边缘吸附计算（纯逻辑，便于测试）。
    /// 吸附目标：屏幕工作区边缘与中线、其他分区的边缘 / 中线，以及与其他分区保持默认间距 Gap 的位置。
    /// Guided 变体额外返回参考线，供拖动时可视化。
    /// </summary>
    public static class SnapHelper
    {
        public const double DefaultThreshold = 10.0;
        public const double Gap = 12.0;

        private struct Cand
        {
            public double Target;
            public GuideLine Guide;
            public Cand(double target, GuideLine guide) { Target = target; Guide = guide; }
        }

        public static void SnapMove(ref double left, ref double top, double width, double height,
            IList<Rect> others, Rect workArea, double threshold)
        {
            List<GuideLine> ignored;
            SnapMoveGuided(ref left, ref top, width, height, others, workArea, threshold, out ignored);
        }

        public static void SnapMoveGuided(ref double left, ref double top, double width, double height,
            IList<Rect> others, Rect workArea, double threshold, out List<GuideLine> guides)
        {
            guides = new List<GuideLine>();
            if (threshold <= 0) return;

            List<Cand> leftT = new List<Cand>();
            List<Cand> rightT = new List<Cand>();
            List<Cand> centerXT = new List<Cand>();
            List<Cand> topT = new List<Cand>();
            List<Cand> bottomT = new List<Cand>();
            List<Cand> centerYT = new List<Cand>();

            leftT.Add(new Cand(workArea.Left, VLine(workArea.Left, workArea.Top, workArea.Bottom, null)));
            rightT.Add(new Cand(workArea.Right, VLine(workArea.Right, workArea.Top, workArea.Bottom, null)));
            centerXT.Add(new Cand(workArea.Left + workArea.Width / 2.0, VLine(workArea.Left + workArea.Width / 2.0, workArea.Top, workArea.Bottom, null)));
            topT.Add(new Cand(workArea.Top, HLine(workArea.Top, workArea.Left, workArea.Right, null)));
            bottomT.Add(new Cand(workArea.Bottom, HLine(workArea.Bottom, workArea.Left, workArea.Right, null)));
            centerYT.Add(new Cand(workArea.Top + workArea.Height / 2.0, HLine(workArea.Top + workArea.Height / 2.0, workArea.Left, workArea.Right, null)));

            if (others != null)
            {
                foreach (Rect o in others)
                {
                    double vFrom = Math.Min(top, o.Top) - 10;
                    double vTo = Math.Max(top + height, o.Bottom) + 10;
                    double hFrom = Math.Min(left, o.Left) - 10;
                    double hTo = Math.Max(left + width, o.Right) + 10;
                    string gapLabel = "间距 " + (int)Gap + " px";

                    leftT.Add(new Cand(o.Left, VLine(o.Left, vFrom, vTo, null)));
                    leftT.Add(new Cand(o.Right + Gap, VLine(o.Right, vFrom, vTo, gapLabel)));
                    rightT.Add(new Cand(o.Right, VLine(o.Right, vFrom, vTo, null)));
                    rightT.Add(new Cand(o.Left - Gap, VLine(o.Left, vFrom, vTo, gapLabel)));
                    centerXT.Add(new Cand(o.Left + o.Width / 2.0, VLine(o.Left + o.Width / 2.0, vFrom, vTo, null)));

                    topT.Add(new Cand(o.Top, HLine(o.Top, hFrom, hTo, null)));
                    topT.Add(new Cand(o.Bottom + Gap, HLine(o.Bottom, hFrom, hTo, gapLabel)));
                    bottomT.Add(new Cand(o.Bottom, HLine(o.Bottom, hFrom, hTo, null)));
                    bottomT.Add(new Cand(o.Top - Gap, HLine(o.Top, hFrom, hTo, gapLabel)));
                    centerYT.Add(new Cand(o.Top + o.Height / 2.0, HLine(o.Top + o.Height / 2.0, hFrom, hTo, null)));
                }
            }

            GuideLine gx, gy;
            double dx = BestDeltaGuided(left, leftT, left + width, rightT, left + width / 2.0, centerXT, threshold, out gx);
            double dy = BestDeltaGuided(top, topT, top + height, bottomT, top + height / 2.0, centerYT, threshold, out gy);
            if (gx != null) { left += dx; guides.Add(gx); }
            if (gy != null) { top += dy; guides.Add(gy); }
        }

        private static GuideLine VLine(double x, double from, double to, string label)
        {
            return new GuideLine { Vertical = true, Position = x, From = from, To = to, Label = label };
        }

        private static GuideLine HLine(double y, double from, double to, string label)
        {
            return new GuideLine { Vertical = false, Position = y, From = from, To = to, Label = label };
        }

        private static double BestDeltaGuided(double lineA, List<Cand> targetsA, double lineB, List<Cand> targetsB,
            double centerLine, List<Cand> centerTargets, double threshold, out GuideLine guide)
        {
            guide = null;
            double best = 0;
            double bestAbs = double.MaxValue;
            ConsiderGuided(lineA, targetsA, threshold, ref best, ref bestAbs, ref guide);
            ConsiderGuided(lineB, targetsB, threshold, ref best, ref bestAbs, ref guide);
            ConsiderGuided(centerLine, centerTargets, threshold, ref best, ref bestAbs, ref guide);
            return best;
        }

        private static void ConsiderGuided(double line, List<Cand> targets, double threshold,
            ref double best, ref double bestAbs, ref GuideLine guide)
        {
            for (int j = 0; j < targets.Count; j++)
            {
                double d = targets[j].Target - line;
                double ad = Math.Abs(d);
                if (ad <= threshold + 0.0001 && ad < bestAbs - 0.0001)
                {
                    bestAbs = ad; best = d; guide = targets[j].Guide;
                }
            }
        }

        public static double SnapResizeWidth(double left, double width, IList<Rect> others, Rect workArea,
            double threshold, double minWidth)
        {
            GuideLine g;
            return SnapResizeWidthGuided(left, width, others, workArea, threshold, minWidth, out g);
        }

        public static double SnapResizeWidthGuided(double left, double width, IList<Rect> others, Rect workArea,
            double threshold, double minWidth, out GuideLine guide)
        {
            guide = null;
            if (threshold <= 0) return width;
            double right = left + width;
            double best = 0;
            double bestAbs = double.MaxValue;
            ConsiderResize(right, workArea.Right, left, minWidth, threshold, ref best, ref bestAbs,
                ref guide, VLine(workArea.Right, workArea.Top, workArea.Bottom, null));
            if (others != null)
            {
                foreach (Rect o in others)
                {
                    ConsiderResize(right, o.Left - Gap, left, minWidth, threshold, ref best, ref bestAbs,
                        ref guide, VLine(o.Left, workArea.Top, workArea.Bottom, "间距 " + (int)Gap + " px"));
                    ConsiderResize(right, o.Left, left, minWidth, threshold, ref best, ref bestAbs,
                        ref guide, VLine(o.Left, workArea.Top, workArea.Bottom, null));
                    ConsiderResize(right, o.Right, left, minWidth, threshold, ref best, ref bestAbs,
                        ref guide, VLine(o.Right, workArea.Top, workArea.Bottom, null));
                }
            }
            return width + best;
        }

        public static double SnapResizeHeight(double top, double height, IList<Rect> others, Rect workArea,
            double threshold, double minHeight)
        {
            GuideLine g;
            return SnapResizeHeightGuided(top, height, others, workArea, threshold, minHeight, out g);
        }

        public static double SnapResizeHeightGuided(double top, double height, IList<Rect> others, Rect workArea,
            double threshold, double minHeight, out GuideLine guide)
        {
            guide = null;
            if (threshold <= 0) return height;
            double bottom = top + height;
            double best = 0;
            double bestAbs = double.MaxValue;
            ConsiderResize(bottom, workArea.Bottom, top, minHeight, threshold, ref best, ref bestAbs,
                ref guide, HLine(workArea.Bottom, workArea.Left, workArea.Right, null));
            if (others != null)
            {
                foreach (Rect o in others)
                {
                    ConsiderResize(bottom, o.Top - Gap, top, minHeight, threshold, ref best, ref bestAbs,
                        ref guide, HLine(o.Top, workArea.Left, workArea.Right, "间距 " + (int)Gap + " px"));
                    ConsiderResize(bottom, o.Top, top, minHeight, threshold, ref best, ref bestAbs,
                        ref guide, HLine(o.Top, workArea.Left, workArea.Right, null));
                    ConsiderResize(bottom, o.Bottom, top, minHeight, threshold, ref best, ref bestAbs,
                        ref guide, HLine(o.Bottom, workArea.Left, workArea.Right, null));
                }
            }
            return height + best;
        }

        private static void ConsiderResize(double line, double target, double origin, double minSize, double threshold,
            ref double best, ref double bestAbs, ref GuideLine guide, GuideLine candidate)
        {
            double d = target - line;
            double size = (line - origin) + d;
            if (size < minSize) return;
            double ad = Math.Abs(d);
            if (ad <= threshold + 0.0001 && ad < bestAbs - 0.0001)
            {
                bestAbs = ad;
                best = d;
                guide = candidate;
            }
        }
    }
}