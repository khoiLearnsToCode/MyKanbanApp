using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KanbanDashboard.Models;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    public partial class MainForm : Form
    {
        private readonly DataStore _store = new();
        private AppData _data;
        private bool    _saveErrorShown;

        private readonly System.Windows.Forms.Timer _deadlineTimer = new() { Interval = 60_000 };
        private readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 1_000 };

        public MainForm()
        {
            BuildLayout();
            FocusLog.Attach(this);
            WireEvents();

            _data = _store.Load();
            if (_store.LoadWarning != null)
                Shown += (_, _) => MessageBox.Show(this, _store.LoadWarning, "Khoi's Kanban",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);

            ApplyTheme();
            RenderBoard();
            SetView(_data.View);

            _deadlineTimer.Tick += (_, _) => OnDeadlineTick();
            _deadlineTimer.Start();

            _clockTimer.Tick += (_, _) => _clockLabel.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer.Start();
        }

        private void WireEvents()
        {
            _addTaskButton.Click   += (_, _) => AddTask();
            _syncButton.MouseUp    += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && _syncButton.ClientRectangle.Contains(e.Location)) _ = SyncCalendarAsync();
            };
            _moreButton.Click      += (_, _) => ShowMoreMenu();
            _syncToolTip.SetToolTip(_syncButton, "Sync your LMS calendar and, once connected in More…, new Gmail deadlines");
            _syncToolTip.SetToolTip(_moreButton, "Read deadlines from a picture or Gmail, import a calendar file, settings.\nYou can also paste (Ctrl+V) or drop a screenshot anywhere.");
            _viewTabs.SelectedIndexChanged += (_, _) => { SetView(ViewNames[_viewTabs.SelectedIndex]); SaveBoard(); };
            _clearDoneButton.Click += (_, _) => ClearDone();

            foreach (var col in _allColumns)
            {
                col.QuickAddRequested += (_, column) => AddTask(column);
            }

            FormClosing += OnFormClosingSave;

            MouseDown        += OnTopBarMouseDown;
            _topBar.MouseDown      += OnTopBarMouseDown;
            _appTitleLabel.MouseDown += OnTopBarMouseDown;
            _clockLabel.MouseDown    += OnTopBarMouseDown;

            EnablePictureDrop();

            KeyPreview = true;
            KeyDown    += OnGlobalKeyDown;
        }

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION       = 0x02;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, uint flags);

        private const int  WM_SETREDRAW     = 0x000B;
        private const uint RDW_INVALIDATE   = 0x0001;
        private const uint RDW_ERASE        = 0x0004;
        private const uint RDW_ALLCHILDREN  = 0x0080;
        private const uint RDW_UPDATENOW    = 0x0100;
        private const uint RDW_FRAME        = 0x0400;

        private void OnTopBarMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        private const int WM_NCHITTEST  = 0x0084;
        private const int HTLEFT        = 10;
        private const int HTRIGHT       = 11;
        private const int HTTOP         = 12;
        private const int HTTOPLEFT     = 13;
        private const int HTTOPRIGHT    = 14;
        private const int HTBOTTOM      = 15;
        private const int HTBOTTOMLEFT  = 16;
        private const int HTBOTTOMRIGHT = 17;
        private const int GripSize      = 8;

        // Left/Right change the calendar month. Handled here, before focused buttons would use
        // the arrows to move focus.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Ctrl+1/2/3 switch between Board, Calendar and Daily.
            if (_dragCard == null && keyData is (Keys.Control | Keys.D1) or (Keys.Control | Keys.D2) or (Keys.Control | Keys.D3))
            {
                var view = ViewNames[(keyData & Keys.KeyCode) - Keys.D1];
                if (view != _data.View) { SetView(view); SaveBoard(); }
                return true;
            }
            if (_dragCard == null && keyData == (Keys.Control | Keys.V) && PastePicture())
                return true;
            if (_calendarView?.Visible == true && _dragCard == null &&
                (keyData == Keys.Left || keyData == Keys.Right))
            {
                _calendarView.Month = _calendarView.Month.AddMonths(keyData == Keys.Left ? -1 : 1);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                int lp  = (int)m.LParam.ToInt64();
                var pos = PointToClient(new Point((short)(lp & 0xFFFF), (short)(lp >> 16)));

                bool left   = pos.X <= GripSize;
                bool right  = pos.X >= Width  - GripSize;
                bool top    = pos.Y <= GripSize;
                bool bottom = pos.Y >= Height - GripSize;

                if      (top    && left)  { m.Result = (IntPtr)HTTOPLEFT;     return; }
                else if (top    && right) { m.Result = (IntPtr)HTTOPRIGHT;    return; }
                else if (bottom && left)  { m.Result = (IntPtr)HTBOTTOMLEFT;  return; }
                else if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                else if (left)            { m.Result = (IntPtr)HTLEFT;        return; }
                else if (right)           { m.Result = (IntPtr)HTRIGHT;       return; }
                else if (top)             { m.Result = (IntPtr)HTTOP;         return; }
                else if (bottom)          { m.Result = (IntPtr)HTBOTTOM;      return; }
            }

            base.WndProc(ref m);
        }
        private void OnGlobalKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.T && e.Control)
            {
                e.SuppressKeyPress = true;
                if (_dailyView?.Visible == true)
                    _dailyView.FocusInput();  // on the Daily tab, Ctrl+T adds to today's plan
                else if (_dragCard == null)
                    AddTask();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                if (_dragCard != null)
                    _dragCard.CancelDrag();
                else if (_dailyView?.ClearInput() == true)
                    return;  // first Esc clears what was being typed
                else
                    Application.Exit();
            }
        }

        private void SaveBoard()
        {
            if (_store.Save(_data, out var error))
            {
                _saveErrorShown = false;
                return;
            }

            // Warn once per failure streak; the timer may retry saving every minute.
            if (_saveErrorShown)
                return;
            _saveErrorShown = true;
            MessageBox.Show(this, "Your board could not be saved:\n" + error +
                "\n\nChanges are kept in memory and saving will be retried on the next change.",
                "Khoi's Kanban", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void OnFormClosingSave(object sender, FormClosingEventArgs e)
        {
            if (_store.Save(_data, out var error))
                return;

            if (e.CloseReason == CloseReason.WindowsShutDown)
                return;

            var choice = MessageBox.Show(this, "Your board could not be saved:\n" + error +
                "\n\nClose anyway and lose unsaved changes?", "Khoi's Kanban",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (choice != DialogResult.Yes)
                e.Cancel = true;
        }

        private void OnDeadlineTick()
        {
            // Rebuilding recreates every card (~12 window handles each), so only do it when a
            // task actually moved column; otherwise just refresh the time-based text in place.
            if (DeadlineService.ApplyRules(_data.Tasks, DateTime.Now))
            {
                RenderBoard();
                SaveBoard();
                return;
            }

            foreach (var col in _allColumns)
                col.RefreshCards(_data.Theme);

            // Overdue colouring is time-based; the calendar repaints only while it is on screen.
            if (_calendarView?.Visible == true)
                _calendarView.Invalidate();
            if (_dailyView != null)
            {
                _dailyView.RollOver();  // after midnight, brings yesterday's unfinished items over
                if (_dailyView.Visible)
                    _dailyView.Invalidate();
            }
        }

        private static readonly string[] ViewNames = { "Board", "Calendar", "Daily" };

        private CalendarView _calendarView;
        private DailyView    _dailyView;

        private void SetView(string view)
        {
            int index = Math.Max(0, Array.IndexOf(ViewNames, view));
            view = ViewNames[index];

            // The other views are created on first use, so a board-only session never pays for them.
            if (view == "Calendar" && _calendarView == null)
            {
                _calendarView = new CalendarView { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 16, 16) };
                _calendarView.TaskClicked      += (_, task) => EditTask(task);
                _calendarView.DayDoubleClicked += (_, day)  => AddTask(deadline: day.AddHours(23).AddMinutes(59));
                _calendarView.SetData(_data.Tasks, _data.Theme);
                Controls.Add(_calendarView);
                OutlineCorners(_calendarView);
                _calendarView.BringToFront();  // dock after the top bar so it fills the space below it
            }
            if (view == "Daily" && _dailyView == null)
            {
                _dailyView = new DailyView { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 16, 16) };
                _dailyView.TaskClicked += (_, task) => EditTask(task);
                _dailyView.PlanChanged += (_, _)    => SaveBoard();
                _dailyView.TaskCompletionChanged += SetCompleted;
                _dailyView.SetData(_data);
                Controls.Add(_dailyView);
                OutlineCorners(_dailyView);
                _dailyView.BringToFront();
            }

            _data.View         = view;
            _data.ShowCalendar = view == "Calendar";  // read by older versions of the app
            _boardLayout.Visible = view == "Board";
            if (_calendarView != null) _calendarView.Visible = view == "Calendar";
            if (_dailyView    != null) _dailyView.Visible    = view == "Daily";
            _viewTabs.SelectedIndex = index;
        }

        private void AddTask(BoardColumn? presetColumn = null, DateTime? deadline = null)
        {
            using var dialog = new TaskEditDialog("Add Task", initialColumn: presetColumn, theme: _data.Theme,
                                                  initialDeadline: deadline);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            var task = new TaskItem
            {
                Title       = dialog.TaskTitle,
                Description = dialog.TaskDescription,
                DueAt       = dialog.Deadline,
                Column      = dialog.SelectedColumn,
                IsCompleted = dialog.SelectedColumn == BoardColumn.Done
            };
            if (task.IsCompleted)
                task.CompletedAt = DateTime.Now;

            _data.Tasks.Add(task);

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);

            RenderBoard();
            SaveBoard();
        }

        private void EditTask(TaskItem task)
        {
            using var dialog = new TaskEditDialog("Edit Task", task, theme: _data.Theme);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            task.Title       = dialog.TaskTitle;
            task.Description = dialog.TaskDescription;
            task.DueAt       = dialog.Deadline;
            if (dialog.SelectedColumn == BoardColumn.Done && task.Column != BoardColumn.Done)
                task.ColumnBeforeDone = task.Column;
            task.Column      = dialog.SelectedColumn;

            if (task.Column == BoardColumn.Done && !task.IsCompleted)
            {
                task.IsCompleted = true;
                task.CompletedAt = DateTime.Now;
            }
            else if (task.Column != BoardColumn.Done)
            {
                task.IsCompleted = false;
                task.CompletedAt = null;
            }

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            RenderBoard();
            SaveBoard();
        }

        private void DeleteTask(TaskItem task)
        {
            var confirm = MessageBox.Show(this, $"Delete \"{task.Title}\"?", "Khoi's Kanban",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
                return;

            _data.Tasks.Remove(task);
            RememberDismissed(task);
            RenderBoard();
            SaveBoard();
        }

        private void SetCompleted(TaskItem task, bool completed) => SetCompleted(task, completed, null);

        private void SetCompleted(TaskItem task, bool completed, DateTime? completedAt)
        {
            task.IsCompleted = completed;
            if (completed)
            {
                if (task.Column != BoardColumn.Done)
                    task.ColumnBeforeDone = task.Column;
                task.CompletedAt = completedAt ?? DateTime.Now;
                task.Column      = BoardColumn.Done;
            }
            else
            {
                task.CompletedAt = null;
                task.Column = task.ColumnBeforeDone ?? BoardColumn.Chill;
                DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            }

            RenderBoard();
            SaveBoard();
        }

        private void MoveTask(TaskItem task, BoardColumn column)
        {
            if (column == BoardColumn.Done)
            {
                SetCompleted(task, true);
                return;
            }

            task.IsCompleted = false;
            task.CompletedAt = null;
            task.Column      = column;

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            RenderBoard();
            SaveBoard();
        }

        private void ClearDone()
        {
            int count = _data.Tasks.Count(t => t.Column == BoardColumn.Done);
            if (count == 0)
            {
                MessageBox.Show(this, "The Done column is already empty.", "Khoi's Kanban",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var confirm = MessageBox.Show(this,
                $"Remove all {count} task{(count == 1 ? "" : "s")} from the Done column? This cannot be undone.",
                "Khoi's Kanban", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
                return;

            foreach (var t in _data.Tasks.Where(t => t.Column == BoardColumn.Done))
                RememberDismissed(t);
            _data.Tasks.RemoveAll(t => t.Column == BoardColumn.Done);
            RenderBoard();
            SaveBoard();
        }

        // ---- calendar feed (LMS) -----------------------------------------------------------------

        private readonly ToolTip _syncToolTip = new();
        private bool _syncing;

        private void ShowMoreMenu()
        {
            var panel = ColorHelper.ParseHexOrDefault(_data.Theme.PanelHex, Color.FromArgb(41, 44, 60));
            var text  = ColorHelper.ParseHexOrDefault(_data.Theme.TextHex,  Color.Gainsboro);
            var menu  = new ContextMenuStrip
            {
                Renderer        = new CalendarView.ThemedMenuRenderer(panel, text),
                ShowImageMargin = false,
                Font            = Font
            };
            menu.Items.Add(new ToolStripMenuItem("Read deadlines from picture… (or Ctrl+V)", null, (_, _) => BeginInvoke(new Action(ChoosePicture))) { ForeColor = text });
            menu.Items.Add(new ToolStripMenuItem(_gmailSignIn != null ? "Cancel Gmail sign-in" : GmailClient.IsConnected ? "Read Gmail again (last 24 hours)" : "Connect Gmail…", null, (_, _) => BeginInvoke(new Action(() => ReadGmail()))) { ForeColor = text });
            menu.Items.Add(new ToolStripMenuItem("Import .ics file…", null, (_, _) => BeginInvoke(new Action(ImportCalendarFile))) { ForeColor = text });
            menu.Items.Add(new ToolStripMenuItem("Change calendar address…", null, (_, _) => BeginInvoke(new Action(() => EditFeedAddress()))) { ForeColor = text });
            menu.Items.Add(new ToolStripMenuItem("Gemini settings…", null, (_, _) => BeginInvoke(new Action(() => EditGeminiKey()))) { ForeColor = text });
            if (GmailClient.IsConnected)
                menu.Items.Add(new ToolStripMenuItem("Disconnect Gmail", null, (_, _) => BeginInvoke(new Action(DisconnectGmail))) { ForeColor = text });
            menu.Items.Add(new ToolStripMenuItem("Theme…", null, (_, _) => BeginInvoke(new Action(EditTheme))) { ForeColor = text });
            menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(_moreButton, new Point(0, _moreButton.Height + 2));
        }

        /// <summary>
        /// Adds the events of a calendar file (e.g. a study plan) as tasks. Importing the same file
        /// again, even after editing it, updates those tasks instead of adding them twice.
        /// </summary>
        private void ImportCalendarFile()
        {
            using var dialog = new OpenFileDialog
            {
                Title  = "Import calendar file",
                Filter = "Calendar files (*.ics)|*.ics|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                ImportCalendarFile(dialog.FileName);
        }

        private void ImportCalendarFile(string path)
        {
            CalendarFeed.Result result;
            try
            {
                var ics = System.IO.File.ReadAllText(path);
                if (!ics.TrimStart('﻿', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("This is not a calendar (.ics) file.");
                result = CalendarFeed.Merge(_data.Tasks, CalendarFeed.Parse(ics), DateTime.Now,
                                            _data.DismissedFeedIds, CalendarFeed.FileSource(path));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not import the file:\n" + ex.Message, "Khoi's Kanban",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            RenderBoard();
            SaveBoard();
            ShowSyncResult(result);
        }

        private bool EditFeedAddress()
        {
            using var dialog = new FeedDialog(_data.CalendarFeedUrl, _data.Theme);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return false;
            _data.CalendarFeedUrl = dialog.FeedUrl;
            SaveBoard();
            return _data.CalendarFeedUrl != null;
        }

        private async System.Threading.Tasks.Task SyncCalendarAsync()
        {
            if (_syncing) return;  // a click while syncing does nothing
            if (_data.CalendarFeedUrl == null)
            {
                if (GmailClient.IsConnected)
                {
                    _syncing = true;
                    SyncGmail("Up to date");
                    return;
                }
                if (!EditFeedAddress()) return;
            }

            _syncing = true;
            _syncButton.Text = "Syncing…";

            // Download and parse off the UI thread...
            List<CalendarFeed.Event> events = null;
            Exception error = null;
            try
            {
                var ics = await CalendarFeed.DownloadAsync(_data.CalendarFeedUrl).ConfigureAwait(false);
                events  = CalendarFeed.Parse(ics);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            // ...then change the board on the UI thread, whichever thread we resumed on.
            if (IsDisposed) return;
            if (InvokeRequired) Invoke(new Action(() => FinishSync(events, error)));
            else FinishSync(events, error);
        }

        private const string SyncLabel = "↻ Sync";

        private void FinishSync(List<CalendarFeed.Event> events, Exception error)
        {
            if (error != null)
            {
                MessageBox.Show(this, "Could not sync the calendar:\n" + error.Message +
                    "\n\nTo check the address, open More… > Change calendar address…", "Khoi's Kanban",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SyncGmail(null);  // the emails can still be read
                return;
            }

            var result = CalendarFeed.Merge(_data.Tasks, events, DateTime.Now, _data.DismissedFeedIds);
            _data.LastFeedSync = DateTime.Now;
            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            RenderBoard();
            SaveBoard();
            SyncGmail(result.Summary);
        }

        private void ShowSyncResult(CalendarFeed.Result result) => ShowOnButton(_syncButton, "✓ " + result.Summary);

        // An imported event you deleted stays deleted on the next sync.
        private void RememberDismissed(TaskItem task)
        {
            if (task.ExternalId == null || _data.DismissedFeedIds.Contains(task.ExternalId)) return;
            _data.DismissedFeedIds.Add(task.ExternalId);
            if (_data.DismissedFeedIds.Count > 500)
                _data.DismissedFeedIds.RemoveRange(0, _data.DismissedFeedIds.Count - 500);
        }

        private void EditTheme()
        {
            using var dialog = new ThemeDialog(_data.Theme);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            _data.Theme = dialog.ResultTheme;
            ApplyTheme();
            RenderBoard();
            SaveBoard();
        }

        private void ApplyTheme()
        {
            var theme      = _data.Theme;
            var background = ColorHelper.ParseHexOrDefault(theme.BackgroundHex, SystemColors.Control);
            var panel      = ColorHelper.ParseHexOrDefault(theme.PanelHex,      SystemColors.ControlLight);
            var text       = ColorHelper.ParseHexOrDefault(theme.TextHex,       Color.Black);
            var primary    = ColorHelper.ParseHexOrDefault(theme.ChillColumnHex, Color.SteelBlue);

            // The form shows only in its 1px padding, so its colour is the window border.
            BackColor              = ColorHelper.Blend(panel, primary, 0.75f);
            _boardLayout.BackColor = background;

            _topBar.BackColor        = background;
            _appTitleLabel.BackColor = background;
            _appTitleLabel.ForeColor = text;

            _clockLabel.BackColor = background;
            _clockLabel.ForeColor = ColorHelper.Soften(primary, 0.15f);

            var outline = ColorHelper.Soften(text, 0.6f);

            _viewTabs.BackColor   = background;
            _viewTabs.FieldColor  = panel;
            _viewTabs.ForeColor   = text;
            _viewTabs.BorderColor = outline;
            _viewTabs.AccentColor = primary;
            _viewTabs.Invalidate();

            var clearColor = ColorTranslator.FromHtml("#e78284");
            StyleButton(_syncButton,      panel,   outline,    text);
            StyleButton(_moreButton,      panel,   outline,    text);
            StyleButton(_clearDoneButton, panel,   clearColor, clearColor);
            // Filled like the selected tab, with the same text colour rule.
            StyleButton(_addTaskButton,   primary, primary,    ColorHelper.ContrastColor(primary));

            void StyleButton(RoundedButton button, Color fill, Color border, Color fore)
            {
                button.BackColor   = background;
                button.FieldColor  = fill;
                button.BorderColor = border;
                button.ForeColor   = fore;
                button.Invalidate();
            }

            _urgentColumn.SetAccentColor(ColorHelper.ParseHexOrDefault(theme.UrgentColumnHex,           Color.IndianRed));
            _prioritizedColumn.SetAccentColor(ColorHelper.ParseHexOrDefault(theme.PrioritizedColumnHex, Color.Orange));
            _chillColumn.SetAccentColor(ColorHelper.ParseHexOrDefault(theme.ChillColumnHex,             Color.SteelBlue));
            _doneColumn.SetAccentColor(ColorHelper.ParseHexOrDefault(theme.DoneColumnHex,               Color.SeaGreen));

            foreach (var col in _allColumns)
                col.SetBackgroundColors(panel, text);
        }

        // One card per task, kept across renders so an add/edit/move only touches what changed.
        private readonly Dictionary<TaskItem, TaskCardControl> _cards = new();

        /// <summary>
        /// Brings the columns in line with <see cref="_data"/>: creates cards only for new tasks,
        /// disposes cards of removed tasks, and moves/reorders/restyles the rest in place. Drawing
        /// is frozen meanwhile and the board is painted once at the end, so nothing flickers.
        /// </summary>
        private void RenderBoard()
        {
            bool freeze = _boardLayout.IsHandleCreated;
            if (freeze)
                SendMessage(_boardLayout.Handle, WM_SETREDRAW, 0, 0);

            try
            {
                var live = new HashSet<TaskItem>(_data.Tasks);
                var removed = _cards.Keys.Where(t => !live.Contains(t)).ToList();
                foreach (var task in removed)
                {
                    var card = _cards[task];
                    _cards.Remove(task);
                    card.Parent?.Controls.Remove(card);
                    DisposeLater(card);
                }

                var nonDone = _data.Tasks
                    .Where(t => t.Column != BoardColumn.Done)
                    .OrderBy(t => t.DueAt ?? DateTime.MaxValue)
                    .ThenBy(t => t.CreatedAt);

                var done = _data.Tasks
                    .Where(t => t.Column == BoardColumn.Done)
                    .OrderByDescending(t => t.CompletedAt ?? DateTime.MinValue)
                    .ThenByDescending(t => t.CreatedAt);

                var perColumn = _allColumns.ToDictionary(c => c.Column, _ => new List<TaskCardControl>());
                foreach (var task in nonDone.Concat(done))
                {
                    if (_cards.TryGetValue(task, out var card))
                        card.RefreshFromTask();
                    else
                        _cards[task] = card = CreateCard(task);

                    card.ApplyTheme(_data.Theme);
                    perColumn[task.Column].Add(card);
                }

                foreach (var col in _allColumns) col.BeginUpdate();
                foreach (var col in _allColumns) col.SetCards(perColumn[col.Column]);
                foreach (var col in _allColumns) col.EndUpdate();

                foreach (var col in _allColumns)
                    col.UpdateHeaderCount(perColumn[col.Column].Count);

                _calendarView?.SetData(_data.Tasks, _data.Theme);
                DailyView.MatchBoard(_data);
                _dailyView?.SetData(_data);
            }
            finally
            {
                if (freeze)
                {
                    SendMessage(_boardLayout.Handle, WM_SETREDRAW, 1, 0);
                    RedrawWindow(_boardLayout.Handle, IntPtr.Zero, IntPtr.Zero,
                        RDW_ERASE | RDW_FRAME | RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
                }
            }
        }

        private TaskCardControl CreateCard(TaskItem task)
        {
            var card = new TaskCardControl(task);
            card.EditRequested    += (_, _)         => EditTask(card.Task);
            card.DeleteRequested  += (_, _)         => DeleteTask(card.Task);
            card.CompletedChanged += (_, completed) => SetCompleted(card.Task, completed);
            card.DragStarted      += (_, _)         => OnCardDragStarted(card);
            card.DragMoved        += (_, _)         => OnCardDragMoved();
            card.DragEnded        += (_, dropped)   => OnCardDragEnded(card, dropped);
            return card;
        }

        // Posted so a card is never disposed while one of its own handlers is still running.
        private void DisposeLater(Control control)
        {
            if (IsHandleCreated)
                BeginInvoke(new Action(control.Dispose));
            else
                control.Dispose();
        }
    }
}
