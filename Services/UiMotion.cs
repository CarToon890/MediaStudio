using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MediaStudio.Services;

/// <summary>
/// Small, quick interface motion (150-250 ms): pages fade and rise in when shown, buttons dip slightly while pressed.
/// Everything is skipped when Windows has "Show animations in Windows" turned off, so the app stays instant for those users.
/// </summary>
public static class UiMotion
{
    public static readonly TimeSpan PageFade = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan PageRise = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan PressDown = TimeSpan.FromMilliseconds(70);
    public static readonly TimeSpan PressUp = TimeSpan.FromMilliseconds(140);
    public const double PressScale = 0.97;

    /// <summary>Tests switch motion off so captures never show a half-faded page.</summary>
    public static bool Disabled { get; set; }
    public static bool Enabled => !Disabled && SystemParameters.ClientAreaAnimation;

    private static bool _installed;

    /// <summary>Registers the press effect for every button. Safe to call more than once.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, _) => Press(s as FrameworkElement, true)), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, _) => Press(s as FrameworkElement, false)), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseLeaveEvent, new MouseEventHandler((s, _) => Press(s as FrameworkElement, false)), true);
    }

    private static void Press(FrameworkElement? button, bool down)
    {
        if (button == null || !Enabled || !button.IsLoaded) return;
        var scale = button.RenderTransform as ScaleTransform;
        if (scale == null)
        {
            if (!down || (button.RenderTransform != null && button.RenderTransform != Transform.Identity)) return; // never replace a transform someone else set
            scale = new ScaleTransform(1, 1);
            button.RenderTransform = scale;
            button.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        var to = down ? PressScale : 1;
        var animation = new DoubleAnimation(to, down ? PressDown : PressUp) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    public static readonly DependencyProperty FadeInProperty = DependencyProperty.RegisterAttached(
        "FadeIn", typeof(bool), typeof(UiMotion), new PropertyMetadata(false, OnFadeInChanged));

    public static bool GetFadeIn(DependencyObject d) => (bool)d.GetValue(FadeInProperty);
    public static void SetFadeIn(DependencyObject d, bool value) => d.SetValue(FadeInProperty, value);

    private static void OnFadeInChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.IsVisibleChanged -= OnVisibleChanged;
        if ((bool)e.NewValue) element.IsVisibleChanged += OnVisibleChanged;
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement page || e.NewValue is not true || !Enabled || !page.IsLoaded) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, PageFade) { EasingFunction = ease });
        // A transform that came from a style is frozen and cannot be animated; give the page its own.
        if (page.RenderTransform is not TranslateTransform { IsFrozen: false } move) page.RenderTransform = move = new TranslateTransform();
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, PageRise) { EasingFunction = ease });
    }
}
