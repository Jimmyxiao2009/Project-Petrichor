using Petrichor.Core;
using Windows.Storage;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;

namespace Petrichor.App
{
    public sealed class PlaybackModePicker : ComboBox
    {
        public PlaybackModePicker()
        {
            AutomationProperties.SetName(this, "播放模式");
            Items.Add(new ComboBoxItem { Content = "顺序播放", Tag = PlaybackMode.Sequential });
            Items.Add(new ComboBoxItem { Content = "列表循环", Tag = PlaybackMode.RepeatAll });
            Items.Add(new ComboBoxItem { Content = "单曲循环", Tag = PlaybackMode.RepeatOne });
            Items.Add(new ComboBoxItem { Content = "随机播放", Tag = PlaybackMode.Shuffle });
            Loaded += (sender, args) =>
            {
                foreach (ComboBoxItem item in Items)
                {
                    if ((PlaybackMode)item.Tag == App.Playback.Queue.Mode) SelectedItem = item;
                }
            };
            SelectionChanged += OnModeChanged;
        }

        private void OnModeChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!(SelectedItem is ComboBoxItem item)) return;
            var mode = (PlaybackMode)item.Tag;
            var queue = App.Playback.Queue;
            if (mode == queue.Mode) return;

            queue.Mode = mode;
            var settings = ApplicationData.Current.LocalSettings.Values;
            settings["repeat"] = (int)queue.Repeat;
            settings["shuffle"] = queue.Shuffle;
        }
    }
}
