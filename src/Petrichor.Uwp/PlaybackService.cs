using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Petrichor.Core;
using Windows.Foundation.Metadata;
using Windows.Media;
using Windows.UI.Core;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
namespace Petrichor.Uwp
{
    public sealed class PlaybackErrorEventArgs : EventArgs { public Exception Error { get; } public PlaybackErrorEventArgs(Exception error) { Error = error; } }
    /// <summary>Uses foreground MediaElement playback before Windows 10 version 1607.</summary>
    public sealed class PlaybackService : IDisposable
    {
        private readonly NeteaseClient api;
        private readonly LibraryStore history;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly SleepTimer sleepTimer = new SleepTimer();
        public TimeSpan? SleepRemaining => sleepTimer.Remaining;
        private MediaPlaybackItem currentItem;
        private int revision;
        private bool disposed;
        public static bool SupportsBackgroundPlayback { get; } =
            ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 3);

        public MediaPlayer Player { get; }
        public MediaElement ForegroundPlayer { get; }
        private readonly CoreDispatcher foregroundDispatcher;
        // Activity heartbeats can read state off the UI thread.
        private volatile MediaElementState foregroundState;
        public bool HasSource => currentItem != null;
        public bool IsPlaying => Player != null ? Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing
                                                : foregroundState == MediaElementState.Playing;
        public bool IsPaused => Player != null ? Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused
                                               : foregroundState == MediaElementState.Paused;
        public bool IsBuffering => Player != null ? Player.PlaybackSession.PlaybackState == MediaPlaybackState.Buffering
                                                  : foregroundState == MediaElementState.Buffering;
        public TimeSpan Position => Player != null ? Player.PlaybackSession.Position : ForegroundPlayer.Position;
        public TimeSpan NaturalDuration => Player != null ? Player.PlaybackSession.NaturalDuration
            : ForegroundPlayer.NaturalDuration.HasTimeSpan ? ForegroundPlayer.NaturalDuration.TimeSpan : TimeSpan.Zero;
        public event EventHandler PlaybackStateChanged;
        public PlaybackQueue Queue { get; } = new PlaybackQueue();
        public AudioQuality Quality { get; set; } = AudioQuality.Standard;
        public StreamInfo CurrentStream { get; private set; }
        public Func<Track,Task<Windows.Storage.StorageFile>> LocalFileResolver { get; set; }
        public event EventHandler TrackChanged;
        public event EventHandler PlaybackStopped;
        public event EventHandler<PlaybackErrorEventArgs> Error;
        public PlaybackService(NeteaseClient api, LibraryStore history = null) {
            this.api = api ?? throw new ArgumentNullException(nameof(api)); this.history = history;
            if (!SupportsBackgroundPlayback)
            {
                ForegroundPlayer = new MediaElement { AutoPlay = true, Width = 0, Height = 0 };
                foregroundDispatcher = ForegroundPlayer.Dispatcher;
                ForegroundPlayer.CurrentStateChanged += (sender, args) =>
                {
                    foregroundState = ForegroundPlayer.CurrentState;
                    PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
                };
                ForegroundPlayer.MediaEnded += async (sender, args) => await HandleMoveAsync(true, true);
                ForegroundPlayer.MediaFailed += (sender, args) => ReportFailure(args.ErrorMessage);
                return;
            }
            Player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Media };
            Player.PlaybackSession.PlaybackStateChanged += OnStateChanged;
            // Keep the default SMTC integration enabled, including system play/pause and background playback.
            Player.CommandManager.IsEnabled = true;
            Player.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            Player.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            Player.CommandManager.NextReceived += OnNext;
            Player.CommandManager.PreviousReceived += OnPrevious;
            Player.MediaEnded += OnEnded; Player.MediaFailed += OnFailed;
        }
        public async Task PlayAsync(IEnumerable<Track> tracks, int start = 0, CancellationToken ct = default(CancellationToken)) {
            ThrowIfDisposed(); var expected = Interlocked.Increment(ref revision);
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token)) {
                await gate.WaitAsync(linked.Token);
                try { if (expected != revision) return; PausePlayer(); Queue.Replace(tracks, start); if (Queue.Current == null) { ClearSource(); return; } await LoadCurrentAsync(expected, linked.Token); }
                finally { gate.Release(); }
            }
        }
        public async Task PlaySharedAsync(Track track)
        {
            ThrowIfDisposed();
            var expected = revision;
            var file = LocalFileResolver == null ? null : await LocalFileResolver(track);
            var stream = file == null ? await api.GetStreamAsync(track.Id, Quality, lifetime.Token) : null;
            await gate.WaitAsync(lifetime.Token);
            try
            {
                if (expected != revision || disposed) return;
                var source = file == null ? MediaSource.CreateFromUri(stream.Url) : MediaSource.CreateFromStorageFile(file);
                var next = Queue.Index + 1;
                var tracks = new List<Track>(Queue.Tracks);
                tracks.Insert(next, track);
                Queue.Replace(tracks, next);
                await ActivateAsync(track, source, stream);
            }
            finally { gate.Release(); }
        }

        private async Task LoadCurrentAsync(int expected, CancellationToken ct) {
            var track = Queue.Current; if (track == null) return;
            StreamInfo stream=null; MediaSource source=null;
            try {
                var file=LocalFileResolver==null?null:await LocalFileResolver(track);
                ct.ThrowIfCancellationRequested();
                if(file!=null)source=MediaSource.CreateFromStorageFile(file);
                else { if(track.Id<=0)throw new MusicApiException(404,"Local file unavailable"); stream=await api.GetStreamAsync(track.Id,Quality,ct);ct.ThrowIfCancellationRequested();source=MediaSource.CreateFromUri(stream.Url); }
            }
            catch { if (expected == revision && !disposed) { ClearSource(); TrackChanged?.Invoke(this, EventArgs.Empty); } throw; }
            if (expected != revision || disposed) return;
            await ActivateAsync(track, source, stream);
        }

        private async Task ActivateAsync(Track track, MediaSource source, StreamInfo stream)
        {
            // Fetch a new URL for every load; signed playback URLs are never persisted.
            var item = new MediaPlaybackItem(source);
            if (Player != null)
            {
                var properties = item.GetDisplayProperties();
                properties.Type = MediaPlaybackType.Music;
                properties.MusicProperties.Title = track.Name;
                properties.MusicProperties.Artist = track.ArtistText;
                properties.MusicProperties.AlbumTitle = track.Album.Name;
                item.ApplyDisplayProperties(properties);
                Player.Source = item;
            }
            else ForegroundPlayer.SetPlaybackSource(item);

            var old = currentItem;
            currentItem = item;
            CurrentStream = stream;
            old?.Source.Dispose();
            StartPlayer();
            TrackChanged?.Invoke(this, EventArgs.Empty);
            if (history != null) { try { await history.RecordAsync(track); } catch (Exception e) { Error?.Invoke(this, new PlaybackErrorEventArgs(e)); } }
        }
        private async Task MoveAsync(bool forward, bool automatic) {
            ThrowIfDisposed(); var expected = revision; await gate.WaitAsync(lifetime.Token);
            try {
                if (expected != revision) return;
                bool moved = forward ? Queue.MoveNext(!automatic) : Queue.MovePrevious();
                if (!moved) {
                    if (automatic) { PausePlayer(); PlaybackStopped?.Invoke(this, EventArgs.Empty); }
                    return;
                }
                PausePlayer(); await LoadCurrentAsync(expected, lifetime.Token);
            } finally { gate.Release(); }
        }
        public Task NextAsync() => MoveAsync(true, false);
        public Task PreviousAsync() => MoveAsync(false, false);
        private void StartPlayer()
        {
            if (Player != null) Player.Play();
            else ForegroundPlayer.Play();
        }

        private void PausePlayer()
        {
            if (Player != null) Player.Pause();
            else ForegroundPlayer.Pause();
        }

        public void Pause() { ThrowIfDisposed(); PausePlayer(); }
        public async Task ResumeAsync() {
            ThrowIfDisposed();
            if ((!HasSource && Queue.Current != null) || (CurrentStream != null && CurrentStream.ExpiresAt <= DateTimeOffset.UtcNow))
            {
                var position = HasSource ? Position : TimeSpan.Zero;
                var expected = revision;
                await gate.WaitAsync(lifetime.Token);
                try
                {
                    if (expected != revision) return;
                    await LoadCurrentAsync(expected, lifetime.Token);
                    if (expected == revision && HasSource) Seek(position);
                }
                finally { gate.Release(); }
            }
            else if (HasSource) StartPlayer();
        }
        public void Seek(TimeSpan position)
        {
            ThrowIfDisposed();
            var duration = NaturalDuration;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration) position = duration;
            if (Player != null) Player.PlaybackSession.Position = position;
            else ForegroundPlayer.Position = position;
        }
        public async void SetSleepTimer(TimeSpan? duration)
        {
            ThrowIfDisposed();
            try
            {
                await sleepTimer.Schedule(duration, () =>
                {
                    var expected = Interlocked.Increment(ref revision);
                    if (foregroundDispatcher == null) PausePlayer();
                    else _ = foregroundDispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (!disposed && expected == revision) PausePlayer();
                    });
                }).ConfigureAwait(false);
            }
            catch (Exception error) { if (!disposed) Error?.Invoke(this, new PlaybackErrorEventArgs(error)); }
        }
        private async void OnNext(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerNextReceivedEventArgs args) { args.Handled = true; await HandleMoveAsync(true, false); }
        private async void OnPrevious(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPreviousReceivedEventArgs args) { args.Handled = true; await HandleMoveAsync(false, false); }
        private async void OnEnded(MediaPlayer sender, object args) { await HandleMoveAsync(true, true); }
        private async Task HandleMoveAsync(bool forward, bool automatic) { try { await MoveAsync(forward, automatic); } catch (OperationCanceledException) { } catch (Exception e) { Error?.Invoke(this, new PlaybackErrorEventArgs(e)); } }
        private void OnStateChanged(MediaPlaybackSession sender, object args) => PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        private void OnFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => ReportFailure(args.ErrorMessage);
        private void ReportFailure(string message)
        {
            if (!disposed) Error?.Invoke(this, new PlaybackErrorEventArgs(new MusicApiException(503, "音频播放失败：" + message)));
        }

        private void ClearSource()
        {
            PlaybackStopped?.Invoke(this, EventArgs.Empty);
            if (Player != null) Player.Source = null;
            else ForegroundPlayer.SetPlaybackSource(null);
            currentItem?.Source.Dispose();
            currentItem = null;
            CurrentStream = null;
        }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException(nameof(PlaybackService)); }
        public void Dispose() {
            if (disposed) return; disposed = true; Interlocked.Increment(ref revision); lifetime.Cancel(); sleepTimer.Dispose();
            if (Player != null)
            {
                Player.PlaybackSession.PlaybackStateChanged -= OnStateChanged;
                Player.MediaEnded -= OnEnded;
                Player.MediaFailed -= OnFailed;
                Player.CommandManager.NextReceived -= OnNext;
                Player.CommandManager.PreviousReceived -= OnPrevious;
            }
            PausePlayer();
            ClearSource();
            Player?.Dispose();
            lifetime.Dispose();
        }
    }
}



