namespace ProdKeeper;

internal static class ReportPalette
{
    internal static readonly (string Dark, string Light)[] Series =
    [
        ("#EDEDEF", "#151517"),
        ("#8E9099", "#62646D"),
        ("#5C5E67", "#92949D"),
        ("#3A3A40", "#C4C5CC")
    ];

    internal static bool IsDark => (Application.Current?.RequestedTheme ?? AppTheme.Dark) != AppTheme.Light;
    internal static Color SeriesColor(int index) => Color.FromArgb(IsDark ? Series[index].Dark : Series[index].Light);
    internal static Color Grid => Color.FromArgb(IsDark ? "#1E1E22" : "#E5E5E9");
    internal static Color AxisText => Color.FromArgb(IsDark ? "#8E9099" : "#62646D");
}

internal sealed class ChartView : GraphicsView
{
    public ChartView(IReadOnlyList<string> categories, IReadOnlyList<IReadOnlyList<int>> series, bool line = false)
    {
        Drawable = new ChartDrawable(categories, series, line);
        HeightRequest = 230;
        BackgroundColor = Colors.Transparent;
    }
}

internal sealed class ChartDrawable(IReadOnlyList<string> categories, IReadOnlyList<IReadOnlyList<int>> series, bool line) : IDrawable
{
    public void Draw(ICanvas canvas, RectF rect)
    {
        if (rect.Width < 80 || rect.Height < 80 || categories.Count == 0 || series.Count == 0)
            return;
        double max = 0;
        for (var i = 0; i < categories.Count; i++)
        {
            if (line)
                max = Math.Max(max, series[0][i]);
            else
                foreach (var values in series)
                    max = Math.Max(max, values[i]);
        }
        var (scaleMax, step) = NiceScale(max);

        const float left = 42, right = 8, top = 10, bottom = 26;
        var plotWidth = rect.Width - left - right;
        var plotHeight = rect.Height - top - bottom;
        float Y(double value) => top + plotHeight - (float)(value / scaleMax) * plotHeight;
        var baseline = Y(0);
        var slot = plotWidth / Math.Max(1, categories.Count);
        float CX(int index) => left + slot * (index + 0.5f);

        canvas.Antialias = true;
        canvas.FontSize = 11;
        canvas.StrokeSize = 1;
        for (double v = 0; v <= scaleMax + 1e-9; v += step)
        {
            canvas.StrokeColor = ReportPalette.Grid;
            canvas.DrawLine(left, Y(v), rect.Width - right, Y(v));
            canvas.FontColor = ReportPalette.AxisText;
            canvas.DrawString(FormatNumber(v), 0, Y(v) - 7, left - 6, 14,
                HorizontalAlignment.Right, VerticalAlignment.Center);
        }
        var every = Math.Max(1, (int)Math.Ceiling(categories.Count / Math.Max(1, Math.Floor(plotWidth / 52))));
        for (var i = 0; i < categories.Count; i++)
        {
            if (i % every != 0)
                continue;
            canvas.FontColor = ReportPalette.AxisText;
            canvas.DrawString(categories[i], CX(i) - slot, rect.Height - bottom + 6, slot * 2, 16,
                HorizontalAlignment.Center, VerticalAlignment.Center);
        }

        if (line)
            DrawLine(canvas, Y, baseline, slot, CX);
        else
            DrawBars(canvas, Y, baseline, slot, CX);
    }

    private void DrawLine(ICanvas canvas, Func<double, float> Y, float baseline, float slot, Func<int, float> CX)
    {
        var values = series[0];
        if (values.Count == 0)
            return;
        var color = ReportPalette.SeriesColor(0);
        var area = new PathF();
        area.MoveTo(CX(0), baseline);
        for (var i = 0; i < values.Count; i++)
            area.LineTo(CX(i), Y(values[i]));
        area.LineTo(CX(values.Count - 1), baseline);
        area.Close();
        canvas.FillColor = color;
        canvas.Alpha = 0.12f;
        canvas.FillPath(area);
        canvas.Alpha = 1f;

        if (values.Count > 1)
        {
            var stroke = new PathF();
            stroke.MoveTo(CX(0), Y(values[0]));
            for (var i = 1; i < values.Count; i++)
                stroke.LineTo(CX(i), Y(values[i]));
            canvas.StrokeColor = color;
            canvas.StrokeSize = 2;
            canvas.DrawPath(stroke);
        }
        var last = values.Count - 1;
        canvas.FillColor = color;
        canvas.FillCircle(CX(last), Y(values[last]), 4);
    }

    private void DrawBars(ICanvas canvas, Func<double, float> Y, float baseline, float slot, Func<int, float> CX)
    {
        var count = series.Count;
        var barWidth = Math.Max(2, Math.Min(count > 1 ? 16 : 26, slot * 0.78f / count - (count > 1 ? 2 : 0)));
        var gap = count > 1 ? 2 : 0;
        var groupWidth = barWidth * count + gap * (count - 1);
        for (var i = 0; i < categories.Count; i++)
        {
            var x = CX(i) - groupWidth / 2f;
            for (var j = 0; j < count; j++)
            {
                var value = series[j][i];
                if (value > 0)
                {
                    var height = Math.Max(1.5f, baseline - Y(value));
                    canvas.FillColor = ReportPalette.SeriesColor(j);
                    canvas.FillPath(BarPath(x, baseline - height, barWidth, height, 3));
                }
                x += barWidth + gap;
            }
        }
    }

    private static PathF BarPath(float x, float y, float width, float height, float radius)
    {
        var r = Math.Min(radius, Math.Min(width / 2, height));
        var path = new PathF();
        path.MoveTo(x, y + height);
        path.LineTo(x, y + r);
        path.QuadTo(x, y, x + r, y);
        path.LineTo(x + width - r, y);
        path.QuadTo(x + width, y, x + width, y + r);
        path.LineTo(x + width, y + height);
        path.Close();
        return path;
    }

    private static (double Max, double Step) NiceScale(double max)
    {
        if (max <= 0)
            return (4, 1);
        var raw = max / 4;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = Math.Max(1, new[] { 1, 2, 5, 10 }.Select(k => k * p).First(s => s >= raw));
        return (Math.Ceiling(max / step) * step, step);
    }

    private static string FormatNumber(double value) => value switch
    {
        >= 1e6 => $"{value / 1e6:0.#}M",
        >= 1e4 => $"{value / 1e3:0.#}k",
        _ => value.ToString("0")
    };
}
