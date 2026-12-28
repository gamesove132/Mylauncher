using System;
using System.Windows;
using System.Windows.Controls;

namespace MyLauncher.App.UI
{
    /// <summary>Дві рівні колонки, а на вузькому вікні - одна під одною, щоб нічого не обрізалось.</summary>
    public class AdaptiveColumns : Panel
    {
        public double MinColumnWidth { get; set; }
        public double Gap { get; set; }

        public AdaptiveColumns()
        {
            MinColumnWidth = 300;
            Gap = 12;
        }

        int Columns(double width) { return width >= MinColumnWidth * 2 + Gap ? 2 : 1; }

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? MinColumnWidth * 2 + Gap : available.Width;
            int columns = Columns(width);
            double column = Math.Max(0, (width - Gap * (columns - 1)) / columns), total = 0, row = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                var child = InternalChildren[i];
                child.Measure(new Size(column, double.PositiveInfinity));
                row = Math.Max(row, child.DesiredSize.Height);
                if (i % columns == columns - 1 || i == InternalChildren.Count - 1) { total += row; row = 0; }
            }
            return new Size(width, total);
        }

        protected override Size ArrangeOverride(Size final)
        {
            int columns = Columns(final.Width);
            double column = Math.Max(0, (final.Width - Gap * (columns - 1)) / columns), top = 0;
            for (int start = 0; start < InternalChildren.Count; start += columns)
            {
                double height = 0;
                for (int i = start; i < start + columns && i < InternalChildren.Count; i++)
                    height = Math.Max(height, InternalChildren[i].DesiredSize.Height);
                for (int i = start; i < start + columns && i < InternalChildren.Count; i++)
                    InternalChildren[i].Arrange(new Rect((i - start) * (column + Gap), top, column, height));
                top += height;
            }
            return final;
        }
    }
}
