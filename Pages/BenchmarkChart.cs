using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Orientation = System.Windows.Controls.Orientation;

namespace Warden
{
    /// <summary>
    /// Tek bir çizgi grafiği: silik ızgara, 2 px çizgiler, çizgi sonunda etiket, fareyle dikey çizgi + değerler.
    /// </summary>
    internal sealed class BenchmarkChart
    {
        private const double PadLeft = 46, PadRight = 110, PadTop = 8, PadBottom = 22;

        private readonly FrameworkElement _owner;
        private readonly Canvas _cvs, _hover;
        private List<(string Label, List<(double T, double V)> Points, string Color)> _series = new();
        private string _unit = "";
        private double _minT, _maxT, _minV, _maxV, _left, _top, _width, _height;

        public BenchmarkChart(FrameworkElement owner, Canvas cvs, Canvas hover)
        {
            _owner = owner;
            _cvs = cvs;
            _hover = hover;
            cvs.SizeChanged += (s, e) => Redraw();
            cvs.MouseMove += OnMouseMove;
            cvs.MouseLeave += (s, e) => _hover.Children.Clear();
        }

        private Brush Res(string key) => (Brush)_owner.FindResource(key);
        private double X(double t) => _left + (t - _minT) / (_maxT - _minT) * _width;
        private double Y(double v) => _top + (1 - (v - _minV) / (_maxV - _minV)) * _height;
        private static string FormatT(double t) => $"{(int)t / 60}:{(int)t % 60:00}";
        private static string FormatV(double v) => v.ToString(v >= 100 ? "0" : "0.#");

        public void Render(List<(string, List<(double, double)>, string)> series, string unit)
        {
            _series = series;
            _unit = unit;
            Redraw();
        }

        private void Redraw()
        {
            _cvs.Children.Clear();
            _hover.Children.Clear();
            var all = _series.SelectMany(s => s.Points).ToList();
            double w = _cvs.ActualWidth, h = _cvs.ActualHeight;
            if (all.Count == 0)
            {
                _cvs.Children.Add(new TextBlock { Text = Loc.Get("BenchmarkChartNoData"), Foreground = Res("TxtSecond") });
                return;
            }
            if (w < 120 || h < 60) return;

            _minT = 0;
            _maxT = Math.Max(1, all.Max(p => p.T));
            double lo = all.Min(p => p.V), hi = all.Max(p => p.V);
            double pad = Math.Max((hi - lo) * 0.08, Math.Max(Math.Abs(hi) * 0.02, 1));
            _minV = Math.Max(0, lo - pad);
            _maxV = hi + pad;
            _left = PadLeft;
            _top = PadTop;
            _width = w - PadLeft - PadRight;
            _height = h - PadTop - PadBottom;

            for (int i = 0; i <= 3; i++)
            {
                double v = _minV + (_maxV - _minV) * i / 3, y = Y(v);
                _cvs.Children.Add(new System.Windows.Shapes.Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y, Stroke = Res("Border"), StrokeThickness = 1 });
                var label = new TextBlock { Text = FormatV(v), Foreground = Res("TxtMuted"), FontSize = 11 };
                Canvas.SetLeft(label, 4);
                Canvas.SetTop(label, y - 7);
                _cvs.Children.Add(label);
            }
            foreach (double t in new[] { 0, _maxT / 2, _maxT })
            {
                var label = new TextBlock { Text = FormatT(t), Foreground = Res("TxtMuted"), FontSize = 11 };
                Canvas.SetLeft(label, X(t) - 12);
                Canvas.SetTop(label, _top + _height + 4);
                _cvs.Children.Add(label);
            }

            // Çizgiler ve çizgi sonunda doğrudan etiket (etiketler çakışmasın diye dikeyde aralanır)
            var ends = new List<(double Y, string Text)>();
            foreach (var (label, points, color) in _series)
            {
                if (points.Count == 0) continue;
                var line = new System.Windows.Shapes.Polyline { Stroke = PageBase.BrushFrom(color), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
                foreach (var (t, v) in points) line.Points.Add(new Point(X(t), Y(v)));
                _cvs.Children.Add(line);
                ends.Add((Y(points[^1].V), $"{label} · {FormatV(points[^1].V)} {_unit}"));
            }
            double lastY = double.MinValue;
            foreach (var (y, text) in ends.OrderBy(e => e.Y))
            {
                double top = Math.Max(y - 7, lastY + 14);
                lastY = top;
                var label = new TextBlock { Text = text, Foreground = Res("TxtSecond"), FontSize = 11.5, MaxWidth = PadRight - 10, TextTrimming = TextTrimming.CharacterEllipsis };
                Canvas.SetLeft(label, _left + _width + 8);
                Canvas.SetTop(label, top);
                _cvs.Children.Add(label);
            }
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _hover.Children.Clear();
            if (_series.Count == 0 || _width <= 0) return;
            var pos = e.GetPosition(_cvs);
            if (pos.X < _left || pos.X > _left + _width) return;
            double t = Math.Round(_minT + (pos.X - _left) / _width * (_maxT - _minT));
            double x = X(t);

            _hover.Children.Add(new System.Windows.Shapes.Line { X1 = x, X2 = x, Y1 = _top, Y2 = _top + _height, Stroke = Res("TxtMuted"), StrokeThickness = 1 });

            var tip = new StackPanel();
            tip.Children.Add(new TextBlock { Text = FormatT(t), Foreground = Res("TxtSecond"), FontSize = 11.5, Margin = new Thickness(0, 0, 0, 3) });
            foreach (var (label, points, color) in _series)
            {
                if (points.Count == 0) continue;
                var nearest = points.OrderBy(p => Math.Abs(p.T - t)).First();
                if (Math.Abs(nearest.T - t) > 2) continue;

                // 8 px işaret, zemin renginde 2 px halka
                var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = PageBase.BrushFrom(color), Stroke = Res("BgCard"), StrokeThickness = 2 };
                Canvas.SetLeft(dot, X(nearest.T) - 4);
                Canvas.SetTop(dot, Y(nearest.V) - 4);
                _hover.Children.Add(dot);

                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new System.Windows.Shapes.Rectangle { Width = 8, Height = 8, RadiusX = 2, RadiusY = 2, Fill = PageBase.BrushFrom(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                row.Children.Add(new TextBlock { Text = $"{label}: {FormatV(nearest.V)} {_unit}", Foreground = Res("TxtPrimary"), FontSize = 11.5 });
                tip.Children.Add(row);
            }

            var box = new Border { Background = Res("BgInput"), BorderBrush = Res("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 6), Child = tip };
            box.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = x + 12;
            if (left + box.DesiredSize.Width > _cvs.ActualWidth) left = x - 12 - box.DesiredSize.Width;
            Canvas.SetLeft(box, Math.Max(0, left));
            Canvas.SetTop(box, _top);
            _hover.Children.Add(box);
        }
    }
}
