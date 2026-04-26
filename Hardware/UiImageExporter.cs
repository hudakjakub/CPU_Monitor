using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PcMonitor
{
    public static class UiImageExporter
    {
        public static RenderTargetBitmap ExportStacked(FrameworkElement[] elements)
        {
            if (elements == null)
                return null;

            List<FrameworkElement> visible = new List<FrameworkElement>();
            foreach (FrameworkElement e in elements)
            {
                if (e != null && e.Visibility == Visibility.Visible)
                    visible.Add(e);
            }

            if (visible.Count == 0)
                return null;

            // Make sure WPF has measured/arranged these elements
            foreach (FrameworkElement e in visible)
            {
                e.UpdateLayout();
            }

            // Guard against 0-size visuals (minimized window / not yet rendered)
            double maxW = 0;
            double sumH = 0;

            foreach (FrameworkElement e in visible)
            {
                maxW = Math.Max(maxW, e.ActualWidth);
                sumH += e.ActualHeight;
            }

            double width = maxW;
            double height = sumH;

            var dpi = VisualTreeHelper.GetDpi(visible[0]);
            int pixelWidth = (int)Math.Ceiling(width * dpi.DpiScaleX);
            int pixelHeight = (int)Math.Ceiling(height * dpi.DpiScaleY);

            if (pixelWidth <= 0 || pixelHeight <= 0)
                return null;

            RenderTargetBitmap bmp = new RenderTargetBitmap(
                pixelWidth,
                pixelHeight,
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);

            DrawingVisual dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

                double y = 0;
                foreach (FrameworkElement e in visible)
                {
                    // draw each card as it appears
                    dc.DrawRectangle(new VisualBrush(e), null, new Rect(0, y, width, e.ActualHeight));
                    y += e.ActualHeight;
                }
            }

            bmp.Render(dv);
            return bmp;
        }
    }
}
