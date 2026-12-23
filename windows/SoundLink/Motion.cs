using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SoundLink;

public partial class MainWindow
{
    private bool MotionEnabled => IsVisible && !_suppressMotion && SystemParameters.ClientAreaAnimation &&
        !SystemParameters.HighContrast;
    private bool _suppressMotion;

    private static DoubleAnimation Ease(double start, double end, int ms) => new(start, end,
        TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop
    };

    private void Reveal(FrameworkElement element)
    {
        if (!MotionEnabled) return;
        element.BeginAnimation(OpacityProperty, Ease(0, 1, 180));
        var translate = new TranslateTransform();
        element.RenderTransform = translate;
        translate.BeginAnimation(TranslateTransform.YProperty, Ease(5, 0, 180));
    }

    private void PressFeedback(object sender, MouseButtonEventArgs args)
    {
        if (!MotionEnabled) return;
        for (var node = args.OriginalSource as Visual; node != null; node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (node is not Button button || !button.IsEnabled) continue;
            var pulse = new ScaleTransform();
            button.RenderTransformOrigin = new Point(.5, .5);
            button.RenderTransform = pulse;
            pulse.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(.96, 1, 160));
            pulse.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(.96, 1, 160));
            break;
        }
    }

    private void SwitchFeedback(object sender, RoutedEventArgs args)
    {
        if (!MotionEnabled || args.OriginalSource is not CheckBox toggle ||
            toggle.Template?.FindName("Knob", toggle) is not FrameworkElement knob) return;
        var slide = new TranslateTransform();
        knob.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, Ease(toggle.IsChecked == true ? -18 : 18, 0, 170));
    }
}
