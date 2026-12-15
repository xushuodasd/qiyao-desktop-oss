using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal sealed class DesktopAccount : IDisposable
    {
        private const string OfficialEndpoint = "http://127.0.0.1:5173/";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex Credential = new Regex(@"\A[A-Za-z0-9_-]{43}\z");
        private const string CallbackScript = "history.replaceState(null,'',location.pathname);";
        private const string CallbackStyles = ":root{color-scheme:light dark}\n" +
            "body{margin:0;min-height:100vh;display:grid;place-items:center;background:#f5f7fb;color:#142033;font:16px/1.65 system-ui,'Microsoft YaHei UI',sans-serif}\n" +
            "main{width:min(25rem,calc(100% - 3rem));box-sizing:border-box;border:1px solid #dce3ed;border-radius:1rem;background:#fff;padding:clamp(1.5rem,5vw,2.25rem)}\n" +
            ".brand{color:#466082;font-size:.875rem;font-weight:600}\n" +
            "h1{margin:.5rem 0;font-size:1.625rem;line-height:1.25}\n" +
            "p{margin:.5rem 0 0;color:#43536a}\n" +
            "@media(prefers-color-scheme:dark){\n" +
            "  body{background:#080d17;color:#edf3fc} main{border-color:#2a374b;background:#101925}\n" +
            "  .brand{color:#aabedb} p{color:#bac8dc}\n" +
            "}";
        private static readonly string CallbackPolicy = "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; " +
            "style-src " + InlineHash(CallbackStyles) + "; script-src " + InlineHash(CallbackScript);
        private readonly HttpClient client;
        private readonly SemaphoreSlim operation = new SemaphoreSlim(1, 1);
        private readonly string root, sessionFile, addressFile;
        private readonly Action<Uri> openBrowser;
        private int pendingWorkspaceActivation;
        private volatile AccountSnapshot current;
        internal event Action SessionChanged;
        internal AccountSnapshot Current
        {
            get { return current; }
            private set
            {
                var previous = current;
                current = value;
                var changed = SessionChanged;
                if (changed != null && (previous == null ? value != null : value == null || previous.SessionId != value.SessionId))
                    changed();
            }
        }
        internal string DataDirectory { get { return root; } }

        internal DesktopAccount(string directory, Action<Uri> openBrowser = null, HttpMessageHandler transport = null)
        {
            InitializeTls();
            root = directory;
            this.openBrowser = openBrowser ?? OpenBrowser;
            client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) {
                Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024
            };
            sessionFile = Path.Combine(root, "desktop-account.dpapi");
            addressFile = Path.Combine(root, "account-server.txt");
        }

        internal static void InitializeTls()
        {
            // Account requests can run before the workspace initializes NetworkServices.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        internal string Address
        {
            get
            {
                var active = Current;
                if (active != null) return active.Endpoint.AbsoluteUri;
                string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "account-server.txt");
                return ReadConfiguredEndpoint(addressFile) ?? ReadConfiguredEndpoint(bundled) ?? OfficialEndpoint;
            }
        }

        private static string ReadConfiguredEndpoint(string path)
        {
            if (!File.Exists(path)) return null;
            try { return ParseEndpoint(File.ReadAllText(path, Utf8)).AbsoluteUri; }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            return null;
        }

        internal async Task<AccountSnapshot> RestoreAsync()
        {
            if (Current == null && File.Exists(sessionFile))
            {
                try
                {
                    var encrypted = new FileInfo(sessionFile);
                    if (encrypted.Length > 64 * 1024) throw new InvalidDataException("登录会话无效。");
                    var plaintext = ProtectedData.Unprotect(File.ReadAllBytes(sessionFile), null, DataProtectionScope.CurrentUser);
                    Current = AccountSnapshot.Read(Json(Utf8.GetString(plaintext)), null, false);
                }
                catch (CryptographicException) { Clear(); }
                catch (ArgumentException) { Clear(); }
                catch (InvalidDataException) { Clear(); }
                catch (InvalidOperationException) { Clear(); }
            }
            return Current == null ? null : await VerifyAsync(true).ConfigureAwait(false);
        }

        internal async Task SignInAsync(string address, CancellationToken cancellation)
        {
            var endpoint = ParseEndpoint(address);
            string verifier = RandomValue(), state = RandomValue(), challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            const string path = "/qiyao/callback";
            string redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + path;
            try
            {
                var authorize = new Uri(endpoint, "/v1/auth/desktop/authorize?client_id=qiyao-desktop&response_type=code" +
                    "&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect));
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(3));
                    openBrowser(authorize);
                    await CompleteCallbackAsync(listener, path, state, async code => {
                        var response = await SendAsync(endpoint, HttpMethod.Post, "/v1/auth/desktop/token", null, new {
                            client_id = "qiyao-desktop", grant_type = "authorization_code",
                            code, code_verifier = verifier, redirect_uri = redirect
                        }, timeout.Token).ConfigureAwait(false);
                        var registered = AccountSnapshot.Read(response, endpoint, true);
                        timeout.Token.ThrowIfCancellationRequested();
                        await operation.WaitAsync(timeout.Token).ConfigureAwait(false);
                        try
                        {
                            Save(registered);
                            Current = registered;
                            Interlocked.Exchange(ref pendingWorkspaceActivation, 1);
                        }
                        finally { operation.Release(); }
                    }, timeout.Token).ConfigureAwait(false);
                }
            }
            finally { listener.Stop(); }
        }

        internal bool TakeWorkspaceActivationRequest()
        {
            return Interlocked.Exchange(ref pendingWorkspaceActivation, 0) == 1;
        }

        private static void OpenBrowser(Uri address)
        {
            using (Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })) { }
        }

        internal bool OpenAccountPortal(AccountSnapshot session, string target)
        {
            var active = Current;
            if (active == null || session == null || active.SessionId != session.SessionId ||
                active.AccountKey != session.AccountKey || (target != "billing" && active.Offline))
                throw new InvalidOperationException("七曜空间已切换，请重试。");
            string path;
            switch (target)
            {
                case "billing": path = "/console/credits"; break;
                case "pilot": path = "/console/pilot"; break;
                case "redeem": path = "/console/pilot#redeem-pilot"; break;
                case "credits": path = "/console/pilot#request-credit"; break;
                default: throw new InvalidOperationException("未知的网页入口。");
            }
            openBrowser(new Uri(active.Endpoint, path));
            return true;
        }

        internal bool Matches(AccountSnapshot session)
        {
            var active = Current;
            return active != null && session != null && active.SessionId == session.SessionId && active.AccountKey == session.AccountKey;
        }

        internal async Task<AccountSnapshot> VerifyAsync(bool verifyProfile, AccountSnapshot challenged = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            await operation.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                var previous = Current;
                if (previous == null || (challenged != null && !Matches(challenged))) return null;
                try
                {
                    if (String.IsNullOrEmpty(previous.Access) || previous.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1) ||
                        (challenged != null && previous.Access == challenged.Access))
                    {
                        var response = await SendAsync(previous.Endpoint, HttpMethod.Post, "/v1/auth/desktop/token", null, new {
                            client_id = "qiyao-desktop", grant_type = "refresh_token", refresh_token = previous.Refresh
                        // Complete credential rotation once it has started so a cancelled model call cannot lose the new refresh token.
                        }, CancellationToken.None).ConfigureAwait(false);
                        var refreshed = AccountSnapshot.Read(response, previous.Endpoint, true);
                        if (refreshed.AccountKey != previous.AccountKey || refreshed.DeviceId != previous.DeviceId)
                        {
                            Clear();
                            throw new InvalidDataException("服务器返回了不同账号，请重新登录。");
                        }
                        refreshed.SessionId = previous.SessionId;
                        Save(refreshed);
                        Current = refreshed;
                    }
                    else if (verifyProfile || previous.Offline)
                    {
                        var profile = await SendAsync(previous.Endpoint, HttpMethod.Get, "/v1/me", previous.Access, null,
                            cancellation).ConfigureAwait(false);
                        if (GuidField(profile, "id") != previous.UserId || GuidField(profile, "orgId") != previous.OrgId)
                        {
                            Clear();
                            throw new InvalidDataException("服务器返回了不同账号，请重新登录。");
                        }
                        object orgName;
                        if (previous.Profile.TryGetValue("orgName", out orgName)) profile["orgName"] = orgName;
                        previous.Profile = profile;
                        previous.VerifiedAt = DateTimeOffset.UtcNow;
                        previous.Offline = false;
                        Save(previous);
                    }
                    return Current;
                }
                catch (AccountHttpException error)
                {
                    if (error.Status == HttpStatusCode.Unauthorized || error.Status == HttpStatusCode.Forbidden)
                    {
                        Clear();
                        return null;
                    }
                    if ((int)error.Status >= 500) return Offline(previous);
                    throw;
                }
                catch (HttpRequestException) { return Offline(previous); }
                catch (TaskCanceledException) { cancellation.ThrowIfCancellationRequested(); return Offline(previous); }
            }
            finally { operation.Release(); }
        }

        private static AccountSnapshot Offline(AccountSnapshot session)
        {
            session.Offline = true;
            return DateTimeOffset.UtcNow < session.OfflineUntil && DateTimeOffset.UtcNow >= session.VerifiedAt
                ? session : null;
        }

        internal async Task<bool> SignOutAsync()
        {
            await operation.WaitAsync().ConfigureAwait(false);
            try
            {
                var session = Current;
                Clear();
                if (session == null) return true;
                try
                {
                    await SendAsync(session.Endpoint, HttpMethod.Post, "/v1/auth/desktop/revoke", null,
                        new { refresh_token = session.Refresh }, CancellationToken.None).ConfigureAwait(false);
                    return true;
                }
                catch (AccountHttpException) { return false; }
                catch (HttpRequestException) { return false; }
                catch (TaskCanceledException) { return false; }
            }
            finally { operation.Release(); }
        }

        internal async Task<object> DevicesAsync()
        {
            var session = await VerifyAsync(false).ConfigureAwait(false);
            if (session == null || session.Offline) throw new InvalidOperationException("联网后可管理设备。");
            return await SendAsync(session.Endpoint, HttpMethod.Get, "/v1/auth/desktop/devices", session.Access, null,
                CancellationToken.None).ConfigureAwait(false);
        }

        internal async Task RevokeDeviceAsync(Guid id)
        {
            var session = await VerifyAsync(false).ConfigureAwait(false);
            if (session == null || session.Offline) throw new InvalidOperationException("联网后可管理设备。");
            await SendAsync(session.Endpoint, HttpMethod.Delete, "/v1/auth/desktop/devices/" + id.ToString("D"),
                session.Access, null, CancellationToken.None).ConfigureAwait(false);
        }

        internal string WorkspaceDirectory()
        {
            var session = Current;
            if (session == null) throw new InvalidOperationException("请先登录七曜。");
            string identity;
            using (var sha = SHA256.Create()) identity = Base64Url(sha.ComputeHash(Utf8.GetBytes(session.AccountKey)));
            return Path.Combine(root, "accounts", identity);
        }

        private void Save(AccountSnapshot session)
        {
            var content = new JavaScriptSerializer().Serialize(new {
                endpoint = session.Endpoint.AbsoluteUri, refreshToken = session.Refresh, deviceId = session.DeviceId,
                offlineUntil = session.OfflineUntil.ToString("o"), verifiedAt = session.VerifiedAt.ToString("o"), user = session.Profile
            });
            var bytes = ProtectedData.Protect(Utf8.GetBytes(content), null, DataProtectionScope.CurrentUser);
            string temporary = Path.Combine(root, "account-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(sessionFile)) File.Replace(temporary, sessionFile, null);
                else File.Move(temporary, sessionFile);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            try { File.WriteAllText(addressFile, session.Endpoint.AbsoluteUri, Utf8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Clear()
        {
            Current = null;
            if (File.Exists(sessionFile)) File.Delete(sessionFile);
        }

        private async Task<Dictionary<string, object>> SendAsync(Uri endpoint, HttpMethod method, string path,
            string access, object body, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(method, new Uri(endpoint, path)))
            {
                if (body != null) request.Content = new StringContent(new JavaScriptSerializer().Serialize(body), Utf8, "application/json");
                if (access != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using (var response = await client.SendAsync(request, cancellation).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) throw new AccountHttpException(response.StatusCode);
                    return response.StatusCode == HttpStatusCode.NoContent ? null
                        : Json(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }

        internal static Uri ParseEndpoint(string raw)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(raw) || raw.Length > 512 || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
                uri.Host.Length == 0 || uri.AbsolutePath != "/" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
                throw new InvalidDataException("请输入七曜服务的 HTTPS 地址。本机联调可用回环 HTTP。");
            return uri;
        }

        private enum CallbackResult { Invalid, Failed, SignedIn }

        private static async Task CompleteCallbackAsync(TcpListener listener, string path, string state,
            Func<string, Task> completeSignIn, CancellationToken cancellation)
        {
            using (cancellation.Register(listener.Stop))
            {
                while (true)
                {
                    TcpClient socket;
                    try { socket = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                    catch (SocketException) { cancellation.ThrowIfCancellationRequested(); throw; }
                    catch (ObjectDisposedException) { cancellation.ThrowIfCancellationRequested(); throw; }
                    using (socket)
                    {
                        socket.ReceiveTimeout = 2000;
                        socket.SendTimeout = 2000;
                        using (var stream = socket.GetStream())
                        {
                            string code;
                            using (cancellation.Register(socket.Close))
                                code = await Task.Run(() => ReadCallback(stream, path, state), cancellation).ConfigureAwait(false);
                            if (code == null)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                WriteCallbackResult(stream, CallbackResult.Invalid);
                                continue;
                            }

                            var result = CallbackResult.Failed;
                            try
                            {
                                cancellation.ThrowIfCancellationRequested();
                                await completeSignIn(code).ConfigureAwait(false);
                                result = CallbackResult.SignedIn;
                            }
                            finally { WriteCallbackResult(stream, result); }
                            return;
                        }
                    }
                }
            }
        }

        private static string ReadCallback(Stream stream, string path, string state)
        {
            try
            {
                string request = ReadLine(stream);
                var parts = request.Split(' ');
                for (int i = 0; i < 32 && ReadLine(stream).Length > 0; i++) { }
                if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith(path + "?", StringComparison.Ordinal))
                    return null;

                var query = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in parts[1].Substring(path.Length + 1).Split('&'))
                {
                    var item = pair.Split(new[] {'='}, 2);
                    if (item.Length != 2 || query.ContainsKey(item[0])) return null;
                    query.Add(item[0], item[1]);
                }
                string received, code;
                return query.TryGetValue("state", out received) && received == state &&
                    query.TryGetValue("code", out code) && Credential.IsMatch(code) ? code : null;
            }
            catch (IOException) { return null; }
            catch (ObjectDisposedException) { return null; }
        }

        private static void WriteCallbackResult(Stream stream, CallbackResult result)
        {
            string status, title, detail;
            switch (result)
            {
                case CallbackResult.SignedIn:
                    status = "200 OK";
                    title = "登录成功";
                    detail = "可以关闭此标签页。如果七曜仍在后台，请从 Windows 任务栏切回。";
                    break;
                case CallbackResult.Failed:
                    status = "500 Internal Server Error";
                    title = "登录未完成";
                    detail = "请返回七曜查看原因，并重新登录。";
                    break;
                default:
                    status = "400 Bad Request";
                    title = "授权链接无效";
                    detail = "请返回七曜，从登录窗口重新开始。";
                    break;
            }
            var body = Utf8.GetBytes("<!doctype html><html lang=\"zh-CN\"><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>" + title + " · 七曜</title>" +
                "<style>" + CallbackStyles + "</style><script>" + CallbackScript + "</script><main>" +
                "<div class=\"brand\">七曜</div><h1>" + title + "</h1><p>" + detail + "</p></main></html>");
            var header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: text/html; charset=utf-8" +
                "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff" +
                "\r\nContent-Security-Policy: " + CallbackPolicy +
                "\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
            try
            {
                stream.Write(header, 0, header.Length);
                stream.Write(body, 0, body.Length);
            }
            catch (IOException) { } // Closing the browser tab cannot undo a completed sign-in.
            catch (ObjectDisposedException) { }
        }

        private static string InlineHash(string value)
        {
            using (var sha = SHA256.Create())
                return "'sha256-" + Convert.ToBase64String(sha.ComputeHash(Utf8.GetBytes(value))) + "'";
        }

        private static string ReadLine(Stream stream)
        {
            var line = new StringBuilder();
            for (int i = 0; i < 8192; i++)
            {
                int c = stream.ReadByte();
                if (c == -1 || c == '\n') return line.ToString();
                if (c != '\r') line.Append((char)c);
            }
            throw new IOException("回调数据太长。");
        }

        private static string RandomValue()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static Dictionary<string, object> Json(string text)
        {
            var value = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 32 }
                .Deserialize<Dictionary<string, object>>(text);
            if (value == null) throw new InvalidDataException("账号服务响应无效。");
            return value;
        }

        internal static string Field(IDictionary<string, object> value, string key)
        {
            object item;
            return value.TryGetValue(key, out item) ? item as string ?? "" : "";
        }

        private static string GuidField(IDictionary<string, object> value, string key)
        {
            Guid id;
            if (!Guid.TryParseExact(Field(value, key), "D", out id)) throw new InvalidDataException("账号标识无效。");
            return id.ToString("D");
        }

        public void Dispose() { client.Dispose(); }

        internal sealed class AccountHttpException : Exception
        {
            internal readonly HttpStatusCode Status;
            internal AccountHttpException(HttpStatusCode status) : base("账号服务请求失败（HTTP " + (int)status + "）。") { Status = status; }
        }

        internal sealed class AccountSnapshot
        {
            internal Guid SessionId = Guid.NewGuid();
            internal Uri Endpoint;
            internal string Access, Refresh, DeviceId, UserId, OrgId;
            internal Dictionary<string, object> Profile;
            internal DateTimeOffset ExpiresAt, OfflineUntil, VerifiedAt;
            internal bool Offline;
            internal string AccountKey { get { return Endpoint.GetLeftPart(UriPartial.Authority) + "\n" + OrgId + "\n" + UserId; } }
            internal string DisplayName
            {
                get { return Field(Profile, "displayName").Length > 0 ? Field(Profile, "displayName") : Field(Profile, "email"); }
            }
            internal string OrgName { get { return Field(Profile, "orgName"); } }

            internal static AccountSnapshot Read(Dictionary<string, object> response, Uri endpoint, bool online)
            {
                object value;
                var profile = response.TryGetValue("user", out value) ? value as Dictionary<string, object> : null;
                var refresh = Field(response, "refreshToken");
                var access = Field(response, "token");
                if (profile == null || !Credential.IsMatch(refresh) || (online && (access.Length < 16 || access.Length > 16384)))
                    throw new InvalidDataException("账号服务响应无效。");
                var now = DateTimeOffset.UtcNow;
                var snapshot = new AccountSnapshot {
                    Endpoint = endpoint ?? ParseEndpoint(Field(response, "endpoint")),
                    Access = access, Refresh = refresh, DeviceId = GuidField(response, "deviceId"),
                    UserId = GuidField(profile, "id"), OrgId = GuidField(profile, "orgId"), Profile = profile,
                    VerifiedAt = online ? now : ReadTime(response, "verifiedAt"),
                    OfflineUntil = ReadTime(response, "offlineUntil"),
                    ExpiresAt = online ? ReadTime(response, "expiresAt") : DateTimeOffset.MinValue,
                    Offline = !online
                };
                if (online && snapshot.ExpiresAt <= now) throw new InvalidDataException("服务器返回了已过期的会话。");
                return snapshot;
            }

            private static DateTimeOffset ReadTime(IDictionary<string, object> response, string key)
            {
                DateTimeOffset time;
                if (!DateTimeOffset.TryParse(Field(response, key), CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                    throw new InvalidDataException("账号会话时间无效。");
                return time;
            }
        }
    }
}
