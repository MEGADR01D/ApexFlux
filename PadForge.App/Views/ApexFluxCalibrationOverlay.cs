using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadForge.Common.Themes;

namespace PadForge.Views
{
    internal enum ApexFluxOverlayChipTone
    {
        Neutral = 0,
        Navigate = 1, // Cyan
        Confirm = 2,  // Green
        Option = 3,   // Amber
        Danger = 4,   // Coral/Red
    }

    internal readonly record struct ApexFluxOverlayPill(
        string Label,
        bool IsSelected = false,
        bool IsReordering = false,
        ApexFluxOverlayChipTone Tone = ApexFluxOverlayChipTone.Neutral);

    internal readonly record struct ApexFluxOverlayFooterChip(
        string Glyph,
        string Text,
        ApexFluxOverlayChipTone Tone = ApexFluxOverlayChipTone.Neutral);

    internal readonly record struct ApexFluxOverlaySection(
        string Header,
        IReadOnlyList<ApexFluxOverlayFooterChip> Items);

    /// <summary>
    /// Click-through topmost corner status &amp; interactive overlay window for calibration,
    /// overlay hub menu, loadout manager, swap rules, and quick toasts.
    /// Zero game hooks or DLL injection.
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

        private readonly TextBlock _headerGlyph;
        private readonly TextBlock _headerText;
        private readonly StackPanel _headerRow;
        private readonly Border _confirmBanner;
        private readonly TextBlock _confirmBannerText;
        private readonly DispatcherTimer _bannerTimer;
        private int _bannerGeneration;
        private readonly TextBlock _statusText;
        private readonly TextBlock _hintText;
        private readonly Grid _pillBarGrid;
        private readonly TextBlock _leftArrow;
        private readonly TextBlock _rightArrow;
        private readonly Border _pillViewport;
        private readonly Canvas _pillCanvas;
        private readonly StackPanel _pillStrip;
        private readonly TranslateTransform _pillScrollTransform;
        private readonly StackPanel _sectionsPanel;
        private readonly Border _footerDivider;
        private readonly WrapPanel _footerWrap;
        private readonly TextBlock _footerText;
        private readonly Path _vectorIcon;
        private readonly Image _customImage;
        private readonly Border _iconBox;
        private readonly Border _rootBorder;
        private readonly StackPanel _contentStack;
        private int _fadeGeneration;
        private string _lastPillViewKey;
        private double _pillScrollOffsetX;
        private double _lockedViewportWidth;
        private string _lastSizeLockViewKey;
        private double _lockedCardMinWidth;
        private int _lastSelectedPillIndex = -1;
        private string _lastTransitionViewKey;
        private bool _hasRendered;
        private bool _isClosing;
        private string _lastStatusLine, _lastHintLine, _lastFooterLine, _lastViewKey, _lastScreenHeader, _lastScreenHeaderGlyph;
        private double _lastOpacity = 0.85;
        private Geometry _lastVectorIcon;
        private ImageSource _lastCustomImage;
        private bool _lastIsRecordingAccent;
        private IReadOnlyList<ApexFluxOverlayPill> _lastPills;
        private IReadOnlyList<ApexFluxOverlayFooterChip> _lastFooterChips;
        private IReadOnlyList<ApexFluxOverlaySection> _lastSections;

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
                Width = 26,
                Height = 26,
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed,
            };
            RenderOptions.SetBitmapScalingMode(_customImage, BitmapScalingMode.HighQuality);

            var iconGrid = new Grid();
            iconGrid.Children.Add(_vectorIcon);
            iconGrid.Children.Add(_customImage);

            _iconBox = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(90, 59, 130, 246)),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = iconGrid,
            };

            _statusText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(245, 247, 255)),
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 500,
                Text = "● ApexFlux Calibrating..."
            };

            _hintText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(184, 196, 222)),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 500,
                Text = "Press Ctrl+Shift+F10 to Stop & Apply"
            };

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(_statusText);
            textStack.Children.Add(_hintText);

            _headerGlyph = new TextBlock
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            _headerText = new TextBlock
            {
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            };

            _headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 4),
                Visibility = Visibility.Collapsed,
            };
            _headerRow.Children.Add(_headerGlyph);
            _headerRow.Children.Add(_headerText);

            _confirmBannerText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(187, 247, 208)),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 500,
            };

            _confirmBanner = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(48, 74, 222, 128)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(165, 74, 222, 128)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 0, 5),
                Visibility = Visibility.Collapsed,
                Child = _confirmBannerText,
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_iconBox);
            row.Children.Add(textStack);

            _leftArrow = new TextBlock
            {
                Text = "◀",
                FontSize = 11,
                Width = 14,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            _rightArrow = new TextBlock
            {
                Text = "▶",
                FontSize = 11,
                Width = 14,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            _pillScrollTransform = new TranslateTransform(0, 0);
            _pillStrip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                RenderTransform = _pillScrollTransform,
            };

            _pillCanvas = new Canvas
            {
                ClipToBounds = true,
                Height = 28,
            };
            _pillCanvas.Children.Add(_pillStrip);

            _pillViewport = new Border
            {
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(4, 2, 4, 2),
                Child = _pillCanvas,
            };

            _pillBarGrid = new Grid
            {
                Margin = new Thickness(0, 5, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            _pillBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _pillBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _pillBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_leftArrow, 0);
            Grid.SetColumn(_pillViewport, 1);
            Grid.SetColumn(_rightArrow, 2);
            _pillBarGrid.Children.Add(_leftArrow);
            _pillBarGrid.Children.Add(_pillViewport);
            _pillBarGrid.Children.Add(_rightArrow);

            _sectionsPanel = new StackPanel
            {
                Margin = new Thickness(0, 7, 0, 1),
                Visibility = Visibility.Collapsed,
            };

            _footerDivider = new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.FromArgb(44, 255, 255, 255)),
                Margin = new Thickness(0, 7, 0, 5),
                Visibility = Visibility.Collapsed,
            };

            _footerWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                MaxWidth = 540,
                Visibility = Visibility.Collapsed,
            };

            _footerText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(164, 184, 216)),
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 540,
                Visibility = Visibility.Collapsed,
            };

            _contentStack = new StackPanel();
            _contentStack.Children.Add(_headerRow);
            _contentStack.Children.Add(_confirmBanner);
            _contentStack.Children.Add(row);
            _contentStack.Children.Add(_pillBarGrid);
            _contentStack.Children.Add(_sectionsPanel);
            _contentStack.Children.Add(_footerDivider);
            _contentStack.Children.Add(_footerWrap);
            _contentStack.Children.Add(_footerText);

            _rootBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(228, 16, 22, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(210, 96, 165, 250)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 8, 13, 8),
                Child = _contentStack,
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
            _bannerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
            _bannerTimer.Tick += (_, _) =>
            {
                _bannerTimer.Stop();
                int gen = _bannerGeneration;
                var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(600))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                };
                fade.Completed += (_, _) =>
                {
                    if (gen != _bannerGeneration) return;
                    _confirmBanner.BeginAnimation(OpacityProperty, null);
                    _confirmBanner.Visibility = Visibility.Collapsed;
                    PositionTopRight();
                };
                _confirmBanner.BeginAnimation(OpacityProperty, fade);
            };

            ThemeManager.Applied += OnThemeApplied;
            Closed += (_, _) =>
            {
                _bannerTimer.Stop();
                ThemeManager.Applied -= OnThemeApplied;
            };
        }

        public void ShowConfirmationBanner(string message, double holdMs = 2600, double fadeOutMs = 600)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            _bannerGeneration++;
            _bannerTimer.Stop();
            _confirmBanner.BeginAnimation(OpacityProperty, null);
            _confirmBannerText.Text = message;
            _confirmBanner.Opacity = 1.0;
            _confirmBanner.Visibility = Visibility.Visible;
            _bannerTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(holdMs, 600, 6000));
            _bannerTimer.Start();
            PositionTopRight();
        }

        private void OnThemeApplied(object sender, EventArgs e)
        {
            if (!_hasRendered || _isClosing) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnThemeApplied(sender, e));
                return;
            }
            if (!_hasRendered || _isClosing || !IsVisible) return;
            UpdateStatus(
                _lastStatusLine,
                _lastHintLine,
                _lastOpacity,
                _lastVectorIcon,
                _lastCustomImage,
                _lastIsRecordingAccent,
                _lastFooterLine,
                _lastPills,
                _lastFooterChips,
                _lastViewKey,
                _lastSections,
                _lastScreenHeader,
                _lastScreenHeaderGlyph);
        }

        private static Color BlendColor(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return Color.FromRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static double ColorLuminance(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

        private static Color EnsureDarkBg(Color ground)
        {
            var fallback = Color.FromRgb(16, 22, 38);
            if (ground.A == 0) return fallback;
            double lum = ColorLuminance(ground);
            if (lum <= 42) return ground;
            return BlendColor(fallback, ground, 0.22);
        }

        private static Color EnsureReadableFg(Color c, Color fallback)
        {
            if (c.A == 0) return fallback;
            double lum = ColorLuminance(c);
            if (lum >= 130) return c;
            double lift = Math.Clamp((135 - lum) / 145.0, 0.18, 0.65);
            return BlendColor(c, Colors.White, lift);
        }

        private static Color ToneColor(ApexFluxOverlayChipTone tone, Color themeAccent, Color themeSecondary) => tone switch
        {
            ApexFluxOverlayChipTone.Navigate => themeAccent,
            ApexFluxOverlayChipTone.Confirm => Color.FromRgb(74, 222, 128),
            ApexFluxOverlayChipTone.Option => themeSecondary,
            ApexFluxOverlayChipTone.Danger => Color.FromRgb(248, 113, 113),
            _ => Color.FromRgb(186, 200, 226),
        };

        private static UIElement BuildActionChip(ApexFluxOverlayFooterChip chip, Color toneColor)
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 1.5, 11, 1.5),
            };
            if (!string.IsNullOrEmpty(chip.Glyph))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = chip.Glyph,
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(toneColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                });
            }

            string text = chip.Text ?? string.Empty;
            int colonIdx = text.IndexOf(':');
            if (colonIdx > 0 && colonIdx + 1 < text.Length)
            {
                string mappingPart = text[..(colonIdx + 1)];
                string actionPart = text[(colonIdx + 1)..];
                var tb = new TextBlock
                {
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                tb.Inlines.Add(new System.Windows.Documents.Run(mappingPart)
                {
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                });
                tb.Inlines.Add(new System.Windows.Documents.Run(actionPart)
                {
                    Foreground = new SolidColorBrush(toneColor),
                });
                sp.Children.Add(tb);
            }
            else
            {
                sp.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(toneColor),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            return sp;
        }

        public void UpdateStatus(
            string statusLine,
            string hintLine = null,
            double opacity = 0.85,
            Geometry vectorIcon = null,
            ImageSource customImage = null,
            bool isRecordingAccent = false,
            string footerLine = null,
            IReadOnlyList<ApexFluxOverlayPill> pills = null,
            IReadOnlyList<ApexFluxOverlayFooterChip> footerChips = null,
            string viewKey = null,
            IReadOnlyList<ApexFluxOverlaySection> sections = null,
            string screenHeader = null,
            string screenHeaderGlyph = null)
        {
            bool viewSwitched = !string.Equals(viewKey, _lastViewKey, StringComparison.Ordinal);
            _isClosing = false;
            _hasRendered = true;
            _lastStatusLine = statusLine;
            _lastHintLine = hintLine;
            _lastOpacity = opacity;
            _lastVectorIcon = vectorIcon;
            _lastCustomImage = customImage;
            _lastIsRecordingAccent = isRecordingAccent;
            _lastFooterLine = footerLine;
            _lastPills = pills;
            _lastFooterChips = footerChips;
            _lastViewKey = viewKey;
            _lastSections = sections;
            _lastScreenHeader = screenHeader;
            _lastScreenHeaderGlyph = screenHeaderGlyph;

            _fadeGeneration++;
            BeginAnimation(OpacityProperty, null);
            Opacity = Math.Clamp(opacity, 0.25, 1.0);

            var seeds = ThemeManager.ActiveSeeds;
            Color bgBase = EnsureDarkBg(seeds?.Background ?? default);
            Color themeAccent = EnsureReadableFg(seeds?.Accent ?? default, Color.FromRgb(56, 189, 248));
            Color themeSecondary = EnsureReadableFg(
                seeds?.Secondary is { A: > 0 } secColor ? secColor : (seeds?.Attention ?? default),
                Color.FromRgb(251, 191, 36));
            Color hintTint = BlendColor(Color.FromRgb(198, 210, 232), themeAccent, 0.22);

            _rootBorder.Background = new SolidColorBrush(Color.FromArgb(230, bgBase.R, bgBase.G, bgBase.B));
            _rootBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(isRecordingAccent ? (byte)230 : (byte)200, themeAccent.R, themeAccent.G, themeAccent.B));
            _iconBox.Background = new SolidColorBrush(Color.FromArgb(72, themeAccent.R, themeAccent.G, themeAccent.B));
            _vectorIcon.Fill = new SolidColorBrush(themeAccent);
            _statusText.Foreground = Brushes.White;
            _hintText.Foreground = new SolidColorBrush(hintTint);

            if (!string.IsNullOrEmpty(viewKey) && !string.Equals(viewKey, _lastTransitionViewKey, StringComparison.Ordinal))
            {
                _lastTransitionViewKey = viewKey;
                var fade = new DoubleAnimation(0.20, 1.0, TimeSpan.FromMilliseconds(600))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                };
                _contentStack.BeginAnimation(OpacityProperty, fade);
            }
            else if (string.IsNullOrEmpty(viewKey))
            {
                _lastTransitionViewKey = null;
                _contentStack.BeginAnimation(OpacityProperty, null);
                _contentStack.Opacity = 1.0;
            }

            if (string.IsNullOrEmpty(viewKey) || !string.Equals(viewKey, _lastSizeLockViewKey, StringComparison.Ordinal))
            {
                _lastSizeLockViewKey = viewKey;
                _lockedCardMinWidth = 0;
                _rootBorder.MinWidth = 0;
            }

            if (viewSwitched)
            {
                _bannerGeneration++;
                _bannerTimer.Stop();
                _confirmBanner.BeginAnimation(OpacityProperty, null);
                _confirmBanner.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(screenHeader))
            {
                _headerText.Text = screenHeader;
                _headerText.Foreground = new SolidColorBrush(themeAccent);
                _headerGlyph.Text = screenHeaderGlyph ?? string.Empty;
                _headerGlyph.Foreground = new SolidColorBrush(themeAccent);
                _headerGlyph.Visibility = string.IsNullOrEmpty(screenHeaderGlyph) ? Visibility.Collapsed : Visibility.Visible;
                _headerRow.Visibility = Visibility.Visible;
                if (string.IsNullOrWhiteSpace(statusLine))
                {
                    _statusText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _statusText.Visibility = Visibility.Visible;
                    _statusText.FontSize = 12.5;
                    _statusText.FontWeight = FontWeights.SemiBold;
                }
            }
            else
            {
                _headerRow.Visibility = Visibility.Collapsed;
                _statusText.Visibility = Visibility.Visible;
                _statusText.FontSize = 15;
                _statusText.FontWeight = FontWeights.Bold;
            }

            _statusText.Text = statusLine ?? string.Empty;
            if (hintLine != null) _hintText.Text = hintLine;

            // Horizontal pill bar with fixed viewport width per screen + damped-oscillator slide/bounce
            _pillStrip.Children.Clear();
            if (pills != null && pills.Count > 0)
            {
                const int maxVisible = 4;
                int selectedIdx = 0;
                for (int i = 0; i < pills.Count; i++)
                {
                    if (pills[i].IsSelected) { selectedIdx = i; break; }
                }

                bool viewChanged = !string.Equals(viewKey, _lastPillViewKey, StringComparison.Ordinal);
                if (viewChanged)
                {
                    _lastPillViewKey = viewKey;
                    _pillScrollOffsetX = 0;
                    _lastSelectedPillIndex = -1;
                }

                var pillLeft = new double[pills.Count];
                var pillRight = new double[pills.Count];
                double cumW = 0;
                double maxH = 24;
                var infinity = new Size(double.PositiveInfinity, double.PositiveInfinity);

                for (int i = 0; i < pills.Count; i++)
                {
                    var pill = pills[i];
                    Color accent = pill.IsReordering
                        ? themeSecondary
                        : (pill.Tone != ApexFluxOverlayChipTone.Neutral ? ToneColor(pill.Tone, themeAccent, themeSecondary) : themeAccent);
                    byte bgA = pill.IsSelected ? (byte)75 : (byte)32;
                    byte bdA = pill.IsSelected ? (byte)220 : (byte)70;
                    double gap = i < pills.Count - 1 ? 6.0 : 0.0;
                    var pillBorder = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(bgA, accent.R, accent.G, accent.B)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(bdA, accent.R, accent.G, accent.B)),
                        BorderThickness = new Thickness(pill.IsSelected ? 1.3 : 1.0),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 3, 8, 3),
                        Margin = new Thickness(0, 0, gap, 0),
                        Child = new TextBlock
                        {
                            Text = pill.IsReordering ? $"◀ {pill.Label} ▶" : pill.Label,
                            Foreground = new SolidColorBrush(pill.IsSelected ? Colors.White : Color.FromRgb(203, 213, 225)),
                            FontSize = 11,
                            FontWeight = pill.IsSelected ? FontWeights.SemiBold : FontWeights.Normal,
                        },
                    };
                    pillBorder.Measure(infinity);
                    double totalW = pillBorder.DesiredSize.Width;
                    maxH = Math.Max(maxH, pillBorder.DesiredSize.Height);
                    pillLeft[i] = cumW;
                    pillRight[i] = cumW + Math.Max(0, totalW - gap);
                    cumW += totalW;
                    _pillStrip.Children.Add(pillBorder);
                }

                double totalStripWidth = cumW;
                _pillStrip.Measure(infinity);
                _pillCanvas.Height = Math.Ceiling(maxH + 2);

                if (viewChanged || _lockedViewportWidth <= 0)
                {
                    if (pills.Count <= maxVisible && totalStripWidth <= 525)
                    {
                        // Reserve ~4px per pill for SemiBold growth when selection changes so <=4 pills never trigger false scroll arrows
                        _lockedViewportWidth = Math.Ceiling(Math.Min(560, totalStripWidth + pills.Count * 4.0));
                    }
                    else
                    {
                        double maxWindowW = 0;
                        int lastWinStart = Math.Max(0, pills.Count - maxVisible);
                        for (int s = 0; s <= lastWinStart; s++)
                        {
                            int e = Math.Min(pills.Count - 1, s + maxVisible - 1);
                            maxWindowW = Math.Max(maxWindowW, pillRight[e] - pillLeft[s]);
                        }
                        _lockedViewportWidth = Math.Ceiling(Math.Clamp(maxWindowW + 6.0, 320, 560));
                    }
                }

                _pillCanvas.Width = _lockedViewportWidth;
                _pillViewport.Width = _lockedViewportWidth + 8;

                double maxOffset = Math.Max(0, totalStripWidth + 2 - _lockedViewportWidth);
                _pillScrollOffsetX = Math.Clamp(_pillScrollOffsetX, 0, maxOffset);
                if (pillRight[selectedIdx] + 2 > _pillScrollOffsetX + _lockedViewportWidth)
                    _pillScrollOffsetX = pillRight[selectedIdx] + 2 - _lockedViewportWidth;
                else if (pillLeft[selectedIdx] < _pillScrollOffsetX)
                    _pillScrollOffsetX = pillLeft[selectedIdx];
                _pillScrollOffsetX = Math.Clamp(_pillScrollOffsetX, 0, maxOffset);

                bool hasOverflow = pills.Count > maxVisible || totalStripWidth > _lockedViewportWidth + 2.0;
                _leftArrow.Foreground = new SolidColorBrush(themeAccent);
                _rightArrow.Foreground = new SolidColorBrush(themeAccent);
                _leftArrow.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
                _rightArrow.Visibility = hasOverflow ? Visibility.Visible : Visibility.Collapsed;
                if (hasOverflow)
                {
                    _leftArrow.Opacity = _pillScrollOffsetX > 1.0 ? 1.0 : 0.18;
                    _rightArrow.Opacity = _pillScrollOffsetX < maxOffset - 1.0 ? 1.0 : 0.18;
                }

                double targetX = -_pillScrollOffsetX;
                if (viewChanged)
                {
                    _pillScrollTransform.BeginAnimation(TranslateTransform.XProperty, null);
                    _pillScrollTransform.X = targetX;
                }
                else if (Math.Abs(_pillScrollTransform.X - targetX) > 0.5)
                {
                    var slideAnim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(380))
                    {
                        EasingFunction = new ElasticEase
                        {
                            Oscillations = 1,
                            Springiness = 5.2,
                            EasingMode = EasingMode.EaseOut,
                        },
                    };
                    _pillScrollTransform.BeginAnimation(TranslateTransform.XProperty, slideAnim);
                }

                if (!viewChanged && selectedIdx != _lastSelectedPillIndex && selectedIdx >= 0 && selectedIdx < _pillStrip.Children.Count)
                {
                    var selBorder = (Border)_pillStrip.Children[selectedIdx];
                    var scale = new ScaleTransform(0.93, 0.93);
                    selBorder.RenderTransformOrigin = new Point(0.5, 0.5);
                    selBorder.RenderTransform = scale;
                    var bounceAnim = new DoubleAnimation(0.93, 1.0, TimeSpan.FromMilliseconds(300))
                    {
                        EasingFunction = new ElasticEase
                        {
                            Oscillations = 1,
                            Springiness = 5.0,
                            EasingMode = EasingMode.EaseOut,
                        },
                    };
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, bounceAnim);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, bounceAnim);
                }
                _lastSelectedPillIndex = selectedIdx;

                _pillBarGrid.Visibility = Visibility.Visible;
            }
            else
            {
                _pillBarGrid.Visibility = Visibility.Collapsed;
            }

            // Structured horizontal sections (used by Cheat Sheet & ready guide)
            _sectionsPanel.Children.Clear();
            if (sections != null && sections.Count > 0)
            {
                for (int s = 0; s < sections.Count; s++)
                {
                    var sec = sections[s];
                    var secRow = new DockPanel
                    {
                        Margin = new Thickness(0, s == 0 ? 0 : 4, 0, 0),
                    };
                    var hdrBorder = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(40, themeAccent.R, themeAccent.G, themeAccent.B)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(110, themeAccent.R, themeAccent.G, themeAccent.B)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(0, 1, 8, 1),
                        MinWidth = 74,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = sec.Header ?? string.Empty,
                            FontSize = 9.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(themeAccent),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    DockPanel.SetDock(hdrBorder, Dock.Left);
                    secRow.Children.Add(hdrBorder);

                    var wrap = new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        MaxWidth = 460,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    if (sec.Items != null)
                    {
                        foreach (var item in sec.Items)
                            wrap.Children.Add(BuildActionChip(item, ToneColor(item.Tone, themeAccent, themeSecondary)));
                    }
                    secRow.Children.Add(wrap);
                    _sectionsPanel.Children.Add(secRow);
                }
                _sectionsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                _sectionsPanel.Visibility = Visibility.Collapsed;
            }

            // Structured colour-coded footer chips take priority over plain footerLine
            _footerWrap.Children.Clear();
            if (footerChips != null && footerChips.Count > 0)
            {
                foreach (var chip in footerChips)
                    _footerWrap.Children.Add(BuildActionChip(chip, ToneColor(chip.Tone, themeAccent, themeSecondary)));

                _footerDivider.Visibility = Visibility.Visible;
                _footerWrap.Visibility = Visibility.Visible;
                _footerText.Visibility = Visibility.Collapsed;
            }
            else if (!string.IsNullOrWhiteSpace(footerLine))
            {
                _footerText.Text = footerLine;
                _footerText.Foreground = footerLine.Contains("⚠", StringComparison.Ordinal)
                    ? new SolidColorBrush(Color.FromRgb(242, 184, 75))
                    : new SolidColorBrush(hintTint);
                _footerDivider.Visibility = Visibility.Visible;
                _footerText.Visibility = Visibility.Visible;
                _footerWrap.Visibility = Visibility.Collapsed;
            }
            else
            {
                _footerDivider.Visibility = Visibility.Collapsed;
                _footerText.Visibility = Visibility.Collapsed;
                _footerWrap.Visibility = Visibility.Collapsed;
            }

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
            if (!string.IsNullOrEmpty(viewKey) && _lockedCardMinWidth <= 0 && _rootBorder.ActualWidth > 0)
            {
                _lockedCardMinWidth = Math.Ceiling(_rootBorder.ActualWidth);
                _rootBorder.MinWidth = _lockedCardMinWidth;
                PositionTopRight();
            }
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
            _isClosing = true;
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
