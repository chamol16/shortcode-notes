// ShortcodeNotes: a tray app that replaces a typed shortcode with its note, in any program.
// Privacy: typed characters are kept only in a short in-memory buffer. Nothing typed is
// written to disk or sent anywhere; this program has no logging and no network code.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ShortcodeNotes
{
    public static class Formats
    {
        public static string ToPlain(string html)
        {
            string s = Regex.Replace(html, @"\r?\n", " ");
            s = Regex.Replace(s, @"<li[^>]*>", "\n• ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<br[^>]*>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"</(p|div|ul|ol|tr|h1|h2|h3)>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"</t[dh]>", "\t", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]+>", "");
            s = WebUtility.HtmlDecode(s).Replace(' ', ' ');
            s = Regex.Replace(s, @"[ ]*\n[ ]*", "\n");
            s = Regex.Replace(s, @"\n{3,}", "\n\n");
            return s.Trim().Replace("\n", "\r\n");
        }

        // Windows "HTML Format" clipboard layout; the offsets are counted in UTF-8 bytes.
        public static byte[] ToClipboardHtml(string fragment)
        {
            const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            const string pre = "<html><body><!--StartFragment-->";
            const string post = "<!--EndFragment--></body></html>";
            int start = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0, 0, 0));
            int fragStart = start + Encoding.UTF8.GetByteCount(pre);
            int fragEnd = fragStart + Encoding.UTF8.GetByteCount(fragment);
            int end = fragEnd + Encoding.UTF8.GetByteCount(post);
            return Encoding.UTF8.GetBytes(string.Format(header, start, end, fragStart, fragEnd) + pre + fragment + post);
        }
    }

    // Sends keystrokes and puts the note on the clipboard, then restores the previous clipboard.
    public class Paster
    {
        public static readonly IntPtr Marker = new IntPtr(0x534E4F54); // tags our own keystrokes
        private readonly System.Windows.Forms.Timer restoreTimer = new System.Windows.Forms.Timer();
        private DataObject saved;

        public Paster()
        {
            restoreTimer.Interval = 800;
            restoreTimer.Tick += delegate
            {
                restoreTimer.Stop();
                try
                {
                    if (saved == null) Clipboard.Clear(); else Clipboard.SetDataObject(saved, true, 5, 50);
                }
                catch (ExternalException) { }
                saved = null;
            };
        }

        public void Expand(Note note, int charsToErase)
        {
            try
            {
                if (!restoreTimer.Enabled) saved = Backup();
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, Formats.ToPlain(note.html));
                data.SetData(DataFormats.Html, new MemoryStream(Formats.ToClipboardHtml(note.html)));
                Clipboard.SetDataObject(data, true, 5, 50);
            }
            catch (ExternalException) { return; } // another program is holding the clipboard

            var keys = new List<Native.INPUT>();
            foreach (Keys mod in new[] { Keys.LShiftKey, Keys.RShiftKey, Keys.LControlKey, Keys.RControlKey, Keys.LMenu, Keys.RMenu })
                if ((Native.GetAsyncKeyState((int)mod) & 0x8000) != 0) keys.Add(Native.Key(mod, true));
            for (int i = 0; i < charsToErase; i++) { keys.Add(Native.Key(Keys.Back, false)); keys.Add(Native.Key(Keys.Back, true)); }
            keys.Add(Native.Key(Keys.LControlKey, false));
            keys.Add(Native.Key(Keys.V, false));
            keys.Add(Native.Key(Keys.V, true));
            keys.Add(Native.Key(Keys.LControlKey, true));
            Native.SendInput((uint)keys.Count, keys.ToArray(), Marshal.SizeOf(typeof(Native.INPUT)));

            restoreTimer.Stop();
            restoreTimer.Start();
        }

        private static DataObject Backup()
        {
            IDataObject current = Clipboard.GetDataObject();
            if (current == null) return null;
            var copy = new DataObject();
            bool any = false;
            foreach (string format in new[] { DataFormats.UnicodeText, DataFormats.Rtf, DataFormats.Html, DataFormats.Bitmap, DataFormats.FileDrop })
            {
                if (!current.GetDataPresent(format, false)) continue;
                // .NET decodes clipboard HTML with the wrong encoding, so copy its bytes as they are.
                object value = format == DataFormats.Html ? (object)Native.ClipboardHtml() : current.GetData(format, false);
                if (value == null) continue;
                if (value is byte[]) value = new MemoryStream((byte[])value);
                copy.SetData(format, value);
                any = true;
            }
            return any ? copy : null;
        }
    }

    // Watches the keyboard and calls back when a shortcode has just been typed.
    public class Watcher : IDisposable
    {
        private const int MaxBuffer = 64;
        private readonly StringBuilder buffer = new StringBuilder();
        private readonly NoteStore store;
        private readonly Control ui;
        private readonly Paster paster;
        private readonly Native.HookProc keyProc, mouseProc;
        private readonly IntPtr keyHook, mouseHook;
        private IntPtr window;
        private readonly int ownProcess = System.Diagnostics.Process.GetCurrentProcess().Id;
        public bool AllowOwnWindow; // used by tests; normally nothing expands inside our own editor

        public Watcher(NoteStore store, Control ui, Paster paster)
        {
            this.store = store;
            this.ui = ui;
            this.paster = paster;
            keyProc = OnKey;
            mouseProc = OnMouse;
            IntPtr module = Native.GetModuleHandle(null);
            keyHook = Native.SetWindowsHookEx(13, keyProc, module, 0);
            mouseHook = Native.SetWindowsHookEx(14, mouseProc, module, 0);
            if (keyHook == IntPtr.Zero) throw new InvalidOperationException("Windows did not allow the keyboard hook.");
        }

        public void Dispose()
        {
            Native.UnhookWindowsHookEx(keyHook);
            Native.UnhookWindowsHookEx(mouseHook);
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            int message = wParam.ToInt32();
            if (code >= 0 && (message == 0x201 || message == 0x204 || message == 0x207)) buffer.Length = 0; // a click moves the cursor
            return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            int message = wParam.ToInt32();
            if (code >= 0 && (message == 0x100 || message == 0x104)) // key down
            {
                var info = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                if (info.dwExtraInfo != Paster.Marker && Handle(info)) return new IntPtr(1);
            }
            return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        // Returns true to swallow the key that completed a shortcode.
        private bool Handle(Native.KBDLLHOOKSTRUCT info)
        {
            Keys key = (Keys)info.vkCode;
            if (key == Keys.LShiftKey || key == Keys.RShiftKey || key == Keys.LControlKey || key == Keys.RControlKey ||
                key == Keys.LMenu || key == Keys.RMenu || key == Keys.CapsLock) return false;

            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground != window) { window = foreground; buffer.Length = 0; }
            uint pid;
            uint thread = Native.GetWindowThreadProcessId(foreground, out pid);
            if (!AllowOwnWindow && pid == (uint)ownProcess) { buffer.Length = 0; return false; }

            bool ctrl = Down(Keys.ControlKey), alt = Down(Keys.Menu);
            if (Down(Keys.LWin) || Down(Keys.RWin) || ctrl != alt) { buffer.Length = 0; return false; } // shortcut; Ctrl+Alt is AltGr
            if (key == Keys.Back) { if (buffer.Length > 0) buffer.Length--; return false; }

            var state = new byte[256];
            if (Down(Keys.ShiftKey)) state[(int)Keys.ShiftKey] = 0x80;
            if (ctrl) { state[(int)Keys.ControlKey] = 0x80; state[(int)Keys.Menu] = 0x80; state[(int)Keys.RMenu] = 0x80; }
            if (Control.IsKeyLocked(Keys.CapsLock)) state[(int)Keys.CapsLock] = 1;
            var chars = new StringBuilder(8);
            IntPtr layout = Native.GetKeyboardLayout(thread);
            // KEYEVENTF_UNICODE input arrives as VK_PACKET with the character in scanCode.
            int count = 0;
            if (key == Keys.Packet) { chars.Append((char)info.scanCode); count = 1; }
            // Flag 4 leaves the keyboard state untouched, so accent (dead) keys keep working.
            else count = Native.ToUnicodeEx(info.vkCode, info.scanCode, state, chars, chars.Capacity, 4, layout);

            if (count < 0) return false;                       // dead key: wait for the next one
            if (count == 0 || char.IsControl(chars[0])) { buffer.Length = 0; return false; } // arrows, Enter, Tab...

            buffer.Append(chars.ToString(0, count));
            if (buffer.Length > MaxBuffer) buffer.Remove(0, buffer.Length - MaxBuffer);

            Note note = store.Match(buffer.ToString());
            if (note == null) return false;
            buffer.Length = 0;
            // The last key is swallowed, so there is one character fewer to erase. Paste after the hook returns.
            int erase = note.code.Length - 1;
            ui.BeginInvoke((MethodInvoker)delegate { paster.Expand(note, erase); });
            return true;
        }

        private static bool Down(Keys key) { return (Native.GetAsyncKeyState((int)key) & 0x8000) != 0; }
    }

    internal static class Native
    {
        public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion u; }

        // The "HTML Format" clipboard entry as raw UTF-8 bytes, or null if there is none.
        public static byte[] ClipboardHtml()
        {
            uint format = RegisterClipboardFormat("HTML Format");
            if (!OpenClipboard(IntPtr.Zero)) return null;
            try
            {
                IntPtr handle = GetClipboardData(format);
                if (handle == IntPtr.Zero) return null;
                IntPtr start = GlobalLock(handle);
                if (start == IntPtr.Zero) return null;
                try
                {
                    var bytes = new byte[(int)GlobalSize(handle)];
                    Marshal.Copy(start, bytes, 0, bytes.Length);
                    int end = Array.IndexOf(bytes, (byte)0);
                    if (end >= 0) Array.Resize(ref bytes, end);
                    return bytes;
                }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterClipboardFormat(string name);
        [DllImport("user32.dll")] public static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] public static extern bool CloseClipboard();
        [DllImport("user32.dll")] public static extern IntPtr GetClipboardData(uint format);
        [DllImport("kernel32.dll")] public static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] public static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] public static extern UIntPtr GlobalSize(IntPtr handle);

        public static INPUT Key(Keys key, bool up)
        {
            var input = new INPUT { type = 1 };
            input.u.ki.wVk = (ushort)key;
            input.u.ki.dwFlags = up ? 2u : 0u;
            input.u.ki.dwExtraInfo = Paster.Marker;
            return input;
        }

        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buffer, int size, uint flags, IntPtr layout);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, INPUT[] inputs, int size);
    }
}
