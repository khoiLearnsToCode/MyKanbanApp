using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using KanbanDashboard.Models;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>
    /// Morning planning page: today's checklist on the left (free-text items or tasks picked from
    /// the board), the board's open tasks grouped by deadline on the right. Painted as a single
    /// control plus one text box; it repaints only on changes, hover, or the minute tick.
    /// </summary>
    public class DailyView : Control
    {
        private const int HeaderHeight = 78;
        private const int PanelTitle   = 44;
        private const int RowHeight    = 36;
        private const int SectionRow   = 28;
        private const int BannerHeight = 38;
        private const int InputHeight  = 38;
        private const int Gap          = 16;

        private static readonly Font DateFont     = new("Segoe UI", 17f);
        private static readonly Font SubFont      = new("Segoe UI", 9.5f);
        private static readonly Font TitleFont    = new("Segoe UI", 10.5f, FontStyle.Bold);
        private static readonly Font ItemFont     = new("Segoe UI", 10f);
        private static readonly Font ItemDoneFont = new("Segoe UI", 10f, FontStyle.Strikeout);
        private static readonly Font MetaFont     = new("Segoe UI", 8.5f);
        private static readonly Font SectionFont  = new("Segoe UI", 8.5f, FontStyle.Bold);
        private static readonly CultureInfo En    = CultureInfo.InvariantCulture;

        private enum HitKind { Toggle, Remove, OpenTask, Suggest, CarryOver, DismissCarry }

        private sealed class Hit
        {
            public HitKind   Kind;
            public Rectangle Bounds;
            public DailyItem Item;
            public TaskItem  Task;
        }

        private readonly List<Hit> _hits = new();
        private readonly TextBox   _input;

        private AppData _data = new();
        private Hit     _hover;

        private int _planScroll, _suggestScroll;
        private int _planMaxScroll, _suggestMaxScroll;
        private Rectangle _planList, _suggestList, _inputField;

        public event EventHandler           PlanChanged;
        public event EventHandler<TaskItem> TaskClicked;

        public DailyView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _input = new TextBox
            {
                BorderStyle     = BorderStyle.None,
                Font            = ItemFont,
                PlaceholderText = "Add something to do today, then press Enter"
            };
            _input.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;  // no "ding"
                AddFreeItem(_input.Text);
            };
            _input.GotFocus  += (_, _) => Invalidate(_inputField);  // field border brightens on focus
            _input.LostFocus += (_, _) => Invalidate(_inputField);
            Controls.Add(_input);
        }

        public void SetData(AppData data)
        {
            _data = data;
            // The page background sets the field apart from the panel in light and dark themes.
            var bg    = Color(_data.Theme.BackgroundHex, System.Drawing.Color.FromArgb(48, 52, 70));
            var text  = Color(_data.Theme.TextHex, System.Drawing.Color.Gainsboro);
            _input.BackColor = bg;
            _input.ForeColor = text;
            Invalidate();
        }

        /// <summary>Clears the input if it has focus and text. Returns true if it did (Esc).</summary>
        public bool ClearInput()
        {
            if (!_input.Focused || _input.TextLength == 0) return false;
            _input.Clear();
            return true;
        }

        private static Color Color(string hex, Color fallback) => ColorHelper.ParseHexOrDefault(hex, fallback);

        // ---- plan data -----------------------------------------------------------------------

        private DailyPlan PlanFor(DateTime day, bool create)
        {
            var plan = _data.DailyPlans.FirstOrDefault(p => p.Date.Date == day);
            if (plan == null && create)
            {
                plan = new DailyPlan { Date = day };
                _data.DailyPlans.Add(plan);
            }
            return plan;
        }

        private Dictionary<Guid, TaskItem> TasksById() =>
            _data.Tasks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());

        // An item is still worth doing if it is free text or its task is still open.
        private static bool StillOpen(DailyItem item, Dictionary<Guid, TaskItem> tasks) =>
            !item.Done && (item.TaskId == null ||
                           (tasks.TryGetValue(item.TaskId.Value, out var t) && !t.IsCompleted));

        /// <summary>The most recent earlier day with unfinished items, unless already handled today.</summary>
        private DailyPlan CarryCandidate(Dictionary<Guid, TaskItem> tasks)
        {
            var today = DateTime.Today;
            if (PlanFor(today, create: false)?.CarriedFrom != null)
                return null;
            return _data.DailyPlans
                .Where(p => p.Date.Date < today && p.Items.Any(i => StillOpen(i, tasks)))
                .OrderByDescending(p => p.Date)
                .FirstOrDefault();
        }

        private void AddFreeItem(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return;
            PlanFor(DateTime.Today, create: true).Items.Add(new DailyItem { Text = text });
            _input.Clear();
            Changed(scrollPlanToEnd: true);
        }

        private void AddTask(TaskItem task)
        {
            PlanFor(DateTime.Today, create: true).Items.Add(new DailyItem { Text = task.Title, TaskId = task.Id });
            Changed(scrollPlanToEnd: true);
        }

        private void CarryOver(DailyPlan from, bool keepItems)
        {
            var tasks = TasksById();
            var today = PlanFor(DateTime.Today, create: true);
            if (keepItems)
            {
                foreach (var item in from.Items.Where(i => StillOpen(i, tasks)))
                    if (item.TaskId == null || today.Items.All(i => i.TaskId != item.TaskId))
                        today.Items.Add(new DailyItem { Text = item.Text, TaskId = item.TaskId });
            }
            today.CarriedFrom = from.Date.Date;
            Changed(scrollPlanToEnd: false);
        }

        private void Changed(bool scrollPlanToEnd)
        {
            if (scrollPlanToEnd) _planScroll = int.MaxValue;  // clamped during the next paint
            _hover = null;
            PlanChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        // ---- painting ------------------------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            var g      = e.Graphics;
            var theme  = _data.Theme;
            var bg     = Color(theme.BackgroundHex, System.Drawing.Color.FromArgb(48, 52, 70));
            var panel  = Color(theme.PanelHex,      System.Drawing.Color.FromArgb(41, 44, 60));
            var text   = Color(theme.TextHex,       System.Drawing.Color.Gainsboro);
            var accent = Color(theme.ChillColumnHex, System.Drawing.Color.SteelBlue);
            var soft   = ColorHelper.Blend(text, panel, 0.42f);

            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            _hits.Clear();

            var tasks = TasksById();
            var today = DateTime.Today;
            var plan  = PlanFor(today, create: false);
            var items = plan?.Items ?? new List<DailyItem>();

            var area = new Rectangle(Padding.Left, Padding.Top,
                                     Math.Max(1, Width - Padding.Horizontal), Math.Max(1, Height - Padding.Vertical));

            // Header: date, and progress through today's plan
            int done = items.Count(i => i.Done);
            DrawText(g, today.ToString("dddd, MMMM d", En), DateFont,
                     new Rectangle(area.Left + 4, area.Top + 6, area.Width / 2, 38), text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            string progress = items.Count == 0 ? "Plan your day: pick tasks from your board or type your own."
                                               : $"{done} of {items.Count} done";
            var progressRect = new Rectangle(area.Left + 6, area.Top + 46, 360, 22);
            DrawText(g, progress, SubFont, progressRect, soft, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            if (items.Count > 0)
            {
                int barX = area.Left + 6 + TextRenderer.MeasureText(progress, SubFont).Width + 10;
                var bar = new Rectangle(barX, progressRect.Y + 8, 180, 6);
                using (var track = ColorHelper.RoundedRectPath(bar, 3))
                using (var trackBrush = new SolidBrush(ColorHelper.Blend(bg, text, 0.15f)))
                    g.FillPath(trackBrush, track);
                int fillW = (int)(bar.Width * (done / (float)items.Count));
                if (fillW > 4)
                {
                    using var fill = ColorHelper.RoundedRectPath(new Rectangle(bar.X, bar.Y, fillW, bar.Height), 3);
                    using var fillBrush = new SolidBrush(accent);
                    g.FillPath(fillBrush, fill);
                }
            }

            // Two panels
            int top     = area.Top + HeaderHeight;
            int leftW   = (int)((area.Width - Gap) * 0.58f);
            var left    = new Rectangle(area.Left, top, leftW, area.Bottom - top);
            var right   = Rectangle.FromLTRB(left.Right + Gap, top, area.Right, area.Bottom);

            DrawPanel(g, left, panel);
            DrawPanel(g, right, panel);

            DrawPlanPanel(g, left, items, tasks, panel, text, soft, accent);
            DrawSuggestPanel(g, right, items, tasks, panel, text, soft);
        }

        private static void DrawPanel(Graphics g, Rectangle r, Color panel)
        {
            using var path  = ColorHelper.RoundedRectPath(r, 10);
            using var brush = new SolidBrush(panel);
            g.FillPath(brush, path);
        }

        private void DrawPlanPanel(Graphics g, Rectangle panelRect, List<DailyItem> items,
                                   Dictionary<Guid, TaskItem> tasks, Color panel, Color text, Color soft, Color accent)
        {
            DrawText(g, "Today's plan", TitleFont, new Rectangle(panelRect.X + 16, panelRect.Y, 300, PanelTitle),
                     text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            int y = panelRect.Y + PanelTitle;

            // Carry-over offer for yesterday's (or the last planned day's) unfinished items
            var carry = CarryCandidate(tasks);
            if (carry != null)
            {
                int count  = carry.Items.Count(i => StillOpen(i, tasks));
                var banner = new Rectangle(panelRect.X + 10, y, panelRect.Width - 20, BannerHeight - 6);
                using (var path  = ColorHelper.RoundedRectPath(banner, 7))
                using (var brush = new SolidBrush(ColorHelper.Blend(panel, accent, 0.16f)))
                    g.FillPath(brush, path);

                string when = carry.Date.Date == DateTime.Today.AddDays(-1) ? "yesterday"
                                                                           : carry.Date.ToString("ddd, MMM d", En);
                DrawText(g, $"↻  {count} unfinished from {when}", SubFont,
                         new Rectangle(banner.X + 12, banner.Y, banner.Width - 160, banner.Height), text,
                         TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                var dismiss = new Rectangle(banner.Right - 30, banner.Y, 26, banner.Height);
                var carryBtn = new Rectangle(dismiss.X - 92, banner.Y + 5, 86, banner.Height - 10);
                AddHit(HitKind.CarryOver, carryBtn).Item = null;
                AddHit(HitKind.DismissCarry, dismiss);

                bool hotCarry = _hover?.Kind == HitKind.CarryOver;
                using (var path  = ColorHelper.RoundedRectPath(carryBtn, 5))
                using (var brush = new SolidBrush(hotCarry ? ColorHelper.Soften(accent, 0.15f) : accent))
                    g.FillPath(brush, path);
                DrawText(g, "Carry over", MetaFont, carryBtn, ColorHelper.ContrastColor(accent),
                         TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                DrawText(g, "✕", MetaFont, dismiss, _hover?.Kind == HitKind.DismissCarry ? text : soft,
                         TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                y += BannerHeight;
            }

            // Input field at the bottom
            _inputField = new Rectangle(panelRect.X + 12, panelRect.Bottom - InputHeight - 12, panelRect.Width - 24, InputHeight);
            using (var path   = ColorHelper.RoundedRectPath(_inputField, 8))
            using (var brush  = new SolidBrush(_input.BackColor))
            using (var border = new Pen(ColorHelper.Blend(panel, text, _input.Focused ? 0.40f : 0.18f)))
            {
                g.FillPath(brush, path);
                g.DrawPath(border, path);
            }
            PositionInput();

            // Checklist
            _planList = Rectangle.FromLTRB(panelRect.X + 6, y, panelRect.Right - 6, _inputField.Top - 8);
            int contentH = items.Count * RowHeight;
            _planMaxScroll = Math.Max(0, contentH - _planList.Height);
            _planScroll    = Math.Clamp(_planScroll, 0, _planMaxScroll);

            if (items.Count == 0)
            {
                DrawText(g, "Nothing planned yet.\nPick tasks from your board on the right, or type one below.",
                         SubFont, _planList, soft, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            var clip = g.Clip;
            g.SetClip(_planList);
            int rowY = _planList.Y - _planScroll;
            foreach (var item in items)
            {
                var row = new Rectangle(_planList.X, rowY, _planList.Width, RowHeight);
                rowY += RowHeight;
                if (row.Bottom < _planList.Top || row.Top > _planList.Bottom) continue;
                DrawPlanRow(g, row, item, tasks, panel, text, soft, accent);
            }
            g.Clip = clip;
            DrawScrollHint(g, _planList, _planScroll, _planMaxScroll, contentH, panel, text);
        }

        private void DrawPlanRow(Graphics g, Rectangle row, DailyItem item, Dictionary<Guid, TaskItem> tasks,
                                 Color panel, Color text, Color soft, Color accent)
        {
            tasks.TryGetValue(item.TaskId ?? Guid.Empty, out var task);
            bool rowHover = _hover?.Item == item;

            if (rowHover)
            {
                using var path  = ColorHelper.RoundedRectPath(Rectangle.Inflate(row, -4, -2), 6);
                using var brush = new SolidBrush(ColorHelper.Blend(panel, text, 0.07f));
                g.FillPath(brush, path);
            }

            // Check circle
            var box = new Rectangle(row.X + 14, row.Y + (row.Height - 18) / 2, 18, 18);
            AddHit(HitKind.Toggle, Rectangle.FromLTRB(row.X, row.Y, box.Right + 6, row.Bottom)).Item = item;
            if (item.Done)
            {
                using var fill = new SolidBrush(accent);
                g.FillEllipse(fill, box);
                using var tick = new Pen(ColorHelper.ContrastColor(accent), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(tick, new[] { new Point(box.X + 5, box.Y + 9), new Point(box.X + 8, box.Y + 12), new Point(box.X + 13, box.Y + 6) });
            }
            else
            {
                bool hotBox = _hover?.Kind == HitKind.Toggle && _hover.Item == item;
                using var ring = new Pen(hotBox ? accent : ColorHelper.Blend(panel, text, 0.45f), 1.6f);
                g.DrawEllipse(ring, box);
            }

            // Remove button (only while hovering the row)
            var remove = new Rectangle(row.Right - 34, row.Y, 28, row.Height);
            if (rowHover)
            {
                AddHit(HitKind.Remove, remove).Item = item;
                DrawText(g, "✕", MetaFont, remove, _hover.Kind == HitKind.Remove ? text : soft,
                         TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // Board task details on the right: column colour and deadline
            int textRight = remove.Left - 4;
            if (task != null)
            {
                string due = DueText(task);
                int dueW   = TextRenderer.MeasureText(due, MetaFont).Width;
                var dueRect = new Rectangle(textRight - dueW, row.Y, dueW, row.Height);
                DrawText(g, due, MetaFont, dueRect, task.IsOverdue ? Color(_data.Theme.DoneLateHex, System.Drawing.Color.IndianRed) : soft,
                         TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                var dot = new Rectangle(dueRect.X - 14, row.Y + (row.Height - 8) / 2, 8, 8);
                using (var dotBrush = new SolidBrush(ColumnColor(task)))
                    g.FillEllipse(dotBrush, dot);
                textRight = dot.X - 8;
            }

            string label = task?.Title ?? item.Text;
            var labelRect = Rectangle.FromLTRB(box.Right + 12, row.Y, textRight, row.Bottom);
            if (task != null)
            {
                var open = AddHit(HitKind.OpenTask, labelRect);
                open.Item = item;
                open.Task = task;
            }
            var labelColor = item.Done ? ColorHelper.Blend(text, panel, 0.5f) : text;
            DrawText(g, label, item.Done ? ItemDoneFont : ItemFont, labelRect, labelColor,
                     TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void DrawSuggestPanel(Graphics g, Rectangle panelRect, List<DailyItem> planned,
                                      Dictionary<Guid, TaskItem> tasks, Color panel, Color text, Color soft)
        {
            DrawText(g, "From your board", TitleFont, new Rectangle(panelRect.X + 16, panelRect.Y, 300, PanelTitle),
                     text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            var plannedIds = planned.Where(i => i.TaskId.HasValue).Select(i => i.TaskId.Value).ToHashSet();
            var open = _data.Tasks
                .Where(t => !t.IsCompleted && t.Column != BoardColumn.Done && !plannedIds.Contains(t.Id))
                .OrderBy(t => t.DueAt ?? DateTime.MaxValue).ThenBy(t => t.CreatedAt)
                .ToList();

            _suggestList = Rectangle.FromLTRB(panelRect.X + 6, panelRect.Y + PanelTitle, panelRect.Right - 6, panelRect.Bottom - 10);
            if (open.Count == 0)
            {
                DrawText(g, _data.Tasks.Any(t => !t.IsCompleted) ? "Every open task is already in today's plan."
                                                                 : "No open tasks on your board.",
                         SubFont, _suggestList, soft, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                _suggestMaxScroll = 0;
                return;
            }

            var groups   = open.GroupBy(GroupName).ToList();
            int contentH = groups.Count * SectionRow + open.Count * RowHeight;
            _suggestMaxScroll = Math.Max(0, contentH - _suggestList.Height);
            _suggestScroll    = Math.Clamp(_suggestScroll, 0, _suggestMaxScroll);

            var clip = g.Clip;
            g.SetClip(_suggestList);
            int y = _suggestList.Y - _suggestScroll;
            foreach (var group in groups)
            {
                bool overdue = group.Key == "Overdue";
                DrawText(g, group.Key.ToUpperInvariant(), SectionFont,
                         new Rectangle(_suggestList.X + 12, y, _suggestList.Width - 24, SectionRow),
                         overdue ? Color(_data.Theme.DoneLateHex, System.Drawing.Color.IndianRed) : soft,
                         TextFormatFlags.Left | TextFormatFlags.Bottom);
                y += SectionRow;

                foreach (var task in group)
                {
                    var row = new Rectangle(_suggestList.X, y, _suggestList.Width, RowHeight);
                    y += RowHeight;
                    if (row.Bottom < _suggestList.Top || row.Top > _suggestList.Bottom) continue;
                    DrawSuggestRow(g, row, task, panel, text, soft);
                }
            }
            g.Clip = clip;
            DrawScrollHint(g, _suggestList, _suggestScroll, _suggestMaxScroll, contentH, panel, text);
        }

        private void DrawSuggestRow(Graphics g, Rectangle row, TaskItem task, Color panel, Color text, Color soft)
        {
            bool hover = _hover?.Kind == HitKind.Suggest && ReferenceEquals(_hover.Task, task);
            AddHit(HitKind.Suggest, row).Task = task;

            if (hover)
            {
                using var path  = ColorHelper.RoundedRectPath(Rectangle.Inflate(row, -4, -2), 6);
                using var brush = new SolidBrush(ColorHelper.Blend(panel, text, 0.07f));
                g.FillPath(brush, path);
            }

            var dot = new Rectangle(row.X + 16, row.Y + (row.Height - 8) / 2, 8, 8);
            using (var dotBrush = new SolidBrush(ColumnColor(task)))
                g.FillEllipse(dotBrush, dot);

            // "+" button
            var plus = new Rectangle(row.Right - 36, row.Y + (row.Height - 22) / 2, 22, 22);
            var accent = Color(_data.Theme.ChillColumnHex, System.Drawing.Color.SteelBlue);
            using (var pen = new Pen(hover ? accent : ColorHelper.Blend(panel, text, 0.35f), 1.4f))
                g.DrawEllipse(pen, plus);
            DrawText(g, "+", ItemFont, plus, hover ? accent : soft, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            string due = DueText(task);
            int dueW   = TextRenderer.MeasureText(due, MetaFont).Width;
            var dueRect = new Rectangle(plus.X - 10 - dueW, row.Y, dueW, row.Height);
            DrawText(g, due, MetaFont, dueRect, task.IsOverdue ? Color(_data.Theme.DoneLateHex, System.Drawing.Color.IndianRed) : soft,
                     TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            DrawText(g, task.Title, ItemFont, Rectangle.FromLTRB(dot.Right + 10, row.Y, dueRect.X - 8, row.Bottom), text,
                     TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static void DrawScrollHint(Graphics g, Rectangle list, int scroll, int max, int contentH, Color panel, Color text)
        {
            if (max <= 0) return;
            int trackH = list.Height - 8;
            int thumbH = Math.Max(24, (int)(trackH * (list.Height / (float)contentH)));
            int thumbY = list.Y + 4 + (int)((trackH - thumbH) * (scroll / (float)max));
            using var path  = ColorHelper.RoundedRectPath(new Rectangle(list.Right - 4, thumbY, 4, thumbH), 2);
            using var brush = new SolidBrush(ColorHelper.Blend(panel, text, 0.35f));
            g.FillPath(brush, path);
        }

        private static string GroupName(TaskItem t)
        {
            if (!t.DueAt.HasValue) return "No deadline";
            if (t.IsOverdue) return "Overdue";
            var day = t.DueAt.Value.Date;
            if (day == DateTime.Today) return "Today";
            if (day == DateTime.Today.AddDays(1)) return "Tomorrow";
            if (day < DateTime.Today.AddDays(7)) return "This week";
            return "Later";
        }

        private static string DueText(TaskItem t)
        {
            if (!t.DueAt.HasValue) return "";
            var due = t.DueAt.Value;
            if (t.IsOverdue) return "Overdue · " + due.ToString("MMM d", En);
            if (due.Date == DateTime.Today) return "Due " + due.ToString("h:mm tt", En);
            return "Due " + due.ToString("ddd MMM d", En);
        }

        private Color ColumnColor(TaskItem t) => Color(t.Column switch
        {
            BoardColumn.Urgent      => _data.Theme.UrgentColumnHex,
            BoardColumn.Prioritized => _data.Theme.PrioritizedColumnHex,
            BoardColumn.Chill       => _data.Theme.ChillColumnHex,
            _                       => _data.Theme.DoneColumnHex
        }, System.Drawing.Color.Gray);

        private static void DrawText(Graphics g, string s, Font font, Rectangle r, Color color, TextFormatFlags flags) =>
            TextRenderer.DrawText(g, s, font, r, color, flags | TextFormatFlags.NoPrefix);

        private Hit AddHit(HitKind kind, Rectangle bounds)
        {
            var hit = new Hit { Kind = kind, Bounds = bounds };
            _hits.Add(hit);
            return hit;
        }

        private void PositionInput()
        {
            if (_inputField.Width <= 0) return;
            int h = _input.PreferredHeight;
            var target = new Rectangle(_inputField.X + 12, _inputField.Y + (_inputField.Height - h) / 2,
                                       _inputField.Width - 24, h);
            if (_input.Bounds != target)
                _input.Bounds = target;
        }

        // ---- input ---------------------------------------------------------------------------

        private Hit HitAt(Point p)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                var hit = _hits[i];
                var clip = hit.Kind == HitKind.Suggest ? _suggestList
                         : hit.Kind is HitKind.CarryOver or HitKind.DismissCarry ? hit.Bounds
                         : _planList;
                if (hit.Bounds.Contains(p) && clip.Contains(p))
                    return hit;
            }
            return null;
        }

        // Hovering anywhere on a plan row highlights it (and reveals its remove button).
        private Hit RowHoverAt(Point p)
        {
            var hit = HitAt(p);
            if (hit != null) return hit;
            if (!_planList.Contains(p)) return null;
            return _hits.FirstOrDefault(h => h.Kind == HitKind.Toggle &&
                                             p.Y >= h.Bounds.Top && p.Y < h.Bounds.Bottom) is { } toggle
                ? new Hit { Kind = HitKind.OpenTask, Bounds = toggle.Bounds, Item = toggle.Item }
                : null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hit = RowHoverAt(e.Location);
            if (hit?.Kind == _hover?.Kind && hit?.Item == _hover?.Item && ReferenceEquals(hit?.Task, _hover?.Task))
                return;
            _hover = hit;
            Cursor = hit != null && (hit.Kind != HitKind.OpenTask || hit.Task != null) ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover == null) return;
            _hover = null;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            var hit = HitAt(e.Location);
            switch (hit?.Kind)
            {
                case HitKind.Toggle:
                    hit.Item.Done   = !hit.Item.Done;
                    hit.Item.DoneAt = hit.Item.Done ? DateTime.Now : null;
                    Changed(scrollPlanToEnd: false);
                    break;
                case HitKind.Remove:
                    PlanFor(DateTime.Today, create: false)?.Items.Remove(hit.Item);
                    Changed(scrollPlanToEnd: false);
                    break;
                case HitKind.OpenTask when hit.Task != null:
                    TaskClicked?.Invoke(this, hit.Task);
                    break;
                case HitKind.Suggest:
                    AddTask(hit.Task);
                    break;
                case HitKind.CarryOver:
                case HitKind.DismissCarry:
                    var from = CarryCandidate(TasksById());
                    if (from != null) CarryOver(from, keepItems: hit.Kind == HitKind.CarryOver);
                    break;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int step = -Math.Sign(e.Delta) * RowHeight * 2;
            if (_suggestList.Contains(e.Location))
                _suggestScroll = Math.Clamp(_suggestScroll + step, 0, _suggestMaxScroll);
            else
                _planScroll = Math.Clamp(_planScroll + step, 0, _planMaxScroll);
            _hover = null;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }
    }
}
