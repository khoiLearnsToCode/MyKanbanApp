using System;
using System.Drawing;
using System.Windows.Forms;
using KanbanDashboard.Models;

namespace KanbanDashboard.UI
{
    /// <summary>Asks for the private calendar (.ics) address that the Sync button imports.</summary>
    public class FeedDialog : ThemedDialogBase
    {
        private readonly TextBox _urlBox;

        /// <summary>The address entered, or null when the field was cleared (stop syncing).</summary>
        public string FeedUrl => _urlBox.Text.Trim().Length == 0 ? null : _urlBox.Text.Trim();

        public FeedDialog(string currentUrl, AppTheme theme) : base(theme)
        {
            Text       = "Calendar address";
            ClientSize = new Size(480, 250);

            var header = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = _panel };
            var headerLabel = new Label
            {
                Text      = "Sync a calendar",
                ForeColor = _text,
                BackColor = _panel,
                Font      = new Font("Segoe UI", 11f, FontStyle.Bold),
                Dock      = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding   = new Padding(16, 0, 0, 0)
            };
            var closeBtn = new Label
            {
                Text      = "X",
                ForeColor = _text,
                BackColor = _panel,
                Font      = new Font("Segoe UI", 11f),
                Width     = 40,
                Dock      = DockStyle.Right,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor    = Cursors.Hand
            };
            closeBtn.Click      += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
            closeBtn.MouseEnter += (_, _) => closeBtn.ForeColor = Color.Tomato;
            closeBtn.MouseLeave += (_, _) => closeBtn.ForeColor = _text;
            header.Controls.Add(headerLabel);
            header.Controls.Add(closeBtn);
            MakeDraggable(header);
            MakeDraggable(headerLabel);

            var body = new Panel { Location = new Point(0, 48), Size = new Size(480, 202), BackColor = _bg };

            body.Controls.Add(new Label
            {
                Text      = "Paste the calendar address (.ics) from your LMS. Upcoming events become " +
                            "tasks; syncing again only adds new ones, so nothing is duplicated. " +
                            "Clear the field to stop syncing.",
                Location  = new Point(20, 14),
                Size      = new Size(440, 54),
                ForeColor = _text,
                BackColor = _bg
            });

            _urlBox = new TextBox
            {
                Location    = new Point(20, 76),
                Width       = 440,
                BackColor   = _inputBg,
                ForeColor   = _text,
                BorderStyle = BorderStyle.FixedSingle,
                Font        = new Font("Segoe UI", 9.5f),
                Text        = currentUrl ?? "",
                PlaceholderText = "https://.../calendar.ics"
            };
            body.Controls.Add(_urlBox);

            body.Controls.Add(new Label
            {
                Text      = "This address is private: it is kept only in this app's file on your PC.",
                Location  = new Point(20, 106),
                Size      = new Size(440, 20),
                ForeColor = Services.ColorHelper.Blend(_text, _bg, 0.4f),
                BackColor = _bg,
                Font      = new Font("Segoe UI", 8.5f)
            });

            var ok = CreateStyledButton("Save", new Point(270, 150), 90, accent: true);
            ok.DialogResult = DialogResult.OK;
            ok.Click += (_, _) =>
            {
                var url = _urlBox.Text.Trim();
                if (url.Length == 0) return;  // cleared: stop syncing
                if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
                    _urlBox.Text = url = "https://" + url[9..];
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                {
                    MessageBox.Show(this, "Please paste a web address starting with https://", "Khoi's Kanban",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                }
            };
            var cancel = CreateStyledButton("Cancel", new Point(370, 150), 90);
            cancel.DialogResult = DialogResult.Cancel;
            body.Controls.Add(ok);
            body.Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(body);
            Controls.Add(header);
            Shown += (_, _) => { _urlBox.Focus(); _urlBox.SelectAll(); };
        }
    }
}
