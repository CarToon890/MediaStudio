using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaStudio.Services;

namespace MediaStudio.Views;

/// <summary>
/// iPhone-style trim strip: video frames side by side with the audio waveform over them, yellow handles at the
/// start and end of the kept range, a white playhead, and everything outside the range dimmed.
/// Drag a handle to trim, drag or click the strip to move the playhead. Arrow keys nudge the playhead.
/// </summary>
public sealed class TrimTimeline : FrameworkElement
{
    public static readonly DependencyProperty DurationProperty = Register(nameof(Duration), 0d, true);
    public static readonly DependencyProperty StartProperty = Register(nameof(Start), 0d, true, bindsTwoWay: true);
    public static readonly DependencyProperty EndProperty = Register(nameof(End), 0d, true, bindsTwoWay: true);
    public static readonly DependencyProperty PositionProperty = Register(nameof(Position), 0d, true);
    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(nameof(Peaks), typeof(IReadOnlyList<double>), typeof(TrimTimeline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThumbnailsProperty = DependencyProperty.Register(nameof(Thumbnails), typeof(IReadOnlyList<byte[]?>), typeof(TrimTimeline),
        new FrameworkPropertyMetadata(null, (d, _) => ((TrimTimeline)d).DecodeThumbnails()));

    private static DependencyProperty Register(string name, double def, bool render, bool bindsTwoWay = false) =>
        DependencyProperty.Register(name, typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(def,
            (render ? FrameworkPropertyMetadataOptions.AffectsRender : FrameworkPropertyMetadataOptions.None)
            | (bindsTwoWay ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : FrameworkPropertyMetadataOptions.None)));

    public double Duration { get => (double)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public double Start { get => (double)GetValue(StartProperty); set => SetValue(StartProperty, value); }
    public double End { get => (double)GetValue(EndProperty); set => SetValue(EndProperty, value); }
    public double Position { get => (double)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public IReadOnlyList<double>? Peaks { get => (IReadOnlyList<double>?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public IReadOnlyList<byte[]?>? Thumbnails { get => (IReadOnlyList<byte[]?>?)GetValue(ThumbnailsProperty); set => SetValue(ThumbnailsProperty, value); }

    /// <summary>Asks the host to show the frame at this time (playhead moved, or a handle is being dragged).</summary>
    public event Action<double>? SeekRequested;
    public bool IsDragging => _drag.HasValue;

    private TrimTimelineMath.Part? _drag;
    private List<BitmapSource?> _frames = new();

    private static readonly Brush Yellow = Freeze(new SolidColorBrush(Color.FromRgb(255, 214, 10)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)));
    private static readonly Brush Back = Freeze(new SolidColorBrush(Color.FromRgb(11, 15, 23)));
    private static readonly Brush Wave = Freeze(new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)));
    private static readonly Brush Grip = Freeze(new SolidColorBrush(Color.FromRgb(60, 50, 0)));
    private static readonly Pen FocusPen = new(Freeze(new SolidColorBrush(Color.FromRgb(120, 170, 255))), 1.5);

    static TrimTimeline() { FocusPen.Freeze(); }

    public TrimTimeline()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = null;
        MinHeight = 64;
        SnapsToDevicePixels = true;
    }

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private void DecodeThumbnails()
    {
        _frames = (Thumbnails ?? Array.Empty<byte[]?>()).Select(Decode).ToList();
        InvalidateVisual();
    }

    private static BitmapSource? Decode(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch { return null; }
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 300 : available.Width, double.IsInfinity(available.Height) ? 76 : Math.Min(available.Height, 76));

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 2 * TrimTimelineMath.HandleWidth + 4 || h <= 8) return;
        var hw = TrimTimelineMath.HandleWidth;
        var trackLeft = hw;
        var trackWidth = TrimTimelineMath.TrackWidth(w);
        var total = Duration;
        var hasClip = total > 0;

        dc.DrawRoundedRectangle(Back, null, new Rect(trackLeft, 0, trackWidth, h), 4, 4);
        dc.PushClip(new RectangleGeometry(new Rect(trackLeft, 0, trackWidth, h), 4, 4));

        // Filmstrip: each frame fills its slot (cropped to fit, not stretched)
        if (_frames.Count > 0)
        {
            var slot = trackWidth / _frames.Count;
            for (var i = 0; i < _frames.Count; i++)
            {
                var frame = _frames[i];
                if (frame == null) continue;
                var scale = Math.Max(slot / frame.PixelWidth, h / frame.PixelHeight);
                var iw = frame.PixelWidth * scale;
                var ih = frame.PixelHeight * scale;
                var x = trackLeft + i * slot;
                dc.PushClip(new RectangleGeometry(new Rect(x, 0, slot + 0.5, h)));
                dc.DrawImage(frame, new Rect(x + (slot - iw) / 2, (h - ih) / 2, iw, ih));
                dc.Pop();
            }
        }

        // Waveform along the bottom, over the frames
        var peaks = Peaks;
        if (peaks is { Count: > 0 })
        {
            var bars = (int)Math.Max(1, Math.Floor(trackWidth / 3));
            var maxHeight = h * 0.42;
            for (var b = 0; b < bars; b++)
            {
                var from = (int)((long)b * peaks.Count / bars);
                var to = Math.Max(from + 1, (int)((long)(b + 1) * peaks.Count / bars));
                var peak = 0d;
                for (var k = from; k < Math.Min(to, peaks.Count); k++) peak = Math.Max(peak, peaks[k]);
                var bh = Math.Max(1.5, Math.Min(1, Math.Sqrt(peak)) * maxHeight);
                dc.DrawRoundedRectangle(Wave, null, new Rect(trackLeft + b * 3, h - 3 - bh, 2, bh), 1, 1);
            }
        }
        dc.Pop();
        if (!hasClip) return;

        var startX = TrimTimelineMath.TimeToX(Start, total, w);
        var endX = TrimTimelineMath.TimeToX(End, total, w);
        if (endX < startX) endX = startX;

        // Dim what will be cut away
        if (startX > trackLeft) dc.DrawRectangle(Dim, null, new Rect(trackLeft, 0, startX - trackLeft, h));
        if (endX < trackLeft + trackWidth) dc.DrawRectangle(Dim, null, new Rect(endX, 0, trackLeft + trackWidth - endX, h));

        // Selection frame and handles
        dc.DrawRectangle(Yellow, null, new Rect(startX, 0, Math.Max(0, endX - startX), 3));
        dc.DrawRectangle(Yellow, null, new Rect(startX, h - 3, Math.Max(0, endX - startX), 3));
        DrawHandle(dc, startX - hw, h, left: true);
        DrawHandle(dc, endX, h, left: false);

        // Playhead
        if (Position >= 0 && Position <= total)
        {
            var px = TrimTimelineMath.TimeToX(Position, total, w);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(px - 1, -1, 2.5, h + 2), 1, 1);
            dc.DrawEllipse(Brushes.White, null, new Point(px, 0), 3.5, 3.5);
        }

        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, FocusPen, new Rect(0.75, 0.75, w - 1.5, h - 1.5), 5, 5);
    }

    private static void DrawHandle(DrawingContext dc, double x, double h, bool left)
    {
        var hw = TrimTimelineMath.HandleWidth;
        var radius = new CornerRadius(left ? 6 : 0, left ? 0 : 6, left ? 0 : 6, left ? 6 : 0);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double r = 6;
            if (left)
            {
                g.BeginFigure(new Point(x + hw, 0), true, true);
                g.LineTo(new Point(x + r, 0), true, false);
                g.ArcTo(new Point(x, r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
                g.LineTo(new Point(x, h - r), true, false);
                g.ArcTo(new Point(x + r, h), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
                g.LineTo(new Point(x + hw, h), true, false);
            }
            else
            {
                g.BeginFigure(new Point(x, 0), true, true);
                g.LineTo(new Point(x + hw - r, 0), true, false);
                g.ArcTo(new Point(x + hw, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(x + hw, h - r), true, false);
                g.ArcTo(new Point(x + hw - r, h), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(x, h), true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(Yellow, null, geo);
        var gripPen = new Pen(Grip, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        gripPen.Freeze();
        var cx = x + hw / 2;
        dc.DrawLine(gripPen, new Point(cx, h / 2 - 9), new Point(cx, h / 2 + 9));
        _ = radius;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled || Duration <= 0) return;
        Focus();
        var x = e.GetPosition(this).X;
        _drag = TrimTimelineMath.HitTest(x, Start, End, Duration, ActualWidth);
        CaptureMouse();
        Apply(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var x = e.GetPosition(this).X;
        if (!_drag.HasValue || e.LeftButton != MouseButtonState.Pressed)
        {
            if (IsEnabled && Duration > 0)
                Cursor = TrimTimelineMath.HitTest(x, Start, End, Duration, ActualWidth) == TrimTimelineMath.Part.Body ? Cursors.Hand : Cursors.SizeWE;
            return;
        }
        Apply(x);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); _drag = null; }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

    private void Apply(double x)
    {
        var seconds = TrimTimelineMath.XToTime(x, Duration, ActualWidth);
        switch (_drag)
        {
            case TrimTimelineMath.Part.Start:
                Start = TrimTimelineMath.ClampStart(seconds, End, Duration);
                SeekRequested?.Invoke(Start);
                break;
            case TrimTimelineMath.Part.End:
                End = TrimTimelineMath.ClampEnd(seconds, Start, Duration);
                SeekRequested?.Invoke(End);
                break;
            default:
                SeekRequested?.Invoke(Math.Clamp(seconds, 0, Duration));
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled || Duration <= 0 || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        var step = Keyboard.Modifiers == ModifierKeys.Shift ? 1.0 : TrimTimelineMath.NudgeSeconds;
        if (e.Key == Key.Left) { SeekRequested?.Invoke(Math.Max(0, Position - step)); e.Handled = true; }
        else if (e.Key == Key.Right) { SeekRequested?.Invoke(Math.Min(Duration, Position + step)); e.Handled = true; }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TimelinePeer(this);

    private sealed class TimelinePeer(TrimTimeline owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(TrimTimeline);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetNameCore()
        {
            var baseName = base.GetNameCore();
            if (!string.IsNullOrEmpty(baseName)) return baseName;
            return owner.Duration > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Trim range {owner.Start:F1} to {owner.End:F1} of {owner.Duration:F1} seconds")
                : "Trim timeline";
        }
    }
}
