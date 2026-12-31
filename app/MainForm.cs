// The window where notes are created, edited and deleted.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows.Forms;

namespace ShortcodeNotes
{
    public class MainForm : Form
    {
        private readonly NoteStore store;
        private readonly TextBox search = new TextBox { Dock = DockStyle.Top };
        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly TextBox code = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox name = new TextBox { Dock = DockStyle.Fill };
        private readonly WebBrowser editor = new WebBrowser { Dock = DockStyle.Fill, AllowWebBrowserDrop = false, IsWebBrowserContextMenuEnabled = false };
        private readonly ToolStripStatusLabel status = new ToolStripStatusLabel();
        private Note current;          // null = a new note
        private string snapshot = "";  // editor content as it was last loaded or saved
        private bool filling;
        public bool Ready;             // true once the editor has loaded
        public bool Quitting;

        public MainForm(NoteStore store)
        {
            this.store = store;
            Text = "Shortcode Notes";
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(900, 580);
            MinimumSize = new Size(700, 420);
            StartPosition = FormStartPosition.CenterScreen;

            var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 4, 6, 4) };
            Button(bar, "New", delegate { if (Show(null)) code.Focus(); });
            Button(bar, "Save (Ctrl+S)", delegate { SaveNote(); });
            Button(bar, "Delete", delegate { DeleteNote(); });
            bar.Items.Add(new ToolStripSeparator());
            Button(bar, "Bold", delegate { Command("Bold"); });
            Button(bar, "Bullets", delegate { Command("InsertUnorderedList"); });
            Button(bar, "Paste", delegate { PasteClean(); });
            bar.Items.Add(new ToolStripSeparator());
            Button(bar, "Import", delegate { Import(); });
            Button(bar, "Export", delegate { Export(); });

            var fields = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 4, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fields.Controls.Add(new Label { Text = "Shortcode", AutoSize = true, Anchor = AnchorStyles.Left });
            fields.Controls.Add(code);
            fields.Controls.Add(new Label { Text = "Name", AutoSize = true, Anchor = AnchorStyles.Left });
            fields.Controls.Add(name);

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            split.Panel1.Padding = new Padding(8, 8, 0, 8);
            split.Panel2.Padding = new Padding(4, 8, 8, 8);
            split.Panel1.Controls.Add(list);
            split.Panel1.Controls.Add(search);
            var frame = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
            frame.Controls.Add(editor);
            split.Panel2.Controls.Add(frame);
            split.Panel2.Controls.Add(fields);

            var statusBar = new StatusStrip();
            statusBar.Items.Add(status);
            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(statusBar);
            split.SplitterDistance = 240;

            list.Format += delegate(object o, ListControlConvertEventArgs e)
            {
                var n = (Note)e.ListItem;
                e.Value = n.code + "   " + n.name;
            };
            list.FormattingEnabled = true;
            list.SelectedIndexChanged += delegate
            {
                if (filling || list.SelectedItem == null || list.SelectedItem == current) return;
                if (!Show((Note)list.SelectedItem)) Fill();
            };
            search.TextChanged += delegate { Fill(); };

