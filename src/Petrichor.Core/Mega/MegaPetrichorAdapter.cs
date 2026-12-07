using System;

namespace Petrichor.Core.Mega
{
    public sealed class MegaIntegrationOptions
    {
        public bool Enabled { get; set; }
        public string ApiBaseUrl { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string AppId { get; set; } = string.Empty;
    }

    /// <summary>Builds only user-authorized, non-sensitive Petrichor integration payloads.</summary>
    public sealed class MegaPetrichorAdapter
    {
        private readonly MegaIntegrationOptions _options;

        public MegaPetrichorAdapter(MegaIntegrationOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public bool CanShare => _options.Enabled &&
            !string.IsNullOrWhiteSpace(_options.AccessToken) &&
            !string.IsNullOrWhiteSpace(_options.AppId);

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
                    artwork_url = artworkUrl
                },
                fallback_title = title,
                fallback_url = (string)null,
                actions = new[] { new { action_id = "open_track", label = "Open in Petrichor", uri = "petrichor://track/" + Uri.EscapeDataString(trackId), requires_installed_app = true } },
                audience = "self"
            };
        }

        public object CreatePlaybackActivity(string trackId, string title)
        {
            EnsureEnabled();
            return new
            {
                activity_type_id = "petrichor.playback.started",
                client_activity_id = Guid.NewGuid().ToString("N"),
                content_ref = new { app_id = _options.AppId, content_type_id = "petrichor.track", provider_content_id = trackId },
                started_at = DateTimeOffset.UtcNow,
                payload = new { title },
                device_id = (string)null
            };
        }

        public string CreateTrackDeepLink(string trackId)
        {
            return "petrichor://track/" + Uri.EscapeDataString(trackId);
        }

        private void EnsureEnabled()
        {
            if (!CanShare)
            {
                throw new InvalidOperationException("Mega integration is disabled or not authenticated.");
            }
        }
    }
}
