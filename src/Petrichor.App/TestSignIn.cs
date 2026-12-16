using System;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Mega.TestDeployment
{
    // Only the IP test packages have a private HTTPS issuer. Keep normal
    // production builds on the platform browser / authentication broker.
    internal static class TestSignIn
    {
        internal static bool Enabled => File.Exists(Path.Combine(Package.Current.InstalledLocation.Path, "MegaTestIssuer.cer"));

        internal static async Task<Uri> OpenAsync(Uri start, Uri redirect)
        {
            if (start.Scheme != "https" || start.UserInfo.Length != 0 || start.AbsolutePath != "/api/v2/oauth/authorize")
                throw new InvalidOperationException("Invalid test authorization endpoint.");
            var view = new WebView(WebViewExecutionMode.SameThread)
            {
                Height = Math.Max(110, Math.Min(540, Window.Current.Bounds.Height - 156)),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            view.Settings.IsJavaScriptEnabled = false;
            var dialog = new ContentDialog { Title = "Mega Account", Content = view, SecondaryButtonText = "取消" };
            Uri result = null;
            string failure = null;
            bool closing = false;
            Action<Uri> finish = destination =>
            {
                if (closing) return;
                closing = true;
                if (destination != null && destination.IsAbsoluteUri && destination.Fragment.Length == 0 &&
                    destination.AbsoluteUri.Split('?')[0] == redirect.AbsoluteUri)
                    result = destination;
                else failure = "授权回调地址不匹配。";
                dialog.Hide();
            };
            view.NavigationStarting += (sender, args) =>
            {
                var uri = args.Uri;
                if (uri != null && uri.Scheme == start.Scheme && uri.Authority == start.Authority &&
                    uri.UserInfo.Length == 0 && (uri.AbsolutePath == "/api/v2/oauth/login" ||
                    uri.AbsolutePath == "/api/v2/oauth/authorize")) return;
                args.Cancel = true;
                finish(uri);
            };
            view.UnsupportedUriSchemeIdentified += (sender, args) =>
            {
                args.Handled = true;
                finish(args.Uri);
            };
            view.NewWindowRequested += (sender, args) => args.Handled = true;
            view.NavigationCompleted += (sender, args) =>
            {
                if (closing || args.IsSuccess) return;
                closing = true;
                failure = "登录页加载失败（" + args.WebErrorStatus + "）。";
                dialog.Hide();
            };
            dialog.Opened += (sender, args) => view.Navigate(start);
            dialog.Closing += (sender, args) => closing = true;
            WindowSizeChangedEventHandler resize = (sender, args) =>
                view.Height = Math.Max(110, Math.Min(540, args.Size.Height - 156));
            Window.Current.SizeChanged += resize;
            try { await dialog.ShowAsync(); }
            finally
            {
                Window.Current.SizeChanged -= resize;
                view.Stop();
                dialog.Content = null;
            }
            if (failure != null) throw new IOException(failure);
            if (result == null) throw new OperationCanceledException();
            return result;
        }
    }
}
