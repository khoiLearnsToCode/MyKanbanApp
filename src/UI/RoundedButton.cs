using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>
    /// Header button painted to match <see cref="ViewTabs"/>: rounded corners, a 1px outline and
    /// a soft hover tint. Its width comes from the measured text, so it fits at any scaling.
    /// BackColor is the colour around the rounded corners (the header background).
    /// </summary>
    public class RoundedButton : Control
    {
        private const int Radius      = 7;
        private const int TextPadding = 34;

        private bool _hover, _pressed;
        private int  _minWidth;

        public Color FieldColor  { get; set; } = SystemColors.Control;
        public Color BorderColor { get; set; } = SystemColors.ControlDark;

        public RoundedButton(string text, int minWidth, Font font = null)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);  // arrow keys never land on it
            Cursor    = Cursors.Hand;
            Height    = 34;
            _minWidth = minWidth;
            if (font != null) Font = font;
            Text = text;
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); UpdateWidth(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateWidth(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateWidth(); }

        private void UpdateWidth() =>
            Width = Math.Max(_minWidth, TextRenderer.MeasureText(Text, Font).Width + TextPadding);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var fill = FieldColor;
            if (_pressed)    fill = ColorHelper.Blend(FieldColor, ForeColor, 0.18f);
            else if (_hover) fill = ColorHelper.Blend(FieldColor, ForeColor, 0.10f);

            using (var path  = ColorHelper.RoundedRectPath(new Rectangle(0, 0, Width - 1, Height - 1), Radius))
            using (var brush = new SolidBrush(fill))
            using (var pen   = new Pen(BorderColor))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _pressed = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _pressed = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_pressed) return;
            _pressed = false;
            Invalidate();
        }
    }
}
