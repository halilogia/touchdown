using System.Globalization;

namespace Touchdown;

/// <summary>
/// Parses standard SVG path data (<c>M, L, H, V, Q, T, C, S, A, Z</c>, absolute and relative) into smooth,
/// screen-pixel mouse strokes. When a canvas bounding box is given, logical <c>0..100</c> coordinates are
/// mapped with uniform aspect ratio and clamped strictly inside the box.
/// </summary>
public static class SvgPath
{
    public sealed record CanvasBox(double Left, double Top, double Right, double Bottom);

    private const int MaxStrokes = 120;
    private const int MaxFillStrokes = 260;
    private const int MaxPointsPerStroke = 400;
    private const int MaxTotalPoints = 2500;
    private const int MaxFillTotalPoints = 4500;

    public static IReadOnlyList<IReadOnlyList<(int X, int Y)>> Parse(
        string? d, CanvasBox? normalizedBox, int clampLeft, int clampTop, int clampRight, int clampBottom,
        double directScale = 1.0, double stepPixels = 5.0, int hatchSpacingPx = 0)
    {
        if (string.IsNullOrWhiteSpace(d)) return [];

        int maxStrokes = hatchSpacingPx > 0 ? MaxFillStrokes : MaxStrokes;
        int maxTotalPoints = hatchSpacingPx > 0 ? MaxFillTotalPoints : MaxTotalPoints;

        bool boxed = normalizedBox is { } b && b.Right > b.Left && b.Bottom > b.Top;
        double scale = directScale;
        double ox = clampLeft, oy = clampTop;
        int minX = clampLeft, minY = clampTop, maxX = clampRight, maxY = clampBottom;
        if (boxed)
        {
            var box = normalizedBox!;
            double w = box.Right - box.Left, h = box.Bottom - box.Top;
            scale = Math.Min(w, h) / 100.0;
            ox = box.Left + (w - 100.0 * scale) / 2.0;
            oy = box.Top + (h - 100.0 * scale) / 2.0;
            minX = Math.Clamp((int)Math.Ceiling(box.Left), clampLeft, clampRight);
            minY = Math.Clamp((int)Math.Ceiling(box.Top), clampTop, clampBottom);
            maxX = Math.Clamp((int)Math.Floor(box.Right), minX, clampRight);
            maxY = Math.Clamp((int)Math.Floor(box.Bottom), minY, clampBottom);
        }

        double step = Math.Max(2.0, stepPixels);
        double ToScreenX(double u) => ox + u * scale;
        double ToScreenY(double v) => oy + v * scale;
        (int X, int Y) ClampPoint(double sx, double sy) => (
            Math.Clamp((int)Math.Round(sx), minX, maxX),
            Math.Clamp((int)Math.Round(sy), minY, maxY));

        var strokes = new List<IReadOnlyList<(int X, int Y)>>();
        var closedPolygons = hatchSpacingPx > 0 ? new List<List<(int X, int Y)>>() : null;
        List<(int X, int Y)>? current = null;
        bool currentClosed = false;
        int totalPoints = 0;

        void Flush()
        {
            if (current is { Count: > 0 } && strokes.Count < maxStrokes)
            {
                strokes.Add(current);
                if (closedPolygons is not null && current.Count >= 3 &&
                    (currentClosed || (current.Count >= 4 && double.Hypot(current[^1].X - current[0].X, current[^1].Y - current[0].Y) <= 4.0)))
                    closedPolygons.Add(current);
            }
            current = null;
            currentClosed = false;
        }

        void AddScreenPoint(double sx, double sy)
        {
            if (current is null || strokes.Count >= maxStrokes || current.Count >= MaxPointsPerStroke || totalPoints >= maxTotalPoints)
                return;
            var pt = ClampPoint(sx, sy);
            if (current.Count > 0 && current[^1] == pt) return;
            current.Add(pt);
            totalPoints++;
        }

        void AddLine(double x0, double y0, double x1, double y1)
        {
            double sx0 = ToScreenX(x0), sy0 = ToScreenY(y0);
            double sx1 = ToScreenX(x1), sy1 = ToScreenY(y1);
            double dist = double.Hypot(sx1 - sx0, sy1 - sy0);
            int n = Math.Clamp((int)Math.Ceiling(dist / Math.Max(4.0, step)), 1, 120);
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n;
                AddScreenPoint(sx0 + (sx1 - sx0) * t, sy0 + (sy1 - sy0) * t);
            }
        }