            editor.DocumentCompleted += delegate
            {
                if (Ready) return;
                Ready = true;
                // It also handles Ctrl+S itself (a browser "Save as"), so catch that inside the page.
                editor.Document.Body.AttachEventHandler("onkeydown", delegate
                {
                    dynamic key = ((dynamic)editor.Document.Window.DomWindow).@event;
                    if (!(bool)key.ctrlKey || (bool)key.altKey || (int)key.keyCode != 83) return;
                    key.returnValue = false;
                    BeginInvoke((MethodInvoker)delegate { SaveNote(); });
                });
                // The editor handles Ctrl+V itself, so replace its paste with the cleaned one.
                editor.Document.Body.AttachEventHandler("onpaste", delegate
                {
                    dynamic window = editor.Document.Window.DomWindow;
                    window.@event.returnValue = false;
                    PasteClean();
                });
                Show(store.Notes.FirstOrDefault(), true);
            };
            editor.DocumentText = "<html><body contenteditable=\"true\" style=\"font:14px 'Segoe UI';margin:12px\"></body></html>";
            Fill();
            status.Text = "Type a shortcode in any other program to insert its note.";
        }

        private static void Button(ToolStrip bar, string text, EventHandler click)
        {
            bar.Items.Add(new ToolStripButton(text, null, click));
        }

        private string Body { get { return Ready ? editor.Document.Body.InnerHtml ?? "" : ""; } }

        private bool Dirty
        {
            get
            {
                if (!Ready) return false;
                return code.Text != (current == null ? "" : current.code) ||
                       name.Text != (current == null ? "" : current.name) || Body != snapshot;
            }
        }

        private void Fill()
        {
            filling = true;
            string q = search.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Note n in store.Notes.OrderBy(x => x.code, StringComparer.OrdinalIgnoreCase))
                if (q.Length == 0 || n.code.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    list.Items.Add(n);
            list.SelectedItem = current;
            list.EndUpdate();
            filling = false;
        }

        private bool ConfirmDiscard()
        {
            return !Dirty || MessageBox.Show(this, "You have unsaved changes. Discard them?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes;
        }

        // Opens a note in the editor (null = blank note). Returns false if the user kept their changes.
        public bool Show(Note note, bool force = false)
        {
            if (!Ready || (!force && !ConfirmDiscard())) return false;
            current = note;
            code.Text = note == null ? "" : note.code;
            name.Text = note == null ? "" : note.name;
            editor.Document.Body.InnerHtml = note == null ? "" : note.html;
            snapshot = Body;
            Fill();
            return true;
        }

        public bool SaveNote()
        {
            if (!Ready) return false;
            string shortcode = code.Text.Trim();
            string problem = store.Problem(shortcode, current);
            if (problem != null) { status.Text = problem; return false; }

            var note = current ?? new Note();
            note.code = shortcode;
            note.name = name.Text.Trim();
            note.html = Cleaner.Clean(Body);
            if (current == null) store.Notes.Add(note);
            if (!Persist()) return false;
            current = note;
            code.Text = note.code;
            name.Text = note.name;
            snapshot = Body;
            Fill();
            status.Text = "Saved " + note.code;
            return true;
        }

        private bool Persist()
        {
            try { store.Save(); return true; }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                status.Text = "Could not save: " + e.Message;
                return false;
            }
        }

        private void DeleteNote()
        {
            if (current == null || MessageBox.Show(this, "Delete the note " + current.code + "?", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            store.Notes.Remove(current);
            Persist();
            Show(store.Notes.FirstOrDefault(), true);
            status.Text = "Note deleted";
        }

        private void Command(string command)
        {
            if (!Ready) return;
            editor.Document.Body.Focus();
            editor.Document.ExecCommand(command, false, null);
        }

        // Inserts the clipboard into the editor with only basic formatting.
        public void PasteClean()
        {
            if (!Ready) return;
            string html = null;
            byte[] bytes = Native.ClipboardHtml();
            if (bytes != null)
            {
                string raw = System.Text.Encoding.UTF8.GetString(bytes);
                int start = raw.IndexOf("<!--StartFragment", StringComparison.OrdinalIgnoreCase);
                int end = raw.IndexOf("<!--EndFragment", StringComparison.OrdinalIgnoreCase);
                if (start >= 0 && end > start) html = Cleaner.Clean(raw.Substring(start, end - start));
            }
            if (html == null && Clipboard.ContainsText())
                html = WebUtility.HtmlEncode(Clipboard.GetText()).Replace("\r\n", "\n").Replace("\n", "<br>");
            if (html == null) return;
            editor.Document.Body.Focus();
            dynamic document = editor.Document.DomDocument;
            document.selection.createRange().pasteHTML(html);
        }

        private void Import()
        {
            if (!ConfirmDiscard()) return;
            using (var dialog = new OpenFileDialog { Filter = "Notes backup (*.json)|*.json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                List<Note> incoming;
                try { incoming = NoteStore.Read(dialog.FileName); }
                catch (Exception) { status.Text = "That file is not a valid backup."; return; }
                if (MessageBox.Show(this, "Import " + incoming.Count + " notes? Notes with the same shortcode will be replaced.", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                int taken = store.Import(incoming);
                if (!Persist()) return;
                Show(store.Notes.FirstOrDefault(), true);
                status.Text = taken + " notes imported, " + (incoming.Count - taken) + " skipped";
            }
        }

        private void Export()
        {
            using (var dialog = new SaveFileDialog { Filter = "Notes backup (*.json)|*.json", FileName = "my-notes-backup.json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { store.Write(dialog.FileName); status.Text = "Backup saved"; }
                catch (Exception e) { status.Text = "Could not export: " + e.Message; }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S)) { SaveNote(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Closing the window only hides it, so shortcodes keep working. Exit is in the tray menu.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !Quitting)
            {
                e.Cancel = true;
                if (!ConfirmDiscard()) return;
                Show(current, true);
                Hide();
            }
            base.OnFormClosing(e);
        }

        public bool CanQuit() { return ConfirmDiscard(); }
    }
}
