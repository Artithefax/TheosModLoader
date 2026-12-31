using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Prüft die Nexus-Anmeldung gegen einen nachgebauten Server auf diesem Rechner: TheosModLoader --test-auth</summary>
    internal static class AuthTest
    {
        private static int _failed;

        public static int Run()
        {
            try { RunAll().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
            Console.WriteLine(_failed == 0 ? "auth ok" : $"auth: {_failed} Fehler");
            return _failed == 0 ? 0 : 1;
        }

        private static void Check(string name, bool ok)
        {
            Console.WriteLine((ok ? "ok      " : "FEHLER  ") + name);
            if (!ok) _failed++;
        }

        private static async Task<string> Error(Func<Task> action)
        {
            try { await action(); return null; }
            catch (NexusException ex) { return ex.Message; }
        }

        private static async Task RunAll()
        {
            // Beispiel aus RFC 7636, Anhang B
            Check("PKCE-Challenge nach RFC 7636", NexusAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");

            using var server = new FakeNexus();
            using var api = new HttpClient();
            using var browser = new HttpClient();
            var config = new NexusOAuthConfig { ClientId = "test", AuthorizeUrl = server.Url + "/authorize", TokenUrl = server.Url + "/token", UserInfoUrl = server.Url + "/userinfo", SignInTimeout = TimeSpan.FromSeconds(5) };
            NexusSession saved = null;
            var auth = new NexusAuth(null, s => saved = s, config);

            Dictionary<string, string> sent = null;
            string wrongState = null, page = null;
            await auth.SignIn(url => _ = Task.Run(async () =>
            {
                sent = NexusAuth.ParseQuery(url);
                server.Challenge = sent["code_challenge"];
                server.Redirect = sent["redirect_uri"];
                using var idle = new TcpClient();
                await idle.ConnectAsync(IPAddress.Loopback, new Uri(sent["redirect_uri"]).Port);
                using var bad = await browser.GetAsync(sent["redirect_uri"] + "/?code=boese&state=falsch");
                wrongState = ((int)bad.StatusCode).ToString();
                page = await browser.GetStringAsync(sent["redirect_uri"] + "/?code=richtig&state=" + sent["state"]);
            }));
            for (int i = 0; i < 20 && page == null; i++) await Task.Delay(50);
            Check("Anfrage mit S256, state und ohne Geheimnis", sent["code_challenge_method"] == "S256" && sent["state"].Length >= 43 && !sent.ContainsKey("client_secret"));
            Check("Rücksprung nur auf 127.0.0.1", sent["redirect_uri"].StartsWith("http://127.0.0.1:"));
            Check("Falscher state wird ignoriert", wrongState == "404");
            Check("Browser zeigt Bestätigung", page?.Contains("Angemeldet") == true);
            Check("Angemeldet mit Name und Premium", saved?.UserName == "Tester" && saved.IsPremium && auth.SignedIn);

            async Task<HttpStatusCode> Call()
            {
                using var r = await auth.Send(api, () => new HttpRequestMessage(HttpMethod.Get, server.Url + "/api"), CancellationToken.None);
                return r.StatusCode;
            }
            Check("Zugriff mit Bearer-Token", await Call() == HttpStatusCode.OK && server.Refreshes == 0);

            saved.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            var codes = await Task.WhenAll(Call(), Call(), Call(), Call());
            Check("Abgelaufen: parallel, aber nur einmal erneuert", codes.All(c => c == HttpStatusCode.OK) && server.Refreshes == 1);
            Check("Neues Refresh-Token übernommen, Name bleibt", saved.RefreshToken == server.Refresh && saved.UserName == "Tester");

            server.Access = "serverseitig-ungueltig";
            Check("Abgelehntes Token wird einmal erneuert", await Call() == HttpStatusCode.OK && server.Refreshes == 2);

            var settings = new Settings();
            settings.SaveNexusSession(saved);
            var back = settings.LoadNexusSession();
            Check("Speichern und Laden der Anmeldung", back?.RefreshToken == saved.RefreshToken && back.IsPremium);
            if (OperatingSystem.IsWindows()) Check("Mit DPAPI verschlüsselt", settings.NexusSessionProtected.StartsWith("dpapi:"));

            server.TokenStatus = 503;
            saved.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            await Error(Call);
            Check("Serverfehler meldet nicht ab", auth.SignedIn);
            server.TokenStatus = 400;
            string msg = await Error(Call);
            Check("Widerrufen: abgemeldet mit Hinweis", !auth.SignedIn && saved == null && msg?.Contains("neu anmelden") == true);
            int before = server.ApiCalls;
            Check("Ohne Anmeldung keine Anfrage", await Error(Call) != null && server.ApiCalls == before);

            server.TokenStatus = 200;
            msg = await Error(() => auth.SignIn(url => _ = Task.Run(() =>
            {
                var q = NexusAuth.ParseQuery(url);
                return browser.GetAsync(q["redirect_uri"] + "/?error=access_denied&state=" + q["state"]);
            })));
            Check("Ablehnen im Browser", msg?.Contains("abgelehnt") == true && !auth.SignedIn);

            var hasty = new NexusAuth(null, null, new NexusOAuthConfig { ClientId = "test", AuthorizeUrl = server.Url, SignInTimeout = TimeSpan.FromMilliseconds(200) });
            msg = await Error(() => hasty.SignIn(_ => { }));
            Check("Zeitlimit", msg?.Contains("nicht abgeschlossen") == true);
        }

        private sealed class FakeNexus : IDisposable
        {
            private readonly HttpListener _http = new HttpListener();
            public readonly string Url;
            public string Challenge, Redirect, Access = "a0", Refresh = "r0";
            public int TokenStatus = 200;
            public int Refreshes, ApiCalls;

            public FakeNexus()
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _http.Prefixes.Add(Url + "/");
                _http.Start();
                _ = Loop();
            }

            private async Task Loop()
            {
                try
                {
                    while (true)
                    {
                        var c = await _http.GetContextAsync();
                        var (status, body) = Answer(c.Request);
                        c.Response.StatusCode = status;
                        using (var w = new StreamWriter(c.Response.OutputStream)) w.Write(body);
                    }
                }
                catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException) { }
            }

            private (int, string) Answer(HttpListenerRequest r)
            {
                bool bearer = r.Headers["Authorization"] == "Bearer " + Access;
                switch (r.Url.AbsolutePath)
                {
                    case "/token":
                        if (TokenStatus != 200) return (TokenStatus, "{\"error\":\"invalid_grant\"}");
                        using (var reader = new StreamReader(r.InputStream))
                        {
                            var f = NexusAuth.ParseQuery("?" + reader.ReadToEnd());
                            bool ok = f["client_id"] == "test" && (f["grant_type"] == "authorization_code"
                                ? f["code"] == "richtig" && f["redirect_uri"] == Redirect && NexusAuth.Challenge(f["code_verifier"]) == Challenge
                                : f["grant_type"] == "refresh_token" && f["refresh_token"] == Refresh);
                            if (!ok) return (400, "{}");
                            if (f["grant_type"] == "refresh_token") Refreshes++;
                            Access = "a" + Guid.NewGuid().ToString("N");
                            Refresh = "r" + Guid.NewGuid().ToString("N");
                            return (200, $"{{\"access_token\":\"{Access}\",\"refresh_token\":\"{Refresh}\",\"expires_in\":3600,\"token_type\":\"Bearer\"}}");
                        }
                    case "/userinfo": return bearer ? (200, "{\"sub\":\"1\",\"name\":\"Tester\",\"membership_roles\":[\"member\",\"premium\"]}") : (401, "{}");
                    case "/api": ApiCalls++; return bearer ? (200, "{}") : (401, "{}");
                    default: return (404, "{}");
                }
            }

            public void Dispose() => _http.Close();
        }
    }
}
