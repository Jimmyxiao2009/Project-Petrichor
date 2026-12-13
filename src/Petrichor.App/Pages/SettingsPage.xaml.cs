using System;using System.Linq;using System.Collections.Generic;using System.Threading;using System.Threading.Tasks;using Petrichor.Core;using Windows.UI.Xaml;using Windows.UI.Xaml.Controls;using Windows.UI.Xaml.Navigation;using Windows.Storage;namespace Petrichor.App.Pages {public sealed partial class SettingsPage : MusicPage {public SettingsPage(){InitializeComponent();}
private bool ready;
protected override async Task LoadAsync(object p){Quality.SelectedIndex=App.Playback.Quality==AudioQuality.Lossless?3:App.Playback.Quality==AudioQuality.VeryHigh?2:App.Playback.Quality==AudioQuality.High?1:0;Repeat.SelectedIndex=(int)App.Playback.Queue.Repeat;Shuffle.IsOn=App.Playback.Queue.Shuffle;Sleep.SelectedIndex=0;MegaApiBase.Text=App.MegaOptions.ApiBaseUrl;MegaAppId.Text=App.MegaOptions.AppId;MegaEnabled.IsOn=App.MegaOptions.Enabled;MegaActivity.IsOn=App.MegaOptions.ShareActivity;MegaAllowHttp.IsOn=App.MegaOptions.AllowInsecureTransport;UpdateMegaStatus();ready=true;
DownloadPath.Text=await App.Offline.DescribeFolderAsync();
if(string.IsNullOrEmpty(MegaApiBase.Text)||string.IsNullOrEmpty(MegaAppId.Text))ConnectionPanel.Visibility=Visibility.Visible;
await UpdateCacheAsync();}
private async Task UpdateCacheAsync(){var bytes=await App.Offline.CacheSizeAsync();CacheStatus.Text=(bytes/1048576d).ToString("0.0")+" MB";} private async void ClearCacheClick(object s,RoutedEventArgs e)=>await ExecuteAsync(async()=>{await App.Offline.ClearCacheAsync();await UpdateCacheAsync();Shell.Current.Notify("缓存已清理。");}); private void QualityChanged(object s,SelectionChangedEventArgs e){if(!ready)return;App.Playback.Quality=Quality.SelectedIndex==3?AudioQuality.Lossless:Quality.SelectedIndex==2?AudioQuality.VeryHigh:Quality.SelectedIndex==1?AudioQuality.High:AudioQuality.Standard;ApplicationData.Current.LocalSettings.Values["quality"]=(int)App.Playback.Quality;}
private void RepeatChanged(object s,SelectionChangedEventArgs e){if(ready){App.Playback.Queue.Repeat=(RepeatMode)Repeat.SelectedIndex;ApplicationData.Current.LocalSettings.Values["repeat"]=Repeat.SelectedIndex;}}
private void ShuffleChanged(object s,RoutedEventArgs e){if(ready){App.Playback.Queue.Shuffle=Shuffle.IsOn;ApplicationData.Current.LocalSettings.Values["shuffle"]=Shuffle.IsOn;}}
private void SleepChanged(object s,SelectionChangedEventArgs e){if(!ready)return;int[] minutes={0,15,30,60};int n=minutes[Math.Max(0,Sleep.SelectedIndex)];App.Playback.SetSleepTimer(n==0?(TimeSpan?)null:TimeSpan.FromMinutes(n));Shell.Current.Notify(n==0?"已关闭睡眠定时。":n+" 分钟后暂停播放。");}
private void ConnectionClick(object sender,RoutedEventArgs args) {
    ConnectionPanel.Visibility=ConnectionPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
}
private async void ChooseFolderClick(object sender,RoutedEventArgs args) {
    await ExecuteAsync(async()=>{
        var picker=new Windows.Storage.Pickers.FolderPicker {SuggestedStartLocation=Windows.Storage.Pickers.PickerLocationId.MusicLibrary};
        picker.FileTypeFilter.Add("*");
        var selected=await picker.PickSingleFolderAsync();
        if(selected==null)return;
        App.Offline.SetDownloadFolder(selected);
        DownloadPath.Text=await App.Offline.DescribeFolderAsync();
    });
}
private async void ResetFolderClick(object sender,RoutedEventArgs args) {
    App.Offline.SetDownloadFolder(null);
    DownloadPath.Text=await App.Offline.DescribeFolderAsync();
}
private void SaveMegaOptions(){App.MegaOptions.ShareActivity=MegaActivity.IsOn;App.MegaOptions.Enabled=MegaEnabled.IsOn;App.MegaOptions.ApiBaseUrl=MegaApiBase.Text.Trim();App.MegaOptions.AppId=MegaAppId.Text.Trim();App.MegaOptions.AllowInsecureTransport=MegaAllowHttp.IsOn;var settings=ApplicationData.Current.LocalSettings.Values;settings["megaActivity"]=App.MegaOptions.ShareActivity;settings["megaEnabled"]=App.MegaOptions.Enabled;settings["megaApiBase"]=App.MegaOptions.ApiBaseUrl;settings["megaAppId"]=App.MegaOptions.AppId;settings["megaAllowHttp"]=App.MegaOptions.AllowInsecureTransport;UpdateMegaStatus();}
private async void MegaEnabledChanged(object s,RoutedEventArgs e)
{
    if (!ready) return;
    SaveMegaOptions();
    await App.MegaPlayback.HandleTrackChangedAsync();
}
private async void MegaSignInClick(object s,RoutedEventArgs e){await ExecuteAsync(async()=>{SaveMegaOptions();if(App.Mega.IsSignedIn){await App.MegaPlayback.StopAsync();await App.Mega.SignOutAsync();Shell.Current.Notify("已退出 Mega。");}else{if(!MegaEnabled.IsOn)MegaEnabled.IsOn=true;if(global::Mega.TestDeployment.TestSignIn.Enabled) {
    try { await App.Mega.SignInAsync(global::Mega.TestDeployment.TestSignIn.OpenAsync); }
    catch(System.IO.IOException error){Shell.Current.Notify(error.Message);return;}
}else await App.Mega.SignInAsync();await App.MegaPlayback.HandleTrackChangedAsync();Shell.Current.Notify("已登录 Mega，播放活动会在授权后同步。");}UpdateMegaStatus();});}
private async void MegaShareCurrentClick(object s,RoutedEventArgs e){var track=App.Playback.Queue.Current;if(track==null){Shell.Current.Notify("请先选择一首歌曲。");return;}await ExecuteAsync(async()=>{SaveMegaOptions();var result=await App.MegaPlayback.ShareTrackAsync(track);App.ShareMegaResultAsync(result);Shell.Current.Notify("已创建 Mega 分享。");});}
private void UpdateMegaStatus(){MegaApiBase.IsEnabled=MegaAppId.IsEnabled=!App.Mega.IsSignedIn;MegaStatus.Text=!MegaEnabled.IsOn?"Mega 集成已关闭。":App.Mega.IsSignedIn?"已登录 Mega；活动与分享使用当前授权。":"尚未登录 Mega。";MegaSignIn.Content=App.Mega.IsSignedIn?"退出 Mega":"登录 Mega";}}}

