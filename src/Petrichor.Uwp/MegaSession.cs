using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Petrichor.Core.Mega;
using Windows.Security.Authentication.Web;
using Windows.Security.Credentials;

namespace Petrichor.Uwp
{
    /// <summary>OAuth/PKCE and public Mega protocol transport for Petrichor.</summary>
    public sealed class MegaSession
    {
        private const string TokenResource = "Petrichor.Mega.Token";
        private const string PendingResource = "Petrichor.Mega.Pending";
        private const string VaultAccount = "current";
        private readonly HttpClient _http = new HttpClient();
        private readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);
        private TokenRecord _token;

        public MegaSession(MegaIntegrationOptions options)
        {
            Options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public MegaIntegrationOptions Options { get; }

        private string Authority => MegaPetrichorAdapter.MigrateLegacyApiBaseUrl(Options.ApiBaseUrl)?.TrimEnd('/') + "|" + Options.AppId;

        public bool IsSignedIn => _token != null && _token.Authority == Authority;

        public async Task<bool> RestoreAsync()
        {
            if (MegaPetrichorAdapter.IsLegacyEndpoint(Options.ApiBaseUrl))
            {
                Options.ApiBaseUrl = MegaPetrichorAdapter.DefaultProductionApiBaseUrl;
            }
            if (!Options.Enabled || string.IsNullOrWhiteSpace(Options.ApiBaseUrl)) return false;
            EnsureConfigured();
            _token = ReadVault<TokenRecord>(TokenResource);
            if (_token != null && !string.Equals(_token.Authority, Authority, StringComparison.Ordinal))
            {
                var migrated = MigrateLegacyAuthority(_token.Authority);
                if (string.Equals(migrated, Authority, StringComparison.Ordinal))
                {
                    _token.Authority = Authority;
                    WriteVault(TokenResource, _token);
                }
            }
            if (!IsSignedIn) { _token = null; return false; }
            try
            {
                await GetAccessTokenAsync().ConfigureAwait(false);
                return true;
            }
            catch (MegaApiException ex) when (ex.StatusCode == 400 || ex.StatusCode == 401)
            {
                _token = null;
                RemoveVault(TokenResource);
                return false;
            }
        }

        public async Task SignInAsync(Func<Uri, Uri, Task<Uri>> authorizeInApp = null)
        {
            EnsureConfigured();
            var authority = Authority;
            var verifier = Base64Url(RandomBytes(32));
            var state = Base64Url(RandomBytes(32));
            var challenge = Base64Url(SHA256.Create().ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var scopes = Options.Scopes == null || Options.Scopes.Length == 0
                ? "profile.read activity.write content.share offline_access"
                : string.Join(" ", Options.Scopes);
            var authorize = Options.ApiBaseUrl.TrimEnd('/') + "/api/v2/oauth/authorize" +
                "?response_type=code" +
                "&client_id=" + Uri.EscapeDataString(Options.AppId) +
                "&redirect_uri=" + Uri.EscapeDataString(Options.RedirectUri) +
                "&state=" + Uri.EscapeDataString(state) +
                "&code_challenge=" + Uri.EscapeDataString(challenge) +
                "&code_challenge_method=S256" +
                "&scope=" + Uri.EscapeDataString(scopes);

            WriteVault(PendingResource, new PendingRecord { State = state, Verifier = verifier });
            Uri callback;
            try
            {
                var start = new Uri(authorize);
                var redirect = new Uri(Options.RedirectUri);
                if (authorizeInApp != null)
                {
                    callback = await authorizeInApp(start, redirect).ConfigureAwait(false);
                }
                else
                {
                    var result = await WebAuthenticationBroker.AuthenticateAsync(
                        WebAuthenticationOptions.None, start, redirect).AsTask().ConfigureAwait(false);
                    if (result.ResponseStatus != WebAuthenticationStatus.Success)
                        throw new MegaApiException(401, "OAUTH_CANCELLED", "Mega sign-in was cancelled.");
                    callback = new Uri(result.ResponseData);
                }
            }
            finally
            {
                RemoveVault(PendingResource);
            }

            if (authority != Authority || callback.AbsoluteUri.Split('?')[0] != Options.RedirectUri || callback.Fragment.Length != 0)
                throw new MegaApiException(400, "INVALID_REDIRECT", "Unexpected Mega callback.");
            var query = ParseQuery(callback.Query);
            if (!query.TryGetValue("state", out var returnedState) || returnedState != state)
            {
                throw new MegaApiException(400, "OAUTH_STATE_MISMATCH", "Mega sign-in state validation failed.");
            }

            if (!query.TryGetValue("code", out var code))
            {
                throw new MegaApiException(400, "OAUTH_CODE_MISSING", "Mega sign-in did not return an authorization code.");
            }

            var issued = await ExchangeCodeAsync(code, verifier, CancellationToken.None).ConfigureAwait(false);
            issued.Authority = authority;
            _token = issued;
            WriteVault(TokenResource, _token);
        }

        public async Task SignOutAsync()
        {
            await _refreshGate.WaitAsync().ConfigureAwait(false);
            var token = IsSignedIn ? _token : null;
            try
            {
                if (token != null && !string.IsNullOrWhiteSpace(token.AccessToken))
                {
                    await PostOAuthAsync("/api/v2/oauth/revoke", new Dictionary<string, string>
                    {
                        ["client_id"] = Options.AppId,
                        ["token"] = token.AccessToken,
                        ["token_type_hint"] = "access_token"
                    }, CancellationToken.None).ConfigureAwait(false);
                }
            }
            finally
            {
                _token = null;
                _refreshGate.Release();
                RemoveVault(TokenResource);
            }
        }

        public async Task<string> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureConfigured();
            if (_token == null)
            {
                _token = ReadVault<TokenRecord>(TokenResource);
            }

            if (!IsSignedIn)
            {
                throw new MegaApiException(401, "NOT_AUTHENTICATED", "Sign in to Mega first.");
            }

            if (!forceRefresh && _token.ExpiresAtUtc > DateTimeOffset.UtcNow.AddSeconds(30))
            {
                return _token.AccessToken;
            }

            await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!IsSignedIn) throw new MegaApiException(401, "NOT_AUTHENTICATED", "Sign in again.");
                if (forceRefresh || _token.ExpiresAtUtc <= DateTimeOffset.UtcNow.AddSeconds(30))
                {
                    _token = await RefreshAsync(_token, cancellationToken).ConfigureAwait(false);
                    WriteVault(TokenResource, _token);
                }

                return _token.AccessToken;
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        private async Task<TokenRecord> ExchangeCodeAsync(string code, string verifier, CancellationToken cancellationToken)
        {
            var response = await PostOAuthAsync("/api/v2/oauth/token", new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = Options.RedirectUri,
                ["client_id"] = Options.AppId,
                ["code_verifier"] = verifier
            }, cancellationToken).ConfigureAwait(false);
            return ParseToken(response);
        }

