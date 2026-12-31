using System.Globalization;
using System.Text;

namespace ExitPilot.Tools;

/// <summary>A small SVG chart with one time axis and one value axis. The same data always gives the same file.</summary>
internal sealed class Picture
{
    public const string Blue = "#257de0";
    public const string Orange = "#f47230";

    private const string Ink = "#191919";
    private const string Soft = "#666666";
    private const string Grid = "#e7e7e7";
    private const int Width = 920;
    private const int Height = 430;
    private const int Left = 74;
    private const int Right = 24;
    private const int Top = 92;
    private const int Bottom = 40;

    private readonly StringBuilder _svg = new();
    private readonly double _from;
    private readonly double _to;
    private readonly double _low;
    private readonly double _high;

    public Picture(string title, string subtitle, long from, long to, double low, double high)
    {
        (_from, _to, _low, _high) = (from, to, low, high);
        _svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {Width} {Height}\" width=\"{Width}\" height=\"{Height}\" role=\"img\" aria-label=\"{title}\" font-family=\"-apple-system, 'Segoe UI', Helvetica, Arial, sans-serif\">\n");
        _svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{Width}\" height=\"{Height}\" fill=\"#ffffff\"/>\n");
        Text(20, 30, title, Ink, 18, bold: true);
        Text(20, 52, subtitle, Soft, 13);
    }

    public void Days(IEnumerable<(long Time, string Label)> ticks)
    {
        foreach ((long time, string label) in ticks)
        {
            Text(X(time), Height - Bottom + 20, label, Soft, 12, "middle");
        }
    }

    public void Values(IEnumerable<(double Value, string Label)> ticks)
    {
        foreach ((double value, string label) in ticks)
        {
            _svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{Left}\" y1=\"{Y(value):0.0}\" x2=\"{Width - Right}\" y2=\"{Y(value):0.0}\" stroke=\"{(value == 0 ? "#c2c2c2" : Grid)}\"/>\n");
            Text(Left - 8, Y(value) + 4, label, Soft, 12, "end");
        }
    }

    public void Legend(params (string Color, string Label)[] entries)
    {
        double x = Left;
        foreach ((string color, string label) in entries)
        {
            _svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{x + 5:0.0}\" cy=\"72\" r=\"5\" fill=\"{color}\"/>\n");
            Text(x + 16, 76, label, Ink, 13);
            x += 40 + (label.Length * 7);
        }
    }

    public void Line(IEnumerable<(long Time, double Value)> points, string color)
    {
        string path = string.Join(' ', points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{X(p.Time):0.0},{Y(p.Value):0.0}")));
        _svg.Append(CultureInfo.InvariantCulture, $"<polyline points=\"{path}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>\n");
    }

    public void Dot(long time, double value, string color, double radius) =>
        _svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{X(time):0.0}\" cy=\"{Y(value):0.0}\" r=\"{radius:0.0}\" fill=\"{color}\" stroke=\"#ffffff\" stroke-width=\"1\"/>\n");

    /// <summary>A dashed vertical line with its name at the top.</summary>
    public void Moment(long time, string label, string anchor = "start")
    {
        double x = X(time);
        _svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{x:0.0}\" y1=\"{Top}\" x2=\"{x:0.0}\" y2=\"{Height - Bottom}\" stroke=\"{Soft}\" stroke-width=\"1.5\" stroke-dasharray=\"6 4\"/>\n");
        Text(x + (anchor == "start" ? 6 : -6), Top + 12, label, Soft, 12, anchor);
    }

    public void Note(long time, double value, string text, double right = 10, double down = 4, string anchor = "start") =>
        Text(X(time) + right, Y(value) + down, text, Ink, 13, anchor);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, _svg + "</svg>\n");
    }

    private double X(double time) => Left + ((time - _from) / (_to - _from) * (Width - Left - Right));

    private double Y(double value) => Height - Bottom - ((value - _low) / (_high - _low) * (Height - Top - Bottom));

    private void Text(double x, double y, string text, string color, int size, string anchor = "start", bool bold = false) =>
        _svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{x:0.0}\" y=\"{y:0.0}\" fill=\"{color}\" font-size=\"{size}\" text-anchor=\"{anchor}\"{(bold ? " font-weight=\"600\"" : string.Empty)}>{text}</text>\n");
}
