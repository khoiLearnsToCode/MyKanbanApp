using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>
    /// Segmented "Board | Calendar | Daily" switch, painted as one control. Segment widths come
    /// from the measured text, so it fits at any display scaling.
    /// </summary>
    public class ViewTabs : Control
    {
        private static readonly Font TabFont = new("Segoe UI", 9f);
        private const int SegmentPadding = 26;
        private const int Inset          = 3;

        private readonly string[] _tabs;
        private int[] _edges = Array.Empty<int>();  // x position where each segment starts, plus the end
        private int _selected;
        private int _hover = -1;

        public event EventHandler SelectedIndexChanged;

        public Color FieldColor  { get; set; } = SystemColors.Control;
        public Color BorderColor { get; set; } = SystemColors.ControlDark;
        public Color AccentColor { get; set; } = Color.SteelBlue;

        public ViewTabs(params string[] tabs)
        {
            _tabs = tabs;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Height = 34;
            UpdateSize();
        }

        /// <summary>Changing it in code does not raise <see cref="SelectedIndexChanged"/>.</summary>
        public int SelectedIndex
        {
            get => _selected;
            set { _selected = Math.Clamp(value, 0, _tabs.Length - 1); Invalidate(); }
        }

        private void UpdateSize()
        {
            _edges = new int[_tabs.Length + 1];
            int x = 0;
            for (int i = 0; i < _tabs.Length; i++)
            {
                _edges[i] = x;
                x += TextRenderer.MeasureText(_tabs[i], TabFont).Width + SegmentPadding;
            }
            _edges[_tabs.Length] = x;
            Width = x + 1;
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            UpdateSize();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var path  = ColorHelper.RoundedRectPath(new Rectangle(0, 0, Width - 1, Height - 1), 7))
            using (var fill  = new SolidBrush(FieldColor))
            using (var pen   = new Pen(BorderColor))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }

            for (int i = 0; i < _tabs.Length; i++)
            {
                var seg = Rectangle.FromLTRB(_edges[i] + Inset, Inset, _edges[i + 1] - Inset + 1, Height - Inset - 1);
                Color textColor = ForeColor;
                if (i == _selected)
                {
                    using var path  = ColorHelper.RoundedRectPath(seg, 5);
                    using var brush = new SolidBrush(AccentColor);
                    g.FillPath(brush, path);
                    textColor = ColorHelper.ContrastColor(AccentColor);
                }
                else if (i == _hover)
                {
                    using var path  = ColorHelper.RoundedRectPath(seg, 5);
                    using var brush = new SolidBrush(ColorHelper.Blend(FieldColor, ForeColor, 0.10f));
                    g.FillPath(brush, path);
                }

                TextRenderer.DrawText(g, _tabs[i], TabFont, seg, textColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private int IndexAt(int x)
        {
            for (int i = 0; i < _tabs.Length; i++)
                if (x >= _edges[i] && x < _edges[i + 1])
                    return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexAt(e.X);
            if (i == _hover) return;
            _hover = i;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = IndexAt(e.X);
            if (e.Button != MouseButtons.Left || i < 0 || i == _selected) return;
            SelectedIndex = i;
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
