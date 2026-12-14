using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace PadForge.Views
{
    /// <summary>
    /// Anti-cheat-safe, click-through topmost corner status pill for Phase 5 multi-pass
    /// audio Auto-Calibration. Uses standard Win32 <c>WS_EX_TOPMOST | WS_EX_TRANSPARENT |
    /// WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> (zero DirectX/Vulkan hooks or DLL injection).
    /// </summary>
    internal sealed class ApexFluxCalibrationOverlay : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private readonly TextBlock _statusText;
        private readonly TextBlock _hintText;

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
                Text = "Press Ctrl+Shift+F9 to Stop & Apply"
            };

            var stack = new StackPanel();
            stack.Children.Add(_statusText);
            stack.Children.Add(_hintText);

            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(220, 20, 24, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(220, 239, 68, 68)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 8, 14, 8),
                Child = stack,
            };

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

        public void UpdateStatus(string statusLine, string hintLine = null)
        {
            _statusText.Text = statusLine ?? string.Empty;
            if (hintLine != null) _hintText.Text = hintLine;
            PositionTopRight();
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
