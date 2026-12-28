using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanDashboard.Services
{
    /// <summary>
    /// Read-only access to Gmail with the user's own Google Cloud OAuth client. Signing in happens
    /// in the browser; the app never sees the password. The sign-in is kept in an encrypted file.
    /// </summary>
    public static class GmailClient
    {
        public sealed class Mail
        {
            public string   Id;
            public string   From;
            public string   Subject;
            public string   Body;
            public DateTime Received;
        }

        /// <summary>The saved sign-in is no longer valid (in "Testing" mode Google ends it after 7 days).</summary>
        public sealed class SignInExpiredException : Exception
        {
            public SignInExpiredException() : base("The Gmail sign-in has expired.") { }
        }

        /// <summary><see cref="Models.TaskItem.ExternalSource"/> of tasks that came from an email.</summary>
        public const string Source   = "gmail";
        public const int    MaxMails = 100;

        /// <summary>Only emails from this domain and its subdomains (e.g. mso.hcmus.edu.vn) are read.</summary>
        public const string SenderDomain = "hcmus.edu.vn";

        private const string Scope = "https://www.googleapis.com/auth/gmail.readonly";

        private static string _authUrl   = "https://accounts.google.com/o/oauth2/v2/auth";
        private static string _tokenUrl  = "https://oauth2.googleapis.com/token";
        private static string _revokeUrl = "https://oauth2.googleapis.com/revoke";
        private static string _mailUrl   = "https://gmail.googleapis.com/gmail/v1/users/me/messages";
        private static string _path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KanbanDashboard", "gmail.key");
        private static Action<string> _openBrowser =
            url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        private static HttpClient _http;
        private static HttpClient Http => _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // ---- saved sign-in ---------------------------------------------------------------------

        private sealed class Account
        {
            public string ClientId     { get; set; }
            public string ClientSecret { get; set; }
            public string RefreshToken { get; set; }
        }

        private static Account LoadAccount()
        {
            var json = ProtectedFile.Load(_path);
            if (json == null) return null;
            try { return JsonSerializer.Deserialize<Account>(json); }
            catch (JsonException) { return null; }
        }

        private static void SaveAccount(Account account) => ProtectedFile.Save(_path, JsonSerializer.Serialize(account));

        public static bool HasClient   => LoadAccount() != null;
        public static bool IsConnected => LoadAccount()?.RefreshToken != null;

        /// <summary>Takes the client from the credentials file downloaded from Google Cloud.</summary>
        public static void ImportClient(string path)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("installed", out var client))
                    {
                        SaveAccount(new Account
                        {
                            ClientId     = client.GetProperty("client_id").GetString(),
                            ClientSecret = client.TryGetProperty("client_secret", out var secret) ? secret.GetString() : null
                        });
                        return;
                    }
                    if (doc.RootElement.TryGetProperty("web", out _))
                        throw new FormatException("This file is for a web application. In Google Cloud, create an OAuth client " +
                                                  "of type \"Desktop app\" and download its file.");
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
            throw new FormatException("This is not an OAuth credentials file from Google Cloud.");
        }

        /// <summary>Forgets the sign-in and asks Google to withdraw the access.</summary>
        public static async Task DisconnectAsync()
        {
            var token = LoadAccount()?.RefreshToken;
            ProtectedFile.Save(_path, null);
            if (token == null) return;
            using var form = Form(("token", token));
            using var response = await Http.PostAsync(_revokeUrl, form).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }

        // ---- sign-in ---------------------------------------------------------------------------

        /// <summary>
        /// Opens Google's sign-in page in the browser and waits for its answer on a port that only
        /// this PC can reach. PKCE and the state value make sure the answer belongs to this request.
        /// </summary>
        public static async Task SignInAsync(CancellationToken cancel)
        {
            var account = LoadAccount() ?? throw new InvalidOperationException("Choose the credentials file first.");
            var state     = RandomText();
            var verifier  = RandomText();
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string code, redirect;
            try
            {
                redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
                _openBrowser(_authUrl + "?" + string.Join("&", new[]
                {
                    ("client_id", account.ClientId), ("redirect_uri", redirect), ("response_type", "code"), ("scope", Scope),
                    ("state", state), ("code_challenge", challenge), ("code_challenge_method", "S256"),
                    ("access_type", "offline"), ("prompt", "consent")  // always return a refresh token
                }.Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2))));
                code = await WaitForCodeAsync(listener, state, cancel).ConfigureAwait(false);
            }
            finally
            {
                listener.Stop();
            }

            using var answer = await PostTokenAsync(account, ("grant_type", "authorization_code"), ("code", code),
                ("code_verifier", verifier), ("redirect_uri", redirect)).ConfigureAwait(false);

            // Google lets people untick individual permissions on the consent page.
            if (!Text(answer.RootElement, "scope").Split(' ').Contains(Scope))
                throw new InvalidOperationException("Permission to read Gmail was not given. Sign in again and tick the Gmail box.");
            account.RefreshToken = Text(answer.RootElement, "refresh_token");
            if (account.RefreshToken.Length == 0)
                throw new InvalidOperationException("Google did not return a lasting sign-in. Please try again.");
            SaveAccount(account);
        }

        private static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken cancel)
        {
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            using var onStop = stop.Token.Register(() => result.TrySetCanceled());

            // Browsers also open spare connections and ask for an icon, so each one is handled on its own.
            var accepting = Task.Run(async () =>
            {
                try
                {
                    while (true)
                        _ = AnswerAsync(await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            });

            try { return await result.Task.ConfigureAwait(false); }
            finally { stop.Cancel(); await accepting.ConfigureAwait(false); }

            async Task AnswerAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                        var line  = await reader.ReadLineAsync(stop.Token).ConfigureAwait(false);   // GET /?code=... HTTP/1.1
                        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token).ConfigureAwait(false))) { }

                        var target = line?.Split(' ').ElementAtOrDefault(1) ?? "";
                        int mark   = target.IndexOf('?');
                        var query  = System.Web.HttpUtility.ParseQueryString(mark < 0 ? "" : target[mark..]);
                        bool ours  = query["state"] == state;
                        bool ok    = ours && query["code"] != null;

                        var page = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Kanban</title><p style=\"font:18px sans-serif;margin:3em\">" +
                            (ok ? "Signed in. You can close this tab and go back to Kanban." : "Sign-in did not finish. Go back to Kanban and try again."));
                        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                                                           $"Content-Length: {page.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(head).ConfigureAwait(false);
                        await stream.WriteAsync(page).ConfigureAwait(false);
                        await stream.FlushAsync().ConfigureAwait(false);

                        if (ok) result.TrySetResult(query["code"]);
                        else if (ours) result.TrySetException(new InvalidOperationException(
                            query["error"] == "access_denied" ? "Google sign-in was cancelled or refused." : "Google sign-in failed: " + query["error"]));
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
                }
            }
        }

        private static async Task<JsonDocument> PostTokenAsync(Account account, params (string, string)[] fields)
        {
            using var form = Form(fields.Append(("client_id", account.ClientId)).Append(("client_secret", account.ClientSecret))
                                        .Where(f => f.Item2 != null).ToArray());
            using var response = await Http.PostAsync(_tokenUrl, form).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return JsonDocument.Parse(body);

            string error = "", detail = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                error  = Text(doc.RootElement, "error");
                detail = Text(doc.RootElement, "error_description");
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }

            if (error == "invalid_grant" && account.RefreshToken != null)
            {
                account.RefreshToken = null;  // the client is kept, so only signing in again is needed
                SaveAccount(account);
                throw new SignInExpiredException();
            }
            throw new HttpRequestException($"Google refused the sign-in ({(int)response.StatusCode} {error}). {detail}".Trim());
        }

        // ---- reading ---------------------------------------------------------------------------

        /// <summary>
        /// Emails from <see cref="SenderDomain"/> received since the given time, newest first, without spam, trash, sent mail and
        /// those in <paramref name="skipIds"/>. More is true when only the newest ones were read.
        /// </summary>
        public static async Task<(List<Mail> Mails, int Skipped, bool More)> ReadSinceAsync(DateTime since, ISet<string> skipIds)
        {
            var account = LoadAccount();
            if (account?.RefreshToken == null) throw new SignInExpiredException();
            string token;
            using (var answer = await PostTokenAsync(account, ("grant_type", "refresh_token"), ("refresh_token", account.RefreshToken)).ConfigureAwait(false))
                token = Text(answer.RootElement, "access_token");

            var ids = new List<string>();
            var search = $"after:{new DateTimeOffset(since).ToUnixTimeSeconds()} from:{SenderDomain} -in:sent -in:drafts";
            bool more;
            using (var list = await GetAsync($"{_mailUrl}?maxResults={MaxMails}&q={Uri.EscapeDataString(search)}", token).ConfigureAwait(false))
            {
                if (list.RootElement.TryGetProperty("messages", out var messages))
                    ids.AddRange(messages.EnumerateArray().Select(m => Text(m, "id")));
                more = Text(list.RootElement, "nextPageToken").Length > 0;
            }

            int total = ids.Count;
            ids.RemoveAll(skipIds.Contains);

            using var gate = new SemaphoreSlim(6);
            var mails = await Task.WhenAll(ids.Select(async id =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    using var doc = await GetAsync($"{_mailUrl}/{Uri.EscapeDataString(id)}?format=full", token).ConfigureAwait(false);
                    return ToMail(id, doc.RootElement);
                }
                finally { gate.Release(); }
            })).ConfigureAwait(false);
            return (mails.Where(m => IsFromSchool(m.From)).OrderByDescending(m => m.Received).ToList(), total - ids.Count, more);
        }

        // Gmail's from: search also matches the display name, which a sender can choose freely.
        private static bool IsFromSchool(string from)
        {
            int open = from.LastIndexOf('<');
            var address = (open < 0 ? from : from[(open + 1)..]).Trim().TrimEnd('>').Trim();
            var domain  = address[(address.LastIndexOf('@') + 1)..];
            return address.Contains('@') &&
                   (domain.Equals(SenderDomain, StringComparison.OrdinalIgnoreCase) ||
                    domain.EndsWith("." + SenderDomain, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<JsonDocument> GetAsync(string url, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new("Bearer", token);
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return JsonDocument.Parse(body);

            var detail = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                detail = Text(doc.RootElement.GetProperty("error"), "message");  // e.g. "Gmail API has not been used in project..."
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
            throw new HttpRequestException($"Gmail returned an error ({(int)response.StatusCode}). {detail}".Trim());
        }

        private static Mail ToMail(string id, JsonElement message)
        {
            var payload = message.GetProperty("payload");
            string Header(string name) =>
                payload.TryGetProperty("headers", out var headers)
                    ? headers.EnumerateArray().Where(h => Text(h, "name").Equals(name, StringComparison.OrdinalIgnoreCase))
                             .Select(h => Text(h, "value")).FirstOrDefault() ?? ""
                    : "";

            string plain = "", html = "";
            Collect(payload);
            // Some senders leave the plain version empty or put only "view in browser" in it.
            var fromHtml = HtmlToText(html);
            var body = plain.Trim().Length >= Math.Min(200, fromHtml.Length) ? plain : fromHtml;
            if (body.Trim().Length == 0) body = WebUtility.HtmlDecode(Text(message, "snippet"));

            return new Mail
            {
                Id       = id,
                From     = Header("From"),
                Subject  = Header("Subject"),
                Received = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(Text(message, "internalDate"))).LocalDateTime,
                Body     = Regex.Replace(Regex.Replace(body.ReplaceLineEndings("\n"), @"[^\S\n]+", " "), @"\s*\n\s*", "\n").Trim()
            };

            void Collect(JsonElement part)
            {
                if (part.TryGetProperty("parts", out var parts))
                    foreach (var child in parts.EnumerateArray()) Collect(child);
                if (Text(part, "filename").Length > 0 || !part.TryGetProperty("body", out var content)) return;
                var data = Text(content, "data");
                if (data.Length == 0) return;
                if (Text(part, "mimeType") == "text/plain") plain += Decode(data) + "\n";
                else if (Text(part, "mimeType") == "text/html") html += Decode(data) + "\n";
            }
        }

        private static string HtmlToText(string html)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.Singleline;
            html = Regex.Replace(html, @"<!--.*?-->|<(style|script|head|title)\b.*?</\1\s*>", " ", options);
            html = Regex.Replace(html, @"\s+", " ");
            html = Regex.Replace(html, @"<(br|/p|/div|/tr|/li|/h[1-6])\b[^>]*>", "\n", options);
            return WebUtility.HtmlDecode(Regex.Replace(html, @"<[^>]+>", " ")).Trim();
        }

        // ---- helpers ---------------------------------------------------------------------------

        private static string Decode(string base64Url)
        {
            var text = base64Url.TrimEnd('=').Replace('-', '+').Replace('_', '/');
            return Encoding.UTF8.GetString(Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '=')));
        }

        private static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static FormUrlEncodedContent Form(params (string, string)[] fields) =>
            new(fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2)));

        private static string Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";
    }
}
