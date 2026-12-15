using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;
using Session = Qiyao.DesktopAccount.AccountSnapshot;

namespace Qiyao
{
    internal sealed partial class CloudWorkbench
    {
        private static readonly HashSet<string> Capabilities = new HashSet<string>(StringComparer.Ordinal) {
            "chat", "reasoning", "tools", "web_search", "file_parse", "image_understanding",
            "video_understanding", "transcription", "image_generation", "speech"
        };
        private readonly object catalogLock = new object();
        private Guid catalogScope;
        private long catalogRequest;
        private DateTime modelCatalogExpiry;
        private Map modelCatalog;

        private void ClearCatalog()
        {
            lock (catalogLock)
            {
                catalogScope = Guid.Empty;
                modelCatalog = null;
            }
        }

        internal string ModelScope
        {
            get
            {
                var session = desktopAccount == null ? null : desktopAccount.Current;
                return session == null ? "" : session.SessionId.ToString("D");
            }
        }

        internal async Task<Session> RequireModelSessionAsync(CancellationToken cancellation)
        {
            var starting = desktopAccount == null ? null : desktopAccount.Current;
            if (starting == null) throw new ModelRequestException("session_expired");
            var active = await desktopAccount.VerifyAsync(false, cancellation: cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (active == null || !desktopAccount.Matches(starting)) throw new ModelRequestException("session_expired");
            if (active.Offline) throw new ModelRequestException("offline");
            return active;
        }

        internal void CheckModelSession(Session session)
        {
            if (!desktopAccount.Matches(session)) throw new ModelRequestException("session_changed");
        }

        internal async Task<Map> ModelCatalogAsync(Session session, bool reload, CancellationToken token)
        {
            long requested;
            lock (catalogLock)
            {
                CheckModelSession(session);
                if (catalogScope != session.SessionId)
                {
                    catalogScope = session.SessionId;
                    modelCatalog = null;
                }
                if (!reload && modelCatalog != null && DateTime.UtcNow < modelCatalogExpiry) return modelCatalog;
                requested = ++catalogRequest;
            }
            try
            {
                var catalog = await SendModelAsync(session, HttpMethod.Get, "/models", null, null, false,
                    (response, cancellation) => ReadModelJsonAsync(response, JsonLimit, cancellation), token).ConfigureAwait(false);
                var models = Lookup(catalog, "models") as IList;
                if (models == null || models.Count > 256) throw new ModelRequestException("invalid_response");
                var result = new Map { { "models", PublicModels(models) } };
                lock (catalogLock)
                {
                    CheckModelSession(session);
                    if (requested == catalogRequest && catalogScope == session.SessionId)
                    {
                        modelCatalog = result;
                        modelCatalogExpiry = DateTime.UtcNow.AddSeconds(30);
                    }
                }
                return result;
            }
            catch
            {
                lock (catalogLock)
                    if (requested == catalogRequest && catalogScope == session.SessionId) modelCatalog = null;
                throw;
            }
        }

        private static List<Map> PublicModels(IList models)
        {
            var result = new List<Map>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var model in models.OfType<Map>())
            {
                string id = Field(model, "id");
                if (String.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(Char.IsControl) || !ids.Add(id)) continue;
                var capabilities = Lookup(model, "capabilities") as IList;
                var prices = Lookup(model, "prices") as IList;
                var publicPrices = new List<Map>();
                if (prices != null)
                    foreach (var price in prices.OfType<Map>().Take(64))
                    {
                        string unit = Field(price, "unit"), capability = Field(price, "capability");
                        long micros;
                        if (Regex.IsMatch(unit, @"\A[A-Za-z0-9_-]{1,64}\z") &&
                            (capability == "" || Capabilities.Contains(capability)) &&
                            Int64.TryParse(Convert.ToString(Lookup(price, "pointsMicros"), CultureInfo.InvariantCulture),
                                NumberStyles.None, CultureInfo.InvariantCulture, out micros) && micros <= 9007199254740991L)
                            publicPrices.Add(new Map { { "unit", unit }, { "capability", capability }, { "pointsMicros", micros } });
                    }
                string displayName = Field(model, "displayName");
                result.Add(new Map {
                    { "id", id }, { "displayName", displayName.Length > 0 && displayName.Length <= 160 && !displayName.Any(Char.IsControl) ? displayName : id },
                    { "enabled", Object.Equals(Lookup(model, "enabled"), true) },
                    { "default", Object.Equals(Lookup(model, "default"), true) },
                    { "contextTokens", BoundedModelTokens(Lookup(model, "contextTokens") ?? Lookup(model, "contextWindow")) },
                    { "maxOutputTokens", BoundedModelTokens(Lookup(model, "maxOutputTokens")) },
                    { "capabilities", capabilities == null ? new string[0] : capabilities.OfType<string>().Where(Capabilities.Contains).Distinct().ToArray() },
                    { "prices", publicPrices }
                });
            }
            return result;
        }

        private static int BoundedModelTokens(object value)
        {
            int tokens;
            return Int32.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out tokens) && tokens <= 4 * 1024 * 1024 ? tokens : 0;
        }

