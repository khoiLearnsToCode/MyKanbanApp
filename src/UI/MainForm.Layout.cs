using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using KanbanDashboard.Models;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    public partial class MainForm
    {
        private Panel      _topBar;
        private Label      _appTitleLabel;
        private Label      _clockLabel;
        private RoundedButton _addTaskButton;
        private RoundedButton _syncButton;
        private RoundedButton _moreButton;
        private ViewTabs   _viewTabs;
        private RoundedButton _clearDoneButton;
        private FlowLayoutPanel _rightControls;

        private TableLayoutPanel _boardLayout;

        private ColumnPanel _urgentColumn;
        private ColumnPanel _prioritizedColumn;
        private ColumnPanel _chillColumn;
        private ColumnPanel _doneColumn;

        private ColumnPanel[] _allColumns;

        private void BuildLayout()
        {
            Text            = "Khoi's Kanban Dashboard";
            StartPosition   = FormStartPosition.CenterScreen;
            MinimumSize     = new Size(900, 500);
            Size            = new Size(1240, 760);
            Font            = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.None;
            // A 1px frame drawn by the form itself: its BackColor shows through this padding.
            Padding         = new Padding(1);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            _topBar = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(20, 0, 20, 0) };

            // Header labels stay full-height (so the text is vertically centred) but take their
            // width from the text in FitTopBar: fixed widths made the text wrap when Windows
            // display scaling enlarges the font.
            _appTitleLabel = new Label
            {
                Dock      = DockStyle.Left,
                AutoSize  = false,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font      = new Font("Segoe UI", 14f, FontStyle.Bold),
                Text      = "Welcome back, Khoi!"
            };

            _clockLabel = new Label
            {
                Dock      = DockStyle.Left,
                AutoSize  = false,
                Padding   = new Padding(24, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                Font      = new Font("Consolas", 16f, FontStyle.Bold),
                Text      = DateTime.Now.ToString("HH:mm:ss")
            };

            var rightControls = _rightControls = new FlowLayoutPanel
            {
                Dock          = DockStyle.Right,
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize      = true,
                AutoSizeMode  = AutoSizeMode.GrowAndShrink,
                WrapContents  = false
            };

            _viewTabs = new ViewTabs("Board", "Calendar", "Daily") { Margin = new Padding(0, 15, 12, 0) };

            // Wide enough for "✓ Up to date", so showing a result does not shift the header.
            int syncWidth    = TextRenderer.MeasureText("✓ Up to date", Font).Width + 34;
            _syncButton      = new RoundedButton("↻ Sync", syncWidth) { Margin = new Padding(0, 15, 12, 0) };
            // Same idea: it shows "Reading…" while a picture is being read.
            int moreWidth    = TextRenderer.MeasureText("Reading…", Font).Width + 34;
            _moreButton      = new RoundedButton(MoreLabel, moreWidth) { Margin = new Padding(0, 15, 12, 0) };
            _clearDoneButton = new RoundedButton("Clear Done", 100) { Margin = new Padding(0, 15, 12, 0) };
            _addTaskButton   = new RoundedButton("+ Add Task", 130, new Font("Segoe UI", 9.5f, FontStyle.Bold))
            {
                Margin = new Padding(0, 15, 0, 0)
            };

            rightControls.Controls.Add(_viewTabs);
            rightControls.Controls.Add(_syncButton);
            rightControls.Controls.Add(_moreButton);
            rightControls.Controls.Add(_clearDoneButton);
            rightControls.Controls.Add(_addTaskButton);

            _topBar.Controls.Add(rightControls);
            _topBar.Controls.Add(_clockLabel);
            _topBar.Controls.Add(_appTitleLabel);
            _topBar.Layout += (_, _) => FitTopBar();  // also fires after display-scaling changes

            _boardLayout = new TableLayoutPanel
            {
                Dock        = DockStyle.Fill,
                ColumnCount = 4,
                RowCount    = 1,
                Padding     = new Padding(8, 4, 8, 8)
            };
            for (int i = 0; i < 4; i++)
                _boardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            _boardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _urgentColumn      = new ColumnPanel(BoardColumn.Urgent,      "Urgent");
            _prioritizedColumn = new ColumnPanel(BoardColumn.Prioritized, "Prioritized");
            _chillColumn       = new ColumnPanel(BoardColumn.Chill,       "Chill");
            _doneColumn        = new ColumnPanel(BoardColumn.Done,        "Done / Over");

            _boardLayout.Controls.Add(_urgentColumn,      0, 0);
            _boardLayout.Controls.Add(_prioritizedColumn, 1, 0);
            _boardLayout.Controls.Add(_chillColumn,       2, 0);
            _boardLayout.Controls.Add(_doneColumn,        3, 0);

            _allColumns = new[] { _urgentColumn, _prioritizedColumn, _chillColumn, _doneColumn };

            Controls.Add(_boardLayout);
            Controls.Add(_topBar);
            OutlineCorners(_topBar);
            OutlineCorners(_boardLayout);
        }

        private int _cornerRadius;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _cornerRadius = WindowCorners.Round(this);
        }

        // The form's own frame is straight; whatever covers a corner continues it round the curve.
        private void OutlineCorners(Control surface)
        {
            surface.Paint  += (_, e) => WindowCorners.DrawOutline(e.Graphics, this, surface, BackColor, _cornerRadius);
            surface.Resize += (_, _) => surface.Invalidate();
        }

        // On a narrow window (or large display scaling) drop the clock rather than overlap
        // the buttons.
        private void FitTopBar()
        {
            // Setting an unchanged width is a no-op, so this cannot re-trigger layout endlessly.
            int room = _topBar.Width - _topBar.Padding.Horizontal - _rightControls.Width;
            _appTitleLabel.Width = Math.Max(0, Math.Min(_appTitleLabel.PreferredWidth, room));
            _clockLabel.Width    = _clockLabel.PreferredWidth;

            int needed = _topBar.Padding.Horizontal + _appTitleLabel.PreferredWidth
                       + _clockLabel.PreferredWidth + _rightControls.Width;
            _clockLabel.Visible = needed <= _topBar.Width;
        }

        private ColumnPanel PanelFor(BoardColumn column) => column switch
        {
            BoardColumn.Urgent      => _urgentColumn,
            BoardColumn.Prioritized => _prioritizedColumn,
            BoardColumn.Chill       => _chillColumn,
            BoardColumn.Done        => _doneColumn,
            _ => throw new ArgumentOutOfRangeException(nameof(column))
        };
    }
}
