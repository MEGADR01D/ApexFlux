using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PadForge.Common;
using PadForge.Common.Input.ApexFlux;
using PadForge.Engine.ApexFlux;
using PadForge.Services;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge.Controls
{
    internal sealed class ApexFluxTourStep
    {
        public int IntroducedMilestone { get; init; } = 1;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public FrameworkElement Target { get; init; }
        public FrameworkElement PeerTarget { get; init; }
        public bool PreserveScrollFromPrevious { get; init; }
        public bool PreferAbove { get; init; }
        public bool ShowShortcutStatus { get; init; }
    }

    /// <summary>
    /// Interactive spotlight vignette overlay and Welcome / What's New splash for the ApexFlux tab.
    /// Hosts both the branded initial splash (with live HidHide status and shortcut readiness)
    /// and a step-by-step dark vignette cutout highlighting each ApexFlux card.
    /// </summary>
    internal sealed class ApexFluxTourOverlay : Grid
    {
        private readonly Border _splashBackdrop;
        private readonly Border _splashCard;
        private readonly TextBlock _splashTitle;
        private readonly TextBlock _splashSubtitle;
        private readonly Border _hidHideBadge;
        private readonly TextBlock _hidHideStatusText;
        private readonly Button _openDriversBtn;
        private readonly StackPanel _splashShortcutsPanel;
        private readonly Button _startTourBtn;
        private readonly Button _armOverlayBtn;
        private readonly Button _skipSplashBtn;

        private readonly Grid _vignetteLayer;
        private readonly Path _vignettePath;
        private readonly Border _spotlightRing;
        private readonly Border _calloutCard;
        private readonly TextBlock _calloutStepLabel;
        private readonly TextBlock _calloutTitle;
        private readonly TextBlock _calloutBody;
        private readonly TextBlock _calloutShortcuts;
        private readonly Button _backBtn;
        private readonly Button _nextBtn;
        private readonly Button _skipTourBtn;

        private DeviceSlotConfig _deviceConfig;
        private ScrollViewer _scrollViewer;
        private readonly List<ApexFluxTourStep> _activeSteps = new();
        private readonly HashSet<FoldPart> _temporarilyExpandedFolds = new();
        private int _stepIndex = -1;
        private int _baselineMilestone;
        private bool _sessionReplay;

        public ApexFluxTourOverlay()
        {
            Visibility = Visibility.Collapsed;
            Background = Brushes.Transparent;

            // ── 1. Welcome / What's New Splash ───────────────────────────────────
            _splashBackdrop = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(208, 6, 10, 22)),
                Padding = new Thickness(24),
                Visibility = Visibility.Collapsed,
            };

            var splashRoot = new StackPanel();

            // Header with logo + gradient pill
            var headerPanel = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 14),
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, 24, 196, 255)),
                BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush(
                    Color.FromRgb(14, 24, 52),
                    Color.FromRgb(26, 20, 56),
                    new Point(0, 0),
                    new Point(1, 1)),
            };
            var headerRow = new DockPanel();
            var iconImg = new Image
            {
                Width = 54,
                Height = 54,
                Margin = new Thickness(0, 0, 16, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            try
            {
                iconImg.Source = new BitmapImage(new Uri("pack://application:,,,/Resources/PadForge-icon.png", UriKind.Absolute));
            }
            catch { }
            DockPanel.SetDock(iconImg, Dock.Left);
            headerRow.Children.Add(iconImg);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _splashTitle = new TextBlock
            {
                Text = $"Welcome to ApexFlux {BuildIdentity.VersionText(BuildIdentity.Version)}",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
            };
            _splashSubtitle = new TextBlock
            {
                Text = "Zero-hook Flydigi Apex 5 adaptive triggers, combat loadouts & 12-zone RGB",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(166, 212, 255)),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            titleStack.Children.Add(_splashTitle);
            titleStack.Children.Add(_splashSubtitle);
            headerRow.Children.Add(titleStack);
            headerPanel.Child = headerRow;
            splashRoot.Children.Add(headerPanel);

            // Highlights / Release Notes summary
            splashRoot.Children.Add(new TextBlock
            {
                Text = $"Release Notes ({BuildIdentity.VersionText(BuildIdentity.Version)})",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(2, 0, 2, 4),
            });

            var highlights = new TextBlock
            {
                Text =
                    "• DualSense priority + 3-band combat & racing pedal triggers whenever a game has no native triggers.\n" +
                    "• Unified Shortcuts & 4-Paddle Tap/Hold defaults (L1 Top-Left, L2 Bottom-Left, R1 Top-Right, R2 Bottom-Right) & Overlay Main Menu.\n" +
                    "• Temporary Loadouts kept for 3 days across restarts, plus 1-step Undo history, Weapon Swap Rules & 12-zone RGB.",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 246)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Margin = new Thickness(2, 0, 2, 12),
            };
            splashRoot.Children.Add(highlights);

            // HidHide live readiness banner
            _hidHideBadge = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 12),
            };
            var hidRow = new DockPanel();
            _openDriversBtn = new Button
            {
                Content = "Open Settings → Drivers",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _openDriversBtn.Click += (_, _) => OpenSettingsDriversFromSplash();
            DockPanel.SetDock(_openDriversBtn, Dock.Right);
            hidRow.Children.Add(_openDriversBtn);

            _hidHideStatusText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            hidRow.Children.Add(_hidHideStatusText);
            _hidHideBadge.Child = hidRow;
            splashRoot.Children.Add(_hidHideBadge);

            // Shortcut readiness box
            var shortcutBox = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(160, 18, 25, 44)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 148, 163, 184)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 16),
            };
            var scOuter = new StackPanel();
            scOuter.Children.Add(new TextBlock
            {
                Text = "Your Current Shortcut Bindings",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(220, 232, 255)),
                Margin = new Thickness(0, 0, 0, 6),
            });
            _splashShortcutsPanel = new StackPanel();
            scOuter.Children.Add(_splashShortcutsPanel);
            shortcutBox.Child = scOuter;
            splashRoot.Children.Add(shortcutBox);

            // Footer action buttons
            var btnRow = new DockPanel();
            _skipSplashBtn = new Button
            {
                Content = "Skip",
                Padding = new Thickness(14, 7, 14, 7),
            };
            _skipSplashBtn.Click += (_, _) => FinishTour(markDone: true);
            DockPanel.SetDock(_skipSplashBtn, Dock.Left);
            btnRow.Children.Add(_skipSplashBtn);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _armOverlayBtn = new Button
            {
                Content = "Show Guide on Game Launch",
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Automatically show your shortcut cheat-sheet in the corner overlay the next time a game takes focus.",
            };
            _armOverlayBtn.Click += (_, _) =>
            {
                ApexFluxCalibrationService.ArmGameFocusOverlayGuide();
                FinishTour(markDone: true);
            };

            _startTourBtn = new Button
            {
                Content = "Start Interactive Tour",
                Padding = new Thickness(16, 7, 16, 7),
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromRgb(24, 152, 228)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 204, 255)),
            };
            _startTourBtn.Click += (_, _) => BeginSpotlightSteps();

            rightBtns.Children.Add(_armOverlayBtn);
            rightBtns.Children.Add(_startTourBtn);
            btnRow.Children.Add(rightBtns);
            splashRoot.Children.Add(btnRow);

            _splashCard = new Border
            {
                MaxWidth = 680,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromRgb(15, 21, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(170, 24, 196, 255)),
                BorderThickness = new Thickness(1.3),
                Padding = new Thickness(22),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 32,
                    ShadowDepth = 8,
                    Opacity = 0.65,
                },
                Child = splashRoot,
            };
            _splashBackdrop.Child = _splashCard;
            Children.Add(_splashBackdrop);

            // ── 2. Vignette Cutout Layer + Callout Card ──────────────────────────
            _vignetteLayer = new Grid { Visibility = Visibility.Collapsed };
            _vignettePath = new Path
            {
                Fill = new SolidColorBrush(Color.FromArgb(204, 6, 10, 20)),
                IsHitTestVisible = true,
            };
            _vignetteLayer.Children.Add(_vignettePath);

            _spotlightRing = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(24, 196, 255)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(10),
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(24, 196, 255),
                    BlurRadius = 16,
                    ShadowDepth = 0,
                    Opacity = 0.6,
                },
            };
            _vignetteLayer.Children.Add(_spotlightRing);

            _calloutStepLabel = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(86, 206, 255)),
                Margin = new Thickness(0, 0, 0, 3),
            };
            _calloutTitle = new TextBlock
            {
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6),
            };
            _calloutBody = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(220, 228, 244)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
            };
            _calloutShortcuts = new TextBlock
            {
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 196, 100)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed,
            };

            var calloutBtns = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            _skipTourBtn = new Button { Content = "Skip Tour", Padding = new Thickness(10, 5, 10, 5) };
            _skipTourBtn.Click += (_, _) => FinishTour(markDone: true);
            DockPanel.SetDock(_skipTourBtn, Dock.Left);
            calloutBtns.Children.Add(_skipTourBtn);

            var navBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _backBtn = new Button { Content = "Back", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
            _backBtn.Click += (_, _) => ShowStep(_stepIndex - 1);
            _nextBtn = new Button
            {
                Content = "Next",
                Padding = new Thickness(14, 5, 14, 5),
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromRgb(24, 152, 228)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 204, 255)),
            };
            _nextBtn.Click += (_, _) =>
            {
                if (_stepIndex + 1 < _activeSteps.Count) ShowStep(_stepIndex + 1);
                else FinishTour(markDone: true);
            };
            navBtns.Children.Add(_backBtn);
            navBtns.Children.Add(_nextBtn);
            calloutBtns.Children.Add(navBtns);

            var calloutStack = new StackPanel();
            calloutStack.Children.Add(_calloutStepLabel);
            calloutStack.Children.Add(_calloutTitle);
            calloutStack.Children.Add(_calloutBody);
            calloutStack.Children.Add(_calloutShortcuts);
            calloutStack.Children.Add(calloutBtns);

            _calloutCard = new Border
            {
                Width = 440,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromRgb(18, 25, 44)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(200, 130, 110, 255)),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(16),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 24,
                    ShadowDepth = 6,
                    Opacity = 0.7,
                },
                Child = calloutStack,
            };
            _vignetteLayer.Children.Add(_calloutCard);
            Children.Add(_vignetteLayer);

            SizeChanged += (_, _) =>
            {
                if (_vignetteLayer.Visibility == Visibility.Visible && _stepIndex >= 0)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                    {
                        ScrollToCurrentStep(allowPreserveScroll: false);
                        UpdateSpotlightGeometry();
                    }));
                }
            };
        }

        public void StartOnboarding(
            DeviceSlotConfig config,
            ScrollViewer scrollViewer,
            IReadOnlyList<ApexFluxTourStep> allSteps,
            bool isSessionReplay,
            int baselineMilestone)
        {
            _deviceConfig = config;
            _scrollViewer = scrollViewer;
            _sessionReplay = isSessionReplay;
            _baselineMilestone = baselineMilestone;

            _activeSteps.Clear();
            int filterBaseline = isSessionReplay ? 0 : baselineMilestone;
            if (allSteps != null)
            {
                foreach (var s in allSteps)
                {
                    if (s?.Target != null && s.IntroducedMilestone > filterBaseline)
                        _activeSteps.Add(s);
                }
            }

            if (_scrollViewer != null)
                _scrollViewer.ScrollChanged -= ScrollViewer_ScrollChanged;
            if (_scrollViewer != null)
                _scrollViewer.ScrollChanged += ScrollViewer_ScrollChanged;

            bool isUpdateOnly = !isSessionReplay && baselineMilestone > 0 && baselineMilestone < ApexFluxOnboardingState.CurrentMilestone;
            string ver = BuildIdentity.VersionText(BuildIdentity.Version);
            _splashTitle.Text = isUpdateOnly
                ? $"What's New in ApexFlux {ver}"
                : $"Welcome to ApexFlux {ver}";
            _splashSubtitle.Text = isUpdateOnly
                ? "Highlights added since your previous onboarding — your saved settings remain intact."
                : "Zero-hook Flydigi Apex 5 adaptive triggers, combat loadouts & 12-zone RGB";

            RefreshSplashReadiness();

            _stepIndex = -1;
            _vignetteLayer.Visibility = Visibility.Collapsed;
            _splashBackdrop.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
        }

        private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_vignetteLayer.Visibility == Visibility.Visible && _stepIndex >= 0)
                UpdateSpotlightGeometry();
        }

        private void RefreshSplashReadiness()
        {
            bool hidOk = DriverInstaller.TryGetHidHideStatus(out string hidVer);
            bool inverseOn = hidOk && HidHideController.TryGetInverse(out bool inv) && inv;
            if (hidOk && !inverseOn)
            {
                _hidHideBadge.Background = new SolidColorBrush(Color.FromArgb(40, 34, 197, 94));
                _hidHideBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 74, 222, 128));
                _hidHideStatusText.Foreground = new SolidColorBrush(Color.FromRgb(167, 243, 208));
                _hidHideStatusText.Text = $"✓ HidHide {hidVer ?? "Ready"} detected — ApexFlux auto-whitelists itself cleanly.";
                _openDriversBtn.Visibility = Visibility.Collapsed;
            }
            else if (hidOk && inverseOn)
            {
                _hidHideBadge.Background = new SolidColorBrush(Color.FromArgb(48, 245, 158, 11));
                _hidHideBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(160, 251, 191, 36));
                _hidHideStatusText.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                _hidHideStatusText.Text = "⚠ HidHide Inverse Application Cloak is ON — uncheck it in HidHide Configuration Client so games don't see double controllers.";
                _openDriversBtn.Visibility = Visibility.Visible;
            }
            else
            {
                _hidHideBadge.Background = new SolidColorBrush(Color.FromArgb(48, 245, 158, 11));
                _hidHideBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(160, 251, 191, 36));
                _hidHideStatusText.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
                _hidHideStatusText.Text = "⚠ HidHide driver is not installed yet — install it in Settings → Drivers so games don't receive double controller input.";
                _openDriversBtn.Visibility = Visibility.Visible;
            }

            _splashShortcutsPanel.Children.Clear();
            void AddShortcutLine(string name, string value)
            {
                bool unmapped = string.IsNullOrWhiteSpace(value);
                var row = new DockPanel { Margin = new Thickness(0, 1.5, 0, 1.5) };
                var valTb = new TextBlock
                {
                    Text = unmapped ? "⚠ Unmapped" : value.Trim(),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = unmapped
                        ? new SolidColorBrush(Color.FromRgb(242, 184, 75))
                        : new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                };
                DockPanel.SetDock(valTb, Dock.Right);
                row.Children.Add(valTb);
                row.Children.Add(new TextBlock
                {
                    Text = name,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(206, 216, 236)),
                    Margin = new Thickness(0, 0, 12, 0),
                });
                _splashShortcutsPanel.Children.Add(row);
            }

            static string Fmt(string s) => string.IsNullOrWhiteSpace(s) ? "Unmapped" : s.Trim();

            var cfg = _deviceConfig;
            AddShortcutLine("Overlay Main Menu (L1 Top-Left)", cfg?.ApexFluxOverlayHubHotkey);
            AddShortcutLine("Weapon Swap Rules (L2 Bottom-Left)", cfg?.ApexFluxSwapRulesHotkey);
            AddShortcutLine("Weapon Calibration / Confirm (R1 Top-Right)", cfg?.ApexFluxWeaponCalibrationHotkey);
            AddShortcutLine("Loadout Management (R2 Bottom-Right)", cfg?.ApexFluxNewLoadoutHotkey);
            AddShortcutLine("Game Profile Calibration", cfg?.ApexFluxCalibrationHotkey);
            AddShortcutLine("Cycle Weapon / Cycle Loadout", $"{Fmt(cfg?.ApexFluxWeaponCycleHotkey)} / {Fmt(cfg?.ApexFluxLoadoutCycleHotkey)}");
            AddShortcutLine("Favourite ★1 / Favourite ★2", $"{Fmt(cfg?.ApexFluxLoadoutFav1Hotkey)} / {Fmt(cfg?.ApexFluxLoadoutFav2Hotkey)}");
        }

        private void OpenSettingsDriversFromSplash()
        {
            ApexFluxOnboardingState.PausedForSettingsDrivers = true;
            Visibility = Visibility.Collapsed;
            if (Window.GetWindow(this) is MainWindow mw)
                mw.OpenSettingsDrivers();
        }

        private void BeginSpotlightSteps()
        {
            if (_activeSteps.Count == 0)
            {
                FinishTour(markDone: true);
                return;
            }
            _splashBackdrop.Visibility = Visibility.Collapsed;
            _vignetteLayer.Visibility = Visibility.Visible;
            ShowStep(0);
        }

        private void ShowStep(int idx)
        {
            if (idx < 0 || idx >= _activeSteps.Count)
            {
                FinishTour(markDone: true);
                return;
            }
            _stepIndex = idx;
            var step = _activeSteps[idx];
            _calloutStepLabel.Text = $"STEP {idx + 1} OF {_activeSteps.Count}";
            _calloutTitle.Text = step.Title;
            _calloutBody.Text = step.Description;

            if (step.ShowShortcutStatus && _deviceConfig != null)
            {
                var unmapped = new List<string>();
                if (string.IsNullOrWhiteSpace(_deviceConfig.ApexFluxOverlayHubHotkey)) unmapped.Add("Main Menu");
                if (string.IsNullOrWhiteSpace(_deviceConfig.ApexFluxNewLoadoutHotkey)) unmapped.Add("Loadout Management");
                if (string.IsNullOrWhiteSpace(_deviceConfig.ApexFluxWeaponCycleHotkey)) unmapped.Add("Cycle Weapon");
                if (string.IsNullOrWhiteSpace(_deviceConfig.ApexFluxLoadoutCycleHotkey)) unmapped.Add("Cycle Loadout");

                _calloutShortcuts.Text = unmapped.Count > 0
                    ? $"⚠ Unmapped optional shortcuts: {string.Join(", ", unmapped)} (bind to Back Paddles or Keyboard inside 'Shortcuts & Back Paddles')."
                    : $"✓ Ready (Main Menu: {_deviceConfig.ApexFluxOverlayHubHotkey}, Loadout Management: {_deviceConfig.ApexFluxNewLoadoutHotkey}, Cycle Wpn: {_deviceConfig.ApexFluxWeaponCycleHotkey}, Cycle Loadout: {_deviceConfig.ApexFluxLoadoutCycleHotkey}).";
                _calloutShortcuts.Foreground = unmapped.Count > 0
                    ? new SolidColorBrush(Color.FromRgb(242, 184, 75))
                    : new SolidColorBrush(Color.FromRgb(134, 239, 172));
                _calloutShortcuts.Visibility = Visibility.Visible;
            }
            else
            {
                _calloutShortcuts.Visibility = Visibility.Collapsed;
            }

            _backBtn.Visibility = idx > 0 ? Visibility.Visible : Visibility.Collapsed;
            _nextBtn.Content = idx + 1 < _activeSteps.Count ? "Next" : "Finish";

            if (step.Target is FoldPart fold && !fold.IsExpanded)
            {
                fold.ShowForSearch(true);
                _temporarilyExpandedFolds.Add(fold);
                fold.UpdateLayout();
            }

            ScrollToCurrentStep(allowPreserveScroll: true);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(UpdateSpotlightGeometry));
        }

        private void ScrollToCurrentStep(bool allowPreserveScroll)
        {
            if (_stepIndex < 0 || _stepIndex >= _activeSteps.Count) return;
            var step = _activeSteps[_stepIndex];

            double cardWidth = ActualWidth > 40 ? Math.Min(430, ActualWidth - 32) : 430;
            _calloutCard.Margin = new Thickness(0);
            _calloutCard.Width = cardWidth;
            _calloutCard.Measure(new Size(cardWidth, double.PositiveInfinity));
            double estCh = _calloutCard.DesiredSize.Height > 0 ? _calloutCard.DesiredSize.Height : 210;

            if (_scrollViewer != null && _scrollViewer.Content is FrameworkElement scrollContent)
            {
                try
                {
                    var pt = step.Target.TranslatePoint(new Point(0, 0), scrollContent);
                    bool sideBySide = false;
                    if (step.PeerTarget != null)
                    {
                        var peerPt = step.PeerTarget.TranslatePoint(new Point(0, 0), scrollContent);
                        sideBySide = Math.Abs(pt.Y - peerPt.Y) < 40 && Math.Abs(pt.X - peerPt.X) >= 100;
                    }

                    if (allowPreserveScroll && step.PreserveScrollFromPrevious && sideBySide)
                        return;

                    double padY;
                    if (sideBySide)
                        padY = 24;
                    else if (step.PreferAbove && pt.Y >= estCh + 24)
                        padY = estCh + 24;
                    else
                        padY = 20;

                    double targetOffset = Math.Clamp(pt.Y - padY, 0, Math.Max(0, _scrollViewer.ScrollableHeight));
                    _scrollViewer.ScrollToVerticalOffset(targetOffset);
                    _scrollViewer.UpdateLayout();
                }
                catch
                {
                    step.Target.BringIntoView();
                }
            }
            else
            {
                step.Target.BringIntoView();
            }
        }

        private void UpdateSpotlightGeometry()
        {
            if (_vignetteLayer.Visibility != Visibility.Visible || _stepIndex < 0 || _stepIndex >= _activeSteps.Count)
                return;

            double vw = ActualWidth;
            double vh = ActualHeight;
            if (vw <= 10 || vh <= 10) return;

            var step = _activeSteps[_stepIndex];
            var target = step.Target;
            Point rawTopLeft;
            Rect holeRect;
            try
            {
                rawTopLeft = target.TranslatePoint(new Point(0, 0), this);
                double rawL = rawTopLeft.X - 6;
                double rawT = rawTopLeft.Y - 6;
                double rawR = rawTopLeft.X + target.ActualWidth + 6;
                double rawB = rawTopLeft.Y + target.ActualHeight + 6;
                double l = Math.Clamp(rawL, 6, Math.Max(6, vw - 26));
                double t = Math.Clamp(rawT, 6, Math.Max(6, vh - 26));
                double r = Math.Clamp(rawR, l + 20, Math.Max(l + 20, vw - 6));
                double b = Math.Clamp(rawB, t + 20, Math.Max(t + 20, vh - 6));
                holeRect = new Rect(l, t, r - l, b - t);
            }
            catch
            {
                rawTopLeft = new Point(24, 24);
                holeRect = new Rect(24, 24, Math.Max(200, vw - 48), 160);
            }

            var outerGeom = new RectangleGeometry(new Rect(0, 0, vw, vh));
            var holeGeom = new RectangleGeometry(holeRect, 10, 10);
            _vignettePath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, outerGeom, holeGeom);

            _spotlightRing.Margin = new Thickness(holeRect.Left, holeRect.Top, 0, 0);
            _spotlightRing.Width = Math.Max(20, holeRect.Width);
            _spotlightRing.Height = Math.Max(20, holeRect.Height);

            double cardWidth = Math.Min(430, Math.Max(260, vw - 32));
            _calloutCard.Margin = new Thickness(0);
            _calloutCard.Width = cardWidth;
            _calloutCard.Measure(new Size(cardWidth, double.PositiveInfinity));
            double cw = _calloutCard.DesiredSize.Width > 0 ? _calloutCard.DesiredSize.Width : cardWidth;
            double ch = _calloutCard.DesiredSize.Height > 0 ? _calloutCard.DesiredSize.Height : 210;

            // 1. Genuine side-by-side peer cards (triggers <-> profiles, game libraries <-> backups)
            if (step.PeerTarget != null)
            {
                try
                {
                    var peerTl = step.PeerTarget.TranslatePoint(new Point(0, 0), this);
                    var peerRect = new Rect(peerTl.X, peerTl.Y, step.PeerTarget.ActualWidth, step.PeerTarget.ActualHeight);
                    bool sideBySide = Math.Abs(rawTopLeft.Y - peerTl.Y) < 40
                        && peerRect.Width >= 220
                        && Math.Abs(rawTopLeft.X - peerTl.X) >= 100;
                    if (sideBySide)
                    {
                        double peerCardW = Math.Min(cw, Math.Max(250, peerRect.Width - 20));
                        _calloutCard.Margin = new Thickness(0);
                        _calloutCard.Width = peerCardW;
                        _calloutCard.Measure(new Size(peerCardW, double.PositiveInfinity));
                        cw = _calloutCard.DesiredSize.Width > 0 ? _calloutCard.DesiredSize.Width : peerCardW;
                        ch = _calloutCard.DesiredSize.Height > 0 ? _calloutCard.DesiredSize.Height : ch;

                        // Closer to the focused card than full horizontal centring, while vertically centred on the focused card.
                        double cxPeer = peerRect.Left >= holeRect.Left
                            ? holeRect.Right + 16
                            : holeRect.Left - cw - 16;
                        cxPeer = Math.Clamp(cxPeer, 16, Math.Max(16, vw - cw - 16));
                        double cyPeer = Math.Clamp(holeRect.Top + (holeRect.Height - ch) * 0.5, 16, Math.Max(16, vh - ch - 16));
                        _calloutCard.Margin = new Thickness(cxPeer, cyPeer, 0, 0);
                        return;
                    }
                }
                catch { }
            }

            // 2. Full-width or stacked cards: always horizontally centred, strictly above or below (never to the side)
            double cx = Math.Clamp(holeRect.Left + (holeRect.Width - cw) * 0.5, 16, Math.Max(16, vw - cw - 16));
            double aboveY = holeRect.Top - ch - 14;
            double belowY = holeRect.Bottom + 14;
            bool fitsAbove = aboveY >= 10;
            bool fitsBelow = belowY + ch <= vh - 10;

            double cy;
            if (step.PreferAbove && fitsAbove)
                cy = aboveY;
            else if (!step.PreferAbove && fitsBelow)
                cy = belowY;
            else if (fitsAbove)
                cy = aboveY;
            else if (fitsBelow)
                cy = belowY;
            else
            {
                // Tall card that spans most of viewport: place clear of its header (below header row or near bottom)
                double belowHeaderY = Math.Min(vh - ch - 14, holeRect.Top + 56);
                cy = holeRect.Top >= ch + 20
                    ? Math.Max(12, holeRect.Top - ch - 12)
                    : Math.Clamp(belowHeaderY, 12, Math.Max(12, vh - ch - 12));
            }

            _calloutCard.Margin = new Thickness(cx, cy, 0, 0);
        }

        private void FinishTour(bool markDone)
        {
            if (_scrollViewer != null)
                _scrollViewer.ScrollChanged -= ScrollViewer_ScrollChanged;

            foreach (var fold in _temporarilyExpandedFolds)
                fold.EndSearch();
            _temporarilyExpandedFolds.Clear();

            _splashBackdrop.Visibility = Visibility.Collapsed;
            _vignetteLayer.Visibility = Visibility.Collapsed;
            Visibility = Visibility.Collapsed;
            ApexFluxOnboardingState.PausedForSettingsDrivers = false;
            if (markDone && !_sessionReplay)
                ApexFluxOnboardingState.MarkCompleted(ApexFluxOnboardingState.CurrentMilestone);
        }
    }
}
