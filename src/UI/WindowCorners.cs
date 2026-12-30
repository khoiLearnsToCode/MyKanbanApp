using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>
    /// Rounded corners for the app's borderless windows. Windows 11 clips the window smoothly
    /// (a Region would leave jagged edges); older versions refuse and the window stays square.
    /// </summary>
    internal static class WindowCorners
    {
        private const int  DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int  DWMWA_BORDER_COLOR             = 34;
        private const int  DWMWCP_ROUND                   = 2;
        private const int  DWMWA_COLOR_NONE               = unchecked((int)0xFFFFFFFE);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Rounds the window without Windows' own border. Returns the radius in pixels, 0 if not supported.</summary>
        public static int Round(Form form)
        {
            int corner = DWMWCP_ROUND, noBorder = DWMWA_COLOR_NONE;
            if (DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int)) != 0)
                return 0;
            DwmSetWindowAttribute(form.Handle, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
            return form.LogicalToDeviceUnits(8);  // the radius Windows uses
        }

        /// <summary>
        /// Draws the window's outline on <paramref name="surface"/>, a control that covers one or
        /// more of its corners, so the line follows the curve.
        /// </summary>
        public static void DrawOutline(Graphics g, Form form, Control surface, Color color, int radius)
        {
            if (radius <= 0 || form.WindowState == FormWindowState.Maximized) return;
            var state = g.Save();
            if (surface != form)
                g.TranslateTransform(-surface.Left, -surface.Top);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = ColorHelper.RoundedRectPath(new Rectangle(0, 0, form.Width - 1, form.Height - 1), radius);
            using var pen  = new Pen(color);
            g.DrawPath(pen, path);
            g.Restore(state);
        }
    }
}
