using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Snaphint
{
    /// <summary>
    /// Half-second fade of a window's contents when it appears and when it closes.
    /// (Regular framed WPF windows can't be made translucent as a whole, so the frame shows at once
    /// and everything inside fades.) A transparent companion window, the editor's tool palette, fades along.
    /// </summary>
    internal static class ContentFade
    {
        private static readonly Duration Length = new(TimeSpan.FromMilliseconds(500));

        /// <summary>Call before the window is shown: contents (and companion) start invisible.</summary>
        public static void PrepareHidden(Window window, Window? companion = null)
        {
            if (window.Content is UIElement content) content.Opacity = 0;
            if (companion != null) companion.Opacity = 0;
        }

        public static void FadeIn(Window window, Window? companion = null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (window.Content is UIElement content)
                content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Length) { EasingFunction = ease });
            companion?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Length) { EasingFunction = ease });
        }

        /// <summary>Every close first fades the contents out, then really closes the window.</summary>
        public static void EnableFadeOut(Window window, Func<Window?> companion)
        {
            bool fading = false, done = false;
            window.Closing += (_, e) =>
            {
                if (done || e.Cancel || window.Content is not UIElement content) return;
                e.Cancel = true;
                if (fading) return;
                fading = true;
                window.IsHitTestVisible = false; // ignore input while fading out

                var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                var fade = new DoubleAnimation(content.Opacity, 0, Length) { EasingFunction = ease };
                fade.Completed += (_, _) =>
                {
                    done = true;
                    window.Close();
                };
                var other = companion();
                other?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(other.Opacity, 0, Length) { EasingFunction = ease });
                content.BeginAnimation(UIElement.OpacityProperty, fade);
            };
        }
    }
}
