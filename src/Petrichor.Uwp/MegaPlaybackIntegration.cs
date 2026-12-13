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
        private readonly string _deviceId;
        private long _trackId;
        private string _clientActivityId;
        private bool _historySent;
        private bool _paused;
        private bool _stopped;
        private bool _disposed;

        public MegaPlaybackIntegration(MegaSession session, MegaIntegrationOptions options, PlaybackService playback)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _adapter = new MegaPetrichorAdapter(options ?? throw new ArgumentNullException(nameof(options)));
            _playback = playback ?? throw new ArgumentNullException(nameof(playback));
            var settings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
            _deviceId = settings["megaDeviceId"] as string ?? Guid.NewGuid().ToString("N");
            settings["megaDeviceId"] = _deviceId;
            _playback.TrackChanged += OnTrackChanged;
            _playback.PlaybackStopped += OnStopped;
            _playback.Player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        }

        public event EventHandler<MegaIntegrationErrorEventArgs> Error;

        public bool Enabled => _adapter.CanCreatePayload && _session.IsSignedIn;

        private async void OnTrackChanged(object sender, EventArgs args)
        {
            _stopped = _playback.Player.Source == null;
            await SynchronizeSafelyAsync();
        }

        private async void OnStopped(object sender, EventArgs args)
        {
            _stopped = true;
            await SynchronizeSafelyAsync();
        }

        private async void OnPlaybackStateChanged(Windows.Media.Playback.MediaPlaybackSession sender, object args)
        {
            if (sender.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) _stopped = false;
            await SynchronizeSafelyAsync();
        }

        private async Task SynchronizeSafelyAsync(bool heartbeat = false)
        {
            try { await SynchronizeAsync(heartbeat).ConfigureAwait(false); }
            catch (Exception error) { Error?.Invoke(this, new MegaIntegrationErrorEventArgs(error)); }
        }

        public Task HandleTrackChangedAsync() => SynchronizeSafelyAsync();

        private async Task SynchronizeAsync(bool heartbeat)
        {
            if (_disposed) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                var track = _playback.Queue.Current;
                if (_stopped || !Enabled || !_session.Options.ShareActivity || track == null || track.Id <= 0)
                {
                    await StopCoreAsync().ConfigureAwait(false);
                    return;
                }

                var state = _playback.Player.PlaybackSession.PlaybackState;
                var playing = state == Windows.Media.Playback.MediaPlaybackState.Playing;
                if (_trackId != track.Id)
                {
                    await StopCoreAsync().ConfigureAwait(false);
                    if (!playing) return;
                    _trackId = track.Id;
                    _clientActivityId = Guid.NewGuid().ToString("N");
                }

                if (!playing && state != Windows.Media.Playback.MediaPlaybackState.Paused) return;
                if (!playing && _activityId == null) { StopHeartbeat(); return; }
                if (playing && _heartbeat == null)
                    _heartbeat = ThreadPoolTimer.CreatePeriodicTimer(OnHeartbeat, TimeSpan.FromSeconds(30));

                var id = track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var activity = JObject.FromObject(_adapter.CreatePlaybackActivity(id, track.Name, "playing", _clientActivityId));
                activity["device_id"] = _deviceId;
                var payload = (JObject)activity["payload"];
                payload["artist"] = track.ArtistText;
                payload["state"] = playing ? "playing" : "paused";
                if (_activityId == null)
                {
                    // Check the account switch before uploading even private playback metadata.
                    var privacy = await _session.SendAsync<JObject>("GET", "/api/v2/activity/privacy", null, CancellationToken.None).ConfigureAwait(false);
                    if ((bool?)privacy["activity_sharing_enabled"] != true) return;
                    var registration = Registration(_adapter.CreateTrackRegistration(id, track.Name, track.ArtistText,
                        track.Album?.Name ?? "", track.DurationMs, track.Album?.CoverUrl));
                    registration["audience"] = "activity";
                    await _session.SendAsync<JObject>("PUT", "/api/v2/content", registration, CancellationToken.None).ConfigureAwait(false);
                    if (!_historySent && (bool?)privacy["history_sharing_enabled"] == true)
                    {
                        var history = new JObject
                        {
                            ["activity_type_id"] = activity["activity_type_id"], ["content_ref"] = activity["content_ref"],
                            ["client_event_id"] = _clientActivityId, ["occurred_at"] = activity["started_at"],
                            ["payload"] = payload, ["device_id"] = _deviceId
                        };
                        try
                        {
                            await _session.SendAsync<JObject>("POST", "/api/v2/activities/events", history, CancellationToken.None).ConfigureAwait(false);
                            _historySent = true;
                        }
                        catch (MegaApiException ex) when (ex.StatusCode == 403)
                        {
                            // History and realtime consent are independent.
                            _historySent = true;
                        }
                    }
                    var response = await _session.SendAsync<JObject>("POST", "/api/v2/activities/live", activity, CancellationToken.None).ConfigureAwait(false);
                    _activityId = (Guid)response["activity_id"];
                    _paused = false;
                    if ((string)response["state"] == "expired" || (string)response["state"] == "ended") ResetLive();
                    return;
                }

                var path = "/api/v2/activities/live/" + _activityId.Value.ToString("D");
                if (_paused == playing)
                {
                    var update = new JObject { ["state"] = playing ? "active" : "paused",
                        ["occurred_at"] = DateTimeOffset.UtcNow, ["payload"] = payload };
                    await _session.SendAsync<JObject>("PATCH", path, update, CancellationToken.None).ConfigureAwait(false);
                    _paused = !playing;
                    if (_paused) StopHeartbeat();
                }
                else if (playing && heartbeat)
                    await _session.SendAsync<JObject>("POST", path + "/heartbeat", new JObject(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (MegaApiException ex) when (ex.StatusCode == 404 || ex.Code == "ACTIVITY_EXPIRED" || ex.Code == "ACTIVITY_ENDED")
            {
                ResetLive();
            }
            finally { _gate.Release(); }
        }

        private void ResetLive()
        {
            _activityId = null;
            _clientActivityId = Guid.NewGuid().ToString("N");
        }

        public async Task StopAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try { await StopCoreAsync().ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private static JObject Registration(object value)
        {
            var registration = JObject.FromObject(value);
            var payload = (JObject)registration["payload"];
            if (payload["artwork_url"]?.Type == JTokenType.Null) payload.Remove("artwork_url");
            return registration;
        }

        public async Task<MegaShareResult> ShareTrackAsync(Track track)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            var trackId = track.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var registration = _adapter.CreateTrackRegistration(
                trackId,
                track.Name,
                track.ArtistText,
                track.Album?.Name ?? "",
                track.DurationMs,
                track.Album?.CoverUrl);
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

            var payload = Registration(registration);
            // A private draft has its own audience and cannot overwrite an existing post or live card.
            payload["content_ref"]["provider_content_id"] = "share-" + Guid.NewGuid().ToString("N");
            await _session.SendAsync<JObject>("PUT", "/api/v2/content", payload, CancellationToken.None).ConfigureAwait(false);
            var share = new JObject
            {
                ["content_ref"] = payload["content_ref"],
                ["card_type_id"] = (string)payload["card_type_id"],
                ["channel"] = "draft",
                ["audience"] = "self",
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

        private async Task StopCoreAsync()
        {
            var id = _activityId;
            StopHeartbeat();
            _activityId = null;
            _trackId = 0;
            _historySent = false;
            if (id == null || !_session.IsSignedIn) return;
            try
            {
                await _session.SendRawAsync("DELETE", "/api/v2/activities/live/" + id.Value.ToString("D"), null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (MegaApiException ex) when (ex.StatusCode == 404 || ex.StatusCode == 403)
            {
                // Already removed or authorization was withdrawn.
            }
            catch (Exception ex) { Error?.Invoke(this, new MegaIntegrationErrorEventArgs(ex)); }
        }

        private void StopHeartbeat()
        {
            _heartbeat?.Cancel();
            _heartbeat = null;
        }

        private async void OnHeartbeat(ThreadPoolTimer timer)
        {
            if (timer == _heartbeat && _gate.CurrentCount != 0) await SynchronizeSafelyAsync(true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _playback.TrackChanged -= OnTrackChanged;
            _playback.PlaybackStopped -= OnStopped;
            _ = StopAsync();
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
