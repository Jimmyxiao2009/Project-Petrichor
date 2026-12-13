using System;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Petrichor.App.Pages
{
    internal static class SleepDialog
    {
        internal static string Remaining
        {
            get
            {
                var left = App.Playback.SleepRemaining;
                if (!left.HasValue) return "";
                var seconds = (int)Math.Ceiling(left.Value.TotalSeconds);
                return (seconds / 60) + ":" + (seconds % 60).ToString("00") + " 后暂停";
            }
        }

        internal static async Task ShowAsync()
        {
            var left = App.Playback.SleepRemaining;
            var panel = new StackPanel();
            var label = new TextBlock { FontSize = 18 };
            var slider = new Slider { Minimum = 1, Maximum = 120, StepFrequency = 1,
                Value = left.HasValue ? Math.Ceiling(left.Value.TotalMinutes) : 30 };
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(slider, "定时分钟数");
            Action refresh = () => label.Text = ((int)slider.Value) + " 分钟后暂停播放";
            slider.ValueChanged += (s, e) => refresh();
            refresh();
            panel.Children.Add(label);
            panel.Children.Add(slider);
            var presets = new Grid();
            foreach (var value in new[] { 15, 30, 45, 60 })
            {
                presets.ColumnDefinitions.Add(new ColumnDefinition());
                var preset = new Button { Content = value.ToString(), HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(2), MinWidth = 0, MinHeight = 44 };
                Grid.SetColumn(preset, presets.ColumnDefinitions.Count - 1);
                preset.Click += (s, e) => slider.Value = value;
                presets.Children.Add(preset);
            }
            panel.Children.Add(presets);
            var dialog = new ContentDialog { Title = "睡眠定时", Content = panel,
                PrimaryButtonText = left.HasValue ? "重新计时" : "开始计时", SecondaryButtonText = "取消" };
            if (left.HasValue)
            {
                var stop = new Button { Content = "关闭定时", Margin = new Thickness(0,12,0,0),
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
                stop.Click += (s, e) => { App.Playback.SetSleepTimer(null); dialog.Hide(); };
                panel.Children.Add(stop);
            }
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                App.Playback.SetSleepTimer(TimeSpan.FromMinutes((int)slider.Value));
        }
    }
}
