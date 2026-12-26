using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.ApexFlux;

namespace PadForge.Controls
{
    /// <summary>
    /// Interactive 16:9 visual editor for the Apex 5 12-zone screen mirroring map.
    /// Supports clicking any zone to select and blink its physical LED, dragging to move,
    /// dragging edges/corners to resize, inline X/Y/W/H/% + LED remapping, optional live
    /// sampled colour tinting, and a collapsible raw string panel.
    /// </summary>
    public sealed class Apex5ZoneMapEditor : UserControl
    {
        public static readonly DependencyProperty LayoutTextProperty = DependencyProperty.Register(
            nameof(LayoutText),
            typeof(string),
            typeof(Apex5ZoneMapEditor),
            new FrameworkPropertyMetadata(
                Apex5RgbZoneMapping.CreateDefault().Serialize(),
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnLayoutTextPropertyChanged));

        public static readonly DependencyProperty DisplayKeyProperty = DependencyProperty.Register(
            nameof(DisplayKey),
            typeof(string),
            typeof(Apex5ZoneMapEditor),
            new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IsLivePreviewActiveProperty = DependencyProperty.Register(
            nameof(IsLivePreviewActive),
            typeof(bool),
            typeof(Apex5ZoneMapEditor),
            new PropertyMetadata(false, OnLivePreviewPropertyChanged));

        public static readonly DependencyProperty IdentifyLedCommandProperty = DependencyProperty.Register(
            nameof(IdentifyLedCommand),
            typeof(ICommand),
            typeof(Apex5ZoneMapEditor),
            new PropertyMetadata(null));

        public static readonly DependencyProperty ResetCommandProperty = DependencyProperty.Register(
            nameof(ResetCommand),
            typeof(ICommand),
            typeof(Apex5ZoneMapEditor),
            new PropertyMetadata(null, OnResetCommandPropertyChanged));

        public string LayoutText
        {
            get => (string)GetValue(LayoutTextProperty);
            set => SetValue(LayoutTextProperty, value);
        }

        public string DisplayKey
        {
            get => (string)GetValue(DisplayKeyProperty);
            set => SetValue(DisplayKeyProperty, value);
        }

        public bool IsLivePreviewActive
        {
            get => (bool)GetValue(IsLivePreviewActiveProperty);
            set => SetValue(IsLivePreviewActiveProperty, value);
        }

        public ICommand IdentifyLedCommand
        {
            get => (ICommand)GetValue(IdentifyLedCommandProperty);
            set => SetValue(IdentifyLedCommandProperty, value);
        }

        public ICommand ResetCommand
        {
            get => (ICommand)GetValue(ResetCommandProperty);
            set => SetValue(ResetCommandProperty, value);
        }

        private sealed record PhysicalLedChoice(int RawLed, string ShortLabel, string FullLabel)
        {
            public override string ToString() => FullLabel;
        }

        private static readonly PhysicalLedChoice[] PhysicalLeds =
        {
            new(1, "1", "1 (Banner L)"),
            new(0, "2", "2 (Banner R)"),
            new(2, "3", "3"),
            new(3, "4", "4"),
            new(4, "5", "5"),
            new(5, "6", "6"),
            new(6, "7", "7"),
            new(7, "8", "8"),
            new(8, "9", "9"),
            new(9, "10", "10"),
            new(10, "11", "11"),
            new(11, "12", "12"),
        };

        [Flags]
        private enum DragEdges
        {
            None = 0,
            Left = 1,
            Right = 2,
            Top = 4,
            Bottom = 8,
            Move = 16,
        }

        private readonly Border _monitorFrame;
        private readonly Canvas _canvas;
        private readonly Border[] _zoneTiles = new Border[Apex5RgbZoneMapping.LedCount];
        private readonly TextBlock[] _zoneLabels = new TextBlock[Apex5RgbZoneMapping.LedCount];
        private readonly Wpf.Ui.Controls.Button _rawToggleBtn;
        private readonly Wpf.Ui.Controls.Button _resetBtn;
        private readonly Border _rawPanel;
        private readonly TextBox _rawTextBox;
        private readonly TextBlock _emptyInspectorHint;
        private readonly WrapPanel _inspectorControls;
        private readonly TextBlock _selectedZoneBadge;
        private readonly ComboBox _ledCombo;
        private readonly TextBox _xBox, _yBox, _wBox, _hBox;
        private readonly Wpf.Ui.Controls.Button _blinkBtn;
        private readonly DispatcherTimer _liveTimer;

        private readonly int[] _liveRgb12 = new int[Apex5RgbZoneMapping.LedCount];
        private Apex5RgbZoneRect[] _workingZones = Apex5RgbZoneMapping.CreateDefault().Zones;
        private int[] _workingLedMap = Apex5RgbZoneMapping.CreateDefault().ZoneToLedIndex;

        private int _selectedZone = -1;
        private bool _suppressLayoutSync;
        private bool _suppressInspectorSync;
        private bool _rawExpanded;

        private bool _isDragging;
        private DragEdges _dragEdges;
        private Point _dragStartPt;
        private Apex5RgbZoneRect _dragStartRect;

        public Apex5ZoneMapEditor()
        {
            var outer = new Grid { Margin = new Thickness(0, 2, 0, 8) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 640 });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var root = new StackPanel();
            Grid.SetColumn(root, 0);
            outer.Children.Add(root);

            // Header bar
            var headerDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
            var titleStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(titleStack, Dock.Left);

            var titleTb = new TextBlock
            {
                Text = "12-Zone Screen Map",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            var subTb = new TextBlock
            {
                Text = "Click a zone to edit & blink its LED · Drag to move or resize (Shift = 1% snap)",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            titleStack.Children.Add(titleTb);
            titleStack.Children.Add(subTb);
            headerDock.Children.Add(titleStack);

            var headerActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(headerActions, Dock.Right);

            _rawToggleBtn = new Wpf.Ui.Controls.Button
            {
                Content = "Raw ▾",
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11.5,
                ToolTip = "Show or hide the raw semicolon-separated x,y,w,h:led string for copy/paste.",
            };
            _rawToggleBtn.Click += (_, _) => ToggleRawPanel();

            _resetBtn = new Wpf.Ui.Controls.Button
            {
                ToolTip = "Reset 12-zone layout to default",
                VerticalAlignment = VerticalAlignment.Center,
            };
            _resetBtn.SetResourceReference(StyleProperty, "ResetButton");
            _resetBtn.Click += (_, _) =>
            {
                if (ResetCommand?.CanExecute(null) == true)
                {
                    ResetCommand.Execute(null);
                }
                else
                {
                    var def = Apex5RgbZoneMapping.CreateDefault();
                    LoadFromMapping(def);
                    CommitWorkingToLayoutText();
                }
            };

            headerActions.Children.Add(_rawToggleBtn);
            headerActions.Children.Add(_resetBtn);
            headerDock.Children.Add(headerActions);
            root.Children.Add(headerDock);

            // 16:9 Interactive Canvas (explicit initial height prevents NaN > 0.5 comparison skipping resize)
            _canvas = new Canvas
            {
                Background = new SolidColorBrush(Color.FromArgb(148, 8, 12, 24)),
                Height = 240,
                ClipToBounds = true,
            };

            _monitorFrame = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Child = _canvas,
            };
            _monitorFrame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            _monitorFrame.SizeChanged += (_, _) =>
            {
                double w = _monitorFrame.ActualWidth;
                if (w > 40)
                {
                    double h = Math.Clamp(Math.Round(w * 9.0 / 16.0), 145, 270);
                    if (double.IsNaN(_canvas.Height) || Math.Abs(_canvas.Height - h) > 0.5)
                    {
                        _canvas.Height = h;
                        RebuildGridAndPositionTiles();
                    }
                    else
                    {
                        RepositionTilesOnly();
                    }
                }
            };
            _canvas.SizeChanged += (_, _) => RebuildGridAndPositionTiles();
            _canvas.MouseLeftButtonDown += OnCanvasBackgroundMouseDown;

            root.Children.Add(_monitorFrame);

            // Inline Selected-Zone Inspector Bar
            var inspectorBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            inspectorBorder.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            inspectorBorder.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

            var inspectorHost = new Grid();

            _emptyInspectorHint = new TextBlock
            {
                Text = "Click any zone on the 16:9 map above to blink its LED, drag/resize its capture box, or remap LED 1–12.",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _emptyInspectorHint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

            _inspectorControls = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            _selectedZoneBadge = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 10, 2),
            };
            _selectedZoneBadge.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");

            _ledCombo = new ComboBox
            {
                MinWidth = 118,
                ItemsSource = PhysicalLeds,
                Margin = new Thickness(0, 2, 10, 2),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Physical Apex 5 LED driven by this screen zone (1-2 = top-left banner, 3-12 = lightbar).",
            };
            _ledCombo.SelectionChanged += OnLedComboSelectionChanged;

            _xBox = CreatePercentInput("Horizontal X start (0-99%)");
            _yBox = CreatePercentInput("Vertical Y start (0-99%)");
            _wBox = CreatePercentInput("Zone width (1-100%)");
            _hBox = CreatePercentInput("Zone height (1-100%)");

            _blinkBtn = new Wpf.Ui.Controls.Button
            {
                Content = "Blink LED",
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(4, 2, 0, 2),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Flash this zone's assigned physical LED white on the Apex 5 for 0.7s.",
            };
            _blinkBtn.Click += (_, _) => BlinkSelectedZoneLed();

            _inspectorControls.Children.Add(_selectedZoneBadge);
            _inspectorControls.Children.Add(MakeFieldLabel("LED"));
            _inspectorControls.Children.Add(_ledCombo);
            _inspectorControls.Children.Add(MakeFieldLabel("X%"));
            _inspectorControls.Children.Add(_xBox);
            _inspectorControls.Children.Add(MakeFieldLabel("Y%"));
            _inspectorControls.Children.Add(_yBox);
            _inspectorControls.Children.Add(MakeFieldLabel("W%"));
            _inspectorControls.Children.Add(_wBox);
            _inspectorControls.Children.Add(MakeFieldLabel("H%"));
            _inspectorControls.Children.Add(_hBox);
            _inspectorControls.Children.Add(_blinkBtn);

            inspectorHost.Children.Add(_emptyInspectorHint);
            inspectorHost.Children.Add(_inspectorControls);
            inspectorBorder.Child = inspectorHost;
            root.Children.Add(inspectorBorder);

            // Collapsible Raw String Box
            _rawPanel = new Border
            {
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Visibility = Visibility.Collapsed,
            };
            _rawTextBox = new TextBox
            {
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = false,
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 11.5,
                ToolTip = "12 semicolon-separated entries: x,y,w,h:ledIndex (normalised 0.0-1.0, LED 0-11)",
            };
            _rawTextBox.LostFocus += (_, _) => CommitRawTextBox();
            _rawTextBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitRawTextBox();
                    e.Handled = true;
                }
            };
            _rawPanel.Child = _rawTextBox;
            root.Children.Add(_rawPanel);

