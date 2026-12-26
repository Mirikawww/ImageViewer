using Avalonia;

namespace LumaFrame.Desktop.Controls;

internal static class ImageViewportMath
{
    internal const double MaxZoom = 16;
    internal const double StandardMinZoom = .01;
    private const double FitMargin = 24;
    private static readonly double[] ZoomStops =
    [
        .01, .0125, .016, .02, .025, .033, .04, .05, .0625, .08, .1, .125,
        .16, .2, .25, .33, .4, .5, .67, .75, 1, 1.25, 1.5, 2, 2.5, 3,
        4, 5, 6, 8, 10, 12, MaxZoom
    ];

    internal static int NormalizeTurns(int turns) => turns & 3;

    internal static Size OrientedSize(PixelSize image, int turns) => (turns & 1) == 0
        ? new Size(image.Width, image.Height)
        : new Size(image.Height, image.Width);

    internal static double FitZoom(Size viewport, PixelSize image, int turns, double renderScaling)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || image.Width <= 0 || image.Height <= 0)
            return 1;

        var margin = Math.Min(FitMargin, Math.Min(viewport.Width, viewport.Height) * .1);
        var size = OrientedSize(image, turns);
        return Math.Min(1, Math.Min(
            (viewport.Width - margin * 2) / size.Width,
            (viewport.Height - margin * 2) / size.Height) * renderScaling);
    }

    internal static Vector PanLimit(Size viewport, Size image) => new(
        Math.Max(0, (image.Width - viewport.Width) / 2),
        Math.Max(0, (image.Height - viewport.Height) / 2));

    internal static Vector ClampPan(Vector pan, Vector limit) => new(
        Math.Clamp(pan.X, -limit.X, limit.X), Math.Clamp(pan.Y, -limit.Y, limit.Y));

    internal static Vector AnchorPan(Vector pan, Point center, Point anchor, double factor)
    {
        var offset = anchor - center;
        return offset + (pan - offset) * factor;
    }

    internal static Point SnapCenter(Point center, Size image, Point viewportOrigin, double renderScaling)
    {
        var originX = center.X - image.Width / 2 + viewportOrigin.X;
        var originY = center.Y - image.Height / 2 + viewportOrigin.Y;
        return new Point(
            center.X + Math.Round(originX * renderScaling) / renderScaling - originX,
            center.Y + Math.Round(originY * renderScaling) / renderScaling - originY);
    }

    // Avalonia matrices map row vectors. The horizontal flip is applied after rotation.
    internal static Matrix Orientation(int turns, bool flipX, Point center)
    {
        var x = flipX ? -1 : 1;
        return turns switch
        {
            1 => new Matrix(0, 1, -x, 0, center.X, center.Y),
            2 => new Matrix(-x, 0, 0, -1, center.X, center.Y),
            3 => new Matrix(0, -1, x, 0, center.X, center.Y),
            _ => new Matrix(x, 0, 0, 1, center.X, center.Y)
        };
    }

    internal static double StepZoom(double zoom, int direction, double minimum)
    {
        if (direction > 0)
        {
            if (zoom < StandardMinZoom * (1 - 1e-9))
                return TinyZoomStop(zoom, upward: true);

            foreach (var stop in ZoomStops)
                if (stop > zoom * (1 + 1e-9)) return stop;

            return MaxZoom;
        }

        if (direction < 0)
        {
            for (var i = ZoomStops.Length - 1; i >= 0; i--)
                if (ZoomStops[i] < zoom * (1 - 1e-9)) return Math.Max(minimum, ZoomStops[i]);

            return Math.Max(minimum, TinyZoomStop(zoom, upward: false));
        }

        return zoom;
    }

    private static double TinyZoomStop(double zoom, bool upward)
    {
        var index = Math.Log2(zoom / StandardMinZoom);
        return StandardMinZoom * Math.Pow(2,
            upward ? Math.Floor(index + 1e-9) + 1 : Math.Ceiling(index - 1e-9) - 1);
    }

    internal static double WheelZoom(double zoom, double delta, double minimum)
    {
        if (!double.IsFinite(delta) || delta == 0) return zoom;

        var direction = Math.Sign(delta);
        var distance = Math.Min(Math.Abs(delta), 64);
        while (distance >= 1)
        {
            var next = StepZoom(zoom, direction, minimum);
            if (next == zoom) return zoom;
            zoom = next;
            distance--;
        }

        if (distance == 0) return zoom;
        var target = StepZoom(zoom, direction, minimum);
        if (target == zoom) return zoom;

        // Interpolate in log space so a stream of fractional wheel inputs can cross a stop.
        var origin = StepZoom(target, -direction, minimum);
        var interval = Math.Log(target / origin);
        var remaining = Math.Log(target / zoom) / interval;
        if (distance <= remaining)
            return Math.Clamp(zoom * Math.Exp(interval * distance), minimum, MaxZoom);

        var following = StepZoom(target, direction, minimum);
        return Math.Clamp(target * Math.Pow(following / target, distance - remaining), minimum, MaxZoom);
    }

    internal static double OnePercentZoom(double zoom, double delta, double minimum)
    {
        if (!double.IsFinite(delta) || delta == 0) return zoom;
        var distance = Math.Clamp(delta, -64, 64);
        return Math.Clamp(zoom + distance * .01, minimum, MaxZoom);
    }

    internal static int ZoomAcceleration(double elapsedMilliseconds, int previous)
    {
        if (!double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds > 180) return 1;
        return Math.Clamp(previous + 1, 1, 8);
    }
}
