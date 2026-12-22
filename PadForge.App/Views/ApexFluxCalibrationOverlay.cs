using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PadForge.Views
{
    /// <summary>
    /// Click-through topmost corner status pill for audio calibration, loadout switches,
    /// and weapon swaps. Supports configurable opacity, smooth fade-out, SVG vector icons,
    /// and custom user weapon images (zero graphics hooks or DLL injection).
    /// </summary>
    internal sealed class ApexFluxCalibrationOverlay : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private readonly TextBlock _statusText;
        private readonly TextBlock _hintText;
        private readonly Path _vectorIcon;
        private readonly Image _customImage;
        private readonly Border _iconBox;
        private readonly Border _rootBorder;
        private int _fadeGeneration;

        public ApexFluxCalibrationOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;

            _vectorIcon = new Path
            {
                Fill = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                Stretch = Stretch.Uniform,
                Width = 22,
                Height = 22,
                Visibility = Visibility.Collapsed,
            };

            _customImage = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.UniformToFill,
                Visibility = Visibility.Collapsed,
            };

            var iconGrid = new Grid();
            iconGrid.Children.Add(_vectorIcon);
            iconGrid.Children.Add(_customImage);

            _iconBox = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(90, 59, 130, 246)),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = iconGrid,
            };

            _statusText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(245, 247, 255)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Text = "● ApexFlux Calibrating..."
            };

            _hintText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(176, 188, 214)),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                Text = "Press Ctrl+Shift+F10 to Stop & Apply"
            };

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(_statusText);
            textStack.Children.Add(_hintText);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_iconBox);
            row.Children.Add(textStack);

            _rootBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(225, 20, 24, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(210, 96, 165, 250)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 8, 13, 8),
                Child = row,
            };
            Content = _rootBorder;

            SourceInitialized += (_, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                    SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                }
                PositionTopRight();
            };
        }

        public void UpdateStatus(
            string statusLine,
            string hintLine = null,
            double opacity = 0.85,
            Geometry vectorIcon = null,
            ImageSource customImage = null,
            bool isRecordingAccent = false)
        {
            _fadeGeneration++;
            BeginAnimation(OpacityProperty, null);
            Opacity = Math.Clamp(opacity, 0.25, 1.0);

            _rootBorder.BorderBrush = isRecordingAccent
                ? new SolidColorBrush(Color.FromArgb(220, 239, 68, 68))
                : new SolidColorBrush(Color.FromArgb(200, 96, 165, 250));

            _statusText.Text = statusLine ?? string.Empty;
            if (hintLine != null) _hintText.Text = hintLine;

            if (customImage != null)
            {
                _customImage.Source = customImage;
                _customImage.Visibility = Visibility.Visible;
                _vectorIcon.Visibility = Visibility.Collapsed;
                _iconBox.Visibility = Visibility.Visible;
            }
            else if (vectorIcon != null && !vectorIcon.IsEmpty())
            {
                _vectorIcon.Data = vectorIcon;
                _vectorIcon.Visibility = Visibility.Visible;
                _customImage.Visibility = Visibility.Collapsed;
                _iconBox.Visibility = Visibility.Visible;
            }
            else
            {
                _iconBox.Visibility = Visibility.Collapsed;
            }

            PositionTopRight();
            EnsureTopmostNoActivate();
        }

        public void EnsureTopmostNoActivate()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }

        public void FadeOutAndClose(double fadeMs, Action onClosed)
        {
            int gen = ++_fadeGeneration;
            var anim = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(Math.Clamp(fadeMs, 150, 1500)))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            anim.Completed += (_, _) =>
            {
                // Ignore stale Completed callbacks if a newer toast replaced this one mid-fade!
                if (gen != _fadeGeneration) return;
                try { Close(); } catch { }
                onClosed?.Invoke();
            };
            BeginAnimation(OpacityProperty, anim);
        }

        private void PositionTopRight()
        {
            var area = SystemParameters.WorkArea;
            UpdateLayout();
            double w = ActualWidth > 0 ? ActualWidth : 280;
            Left = Math.Max(area.Left + 16, area.Right - w - 20);
            Top = area.Top + 18;
        }
    }
}