        private static object Lookup(Map map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        internal async Task<T> SendModelAsync<T>(Session session, HttpMethod method, string route, object body, string idempotencyKey,
            bool stream, Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken token)
        {
            string path = "/v1/orgs/" + session.OrgId + "/qiyao" + route;
            string requestId = Guid.NewGuid().ToString("D");
            for (int attempt = 0; ; attempt++)
            {
                CheckModelSession(session);
                using (var request = new HttpRequestMessage(method, new Uri(session.Endpoint, path)))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
                    request.Headers.Add("X-Request-ID", requestId);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));
                    if (idempotencyKey != null) request.Headers.Add("Idempotency-Key", idempotencyKey);
                    if (body != null)
                        request.Content = new StringContent(new JavaScriptSerializer { MaxJsonLength = 18 * 1024 * 1024, RecursionLimit = 64 }
                            .Serialize(body), Utf8, "application/json");
                    try
                    {
                        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            CheckModelSession(session);
                            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                            {
                                session = await desktopAccount.VerifyAsync(false, session, token).ConfigureAwait(false);
                                if (session == null) throw new ModelRequestException("session_expired", 401, HeaderTrace(response));
                                if (session.Offline) throw new ModelRequestException("offline");
                                continue;
                            }
                            if (!response.IsSuccessStatusCode)
                                throw await ReadModelErrorAsync(response, token).ConfigureAwait(false);
                            var result = await read(response, token).ConfigureAwait(false);
                            CheckModelSession(session);
                            return result;
                        }
                    }
                    catch (HttpRequestException error) { throw ModelRequestException.FromConnection(error,token); }
                    catch (IOException error) { throw ModelRequestException.FromConnection(error,token); }
                    catch (OperationCanceledException) { throw new ModelRequestException("cancelled_or_timeout"); }
                    catch (ObjectDisposedException) { throw new ModelRequestException("cancelled_or_timeout"); }
                }
            }
        }

        internal static async Task<Map> ReadModelJsonAsync(HttpResponseMessage response, int limit, CancellationToken token)
        {
            try { return ReadJson(await ReadBoundedAsync(response, limit, token).ConfigureAwait(false), limit); }
            catch (ArgumentException) { throw new ModelRequestException("invalid_response"); }
            catch (InvalidDataException) { throw new ModelRequestException("invalid_response"); }
            catch (InvalidOperationException) { throw new ModelRequestException("invalid_response"); }
        }

        private static async Task<ModelRequestException> ReadModelErrorAsync(HttpResponseMessage response, CancellationToken token)
        {
            Map detail = null;
            if (response.Content != null && response.Content.Headers.ContentType != null &&
                response.Content.Headers.ContentType.MediaType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try { detail = await ReadModelJsonAsync(response, 16 * 1024, token).ConfigureAwait(false); }
                catch (ModelRequestException) { }
            }
            return ModelError(detail, (int)response.StatusCode, HeaderTrace(response), RetryAfterSeconds(response));
        }

        internal static int RetryAfterSeconds(HttpResponseMessage response)
        {
            var wait = response.Headers.RetryAfter;
            var seconds = wait == null || wait.Delta == null ? 0 : wait.Delta.Value.TotalSeconds;
            return seconds >= 1 && seconds <= 3600 ? (int)seconds : 0;
        }

        private static string HeaderTrace(HttpResponseMessage response)
        {
            IEnumerable<string> traces;
            return response.Headers.TryGetValues("X-Trace-ID", out traces) ||
                response.Headers.TryGetValues("X-Deos-Trace-Id", out traces) ? traces.FirstOrDefault() : "";
        }

        internal static ModelRequestException ModelError(Map detail, int status = 0, string trace = "", int retryAfterSeconds = 0)
        {
            var nested = Lookup(detail, "error") as Map;
            string code = nested != null ? Field(nested, "code") : detail == null ? "" : Field(detail, "code");
            string bodyTrace = detail == null ? "" : Field(detail, "traceId");
            if (bodyTrace.Length == 0 && nested != null) bodyTrace = Field(nested, "traceId");
            if (bodyTrace.Length == 0 && detail != null) bodyTrace = Field(detail, "trace_id");
            return new ModelRequestException(code, status, bodyTrace.Length > 0 ? bodyTrace : trace, retryAfterSeconds);
        }
    }

    internal sealed class ModelRequestException : InvalidOperationException
    {
        internal readonly string Code, TraceId;
        internal readonly int Status, RetryAfterSeconds;

        internal ModelRequestException(string code, int status = 0, string trace = "", int retryAfterSeconds = 0) : base(MessageFor(Normalize(code, status)))
        {
            Code = Normalize(code, status);
            Status = status;
            RetryAfterSeconds = retryAfterSeconds;
            TraceId = trace != null && Regex.IsMatch(trace, @"\A[A-Za-z0-9_.-]{1,128}\z") ? trace : "";
        }

        internal static ModelRequestException FromConnection(Exception error,CancellationToken token){
            if(token.IsCancellationRequested)return new ModelRequestException("cancelled_or_timeout");
            bool interrupted=false;
            for(var cause=error;cause!=null;cause=cause.InnerException){
                if(cause is OperationCanceledException)return new ModelRequestException("cancelled_or_timeout");
                if(cause is AuthenticationException)return new ModelRequestException("connection_failed");
                var web=cause as WebException;
                if(web!=null){
                    switch(web.Status){
                        case WebExceptionStatus.RequestCanceled:return new ModelRequestException("cancelled_or_timeout");
                        case WebExceptionStatus.TrustFailure:case WebExceptionStatus.SecureChannelFailure:
                        case WebExceptionStatus.NameResolutionFailure:case WebExceptionStatus.ProxyNameResolutionFailure:
                        case WebExceptionStatus.ProtocolError:return new ModelRequestException("connection_failed");
                        case WebExceptionStatus.KeepAliveFailure:case WebExceptionStatus.ConnectionClosed:
                        case WebExceptionStatus.ReceiveFailure:case WebExceptionStatus.SendFailure:interrupted=true;break;
                    }
                }
                var socket=cause as SocketException;
                if(socket!=null){
                    switch(socket.SocketErrorCode){
                        case SocketError.ConnectionReset:case SocketError.NetworkReset:
                        case SocketError.ConnectionAborted:case SocketError.TimedOut:interrupted=true;break;
                        default:return new ModelRequestException("connection_failed");
                    }
                }
            }
            return new ModelRequestException(interrupted?"connection_interrupted":"connection_failed");
        }

        static string Normalize(string code, int status)
        {
            switch ((code ?? "").ToLowerInvariant())
            {
                case "insufficient_balance":
                case "insufficient_points": return "insufficient_balance";
                case "budget_exceeded": return "budget_exceeded";
                case "unauthenticated":
                case "session_expired": return "session_expired";
                case "pilot_required": return "pilot_required";
                case "pilot_expired": return "pilot_expired";
                case "forbidden":
                case "permission_denied": return "permission_denied";
                case "model_unavailable":
                case "model_not_found": return "model_unavailable";
                case "unsupported_capability":
                case "model_input_unsupported":
                case "capability_unavailable": return "unsupported_capability";
                case "rate_limit":
                case "rate_limited": return "rate_limited";
                case "session_changed":
                case "offline":
                case "cancelled_or_timeout":
                case "request_conflict":
                case "result_unavailable":
                case "invalid_response":
                case "invalid_input":
                case "connection_failed":
                case "partial_response":
                case "connection_interrupted":
                case "stream_interrupted": return code.ToLowerInvariant();
                case "invocation_not_found":
                case "model_invocation_not_found": return "result_unavailable";
                case "invocation_already_processed":
                case "idempotency_conflict": return "request_conflict";
                case "model_input_too_large": return "invalid_input";
                case "ai_gateway_timeout": return "cancelled_or_timeout";
            }
            switch (status)
            {
                case 400: return "invalid_input";
                case 401: return "session_expired";
                case 402: return "insufficient_balance";
                case 403: return "permission_denied";
                case 404: return "model_unavailable";
                case 409: return "request_conflict";
                case 429: return "rate_limited";
                case 0: return "stream_interrupted";
                default: return "service_unavailable";
            }
        }

        static string MessageFor(string code)
        {
            switch (code)
            {
                case "session_expired": return "七曜账号会话已过期，请重新登录。";
                case "session_changed": return "七曜空间已切换，请重试。";
                case "offline": return "网络暂不可用，请联网后重试。";
                case "pilot_required": return "请先兑换当前账号的七曜邀请码。";
                case "pilot_expired": return "当前七曜通行证已到期。";
                case "insufficient_balance": return "当前空间的七曜点数不足。";
                case "budget_exceeded": return "当前空间的七曜点数预算已用尽。";
                case "permission_denied": return "当前账号没有此操作的权限。";
                case "model_unavailable": return "当前空间无法使用此官方模型，请选择可用模型。";
                case "unsupported_capability": return "当前官方模型不支持本次请求，请选择支持该能力的模型。";
                case "rate_limited": return "官方模型请求过多，请稍后重试。";
                case "cancelled_or_timeout": return "操作已取消或响应超时。";
                case "stream_interrupted": return "官方模型回复传输中断，请重试。";
                case "connection_failed": return "未能连接到模型服务。请核对地址、网络和 TLS 证书。";
                case "partial_response": return "模型回复传输中断，已收到部分输出。";
                case "connection_interrupted": return "模型服务连接意外中断，请重试。";
                case "request_conflict": return "请求正在处理或与已有调用冲突，请稍后重试。";
                case "result_unavailable": return "官方模型调用结果已不可用。";
                case "invalid_input": return "官方模型请求格式无效，请检查输入。";
                case "invalid_response": return "官方模型服务返回了无法读取的结果。";
                default: return "官方模型服务暂不可用，请稍后重试。";
            }
        }
    }
}
