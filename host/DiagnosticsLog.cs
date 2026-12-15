using System;
using System.IO;
using System.Text;

namespace Qiyao
{
    // A small local log for diagnostics. Logging must never interfere with the
    // main flow, so every filesystem failure is silently ignored.
    internal static class DiagnosticsLog
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        internal static void Write(string root, string message)
        {
            try
            {
                if (String.IsNullOrEmpty(root)) return;
                string directory = Path.Combine(root, "logs");
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, "qiyao.log");
                string text = message ?? "";
                if (text.Length > 1000) text = text.Substring(0, 1000);
                text = text.Replace("\r", " ").Replace("\n", " ");
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string backup = file + ".1";
                        File.Copy(file, backup, true);
                        File.WriteAllText(file, "", Utf8);
                    }
                }
                catch (Exception) { }
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text + Environment.NewLine, Utf8);
            }
            catch (Exception) { }
        }
    }
}
