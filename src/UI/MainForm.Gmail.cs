using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KanbanDashboard.Services;

namespace KanbanDashboard.UI
{
    /// <summary>Turns the emails of the last 24 hours into tasks, each confirmed before it is added.</summary>
    public partial class MainForm
    {
        private const string GmailIdPrefix = "gmail:";

        private CancellationTokenSource _gmailSignIn;  // set while the browser sign-in is open

        private sealed class GmailResult
        {
            public List<DeadlineReader.Found> Found = new();
            public List<string> MailIds = new();  // everything that was read
            public int  Read, Skipped;
            public bool More;
        }

        /// <summary>
        /// Last part of a sync: looks at emails that were not read before. <paramref name="summary"/>
        /// is the calendar's outcome, shown when the emails bring nothing new; null after an error.
        /// </summary>
        private void SyncGmail(string summary)
        {
            if (GmailClient.IsConnected && !_reading && ReadGmail(summary ?? "", sync: true)) return;
            EndSync(summary);
        }

        private void EndSync(string summary)
        {
            _syncing = false;
            if (string.IsNullOrEmpty(summary)) _syncButton.Text = SyncLabel;
            else ShowOnButton(_syncButton, "✓ " + summary);
        }

        // From the menu everything in the last 24 hours is read again, except emails that already
        // gave a task. Returns false when nothing was started.
        private bool ReadGmail(string summary = null, bool sync = false)
        {
            if (_gmailSignIn != null)
            {
                _gmailSignIn.Cancel();
                return false;
            }
            if (_reading) return false;  // one at a time

            var key = GeminiKeyStore.Load();
            if (key == null && (key = EditGeminiKey()) == null) return false;
            if (!GmailClient.IsConnected && !PrepareGmailSignIn()) return false;

            var skip = _data.Tasks.Select(t => t.ExternalId).Concat(_data.DismissedFeedIds)
                .Where(id => id?.StartsWith(GmailIdPrefix) == true)
                .Select(id => id[GmailIdPrefix.Length..]).ToHashSet();
            if (sync) skip.UnionWith(_data.ReadMailIds);
            _ = ReadGmailAsync(key, _data.GeminiModel ?? DeadlineReader.DefaultModel, skip, summary, sync);
            return true;
        }

        private bool PrepareGmailSignIn()
        {
            var agreed = MessageBox.Show(this,
                "Your browser will open so you can let this app read your Gmail (read only).\n\n" +
                $"The sender, subject and text of emails from {GmailClient.SenderDomain} addresses are then sent to Gemini to look for deadlines. " +
                "Other emails are left out. On the free Gemini plan, Google may use that content to improve its products " +
                "and people may review it.\n\nContinue?",
                "Khoi's Kanban", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (agreed != DialogResult.OK) return false;
            if (GmailClient.HasClient) return true;

            using var dialog = new OpenFileDialog
            {
                Title  = "Choose the credentials file from Google Cloud",
                Filter = "Credentials file (*.json)|*.json"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            try
            {
                GmailClient.ImportClient(dialog.FileName);
                return true;
            }
            catch (Exception ex)
            {
                ShowPictureError(ex.Message);
                return false;
            }
        }

        private async System.Threading.Tasks.Task ReadGmailAsync(string key, string model, HashSet<string> skip, string summary, bool sync)
        {
            var button  = sync ? _syncButton : _moreButton;
            _reading    = true;
            button.Text = "Reading…";

            var result = new GmailResult();
            Exception error = null;
            try
            {
                if (!GmailClient.IsConnected)
                {
                    button.Text = "Sign in…";
                    using var signIn = _gmailSignIn = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                    try { await GmailClient.SignInAsync(signIn.Token).ConfigureAwait(false); }
                    finally { _gmailSignIn = null; }
                    ShowStatus("Reading…");
                }

                var now = DateTime.Now;
                var (mails, skipped, more) = await GmailClient.ReadSinceAsync(now.AddHours(-24), skip).ConfigureAwait(false);
                result.Read    = mails.Count;
                result.Skipped = skipped;
                result.More    = more;
                result.MailIds = mails.Select(m => m.Id).ToList();
                if (mails.Count > 0)
                {
                    ShowStatus($"{mails.Count} emails…");
                    result.Found = await DeadlineReader.ReadEmailsAsync(mails, key, model, now).ConfigureAwait(false);
                }

                foreach (var found in result.Found)
                {
                    var mail = mails[found.Email];
                    found.ExternalId = GmailIdPrefix + mail.Id;
                    found.Origin     = $"{mail.Subject} ({mail.From})";
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }

            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() => FinishGmail(result, error, summary, sync)));

            void ShowStatus(string text)
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => button.Text = text));
            }
        }

        private void FinishGmail(GmailResult result, Exception error, string summary, bool sync)
        {
            if (WaitUntilFree(() => FinishGmail(result, error, summary, sync))) return;

            _reading = false;
            if (sync && (error != null || result.Found.Count == 0)) EndSync(summary);
            else if (!sync) _moreButton.Text = MoreLabel;

            if (error is OperationCanceledException)
                return;  // sign-in cancelled from the menu, or left open too long
            if (error is GmailClient.SignInExpiredException)
            {
                var again = MessageBox.Show(this, "Your Gmail sign-in has expired. Sign in again now?\n\n" +
                    "While the Google Cloud project is in \"Testing\" mode, Google asks for this every 7 days.",
                    "Khoi's Kanban", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (again == DialogResult.Yes) ReadGmail();  // continues as a normal read, on the More… button
                return;
            }
            if (error != null)
            {
                ShowPictureError(error.Message);
                return;
            }

            int added = 0;
            if (!sync) ShowGmailSummary(result);
            if (result.Found.Count > 0)
            {
                added = ReviewFound(result.Found, out int done);
                // Emails whose tasks were not reached before X are offered again next time.
                var left = result.Found.Skip(done).Select(f => f.ExternalId[GmailIdPrefix.Length..]).ToHashSet();
                result.MailIds.RemoveAll(left.Contains);
            }

            if (result.MailIds.Count > 0)
            {
                _data.ReadMailIds = _data.ReadMailIds.Union(result.MailIds).TakeLast(500).ToList();
                SaveBoard();
            }

            if (sync && result.Found.Count > 0) EndSync(added > 0 ? $"{added} added" : summary);
            else if (added > 0) ShowOnButton(_moreButton, $"✓ {added} added");
        }

        private void ShowGmailSummary(GmailResult result)
        {
            var notes = "";
            if (result.Skipped > 0) notes += $"\n{result.Skipped} already handled earlier and not read again.";
            if (result.More)        notes += $"\nOnly the newest {GmailClient.MaxMails} were read.";
            MessageBox.Show(this, $"Emails from {GmailClient.SenderDomain} in the last 24 hours: {result.Read}\nDeadlines found: {result.Found.Count}{notes}",
                "Khoi's Kanban", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async void DisconnectGmail()
        {
            if (_reading) return;
            string problem = null;
            try { await GmailClient.DisconnectAsync().ConfigureAwait(false); }
            catch (Exception ex) { problem = ex.Message; }

            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() => MessageBox.Show(this, problem == null
                    ? "Gmail is disconnected."
                    : "The sign-in was removed from this PC, but Google could not be told:\n" + problem +
                      "\n\nYou can remove the access at myaccount.google.com/permissions.",
                "Khoi's Kanban", MessageBoxButtons.OK, MessageBoxIcon.Information)));
        }
    }
}
