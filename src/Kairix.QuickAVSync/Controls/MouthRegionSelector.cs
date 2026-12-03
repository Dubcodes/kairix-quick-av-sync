using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Kairix.QuickAVSync.Models;

namespace Kairix.QuickAVSync.Controls;

public enum MouthRegionHit { None, Body, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

public sealed class MouthRegionSelector : FrameworkElement
{
    private const double VisibleHandleSize = 7;
    private const double HandleHitRadius = 11;
    private const double MinimumNormalized = .02;
    private const double MinimumDisplayPixels = 8;

    public static readonly DependencyProperty RegionProperty = DependencyProperty.Register(nameof(Region), typeof(NormalizedMouthRegion), typeof(MouthRegionSelector),
        new FrameworkPropertyMetadata(NormalizedMouthRegion.Default, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static readonly DependencyProperty SourcePixelWidthProperty = DependencyProperty.Register(nameof(SourcePixelWidth), typeof(int), typeof(MouthRegionSelector), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SourcePixelHeightProperty = DependencyProperty.Register(nameof(SourcePixelHeight), typeof(int), typeof(MouthRegionSelector), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public NormalizedMouthRegion Region { get => (NormalizedMouthRegion)GetValue(RegionProperty); set => SetValue(RegionProperty, value); }
    public int SourcePixelWidth { get => (int)GetValue(SourcePixelWidthProperty); set => SetValue(SourcePixelWidthProperty, value); }
    public int SourcePixelHeight { get => (int)GetValue(SourcePixelHeightProperty); set => SetValue(SourcePixelHeightProperty, value); }

    private Point _startPoint;
    private NormalizedMouthRegion _startRegion;
    private NormalizedMouthRegion? _previewRegion;
    private MouthRegionHit _activeHit;
    private MouthRegionHit _hoverHit;
    private bool _creating;

    public MouthRegionSelector()
    {
        Focusable = true;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseLeave += (_, _) => { if (!IsMouseCaptured) { _hoverHit = MouthRegionHit.None; UpdateCursor(null); InvalidateVisual(); } };
        KeyDown += OnKeyDown;
    }

    private Rect DisplayRect => UniformImageMapping.DisplayRect(ActualWidth, ActualHeight, SourcePixelWidth, SourcePixelHeight);

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var display = DisplayRect; var point = e.GetPosition(this);
        if (display.IsEmpty || !display.Contains(point)) { UpdateCursor(point); return; }
        Focus(); _startPoint = point; _startRegion = Region.Normalize();
        _activeHit = MouthRegionGeometry.HitTest(point, UniformImageMapping.ToDisplay(_startRegion, display), HandleHitRadius);
        _creating = _activeHit == MouthRegionHit.None; _previewRegion = _creating ? null : _startRegion;
        CaptureMouse(); UpdateCursor(point); InvalidateVisual(); e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (IsMouseCaptured) UpdatePreview(point);
        else
        {
            var display = DisplayRect;
            _hoverHit = display.IsEmpty || !display.Contains(point) ? MouthRegionHit.None
                : MouthRegionGeometry.HitTest(point, UniformImageMapping.ToDisplay(Region.Normalize(), display), HandleHitRadius);
            UpdateCursor(point); InvalidateVisual();
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        UpdatePreview(e.GetPosition(this)); var display = DisplayRect;
        if (_previewRegion is { } proposed && MouthRegionGeometry.MeetsMinimum(proposed, display, MinimumNormalized, MinimumDisplayPixels))
            SetCurrentValue(RegionProperty, proposed.Normalize());
        _previewRegion = null; _activeHit = MouthRegionHit.None; _creating = false;
        ReleaseMouseCapture(); UpdateCursor(e.GetPosition(this)); InvalidateVisual(); e.Handled = true;
    }

    private void UpdatePreview(Point current)
    {
        var display = DisplayRect; if (display.IsEmpty) return;
        var clamped = UniformImageMapping.Clamp(current, display);
        if (_creating)
        {
            var start = UniformImageMapping.Clamp(_startPoint, display);
            _previewRegion = UniformImageMapping.ToNormalized(MouthRegionGeometry.RectFromPoints(start, clamped), display);
        }
        else
        {
            var delta = new Vector((clamped.X - _startPoint.X) / display.Width, (clamped.Y - _startPoint.Y) / display.Height);
            var minimum = MouthRegionGeometry.MinimumNormalizedSize(display, MinimumNormalized, MinimumDisplayPixels);
            _previewRegion = _activeHit == MouthRegionHit.Body
                ? MouthRegionGeometry.Move(_startRegion, delta.X, delta.Y)
                : MouthRegionGeometry.Resize(_startRegion, _activeHit, delta.X, delta.Y, minimum.Width, minimum.Height);
        }
        UpdateCursor(current); InvalidateVisual();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var direction = e.Key switch { Key.Left => new Vector(-1, 0), Key.Right => new Vector(1, 0), Key.Up => new Vector(0, -1), Key.Down => new Vector(0, 1), _ => default };
        if (direction == default || SourcePixelWidth <= 0 || SourcePixelHeight <= 0) return;
        var multiplier = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        SetCurrentValue(RegionProperty, MouthRegionGeometry.Move(Region.Normalize(), direction.X * multiplier / SourcePixelWidth, direction.Y * multiplier / SourcePixelHeight));
        e.Handled = true;
    }

    private void UpdateCursor(Point? point)
    {
        var display = DisplayRect;
        if (point is null || display.IsEmpty || !display.Contains(point.Value)) { Cursor = Cursors.Arrow; return; }
        var hit = IsMouseCaptured ? (_creating ? MouthRegionHit.None : _activeHit) : _hoverHit;
        Cursor = MouthRegionGeometry.CursorFor(hit);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var display = DisplayRect; if (display.IsEmpty) return;
        var rect = UniformImageMapping.ToDisplay((_previewRegion ?? Region).Normalize(), display); var editing = IsMouseCaptured || _hoverHit != MouthRegionHit.None;
        var cyan = Color.FromRgb(0, 220, 255); var fill = new SolidColorBrush(Color.FromArgb((byte)(editing ? 28 : 16), cyan.R, cyan.G, cyan.B)); fill.Freeze();
        var outline = new SolidColorBrush(cyan); outline.Freeze(); var pen = new Pen(outline, editing ? 2 : 1.5); pen.Freeze(); dc.DrawRectangle(fill, pen, rect);
        var handleFill = new SolidColorBrush(Color.FromArgb((byte)(editing ? 235 : 150), 10, 30, 36)); handleFill.Freeze(); var handlePen = new Pen(outline, 1.5); handlePen.Freeze();
        foreach (var centre in MouthRegionGeometry.HandleCentres(rect).Values)
            dc.DrawRectangle(handleFill, handlePen, new Rect(centre.X - VisibleHandleSize / 2, centre.Y - VisibleHandleSize / 2, VisibleHandleSize, VisibleHandleSize));
        var text = new FormattedText("MOUTH ROI", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 10, outline, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var labelY = rect.Top - text.Height - 3 >= display.Top ? rect.Top - text.Height - 3 : Math.Min(display.Bottom - text.Height - 2, rect.Bottom + 3);
        dc.DrawText(text, new Point(Math.Clamp(rect.Left + 3, display.Left + 2, Math.Max(display.Left + 2, display.Right - text.Width - 2)), labelY));
    }
}

public static class MouthRegionGeometry
{
    public static Cursor CursorFor(MouthRegionHit hit) => hit switch
    {
        MouthRegionHit.Body => Cursors.SizeAll,
        MouthRegionHit.TopLeft or MouthRegionHit.BottomRight => Cursors.SizeNWSE,
        MouthRegionHit.Top or MouthRegionHit.Bottom => Cursors.SizeNS,
        MouthRegionHit.TopRight or MouthRegionHit.BottomLeft => Cursors.SizeNESW,
        MouthRegionHit.Left or MouthRegionHit.Right => Cursors.SizeWE,
        _ => Cursors.Cross
    };

    public static IReadOnlyDictionary<MouthRegionHit, Point> HandleCentres(Rect rect) => new Dictionary<MouthRegionHit, Point>
    {
        [MouthRegionHit.TopLeft] = rect.TopLeft, [MouthRegionHit.Top] = new(rect.Left + rect.Width / 2, rect.Top), [MouthRegionHit.TopRight] = rect.TopRight,
        [MouthRegionHit.Right] = new(rect.Right, rect.Top + rect.Height / 2), [MouthRegionHit.BottomRight] = rect.BottomRight,
        [MouthRegionHit.Bottom] = new(rect.Left + rect.Width / 2, rect.Bottom), [MouthRegionHit.BottomLeft] = rect.BottomLeft,
        [MouthRegionHit.Left] = new(rect.Left, rect.Top + rect.Height / 2)
    };

    public static MouthRegionHit HitTest(Point point, Rect rect, double handleRadius)
    {
        var handle = HandleCentres(rect).OrderBy(item => (item.Value - point).LengthSquared).First();
        if ((handle.Value - point).Length <= handleRadius) return handle.Key;
        return rect.Contains(point) ? MouthRegionHit.Body : MouthRegionHit.None;
    }

    public static NormalizedMouthRegion Move(NormalizedMouthRegion source, double deltaX, double deltaY)
    {
        var value = source.Normalize();
        return new(Math.Clamp(value.X + deltaX, 0, 1 - value.Width), Math.Clamp(value.Y + deltaY, 0, 1 - value.Height), value.Width, value.Height);
    }

    public static NormalizedMouthRegion Resize(NormalizedMouthRegion source, MouthRegionHit handle, double deltaX, double deltaY, double minimumWidth, double minimumHeight)
    {
        var value = source.Normalize(); var left = value.X; var top = value.Y; var right = value.X + value.Width; var bottom = value.Y + value.Height;
        if (handle is MouthRegionHit.TopLeft or MouthRegionHit.Left or MouthRegionHit.BottomLeft) left = Math.Clamp(left + deltaX, 0, right - minimumWidth);
        if (handle is MouthRegionHit.TopRight or MouthRegionHit.Right or MouthRegionHit.BottomRight) right = Math.Clamp(right + deltaX, left + minimumWidth, 1);
        if (handle is MouthRegionHit.TopLeft or MouthRegionHit.Top or MouthRegionHit.TopRight) top = Math.Clamp(top + deltaY, 0, bottom - minimumHeight);
        if (handle is MouthRegionHit.BottomLeft or MouthRegionHit.Bottom or MouthRegionHit.BottomRight) bottom = Math.Clamp(bottom + deltaY, top + minimumHeight, 1);
        return new(left, top, right - left, bottom - top);
    }

    public static Rect RectFromPoints(Point first, Point second) => new(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y), Math.Abs(second.X - first.X), Math.Abs(second.Y - first.Y));
    public static Size MinimumNormalizedSize(Rect display, double normalizedMinimum, double pixelMinimum) => display.IsEmpty ? new(normalizedMinimum, normalizedMinimum)
        : new(Math.Max(normalizedMinimum, pixelMinimum / display.Width), Math.Max(normalizedMinimum, pixelMinimum / display.Height));
    public static bool MeetsMinimum(NormalizedMouthRegion region, Rect display, double normalizedMinimum, double pixelMinimum)
    {
        var minimum = MinimumNormalizedSize(display, normalizedMinimum, pixelMinimum); return region.Width >= minimum.Width && region.Height >= minimum.Height;
    }
}

public static class UniformImageMapping
{
    public static Rect DisplayRect(double hostWidth, double hostHeight, double sourceWidth, double sourceHeight)
    {
        if (hostWidth <= 0 || hostHeight <= 0 || sourceWidth <= 0 || sourceHeight <= 0) return Rect.Empty;
        var scale = Math.Min(hostWidth / sourceWidth, hostHeight / sourceHeight); var width = sourceWidth * scale; var height = sourceHeight * scale;
        return new((hostWidth - width) / 2, (hostHeight - height) / 2, width, height);
    }
    public static Point Clamp(Point point, Rect display) => new(Math.Clamp(point.X, display.Left, display.Right), Math.Clamp(point.Y, display.Top, display.Bottom));
    public static NormalizedMouthRegion ToNormalized(Rect selection, Rect display)
    {
        var clipped = Rect.Intersect(selection, display); if (clipped.IsEmpty || display.IsEmpty) return NormalizedMouthRegion.Default;
        return new((clipped.Left - display.Left) / display.Width, (clipped.Top - display.Top) / display.Height, clipped.Width / display.Width, clipped.Height / display.Height);
    }
    public static Rect ToDisplay(NormalizedMouthRegion region, Rect display)
    {
        var value = region.Normalize(); return new(display.Left + value.X * display.Width, display.Top + value.Y * display.Height, value.Width * display.Width, value.Height * display.Height);
    }
}
