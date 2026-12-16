using System;
using System.Windows;
using System.Windows.Input;

namespace Horizon.Stealth.Services;

public static class ElementProximity
{
    private const double ProximityRange = 70.0;
    private const double MaxExtraScale = 0.6;
    private const double MaxGlow = 0.85;

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ElementProximity), new PropertyMetadata(false, OnEnabledChanged));

    public static readonly DependencyProperty ScaleProperty =
        DependencyProperty.RegisterAttached("Scale", typeof(double), typeof(ElementProximity), new PropertyMetadata(1.0));

    public static readonly DependencyProperty InverseScaleProperty =
        DependencyProperty.RegisterAttached("InverseScale", typeof(double), typeof(ElementProximity), new PropertyMetadata(1.0));

    public static readonly DependencyProperty GlowOpacityProperty =
        DependencyProperty.RegisterAttached("GlowOpacity", typeof(double), typeof(ElementProximity), new PropertyMetadata(0.0));

    private static readonly DependencyProperty HookProperty =
        DependencyProperty.RegisterAttached("Hook", typeof(object), typeof(ElementProximity));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
    public static double GetScale(DependencyObject d) => (double)d.GetValue(ScaleProperty);
    public static void SetScale(DependencyObject d, double value) => d.SetValue(ScaleProperty, value);
    public static double GetInverseScale(DependencyObject d) => (double)d.GetValue(InverseScaleProperty);
    public static void SetInverseScale(DependencyObject d, double value) => d.SetValue(InverseScaleProperty, value);
    public static double GetGlowOpacity(DependencyObject d) => (double)d.GetValue(GlowOpacityProperty);
    public static void SetGlowOpacity(DependencyObject d, double value) => d.SetValue(GlowOpacityProperty, value);

    private sealed class Hook
    {
        public Window Window = null!;
        public MouseEventHandler Move = null!;
        public MouseEventHandler Leave = null!;
    }

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        if ((bool)e.NewValue)
        {
            fe.Loaded += OnLoaded;
            fe.Unloaded += OnUnloaded;
            if (fe.IsLoaded) Attach(fe);
        }
        else
        {
            fe.Loaded -= OnLoaded;
            fe.Unloaded -= OnUnloaded;
            Detach(fe);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Attach((FrameworkElement)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach((FrameworkElement)sender);

    private static void Attach(FrameworkElement fe)
    {
        Detach(fe);
        var window = Window.GetWindow(fe);
        if (window == null) return;
        var hook = new Hook { Window = window };
        hook.Move = (s, a) => Update(fe, a.GetPosition(fe));
        hook.Leave = (s, a) => Reset(fe);
        window.PreviewMouseMove += hook.Move;
        window.MouseLeave += hook.Leave;
        fe.SetValue(HookProperty, hook);
    }

    private static void Detach(FrameworkElement fe)
    {
        if (fe.GetValue(HookProperty) is Hook hook)
        {
            hook.Window.PreviewMouseMove -= hook.Move;
            hook.Window.MouseLeave -= hook.Leave;
            fe.ClearValue(HookProperty);
        }
        Reset(fe);
    }

    private static void Reset(FrameworkElement fe)
    {
        fe.SetValue(ScaleProperty, 1.0);
        fe.SetValue(InverseScaleProperty, 1.0);
        fe.SetValue(GlowOpacityProperty, 0.0);
    }

    private static void Update(FrameworkElement fe, Point p)
    {
        if (!fe.IsVisible || fe.ActualWidth <= 0 || fe.ActualHeight <= 0)
        {
            Reset(fe);
            return;
        }

        double dx = p.X < 0 ? -p.X : (p.X > fe.ActualWidth ? p.X - fe.ActualWidth : 0.0);
        double dy = p.Y < 0 ? -p.Y : (p.Y > fe.ActualHeight ? p.Y - fe.ActualHeight : 0.0);
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist >= ProximityRange)
        {
            Reset(fe);
            return;
        }

        double t = 1.0 - dist / ProximityRange;
        double eased = t * t * (3.0 - 2.0 * t);
        double scale = 1.0 + MaxExtraScale * eased;
        fe.SetValue(ScaleProperty, scale);
        fe.SetValue(InverseScaleProperty, 1.0 / scale);
        fe.SetValue(GlowOpacityProperty, MaxGlow * eased);
    }
}