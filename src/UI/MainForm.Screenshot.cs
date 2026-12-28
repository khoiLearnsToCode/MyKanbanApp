using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KanbanDashboard.Models;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>Turns a pasted, dropped or chosen picture into tasks, each confirmed before it is added.</summary>
    public partial class MainForm
    {
        private static readonly string[] PictureExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

        private const string MoreLabel = "More…";
        private bool _reading;

        private void EnablePictureDrop()
        {
            AllowDrop  = true;
            DragEnter += (_, e) => e.Effect = PictureFile(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop  += (_, e) =>
            {
                // Posted so the program the file was dragged from is not kept waiting.
                var path = PictureFile(e.Data);
                if (path != null) BeginInvoke(new Action(() => AddFromPictureFile(path)));
            };
        }

        private static string PictureFile(IDataObject data) =>
            data?.GetDataPresent(DataFormats.FileDrop) == true && data.GetData(DataFormats.FileDrop) is string[] files
                ? files.FirstOrDefault(f => PictureExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                : null;

        /// <summary>Ctrl+V: false when the clipboard holds no picture, so text boxes paste as usual.</summary>
        private bool PastePicture()
        {
            try
            {
                if (Clipboard.ContainsText()) return false;

                var path = PictureFile(Clipboard.GetDataObject());
                if (path != null)
                {
                    AddFromPictureFile(path);
                    return true;
                }

                if (!Clipboard.ContainsImage()) return false;
                using var image = Clipboard.GetImage();
                if (image == null) return false;
                AddFromPicture(image);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return false;  // another program is holding the clipboard
            }
        }

        private void ChoosePicture()
        {
            using var dialog = new OpenFileDialog
            {
                Title  = "Read deadlines from a picture",
                Filter = "Pictures|" + string.Join(";", PictureExtensions.Select(x => "*" + x))
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                AddFromPictureFile(dialog.FileName);
        }

        private void AddFromPictureFile(string path)
        {
            try
            {
                using var image = Image.FromFile(path);
                AddFromPicture(image);
            }
            // GDI+ reports an unreadable picture as OutOfMemoryException.
            catch (Exception ex) when (ex is OutOfMemoryException or IOException or ArgumentException or UnauthorizedAccessException)
            {
                ShowPictureError("The file could not be opened as a picture.");
            }
        }

        private void AddFromPicture(Image image)
        {
            if (_reading) return;  // one at a time

            var key = GeminiKeyStore.Load();
            if (key == null && (key = EditGeminiKey()) == null) return;

            var (bytes, mimeType) = DeadlineReader.Encode(image);
            _ = ReadPictureAsync(bytes, mimeType, key);
        }

        private string EditGeminiKey()
        {
            var current = GeminiKeyStore.Load();
            using var dialog = new GeminiKeyDialog(current, _data.GeminiModel, _data.Theme);
            if (dialog.ShowDialog(this) != DialogResult.OK) return current;
            _data.GeminiModel = dialog.Model;
            SaveBoard();
            try
            {
                GeminiKeyStore.Save(dialog.ApiKey);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                ShowPictureError("The key could not be saved:\n" + ex.Message);
            }
            return dialog.ApiKey;
        }

        private async System.Threading.Tasks.Task ReadPictureAsync(byte[] bytes, string mimeType, string key)
        {
            _reading  = true;
            _moreButton.Text = "Reading…";

            List<DeadlineReader.Found> found = null;
            Exception error = null;
            try
            {
                found = await DeadlineReader.ReadAsync(bytes, mimeType, key, _data.GeminiModel ?? DeadlineReader.DefaultModel, DateTime.Now).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex;
            }

            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() => FinishPicture(found, error)));
        }

        private void FinishPicture(List<DeadlineReader.Found> found, Exception error)
        {
            if (WaitUntilFree(() => FinishPicture(found, error))) return;

            _reading  = false;
            _moreButton.Text = MoreLabel;

            if (error != null)
            {
                ShowPictureError(error.Message);
                return;
            }
            if (found.Count == 0)
            {
                MessageBox.Show(this, "No deadline was found in the picture.", "Khoi's Kanban",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int added = ReviewFound(found, out _);
            if (added > 0) ShowOnButton(_moreButton, $"✓ {added} added");
        }

        // Never pop up over another dialog you are typing in, or in the middle of a card drag:
        // true when that is the case, and the action runs again later.
        private bool WaitUntilFree(Action action)
        {
            if (CanFocus && _dragCard == null) return false;
            var wait = new System.Windows.Forms.Timer { Interval = 400 };
            wait.Tick += (_, _) => { wait.Dispose(); action(); };
            wait.Start();
            return true;
        }

        // Dates read by AI can be wrong, so each task is shown for checking before it is added.
        // Returns how many were added; checked is how many were answered before X stopped the review.
        private int ReviewFound(List<DeadlineReader.Found> found, out int @checked)
        {
            int added = 0, i;
            for (i = 0; i < found.Count; i++)
            {
                var draft = new TaskItem { Title = found[i].Title, Description = found[i].Description, DueAt = found[i].DueAt };
                bool exists = _data.Tasks.Any(t => t.DueAt == draft.DueAt &&
                    string.Equals(t.Title, draft.Title, StringComparison.CurrentCultureIgnoreCase));

                var heading = "Check task" + (found.Count > 1 ? $" {i + 1} of {found.Count}" : "")
                                           + (exists ? " (already on the board)" : "");
                using var dialog = new TaskEditDialog(heading, draft, theme: _data.Theme, reviewing: true,
                                                      dateSource: found[i].DateSource, origin: found[i].Origin);
                var choice = dialog.ShowDialog(this);
                if (choice == DialogResult.Abort) break;       // X: stop here
                if (choice != DialogResult.OK) continue;       // Skip

                draft.Title       = dialog.TaskTitle;
                draft.Description = dialog.TaskDescription;
                draft.DueAt       = dialog.Deadline;
                draft.Column      = dialog.SelectedColumn;
                draft.IsCompleted = draft.Column == BoardColumn.Done;
                if (draft.IsCompleted) draft.CompletedAt = DateTime.Now;
                if (found[i].ExternalId != null)
                {
                    draft.ExternalId     = found[i].ExternalId;
                    draft.ExternalSource = GmailClient.Source;
                }
                _data.Tasks.Add(draft);
                added++;
            }
            @checked = i;
            if (added == 0) return 0;

            DeadlineService.ApplyRules(_data.Tasks, DateTime.Now);
            RenderBoard();
            SaveBoard();
            return added;
        }

        // Shows an outcome on the button for a few seconds.
        private void ShowOnButton(RoundedButton button, string text)
        {
            button.Text = text;
            var reset = new System.Windows.Forms.Timer { Interval = 4000 };
            reset.Tick += (_, _) =>
            {
                reset.Dispose();
                // Leave it alone if it has started showing something else.
                if (button.Text == text) button.Text = button == _syncButton ? SyncLabel : MoreLabel;
            };
            reset.Start();
        }

        private void ShowPictureError(string message) =>
            MessageBox.Show(this, message, "Khoi's Kanban", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
