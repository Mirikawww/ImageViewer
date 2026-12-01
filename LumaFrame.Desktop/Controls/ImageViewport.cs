using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LumaFrame.Desktop.Controls;

/// <summary>A non-owning, DPI-aware image surface. Call its view methods on the UI thread.</summary>
public sealed class ImageViewport : Control
{
    public static readonly StyledProperty<bool> CheckerboardProperty =
        AvaloniaProperty.Register<ImageViewport, bool>(nameof(Checkerboard), true);

    public static readonly StyledProperty<Color> CheckerboardLightColorProperty =
        AvaloniaProperty.Register<ImageViewport, Color>(nameof(CheckerboardLightColor), Color.FromRgb(166, 167, 172));

    public static readonly StyledProperty<Color> CheckerboardDarkColorProperty =
        AvaloniaProperty.Register<ImageViewport, Color>(nameof(CheckerboardDarkColor), Color.FromRgb(128, 130, 137));

    private const double CheckerCell = 10;
    private const double DragThresholdPixels = 4;
    private const double NearestZoom = 4;
    private static readonly RenderOptions Smooth = new() { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality };
    private static readonly RenderOptions Nearest = new() { BitmapInterpolationMode = BitmapInterpolationMode.None };

    private TopLevel? _topLevel;
    private double _renderScaling = 1;
    private Bitmap? _bitmap;
    private PixelSize _imagePixels;
    private PixelSize _framePixels;
    private bool _frameMayHaveAlpha;
    private Vector _pan;
    private Vector _panLimit;
    private IBrush? _checkerBrush;
    private bool _resolutionRequested;
    private bool _resolutionCheckQueued;
    private Cursor? _panCursor;
    private Cursor? _dragCursor;
    private IPointer? _pointer;
    private MouseButton _pointerButton;
    private Point _lastPointerPosition;
    private bool _pointerMoved;
    private bool _previousLeftClick;
    private bool _doubleClick;

    static ImageViewport()
    {
        ClipToBoundsProperty.OverrideDefaultValue<ImageViewport>(true);
        FocusableProperty.OverrideDefaultValue<ImageViewport>(true);
        AffectsRender<ImageViewport>(CheckerboardProperty, CheckerboardLightColorProperty, CheckerboardDarkColorProperty);
    }

    public bool FitMode { get; private set; } = true;

    /// <summary>Physical screen pixels per original image pixel. 1 is 100% on every monitor.</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>Clockwise quarter turns in [0, 3], as applied before the optional horizontal flip.</summary>
    public int QuarterTurns { get; private set; }

    public bool FlipX { get; private set; }

    public bool Checkerboard
    {
        get => GetValue(CheckerboardProperty);
        set => SetValue(CheckerboardProperty, value);
    }

    public Color CheckerboardLightColor
    {
        get => GetValue(CheckerboardLightColorProperty);
        set => SetValue(CheckerboardLightColorProperty, value);
    }

    public Color CheckerboardDarkColor
    {
        get => GetValue(CheckerboardDarkColorProperty);
        set => SetValue(CheckerboardDarkColorProperty, value);
    }

    /// <summary>Raised when the frame geometry, zoom, fit mode or orientation changes.</summary>
    public event EventHandler? ViewChanged;

    /// <summary>Optional, deferred request for a sharper preview when the current one is enlarged.</summary>
    public event EventHandler? ActualResolutionRequested;

    public event EventHandler? FullScreenRequested;

    /// <summary>
    /// Borrows the bitmap. The caller keeps it alive while displayed and may dispose the previous
    /// bitmap immediately after replacing or clearing it. The full dimensions describe the original
    /// oriented-on-load image. A null frame clears the view. Reset starts a new fitted view.
    /// </summary>
    public void SetFrame(Bitmap? bitmap, int fullWidth, int fullHeight, bool reset)
    {
        VerifyAccess();
        var hadFrame = _bitmap is not null;
        var imagePixels = bitmap is null ? default
            : fullWidth > 0 && fullHeight > 0 ? new PixelSize(fullWidth, fullHeight) : bitmap.PixelSize;
        var framePixels = bitmap?.PixelSize ?? default;
        var geometryChanged = imagePixels != _imagePixels;
        reset |= bitmap is null || !hadFrame;
        if (reset || geometryChanged || framePixels != _framePixels)
            _resolutionRequested = false;

        _bitmap = bitmap;
        _imagePixels = imagePixels;
        _framePixels = framePixels;
        _frameMayHaveAlpha = bitmap is not null && bitmap.AlphaFormat != AlphaFormat.Opaque;

        if (reset)
        {
            CancelPointer();
            FitMode = true;
            _pan = default;
            QuarterTurns = 0;
            FlipX = false;
        }

        var notify = geometryChanged || (reset && (hadFrame || bitmap is not null));
        UpdateView(notify);
    }

