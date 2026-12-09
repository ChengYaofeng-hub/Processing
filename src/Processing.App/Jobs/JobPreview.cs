using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Processing.Core.Jobs;

namespace Processing.App.Jobs;

public sealed class JobPreview : FrameworkElement
{
    private static readonly Brush GridBrush = Brush(34, 58, 75);
    private static readonly Brush LabelBrush = Brush(170, 195, 212);
    private static readonly Brush DotBrush = Brush(116, 225, 160);
    private static readonly Brush SelectedBrush = Brush(255, 200, 111);
    private static readonly Pen GridPen = new(GridBrush, 1);
    private static readonly Pen ScanPen = new(Brush(73, 203, 231), 1.7);
    private static readonly Pen TravelPen = new(Brush(130, 152, 171), 1) { DashStyle = DashStyles.Dash };
    private static readonly Pen FocusPen = new(SelectedBrush, 2.4);
    private JobLayer? _layer;
    private TackStep[] _tacks = [];
    private ScanStep[] _scans = [];
    private JobStep? _selection;
    private (Point2 Min, Point2 Max)? _bounds;

    internal void Display(JobNode? node)
    {
        _selection = node?.Step;
        if (!ReferenceEquals(_layer, node?.Layer))
        {
            _layer = node?.Layer;
            _tacks = _layer?.Steps.OfType<TackStep>().ToArray() ?? [];
            _scans = _layer?.Steps.OfType<ScanStep>().ToArray() ?? [];
            _bounds = Bounds(_tacks.SelectMany(step => step.Points)
                .Concat(_scans.SelectMany(step => step.Paths).SelectMany(path => path.Points)));
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (ActualWidth < 150 || ActualHeight < 100)
            return;
        if (_bounds is not { } bounds)
        {
            var text = Label("此层暂无激光点或折线");
            context.DrawText(text, new((ActualWidth - text.Width) / 2, (ActualHeight - text.Height) / 2));
            return;
        }

        var chart = new Rect(60, 12, ActualWidth - 77, ActualHeight - 45);
        var center = new Point2(bounds.Min.X / 2 + bounds.Max.X / 2, bounds.Min.Y / 2 + bounds.Max.Y / 2);
        var spanX = Math.Max(Math.Abs(bounds.Max.X - center.X), 0.5);
        var spanY = Math.Max(Math.Abs(bounds.Max.Y - center.Y), 0.5);
        var scale = Math.Min(chart.Width * 0.43 / spanX, chart.Height * 0.43 / spanY);
        Point Screen(Point2 point) => new(chart.Left + chart.Width / 2 + (point.X - center.X) * scale,
            chart.Top + chart.Height / 2 - (point.Y - center.Y) * scale);
        for (var index = 0; index <= 5; index++)
        {
            var fraction = index / 5d;
            var x = chart.Left + chart.Width * fraction;
            var y = chart.Top + chart.Height * fraction;
            context.DrawLine(GridPen, new(x, chart.Top), new(x, chart.Bottom));
            context.DrawLine(GridPen, new(chart.Left, y), new(chart.Right, y));
            var xLabel = Label(Tick(center.X + (fraction - 0.5) * (chart.Width / scale)));
            var yLabel = Label(Tick(center.Y + (0.5 - fraction) * (chart.Height / scale)));
            context.DrawText(xLabel, new(Math.Clamp(x - xLabel.Width / 2, 0, ActualWidth - xLabel.Width), chart.Bottom + 6));
            context.DrawText(yLabel, new(Math.Max(1, chart.Left - yLabel.Width - 6), y - yLabel.Height / 2));
        }

        // 像素映射只用于画面等比例缩放。点、折线和关光段均来自原包。
        context.PushClip(new RectangleGeometry(chart));
        foreach (var scan in _scans)
        foreach (var path in scan.Paths)
        {
            var geometry = new StreamGeometry();
            using (var figure = geometry.Open())
            {
                figure.BeginFigure(Screen(path.Points[0]), isFilled: false, isClosed: false);
                for (var index = 1; index < path.Points.Count; index++)
                    figure.LineTo(Screen(path.Points[index]), isStroked: true, isSmoothJoin: false);
            }
            var pen = !path.LaserOn ? TravelPen : ReferenceEquals(scan, _selection) ? FocusPen : ScanPen;
            context.DrawGeometry(null, pen, geometry);
        }
        foreach (var tack in _tacks)
        {
            var selected = ReferenceEquals(tack, _selection);
            foreach (var point in tack.Points)
                context.DrawEllipse(selected ? SelectedBrush : DotBrush, null, Screen(point), selected ? 4.5 : 3, selected ? 4.5 : 3);
        }
        context.Pop();
    }

    private FormattedText Label(string value) => new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface("Microsoft YaHei UI"), 11, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static string Tick(double value) => value.ToString("G5", CultureInfo.InvariantCulture);

    private static SolidColorBrush Brush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static (Point2 Min, Point2 Max)? Bounds(IEnumerable<Point2> points)
    {
        using var cursor = points.GetEnumerator();
        if (!cursor.MoveNext())
            return null;
        var min = cursor.Current;
        var max = cursor.Current;
        while (cursor.MoveNext())
        {
            var point = cursor.Current;
            min = new(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y));
            max = new(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y));
        }
        return (min, max);
    }
}
