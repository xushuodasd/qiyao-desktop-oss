using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Qiyao;

internal static class DesktopAccountChecks
{
    private static readonly string Org = Guid.NewGuid().ToString();
    private static readonly string Team = Guid.NewGuid().ToString();
    private static readonly string User = Guid.NewGuid().ToString();
    private static readonly string AlternateUser = Guid.NewGuid().ToString();
    private static readonly string Device = Guid.NewGuid().ToString();
    private const string Endpoint = "https://work.example.test";
    private static readonly string InitialRefresh = new string('R', 42) + "Q";
    private static readonly string NextRefresh = new string('N', 42) + "Q";
    private static readonly string Code = new string('a', 42) + "Q";
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private sealed class Fixture : HttpMessageHandler
    {
        internal string Challenge, Redirect, Identity = User, Organization = Org, ExpectedRefresh = InitialRefresh;
        internal bool Offline, Denied, DisableOffline;
        internal bool RejectGrant, DisconnectBrowser;
        internal int Grants, Revocations, Refreshes, DeviceRemovals;
        internal bool LegacyPilot, CanRequestCredit;
        internal string PilotStatus = "invited", CloudAdmissionCode;
        internal Uri PilotPage;
        internal Task Callback;
        internal Func<bool> SessionSaved;
        internal readonly TaskCompletionSource<bool> ExchangeStarted = new TaskCompletionSource<bool>();
        internal readonly TaskCompletionSource<bool> BrowserReceivedResult = new TaskCompletionSource<bool>();
        internal TaskCompletionSource<bool> AllowExchange;

        internal void OpenBrowser(Uri authorize)
        {
            if (authorize.AbsolutePath.StartsWith("/console/", StringComparison.Ordinal))
            {
                PilotPage = authorize;
                return;
            }
            var query = Query(authorize.Query);
            Check(authorize.Host == "work.example.test" && authorize.AbsolutePath == "/v1/auth/desktop/authorize" &&
                query["client_id"] == "qiyao-desktop" && query["code_challenge_method"] == "S256", "browser authorization target");
            Challenge = query["code_challenge"];
            Redirect = query["redirect_uri"];
            var redirect = new Uri(Redirect);
            Check(redirect.Host == "127.0.0.1" && redirect.AbsolutePath == "/qiyao/callback", "loopback redirect");
            Callback = Task.Run(async () =>
            {
                if (DisconnectBrowser)
                {
                    using (var socket = new TcpClient())
                    {
                        await socket.ConnectAsync(redirect.Host, redirect.Port);
                        socket.LingerState = new LingerOption(true, 0);
                        var request = Encoding.ASCII.GetBytes("GET " + redirect.AbsolutePath + "?state=" + query["state"] +
                            "&code=" + Code + " HTTP/1.1\r\nHost: " + redirect.Authority + "\r\n\r\n");
                        await socket.GetStream().WriteAsync(request, 0, request.Length);
                        await ExchangeStarted.Task;
                    }
                    AllowExchange.TrySetResult(true);
                    return;
                }
                using (var browser = new HttpClient(new HttpClientHandler { UseProxy = false }))
                {
                    using (var unwanted = await browser.GetAsync(Redirect + "?state=unrelated&code=" + Code))
                        Check(unwanted.StatusCode == HttpStatusCode.BadRequest, "callback state check");
                    using (var returned = await browser.GetAsync(Redirect + "?state=" + query["state"] + "&code=" + Code))
                    {
                        BrowserReceivedResult.TrySetResult(true);
                        Check(returned.StatusCode == (RejectGrant ? HttpStatusCode.InternalServerError : HttpStatusCode.OK),
                            "callback status reflects the final login result");
                        string page = await returned.Content.ReadAsStringAsync();
                        Check(returned.Content.Headers.ContentType.MediaType == "text/html" &&
                            returned.Headers.CacheControl.NoStore, "callback serves a non-cacheable result page");
                        Check(returned.Headers.Contains("Content-Security-Policy") &&
                            String.Join(",", returned.Headers.GetValues("Referrer-Policy")) == "no-referrer",
                            "callback page constrains resources and sends no referrer");
                        Check(page.Contains(RejectGrant ? "登录未完成" : "登录成功") && page.Contains("history.replaceState") &&
                            !page.Contains(Code) && !page.Contains(query["state"]), "callback page shows the result and removes the authorization query");
                        if (!RejectGrant && SessionSaved != null)
                            Check(SessionSaved(), "browser success follows encrypted session persistence");
                    }
                }
            });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Check(request.RequestUri.GetLeftPart(UriPartial.Authority) == Endpoint, "account API origin");
            if (Offline) throw new HttpRequestException("offline");
            if (Denied) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var path = request.RequestUri.AbsolutePath;
            if (path == "/v1/me")
            {
                Check(request.Headers.Authorization != null && request.Headers.Authorization.Scheme == "Bearer", "profile bearer");
                return Response(Profile());
            }
            if (path == "/v1/orgs/" + Org + "/qiyao/pilot")
            {
                Check(request.Method == HttpMethod.Get && request.Headers.Authorization != null &&
                    request.Headers.Authorization.Parameter == "test-fixture-access-token", "read-only pilot route for active organization");
                if (LegacyPilot) return new HttpResponseMessage(HttpStatusCode.NotFound);
                return Response(new {
                    status = PilotStatus, tier = "personal", managed = PilotStatus == "active", enforced = true,
                    canRequestCredit = CanRequestCredit, remainingCreditMicros = 10000000, unrecognizedToken = InitialRefresh,
                    wallet = new { availableMicros = 17000000, reservedMicros = 3000000, currency = "CNY", unrecognizedToken = NextRefresh }
                });
            }
            if (path == "/v1/orgs/" + Org + "/qiyao/tasks")
            {
                Check(request.Method == HttpMethod.Post && request.Headers.Contains("Idempotency-Key"), "cloud submission keeps its operation id");
                var denied = Response(new { code = CloudAdmissionCode, message = "raw upstream error" });
                denied.StatusCode = HttpStatusCode.Forbidden;
                return denied;
            }
            if (path == "/v1/auth/desktop/devices")
                return Response(new { items = new[] { new { id = Device } } });
            if (path == "/v1/auth/desktop/devices/" + Device)
            {
                Check(request.Method == HttpMethod.Delete, "device removal method");
                DeviceRemovals++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            var payload = Json.Deserialize<Dictionary<string, string>>(await request.Content.ReadAsStringAsync());
            if (path == "/v1/auth/desktop/revoke")
            {
                Check(payload["refresh_token"] == ExpectedRefresh, "revoke current refresh token");
                Revocations++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            Check(path == "/v1/auth/desktop/token" && payload["client_id"] == "qiyao-desktop", "token route");
            if (payload["grant_type"] == "authorization_code")
            {
                ExchangeStarted.TrySetResult(true);
                if (AllowExchange != null) await AllowExchange.Task;
                if (RejectGrant) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                Check(payload["code"] == Code && payload["redirect_uri"] == Redirect, "code and redirect binding");
                using (var sha = SHA256.Create())
                {
                    string computed = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(payload["code_verifier"])))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    Check(computed == Challenge, "S256 proof");
                }
                ExpectedRefresh = InitialRefresh;
                Grants++;
            }
            else
            {
                Check(payload["grant_type"] == "refresh_token" && payload["refresh_token"] == ExpectedRefresh, "restore with current refresh token");
                ExpectedRefresh = NextRefresh;
                Refreshes++;
            }
            return Response(new {
                token = payload["grant_type"] == "refresh_token" ? "test-fixture-renewed-token" : "test-fixture-access-token",
                refreshToken = ExpectedRefresh, deviceId = Device,
                offlineUntil = DateTimeOffset.UtcNow.AddHours(DisableOffline ? 0 : 1).ToString("o"),
                expiresAt = DateTimeOffset.UtcNow.AddMinutes(15).ToString("o"), user = Profile()
            });
        }

        private object Profile()
        {
            return new { id = Identity, orgId = Organization, orgName = "Fixture Organization", displayName = "Fixture member", roles = new[] { "owner" } };
        }

        private static HttpResponseMessage Response(object value)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json.Serialize(value), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class OfficialFixture : HttpMessageHandler
    {
        internal TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>();
        internal TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>();
        internal bool Delay, RequireRenewal;
        internal string PilotStatus = "active";
        internal int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Requests++;
            var uri = request.RequestUri;
            Check(uri.GetLeftPart(UriPartial.Authority) == Endpoint, "model API origin stays bound to the account service");
            Check(request.Headers.Authorization.Scheme == "Bearer", "native bearer on scoped model request");
            string access = request.Headers.Authorization.Parameter;
            Check(access == "test-fixture-access-token" || access == "test-fixture-renewed-token", "only the OS credential reaches model API");
            if (RequireRenewal && access != "test-fixture-renewed-token") return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            bool team = uri.AbsolutePath.StartsWith("/v1/orgs/" + Team + "/qiyao/", StringComparison.Ordinal);
            Check(team || uri.AbsolutePath.StartsWith("/v1/orgs/" + Org + "/qiyao/", StringComparison.Ordinal), "organization is taken from native account");
            if (uri.AbsolutePath.EndsWith("/pilot", StringComparison.Ordinal))
                return OfficialResponse(new { status = PilotStatus, wallet = new { availablePoints = team ? 80.0001m : 4.2m,
                    availableMicros = 42000, reservedPoints = 0.1m, balancePoints = team ? 80.1001m : 4.3m } });
            Check(uri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal), "scoped model catalog route");
            if (Delay)
            {
                Started.TrySetResult(true);
                await Release.Task;
            }
            return OfficialResponse(new { models = new[] { new { id = team ? "team" : "personal", displayName = "Fixture", enabled = true,
                capabilities = new[] { "chat", "future_capability" }, maxOutputTokens = 500, privateRoutes = "must stay in OS",
                prices = new[] { new { capability = "chat", unit = "input_tokens_1k", pointsMicros = 12000 } } } } });
        }

