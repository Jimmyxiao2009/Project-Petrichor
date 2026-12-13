using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Petrichor.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Petrichor.App.Pages
{
    public sealed partial class PodcastPage : MusicPage
    {
        private Podcast channel;
        private readonly List<Track> tracks = new List<Track>();
        private int offset;

        public PodcastPage() { InitializeComponent(); }

        protected override async Task LoadAsync(object parameter)
        {
            channel = (Podcast)parameter;
            Title.Text = channel.Name;
            Host.Text = channel.Host + " · " + channel.Count + " 期";
            Art.Source = MusicItem.Image(channel.CoverUrl);
            await LoadMoreAsync();
        }

        private async Task LoadMoreAsync()
        {
            More.IsEnabled = false;
            try
            {
                var page = await App.Api.GetEpisodesAsync(channel, 30, offset, Token);
                Token.ThrowIfCancellationRequested();
                offset += page.Limit;
                tracks.AddRange(page.Items);
                Episodes.ItemsSource = tracks.Select(MusicItem.From).ToList();
                Hint.Text = tracks.Count == 0 ? "暂无可播放节目" : "";
                PlayAll.IsEnabled = tracks.Count > 0;
                More.Content = "加载更多节目";
                More.Visibility = page.HasMore ? Visibility.Visible : Visibility.Collapsed;
            }
            catch
            {
                More.Content = "重新加载";
                More.Visibility = Visibility.Visible;
                throw;
            }
            finally { More.IsEnabled = true; }
        }

        private async void EpisodeClick(object sender, ItemClickEventArgs args) =>
            await ExecuteAsync(() => PlayTracksAsync(tracks, (Track)((MusicItem)args.ClickedItem).Value));
        private async void MoreClick(object sender, RoutedEventArgs args) => await ExecuteAsync(LoadMoreAsync);
        private async void PlayClick(object sender, RoutedEventArgs args) => await ExecuteAsync(() => PlayTracksAsync(tracks));
    }
}
