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
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((TrimTimeline)d).OnPeaksChanged(e.OldValue, e.NewValue)));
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
    /// <summary>Keeps both time labels visible (used by the UI captures; normally they show while dragging or focused).</summary>
    public bool ShowLabels { get => _showLabels; set { _showLabels = value; InvalidateVisual(); } }
    private bool _showLabels;

    private TrimTimelineMath.Part? _drag;
    /// <summary>The handle the keyboard controls (Tab moves start → end). Body means the playhead.</summary>
    private TrimTimelineMath.Part _keyPart = TrimTimelineMath.Part.Start;
    private List<BitmapSource?> _frames = new();

    private static readonly Brush Yellow = Freeze(new SolidColorBrush(Color.FromRgb(255, 214, 10)));
    private static readonly Brush Dim = Freeze(new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)));
    private static readonly Brush Back = Freeze(new SolidColorBrush(Color.FromRgb(11, 15, 23)));
    private static readonly Brush Wave = Freeze(new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)));
    private static readonly Brush AudioWave = Freeze(new SolidColorBrush(Color.FromRgb(110, 168, 230)));
    private static readonly Brush RulerText = Freeze(new SolidColorBrush(Color.FromRgb(178, 178, 172)));
    private static readonly Pen RulerPen = FreezePen(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(110, 110, 104))), 1));
    private static readonly Brush Grip = Freeze(new SolidColorBrush(Color.FromRgb(60, 50, 0)));
    private static readonly Brush LabelBack = Freeze(new SolidColorBrush(Color.FromArgb(235, 20, 20, 18)));
    private static readonly Typeface LabelFont = new("Consolas");
    private static readonly Pen FocusPen = new(Freeze(new SolidColorBrush(Color.FromRgb(120, 170, 255))), 1.5);

    static TrimTimeline() { FocusPen.Freeze(); }

    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    /// <summary>Time ticks along the top of an audio strip, spaced at a round number of seconds (1, 2, 5, 10 ... times a power of ten).</summary>
    private void DrawRuler(DrawingContext dc, double left, double width, double h, double total, double rulerHeight)
    {
        var rawStep = total / Math.Max(3, (int)(width / 110));
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(rawStep, 0.001))));
        var normalized = rawStep / magnitude;
        var step = (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10) * magnitude;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var t = 0d; t <= total + step / 2; t += step)
        {
            var x = left + Math.Min(1, t / total) * width;
            dc.DrawLine(RulerPen, new Point(x, rulerHeight - 8), new Point(x, rulerHeight - 1));
            var label = new FormattedText(TrimTimelineMath.FormatTime(t), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFont, 10.5, RulerText, dpi);
            dc.DrawText(label, new Point(Math.Min(x + 3, left + width - label.Width - 2), 3));
        }
        dc.DrawLine(RulerPen, new Point(left, rulerHeight), new Point(left + width, rulerHeight));
    }

    public TrimTimeline()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = null;
        MinHeight = 64;
        SnapsToDevicePixels = true;
    }

    private void OnPeaksChanged(object? oldValue, object? newValue)
    {
        // A list that fills up after it was bound (the audio waveform) must repaint as it changes.
        if (oldValue is System.Collections.Specialized.INotifyCollectionChanged oldList) oldList.CollectionChanged -= OnPeaksCollectionChanged;
        if (newValue is System.Collections.Specialized.INotifyCollectionChanged newList) newList.CollectionChanged += OnPeaksCollectionChanged;
    }

    private void OnPeaksCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => InvalidateVisual();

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

        // Waveform: along the bottom over the frames (video), or centred under a time ruler when there are no frames (audio)
        var peaks = Peaks;
        var audioOnly = _frames.Count == 0;
        const double rulerHeight = 22;
        if (audioOnly && hasClip) DrawRuler(dc, trackLeft, trackWidth, h, total, rulerHeight);
        if (peaks is { Count: > 0 })
        {
            var bars = (int)Math.Max(1, Math.Floor(trackWidth / 3));
            var maxHeight = audioOnly ? (h - rulerHeight - 8) : h * 0.42;
            var centre = audioOnly ? rulerHeight + (h - rulerHeight) / 2 : 0;
            for (var b = 0; b < bars; b++)
            {
                var from = (int)((long)b * peaks.Count / bars);
                var to = Math.Max(from + 1, (int)((long)(b + 1) * peaks.Count / bars));
                var peak = 0d;
                for (var k = from; k < Math.Min(to, peaks.Count); k++) peak = Math.Max(peak, peaks[k]);
                var bh = Math.Max(1.5, Math.Min(1, audioOnly ? peak : Math.Sqrt(peak)) * maxHeight);
                var bar = audioOnly ? new Rect(trackLeft + b * 3, centre - bh / 2, 2, bh) : new Rect(trackLeft + b * 3, h - 3 - bh, 2, bh);
                dc.DrawRoundedRectangle(audioOnly ? AudioWave : Wave, null, bar, 1, 1);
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
        var vw = TrimTimelineMath.VisualHandleWidth;
        DrawHandle(dc, startX - vw, h, left: true);
        DrawHandle(dc, endX, h, left: false);
        if (IsKeyboardFocused && _keyPart != TrimTimelineMath.Part.Body)
        {
            var hx = _keyPart == TrimTimelineMath.Part.Start ? startX - vw : endX;
            dc.DrawRoundedRectangle(null, FocusPen, new Rect(hx - 2, -1, vw + 4, h + 2), 7, 7);
        }
        var showStart = ShowLabels || _drag == TrimTimelineMath.Part.Start || (IsKeyboardFocused && _keyPart == TrimTimelineMath.Part.Start);
        var showEnd = ShowLabels || _drag == TrimTimelineMath.Part.End || (IsKeyboardFocused && _keyPart == TrimTimelineMath.Part.End);
        if (showStart) DrawLabel(dc, TrimTimelineMath.FormatTime(Start), startX - vw / 2, w, h);
        if (showEnd) DrawLabel(dc, TrimTimelineMath.FormatTime(End), endX + vw / 2, w, h);

        // Playhead
        if (Position >= 0 && Position <= total)
        {
            var px = TrimTimelineMath.TimeToX(Position, total, w);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(px - 1, -1, 2.5, h + 2), 1, 1);
            dc.DrawEllipse(Brushes.White, null, new Point(px, 0), 3.5, 3.5);
        }

        if (IsKeyboardFocused && _keyPart == TrimTimelineMath.Part.Body) dc.DrawRoundedRectangle(null, FocusPen, new Rect(0.75, 0.75, w - 1.5, h - 1.5), 5, 5);
    }

    /// <summary>Time pill centred on a handle (kept inside the control), shown while dragging or when the handle has keyboard focus.</summary>
    private void DrawLabel(DrawingContext dc, string text, double centreX, double w, double h)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFont, 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var boxW = formatted.Width + 14; var boxH = formatted.Height + 6;
        var x = Math.Clamp(centreX - boxW / 2, 0, Math.Max(0, w - boxW));
        var y = 6.0;
        dc.DrawRoundedRectangle(LabelBack, null, new Rect(x, y, boxW, boxH), 6, 6);
        dc.DrawText(formatted, new Point(x + 7, y + 3));
    }

    private static void DrawHandle(DrawingContext dc, double x, double h, bool left)
    {
        var hw = TrimTimelineMath.VisualHandleWidth;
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
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled || Duration <= 0) return;
        Focus();
        var x = e.GetPosition(this).X;
        _drag = TrimTimelineMath.HitTest(x, Start, End, Duration, ActualWidth);
        _keyPart = _drag.Value;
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
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); _drag = null; InvalidateVisual(); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        // Arriving with Tab starts on the first handle; a click already chose the part in OnMouseLeftButtonDown.
        if (!IsMouseOver || Mouse.LeftButton != MouseButtonState.Pressed) _keyPart = e.OldFocus != null && IsAfterInTabOrder(e.OldFocus) ? TrimTimelineMath.Part.End : TrimTimelineMath.Part.Start;
        InvalidateVisual();
    }

    private bool IsAfterInTabOrder(IInputElement old) => old is UIElement el && el.PointToScreen(new Point()).Y > PointToScreen(new Point()).Y;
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

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsEnabled || Duration <= 0 || e.Key != Key.Tab || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        // Tab walks start handle → end handle before leaving the strip; Shift+Tab walks back.
        var back = Keyboard.Modifiers == ModifierKeys.Shift;
        if (!back && _keyPart == TrimTimelineMath.Part.Start) { Select(TrimTimelineMath.Part.End); e.Handled = true; }
        else if (back && _keyPart == TrimTimelineMath.Part.End) { Select(TrimTimelineMath.Part.Start); e.Handled = true; }
    }

    private void Select(TrimTimelineMath.Part part)
    {
        _keyPart = part;
        InvalidateVisual();
        (UIElementAutomationPeer.FromElement(this) as TimelinePeer)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled || Duration <= 0 || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        var shift = Keyboard.Modifiers == ModifierKeys.Shift;
        var key = e.Key switch { Key.Left => "Left", Key.Right => "Right", Key.Home => "Home", Key.End => "End", _ => null };
        if (key == null) return;
        if (_keyPart == TrimTimelineMath.Part.Body)
        {
            // Playhead mode (after clicking the strip body): arrows move the playhead
            var step = shift ? TrimTimelineMath.BigNudgeSeconds : TrimTimelineMath.NudgeSeconds;
            var target = key switch { "Left" => Position - step, "Right" => Position + step, "Home" => 0, _ => Duration };
            SeekRequested?.Invoke(Math.Clamp(target, 0, Duration));
            e.Handled = true;
            return;
        }
        var value = TrimTimelineMath.KeyTarget(_keyPart, key, shift, Start, End, Duration);
        if (value == null) return;
        SetHandle(_keyPart, value.Value);
        e.Handled = true;
    }

    /// <summary>Moves a handle to <paramref name="seconds"/> (already clamped) and asks the host to show that frame.</summary>
    public void SetHandle(TrimTimelineMath.Part part, double seconds)
    {
        if (part == TrimTimelineMath.Part.Start) Start = seconds; else End = seconds;
        SeekRequested?.Invoke(seconds);
        InvalidateVisual();
        (UIElementAutomationPeer.FromElement(this) as TimelinePeer)?.Changed();
    }

    public TrimTimelineMath.Part KeyPart => _keyPart;

    protected override AutomationPeer OnCreateAutomationPeer() => new TimelinePeer(this);

    private sealed class TimelinePeer(TrimTimeline owner) : FrameworkElementAutomationPeer(owner), System.Windows.Automation.Provider.IRangeValueProvider
    {
        protected override string GetClassNameCore() => nameof(TrimTimeline);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        public override object? GetPattern(PatternInterface patternInterface) => patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

        private bool IsEnd => owner._keyPart == TrimTimelineMath.Part.End;
        protected override string GetNameCore()
        {
            if (owner.Duration <= 0) return "Trim timeline";
            return (IsEnd ? "End of trim " : "Start of trim ") + TrimTimelineMath.FormatTime(Value);
        }

        public void Changed() => RaisePropertyChangedEvent(System.Windows.Automation.RangeValuePatternIdentifiers.ValueProperty, 0d, Value);

        public double Value => IsEnd ? owner.End : owner.Start;
        public bool IsReadOnly => !owner.IsEnabled;
        public double LargeChange => TrimTimelineMath.BigNudgeSeconds;
        public double SmallChange => TrimTimelineMath.NudgeSeconds;
        public double Maximum => IsEnd ? owner.Duration : Math.Max(0, owner.End - TrimTimelineMath.MinClipSeconds);
        public double Minimum => IsEnd ? Math.Min(owner.Duration, owner.Start + TrimTimelineMath.MinClipSeconds) : 0;
        public void SetValue(double value)
        {
            var part = IsEnd ? TrimTimelineMath.Part.End : TrimTimelineMath.Part.Start;
            owner.SetHandle(part, part == TrimTimelineMath.Part.Start
                ? TrimTimelineMath.ClampStart(value, owner.End, owner.Duration)
                : TrimTimelineMath.ClampEnd(value, owner.Start, owner.Duration));
        }
    }
}
