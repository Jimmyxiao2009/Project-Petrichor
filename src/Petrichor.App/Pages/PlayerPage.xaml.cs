using System;using System.Linq;using System.Threading.Tasks;using Petrichor.Core;using Windows.UI.Xaml;using Windows.UI.Xaml.Controls;namespace Petrichor.App.Pages {
 public sealed partial class PlayerPage : MusicPage {
  private bool updating,liked;private long shown,likedId;public long TrackId=>shown;
  public PlayerPage(){InitializeComponent();}
  protected override Task LoadAsync(object p){UpdatePosition();return Task.FromResult(0);}
  private bool landscape;
  private System.Collections.Generic.List<LyricLine> lines;
  private long requested;
  public void SetLandscape(bool wide){
   if(landscape==wide)return;
   landscape=wide;
   var ordinary=wide?Visibility.Collapsed:Visibility.Visible;
   Heading.Visibility=AlbumButton.Visibility=Extras.Visibility=Status.Visibility=ordinary;
   LyricPane.Visibility=ExitWide.Visibility=wide?Visibility.Visible:Visibility.Collapsed;
   ArtworkWidth.Width=wide?new GridLength(0.85,GridUnitType.Star):new GridLength(0);
   Grid.SetColumn(Artwork,wide?0:1);
   Grid.SetRow(Artwork,wide?0:1);
   Grid.SetRowSpan(Artwork,wide?5:1);
   Artwork.Margin=wide?new Thickness(0,0,12,0):new Thickness(0,6,0,6);
   UpdatePosition();
  }
  private void ExitClick(object sender,RoutedEventArgs args){
   if(Frame.CanGoBack)Shell.Current.GoBack();else Shell.Current.Navigate(typeof(DiscoverPage));
  }
  private void CoverSizeChanged(object sender,SizeChangedEventArgs e){
   Cover.Width=Math.Max(1,e.NewSize.Width);
   Cover.Height=Math.Max(1,e.NewSize.Height);
   if(Zoom.ZoomFactor>1)Zoom.ChangeView(0,0,1,true);
  }
  private void ZoomTapped(object sender,Windows.UI.Xaml.Input.DoubleTappedRoutedEventArgs args){
   var point=args.GetPosition(Cover);
   if(Zoom.ZoomFactor>1)Zoom.ChangeView(0,0,1,false);
   else Zoom.ChangeView(Math.Max(0,point.X*2-Zoom.ActualWidth/2),Math.Max(0,point.Y*2-Zoom.ActualHeight/2),2,false);
   args.Handled=true;
  }
  private async void FetchLyrics(Track track){
   requested=track.Id;
   try{
    var result=await App.Offline.GetLyricsAsync(track,Token);
    if(IsCurrent&&track.Id==shown)lines=result.Lines;
   }catch(OperationCanceledException){}catch(Exception error){await App.LogAsync(error);}
  }
  private void ShowLyrics(Track track,TimeSpan position){
   if(!landscape)return;
   if(track!=null&&requested!=track.Id)FetchLyrics(track);
   int index=lines==null||lines.Count==0?-1:LrcParser.FindActive(lines,position);
   Before.Text=index>0?lines[index-1].Text:"";
   Now.Text=index>=0?lines[index].Text:track?.Name??"选择歌曲开始播放";
   After.Text=lines!=null&&index+1<lines.Count?lines[index+1].Text:index<0?track?.ArtistText??"":"";
  }
  private static string TimeLabel(TimeSpan time)=>time.TotalHours>=1?time.ToString(@"h\:mm\:ss"):time.ToString(@"mm\:ss");
  private async void RefreshLikedAsync(Track track){
   likedId=0;Like.IsEnabled=false;
   try{liked=App.Api.IsLoggedIn&&(await App.Api.GetLikedTrackIdsAsync(Token)).Contains(track.Id);
    if(IsCurrent&&shown==track.Id){likedId=track.Id;LikeGlyph.Glyph=liked?"\uEB52":"\uEB51";LikeGlyph.Foreground=liked?(Windows.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["Accent"]:new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.White);}
   }catch(OperationCanceledException){}catch(Exception error){await App.LogAsync(error);}
   finally{if(IsCurrent&&shown==track.Id)Like.IsEnabled=true;}
  }
  public void UpdatePosition(){
   var t=App.Playback.Queue.Current;var session=App.Playback.Player.PlaybackSession;
   if(t!=null&&shown!=t.Id){shown=t.Id;lines=null;requested=0;Zoom.ChangeView(0,0,1,true);Title.Text=t.Name;Artist.Content=t.ArtistText;AlbumButton.Content=t.Album.Name;Artist.IsEnabled=t.Artists.Any(a=>a.Id>0);AlbumButton.IsEnabled=t.Album.Id>0;Cover.Source=MusicItem.Image(t.Album.CoverUrl);if(t.Id>0)RefreshLikedAsync(t);}
   updating=true;Progress.Maximum=Math.Max(1,session.NaturalDuration.TotalSeconds);Progress.Value=Math.Min(Progress.Maximum,session.Position.TotalSeconds);updating=false;
   ShowLyrics(t,session.Position);
   Elapsed.Text=TimeLabel(session.Position);Duration.Text=TimeLabel(session.NaturalDuration);PlayGlyph.Glyph=session.PlaybackState==Windows.Media.Playback.MediaPlaybackState.Playing?"\uE769":"\uE768";Download.IsEnabled=AddToPlaylist.IsEnabled=ShareTrack.IsEnabled=t!=null&&t.Id>0;
   var stream=App.Playback.CurrentStream;
   var quality=stream==null?"":stream.IsLossless?"无损 · "+stream.Format.ToUpperInvariant():stream.Bitrate>0?(stream.Bitrate/1000)+" kbps":stream.Format;
   Status.Text=stream?.IsPreview==true?"正在试听 · "+quality:session.PlaybackState==Windows.Media.Playback.MediaPlaybackState.Buffering?"正在缓冲…":quality;
   var timer=SleepDialog.Remaining;
   if(timer.Length>0)Status.Text=Status.Text.Length==0?timer:Status.Text+" · "+timer;
  }
  private async void SleepClick(object sender,RoutedEventArgs args) => await ExecuteAsync(SleepDialog.ShowAsync);
  private void SeekChanged(object s,Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e){if(!updating&&shown!=0)App.Playback.Seek(TimeSpan.FromSeconds(e.NewValue));}
  private async void PlayClick(object s,RoutedEventArgs e){if(App.Playback.Queue.Current==null){Shell.Current.Navigate(typeof(SearchPage));return;}await ExecuteAsync(async()=>{if(App.Playback.Player.PlaybackSession.PlaybackState==Windows.Media.Playback.MediaPlaybackState.Playing)App.Playback.Pause();else await App.Playback.ResumeAsync();});}
  private async void PreviousClick(object s,RoutedEventArgs e)=>await ExecuteAsync(App.Playback.PreviousAsync);
  private async void NextClick(object s,RoutedEventArgs e)=>await ExecuteAsync(App.Playback.NextAsync);
  private void LyricsClick(object s,RoutedEventArgs e)=>Shell.Current.Navigate(typeof(LyricsPage));
  private void QueueClick(object s,RoutedEventArgs e)=>Shell.Current.Navigate(typeof(QueuePage));
  private void ArtistClick(object s,RoutedEventArgs e){var t=App.Playback.Queue.Current;if(t?.Artists.Count>0)Shell.Current.Navigate(typeof(ArtistPage),t.Artists[0].Id);}
  private void AlbumClick(object s,RoutedEventArgs e){var t=App.Playback.Queue.Current;if(t?.Album.Id>0)Shell.Current.Navigate(typeof(AlbumPage),t.Album.Id);}
  private void CommentsClick(object s,RoutedEventArgs e){var track=App.Playback.Queue.Current;if(track?.Id>0)Shell.Current.Navigate(typeof(CommentsPage),track);}
  private async void AddPlaylistClick(object s,RoutedEventArgs e){var track=App.Playback.Queue.Current;if(track?.Id>0)await ExecuteAsync(()=>PlaylistChooser.AddAsync(new[]{track},Token));}
  private async void DownloadClick(object s,RoutedEventArgs e){var track=App.Playback.Queue.Current;if(track?.Id>0)await ExecuteAsync(async()=>{await App.Offline.DownloadAsync(track,App.Playback.Quality,Token);Shell.Current.Notify("可在下载中查看和离线播放。");});}
 private async void MegaShareClick(object s,RoutedEventArgs e){var track=App.Playback.Queue.Current;if(track==null){Shell.Current.Notify("请先选择一首歌曲。");return;}await ExecuteAsync(async()=>{var result=await App.MegaPlayback.ShareTrackAsync(track);App.ShareMegaResultAsync(result);Shell.Current.Notify("已创建 Mega 分享。");});}
  private async void LikeClick(object s,RoutedEventArgs e){
   var track=App.Playback.Queue.Current;if(track==null||track.Id<=0)return;
   if(!App.Api.IsLoggedIn){Shell.Current.Navigate(typeof(LoginPage));return;}
   await ExecuteAsync(async()=>{if(likedId!=track.Id){liked=(await App.Api.GetLikedTrackIdsAsync(Token)).Contains(track.Id);likedId=track.Id;}await App.Api.SetLikedAsync(track.Id,!liked,Token);liked=!liked;LikeGlyph.Glyph=liked?"\uEB52":"\uEB51";LikeGlyph.Foreground=liked?(Windows.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["Accent"]:new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Colors.White);Shell.Current.Notify(liked?"已加入喜欢的音乐。":"已取消喜欢。");});
  }
 }
}
