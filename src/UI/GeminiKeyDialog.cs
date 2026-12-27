using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KanbanDashboard.Models;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>Gemini settings for reading deadlines from pictures: the API key and the model.</summary>
    public class GeminiKeyDialog : ThemedDialogBase
    {
        private readonly TextBox        _keyBox;
        private readonly ThemedDropDown _modelBox;
        private readonly string[]       _models;

        /// <summary>The key entered, or null when the field was cleared (remove the saved key).</summary>
        public string ApiKey => _keyBox.Text.Trim().Length == 0 ? null : _keyBox.Text.Trim();

        public string Model => _models[_modelBox.SelectedIndex];

        public GeminiKeyDialog(string currentKey, string currentModel, AppTheme theme) : base(theme)
        {
            Text       = "Gemini settings";
            ClientSize = new Size(480, 384);

            var header = new Label
            {
                Text      = "Read deadlines from pictures",
                ForeColor = _text,
                BackColor = _panel,
                Font      = new Font("Segoe UI", 11f, FontStyle.Bold),
                Dock      = DockStyle.Top,
                Height    = 48,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding   = new Padding(16, 0, 0, 0)
            };
            MakeDraggable(header);

            Controls.Add(new Label
            {
                Text      = "Paste your Gemini API key (create one at aistudio.google.com/apikey). " +
                            "It is stored encrypted for your Windows account only. Clear the field to remove it.",
                Location  = new Point(20, 62),
                Size      = new Size(440, 68),
                ForeColor = _text
            });

            _keyBox = new TextBox
            {
                Location    = new Point(20, 136),
                Width       = 440,
                BackColor   = _inputBg,
                ForeColor   = _text,
                BorderStyle = BorderStyle.FixedSingle,
                Text        = currentKey ?? "",
                UseSystemPasswordChar = true
            };
            Controls.Add(_keyBox);

            Controls.Add(new Label
            {
                Text      = "Model (\"lite\" models are lighter; each has its own free limit)",
                Location  = new Point(20, 170),
                AutoSize  = true,
                ForeColor = _text
            });

            // A model typed into board.json by hand stays available.
            currentModel ??= ScreenshotReader.DefaultModel;
            _models = ScreenshotReader.Models.Contains(currentModel)
                ? ScreenshotReader.Models
                : ScreenshotReader.Models.Append(currentModel).ToArray();
            _modelBox = new ThemedDropDown(_models, _models.Select(_ => _accent).ToArray())
            {
                Location      = new Point(20, 196),
                Width         = 440,
                BackColor     = _bg,
                FieldColor    = _inputBg,
                ForeColor     = _text,
                SelectedIndex = Array.IndexOf(_models, currentModel)
            };
            Controls.Add(_modelBox);

            Controls.Add(new Label
            {
                Text      = "Each picture you add is sent to Google. On the free plan Google may use it to " +
                            "improve its products, so avoid pictures with private information.",
                Location  = new Point(20, 242),
                Size      = new Size(440, 68),
                ForeColor = ColorHelper.Blend(_text, _bg, 0.25f)
            });

            var ok = CreateStyledButton("Save", new Point(270, 330), 90, accent: true);
            ok.DialogResult = DialogResult.OK;
            var cancel = CreateStyledButton("Cancel", new Point(370, 330), 90);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            Controls.Add(header);
            AcceptButton = ok;
            CancelButton = cancel;

            Shown += (_, _) => { _keyBox.Focus(); _keyBox.SelectAll(); };
        }
    }
}