        private async Task<TokenRecord> RefreshAsync(TokenRecord token, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                throw new MegaApiException(401, "NO_REFRESH_TOKEN", "Mega sign-in expired.");
            }

            var response = await PostOAuthAsync("/api/v2/oauth/token", new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = token.RefreshToken,
                ["client_id"] = Options.AppId
            }, cancellationToken).ConfigureAwait(false);
            var refreshed = ParseToken(response);
            refreshed.Authority = token.Authority;
            if (string.IsNullOrWhiteSpace(refreshed.RefreshToken))
            {
                refreshed.RefreshToken = token.RefreshToken;
            }
            return refreshed;
        }

        private static TokenRecord ParseToken(string json)
        {
            var value = JObject.Parse(json);
            var expires = (int?)value["expires_in"] ?? 3600;
            return new TokenRecord
            {
                AccessToken = (string)value["access_token"],
                RefreshToken = (string)value["refresh_token"],
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expires)
            };
        }

        public async Task<T> SendAsync<T>(string method, string path, object body, CancellationToken cancellationToken)
        {
            var json = body == null ? null : JsonConvert.SerializeObject(body);
            var response = await SendRawAsync(method, path, json, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(response) ? default(T) : JsonConvert.DeserializeObject<T>(response);
        }

        public async Task<string> SendRawAsync(string method, string path, string json, CancellationToken cancellationToken)
        {
            EnsureConfigured();
            var authority = Authority;
            var endpoint = Options.ApiBaseUrl.TrimEnd('/') + path;
            for (var attempt = 0; ; attempt++)
            {
                var token = await GetAccessTokenAsync(attempt != 0, cancellationToken).ConfigureAwait(false);
                if (Authority != authority || !IsSignedIn)
                    throw new MegaApiException(401, "ACCOUNT_CHANGED", "Mega configuration changed.");
                using (var request = new HttpRequestMessage(new HttpMethod(method), endpoint))
                {
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        if (attempt == 0 && response.StatusCode == System.Net.HttpStatusCode.Unauthorized) continue;
                        return await ReadResponseAsync(response).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task<string> PostOAuthAsync(string path, Dictionary<string, string> form, CancellationToken cancellationToken)
        {
            EnsureConfigured();
            using (var content = new StringContent(JsonConvert.SerializeObject(form), Encoding.UTF8, "application/json"))
            using (var response = await _http.PostAsync(Options.ApiBaseUrl.TrimEnd('/') + path, content, cancellationToken).ConfigureAwait(false))
            {
                return await ReadResponseAsync(response).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadResponseAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return body;
            }

            var code = "HTTP_" + (int)response.StatusCode;
            var message = "The Mega API rejected the request.";
            try
            {
                var json = JObject.Parse(body);
                code = (string)json["code"] ?? (string)json["error"] ?? code;
                message = (string)json["detail"] ?? (string)json["title"] ?? message;
            }
            catch (JsonReaderException)
            {
            }

            throw new MegaApiException((int)response.StatusCode, code, message);
        }

        private void EnsureConfigured()
        {
            if (string.IsNullOrWhiteSpace(Options.ApiBaseUrl) ||
                !Uri.TryCreate(Options.ApiBaseUrl, UriKind.Absolute, out var uri) ||
                uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsolutePath != "/" ||
                (uri.Scheme != "https" && !(Options.AllowInsecureTransport && uri.IsLoopback && uri.Scheme == "http")))
            {
                throw new MegaApiException(400, "MEGA_CONFIG_INVALID", "Configure an explicit Mega API base URL.");
            }

            if (string.IsNullOrWhiteSpace(Options.AppId) || string.IsNullOrWhiteSpace(Options.RedirectUri))
            {
                throw new MegaApiException(400, "MEGA_CONFIG_INVALID", "Configure the Mega app id and redirect URI.");
            }
        }

        private static byte[] RandomBytes(int length)
        {
            var buffer = Windows.Security.Cryptography.CryptographicBuffer.GenerateRandom((uint)length);
            byte[] bytes;
            Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(buffer, out bytes);
            return bytes;
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in query.TrimStart('?').Split('&'))
            {
                if (part.Length == 0) continue;
                var separator = part.IndexOf('=');
                var key = separator < 0 ? part : part.Substring(0, separator);
                var value = separator < 0 ? string.Empty : part.Substring(separator + 1);
                result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
            }
            return result;
        }

        private static T ReadVault<T>(string resource) where T : class
        {
            try
            {
                var vault = new PasswordVault();
                var credential = vault.Retrieve(resource, VaultAccount);
                credential.RetrievePassword();
                return JsonConvert.DeserializeObject<T>(credential.Password);
            }
            catch (Exception exception) when ((uint)exception.HResult == 0x80070490 || (uint)exception.HResult == 0x80070525)
            {
                return null;
            }
        }

        private static void WriteVault<T>(string resource, T value)
        {
            var vault = new PasswordVault();
            RemoveVault(resource);
            vault.Add(new PasswordCredential(resource, VaultAccount, JsonConvert.SerializeObject(value)));
        }

        private static void RemoveVault(string resource)
        {
            try
            {
                var vault = new PasswordVault();
                vault.Remove(vault.Retrieve(resource, VaultAccount));
            }
            catch (Exception exception) when ((uint)exception.HResult == 0x80070490 || (uint)exception.HResult == 0x80070525)
            {
            }
        }

        private static string MigrateLegacyAuthority(string tokenAuthority)
        {
            if (string.IsNullOrEmpty(tokenAuthority)) return tokenAuthority;
            var sep = tokenAuthority.IndexOf('|');
            if (sep <= 0) return tokenAuthority;
            var origin = tokenAuthority.Substring(0, sep);
            var appId = tokenAuthority.Substring(sep + 1);
            return MegaPetrichorAdapter.MigrateLegacyApiBaseUrl(origin) + "|" + appId;
        }

        private sealed class TokenRecord
        {
            public string Authority { get; set; }
            public string AccessToken { get; set; }
            public string RefreshToken { get; set; }
            public DateTimeOffset ExpiresAtUtc { get; set; }
        }

        private sealed class PendingRecord
        {
            public string State { get; set; }
            public string Verifier { get; set; }
        }
    }

    public sealed class MegaApiException : Exception
    {
        public MegaApiException(int statusCode, string code, string message) : base(message)
        {
            StatusCode = statusCode;
            Code = code;
        }

        public int StatusCode { get; }
        public string Code { get; }
    }
}
