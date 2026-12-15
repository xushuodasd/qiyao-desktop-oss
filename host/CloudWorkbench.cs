using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal sealed partial class CloudWorkbench : IDisposable
    {
        private const int PackageLimit = 12 * 1024 * 1024;
        private const int JsonLimit = 4 * 1024 * 1024;
        private const int PilotLimit = 16 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly HttpClient client;
        private readonly DesktopAccount desktopAccount;

        internal CloudWorkbench(DesktopAccount desktopAccount, HttpMessageHandler transport = null)
        {
            this.desktopAccount = desktopAccount;
            client = transport == null
                ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                : new HttpClient(transport, false);
            client.Timeout = Timeout.InfiniteTimeSpan;
            if (desktopAccount != null) desktopAccount.SessionChanged += ClearCatalog;
        }

        public void Dispose()
        {
            if (desktopAccount != null) desktopAccount.SessionChanged -= ClearCatalog;
            client.Dispose();
        }

        internal async Task<object> CallAsync(string method, IDictionary<string, object> args)
        {
            if (method == "cloud.session")
            {
                var session = desktopAccount == null ? null : desktopAccount.Current;
                return session == null ? null : new {
                    endpoint = session.Endpoint.GetLeftPart(UriPartial.Authority), user = session.Profile, offline = session.Offline,
                    scope = session.SessionId.ToString("D")
                };
            }
            if (method == "cloud.models" || method == "cloud.pilot" || method == "cloud.openPilot")
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    var session = await RequireModelSessionAsync(timeout.Token);
                    if (method == "cloud.models") return await ModelCatalogAsync(session, true, timeout.Token);
                    if (method == "cloud.pilot") return await PilotStatusAsync(session, timeout.Token);
                    return await OpenPilotAsync(session, args, timeout.Token);
                }
            }
            if (method == "cloud.openBilling")
            {
                var session = desktopAccount == null ? null : desktopAccount.Current;
                if (session == null) throw new ModelRequestException("session_expired");
                return desktopAccount.OpenAccountPortal(session, "billing");
            }
            var active = desktopAccount == null ? null : await desktopAccount.VerifyAsync(false);
            if (active == null || active.Offline) throw new InvalidOperationException("请联网验证账号后使用七曜云服务。");
            string orgPath = "/v1/orgs/" + active.OrgId;
            CloudRequestException rejected;
            try
            {
                object result;
                switch (method)
                {
                    case "cloud.tasks":
                        result = ReadJson(await RequestAsync(active.Endpoint, HttpMethod.Get,
                            orgPath + "/desktop/tasks?limit=15", active.Access, null, JsonLimit));
                        break;
                    case "cloud.submit":
                        Guid operation;
                        if (!Guid.TryParseExact(Field(args, "operationId"), "D", out operation)) throw new InvalidDataException("提交编号无效。");
                        result = ReadJson(await RequestAsync(active.Endpoint, HttpMethod.Post,
                            orgPath + "/qiyao/tasks", active.Access, new { input = Required(args, "input", 8000) },
                            JsonLimit, operation.ToString("D")));
                        break;
                    case "cloud.cancel":
                        Guid task;
                        if (!Guid.TryParseExact(Field(args, "id"), "D", out task)) throw new InvalidDataException("任务编号无效。");
                        result = ReadJson(await RequestAsync(active.Endpoint, HttpMethod.Post,
                            orgPath + "/desktop/tasks/" + task.ToString("D") + "/cancel", active.Access, null, JsonLimit));
                        break;
                    case "cloud.releases":
                        result = ReadJson(await RequestAsync(active.Endpoint, HttpMethod.Get,
                            orgPath + "/qiyao/releases", active.Access, null, JsonLimit));
                        break;
                    case "cloud.package":
                        result = await DownloadAsync(active, orgPath, args);
                        break;
                    default:
                        throw new InvalidOperationException("未知的七曜云服务操作。");
                }
                if (!desktopAccount.Matches(active))
                    throw new InvalidOperationException("七曜云服务会话已切换。");
                return result;
            }
            catch (CloudRequestException error)
            {
                if (error.Status != HttpStatusCode.Unauthorized) throw;
                rejected = error;
            }
            if (desktopAccount.Matches(active)) await desktopAccount.VerifyAsync(true);
            throw rejected;
        }

        private async Task<bool> OpenPilotAsync(DesktopAccount.AccountSnapshot session, IDictionary<string, object> args, CancellationToken token)
        {
            string intent = Field(args, "intent"), target = Field(args, "target");
            if ((intent.Length != 0 && target.Length != 0) ||
                (intent != "redeem" && intent != "request-credit" && target != "redeem" && target != "credits"))
                throw new InvalidDataException("内测操作无效。");

            var pilot = await PilotStatusAsync(session, token);
            string status = pilot == null ? "" : Field(pilot, "status");
            bool credit = intent == "request-credit" || target == "credits";
            if (credit)
            {
                if (status != "active" || !BooleanField(pilot, "managed") || !BooleanField(pilot, "canRequestCredit"))
                    throw new InvalidOperationException("当前无法申请加额，请刷新内测状态。");
                return desktopAccount.OpenAccountPortal(session, "credits");
            }

            bool canOpen = status == "invited" || (target == "redeem" && (status == "uninvited" || status == "expired"));
            if (!canOpen) throw new InvalidOperationException("未找到可兑换的邀请，请刷新内测状态。");
            return desktopAccount.OpenAccountPortal(session, target == "redeem" ? "redeem" : "pilot");
        }

        private async Task<Dictionary<string, object>> PilotStatusAsync(DesktopAccount.AccountSnapshot session, CancellationToken token)
        {
            Dictionary<string, object> status;
            try
            {
                status = await SendModelAsync(session, HttpMethod.Get, "/pilot", null, null, false,
                    (response, cancellation) => ReadModelJsonAsync(response, PilotLimit, cancellation), token);
            }
            catch (ModelRequestException error)
            {
                if (error.Status == (int)HttpStatusCode.NotFound) return null;
                throw;
            }

            var result = new Dictionary<string, object> {
                { "status", Field(status, "status") }, { "tier", Field(status, "tier") },
                { "expiresAt", Field(status, "expiresAt") }, { "managed", BooleanField(status, "managed") },
                { "enforced", BooleanField(status, "enforced") }, { "canRequestCredit", BooleanField(status, "canRequestCredit") },
                { "canViewCreditRequests", BooleanField(status, "canViewCreditRequests") }
            };
            CopyAmounts(status, result, "seatLimit", "requestLimitMicros", "remainingCreditMicros");
            object rawWallet;
            if (status.TryGetValue("wallet", out rawWallet) && rawWallet is IDictionary<string, object>)
            {
                var wallet = (IDictionary<string, object>)rawWallet;
                var balances = new Dictionary<string, object> { { "currency", Field(wallet, "currency") } };
                CopyAmounts(wallet, balances, "availableMicros", "reservedMicros", "balanceMicros");
                CopyPoints(wallet, balances, "availablePoints", "reservedPoints", "balancePoints");
                result["wallet"] = balances;
            }
            return result;
        }

        private async Task<string> DownloadAsync(DesktopAccount.AccountSnapshot active, string orgPath, IDictionary<string, object> args)
        {
            string id = Required(args, "id", 96), version = Required(args, "version", 64), expected = Required(args, "sha256", 64);
            if (!Regex.IsMatch(id, @"\A[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*\z") ||
                !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[a-z0-9][a-z0-9.-]*)?\z") ||
                !Regex.IsMatch(expected, @"\A[a-f0-9]{64}\z")) throw new InvalidDataException("版本信息无效。");
            byte[] data = await RequestAsync(active.Endpoint, HttpMethod.Get,
                orgPath + "/qiyao/releases/" + id + "/" + version, active.Access, null, PackageLimit);
            using (var sha = SHA256.Create())
            {
                string digest = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                if (!String.Equals(expected, digest, StringComparison.Ordinal)) throw new InvalidDataException("套件校验失败，请刷新版本列表。");
            }
            return Utf8.GetString(data);
        }

        private async Task<byte[]> RequestAsync(Uri endpoint, HttpMethod method, string path, string token, object body, int limit, string idempotencyKey = null)
        {
            using (var request = new HttpRequestMessage(method, new Uri(endpoint, path)))
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (idempotencyKey != null) request.Headers.Add("Idempotency-Key", idempotencyKey);
                if (body != null) request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Utf8, "application/json");
                try
                {
                    using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string code = "";
                            if (path.EndsWith("/qiyao/tasks", StringComparison.Ordinal))
                            {
                                if (response.StatusCode == HttpStatusCode.PaymentRequired)
                                    throw await ReadModelErrorAsync(response, timeout.Token);
                                if (response.StatusCode == HttpStatusCode.Forbidden)
                                    code = await ReadAdmissionCodeAsync(response, timeout.Token);
                            }
                            throw new CloudRequestException(response.StatusCode, code);
                        }
                        return await ReadBoundedAsync(response, limit, timeout.Token);
                    }
                }
                catch (HttpRequestException) { throw new InvalidOperationException("无法连接七曜云服务，请检查地址、网络和证书。"); }
                catch (OperationCanceledException) { throw new InvalidOperationException("七曜云服务响应超时。"); }
            }
        }

        private static async Task<string> ReadAdmissionCodeAsync(HttpResponseMessage response, CancellationToken cancellation)
        {
            var content = response.Content;
            if (content == null || content.Headers.ContentType == null ||
                !String.Equals(content.Headers.ContentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)) return "";
            try { return Field(ReadJson(await ReadBoundedAsync(response, 4096, cancellation)), "code"); }
            catch (InvalidDataException) { return ""; }
            catch (ArgumentException) { return ""; }
            catch (InvalidOperationException) { cancellation.ThrowIfCancellationRequested(); return ""; }
        }

        private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int limit, CancellationToken token)
        {
            if (response.Content == null) throw new InvalidDataException("服务器未返回内容。");
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("服务器响应超过大小限制。");
            using (token.Register(response.Dispose))
            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var output = new MemoryStream())
            {
                var buffer = new byte[8192];
                int count;
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                {
                    if (output.Length + count > limit) throw new InvalidDataException("服务器响应超过大小限制。");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private static Dictionary<string, object> ReadJson(byte[] data, int limit = JsonLimit)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 48 };
            var result = json.Deserialize<Dictionary<string, object>>(Utf8.GetString(data));
            if (result == null) throw new InvalidDataException("七曜云服务响应格式无效。");
            return result;
        }

        private static string Field(IDictionary<string, object> args, string key)
        {
            object value;
            return args.TryGetValue(key, out value) ? (value as string ?? "") : "";
        }

        private static bool BooleanField(IDictionary<string, object> fields, string key)
        {
            object value;
            return fields.TryGetValue(key, out value) && Object.Equals(value, true);
        }

        private static void CopyAmounts(IDictionary<string, object> source, IDictionary<string, object> target, params string[] keys)
        {
            foreach (var key in keys)
            {
                object value;
                if (source.TryGetValue(key, out value) && (value is int || value is long)) target[key] = value;
            }
        }

        private static void CopyPoints(IDictionary<string, object> source, IDictionary<string, object> target, params string[] keys)
        {
            foreach (var key in keys)
            {
                object value;
                if (!source.TryGetValue(key, out value) || !(value is int || value is long || value is decimal)) continue;
                decimal points = Convert.ToDecimal(value);
                if (points >= 0 && points <= 9007199254740991m) target[key] = value;
            }
        }

        private static string Required(IDictionary<string, object> args, string key, int limit)
        {
            string value = Field(args, key);
            if (String.IsNullOrWhiteSpace(value) || value.Length > limit)
                throw new InvalidDataException("请填写所需信息并检查长度。");
            return value;
        }

        private sealed class CloudRequestException : Exception
        {
            internal readonly HttpStatusCode Status;

            internal CloudRequestException(HttpStatusCode status, string code) : base(MessageFor(status, code))
            {
                Status = status;
            }

            private static string MessageFor(HttpStatusCode status, string code)
            {
                switch ((int)status)
                {
                    case 400: return "七曜云服务拒绝了请求，请检查输入。";
                    case 401: return "登录失败或会话已过期，请重新登录。";
                    case 402: return "云端余额或预算不足。";
                    case 403:
                        if (code == "PILOT_REQUIRED") return "请先兑换内测邀请码，再提交云端任务。";
                        if (code == "PILOT_EXPIRED") return "内测资格已到期，请联系运营。";
                        return "当前账号没有此操作的权限。";
                    case 404: return "任务或版本已不可用，请刷新列表。";
                    case 409: return "当前状态无法完成操作，请刷新列表。";
                    case 429: return "七曜云服务请求过多，请稍后再试。";
                    default: return "七曜云服务请求失败（HTTP " + (int)status + "）。";
                }
            }
        }
    }
}
