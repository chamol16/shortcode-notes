// Notes live in one JSON file; no database.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ShortcodeNotes
{
    public class Note
    {
        public string code { get; set; }
        public string name { get; set; }
        public string html { get; set; }
    }

    public class NoteStore
    {
        public List<Note> Notes = new List<Note>();
        public readonly string FilePath;
        public string Warning;

        public NoteStore(string filePath)
        {
            FilePath = filePath;
            if (!File.Exists(filePath)) { Notes.Add(Example()); return; }
            try { Notes = Read(filePath); }
            catch (Exception)
            {
                // Keep the unreadable file instead of overwriting it with an empty list.
                string kept = filePath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(filePath, kept);
                Warning = "The notes file could not be read. A copy was kept at:\n" + kept;
            }
        }

        public static List<Note> Read(string path)
        {
            var all = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }
                .Deserialize<List<Note>>(File.ReadAllText(path, Encoding.UTF8));
            if (all == null || all.Any(n => n == null || n.code == null || n.name == null || n.html == null))
                throw new InvalidDataException("Not a notes file.");
            foreach (Note n in all) n.html = Cleaner.Clean(n.html);
            return all;
        }

        public void Save() { Write(FilePath); }

        // Writes to a temporary file first, so a crash cannot leave a half-written file.
        public void Write(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(Notes), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }

        // Returns null when the shortcode is valid, otherwise the reason it is not.
        public string Problem(string code, Note current)
        {
            if (code.Length < 2 || code.Any(char.IsWhiteSpace) || char.IsLetterOrDigit(code[0]))
                return "A shortcode starts with a symbol and has no spaces, for example +payment.";
            foreach (Note n in Notes)
            {
                if (n == current) continue;
                if (code.StartsWith(n.code, StringComparison.OrdinalIgnoreCase) || n.code.StartsWith(code, StringComparison.OrdinalIgnoreCase))
                    return "Too similar to " + n.code + ": one is the same as, or the beginning of, the other.";
            }
            return null;
        }

        // Adds the notes from a backup, replacing those with the same shortcode. Returns how many were taken.
        public int Import(List<Note> incoming)
        {
            int taken = 0;
            foreach (Note n in incoming)
            {
                Note old = Notes.FirstOrDefault(x => string.Equals(x.code, n.code, StringComparison.OrdinalIgnoreCase));
                if (Problem(n.code, old) != null) continue;
                if (old == null) Notes.Add(n); else Notes[Notes.IndexOf(old)] = n;
                taken++;
            }
            return taken;
        }

        public Note Match(string typed)
        {
            Note best = null;
            foreach (Note n in Notes)
                if (typed.EndsWith(n.code, StringComparison.OrdinalIgnoreCase) && (best == null || n.code.Length > best.code.Length))
                    best = n;
            return best;
        }

        private static Note Example()
        {
            return new Note
            {
                code = "+payment",
                name = "Payment methods",
                html = "<p>Please find below our payment methods:</p><ul>" +
                    "<li>Mail your cheques to the following lockbox address:<br><b>CANADA BREAD COMPANY LTD<br>P.O. Box Number 12571<br>Station A<br>Toronto, Ontario M5W 0K5</b><br>Please include a separate remittance with full invoice number, date and amount paid.</li>" +
                    "<li>Online Payment: Access to online banking, search by Vendor Name Canada Bread Atlantic and enter the amount to be paid.</li>" +
                    "<li>EFT, please find attached our banking information letter.</li>" +
                    "<li>Preauthorized Payments: you will need to fill out a preauthorized form and send it back along with a void cheque to PAforms@grupobimbo.com</li></ul>"
            };
        }
    }

    // Keeps only basic formatting: no scripts, styles, images or remote content.
    public static class Cleaner
    {
        private static readonly HashSet<string> Allowed = new HashSet<string>
            { "p", "div", "br", "b", "strong", "i", "em", "u", "ul", "ol", "li", "a", "table", "tbody", "thead", "tr", "td", "th", "h1", "h2", "h3" };

        public static string Clean(string html)
        {
            string s = Regex.Replace(html ?? "", @"<!--.*?-->", "", RegexOptions.Singleline);
            s = Regex.Replace(s, @"<(script|style|head|title)\b.*?</\1\s*>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<(/?)([a-zA-Z][\w:-]*)((?:[^>""']|""[^""]*""|'[^']*')*)>|<[!?][^>]*>", Rewrite);
            return s.Trim();
        }

        private static string Rewrite(Match m)
        {
            string tag = m.Groups[2].Value.ToLowerInvariant();
            if (!Allowed.Contains(tag)) return "";
            bool closing = m.Groups[1].Value == "/";
            string href = "";
            if (tag == "a" && !closing)
            {
                Match link = Regex.Match(m.Groups[3].Value, @"\bhref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
                string url = WebUtility.HtmlDecode(link.Groups[1].Value + link.Groups[2].Value + link.Groups[3].Value);
                if (Regex.IsMatch(url, @"^(https?:|mailto:)", RegexOptions.IgnoreCase)) href = " href=\"" + WebUtility.HtmlEncode(url) + "\"";
            }
            return (closing ? "</" : "<") + tag + href + ">";
        }
    }
}
