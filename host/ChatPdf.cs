using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        const int ChatPdfLimit = 20 * 1024 * 1024;
        static readonly Regex ChatPdfId = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        string ChatPdfFolder { get { return Path.Combine(dataDir, "chat-pdfs"); } }
        PendingPdf pendingChatPdf;

        sealed class PendingPdf
        {
            internal readonly string Id;
            internal readonly byte[] Bytes;
            internal PendingPdf(string id, byte[] bytes) { Id = id; Bytes = bytes; }
        }

        async Task<object> PickChatPdfAsync()
        {
            string path;
            using (var picker = new OpenFileDialog { Title = "选择 PDF", Filter = "PDF 文件 (*.pdf)|*.pdf", CheckFileExists = true, RestoreDirectory = true })
            {
                if (picker.ShowDialog(form) != DialogResult.OK) return null;
                path = picker.FileName;
            }
            if (Within(path, dataDir)) throw new InvalidOperationException("请选择应用数据目录以外的 PDF。");
            if (!String.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 PDF 文件。");
            var selected = await Task.Run(() => {
                byte[] data;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > ChatPdfLimit) throw new InvalidDataException("单份 PDF 最多 20 MiB。");
                    data = new byte[checked((int)stream.Length)];
                    for (int offset = 0; offset < data.Length; )
                    {
                        int count = stream.Read(data, offset, data.Length - offset);
                        if (count == 0) throw new EndOfStreamException("PDF 读取不完整，请重新选择。");
                        offset += count;
                    }
                }
                string header = System.Text.Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 1024));
                if (header.IndexOf("%PDF-", StringComparison.Ordinal) < 0)
                    throw new InvalidDataException("该文件没有有效的 PDF 文件头。");
                string id;
                using (var sha = SHA256.Create()) id = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                return new PendingPdf(id, data);
            });
            pendingChatPdf = selected;
            return new { id = selected.Id, name = Path.GetFileName(path), base64 = Convert.ToBase64String(selected.Bytes) };
        }

        async Task KeepChatPdfAsync(string id)
        {
            var selected = pendingChatPdf;
            if (selected == null || selected.Id != id) throw new InvalidOperationException("PDF 选择已失效，请重新选择。");
            await Task.Run(() => {
                Directory.CreateDirectory(ChatPdfFolder);
                string target = Path.Combine(ChatPdfFolder, id + ".pdf");
                if (!File.Exists(target))
                {
                    string temporary = Path.Combine(ChatPdfFolder, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        File.WriteAllBytes(temporary, selected.Bytes);
                        try { File.Move(temporary, target); }
                        catch (IOException) { if (!File.Exists(target)) throw; }
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
            });
            if (ReferenceEquals(pendingChatPdf, selected)) pendingChatPdf = null;
        }

        void DiscardChatPdf(string id)
        {
            if (pendingChatPdf != null && pendingChatPdf.Id == id) pendingChatPdf = null;
        }

        async Task<object> PreviewChatPdfAsync(Dictionary<string, object> args)
        {
            string id = Field(args, "id"), name = Path.GetFileName(Bounded(Field(args, "name"), 255));
            if (!ChatPdfId.IsMatch(id)) throw new InvalidDataException("PDF 引用无效。");
            if (!String.Equals(Path.GetExtension(name), ".pdf", StringComparison.OrdinalIgnoreCase)) name = "附件.pdf";
            var file = await Task.Run(() => {
                string path = Path.Combine(ChatPdfFolder, id + ".pdf");
                if (!File.Exists(path)) throw new FileNotFoundException("本机 PDF 副本已移除，请重新添加。");
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return PreviewFile.Read(name, stream);
            });
            return preview.Register(file);
        }
    }
}
