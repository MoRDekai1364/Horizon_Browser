using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Horizon.Stealth.Services;

public static class ScrollBarProximity
{
    private const double ProximityRange = 60.0;
    private const double GlowHalfHeight = 75.0;
    private const double MaxExtraScale = 0.55;
    private const double MaxGlow = 0.9;

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ScrollBarProximity), new PropertyMetadata(false, OnEnabledChanged));

    public static readonly DependencyProperty ThumbScaleProperty =
        DependencyProperty.RegisterAttached("ThumbScale", typeof(double), typeof(ScrollBarProximity), new PropertyMetadata(1.0));

    public static readonly DependencyProperty GlowOpacityProperty =
        DependencyProperty.RegisterAttached("GlowOpacity", typeof(double), typeof(ScrollBarProximity), new PropertyMetadata(0.0));

    public static readonly DependencyProperty GlowOffsetYProperty =
        DependencyProperty.RegisterAttached("GlowOffsetY", typeof(double), typeof(ScrollBarProximity), new PropertyMetadata(0.0));

    private static readonly DependencyProperty HookProperty =
        DependencyProperty.RegisterAttached("Hook", typeof(object), typeof(ScrollBarProximity));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
    public static double GetThumbScale(DependencyObject d) => (double)d.GetValue(ThumbScaleProperty);
    public static void SetThumbScale(DependencyObject d, double value) => d.SetValue(ThumbScaleProperty, value);
    public static double GetGlowOpacity(DependencyObject d) => (double)d.GetValue(GlowOpacityProperty);
    public static void SetGlowOpacity(DependencyObject d, double value) => d.SetValue(GlowOpacityProperty, value);
    public static double GetGlowOffsetY(DependencyObject d) => (double)d.GetValue(GlowOffsetYProperty);
    public static void SetGlowOffsetY(DependencyObject d, double value) => d.SetValue(GlowOffsetYProperty, value);

    private sealed class Hook
    {
        public Window Window = null!;
        public MouseEventHandler Move = null!;
        public MouseEventHandler Leave = null!;
    }

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollBar bar) return;
        if ((bool)e.NewValue)
        {
            bar.Loaded += OnLoaded;
            bar.Unloaded += OnUnloaded;
            if (bar.IsLoaded) Attach(bar);
        }
        else
        {
            bar.Loaded -= OnLoaded;
            bar.Unloaded -= OnUnloaded;
            Detach(bar);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Attach((ScrollBar)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach((ScrollBar)sender);

    private static void Attach(ScrollBar bar)
    {
        Detach(bar);
        var window = Window.GetWindow(bar);
        if (window == null) return;
        var hook = new Hook { Window = window };
        hook.Move = (s, a) => Update(bar, a.GetPosition(bar));
        hook.Leave = (s, a) => Reset(bar);
        window.PreviewMouseMove += hook.Move;
        window.MouseLeave += hook.Leave;
        bar.SetValue(HookProperty, hook);
    }

    private static void Detach(ScrollBar bar)
    {
        if (bar.GetValue(HookProperty) is Hook hook)
        {
            hook.Window.PreviewMouseMove -= hook.Move;
            hook.Window.MouseLeave -= hook.Leave;
            bar.ClearValue(HookProperty);
        }
        Reset(bar);
    }

    private static void Reset(ScrollBar bar)
    {
        bar.SetValue(ThumbScaleProperty, 1.0);
        bar.SetValue(GlowOpacityProperty, 0.0);
    }

    private static void Update(ScrollBar bar, Point p)
    {
        if (bar.Orientation != Orientation.Vertical || !bar.IsVisible || bar.ActualWidth <= 0 || bar.ActualHeight <= 0)
        {
            Reset(bar);
            return;
        }

        double dx = p.X < 0 ? -p.X : (p.X > bar.ActualWidth ? p.X - bar.ActualWidth : 0.0);
        double dy = p.Y < 0 ? -p.Y : (p.Y > bar.ActualHeight ? p.Y - bar.ActualHeight : 0.0);
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist >= ProximityRange)
        {
            Reset(bar);
            return;
        }

        double t = 1.0 - dist / ProximityRange;
        double eased = t * t * (3.0 - 2.0 * t);
        double y = Math.Clamp(p.Y, 0.0, bar.ActualHeight);
        bar.SetValue(ThumbScaleProperty, 1.0 + MaxExtraScale * eased);
        bar.SetValue(GlowOpacityProperty, MaxGlow * eased);
        bar.SetValue(GlowOffsetYProperty, y - GlowHalfHeight);
    }
}