using System;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Petrichor.Core;
using Petrichor.Core.Mega;
using Petrichor.Uwp;
namespace Petrichor.App
{
 public sealed partial class App : Application {
  public static Task MusicSessionReady { get; private set; }
  public static NeteaseClient Api { get; private set; }
  public static PlaybackService Playback { get; private set; }
  public static LibraryStore History { get; private set; }
  public static OfflineLibrary Offline { get; private set; }
  public static MegaIntegrationOptions MegaOptions { get; private set; }
  public static MegaSession Mega { get; private set; }
  public static MegaPlaybackIntegration MegaPlayback { get; private set; }
  internal static bool IsDiagnosticsRunning { get; set; }
  public static event EventHandler AccountChanged;
  public static void NotifyAccountChanged() => AccountChanged?.Invoke(null, EventArgs.Empty);
  public App() {
   InitializeComponent();
   Suspending += OnSuspending;
   UnhandledException += OnUnhandled;
   if (PlaybackService.SupportsBackgroundPlayback) {
    EnteredBackground += (s,e) => Shell.Current?.SetBackground(true);
    LeavingBackground += (s,e) => Shell.Current?.SetBackground(false);
   }
  }
  private static void LoadMegaDefaults(MegaIntegrationOptions options) {
   var needUrl = string.IsNullOrWhiteSpace(options.ApiBaseUrl);
   var needId = string.IsNullOrWhiteSpace(options.AppId);
   if (!needUrl && !needId) return;
   var path = System.IO.Path.Combine(Package.Current.InstalledLocation.Path,"MegaService.json");
   if (System.IO.File.Exists(path)) {
    try {
     var config = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path));
     var address = config.Value<string>("baseUrl");
     var id = config.Value<string>("appId");
     if (needUrl && Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
         uri.UserInfo.Length==0 && uri.Query.Length==0 && uri.Fragment.Length==0 && uri.AbsolutePath=="/") {
      options.ApiBaseUrl = MegaPetrichorAdapter.MigrateLegacyApiBaseUrl(uri.AbsoluteUri);
     }
     if (needId && !string.IsNullOrWhiteSpace(id)) {
      options.AppId = id.Trim();
     }
    } catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException ||
        error is Newtonsoft.Json.JsonException || error is InvalidCastException) {
     _ = LogAsync(error);
    }
   }
   if (string.IsNullOrWhiteSpace(options.ApiBaseUrl)) {
    options.ApiBaseUrl = MegaPetrichorAdapter.DefaultProductionApiBaseUrl;
   }
  }
  private void EnsureWindow() {
   if (Api == null) {
    Api = new NeteaseClient(new WindowsCryptoProvider(), new VaultSessionStore()); History = new LibraryStore(); Offline = new OfflineLibrary(Api); Offline.Changed+=(s,e)=>MusicItem.RefreshCacheBadgesAsync(); Playback = new PlaybackService(Api, History) {LocalFileResolver=Offline.FindAudioAsync};
    MusicSessionReady = Api.RestoreSessionAsync();
    var settings=ApplicationData.Current.LocalSettings.Values;
    if(settings.ContainsKey("quality")) Playback.Quality=(AudioQuality)(int)settings["quality"];
    if(settings.ContainsKey("repeat")) Playback.Queue.Repeat=(RepeatMode)(int)settings["repeat"];
    if(settings.ContainsKey("shuffle")) Playback.Queue.Shuffle=(bool)settings["shuffle"];
    var rawMegaApiBase = settings.ContainsKey("megaApiBase") ? (string)settings["megaApiBase"] : "";
    var migratedMegaApiBase = MegaPetrichorAdapter.MigrateLegacyApiBaseUrl(rawMegaApiBase);
    if (!string.Equals(rawMegaApiBase, migratedMegaApiBase, StringComparison.Ordinal)) {
     settings["megaApiBase"] = migratedMegaApiBase;
    }
    MegaOptions = new MegaIntegrationOptions {
     ShareActivity = settings.ContainsKey("megaActivity") && (bool)settings["megaActivity"],
     Enabled = settings.ContainsKey("megaEnabled") && (bool)settings["megaEnabled"],
     ApiBaseUrl = migratedMegaApiBase,
     AppId = settings.ContainsKey("megaAppId") ? (string)settings["megaAppId"] : "",
     AllowInsecureTransport = settings.ContainsKey("megaAllowHttp") && (bool)settings["megaAllowHttp"]
    };
    LoadMegaDefaults(MegaOptions);
    Mega = new MegaSession(MegaOptions);
    MegaPlayback = new MegaPlaybackIntegration(Mega, MegaOptions, Playback);
    MegaPlayback.Error += async (s,e) => await LogAsync(e.Error);
   }
   if (!(Window.Current.Content is Shell)) Window.Current.Content = new Shell();
   ApplicationView.PreferredLaunchViewSize = new Size(380,680); ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.PreferredLaunchViewSize;
   var view = ApplicationView.GetForCurrentView(); view.SetPreferredMinSize(new Size(320,240));
   view.TitleBar.BackgroundColor = Color.FromArgb(255,8,8,8); view.TitleBar.ForegroundColor = Colors.White; view.TitleBar.ButtonBackgroundColor = Color.FromArgb(255,8,8,8); view.TitleBar.ButtonForegroundColor = Colors.White;
   Window.Current.Activate();
  }
  protected override void OnLaunched(LaunchActivatedEventArgs e) { if(!e.PrelaunchActivated) EnsureWindow(); }
  protected override async void OnActivated(IActivatedEventArgs args) { EnsureWindow(); var p = args as ProtocolActivatedEventArgs;
#if DEBUG
 if (p?.Uri.Host == "test") await RuntimeTests.RunAsync();
#endif
 if (p != null && (p.Uri.Host == "track" || p.Uri.Host == "album" || p.Uri.Host == "playlist")) await HandleDeepLinkAsync(p.Uri);
 }
  public static async Task RestoreMegaAsync() { if (Mega != null) await Mega.RestoreAsync(); }
  private static async Task HandleDeepLinkAsync(Uri uri) {
   try {
    if (!MegaPetrichorAdapter.TryParseContentLink(uri, out var id)) {
     Shell.Current.Notify("分享链接无效。");
     return;
    }
    if (uri.Host == "track") {
     await MusicSessionReady;
     var tracks = await Api.GetTracksAsync(new[] { id });
     var track = System.Linq.Enumerable.FirstOrDefault(tracks, item => item.Id == id);
     if (track == null) { Shell.Current.Notify("歌曲不存在或已下架。"); return; }
     var dialog = new ContentDialog {
      Title = track.Name, Content = track.ArtistText + "\n" + track.Album?.Name,
      PrimaryButtonText = "播放", SecondaryButtonText = "关闭"
     };
     if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
     await Playback.PlaySharedAsync(track);
     Shell.Current.Navigate(typeof(Pages.PlayerPage));
    } else if (uri.Host == "album") Shell.Current.Navigate(typeof(Pages.AlbumPage), id);
    else if (uri.Host == "playlist") Shell.Current.Navigate(typeof(Pages.PlaylistPage), id);
   } catch (Exception error) { Shell.Current?.Notify("无法打开分享内容，请检查网络、登录状态和播放权限。"); await LogAsync(error); }
  }
  private static DataTransferManager _shareManager;
  private static MegaShareResult _pendingShare;
  public static void ShareMegaResultAsync(MegaShareResult result) {
   if (_shareManager == null) _shareManager = DataTransferManager.GetForCurrentView();
   _pendingShare = result;
   _shareManager.DataRequested -= OnShareRequested;
   _shareManager.DataRequested += OnShareRequested;
   DataTransferManager.ShowShareUI();
  }
  private static void OnShareRequested(DataTransferManager sender, DataRequestedEventArgs args) {
   if (_pendingShare == null) return;
   args.Request.Data.Properties.Title = _pendingShare.Title;
   var envelope = new Newtonsoft.Json.Linq.JObject {
    ["schema_version"] = "2.0", ["share_ref"] = _pendingShare.ShareRef,
    ["source_app_id"] = MegaOptions.AppId, ["fallback_title"] = _pendingShare.Title
   };
   args.Request.Data.SetData("MegaApp.ShareEnvelope", envelope.ToString(Newtonsoft.Json.Formatting.None));
   args.Request.Data.SetText("雨声 · " + _pendingShare.Title + "\n" + _pendingShare.DeepLink);
  }
  private void OnSuspending(object sender, SuspendingEventArgs e) {
   if (!PlaybackService.SupportsBackgroundPlayback) Playback?.Pause();
  }
  private async void OnUnhandled(object sender, UnhandledExceptionEventArgs e) { e.Handled=true; Shell.Current?.Notify("出现错误，请重试当前操作。"); await LogAsync(e.Exception); }
  public static async Task LogAsync(Exception error) { try { var file=await ApplicationData.Current.LocalFolder.CreateFileAsync("errors.log",CreationCollisionOption.OpenIfExists); await FileIO.AppendTextAsync(file, DateTimeOffset.UtcNow.ToString("o")+" "+error.GetType().Name+" "+error.HResult+Environment.NewLine); } catch { } }
 }
}




