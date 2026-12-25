using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LiteAIChat.Services;

namespace LiteAIChat.Helpers
{
    public static class MarkdownViewerBehavior
    {
        public static readonly DependencyProperty MarkdownProperty =
            DependencyProperty.RegisterAttached(
                "Markdown",
                typeof(string),
                typeof(MarkdownViewerBehavior),
                new PropertyMetadata(null, OnInputChanged));

        public static readonly DependencyProperty IsStreamingProperty =
            DependencyProperty.RegisterAttached(
                "IsStreaming",
                typeof(bool),
                typeof(MarkdownViewerBehavior),
                new PropertyMetadata(false, OnStreamingChanged));

        private static readonly DependencyProperty ThrottleTimerProperty =
            DependencyProperty.RegisterAttached(
                "ThrottleTimer",
                typeof(DispatcherTimer),
                typeof(MarkdownViewerBehavior),
                new PropertyMetadata(null));

        private static readonly DependencyProperty ForwardWheelAttachedProperty =
            DependencyProperty.RegisterAttached(
                "ForwardWheelAttached",
                typeof(bool),
                typeof(MarkdownViewerBehavior),
                new PropertyMetadata(false));

        public static string GetMarkdown(DependencyObject obj) => (string)obj.GetValue(MarkdownProperty);
        public static void SetMarkdown(DependencyObject obj, string value) => obj.SetValue(MarkdownProperty, value);

        public static bool GetIsStreaming(DependencyObject obj) => (bool)obj.GetValue(IsStreamingProperty);
        public static void SetIsStreaming(DependencyObject obj, bool value) => obj.SetValue(IsStreamingProperty, value);

        private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is RichTextBox rtb)) return;
            EnsureMouseWheelBubble(rtb);

            if (!GetIsStreaming(rtb))
            {
                StopTimer(rtb);
                RenderNow(rtb);
                return;
            }

            var timer = (DispatcherTimer)rtb.GetValue(ThrottleTimerProperty);
            if (timer == null)
            {
                RenderNow(rtb);
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
                timer.Tick += (s, args) =>
                {
                    timer.Stop();
                    RenderNow(rtb);
                };
                rtb.SetValue(ThrottleTimerProperty, timer);
            }
            else if (!timer.IsEnabled)
            {
                timer.Start();
            }
        }

        private static void OnStreamingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is RichTextBox rtb && !(bool)e.NewValue)
            {
                StopTimer(rtb);
                RenderNow(rtb);
            }
        }

        private static void StopTimer(RichTextBox rtb)
        {
            if (rtb.GetValue(ThrottleTimerProperty) is DispatcherTimer timer && timer.IsEnabled)
                timer.Stop();
        }

        private static void RenderNow(RichTextBox rtb)
        {
            var text = GetMarkdown(rtb) ?? "";
            rtb.Document = MarkdownRenderer.Render(text, renderAsMarkdown: true);
        }

        private static void EnsureMouseWheelBubble(RichTextBox rtb)
        {
            if ((bool)rtb.GetValue(ForwardWheelAttachedProperty))
                return;

            rtb.SetValue(ForwardWheelAttachedProperty, true);
            rtb.PreviewMouseWheel += (s, args) =>
            {
                if (!args.Handled)
                {
                    args.Handled = true;
                    var bubble = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = s
                    };
                    if (rtb.Parent is UIElement parent)
                        parent.RaiseEvent(bubble);
                }
            };
        }
    }
}
