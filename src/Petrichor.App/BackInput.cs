using System;
using Windows.Foundation.Metadata;
using Windows.Phone.UI.Input;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Petrichor.App
{
    // Keep the mobile contract behind a runtime guard on Desktop.
    internal sealed class BackInput : IDisposable
    {
        private readonly Func<bool> _dispatch;
        private readonly CoreWindow _window;
        private readonly bool _phone;
        private long _lastHandled;
        private bool _lastWasPhone;

        public BackInput(Func<bool> dispatch)
        {
            _dispatch = dispatch;
            _window = Window.Current.CoreWindow;
            _window.Dispatcher.AcceleratorKeyActivated += Accelerator;
            _phone = ApiInformation.IsEventPresent("Windows.Phone.UI.Input.HardwareButtons", "BackPressed");
            if (_phone) AttachPhone();
        }

        private void AttachPhone() { HardwareButtons.BackPressed += PhoneBack; }
        private void DetachPhone() { HardwareButtons.BackPressed -= PhoneBack; }

        private void PhoneBack(object sender, BackPressedEventArgs args)
        {
            if (!args.Handled && TryBack(true)) args.Handled = true;
        }

        private void Accelerator(CoreDispatcher sender, AcceleratorKeyEventArgs args)
        {
            if (args.Handled || args.KeyStatus.WasKeyDown ||
                (args.EventType != CoreAcceleratorKeyEventType.KeyDown &&
                 args.EventType != CoreAcceleratorKeyEventType.SystemKeyDown)) return;
            if (args.VirtualKey == VirtualKey.GoBack || (args.VirtualKey == VirtualKey.Left &&
                args.KeyStatus.IsMenuKeyDown)) args.Handled = TryBack(false);
        }

        public bool TryBack(bool phone)
        {
            // Some Mobile builds deliver both the device event and BackRequested.
            var now = DateTime.UtcNow.Ticks;
            if (phone != _lastWasPhone && now >= _lastHandled &&
                now - _lastHandled < TimeSpan.FromMilliseconds(220).Ticks) return true;
            if (VisualTreeHelper.GetOpenPopups(Window.Current).Count != 0) return false;
            if (!_dispatch()) return false;
            _lastHandled = now;
            _lastWasPhone = phone;
            return true;
        }

        public void Dispose()
        {
            _window.Dispatcher.AcceleratorKeyActivated -= Accelerator;
            if (_phone) DetachPhone();
        }
    }
}
