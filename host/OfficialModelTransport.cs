using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Session = Qiyao.DesktopAccount.AccountSnapshot;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        private CloudWorkbench officialModels;
        private UsageLedger usageLedger;
        private UsageLedger officialUsage
        {
            get
            {
                if (usageLedger == null)
                    lock (configLock) { if (usageLedger == null) usageLedger = new UsageLedger(Path.GetDirectoryName(settingsPath)); }
                return usageLedger;
            }
        }
        private const int OfficialMediaLimit = 12 * 1024 * 1024;
        private const int OfficialResultLimit = 18 * 1024 * 1024;
        private const string InvocationRoute = "/model-invocations";
        private static readonly Regex OfficialIdentifier = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z",
            RegexOptions.CultureInvariant);

        internal void AttachOfficialModels(CloudWorkbench cloud) { officialModels = cloud; }

        static string InvocationIdentifier(string value)
        {
            if (!OfficialIdentifier.IsMatch(value)) throw new ModelRequestException("invalid_input");
            return value;
        }

        async Task<object> OfficialModelAsync(string method, Map args, CancellationToken token,
            Action<string> progress, Action<string> phase)
        {
            var cloud = officialModels;
            if (cloud == null) throw new ModelRequestException("session_expired");
            var session = await cloud.RequireModelSessionAsync(token).ConfigureAwait(false);
            if (method == "ai.officialStatus")
            {
                var expectedId = InvocationIdentifier(Str(args, "invocationId"));
                var status = await cloud.SendModelAsync(session, HttpMethod.Get, InvocationRoute + "/" + Uri.EscapeDataString(expectedId), null, null, false,
                    async (response, cancellation) => ReadInvocation(await CloudWorkbench.ReadModelJsonAsync(response, OfficialResultLimit, cancellation)
                        .ConfigureAwait(false), CloudWorkbench.RetryAfterSeconds(response), expectedId), token).ConfigureAwait(false);
                RecordUsage("invocation:" + expectedId, Str(status, "model"), status);
                return status;
            }
            string id = Required(Str(args, "officialModel"), "官方模型", 256), capability = Str(args, "capability");
            string key = args.ContainsKey("idempotencyKey") ? InvocationIdentifier(Str(args, "idempotencyKey")) : Guid.NewGuid().ToString("D");
            var catalog = await cloud.ModelCatalogAsync(session, false, token).ConfigureAwait(false);
            var model = List(catalog, "models").OfType<Map>().FirstOrDefault(entry => Str(entry, "id") == id);
            if (!Flag(model, "enabled")) throw new ModelRequestException("model_unavailable");
            if (method == "ai.chat")
            {
                var chat = await OfficialChatAsync(cloud, session, model, id, capability, key, args, token, progress, phase).ConfigureAwait(false);
                RecordUsage("chat:" + key, id, chat);
                return chat;
            }
            var media = await OfficialMediaAsync(cloud, session, model, id, capability, key, Sub(args, "input"), token).ConfigureAwait(false);
            RecordUsage("media:" + key, id, media);
            return media;
        }

        void RecordUsage(string key, string model, Map result)
        {
            try { officialUsage.Append(key, model, Sub(result, "settlement"), Sub(result, "usage")); }
            catch (Exception) { }
        }

        static void RequireCapability(Map model, string capability)
        {
            if (!List(model, "capabilities").Contains(capability)) throw new ModelRequestException("unsupported_capability");
        }

        async Task<Map> OfficialChatAsync(CloudWorkbench cloud, Session session, Map model, string id, string capability, string key,
            Map args, CancellationToken token, Action<string> progress, Action<string> phase)
        {
            if (args.ContainsKey("chatModel")) throw new ModelRequestException("invalid_input");
            bool pi = Flag(args, "piTurn"), guard = pi || Flag(args, "guardToolText"), stream = Flag(args, "stream");
            var tools = pi && List(args, "tools").Count > 0 ? PiDeclarations(args) : null;
            var input = Obj();
            AddWorkflowModelSettings(input, args);
            if (input.ContainsKey("top_p") || input.ContainsKey("response_format"))
                throw new ModelRequestException("unsupported_capability");
            int maximum = TokenLimit(model, "maxOutputTokens", 1), requested = Int(input, "max_tokens");
            if (maximum > 0) input["max_tokens"] = requested > 0 ? Math.Min(requested, maximum) : maximum;
            var attachments = new List<Map>();
            var budget = Obj("contextWindow", Int(model, "contextTokens"), "maxOutputTokens", maximum);
            var messages = ChatMessages(args, budget, input, tools, pi, guard, attachments);
            if (capability == "") capability = "chat";
            if (attachments.Count > 0 && capability == "chat") capability = "image_understanding";
            if (tools != null && capability == "chat") capability = "tools";
            if (capability != "chat" && capability != "tools" && capability != "reasoning" && capability != "web_search" &&
                capability != "image_understanding")
                throw new ModelRequestException("unsupported_capability");
            RequireCapability(model, capability);
            if (tools != null) RequireCapability(model, "tools");
            if ((capability == "image_understanding") != (attachments.Count > 0))
                throw new ModelRequestException("unsupported_capability");
            input["messages"] = messages;
            if (tools != null) input["tools"] = tools;
            if (attachments.Count > 0) input["attachments"] = attachments;
            var request = Obj("model", id, "capability", capability, "input", input, "stream", stream);
            return await cloud.SendModelAsync(session, HttpMethod.Post, InvocationRoute, request, key, stream,
                async (response, cancellation) => {
                    var type = response.Content == null ? null : response.Content.Headers.ContentType;
                    if (stream && type != null && type.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
                        return await StreamAnswer(response, id, text => {
                            cloud.CheckModelSession(session);
                            if (progress != null) progress(text);
                        }, cancellation, pi, state => {
                            cloud.CheckModelSession(session);
                            if (phase != null) phase(state);
                        }, guard, true).ConfigureAwait(false);
                    var reply = await CloudWorkbench.ReadModelJsonAsync(response, MaxBytes, cancellation).ConfigureAwait(false);
                    if (Str(reply, "status") == "running") throw new ModelRequestException("request_conflict", 409,
                        Str(reply, "id"), CloudWorkbench.RetryAfterSeconds(response));
                    return OfficialChatAnswer(Sub(reply, "result") ?? reply, id, pi, guard);
                }, token).ConfigureAwait(false);
        }

        string OfficialImageMessage(Map message, List<Map> attachments, bool latest)
        {
            var parts = List(message, "content");
            if (parts.Count == 0 || parts.Count > 5) throw new ModelRequestException("invalid_input");
            var text = new List<string>();
            foreach (var part in parts.OfType<Map>())
            {
                if (Str(part, "type") == "text")
                    text.Add(Required(Str(part, "text"), "消息内容", 300000));
                else if (Str(part, "type") != "image") throw new ModelRequestException("unsupported_capability");
                else if (latest)
                {
                    if (attachments.Count >= 4) throw new ModelRequestException("invalid_input");
                    string encoded = LoadChatImage(Str(part, "id")).Substring(ImagePrefix.Length);
                    attachments.Add(Obj("name", "image-" + (attachments.Count + 1) + ".jpg", "mimeType", "image/jpeg", "data", encoded));
                }
            }
            return text.Count == 0 ? (latest ? "请描述所附图片。" : "先前的图片消息。") : String.Join("\n", text);
        }

        static Map OfficialChatAnswer(Map reply, string model, bool pi, bool guard)
        {
            if (reply.ContainsKey("error")) throw CloudWorkbench.ModelError(reply);
            if (List(reply, "choices").Count == 0) throw new ModelRequestException("invalid_response");
            var result = ChatAnswer(reply, model, pi, guard);
            result["model"] = model;
            AddOfficialMetadata(result, Sub(reply, "usage"), OfficialSettlement(Sub(reply, "deos")), OfficialSources(reply));
            return result;
        }

        async Task<Map> OfficialMediaAsync(CloudWorkbench cloud, Session session, Map model, string id, string capability, string key,
            Map input, CancellationToken token)
        {
            RequireCapability(model, capability);
            string text = Str(input, "text");
            if (Utf8.GetByteCount(text) > 32 * 1024) throw new ModelRequestException("invalid_input");
            var body = Obj("text", text);
            if (capability == "file_parse" || capability == "transcription" || capability == "video_understanding")
                body["attachments"] = new [] { OfficialAttachment(Sub(input, "attachment"), capability) };
            else if (capability != "image_generation" && capability != "speech")
                throw new ModelRequestException("unsupported_capability");
            else if (String.IsNullOrWhiteSpace(text) || Sub(input, "attachment") != null)
                throw new ModelRequestException("invalid_input");
            if (capability == "video_understanding")
            {
                int maximum = TokenLimit(model, "maxOutputTokens", 1);
                if (maximum > 0) body["max_tokens"] = maximum;
                body["messages"] = new [] { Obj("role", "user", "content", String.IsNullOrWhiteSpace(text) ? "请描述所附视频。" : text) };
                body.Remove("text");
            }
            var request = Obj("model", id, "capability", capability, "input", body, "stream", false);
            return await cloud.SendModelAsync(session, HttpMethod.Post, InvocationRoute, request, key, false,
                async (response, cancellation) => {
                    var reply = await CloudWorkbench.ReadModelJsonAsync(response, OfficialResultLimit, cancellation).ConfigureAwait(false);
                    if (capability == "video_understanding" && List(reply, "choices").Count > 0)
                    {
                        var answer = OfficialChatAnswer(reply, id, false, true);
                        var settlement = Sub(answer, "settlement");
                        return Obj("invocationId", Str(settlement, "traceId"), "status", "completed", "result", Obj("text", Str(answer, "text")),
                            "usage", Sub(answer, "usage"), "settlement", settlement);
                    }
                    return ReadInvocation(reply, CloudWorkbench.RetryAfterSeconds(response));
                }, token).ConfigureAwait(false);
        }

        static Map OfficialAttachment(Map attachment, string capability)
        {
            string name = Str(attachment, "name"), media = Str(attachment, "mediaType"), encoded = Str(attachment, "data");
            if (String.IsNullOrWhiteSpace(name) || Utf8.GetByteCount(name) > 100 || name.Any(Char.IsControl) ||
                name.IndexOfAny(new [] { '/', '\\', ':', '"' }) >= 0)
                throw new ModelRequestException("invalid_input");
            bool allowed = capability == "transcription" ? media == "audio/wav" :
                capability == "video_understanding" ? media == "video/mp4" :
                media == "application/pdf" || media == "application/vnd.openxmlformats-officedocument.wordprocessingml.document" ||
                media == "application/vnd.openxmlformats-officedocument.presentationml.presentation" ||
                media == "image/png" || media == "image/jpeg" || media == "image/webp";
            if (!allowed) throw new ModelRequestException("invalid_input");
            ValidateOfficialMedia(media, encoded);
            return Obj("name", name, "mimeType", media, "data", encoded);
        }

        Map ReadInvocation(Map response, int retryAfterSeconds, string expectedId = null)
        {
            string id = Str(response, "id"), status = Str(response, "status");
            if (!OfficialIdentifier.IsMatch(id) || (expectedId != null && id != expectedId) ||
                (status != "running" && status != "completed" && status != "failed"))
                throw new ModelRequestException("invalid_response");
            var result = Obj("invocationId", id, "status", status);
            if (status == "failed")
            {
                var error = CloudWorkbench.ModelError(response);
                result["error"] = Obj("code", error.Code, "message", error.Message, "traceId", error.TraceId);
                return result;
            }
            if (status == "running")
            {
                if (retryAfterSeconds > 0) result["retryAfterSeconds"] = retryAfterSeconds;
                return result;
            }
            var returned = Sub(response, "result");
            if (returned == null) throw new ModelRequestException("result_unavailable", 404, id);
            result["model"] = Str(response, "model");
            if (List(returned, "choices").Count > 0)
            {
                var answer = OfficialChatAnswer(returned, Str(response, "model"), false, true);
                result["result"] = Obj("text", Str(answer, "text"));
                result["usage"] = Sub(answer, "usage");
                result["settlement"] = Sub(answer, "settlement");
            }
            else
            {
                result["result"] = PublicMediaResult(returned, Str(response, "capability"));
                result["usage"] = OfficialUsage(Sub(response, "usage"));
                result["settlement"] = OfficialSettlement(response);
            }
            return result;
        }

        Map PublicMediaResult(Map returned, string capability)
        {
            var result = Obj();
            string text = Str(returned, "text");
            if (text.Length > 0) result["text"] = text;
            var pages = List(returned, "pages");
            if (pages.Count > 0)
                result["pages"] = pages.OfType<Map>().Where(page => Int(page, "index") >= 0).Take(1000)
                    .Select(page => Obj("index", Int(page, "index"), "text", Str(page, "text"))).ToArray();
            string media = Str(returned, "mediaType"), data = Str(returned, "data");
            bool renderable = capability == "image_generation" ? media == "image/png" || media == "image/jpeg" || media == "image/webp" :
                capability == "speech" && media == "audio/wav";
            if (renderable && data.Length > 0)
            {
                byte[] bytes;
                try { bytes = ValidateOfficialMedia(media, data); }
                catch (ModelRequestException) { throw new ModelRequestException("invalid_response"); }
                result["mediaType"] = media;
                result["data"] = data;
                result["artifactId"] = StoreOfficialArtifact(media, bytes);
            }
            else if (renderable && capability == "image_generation")
            {
                string url = PublicHttpsUrl(Str(returned, "url"));
                if (url.Length > 0)
                {
                    result["mediaType"] = media;
                    result["url"] = url;
                }
            }
            if (result.Count == 0) throw new ModelRequestException("invalid_response");
            return result;
        }

        private string OfficialArtifactFolder { get { return Path.Combine(Path.GetDirectoryName(settingsPath), "official-model-results"); } }

        static string OfficialArtifactId(string extension, byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() + "." + extension;
        }

        string StoreOfficialArtifact(string media, byte[] bytes)
        {
            string extension = media == "image/jpeg" ? "jpg" : media.Substring(media.IndexOf('/') + 1);
            string id = OfficialArtifactId(extension, bytes);
            string root = OfficialArtifactFolder, path = Path.Combine(root, id);
            Directory.CreateDirectory(root);
            if (File.Exists(path)) return id;
            string temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                try { File.Move(temp, path); }
                catch (IOException) { if (!File.Exists(path)) throw; }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return id;
        }

        object LoadOfficialArtifact(string id)
        {
            if (!Regex.IsMatch(id, @"\A[a-f0-9]{64}\.(png|jpg|webp|wav)\z")) throw new ModelRequestException("invalid_input");
            string extension = id.Substring(65);
            string media = extension == "jpg" ? "image/jpeg" : extension == "wav" ? "audio/wav" : "image/" + extension;
            var path = Path.Combine(OfficialArtifactFolder, id);
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (file.Length < 8 || file.Length > OfficialMediaLimit) throw new ModelRequestException("result_unavailable");
                    var bytes = new byte[(int)file.Length];
                    for (int offset = 0; offset < bytes.Length; )
                    {
                        int count = file.Read(bytes, offset, bytes.Length - offset);
                        if (count == 0) throw new ModelRequestException("result_unavailable");
                        offset += count;
                    }
                    if (!MatchesMedia(bytes, media) || OfficialArtifactId(extension, bytes) != id)
                        throw new ModelRequestException("result_unavailable");
                    return Obj("mediaType", media, "data", Convert.ToBase64String(bytes));
                }
            }
            catch (IOException) { throw new ModelRequestException("result_unavailable"); }
        }

        internal static byte[] ValidateOfficialMedia(string media, string encoded)
        {
            if (encoded.Length > 4 * ((OfficialMediaLimit + 2) / 3)) throw new ModelRequestException("invalid_input");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException) { throw new ModelRequestException("invalid_input"); }
            if (bytes.Length < 8 || bytes.Length > OfficialMediaLimit || !MatchesMedia(bytes, media))
                throw new ModelRequestException("invalid_input");
            return bytes;
        }

        private static bool MatchesMedia(byte[] data, string media)
        {
            switch (media)
            {
                case "image/png": return data.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
                case "image/jpeg": return data[0] == 255 && data[1] == 216 && data[2] == 255 &&
                    data[data.Length - 2] == 255 && data[data.Length - 1] == 217;
                case "image/webp": return AsciiAt(data, 0, "RIFF") && AsciiAt(data, 8, "WEBP");
                case "audio/wav": return data.Length >= 44 && AsciiAt(data, 0, "RIFF") && AsciiAt(data, 8, "WAVE");
                case "video/mp4": return AsciiAt(data, 4, "ftyp");
                case "application/pdf": return AsciiAt(data, 0, "%PDF-");
                case "application/vnd.openxmlformats-officedocument.wordprocessingml.document":
                case "application/vnd.openxmlformats-officedocument.presentationml.presentation":
                    return data[0] == 80 && data[1] == 75 && data[2] == 3 && data[3] == 4;
                default: return false;
            }
        }

        private static bool AsciiAt(byte[] data, int offset, string value)
        {
            if (data.Length < offset + value.Length) return false;
            for (int i = 0; i < value.Length; i++) if (data[offset + i] != value[i]) return false;
            return true;
        }

        static string PublicHttpsUrl(string value)
        {
            Uri uri;
            return value.Length <= 4096 && Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.UserInfo.Length == 0 && !uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns ? uri.AbsoluteUri : "";
        }

        static IList OfficialSources(Map reply)
        {
            var sources = new List<Map>();
            foreach (var entry in List(reply, "sources").OfType<Map>().Take(30))
            {
                string url = PublicHttpsUrl(Str(entry, "url")), title = Str(entry, "title");
                if (url.Length > 0) sources.Add(Obj("url", url, "title", title.Length > 300 ? title.Substring(0, 300) : title));
            }
            return sources;
        }

        static Map OfficialUsage(Map raw)
        {
            var usage = Obj();
            if (raw != null)
                foreach (var entry in raw.Take(32))
                {
                    decimal number;
                    if (Regex.IsMatch(entry.Key, @"\A[A-Za-z0-9_]{1,64}\z") && !(entry.Value is string) &&
                        Decimal.TryParse(Convert.ToString(entry.Value, CultureInfo.InvariantCulture), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out number) && number >= 0 && number <= 9007199254740991L)
                        usage[entry.Key] = number;
                }
            return usage;
        }

        static Map OfficialSettlement(Map raw)
        {
            if (raw == null) return null;
            var result = Obj();
            string trace = Str(raw, "trace_id");
            if (trace == "") trace = Str(raw, "id");
            if (OfficialIdentifier.IsMatch(trace)) result["traceId"] = trace;
            var amount = Get(raw, "points_micros") ?? Get(raw, "pointsMicros");
            long micros;
            if (Int64.TryParse(Convert.ToString(amount, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out micros) && micros <= 9007199254740991L)
                result["pointsMicros"] = micros;
            else if (amount == null && Get(raw, "cost_micros") != null && Str(raw, "currency") == "CNY" &&
                Int64.TryParse(Convert.ToString(Get(raw, "cost_micros"), CultureInfo.InvariantCulture), NumberStyles.None,
                    CultureInfo.InvariantCulture, out micros) && micros <= 90071992547409L)
                result["pointsMicros"] = micros * 100;
            var measured = OfficialUsage(Sub(raw, "usage_units"));
            if (measured.Count > 0) result["usageUnits"] = measured;
            return result.Count == 0 ? null : result;
        }

        static void AddOfficialMetadata(Map reply, Map usage, Map settlement, IList sources)
        {
            reply["usage"] = OfficialUsage(usage);
            if (settlement != null) reply["settlement"] = settlement;
            if (sources != null && sources.Count > 0) reply["sources"] = sources;
        }
    }
}
