using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KanbanDashboard.Services
{
    /// <summary>
    /// Records which window takes the foreground whenever one of our windows loses activation,
    /// to track down focus being lost while typing with the Vietnamese IME. Writes only on
    /// activation changes (a few lines per switch), to focus-log.txt next to board.json,
    /// kept under ~100 KB.
    /// </summary>
    public static class FocusLog
    {
        private const int WM_ACTIVATE    = 0x0006;
        private const int WM_ACTIVATEAPP = 0x001C;
        private const int MaxBytes       = 100_000;

        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KanbanDashboard", "focus-log.txt");

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);

        /// <summary>Starts watching the form's activation changes.</summary>
        public static void Attach(Form form)
        {
            if (form.IsHandleCreated) new Watcher(form);
            else form.HandleCreated += (_, _) => new Watcher(form);
        }

        private sealed class Watcher : NativeWindow
        {
            private readonly Form _form;

            public Watcher(Form form)
            {
                _form = form;
                AssignHandle(form.Handle);
                form.HandleDestroyed += (_, _) => ReleaseHandle();
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                try
                {
                    if (m.Msg == WM_ACTIVATE)
                    {
                        int state = (int)(m.WParam.ToInt64() & 0xFFFF);  // 0 inactive, 1 active, 2 click-active
                        string name = _form.GetType().Name;
                        if (state == 0)
                        {
                            Write($"{name} deactivated -> {Describe(m.LParam)} | focus was {FocusName()} | lang {Lang()}");
                            // Where things settle a moment later, and what sits under the mouse.
                            if (_form.IsHandleCreated)
                                _form.BeginInvoke(new Action(async () =>
                                {
                                    await System.Threading.Tasks.Task.Delay(400);
                                    Write($"   400ms later: foreground {Describe(GetForegroundWindow())} | under mouse {Describe(GetAncestor(WindowFromPoint(Cursor.Position), 2))}");
                                }));
                        }
                        else
                        {
                            Write($"{name} activated ({(state == 2 ? "click" : "keyboard/other")}) from {Describe(m.LParam)}");
                        }
                    }
                    else if (m.Msg == WM_ACTIVATEAPP && m.WParam == IntPtr.Zero && _form is UI.MainForm)
                    {
                        Write($"app lost activation to thread {m.LParam.ToInt64()}");
                    }
                }
                catch
                {
                    // Diagnostics must never disturb the app.
                }
            }

            private string FocusName()
            {
                var c = _form.ActiveControl;
                while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl;
                return c == null ? "(none)" : c.GetType().Name;
            }
        }

        private static string Lang()
        {
            try { return InputLanguage.CurrentInputLanguage.Culture.Name; } catch { return "?"; }
        }

        private static string Describe(IntPtr h)
        {
            if (h == IntPtr.Zero) return "(none)";
            var cls = new StringBuilder(256); GetClassName(h, cls, cls.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            string proc;
            try { using var p = Process.GetProcessById((int)pid); proc = p.ProcessName; } catch { proc = "pid " + pid; }
            // Titles only for our own windows: other apps' titles (browser tabs, documents) are not needed.
            string title = "";
            if (pid == Environment.ProcessId)
            {
                var sb = new StringBuilder(128); GetWindowText(h, sb, sb.Capacity);
                title = $" \"{sb}\"";
            }
            string flags = (IsWindowVisible(h) ? "" : " hidden") + (IsWindowEnabled(h) ? "" : " disabled");
            return $"{proc}{title} <{cls}>{flags}";
        }

        private static void Write(string line)
        {
            try
            {
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var text = File.ReadAllText(LogPath);
                    File.WriteAllText(LogPath, text.Substring(text.Length / 2));
                }
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}{Environment.NewLine}");
            }
            catch
            {
                // Diagnostics must never disturb the app.
            }
        }
    }
}
