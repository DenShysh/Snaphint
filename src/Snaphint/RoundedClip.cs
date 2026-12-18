using System.Windows;
using System.Windows.Media;

namespace Snaphint
{
    /// <summary>
    /// Clips an element to a rounded rectangle of its own size (a Border's CornerRadius doesn't clip its child).
    /// Usage: local:RoundedClip.Radius="8". Cheaper than an OpacityMask.
    /// </summary>
    public static class RoundedClip
    {
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
            "Radius", typeof(double), typeof(RoundedClip), new PropertyMetadata(0.0, OnRadiusChanged));

        public static double GetRadius(DependencyObject d) => (double)d.GetValue(RadiusProperty);
        public static void SetRadius(DependencyObject d, double value) => d.SetValue(RadiusProperty, value);

        private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe) return;
            fe.SizeChanged -= Update;
            fe.SizeChanged += Update;
            Apply(fe);
        }

        private static void Update(object sender, SizeChangedEventArgs e) => Apply((FrameworkElement)sender);

        private static void Apply(FrameworkElement fe)
        {
            double r = GetRadius(fe);
            var clip = new RectangleGeometry(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight), r, r);
            clip.Freeze();
            fe.Clip = clip;
        }
    }
}