        void AddQuad(double x0, double y0, double cx, double cy, double x1, double y1)
        {
            double sx0 = ToScreenX(x0), sy0 = ToScreenY(y0);
            double scx = ToScreenX(cx), scy = ToScreenY(cy);
            double sx1 = ToScreenX(x1), sy1 = ToScreenY(y1);
            double poly = double.Hypot(scx - sx0, scy - sy0) + double.Hypot(sx1 - scx, sy1 - scy);
            int n = Math.Clamp((int)Math.Ceiling(poly / step), 4, 80);
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n, u = 1 - t;
                AddScreenPoint(u * u * sx0 + 2 * u * t * scx + t * t * sx1, u * u * sy0 + 2 * u * t * scy + t * t * sy1);
            }
        }

        void AddCubic(double x0, double y0, double c1x, double c1y, double c2x, double c2y, double x1, double y1)
        {
            double sx0 = ToScreenX(x0), sy0 = ToScreenY(y0);
            double s1x = ToScreenX(c1x), s1y = ToScreenY(c1y);
            double s2x = ToScreenX(c2x), s2y = ToScreenY(c2y);
            double sx1 = ToScreenX(x1), sy1 = ToScreenY(y1);
            double poly = double.Hypot(s1x - sx0, s1y - sy0) + double.Hypot(s2x - s1x, s2y - s1y) + double.Hypot(sx1 - s2x, sy1 - s2y);
            int n = Math.Clamp((int)Math.Ceiling(poly / step), 4, 80);
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n, u = 1 - t;
                double b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
                AddScreenPoint(b0 * sx0 + b1 * s1x + b2 * s2x + b3 * sx1, b0 * sy0 + b1 * s1y + b2 * s2y + b3 * sy1);
            }
        }

        void AddArc(double x0, double y0, double rx, double ry, double angleDeg, bool largeArc, bool sweep, double x1, double y1)
        {
            if (Math.Abs(x1 - x0) < 1e-6 && Math.Abs(y1 - y0) < 1e-6) return;
            rx = Math.Abs(rx);
            ry = Math.Abs(ry);
            if (rx < 1e-6 || ry < 1e-6) { AddLine(x0, y0, x1, y1); return; }

            // W3C SVG F.6.5 / F.6.6 endpoint-to-center arc parameterization.
            double phi = angleDeg * Math.PI / 180.0;
            double cosP = Math.Cos(phi), sinP = Math.Sin(phi);
            double dx = (x0 - x1) / 2.0, dy = (y0 - y1) / 2.0;
            double x1p = cosP * dx + sinP * dy;
            double y1p = -sinP * dx + cosP * dy;

            double lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
            if (lambda > 1.0)
            {
                double root = Math.Sqrt(lambda);
                rx *= root;
                ry *= root;
            }

            double rx2 = rx * rx, ry2 = ry * ry, x1p2 = x1p * x1p, y1p2 = y1p * y1p;
            double num = Math.Max(0.0, rx2 * ry2 - rx2 * y1p2 - ry2 * x1p2);
            double den = rx2 * y1p2 + ry2 * x1p2;
            double factor = den > 1e-12 ? Math.Sqrt(num / den) : 0.0;
            if (largeArc == sweep) factor = -factor;

            double cxp = factor * (rx * y1p / ry);
            double cyp = factor * (-ry * x1p / rx);
            double cx = cosP * cxp - sinP * cyp + (x0 + x1) / 2.0;
            double cy = sinP * cxp + cosP * cyp + (y0 + y1) / 2.0;

            static double VecAngle(double ux, double uy, double vx, double vy)
            {
                double dot = ux * vx + uy * vy;
                double len = double.Hypot(ux, uy) * double.Hypot(vx, vy);
                double ang = Math.Acos(Math.Clamp(len > 1e-12 ? dot / len : 1.0, -1.0, 1.0));
                return ux * vy - uy * vx < 0 ? -ang : ang;
            }

            double ux = (x1p - cxp) / rx, uy = (y1p - cyp) / ry;
            double vx = (-x1p - cxp) / rx, vy = (-y1p - cyp) / ry;
            double theta1 = VecAngle(1, 0, ux, uy);
            double delta = VecAngle(ux, uy, vx, vy);
            if (!sweep && delta > 0) delta -= 2 * Math.PI;
            else if (sweep && delta < 0) delta += 2 * Math.PI;

            double arcLenScreen = Math.Abs(delta) * Math.Max(rx, ry) * scale;
            int n = Math.Clamp((int)Math.Ceiling(arcLenScreen / step), 6, 96);
            for (int i = 1; i <= n; i++)
            {
                double a = theta1 + delta * i / n;
                double ca = Math.Cos(a), sa = Math.Sin(a);
                double px = cx + cosP * rx * ca - sinP * ry * sa;
                double py = cy + sinP * rx * ca + cosP * ry * sa;
                AddScreenPoint(ToScreenX(px), ToScreenY(py));
            }
        }

        var reader = new Reader(d);
        double x = 0, y = 0, startX = 0, startY = 0;
        double lastCtrlX = 0, lastCtrlY = 0;
        char cmd = '\0', prevCmd = '\0';

        while (!reader.End && strokes.Count < maxStrokes && totalPoints < maxTotalPoints)
        {
            reader.SkipSeparators();
            if (reader.End) break;
            if (reader.TryReadCommand(out var nextCmd))
            {
                cmd = nextCmd;
            }
            else if (cmd == '\0')
            {
                break; // garbage before any command
            }

            bool rel = char.IsLower(cmd);
            char upper = char.ToUpperInvariant(cmd);

            switch (upper)
            {
                case 'M':
                    if (!reader.TryReadNumber(out var mx) || !reader.TryReadNumber(out var my)) { reader.Finish(); break; }
                    if (rel) { mx += x; my += y; }
                    Flush();
                    current = [];
                    (x, y, startX, startY) = (mx, my, mx, my);
                    AddScreenPoint(ToScreenX(x), ToScreenY(y));
                    prevCmd = cmd;
                    cmd = rel ? 'l' : 'L'; // subsequent coordinate pairs act as LineTo per SVG spec
                    break;

                case 'L':
                    if (!reader.TryReadNumber(out var lx) || !reader.TryReadNumber(out var ly)) { reader.Finish(); break; }
                    if (rel) { lx += x; ly += y; }
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddLine(x, y, lx, ly);
                    (x, y) = (lx, ly);
                    prevCmd = cmd;
                    break;

                case 'H':
                    if (!reader.TryReadNumber(out var hx)) { reader.Finish(); break; }
                    if (rel) hx += x;
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddLine(x, y, hx, y);
                    x = hx;
                    prevCmd = cmd;
                    break;

                case 'V':
                    if (!reader.TryReadNumber(out var vy)) { reader.Finish(); break; }
                    if (rel) vy += y;
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddLine(x, y, x, vy);
                    y = vy;
                    prevCmd = cmd;
                    break;

                case 'Q':
                    if (!reader.TryReadNumber(out var qcx) || !reader.TryReadNumber(out var qcy) ||
                        !reader.TryReadNumber(out var qx) || !reader.TryReadNumber(out var qy)) { reader.Finish(); break; }
                    if (rel) { qcx += x; qcy += y; qx += x; qy += y; }
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddQuad(x, y, qcx, qcy, qx, qy);
                    (lastCtrlX, lastCtrlY, x, y) = (qcx, qcy, qx, qy);
                    prevCmd = cmd;
                    break;

                case 'T':
                    if (!reader.TryReadNumber(out var tx) || !reader.TryReadNumber(out var ty)) { reader.Finish(); break; }
                    if (rel) { tx += x; ty += y; }
                    double tcx = prevCmd is 'Q' or 'q' or 'T' or 't' ? 2 * x - lastCtrlX : x;
                    double tcy = prevCmd is 'Q' or 'q' or 'T' or 't' ? 2 * y - lastCtrlY : y;
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddQuad(x, y, tcx, tcy, tx, ty);
                    (lastCtrlX, lastCtrlY, x, y) = (tcx, tcy, tx, ty);
                    prevCmd = cmd;
                    break;

                case 'C':
                    if (!reader.TryReadNumber(out var c1x) || !reader.TryReadNumber(out var c1y) ||
                        !reader.TryReadNumber(out var c2x) || !reader.TryReadNumber(out var c2y) ||
                        !reader.TryReadNumber(out var cx2) || !reader.TryReadNumber(out var cy2)) { reader.Finish(); break; }
                    if (rel) { c1x += x; c1y += y; c2x += x; c2y += y; cx2 += x; cy2 += y; }
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddCubic(x, y, c1x, c1y, c2x, c2y, cx2, cy2);
                    (lastCtrlX, lastCtrlY, x, y) = (c2x, c2y, cx2, cy2);
                    prevCmd = cmd;
                    break;

                case 'S':
                    if (!reader.TryReadNumber(out var s2x) || !reader.TryReadNumber(out var s2y) ||
                        !reader.TryReadNumber(out var sx2) || !reader.TryReadNumber(out var sy2)) { reader.Finish(); break; }
                    if (rel) { s2x += x; s2y += y; sx2 += x; sy2 += y; }
                    double s1x = prevCmd is 'C' or 'c' or 'S' or 's' ? 2 * x - lastCtrlX : x;
                    double s1y = prevCmd is 'C' or 'c' or 'S' or 's' ? 2 * y - lastCtrlY : y;
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddCubic(x, y, s1x, s1y, s2x, s2y, sx2, sy2);
                    (lastCtrlX, lastCtrlY, x, y) = (s2x, s2y, sx2, sy2);
                    prevCmd = cmd;
                    break;

                case 'A':
                    if (!reader.TryReadNumber(out var arx) || !reader.TryReadNumber(out var ary) ||
                        !reader.TryReadNumber(out var arot) || !reader.TryReadFlag(out var alarge) ||
                        !reader.TryReadFlag(out var asweep) || !reader.TryReadNumber(out var ax) ||
                        !reader.TryReadNumber(out var ay)) { reader.Finish(); break; }
                    if (rel) { ax += x; ay += y; }
                    EnsureOpen(ref current, x, y, AddScreenPoint, ToScreenX, ToScreenY);
                    AddArc(x, y, arx, ary, arot, alarge, asweep, ax, ay);
                    (x, y) = (ax, ay);
                    prevCmd = cmd;
                    break;

                case 'Z':
                    if (current is { Count: > 0 })
                    {
                        AddLine(x, y, startX, startY);
                        currentClosed = true;
                    }
                    (x, y) = (startX, startY);
                    prevCmd = cmd;
                    cmd = '\0';
                    break;

                default:
                    reader.Finish();
                    break;
            }
        }

        Flush();
        if (closedPolygons is { Count: > 0 })
        {
            int spacing = Math.Clamp(hatchSpacingPx, 3, 24);
            foreach (var polygon in closedPolygons)
                AppendScanlineFill(strokes, polygon, spacing, minX, minY, maxX, maxY, ref totalPoints, maxStrokes, maxTotalPoints);
        }
        return strokes;
    }

    private static void AppendScanlineFill(
        List<IReadOnlyList<(int X, int Y)>> strokes, List<(int X, int Y)> polygon, int spacing,
        int minX, int minY, int maxX, int maxY, ref int totalPoints, int maxStrokes, int maxTotalPoints)
    {
        int polyMinY = polygon[0].Y, polyMaxY = polygon[0].Y;
        for (int i = 1; i < polygon.Count; i++)
        {
            if (polygon[i].Y < polyMinY) polyMinY = polygon[i].Y;
            if (polygon[i].Y > polyMaxY) polyMaxY = polygon[i].Y;
        }
        var intersections = new List<double>();
        for (int row = 0, y = polyMinY + spacing / 2; y <= polyMaxY - spacing / 2 && strokes.Count < maxStrokes && totalPoints < maxTotalPoints; y += spacing, row++)
        {
            if (y < minY || y > maxY) continue;
            intersections.Clear();
            double scanY = y + 0.5;
            for (int i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                if ((a.Y <= scanY && b.Y > scanY) || (b.Y <= scanY && a.Y > scanY))
                    intersections.Add(a.X + (scanY - a.Y) * (b.X - a.X) / (b.Y - a.Y));
            }
            if (intersections.Count < 2) continue;
            intersections.Sort();
            bool reverse = (row & 1) == 1;
            int pairCount = intersections.Count / 2;
            for (int p = 0; p < pairCount && strokes.Count < maxStrokes && totalPoints < maxTotalPoints; p++)
            {
                int idx = reverse ? (pairCount - 1 - p) * 2 : p * 2;
                int x0 = Math.Clamp((int)Math.Ceiling(intersections[idx]) + 1, minX, maxX);
                int x1 = Math.Clamp((int)Math.Floor(intersections[idx + 1]) - 1, minX, maxX);
                if (x1 - x0 < 2) continue;
                int startX = reverse ? x1 : x0;
                int endX = reverse ? x0 : x1;
                int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(endX - startX) / 12.0), 1, 60);
                var span = new List<(int X, int Y)>(steps + 1);
                for (int s = 0; s <= steps && totalPoints < maxTotalPoints; s++)
                {
                    int px = (int)Math.Round(startX + (endX - startX) * (double)s / steps);
                    var pt = (px, y);
                    if (span.Count > 0 && span[^1] == pt) continue;
                    span.Add(pt);
                    totalPoints++;
                }
                if (span.Count >= 2) strokes.Add(span);
            }
        }
    }

    private static void EnsureOpen(ref List<(int X, int Y)>? current, double x, double y,
        Action<double, double> addPoint, Func<double, double> toX, Func<double, double> toY)
    {
        if (current is not null) return;
        current = [];
        addPoint(toX(x), toY(y));
    }

    private struct Reader(string text)
    {
        private int _i;
        public readonly bool End => _i >= text.Length;
        public void Finish() => _i = text.Length;

        public void SkipSeparators()
        {
            while (_i < text.Length && (char.IsWhiteSpace(text[_i]) || text[_i] == ',')) _i++;
        }

        public bool TryReadCommand(out char command)
        {
            SkipSeparators();
            if (_i < text.Length && "MmLlHhVvQqTtCcSsAaZz".Contains(text[_i]))
            {
                command = text[_i++];
                return true;
            }
            command = '\0';
            return false;
        }

        public bool TryReadFlag(out bool flag)
        {
            SkipSeparators();
            if (_i < text.Length && text[_i] is '0' or '1')
            {
                flag = text[_i++] == '1';
                return true;
            }
            flag = false;
            return false;
        }

        public bool TryReadNumber(out double value)
        {
            SkipSeparators();
            int start = _i;
            if (_i < text.Length && text[_i] is '+' or '-') _i++;
            bool hasDigits = false;
            while (_i < text.Length && char.IsAsciiDigit(text[_i])) { _i++; hasDigits = true; }
            if (_i < text.Length && text[_i] == '.')
            {
                _i++;
                while (_i < text.Length && char.IsAsciiDigit(text[_i])) { _i++; hasDigits = true; }
            }
            if (hasDigits && _i < text.Length && text[_i] is 'e' or 'E')
            {
                int expStart = _i++;
                if (_i < text.Length && text[_i] is '+' or '-') _i++;
                bool expDigits = false;
                while (_i < text.Length && char.IsAsciiDigit(text[_i])) { _i++; expDigits = true; }
                if (!expDigits) _i = expStart;
            }
            if (!hasDigits)
            {
                _i = start;
                value = 0;
                return false;
            }
            return double.TryParse(text.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
