using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ShopLoader.Manager.Core
{
    /// <summary>Gespeicherte Anmeldung bei Nexus. Liegt nur verschlüsselt in den Einstellungen.</summary>
    public sealed class NexusSession
    {
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public DateTime ExpiresUtc { get; set; }
        public string UserName { get; set; }
        public bool IsPremium { get; set; }
    }

    /// <summary>Adressen und Kennung für OAuth. Die Kennung vergibt Nexus bei der Registrierung, ein Geheimnis gibt es nicht.</summary>
    public sealed class NexusOAuthConfig
    {
        public string ClientId { get; init; } = NexusAccess.ClientId;
        public string AuthorizeUrl { get; init; } = "https://users.nexusmods.com/oauth/authorize";
        public string TokenUrl { get; init; } = "https://users.nexusmods.com/oauth/token";
        public string UserInfoUrl { get; init; } = "https://users.nexusmods.com/oauth/userinfo";
        public string Scope { get; init; } = "openid profile";
        public TimeSpan SignInTimeout { get; init; } = TimeSpan.FromMinutes(5);
    }

    /// <summary>
    /// Anmeldung bei Nexus mit OAuth 2 und PKCE (S256). Der Nutzer meldet sich im eigenen Browser auf nexusmods.com an,
    /// der Manager sieht kein Passwort. Die Antwort kommt an http://127.0.0.1:PORT, der Port ist jedes Mal ein anderer.
    /// </summary>
    public sealed class NexusAuth
    {
        private static readonly HttpClient Http = CreateHttp();
        private readonly NexusOAuthConfig _config;
        private readonly Action<NexusSession> _save;
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        private volatile NexusSession _session;

        public NexusAuth(NexusSession session, Action<NexusSession> save, NexusOAuthConfig config = null)
        {
            _session = session;
            _save = save;
            _config = config ?? new NexusOAuthConfig();
        }

        public NexusSession Session => _session;
        public bool SignedIn => _session?.RefreshToken != null || _session?.AccessToken != null;

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            NexusClient.AddAppHeaders(http.DefaultRequestHeaders);
            return http;
        }

        // ------------------------------------------------------------------ Anmelden

        public async Task SignIn(Action<string> openBrowser, CancellationToken ct = default)
        {
            string verifier = RandomText();
            string state = RandomText();

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_config.SignInTimeout);
            string code, redirect;
            try
            {
                redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
                openBrowser(_config.AuthorizeUrl + "?" + Form(new Dictionary<string, string>
                {
                    ["response_type"] = "code",
                    ["client_id"] = _config.ClientId,
                    ["redirect_uri"] = redirect,
                    ["scope"] = _config.Scope,
                    ["state"] = state,
                    ["code_challenge"] = Challenge(verifier),
                    ["code_challenge_method"] = "S256",
                }));
                code = await WaitForCode(listener, state, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new NexusException(HttpStatusCode.RequestTimeout, "Die Anmeldung wurde im Browser nicht abgeschlossen.");
            }
            finally
            {
                listener.Stop();
            }

            var session = await RequestToken(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = _config.ClientId,
                ["redirect_uri"] = redirect,
                ["code"] = code,
                ["code_verifier"] = verifier,
            }, null, ct).ConfigureAwait(false);
            await LoadUser(session, ct).ConfigureAwait(false);
            Store(session);
        }

        public void SignOut() => Store(null);

        /// <summary>Wartet auf den Rücksprung aus dem Browser. Fremde Anfragen und falsche state-Werte zählen nicht.</summary>
        private static async Task<string> WaitForCode(TcpListener listener, string state, CancellationToken ct)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                try
                {
                    // Browser öffnen manchmal Verbindungen auf Vorrat, ohne etwas zu senden
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(TimeSpan.FromSeconds(3));
                    using var stream = client.GetStream();
                    string target = await ReadTarget(stream, limit.Token).ConfigureAwait(false);
                    var q = ParseQuery(target);
                    if (!q.TryGetValue("state", out var got) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(got), Encoding.UTF8.GetBytes(state)))
                    {
                        await Reply(stream, "404 Not Found", "Diese Seite gehört zu keiner laufenden Anmeldung.", limit.Token).ConfigureAwait(false);
                        continue;
                    }
                    q.TryGetValue("code", out var code);
                    bool ok = !string.IsNullOrEmpty(code) && !q.ContainsKey("error");
                    try
                    {
                        await Reply(stream, "200 OK", ok
                            ? "Angemeldet. Du kannst diesen Tab schließen und zu TheosModLoader zurückkehren."
                            : "Die Anmeldung wurde abgebrochen. Du kannst diesen Tab schließen.", limit.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException || ex is SocketException) { }
                    if (ok) return code;
                    q.TryGetValue("error", out var error);
                    throw new NexusException(HttpStatusCode.Unauthorized, error == "access_denied"
                        ? "Die Anmeldung bei Nexus wurde abgelehnt."
                        : "Nexus hat die Anmeldung nicht angenommen (" + (error ?? "kein Code") + ").");
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    // Verbindung ohne brauchbare Anfrage: auf die nächste warten
                }
            }
        }

        private static async Task<string> ReadTarget(Stream stream, CancellationToken ct)
        {
            var buffer = new byte[16384];
            int len = 0;
            while (len < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(len), ct).ConfigureAwait(false);
                if (n == 0) break;
                len += n;
                if (Encoding.ASCII.GetString(buffer, 0, len).Contains("\r\n\r\n")) break;
            }
            string line = Encoding.ASCII.GetString(buffer, 0, len).Split('\r')[0];
            var parts = line.Split(' ');
            return parts.Length >= 2 && parts[0] == "GET" ? parts[1] : "";
        }

        private static async Task Reply(Stream stream, string status, string text, CancellationToken ct)
        {
            byte[] body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"de\"><meta charset=\"utf-8\"><title>TheosModLoader</title>" +
                "<body style=\"font-family:sans-serif;background:#1b1d23;color:#eee;text-align:center;padding-top:20vh\"><h2>TheosModLoader</h2><p>" + text + "</p></body></html>");
            byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        // ------------------------------------------------------------------ Zugriff

        /// <summary>
        /// Sendet eine Anfrage mit dem Zugriffstoken. Ist es abgelaufen oder lehnt Nexus es ab, wird es einmal erneuert.
        /// </summary>
        public async Task<HttpResponseMessage> Send(HttpClient http, Func<HttpRequestMessage> create, CancellationToken ct)
        {
            string token = await GetToken(null, ct).ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                using var req = create();
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.Unauthorized || attempt > 0) return resp;
                resp.Dispose();
                token = await GetToken(token, ct).ConfigureAwait(false);
            }
        }

        /// <param name="rejected">Token, das Nexus gerade abgelehnt hat, sonst null.</param>
        private async Task<string> GetToken(string rejected, CancellationToken ct)
        {
            await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var s = _session;
                if (s == null) throw new NexusException(HttpStatusCode.Unauthorized, "Nicht bei Nexus angemeldet (Einstellungen > Nexus Mods).");
                if (s.AccessToken != null && s.AccessToken != rejected && s.ExpiresUtc > DateTime.UtcNow.AddMinutes(1)) return s.AccessToken;
                if (s.RefreshToken == null)
                {
                    Store(null);
                    throw Expired();
                }

                NexusSession fresh;
                try
                {
                    fresh = await RequestToken(new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token",
                        ["client_id"] = _config.ClientId,
                        ["refresh_token"] = s.RefreshToken,
                    }, s, ct).ConfigureAwait(false);
                }
                catch (NexusException ex) when (ex.Status == HttpStatusCode.BadRequest || ex.Status == HttpStatusCode.Unauthorized)
                {
                    // Zugriff auf Nexus widerrufen oder Anmeldung abgelaufen
                    if (ReferenceEquals(_session, s)) Store(null);
                    throw Expired();
                }
                // Hat sich der Nutzer inzwischen abgemeldet, bleibt es dabei
                if (!ReferenceEquals(_session, s)) throw Expired();
                Store(fresh);
                return fresh.AccessToken;
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        private static NexusException Expired() =>
            new NexusException(HttpStatusCode.Unauthorized, "Die Anmeldung bei Nexus gilt nicht mehr. Bitte unter Einstellungen > Nexus Mods neu anmelden.");

        private async Task<NexusSession> RequestToken(Dictionary<string, string> form, NexusSession old, CancellationToken ct)
        {
            using var resp = await Http.PostAsync(_config.TokenUrl, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            // Den Inhalt nie ausgeben, er kann Token enthalten
            if (!resp.IsSuccessStatusCode) throw new NexusException(resp.StatusCode, $"Nexus hat die Anmeldung abgelehnt ({(int)resp.StatusCode}).");
            TokenReply t;
            try { t = JsonSerializer.Deserialize<TokenReply>(body); }
            catch (JsonException) { t = null; }
            if (string.IsNullOrEmpty(t?.AccessToken)) throw new NexusException(HttpStatusCode.BadGateway, "Nexus hat bei der Anmeldung unerwartet geantwortet.");
            return new NexusSession
            {
                AccessToken = t.AccessToken,
                RefreshToken = t.RefreshToken ?? old?.RefreshToken,
                ExpiresUtc = DateTime.UtcNow.AddSeconds(t.ExpiresIn > 0 ? t.ExpiresIn : 3600),
                UserName = old?.UserName,
                IsPremium = old?.IsPremium ?? false,
            };
        }

        private async Task LoadUser(NexusSession session, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _config.UserInfoUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new NexusException(resp.StatusCode, $"Nexus hat die Kontodaten nicht geliefert ({(int)resp.StatusCode}).");
            var user = JsonSerializer.Deserialize<UserInfo>(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            session.UserName = user?.Name;
            session.IsPremium = user?.Roles != null && Array.Exists(user.Roles, r => string.Equals(r, "premium", StringComparison.OrdinalIgnoreCase)
                                                                                   || string.Equals(r, "lifetimepremium", StringComparison.OrdinalIgnoreCase));
        }

        private void Store(NexusSession session)
        {
            _session = session;
            _save?.Invoke(session);
        }

        // ------------------------------------------------------------------ Hilfen

        private static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));
        internal static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string Form(Dictionary<string, string> values)
        {
            var sb = new StringBuilder();
            foreach (var kv in values) sb.Append(sb.Length > 0 ? "&" : "").Append(kv.Key).Append('=').Append(Uri.EscapeDataString(kv.Value));
            return sb.ToString();
        }

        internal static Dictionary<string, string> ParseQuery(string target)
        {
            var result = new Dictionary<string, string>();
            int i = target.IndexOf('?');
            if (i < 0) return result;
            foreach (string part in target.Substring(i + 1).Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) result[part.Substring(0, eq)] = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
            }
            return result;
        }

        private sealed class TokenReply
        {
            [JsonPropertyName("access_token")] public string AccessToken { get; set; }
            [JsonPropertyName("refresh_token")] public string RefreshToken { get; set; }
            [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
        }

        private sealed class UserInfo
        {
            [JsonPropertyName("name")] public string Name { get; set; }
            [JsonPropertyName("membership_roles")] public string[] Roles { get; set; }
        }
    }
}
