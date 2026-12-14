using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace webptool
{
    /// <summary>
    /// 拖拽排序时画在列表上的插入位置横线，告诉用户松手后会落在哪。
    /// 只负责画线，位置由外部按行边界算好后传进来。
    /// </summary>
    internal sealed class InsertionAdorner : Adorner
    {
        private static readonly Pen LinePen = CreatePen();

        private double offsetY;

        public InsertionAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false; // 别抢拖拽的命中测试
        }

        /// <summary>把横线移到指定纵向位置（相对被装饰元素的坐标）。</summary>
        public void MoveTo(double y)
        {
            if (Math.Abs(y - offsetY) < 0.5)
            {
                return;
            }

            offsetY = y;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            double width = AdornedElement.RenderSize.Width;
            if (width <= 0)
            {
                return;
            }

            drawingContext.DrawLine(LinePen, new Point(0, offsetY), new Point(width, offsetY));
        }

        private static Pen CreatePen()
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
            brush.Freeze();

            Pen pen = new Pen(brush, 2);
            pen.Freeze();
            return pen;
        }
    }
}
