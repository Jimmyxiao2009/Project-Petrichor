using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Petrichor.Core;
using Petrichor.Core.Mega;
using Windows.System.Threading;

namespace Petrichor.Uwp
{
    /// <summary>Connects the real Petrichor player lifecycle to Mega Activity and Share.</summary>
    public sealed class MegaPlaybackIntegration : IDisposable
    {
        private readonly MegaSession _session;
        private readonly MegaPetrichorAdapter _adapter;
        private readonly PlaybackService _playback;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private ThreadPoolTimer _heartbeat;
        private Guid? _activityId;
        private string _clientActivityId;
        private bool _disposed;

        public MegaPlaybackIntegration(MegaSession session, MegaIntegrationOptions options, PlaybackService playback)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _adapter = new MegaPetrichorAdapter(options ?? throw new ArgumentNullException(nameof(options)));
            _playback = playback ?? throw new ArgumentNullException(nameof(playback));
            _playback.TrackChanged += OnTrackChanged;
            _playback.Player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        }

        public event EventHandler<MegaIntegrationErrorEventArgs> Error;

        public bool Enabled => _adapter.CanCreatePayload && _session.IsSignedIn;

        private async void OnTrackChanged(object sender, EventArgs args)
        {
            try
            {
                await HandleTrackChangedAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Error?.Invoke(this, new MegaIntegrationErrorEventArgs(exception));
            }
        }