    public void Fit()
    {
        VerifyAccess();
        if (_bitmap is null || FitMode) return;
        CancelPointer();
        FitMode = true;
        _pan = default;
        UpdateView(notify: true);
    }

    public void ActualSize()
    {
        VerifyAccess();
        if (_bitmap is null) return;
        var notify = FitMode || Zoom != 1;
        CancelPointer();
        FitMode = false;
        Zoom = 1;
        _pan = default;
        UpdateView(notify);
    }

    public void ZoomStep(int direction)
    {
        VerifyAccess();
        if (_bitmap is not null)
            ZoomTo(ImageViewportMath.StepZoom(Zoom, direction, MinimumZoom), ViewportCenter);
    }

    /// <summary>Rotates the current visual orientation by clockwise quarter turns.</summary>
    public void Rotate(int quarterTurns)
    {
        VerifyAccess();
        var turns = ImageViewportMath.NormalizeTurns(quarterTurns);
        if (_bitmap is null || turns == 0) return;

        CancelPointer();
        QuarterTurns = ImageViewportMath.NormalizeTurns(QuarterTurns + (FlipX ? -turns : turns));
        RotatePan(turns);
        UpdateView(notify: true);
    }

    /// <summary>Mirrors the current visual orientation horizontally.</summary>
    public void Mirror()
    {
        VerifyAccess();
        if (_bitmap is null) return;
        CancelPointer();
        FlipX = !FlipX;
        _pan = new Vector(-_pan.X, _pan.Y);
        UpdateView(notify: true);
    }

