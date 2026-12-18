using System;
using System.Collections.Generic;
using System.Windows.Automation;

namespace Snaphint
{
    /// <summary>
    /// Reads the page address from a browser window's address bar with UI Automation.
    /// Works for Chrome, Edge, Firefox and other Chromium browsers. Empty when it can't be read.
    /// </summary>
    internal static class BrowserUrl
    {
        private const int MaxDepth = 14;
        private const int MaxNodes = 600;

        public static string Read(IntPtr hwnd)
        {
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return "";
                var walker = TreeWalker.ControlViewWalker;

                // Breadth-first through the browser frame, never into the page itself (Document):
                // the address bar is the first edit box in the toolbar.
                var queue = new Queue<(AutomationElement Element, int Depth)>();
                queue.Enqueue((root, 0));
                int visited = 0;
                while (queue.Count > 0 && visited++ < MaxNodes)
                {
                    var (element, depth) = queue.Dequeue();
                    var type = element.Current.ControlType;
                    if (type == ControlType.Document) continue;
                    if (type == ControlType.Edit && element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                    {
                        var url = Normalize(((ValuePattern)pattern).Current.Value);
                        if (url.Length > 0) return url;
                    }
                    if (depth >= MaxDepth) continue;
                    for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                        queue.Enqueue((child, depth + 1));
                }
            }
            catch
            {
                // The window closed, or the browser refused: no URL then.
            }
            return "";
        }

        /// <summary>
        /// Chromium hides "https://" in the address bar: put it back. Text that isn't an address
        /// (a search being typed, an empty new tab) gives "".
        /// </summary>
        private static string Normalize(string? value)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0 || text.IndexOf(' ') >= 0) return "";
            if (text.IndexOf("://", StringComparison.Ordinal) > 0) return text;
            if (text.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return text;
            if (text.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)) return "http://" + text;
            return text.IndexOf('.') > 0 ? "https://" + text : "";
        }
    }
}