        private async void OnPlaybackStateChanged(Windows.Media.Playback.MediaPlaybackSession sender, object args)
        {
            try
            {
                if (sender.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
                {
                    if (_activityId == null)
                    {
                        await HandleTrackChangedAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await ResumeAsync().ConfigureAwait(false);
                    }
                }
                else if (sender.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused)
                {
                    await PauseAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                Error?.Invoke(this, new MegaIntegrationErrorEventArgs(exception));
            }
        }

        public async Task HandleTrackChangedAsync()
        {
            if (!Enabled)
            {
                return;
            }

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopCoreAsync().ConfigureAwait(false);
                var track = _playback.Queue.Current;
                if (track == null || track.Id <= 0)
                {
                    return;
                }

                var trackId = track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var registration = JObject.FromObject(_adapter.CreateTrackRegistration(
                    trackId,
                    track.Name,
                    track.ArtistText,
                    track.Album.Name,
                    track.DurationMs,
                    track.Album.CoverUrl));
                await _session.SendAsync<JObject>("PUT", "/api/v2/content", registration, CancellationToken.None).ConfigureAwait(false);

                var state = _playback.Player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing
                    ? "playing"
                    : "paused";
                var activity = JObject.FromObject(_adapter.CreatePlaybackActivity(trackId, track.Name, state));
                _clientActivityId = (string)activity["client_activity_id"];
                var response = await _session.SendAsync<JObject>("POST", "/api/v2/activities/live", activity, CancellationToken.None).ConfigureAwait(false);
                _activityId = (Guid?)response?["activity_id"];
                if (state == "playing")
                {
                    StartHeartbeat();
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task PauseAsync()
        {
            if (!Enabled || _activityId == null)
            {
                return;
            }

            StopHeartbeat();
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await UpdateStateAsync("paused").ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task ResumeAsync()
        {
            if (!Enabled)
            {
                return;
            }

            if (_activityId == null)
            {
                await HandleTrackChangedAsync().ConfigureAwait(false);
                return;
            }

            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await UpdateStateAsync("playing").ConfigureAwait(false);
                StartHeartbeat();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task StopAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<MegaShareResult> ShareTrackAsync(Track track)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            var trackId = track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var registration = _adapter.CreateTrackRegistration(
                trackId,
                track.Name,
                track.ArtistText,
                track.Album.Name,
                track.DurationMs,
                track.Album.CoverUrl);
            return await ShareContentAsync(registration, track.Name, _adapter.CreateTrackDeepLink(trackId)).ConfigureAwait(false);
        }

        public async Task<MegaShareResult> ShareAlbumAsync(AlbumDetails album)
        {
            if (album?.Album == null) throw new ArgumentNullException(nameof(album));
            var artist = string.Join(" / ", album.Artists.Select(item => item.Name));
            var registration = _adapter.CreateAlbumRegistration(album.Album.Id, album.Album.Name, artist, album.Album.CoverUrl);
            return await ShareContentAsync(registration, album.Album.Name, _adapter.CreateContentDeepLink("album", album.Album.Id.ToString())).ConfigureAwait(false);
        }

        public async Task<MegaShareResult> SharePlaylistAsync(Playlist playlist)
        {
            if (playlist == null) throw new ArgumentNullException(nameof(playlist));
            var registration = _adapter.CreatePlaylistRegistration(
                playlist.Id,
                playlist.Name,
                playlist.Creator?.Nickname ?? "Petrichor",
                playlist.TrackCount,
                playlist.CoverUrl);
            return await ShareContentAsync(registration, playlist.Name, _adapter.CreateContentDeepLink("playlist", playlist.Id.ToString())).ConfigureAwait(false);
        }

        private async Task<MegaShareResult> ShareContentAsync(object registration, string title, string deepLink)
        {
            if (!Enabled)
            {
                throw new MegaApiException(401, "NOT_AUTHENTICATED", "Enable Mega and sign in before sharing.");
            }

            var payload = JObject.FromObject(registration);
            payload["audience"] = "public";
            await _session.SendAsync<JObject>("PUT", "/api/v2/content", payload, CancellationToken.None).ConfigureAwait(false);
            var share = new JObject
            {
                ["content_ref"] = payload["content_ref"],
                ["card_type_id"] = (string)payload["card_type_id"],
                ["channel"] = "system",
                ["audience"] = "public",
                ["actions"] = payload["actions"]
            };
            var response = await _session.SendAsync<JObject>("POST", "/api/v2/shares", share, CancellationToken.None).ConfigureAwait(false);
            return new MegaShareResult
            {
                ShareRef = (string)response?["share_ref"],
                Title = title,
                DeepLink = deepLink
            };
        }

        private async Task UpdateStateAsync(string state)
        {
            if (_activityId == null) return;
            var body = new JObject
            {
                ["state"] = state,
                ["occurred_at"] = DateTimeOffset.UtcNow,
                ["payload"] = new JObject { ["state"] = state }
            };
            await _session.SendAsync<JObject>(
                "PATCH",
                "/api/v2/activities/live/" + _activityId.Value.ToString("D"),
                body,
                CancellationToken.None).ConfigureAwait(false);
        }

        private async Task StopCoreAsync()
        {
            StopHeartbeat();
            if (_activityId != null)
            {
                try
                {
                    await _session.SendRawAsync("DELETE", "/api/v2/activities/live/" + _activityId.Value.ToString("D"), null, CancellationToken.None).ConfigureAwait(false);
                }
                catch (MegaApiException exception) when (exception.StatusCode == 404)
                {
                }
            }

            _activityId = null;
            _clientActivityId = null;
        }

        private void StartHeartbeat()
        {
            StopHeartbeat();
            if (_disposed || _activityId == null) return;
            _heartbeat = ThreadPoolTimer.CreatePeriodicTimer(OnHeartbeat, TimeSpan.FromSeconds(30));
        }

        private void StopHeartbeat()
        {
            _heartbeat?.Cancel();
            _heartbeat = null;
        }

        private async void OnHeartbeat(ThreadPoolTimer timer)
        {
            if (!Enabled || _activityId == null) return;
            try
            {
                var body = new JObject { ["payload"] = new JObject { ["state"] = "playing" } };
                await _session.SendAsync<JObject>(
                    "POST",
                    "/api/v2/activities/live/" + _activityId.Value.ToString("D") + "/heartbeat",
                    body,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Error?.Invoke(this, new MegaIntegrationErrorEventArgs(exception));
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _playback.TrackChanged -= OnTrackChanged;
            _playback.Player.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
            StopHeartbeat();
        }
    }

    public sealed class MegaIntegrationErrorEventArgs : EventArgs
    {
        public MegaIntegrationErrorEventArgs(Exception error) { Error = error; }
        public Exception Error { get; }
    }

    public sealed class MegaShareResult
    {
        public string ShareRef { get; set; }
        public string Title { get; set; }
        public string DeepLink { get; set; }
    }
}
