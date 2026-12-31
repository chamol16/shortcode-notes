// Entry point: the notes window plus an icon near the clock.
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ShortcodeNotes
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, "ShortcodeNotes.SingleInstance", out first))
            {
                if (!first) { MessageBox.Show("Shortcode Notes is already running (see the icon near the clock).", "Shortcode Notes"); return; }
                Application.EnableVisualStyles();
                Run();
            }
        }

        private static void Run()
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShortcodeNotes", "notes.json");
            var store = new NoteStore(data);

            using (var form = new MainForm(store))
            using (var tray = new NotifyIcon())
            {
                IntPtr force = form.Handle; // the watcher posts to the form even while it is hidden
                using (var watcher = new Watcher(store, form, new Paster()))
                {
                    Action open = delegate
                    {
                        form.Show();
                        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
                        form.Activate();
                    };
                    var menu = new ContextMenuStrip();
                    menu.Items.Add("Open notes", null, delegate { open(); });
                    menu.Items.Add("Exit", null, delegate
                    {
                        if (!form.CanQuit()) return;
                        form.Quitting = true;
                        Application.Exit();
                    });

                    tray.Icon = SystemIcons.Application;
                    tray.Text = "Shortcode Notes";
                    tray.ContextMenuStrip = menu;
                    tray.DoubleClick += delegate { open(); };
                    tray.Visible = true;

                    form.Show();
                    if (store.Warning != null) MessageBox.Show(form, store.Warning, "Shortcode Notes");
                    Application.Run();
                    tray.Visible = false;
                }
            }
        }
    }
}
