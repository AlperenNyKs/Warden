using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Warden
{
    /// <summary>
    /// Parçalı sıcaklık göstergesi: 0–100 °C, sınır kırmızı çizgiyle işaretli. Sınıra ulaşınca dolu parçalar kırmızı olur.
    /// </summary>
    public sealed class SegmentGauge : FrameworkElement
    {
        private const int Segments = 40;
        private const double StartAngle = 135, Sweep = 270;

        /// <summary>Dolu parçaların rengi.</summary>
        public Brush Fill { get; set; } = System.Windows.Media.Brushes.Orange;

        private double? _value;
        private int _limit = 100;

        public void Set(double? value, int limit)
        {
            _value = value is > 0 ? value : null;
            _limit = limit;
            System.Windows.Automation.AutomationProperties.SetName(this, _value is double v ? $"{v:0} °C" : "–");
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size < 20) return;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            double outer = size / 2 - 5, inner = outer - size * 0.085, width = size * 0.026;
            var red = (Brush)FindResource("Red");
            var on = _value >= _limit ? red : Fill;
            var off = (Brush)FindResource("BorderLight");
            int limitAt = (int)Math.Round(Math.Clamp(_limit, 0, 100) / 100.0 * (Segments - 1));

            for (int i = 0; i < Segments; i++)
            {
                double part = i / (double)(Segments - 1);
                double angle = (StartAngle + part * Sweep) * Math.PI / 180;
                bool limit = i == limitAt;
                var brush = limit ? red : _value is double v && part <= v / 100 ? on : off;
                Point At(double r) => new(center.X + Math.Cos(angle) * r, center.Y + Math.Sin(angle) * r);
                dc.DrawLine(new Pen(brush, width), At(inner), At(limit ? outer + 5 : outer));
            }

            var text = new FormattedText(_value is double t ? $"{Math.Round(t)}°" : "–", CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface((System.Windows.Media.FontFamily)FindResource("DisplayFont"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                size * 0.25, _value >= _limit ? red : (Brush)FindResource("TxtPrimary"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }
    }
}