    /// <summary>Clears rotation and mirroring while retaining the zoom mode and center point.</summary>
    public void ResetTransform()
    {
        VerifyAccess();
        if (_bitmap is null || (QuarterTurns == 0 && !FlipX)) return;
        CancelPointer();
        if (FlipX) _pan = new Vector(-_pan.X, _pan.Y);
        RotatePan(ImageViewportMath.NormalizeTurns(-QuarterTurns));
        QuarterTurns = 0;
        FlipX = false;
        UpdateView(notify: true);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var viewport = new Rect(Bounds.Size);
        if (viewport.Width <= 0 || viewport.Height <= 0) return;

        // Keep the padding and transparent pixels hit-testable without painting the stage color.
        context.FillRectangle(Brushes.Transparent, viewport);
        if (_bitmap is not { } bitmap) return;

        var scale = Zoom / _renderScaling;
        var width = _imagePixels.Width * scale;
        var height = _imagePixels.Height * scale;
        var orientedSize = (QuarterTurns & 1) == 0 ? new Size(width, height) : new Size(height, width);
        var center = RenderCenter(orientedSize);

        if (Checkerboard && _frameMayHaveAlpha)
        {
            var image = new Rect(center.X - orientedSize.Width / 2, center.Y - orientedSize.Height / 2,
                orientedSize.Width, orientedSize.Height);
            DrawCheckerboard(context, viewport, image);
        }

        var useNearest = _framePixels == _imagePixels && (Zoom >= NearestZoom || Zoom == 1);
        using var sampling = context.PushRenderOptions(useNearest ? Nearest : Smooth);
        using var orientation = context.PushTransform(ImageViewportMath.Orientation(QuarterTurns, FlipX, center));
        context.DrawImage(bitmap, new Rect(-width / 2, -height / 2, width, height));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is { } topLevel)
        {
            topLevel.ScalingChanged += OnScalingChanged;
            OnScalingChanged(topLevel, EventArgs.Empty);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is { } topLevel) topLevel.ScalingChanged -= OnScalingChanged;
        _topLevel = null;
        CancelPointer();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_bitmap is not null) UpdateView();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CheckerboardLightColorProperty || change.Property == CheckerboardDarkColorProperty)
            _checkerBrush = null;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        UpdateCursor();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateCursor();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_bitmap is null || !double.IsFinite(e.Delta.Y) || e.Delta.Y == 0) return;
        ZoomTo(ImageViewportMath.WheelZoom(Zoom, e.Delta.Y, MinimumZoom), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_bitmap is null || _pointer is not null) return;

        var point = e.GetCurrentPoint(this);
        var button = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
            PointerUpdateKind.MiddleButtonPressed when CanPan => MouseButton.Middle,
            _ => MouseButton.None
        };
        if (button == MouseButton.None) return;

        _pointer = e.Pointer;
        _pointerButton = button;
        _lastPointerPosition = point.Position;
        _pointerMoved = false;
        _doubleClick = button == MouseButton.Left && e.Pointer.Type == PointerType.Mouse &&
            e.ClickCount == 2 && _previousLeftClick;
        _previousLeftClick = false;
        e.Pointer.Capture(this);
        Focus(NavigationMethod.Pointer, e.KeyModifiers);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer != e.Pointer) return;

        var position = e.GetPosition(this);
        var delta = position - _lastPointerPosition;
        if (!_pointerMoved)
        {
            if (WithinClickThreshold(delta)) return;
            _pointerMoved = true;
            UpdateCursor();
        }

        // Move incrementally so reversing at an edge never has to unwind an overshoot.
        _lastPointerPosition = position;
        if (CanPan)
        {
            var pan = ImageViewportMath.ClampPan(_pan + delta, _panLimit);
            if (pan != _pan)
            {
                _pan = pan;
                InvalidateVisual();
            }
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        var point = e.GetCurrentPoint(this);
        if (_pointerButton == MouseButton.Left && point.Properties.IsLeftButtonPressed ||
            _pointerButton == MouseButton.Middle && point.Properties.IsMiddleButtonPressed) return;

        var isClick = _pointerButton == MouseButton.Left && !_pointerMoved &&
            WithinClickThreshold(point.Position - _lastPointerPosition) && new Rect(Bounds.Size).Contains(point.Position);
        var fullScreen = isClick && _doubleClick;
        EndPointer();
        _previousLeftClick = isClick && !fullScreen;
        e.Handled = true;
        if (fullScreen) FullScreenRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer) CancelPointer();
    }

    private bool HasViewportArea => Bounds.Width > 0 && Bounds.Height > 0;
    private Point ViewportCenter => new(Bounds.Width / 2, Bounds.Height / 2);
    private bool CanPan => _panLimit.X > 0 || _panLimit.Y > 0;
    private double FitZoom => ImageViewportMath.FitZoom(Bounds.Size, _imagePixels, QuarterTurns, _renderScaling);
    private double MinimumZoom => Math.Min(Zoom, Math.Min(ImageViewportMath.StandardMinZoom, FitZoom));
    private Size OrientedDrawSize => ImageViewportMath.OrientedSize(_imagePixels, QuarterTurns) * (Zoom / _renderScaling);

    private void RotatePan(int turns)
    {
        var rotated = ImageViewportMath.Orientation(turns, false, default).Transform(new Point(_pan.X, _pan.Y));
        _pan = new Vector(rotated.X, rotated.Y);
    }

    private void ZoomTo(double zoom, Point anchor)
    {
        if (zoom == Zoom) return;
        CancelPointer();
        var center = ViewportCenter;
        var drawnPan = RenderCenter(OrientedDrawSize) - center;
        _pan = ImageViewportMath.AnchorPan(drawnPan, center, anchor, zoom / Zoom);
        FitMode = false;
        Zoom = zoom;
        UpdateView(notify: true);
    }

    private void UpdateView(bool notify = false)
    {
        if (FitMode)
        {
            var zoom = Math.Min(1, Zoom);
            if (_bitmap is null) zoom = 1;
            else if (HasViewportArea) zoom = FitZoom;
            notify |= zoom != Zoom;
            Zoom = zoom;
        }

        _panLimit = ImageViewportMath.PanLimit(Bounds.Size, OrientedDrawSize);
        _pan = ImageViewportMath.ClampPan(_pan, _panLimit);
        UpdateCursor();
        InvalidateVisual();
        if (notify) ViewChanged?.Invoke(this, EventArgs.Empty);
        QueueResolutionRequest();
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        var scaling = _topLevel?.RenderScaling ?? 1;
        if (!double.IsFinite(scaling) || scaling <= 0 || scaling == _renderScaling) return;
        CancelPointer();
        _pan *= _renderScaling / scaling;
        _renderScaling = scaling;
        UpdateView();
    }

    private Point RenderCenter(Size imageSize)
    {
        var center = ViewportCenter + _pan;
        if (Zoom < 1 || Zoom != Math.Truncate(Zoom)) return center;

        // The layout may itself start at a fractional DIP offset within the window.
        var origin = _topLevel is null ? default : this.TranslatePoint(default, _topLevel) ?? default;
        return ImageViewportMath.SnapCenter(center, imageSize, origin, _renderScaling);
    }

    private bool WithinClickThreshold(Vector delta) =>
        Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) * _renderScaling <= DragThresholdPixels;

    private void EndPointer()
    {
        var pointer = _pointer;
        _pointer = null;
        _pointerMoved = false;
        _doubleClick = false;
        if (pointer?.Captured == this) pointer.Capture(null);
        UpdateCursor();
    }

    private void CancelPointer()
    {
        _previousLeftClick = false;
        if (_pointer is not null) EndPointer();
    }

    private void UpdateCursor()
    {
        var cursor = CanPan && _pointer is not null && _pointerMoved
            ? _dragCursor ??= new Cursor(StandardCursorType.SizeAll)
            : CanPan && IsPointerOver ? _panCursor ??= new Cursor(StandardCursorType.Hand) : null;
        if (cursor == Cursor) return;
        if (cursor is null) ClearValue(CursorProperty);
        else SetCurrentValue(CursorProperty, cursor);
    }

    private void DrawCheckerboard(DrawingContext context, Rect viewport, Rect image)
    {
        var visible = viewport.Intersect(image);
        if (visible.Width <= 0 || visible.Height <= 0) return;

        // Draw only the visible area, keeping the tile phase relative to the image's corner.
        const double tile = CheckerCell * 2;
        var x = (visible.X - image.X) % tile;
        var y = (visible.Y - image.Y) % tile;
        _checkerBrush ??= CreateCheckerBrush();
        context.FillRectangle(_checkerBrush, new Rect(visible.X - x, visible.Y - y, visible.Width + x, visible.Height + y));
    }

    private DrawingBrush CreateCheckerBrush()
    {
        const double tile = CheckerCell * 2;
        var light = new SolidColorBrush(CheckerboardLightColor);
        var dark = new SolidColorBrush(CheckerboardDarkColor);
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing { Brush = light, Geometry = new RectangleGeometry(new Rect(0, 0, tile, tile)) });
        drawing.Children.Add(new GeometryDrawing { Brush = dark, Geometry = new RectangleGeometry(new Rect(CheckerCell, 0, CheckerCell, CheckerCell)) });
        drawing.Children.Add(new GeometryDrawing { Brush = dark, Geometry = new RectangleGeometry(new Rect(0, CheckerCell, CheckerCell, CheckerCell)) });
        var area = new RelativeRect(0, 0, tile, tile, RelativeUnit.Absolute);
        return new DrawingBrush(drawing) { SourceRect = area, DestinationRect = area, TileMode = TileMode.Tile };
    }

    private bool NeedsSharperFrame => _topLevel is not null && _framePixels.Width > 0 && _framePixels.Height > 0 &&
        HasViewportArea && _framePixels != _imagePixels &&
        Math.Max((double)_imagePixels.Width / _framePixels.Width, (double)_imagePixels.Height / _framePixels.Height) * Zoom > 1.05;

    private void QueueResolutionRequest()
    {
        if (_resolutionCheckQueued || _resolutionRequested || ActualResolutionRequested is null || !NeedsSharperFrame) return;
        _resolutionCheckQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _resolutionCheckQueued = false;
            if (_resolutionRequested || ActualResolutionRequested is not { } handler || !NeedsSharperFrame) return;
            _resolutionRequested = true;
            handler(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }
}