            Content = outer;

            CreateZoneTiles();
            LoadFromMapping(Apex5RgbZoneMapping.ParseOrDefault(LayoutText));

            _liveTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(120),
            };
            _liveTimer.Tick += (_, _) => RefreshVisualState();

            Loaded += (_, _) =>
            {
                RebuildGridAndPositionTiles();
                UpdateLiveTimerState();
            };
            Unloaded += (_, _) => _liveTimer.Stop();
            IsVisibleChanged += (_, _) => UpdateLiveTimerState();
        }

        private TextBox CreatePercentInput(string tooltip)
        {
            var tb = new TextBox
            {
                Width = 46,
                Margin = new Thickness(0, 2, 6, 2),
                Padding = new Thickness(4, 3, 4, 3),
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip,
            };
            tb.LostFocus += (_, _) => CommitInspectorPercentInputs();
            tb.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    CommitInspectorPercentInputs();
                    e.Handled = true;
                }
            };
            return tb;
        }

        private static TextBlock MakeFieldLabel(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 4, 2),
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            return tb;
        }

        private void CreateZoneTiles()
        {
            for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
            {
                int zIdx = i;
                var label = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var badge = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(165, 10, 14, 24)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = label,
                };
                var tile = new Border
                {
                    BorderThickness = new Thickness(1.2),
                    CornerRadius = new CornerRadius(4),
                    Child = badge,
                };

                tile.MouseLeftButtonDown += (s, e) => OnZoneMouseDown(zIdx, e);
                tile.MouseMove += (s, e) => OnZoneMouseMove(zIdx, e);
                tile.MouseLeftButtonUp += (s, e) => OnZoneMouseUp(zIdx, e);
                tile.MouseLeave += (_, _) =>
                {
                    if (!_isDragging) tile.Cursor = Cursors.Arrow;
                };

                _zoneLabels[i] = label;
                _zoneTiles[i] = tile;
                _canvas.Children.Add(tile);
            }
        }

        private static void OnLayoutTextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Apex5ZoneMapEditor ed && !ed._suppressLayoutSync)
            {
                ed.LoadFromMapping(Apex5RgbZoneMapping.ParseOrDefault(e.NewValue as string));
            }
        }

        private static void OnLivePreviewPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Apex5ZoneMapEditor ed)
                ed.UpdateLiveTimerState();
        }

        private static void OnResetCommandPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Apex5ZoneMapEditor ed && ed._resetBtn != null)
                ed._resetBtn.IsEnabled = e.NewValue != null;
        }

        private void UpdateLiveTimerState()
        {
            bool run = IsLoaded && IsVisible && IsLivePreviewActive;
            if (run)
            {
                if (!_liveTimer.IsEnabled) _liveTimer.Start();
            }
            else
            {
                if (_liveTimer.IsEnabled) _liveTimer.Stop();
            }
            RefreshVisualState();
        }

        private void ToggleRawPanel()
        {
            _rawExpanded = !_rawExpanded;
            _rawPanel.Visibility = _rawExpanded ? Visibility.Visible : Visibility.Collapsed;
            _rawToggleBtn.Content = _rawExpanded ? "Raw ▴" : "Raw ▾";
            if (_rawExpanded)
                _rawTextBox.Text = LayoutText ?? string.Empty;
        }

        private void LoadFromMapping(Apex5RgbZoneMapping mapping)
        {
            _workingZones = (Apex5RgbZoneRect[])mapping.Zones.Clone();
            _workingLedMap = (int[])mapping.ZoneToLedIndex.Clone();
            if (_rawExpanded)
                _rawTextBox.Text = LayoutText ?? mapping.Serialize();
            UpdateInspectorFields();
            RefreshVisualState();
        }

        private void CommitWorkingToLayoutText()
        {
            string serialized = new Apex5RgbZoneMapping(_workingZones, _workingLedMap).Serialize();
            if (_rawExpanded)
                _rawTextBox.Text = serialized;
            if (string.Equals(serialized, LayoutText, StringComparison.Ordinal))
                return;
            _suppressLayoutSync = true;
            try
            {
                SetCurrentValue(LayoutTextProperty, serialized);
            }
            finally
            {
                _suppressLayoutSync = false;
            }
        }

        private void CommitRawTextBox()
        {
            var parsed = Apex5RgbZoneMapping.ParseOrDefault(_rawTextBox.Text);
            string normalized = parsed.Serialize();
            _suppressLayoutSync = true;
            try
            {
                SetCurrentValue(LayoutTextProperty, normalized);
            }
            finally
            {
                _suppressLayoutSync = false;
            }
            LoadFromMapping(parsed);
        }

        private void OnCanvasBackgroundMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, _canvas))
            {
                _selectedZone = -1;
                UpdateInspectorFields();
                RefreshVisualState();
            }
        }

        private void OnZoneMouseDown(int zoneIdx, MouseButtonEventArgs e)
        {
            if (zoneIdx < 0 || zoneIdx >= Apex5RgbZoneMapping.LedCount) return;

            bool changed = _selectedZone != zoneIdx;
            _selectedZone = zoneIdx;
            UpdateInspectorFields();
            RefreshVisualState();
            BlinkSelectedZoneLed();

            _dragEdges = HitTestDragEdges(_zoneTiles[zoneIdx], e.GetPosition(_zoneTiles[zoneIdx]));
            _dragStartPt = e.GetPosition(_canvas);
            _dragStartRect = _workingZones[zoneIdx];
            _isDragging = true;
            _zoneTiles[zoneIdx].CaptureMouse();
            e.Handled = true;
            _ = changed;
        }

        private void OnZoneMouseMove(int zoneIdx, MouseEventArgs e)
        {
            if (_isDragging && zoneIdx == _selectedZone)
            {
                double cw = _canvas.ActualWidth;
                double ch = _canvas.ActualHeight;
                if (cw < 20 || ch < 20) return;

                Point pos = e.GetPosition(_canvas);
                float dx = (float)((pos.X - _dragStartPt.X) / cw);
                float dy = (float)((pos.Y - _dragStartPt.Y) / ch);

                bool fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                float step = fine ? 0.01f : 0.05f;
                float minDim = fine ? 0.02f : 0.05f;

                static float Snap(float v, float s) => MathF.Round(v / s) * s;

                float l = _dragStartRect.ClampedX;
                float t = _dragStartRect.ClampedY;
                float r = _dragStartRect.Right;
                float b = _dragStartRect.Bottom;
                float w = r - l;
                float h = b - t;

                if (_dragEdges == DragEdges.Move)
                {
                    l = Math.Clamp(Snap(l + dx, step), 0f, Math.Max(0f, 1f - w));
                    t = Math.Clamp(Snap(t + dy, step), 0f, Math.Max(0f, 1f - h));
                    _workingZones[zoneIdx] = new Apex5RgbZoneRect(l, t, w, h);
                }
                else
                {
                    if (_dragEdges.HasFlag(DragEdges.Left))
                        l = Math.Clamp(Snap(l + dx, step), 0f, r - minDim);
                    if (_dragEdges.HasFlag(DragEdges.Right))
                        r = Math.Clamp(Snap(r + dx, step), l + minDim, 1f);
                    if (_dragEdges.HasFlag(DragEdges.Top))
                        t = Math.Clamp(Snap(t + dy, step), 0f, b - minDim);
                    if (_dragEdges.HasFlag(DragEdges.Bottom))
                        b = Math.Clamp(Snap(b + dy, step), t + minDim, 1f);
                    _workingZones[zoneIdx] = new Apex5RgbZoneRect(l, t, r - l, b - t);
                }

                RepositionTilesOnly();
                UpdateInspectorFields();
                return;
            }

            if (!_isDragging)
            {
                var tile = _zoneTiles[zoneIdx];
                var edges = HitTestDragEdges(tile, e.GetPosition(tile));
                tile.Cursor = CursorForEdges(edges);
            }
        }

        private void OnZoneMouseUp(int zoneIdx, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            _dragEdges = DragEdges.None;
            if (_zoneTiles[zoneIdx].IsMouseCaptured)
                _zoneTiles[zoneIdx].ReleaseMouseCapture();
            CommitWorkingToLayoutText();
            e.Handled = true;
        }

        private static DragEdges HitTestDragEdges(FrameworkElement tile, Point pt)
        {
            double w = tile.ActualWidth;
            double h = tile.ActualHeight;
            double mx = Math.Min(7.0, Math.Max(3.0, w * 0.25));
            double my = Math.Min(7.0, Math.Max(3.0, h * 0.25));

            var edges = DragEdges.None;
            if (pt.X <= mx) edges |= DragEdges.Left;
            else if (pt.X >= w - mx) edges |= DragEdges.Right;

            if (pt.Y <= my) edges |= DragEdges.Top;
            else if (pt.Y >= h - my) edges |= DragEdges.Bottom;

            return edges == DragEdges.None ? DragEdges.Move : edges;
        }

        private static Cursor CursorForEdges(DragEdges edges)
        {
            bool l = edges.HasFlag(DragEdges.Left);
            bool r = edges.HasFlag(DragEdges.Right);
            bool t = edges.HasFlag(DragEdges.Top);
            bool b = edges.HasFlag(DragEdges.Bottom);

            if ((l && t) || (r && b)) return Cursors.SizeNWSE;
            if ((r && t) || (l && b)) return Cursors.SizeNESW;
            if (l || r) return Cursors.SizeWE;
            if (t || b) return Cursors.SizeNS;
            return Cursors.SizeAll;
        }

        private void OnLedComboSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressInspectorSync || _selectedZone < 0 || _selectedZone >= Apex5RgbZoneMapping.LedCount)
                return;
            if (_ledCombo.SelectedItem is PhysicalLedChoice choice)
            {
                _workingLedMap[_selectedZone] = choice.RawLed;
                RefreshVisualState();
                CommitWorkingToLayoutText();
                BlinkSelectedZoneLed();
            }
        }

        private void CommitInspectorPercentInputs()
        {
            if (_suppressInspectorSync || _selectedZone < 0 || _selectedZone >= Apex5RgbZoneMapping.LedCount)
                return;

            var inv = CultureInfo.InvariantCulture;
            var cur = _workingZones[_selectedZone];
            float x = cur.ClampedX;
            float y = cur.ClampedY;
            float w = cur.ClampedWidth;
            float h = cur.ClampedHeight;

            if (float.TryParse(_xBox.Text, NumberStyles.Float, inv, out float px)) x = Math.Clamp(px / 100f, 0f, 0.99f);
            if (float.TryParse(_yBox.Text, NumberStyles.Float, inv, out float py)) y = Math.Clamp(py / 100f, 0f, 0.99f);
            if (float.TryParse(_wBox.Text, NumberStyles.Float, inv, out float pw)) w = Math.Clamp(pw / 100f, 0.01f, 1f - x);
            if (float.TryParse(_hBox.Text, NumberStyles.Float, inv, out float ph)) h = Math.Clamp(ph / 100f, 0.01f, 1f - y);

            _workingZones[_selectedZone] = new Apex5RgbZoneRect(x, y, w, h);
            UpdateInspectorFields();
            RefreshVisualState();
            CommitWorkingToLayoutText();
        }

        private void BlinkSelectedZoneLed()
        {
            if (_selectedZone < 0 || _selectedZone >= Apex5RgbZoneMapping.LedCount) return;
            string param = _workingLedMap[_selectedZone].ToString(CultureInfo.InvariantCulture);
            if (IdentifyLedCommand?.CanExecute(param) == true)
                IdentifyLedCommand.Execute(param);
        }

        private void UpdateInspectorFields()
        {
            if (_selectedZone < 0 || _selectedZone >= Apex5RgbZoneMapping.LedCount)
            {
                _emptyInspectorHint.Visibility = Visibility.Visible;
                _inspectorControls.Visibility = Visibility.Collapsed;
                return;
            }

            _emptyInspectorHint.Visibility = Visibility.Collapsed;
            _inspectorControls.Visibility = Visibility.Visible;

            _suppressInspectorSync = true;
            try
            {
                _selectedZoneBadge.Text = $"Zone {_selectedZone + 1}";
                int rawLed = _workingLedMap[_selectedZone];
                PhysicalLedChoice match = null;
                foreach (var c in PhysicalLeds)
                {
                    if (c.RawLed == rawLed) { match = c; break; }
                }
                _ledCombo.SelectedItem = match;

                var r = _workingZones[_selectedZone];
                _xBox.Text = Math.Round(r.ClampedX * 100f).ToString("0", CultureInfo.InvariantCulture);
                _yBox.Text = Math.Round(r.ClampedY * 100f).ToString("0", CultureInfo.InvariantCulture);
                _wBox.Text = Math.Round(r.ClampedWidth * 100f).ToString("0", CultureInfo.InvariantCulture);
                _hBox.Text = Math.Round(r.ClampedHeight * 100f).ToString("0", CultureInfo.InvariantCulture);
            }
            finally
            {
                _suppressInspectorSync = false;
            }
        }

        private void RebuildGridAndPositionTiles()
        {
            // Remove existing background gridlines (lines added before the 12 tile Borders)
            for (int i = _canvas.Children.Count - 1; i >= 0; i--)
            {
                if (_canvas.Children[i] is Line)
                    _canvas.Children.RemoveAt(i);
            }

            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w > 20 && h > 20)
            {
                var lineBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                lineBrush.Freeze();

                for (int col = 1; col < 10; col++)
                {
                    double x = w * col / 10.0;
                    var ln = new Line { X1 = x, Y1 = 0, X2 = x, Y2 = h, Stroke = lineBrush, StrokeThickness = 1, IsHitTestVisible = false };
                    Panel.SetZIndex(ln, 0);
                    _canvas.Children.Add(ln);
                }

                for (int row = 1; row < 4; row++)
                {
                    double y = h * row / 4.0;
                    var ln = new Line { X1 = 0, Y1 = y, X2 = w, Y2 = y, Stroke = lineBrush, StrokeThickness = 1, IsHitTestVisible = false };
                    Panel.SetZIndex(ln, 0);
                    _canvas.Children.Add(ln);
                }
            }

            RepositionTilesOnly();
            RefreshVisualState();
        }

        private void RepositionTilesOnly()
        {
            double cw = _canvas.ActualWidth;
            double ch = _canvas.ActualHeight;
            if (cw < 20 || ch < 20) return;

            for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
            {
                var r = _workingZones[i];
                var tile = _zoneTiles[i];
                double x = r.ClampedX * cw;
                double y = r.ClampedY * ch;
                double tw = Math.Max(14, r.ClampedWidth * cw);
                double th = Math.Max(14, r.ClampedHeight * ch);

                Canvas.SetLeft(tile, x);
                Canvas.SetTop(tile, y);
                tile.Width = tw;
                tile.Height = th;
            }
        }

        private void RefreshVisualState()
        {
            bool hasLive = IsLivePreviewActive
                && Apex5TwelveZoneSampler.TryCopyLatestColors(DisplayKey, _liveRgb12);

            for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
            {
                int rawLed = _workingLedMap[i];
                bool selected = i == _selectedZone;
                var tile = _zoneTiles[i];

                string shortLed = rawLed == 1 ? "1" : rawLed == 0 ? "2" : (rawLed + 1).ToString(CultureInfo.InvariantCulture);
                string fullLed = rawLed == 1 ? "1 (Banner L)" : rawLed == 0 ? "2 (Banner R)" : (rawLed + 1).ToString(CultureInfo.InvariantCulture);
                _zoneLabels[i].Text = shortLed;

                var r = _workingZones[i];
                tile.ToolTip = string.Format(
                    CultureInfo.InvariantCulture,
                    "Zone {0} → LED {1} (raw {2})  ·  X:{3:0}% Y:{4:0}% W:{5:0}% H:{6:0}%",
                    i + 1, fullLed, rawLed,
                    r.ClampedX * 100f, r.ClampedY * 100f,
                    r.ClampedWidth * 100f, r.ClampedHeight * 100f);

                Panel.SetZIndex(tile, selected ? 20 : 1 + i);

                Color fillColor;
                Color borderColor;
                if (hasLive)
                {
                    int rgb = _liveRgb12[Math.Clamp(rawLed, 0, Apex5RgbZoneMapping.LedCount - 1)];
                    byte cr = (byte)((rgb >> 16) & 0xFF);
                    byte cg = (byte)((rgb >> 8) & 0xFF);
                    byte cb = (byte)(rgb & 0xFF);
                    fillColor = Color.FromArgb(selected ? (byte)155 : (byte)110, cr, cg, cb);
                    borderColor = selected
                        ? Colors.White
                        : Color.FromArgb(205, cr, cg, cb);
                }
                else
                {
                    Color baseTint = rawLed <= 1
                        ? Color.FromRgb(139, 92, 246)  // Top banner LEDs: purple/indigo
                        : Color.FromRgb(56, 189, 248); // Main lightbar: sky cyan
                    fillColor = Color.FromArgb(selected ? (byte)96 : (byte)46, baseTint.R, baseTint.G, baseTint.B);
                    borderColor = selected
                        ? Colors.White
                        : Color.FromArgb(145, baseTint.R, baseTint.G, baseTint.B);
                }

                tile.Background = new SolidColorBrush(fillColor);
                tile.BorderBrush = new SolidColorBrush(borderColor);
                tile.BorderThickness = new Thickness(selected ? 2.0 : 1.1);
            }
        }
    }
}