        private static HttpResponseMessage OfficialResponse(object value)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json.Serialize(value), Encoding.UTF8, "application/json") };
        }
    }

    private static Dictionary<string, string> Query(string value)
    {
        var result = new Dictionary<string, string>();
        foreach (var pair in value.TrimStart('?').Split('&'))
        {
            var item = pair.Split(new[] { '=' }, 2);
            result[item[0]] = Uri.UnescapeDataString(item[1]);
        }
        return result;
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL: " + description);
    }

    private static async Task Authorize(DesktopAccount account, Fixture gateway)
    {
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            await account.SignInAsync(Endpoint, stop.Token);
        await gateway.Callback;
    }

    private static void CheckAccountServerDefaults(string fixtureRoot)
    {
        const string official = "http://127.0.0.1:5173/";
        const string packaged = "http://127.0.0.1:3210/";
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "server-defaults")).FullName;
        var profileAddress = Path.Combine(root, "account-server.txt");
        var bundledAddress = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "account-server.txt");
        Check(!File.Exists(bundledAddress), "isolated account test executable has no bundled server override");
        var gateway = new Fixture();
        using (var account = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        {
            Check(account.Address == official, "new installations prefill the configured OS endpoint");
            Check(account.RestoreAsync().GetAwaiter().GetResult() == null && gateway.Callback == null && gateway.Refreshes == 0,
                "a fresh profile waits for Continue before contacting the server or opening a browser");

            try
            {
                File.WriteAllText(bundledAddress, packaged);
                Check(account.Address == packaged, "an explicit packaged origin overrides the configured OS endpoint");
                File.WriteAllText(profileAddress, Endpoint);
                Check(account.Address == Endpoint + "/", "the last signed-in deployment overrides the packaged origin");
                File.WriteAllText(profileAddress, "not a valid origin");
                Check(account.Address == packaged, "an invalid profile address falls back to the packaged origin");
                File.WriteAllBytes(profileAddress, new byte[] { 0xff });
                Check(account.Address == packaged, "an unreadable profile address falls back to the packaged origin");
                File.WriteAllText(bundledAddress, "not a valid origin");
                Check(account.Address == official, "invalid overrides do not leave the login address blank");
                File.WriteAllBytes(bundledAddress, new byte[] { 0xff });
                Check(account.Address == official, "unreadable overrides fall back to the configured OS endpoint");
            }
            finally { File.Delete(bundledAddress); }
        }
    }

    private static void CheckWorkspaceWindowPlacement()
    {
        using (var workspace = new Form())
        {
            var referenceArea = new Rectangle(0, 0, 2560, 1528);
            DesktopWindowPlacement.Apply(workspace, referenceArea, null);
            Check(workspace.Bounds == new Rectangle(320, 137, 1920, 1253),
                "the default workspace takes 75 percent width and 82 percent height, centered");

            var smallerArea = new Rectangle(-1280, 32, 1280, 720);
            DesktopWindowPlacement.Apply(workspace, smallerArea, null);
            Check(workspace.Bounds == new Rectangle(-1120, 97, 960, 590),
                "the default workspace scales and centers within an offset working area");

            DesktopWindowPlacement.Apply(workspace, new Rectangle(0, 0, 560, 430), null);
            Check(workspace.Bounds == new Rectangle(30, 5, 500, 420),
                "the default workspace stays centered when both dimensions reach the minimum");

            var previousBounds = new Rectangle(200, 100, 2000, 1300);
            workspace.Bounds = previousBounds;
            var placement = DesktopWindowPlacement.Capture(workspace);
            DesktopWindowPlacement.Apply(workspace, referenceArea, null);
            DesktopWindowPlacement.Apply(workspace, referenceArea, placement);
            Check(workspace.Bounds == previousBounds, "captured workspace bounds can exceed the default size");

            workspace.WindowState = FormWindowState.Maximized;
            var maximizedPlacement = DesktopWindowPlacement.Capture(workspace);
            workspace.WindowState = FormWindowState.Normal;
            DesktopWindowPlacement.Apply(workspace, referenceArea, maximizedPlacement);
            Check(workspace.WindowState == FormWindowState.Maximized, "captured maximized workspace is restored as maximized");
        }
    }

    private static void CheckDefaultLoginWindow(string fixtureRoot)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "default-login-window")).FullName;
        var gateway = new Fixture();
        Uri authorization = null;
        Exception failure = null;
        using (var account = new DesktopAccount(root, address => authorization = address, gateway))
        using (var login = new AccountLogin(account, true, null, 0, null))
        {
            login.Shown += delegate {
                try
                {
                    var signIn = (Button)login.Controls.Find("accountSignIn", true)[0];
                    Check(login.Controls.Find("accountServerAddress", true).Length == 0 &&
                        login.Controls.Find("accountConnectionSettings", true).Length == 0,
                        "the login window has no service address or connection settings");
                    Check(authorization == null && signIn.Text == "继续登录" && login.AcceptButton == signIn && signIn.Enabled,
                        "a fresh window is ready to continue without opening a browser automatically");
                    signIn.PerformClick();
                    Check(authorization != null && authorization.GetLeftPart(UriPartial.Authority) == "http://127.0.0.1:5173" &&
                        authorization.AbsolutePath == "/v1/auth/desktop/authorize",
                        "Continue sends a fresh profile to OS browser authorization");
                }
                catch (Exception error) { failure = error; }
                finally { login.Close(); }
            };
            Application.Run(login);
            if (failure != null) throw failure;
        }
    }

    private static void CheckLoginWindow(string fixtureRoot)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "login-window")).FullName;
        var sessionPath = Path.Combine(root, "desktop-account.dpapi");
        var gateway = new Fixture();
        Uri canceledAuthorization = null;
        Uri resumedAuthorization = null;
        bool seeding = true;
        Exception failure = null;
        using (var account = new DesktopAccount(root, authorization => {
            if (seeding) gateway.OpenBrowser(authorization);
            else if (canceledAuthorization == null) canceledAuthorization = authorization;
            else
            {
                resumedAuthorization = authorization;
                gateway.OpenBrowser(authorization);
            }
        }, gateway))
        {
            Authorize(account, gateway).GetAwaiter().GetResult();
            seeding = false;
            var previousSession = account.Current;
            using (var login = new AccountLogin(account, false, null, 0, null))
            using (var watchdog = new System.Windows.Forms.Timer { Interval = 15000 })
            {
                watchdog.Tick += delegate {
                    watchdog.Stop();
                    failure = new TimeoutException("login window did not enter its next state");
                    login.Close();
                };
                login.Shown += async delegate {
                    watchdog.Start();
                    try
                    {
                        var signIn = (Button)login.Controls.Find("accountSignIn", true)[0];
                        var cancel = (Button)login.Controls.Find("accountCancelSignIn", true)[0];
                        Check(login.FormBorderStyle == FormBorderStyle.None && login.MaximizeBox && login.MinimizeBox,
                            "signed-out screen opens as a custom chrome window");
                        login.Size = login.MinimumSize;
                        Check(signIn.Visible && signIn.Enabled, "the primary login button remains available at the minimum window size");

                        signIn.PerformClick();
                        Check(canceledAuthorization != null && cancel.Visible && !signIn.Enabled, "login starts one browser attempt and offers cancellation");
                        Check(canceledAuthorization.GetLeftPart(UriPartial.Authority) == Endpoint,
                            "Continue uses the existing deployment for a signed-in profile");
                        cancel.PerformClick();
                        for (int i = 0; i < 40 && !signIn.Enabled; i++) await Task.Delay(25);
                        Check(!cancel.Visible && signIn.Enabled && Object.ReferenceEquals(account.Current, previousSession) && File.Exists(sessionPath),
                            "early cancel restores the page and leaves the previous session untouched");
                        var previous = Query(canceledAuthorization.Query);
                        using (var browser = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) })
                        {
                            bool oldListenerStopped = false;
                            try
                            {
                                using (await browser.GetAsync(previous["redirect_uri"] + "?state=" + previous["state"] + "&code=" + Code)) { }
                            }
                            catch (HttpRequestException) { oldListenerStopped = true; }
                            Check(oldListenerStopped && gateway.Grants == 1 && gateway.Revocations == 0,
                                "early cancel rejects the old callback and does not revoke the previous session");
                        }

                        signIn.PerformClick();
                        Check(resumedAuthorization != null && Query(resumedAuthorization.Query)["state"] != previous["state"],
                            "retry starts a new authorization instead of reusing a canceled attempt");
                        // Keep the UI continuation queued until native sign-in has committed the new session.
                        Check(SpinWait.SpinUntil(() => account.Current != null && !Object.ReferenceEquals(account.Current, previousSession), 4000),
                            "native sign-in commits before the UI completion message is processed");
                        cancel.PerformClick();
                        for (int i = 0; i < 80 && !signIn.Enabled; i++) await Task.Delay(25);
                        Check(!login.SignedIn && signIn.Enabled && account.Current == null && !File.Exists(sessionPath) && gateway.Revocations == 1,
                            "late cancel clears and revokes the just-committed device without opening the workspace");

                        signIn.PerformClick();
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        login.Close();
                    }
                };
                Application.Run(login);
                if (failure != null) throw failure;
                Check(login.SignedIn && login.Placement != null && gateway.Grants == 3 && gateway.Revocations == 1,
                    "valid retry enters the authorized workspace after a late cancellation");
                gateway.Callback.GetAwaiter().GetResult();
            }
        }
    }

    private static async Task CheckOfficialModels(string fixtureRoot)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixtureRoot, "official-models")).FullName;
        var identity = new Fixture();
        var transport = new OfficialFixture { RequireRenewal = true };
        using (var account = new DesktopAccount(directory, identity.OpenBrowser, identity))
        using (var cloud = new CloudWorkbench(account, transport))
        {
            var ignoredOrg = new Dictionary<string, object> { { "orgId", Team }, { "url", "https://unrelated.example.test" } };
            try
            {
                await cloud.CallAsync("cloud.models", ignoredOrg);
                throw new Exception("FAIL: an unsigned client cannot read the catalog");
            }
            catch (ModelRequestException error) { Check(error.Code == "session_expired", "unsigned model catalog error"); }
            Check(transport.Requests == 0, "unsigned client sends no model requests");
            await Authorize(account, identity);
            string scope = cloud.ModelScope;
            var catalog = Json.Serialize(await cloud.CallAsync("cloud.models", ignoredOrg));
            Check(catalog.Contains("personal") && catalog.Contains("input_tokens_1k") && !catalog.Contains("privateRoutes") &&
                !catalog.Contains("future_capability"), "public catalog projection and signed-in personal space");
            Check(identity.Refreshes == 1 && transport.Requests == 2 && cloud.ModelScope == scope,
                "401 renews bearer once and preserves authenticated scope");
            var wallet = Json.Serialize(await cloud.CallAsync("cloud.pilot", ignoredOrg));
            Check(wallet.Contains("4.2") && wallet.Contains("availableMicros") && wallet.Contains("reservedPoints") &&
                wallet.Contains("balancePoints"), "points and legacy wallet fields");
            await cloud.CallAsync("cloud.openBilling", ignoredOrg);
            Check(identity.PilotPage.AbsoluteUri == Endpoint + "/console/credits", "open billing uses fixed account path and origin");
            transport.PilotStatus = "uninvited";
            await cloud.CallAsync("cloud.openPilot", new Dictionary<string, object> { { "target", "redeem" } });
            Check(identity.PilotPage.AbsoluteUri == Endpoint + "/console/pilot#redeem-pilot", "open redemption preserves fixed section");
            transport.PilotStatus = "active";

            transport.Delay = true;
            var oldRequest = cloud.CallAsync("cloud.models", ignoredOrg);
            await transport.Started.Task;
            await account.SignOutAsync();
            identity.Organization = Team;
            transport.RequireRenewal = false;
            transport.Delay = false;
            await Authorize(account, identity);
            transport.Release.TrySetResult(true);
            Check(cloud.ModelScope != scope, "new sign-in receives a new session scope");
            try
            {
                await oldRequest;
                throw new Exception("FAIL: switched session accepted a delayed model catalog");
            }
            catch (ModelRequestException error) { Check(error.Code == "session_changed", "delayed catalog cannot cross account session"); }
            catalog = Json.Serialize(await cloud.CallAsync("cloud.models", ignoredOrg));
            wallet = Json.Serialize(await cloud.CallAsync("cloud.pilot", ignoredOrg));
            Check(catalog.Contains("team") && !catalog.Contains("personal") && wallet.Contains("80.0001"), "team catalog and point precision");
        }
    }

    private static async Task Run(string fixtureRoot)
    {
        await CheckOfficialModels(fixtureRoot);
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "desktop")).FullName;
        var sessionPath = Path.Combine(root, "desktop-account.dpapi");
        Check(!File.Exists(sessionPath), "fresh startup fixture");
        string firstWorkspace;
        var gateway = new Fixture();
        using (var first = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        {
            Check(await first.RestoreAsync() == null, "new installations require sign-in");
            gateway.SessionSaved = () => first.Current != null && File.Exists(sessionPath);
            gateway.AllowExchange = new TaskCompletionSource<bool>();
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                var signIn = first.SignInAsync(Endpoint, stop.Token);
                try
                {
                    if (await Task.WhenAny(gateway.ExchangeStarted.Task, signIn) == signIn)
                        await signIn;
                    Check(gateway.ExchangeStarted.Task.IsCompleted, "desktop exchanges the valid callback");
                    Check(await Task.WhenAny(gateway.BrowserReceivedResult.Task, Task.Delay(250)) != gateway.BrowserReceivedResult.Task,
                        "browser must wait for token exchange before showing a result");
                }
                finally { gateway.AllowExchange.TrySetResult(true); }
                await signIn;
                await gateway.Callback;
            }
            Check(gateway.Grants == 1 && first.Current.OrgName == "Fixture Organization", "authenticated identity and organization");
            Check(first.TakeWorkspaceActivationRequest() && !first.TakeWorkspaceActivationRequest(),
                "interactive sign-in requests working-window activation once");
            firstWorkspace = first.WorkspaceDirectory();
            string cleartext = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(sessionPath), null, DataProtectionScope.CurrentUser));
            Check(cleartext.Contains(InitialRefresh) && !cleartext.Contains("test-fixture-access-token"), "DPAPI stores only the refresh credential");
            using (var cloud = new CloudWorkbench(first, gateway))
            {
                var view = Json.Serialize(await cloud.CallAsync("cloud.session", new Dictionary<string, object>()));
                Check(view.Contains("Fixture Organization") && !view.Contains(InitialRefresh) &&
                    !view.Contains("test-fixture-access-token"), "cloud workbench receives identity only");
                await CheckPilot(cloud, gateway);
            }
        }
        gateway = new Fixture();
        using (var restored = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        {
            var session = await restored.RestoreAsync();
            Check(session != null && !session.Offline && gateway.Refreshes == 1 && restored.WorkspaceDirectory() == firstWorkspace,
                "startup refresh reopens the same profile");
            Check(!restored.TakeWorkspaceActivationRequest(), "restoring a saved session does not request activation");
            Check(await restored.DevicesAsync() != null, "device management");
            await restored.RevokeDeviceAsync(Guid.Parse(Device));
            Check(gateway.DeviceRemovals == 1, "device revocation request");
            gateway.Offline = true;
            session = await restored.VerifyAsync(true);
            Check(session != null && session.Offline, "offline verification during lease");
            gateway.Offline = false;
            Check(!(await restored.VerifyAsync(false)).Offline, "connectivity restores an offline session");
            gateway.Denied = true;
            Check(await restored.VerifyAsync(true) == null && restored.Current == null && !File.Exists(sessionPath),
                "server rejection clears locally cached identity");
        }

        gateway = new Fixture { Identity = AlternateUser, DisableOffline = true };
        using (var alternate = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        {
            await Authorize(alternate, gateway);
            string secondWorkspace = alternate.WorkspaceDirectory();
            Check(firstWorkspace != secondWorkspace, "a different account owns a different data directory");
            gateway.Offline = true;
            Check(await alternate.VerifyAsync(true) == null, "deployment can disable offline access");
            gateway.Offline = false;
            Check(await alternate.SignOutAsync() && gateway.Revocations == 1 && !File.Exists(sessionPath), "sign-out clears and revokes");

            string external = Directory.CreateDirectory(Path.Combine(fixtureRoot, "old-library")).FullName;
            File.WriteAllText(Path.Combine(root, "workspace.json"), "{\"documents\":[{\"relativePath\":\"guide.md\"}]}");
            File.WriteAllText(Path.Combine(root, "library-root.txt"), external);
            File.WriteAllText(Path.Combine(external, "guide.md"), "# Saved file");
            File.WriteAllText(Path.Combine(external, "unrelated.md"), "# Keep outside");
            AccountLogin.PrepareWorkspace(root, firstWorkspace, () => true);
            AccountLogin.PrepareWorkspace(root, secondWorkspace, () => { throw new Exception("legacy archive was already claimed"); });
            Check(File.Exists(Path.Combine(firstWorkspace, "workspace.json")) && !File.Exists(Path.Combine(secondWorkspace, "workspace.json")),
                "legacy workspace belongs to the chosen account");
            Check(File.Exists(Path.Combine(firstWorkspace, "资料库", "guide.md")) &&
                !File.Exists(Path.Combine(firstWorkspace, "资料库", "unrelated.md")) &&
                File.Exists(Path.Combine(external, "guide.md")), "legacy library imports only catalogued files and keeps originals");
        }
    }

    private static async Task CheckPilot(CloudWorkbench cloud, Fixture gateway)
    {
        var arguments = new Dictionary<string, object>();
        gateway.LegacyPilot = true;
        Check(await cloud.CallAsync("cloud.pilot", arguments) == null, "old OS without pilot routes remains compatible");
        gateway.LegacyPilot = false;
        var snapshot = Json.Serialize(await cloud.CallAsync("cloud.pilot", arguments));
        Check(snapshot.Contains("\"status\":\"invited\"") && snapshot.Contains("\"availableMicros\":17000000") &&
            !snapshot.Contains(InitialRefresh) && !snapshot.Contains(NextRefresh), "pilot bridge only returns recognized status and wallet fields");
        arguments["intent"] = "redeem";
        arguments["url"] = "https://unrelated.example.test";
        await cloud.CallAsync("cloud.openPilot", arguments);
        Check(gateway.PilotPage.AbsoluteUri == Endpoint + "/console/pilot", "redeem opens only the saved console origin");

        gateway.PilotStatus = "active";
        gateway.PilotPage = null;
        arguments["intent"] = "request-credit";
        await ExpectCloudFailure(cloud, "cloud.openPilot", arguments, "当前无法申请加额");
        Check(gateway.PilotPage == null, "ineligible credit request leaves the browser closed");
        gateway.CanRequestCredit = true;
        await cloud.CallAsync("cloud.openPilot", arguments);
        Check(gateway.PilotPage.AbsoluteUri == Endpoint + "/console/pilot#request-credit", "credit request opens the verified control plane route");
        arguments["intent"] = "https://unrelated.example.test";
        await ExpectCloudFailure(cloud, "cloud.openPilot", arguments, "内测操作无效");

        var submission = new Dictionary<string, object> { {"input", "fixture"}, {"operationId", Guid.NewGuid().ToString("D")} };
        gateway.CloudAdmissionCode = "PILOT_REQUIRED";
        await ExpectCloudFailure(cloud, "cloud.submit", submission, "请先兑换内测邀请码");
        gateway.CloudAdmissionCode = "PILOT_EXPIRED";
        await ExpectCloudFailure(cloud, "cloud.submit", submission, "内测资格已到期");
        gateway.CloudAdmissionCode = "UNRELATED";
        await ExpectCloudFailure(cloud, "cloud.submit", submission, "当前账号没有此操作的权限");
    }

    private static async Task ExpectCloudFailure(CloudWorkbench cloud, string method, IDictionary<string, object> arguments, string message)
    {
        try { await cloud.CallAsync(method, arguments); }
        catch (Exception error)
        {
            Check(error.Message.Contains(message), "expected cloud error " + message);
            return;
        }
        throw new Exception("Unsuccessful cloud operation was accepted.");
    }

    private static async Task CheckRejectedGrant(string fixtureRoot)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "rejected")).FullName;
        var gateway = new Fixture { RejectGrant = true };
        using (var account = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            bool rejected = false;
            try { await account.SignInAsync(Endpoint, stop.Token); }
            catch (DesktopAccount.AccountHttpException error) { rejected = error.Status == HttpStatusCode.Unauthorized; }
            Check(rejected, "token exchange failure reaches the desktop");
            await gateway.Callback;
            Check(account.Current == null && !File.Exists(Path.Combine(root, "desktop-account.dpapi")),
                "failed authorization does not establish a local session");
            Check(!account.TakeWorkspaceActivationRequest(), "failed authorization does not request activation");
        }
    }

    private static async Task CheckBrowserDisconnect(string fixtureRoot)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "disconnected")).FullName;
        var gateway = new Fixture { DisconnectBrowser = true, AllowExchange = new TaskCompletionSource<bool>() };
        using (var account = new DesktopAccount(root, gateway.OpenBrowser, gateway))
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            await account.SignInAsync(Endpoint, stop.Token);
            await gateway.Callback;
            Check(account.Current != null && File.Exists(Path.Combine(root, "desktop-account.dpapi")),
                "closing the browser after delivering the code does not prevent desktop sign-in");
        }
    }

    private static void CheckTls12DuringAccountStartup(string fixtureRoot)
    {
        var original = ServicePointManager.SecurityProtocol;
        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls;
            using (var account = new DesktopAccount(fixtureRoot))
                Check((ServicePointManager.SecurityProtocol & SecurityProtocolType.Tls12) != 0,
                    "account startup enables TLS 1.2 before the first request");
        }
        finally { ServicePointManager.SecurityProtocol = original; }
    }

    private static async Task RunLive(string fixtureRoot, string endpoint, string email, string password)
    {
        DesktopAccount.InitializeTls();
        var root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "live")).FullName;
        using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }))
        {
            var loginPayload = new StringContent(Json.Serialize(new { email, password }), Encoding.UTF8, "application/json");
            string userId;
            using (var login = await browser.PostAsync(new Uri(new Uri(endpoint), "/v1/auth/login"), loginPayload))
            {
                Check(login.IsSuccessStatusCode, "platform browser login");
                var loginResponse = Json.Deserialize<Dictionary<string, object>>(await login.Content.ReadAsStringAsync());
                userId = DesktopAccount.Field((Dictionary<string, object>)loginResponse["user"], "id");
            }
            Task callback = null;
            Action<Uri> continueAsBrowserUser = authorize => callback = Task.Run(async () =>
            {
                string form = await browser.GetStringAsync(authorize);
                var csrf = Regex.Match(form, "name=\"csrf\" value=\"([^\"]+)\"").Groups[1].Value;
                Check(csrf.Length > 0 && form.Contains("value=\"continue\""), "browser reuses its authenticated account");
                var inputs = Query(authorize.Query);
                inputs["csrf"] = csrf;
                inputs["action"] = "continue";
                using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri(authorize, authorize.AbsolutePath)))
                {
                    request.Headers.Add("Origin", new Uri(endpoint).GetLeftPart(UriPartial.Authority));
                    request.Content = new FormUrlEncodedContent(inputs);
                    using (var authorizeResult = await browser.SendAsync(request))
                    {
                        Check(authorizeResult.StatusCode == HttpStatusCode.SeeOther, "platform returned a desktop authorization code");
                        using (var confirmed = await browser.GetAsync(authorizeResult.Headers.Location))
                            Check(confirmed.IsSuccessStatusCode, "platform redirects to the actual native callback");
                    }
                }
            });
            using (var first = new DesktopAccount(root, continueAsBrowserUser))
            {
                using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    await first.SignInAsync(endpoint, stop.Token);
                await callback;
                Check(first.Current.UserId == userId, "desktop and browser have the same identity");
            }
            using (var restored = new DesktopAccount(root))
            {
                var session = await restored.RestoreAsync();
                Check(session != null && !session.Offline && session.UserId == userId, "real platform restores the device token");
                Check(await restored.DevicesAsync() != null && await restored.SignOutAsync(), "real device list and sign-out");
            }
        }
        Console.WriteLine("PASS: native desktop and Digital Employee OS share browser identity, restore the device session and revoke it");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            CheckAccountServerDefaults(args[0]);
            Console.WriteLine("PASS: official login origin, no fresh-profile auto-connect, and configured server precedence");
            CheckTls12DuringAccountStartup(args[0]);
            Run(args[0]).GetAwaiter().GetResult();
            CheckRejectedGrant(args[0]).GetAwaiter().GetResult();
            CheckBrowserDisconnect(args[0]).GetAwaiter().GetResult();
            Console.WriteLine("PASS: desktop authorization, safe callback, encrypted restore, offline policy, device sessions, account isolation, legacy import and pilot status");
            string liveEndpoint = Environment.GetEnvironmentVariable("QIYAO_TEST_ACCOUNT_ENDPOINT");
            if (!String.IsNullOrEmpty(liveEndpoint))
                RunLive(args[0], liveEndpoint, Environment.GetEnvironmentVariable("QIYAO_TEST_ACCOUNT_EMAIL"),
                    Environment.GetEnvironmentVariable("QIYAO_TEST_ACCOUNT_PASSWORD")).GetAwaiter().GetResult();
            CheckWorkspaceWindowPlacement();
            Console.WriteLine("PASS: proportional default workspace, working area fit, and captured workspace placement");
            if (Array.IndexOf(args, "--login-window") >= 0)
            {
                CheckDefaultLoginWindow(args[0]);
                CheckLoginWindow(args[0]);
                Console.WriteLine("PASS: official browser sign-in, configured deployment, early and late cancellation, and fresh sign-in retry");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
