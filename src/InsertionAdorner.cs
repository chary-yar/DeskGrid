using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace DeskGrid
{
    /// <summary>
    /// 拖拽排序时的插入位置提示线（不占用布局空间，不会引起图标抖动）
    /// </summary>
    public class InsertionAdorner : Adorner
    {
        private readonly bool _vertical;
        private readonly bool _after;
        private readonly Brush _brush;

        public bool After { get { return _after; } }

        public InsertionAdorner(UIElement adornedElement, bool vertical, bool after, Brush brush)
            : base(adornedElement)
        {
            _vertical = vertical;
            _after = after;
            _brush = brush;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = AdornedElement.RenderSize.Width;
            double h = AdornedElement.RenderSize.Height;
            Pen pen = new Pen(_brush, 3.0);
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            if (_vertical)
            {
                double x = _after ? w - 1.5 : 1.5;
                dc.DrawLine(pen, new Point(x, 6), new Point(x, h - 6));
            }
            else
            {
                double y = _after ? h - 1.5 : 1.5;
                dc.DrawLine(pen, new Point(6, y), new Point(w - 6, y));
            }
        }
    }
}