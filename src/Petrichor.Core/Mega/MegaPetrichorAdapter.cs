using System;

namespace Petrichor.Core.Mega
{
    public sealed class MegaIntegrationOptions
    {
        public bool ShareActivity { get; set; }
        public bool Enabled { get; set; }
        public string ApiBaseUrl { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string AppId { get; set; } = string.Empty;
        public string RedirectUri { get; set; } = "petrichor://auth/callback";
        public bool AllowInsecureTransport { get; set; }
        public string[] Scopes { get; set; } = { "profile.read", "activity.write", "content.share", "offline_access" };
    }

    /// <summary>Builds only user-authorized, non-sensitive Petrichor integration payloads.</summary>
    public sealed class MegaPetrichorAdapter
    {
        public const string DefaultProductionApiBaseUrl = "https://api.mobilecore.win";
        public const string LegacyTestApiBaseUrl = "https://103.236.91.136:6680";
        public const string DefaultProductionAppId = "app-7e9847e9ec7080a7";

        private readonly MegaIntegrationOptions _options;

        public MegaPetrichorAdapter(MegaIntegrationOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public static bool IsLegacyEndpoint(string address)
        {
            var trimmed = (address ?? string.Empty).Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed) || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                return false;
            }

            return string.Equals(uri.Host, "103.236.91.136", StringComparison.OrdinalIgnoreCase) &&
                   uri.Port == 6680;
        }

        public static string MigrateLegacyApiBaseUrl(string address)
        {
            var trimmed = (address ?? string.Empty).Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed))
            {
                return string.Empty;
            }

            return IsLegacyEndpoint(trimmed) ? DefaultProductionApiBaseUrl : trimmed;
        }

        public bool CanCreatePayload => _options.Enabled && !string.IsNullOrWhiteSpace(_options.AppId);

        public bool CanShare => CanCreatePayload && !string.IsNullOrWhiteSpace(_options.AccessToken);

        public object CreateTrackRegistration(
            string trackId,
            string title,
            string artist,
            string album,
            long durationMs,
            string artworkUrl = null)
        {
            EnsureEnabled();
            return new
            {
                content_ref = new { app_id = _options.AppId, content_type_id = "petrichor.track", provider_content_id = trackId },
                card_type_id = "petrichor.track",
                payload = new
                {
                    track_id = trackId,
                    title,
                    artist,
                    album,
                    duration_ms = durationMs,
                    artwork_url = PublicArtwork(artworkUrl)
                },
                fallback_title = title,
                fallback_url = (string)null,
                actions = new[] { new { action_id = "open_track", label = "在雨声中打开", uri = "petrichor://track/" + Uri.EscapeDataString(trackId), requires_installed_app = true } },
                audience = "self"
            };
        }

        public object CreateAlbumRegistration(long albumId, string title, string artist, string artworkUrl = null)
        {
            EnsureEnabled();
            var id = albumId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new
            {
                content_ref = new { app_id = _options.AppId, content_type_id = "petrichor.album", provider_content_id = id },
                card_type_id = "petrichor.album",
                payload = new { album_id = id, title, artist, artwork_url = PublicArtwork(artworkUrl) },
                fallback_title = title,
                fallback_url = (string)null,
                actions = new[] { new { action_id = "open_album", label = "在雨声中打开", uri = CreateContentDeepLink("album", id), requires_installed_app = true } },
                audience = "self"
            };
        }

        public object CreatePlaylistRegistration(long playlistId, string title, string creator, int trackCount, string artworkUrl = null)
        {
            EnsureEnabled();
            var id = playlistId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new
            {
                content_ref = new { app_id = _options.AppId, content_type_id = "petrichor.playlist", provider_content_id = id },
                card_type_id = "petrichor.playlist",
                payload = new { playlist_id = id, title, creator, track_count = trackCount, artwork_url = PublicArtwork(artworkUrl) },
                fallback_title = title,
                fallback_url = (string)null,
                actions = new[] { new { action_id = "open_playlist", label = "在雨声中打开", uri = CreateContentDeepLink("playlist", id), requires_installed_app = true } },
                audience = "self"
            };
        }

        public object CreatePlaybackActivity(string trackId, string title, string state = "playing", string clientActivityId = null)
        {
            EnsureEnabled();
            return new
            {
                activity_type_id = "petrichor.playback.started",
                client_activity_id = clientActivityId ?? Guid.NewGuid().ToString("N"),
                content_ref = new { app_id = _options.AppId, content_type_id = "petrichor.track", provider_content_id = trackId },
                started_at = DateTimeOffset.UtcNow,
                payload = new { title, state },
                device_id = (string)null
            };
        }

        public static bool TryParseContentLink(Uri uri, out long id)
        {
            id = 0;
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != "petrichor" ||
                (uri.Host != "track" && uri.Host != "album" && uri.Host != "playlist")) return false;
            var path = uri.AbsolutePath;
            return path.Length > 1 && long.TryParse(path.Substring(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out id) && id > 0 &&
                uri.OriginalString == "petrichor://" + uri.Host + "/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string PublicArtwork(string input)
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "https" && uri.Scheme != "http") || !uri.IsDefaultPort ||
                !uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase) ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
            return "https://" + uri.Host + uri.AbsolutePath;
        }

        public string CreateTrackDeepLink(string trackId) => CreateContentDeepLink("track", trackId);

        public string CreateContentDeepLink(string contentType, string providerId)
        {
            if (contentType != "track" && contentType != "album" && contentType != "playlist")
            {
                throw new ArgumentException("Unsupported Petrichor content type.", nameof(contentType));
            }

            return "petrichor://" + contentType + "/" + Uri.EscapeDataString(providerId);
        }

        private void EnsureEnabled()
        {
            if (!CanCreatePayload)
            {
                throw new InvalidOperationException("Mega integration is disabled or the app id is not configured.");
            }
        }
    }
}
