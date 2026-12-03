using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using CollationModifier.Services;

namespace CollationModifier
{
    public partial class App : Application
    {
        private readonly LoggerService _logger;
        private static bool _handlersRegistered;
        private static readonly object _syncLock = new object();

        public static readonly DependencyProperty TrackEditableFocusProperty =
            DependencyProperty.RegisterAttached(
                "TrackEditableFocus",
                typeof(bool),
                typeof(App),
                new PropertyMetadata(false, OnTrackEditableFocusChanged));

        private static readonly DependencyProperty ActiveFocusAdornerProperty =
            DependencyProperty.RegisterAttached(
                "ActiveFocusAdorner",
                typeof(EditableComboBoxFocusAdorner),
                typeof(App),
                new PropertyMetadata(null));

        public static bool GetTrackEditableFocus(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(TrackEditableFocusProperty);
        }

        public static void SetTrackEditableFocus(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(TrackEditableFocusProperty, value);
        }

        internal void FormFieldLabel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            if (TryFocusLabelTarget(sender as Label))
            {
                e.Handled = true;
            }
        }

        public static bool TryFocusLabelTarget(Label? label)
        {
            if (label?.Target is not UIElement target || !target.IsEnabled || !target.IsVisible)
            {
                return false;
            }

            if (target is ComboBox comboBox && comboBox.IsEditable)
            {
                comboBox.ApplyTemplate();
                if (comboBox.Template?.FindName("PART_EditableTextBox", comboBox) is TextBox editableTextBox &&
                    editableTextBox.IsEnabled &&
                    editableTextBox.IsVisible)
                {
                    editableTextBox.Focus();
                    Keyboard.Focus(editableTextBox);
                    return true;
                }
            }

            target.Focus();
            Keyboard.Focus(target);
            return true;
        }

        public LoggerService Logger => _logger;

        public static Func<string, string, bool>? InteractiveRecoveryPromptHandler { get; set; }
        public static Action? ShutdownHandler { get; set; }

        public App() : this(new LoggerService())
        {
        }

        public App(LoggerService logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            RegisterExceptionHandlers();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("en-US")));
            RegisterExceptionHandlers();
            SyncHighContrastThemeResources();
            SystemParameters.StaticPropertyChanged -= OnApplicationSystemParametersChanged;
            SystemParameters.StaticPropertyChanged += OnApplicationSystemParametersChanged;
        }

        private void OnApplicationSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e == null || string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SystemParameters.HighContrast))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(SyncHighContrastThemeResources));
            }
        }

        internal void SyncHighContrastThemeResources()
        {
            if (Resources == null)
            {
                return;
            }

            if (SystemParameters.HighContrast)
            {
                Resources["WindowBackgroundBrush"] = SystemColors.WindowBrush;
                Resources["CardBackgroundBrush"] = SystemColors.WindowBrush;
                Resources["ActionFooterCardBackgroundBrush"] = SystemColors.WindowBrush;
                Resources["CardPrimaryTextBrush"] = SystemColors.WindowTextBrush;
                Resources["CardSecondaryTextBrush"] = SystemColors.WindowTextBrush;
                Resources["InputBackgroundBrush"] = SystemColors.WindowBrush;
                Resources["InputForegroundBrush"] = SystemColors.WindowTextBrush;
                Resources["InputRestingBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["InputHoverBorderBrush"] = SystemColors.HighlightBrush;
                Resources["FocusBorderBrush"] = SystemColors.HighlightBrush;
                Resources["FocusInnerRingBrush"] = SystemColors.WindowBrush;
                Resources["ProgressBarFillBrush"] = SystemColors.HighlightBrush;
                Resources["DividerBorderBrush"] = SystemColors.WindowTextBrush;
            }
            else
            {
                Resources["WindowBackgroundBrush"] = CreateFrozenBrush(0xF8, 0xFA, 0xFC);
                Resources["CardBackgroundBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
                Resources["ActionFooterCardBackgroundBrush"] = CreateFrozenBrush(0xFE, 0xF2, 0xF2);
                Resources["CardPrimaryTextBrush"] = CreateFrozenBrush(0x1E, 0x29, 0x3B);
                Resources["CardSecondaryTextBrush"] = CreateFrozenBrush(0x33, 0x41, 0x55);
                Resources["InputBackgroundBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
                Resources["InputForegroundBrush"] = CreateFrozenBrush(0x0F, 0x17, 0x2A);
                Resources["InputRestingBorderBrush"] = CreateFrozenBrush(0x64, 0x74, 0x8B);
                Resources["InputHoverBorderBrush"] = CreateFrozenBrush(0x33, 0x41, 0x55);
                Resources["FocusBorderBrush"] = CreateFrozenBrush(0x02, 0x84, 0xC7);
                Resources["FocusInnerRingBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
                Resources["ProgressBarFillBrush"] = CreateFrozenBrush(0x02, 0x84, 0xC7);
                Resources["DividerBorderBrush"] = CreateFrozenBrush(0xE2, 0xE8, 0xF0);
            }
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static void OnTrackEditableFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ComboBox comboBox)
            {
                return;
            }

            comboBox.Loaded -= OnComboBoxLoaded;
            comboBox.Unloaded -= OnComboBoxUnloaded;
            comboBox.IsKeyboardFocusWithinChanged -= OnComboBoxIsKeyboardFocusWithinChanged;
            comboBox.IsEnabledChanged -= OnComboBoxIsEnabledChanged;

            if (e.NewValue is true)
            {
                comboBox.Loaded += OnComboBoxLoaded;
                comboBox.Unloaded += OnComboBoxUnloaded;

                if (comboBox.IsEditable)
                {
                    comboBox.IsKeyboardFocusWithinChanged += OnComboBoxIsKeyboardFocusWithinChanged;
                    comboBox.IsEnabledChanged += OnComboBoxIsEnabledChanged;
                    UpdateEditableComboBoxFocusAdorner(comboBox);
                }
            }
            else
            {
                RemoveEditableComboBoxFocusAdorner(comboBox);
            }
        }

        private static void OnComboBoxLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not ComboBox comboBox)
            {
                return;
            }

            comboBox.IsKeyboardFocusWithinChanged -= OnComboBoxIsKeyboardFocusWithinChanged;
            comboBox.IsEnabledChanged -= OnComboBoxIsEnabledChanged;

            if (comboBox.IsEditable)
            {
                comboBox.IsKeyboardFocusWithinChanged += OnComboBoxIsKeyboardFocusWithinChanged;
                comboBox.IsEnabledChanged += OnComboBoxIsEnabledChanged;
                UpdateEditableComboBoxFocusAdorner(comboBox);
            }
            else
            {
                RemoveEditableComboBoxFocusAdorner(comboBox);
            }
        }

        private static void OnComboBoxUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not ComboBox comboBox)
            {
                return;
            }

            comboBox.IsKeyboardFocusWithinChanged -= OnComboBoxIsKeyboardFocusWithinChanged;
            comboBox.IsEnabledChanged -= OnComboBoxIsEnabledChanged;
            RemoveEditableComboBoxFocusAdorner(comboBox);
        }

        private static void OnComboBoxIsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ComboBox comboBox)
            {
                UpdateEditableComboBoxFocusAdorner(comboBox);
            }
        }

        private static void OnComboBoxIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ComboBox comboBox)
            {
                UpdateEditableComboBoxFocusAdorner(comboBox);
            }
        }

        private static void UpdateEditableComboBoxFocusAdorner(ComboBox comboBox)
        {
            if (!comboBox.IsEditable || !comboBox.IsEnabled || !comboBox.IsKeyboardFocusWithin)
            {
                RemoveEditableComboBoxFocusAdorner(comboBox);
                return;
            }

            var adornerLayer = AdornerLayer.GetAdornerLayer(comboBox);
            if (adornerLayer == null)
            {
                RemoveEditableComboBoxFocusAdorner(comboBox);
                return;
            }

            var existingAdorner = comboBox.GetValue(ActiveFocusAdornerProperty) as EditableComboBoxFocusAdorner;
            if (existingAdorner != null)
            {
                var layerAdorners = adornerLayer.GetAdorners(comboBox);
                if (ReferenceEquals(existingAdorner.OwnerLayer, adornerLayer) &&
                    layerAdorners != null &&
                    Array.IndexOf(layerAdorners, existingAdorner) >= 0)
                {
                    existingAdorner.InvalidateMeasure();
                    return;
                }

                RemoveEditableComboBoxFocusAdorner(comboBox);
            }

            var strayAdorners = adornerLayer.GetAdorners(comboBox);
            if (strayAdorners != null)
            {
                foreach (var stray in strayAdorners)
                {
                    if (stray is EditableComboBoxFocusAdorner strayFocusAdorner)
                    {
                        strayFocusAdorner.Detach();
                    }
                }
            }

            var focusVisualStyle = (comboBox.TryFindResource("FocusVisualStyle") ?? Current?.TryFindResource("FocusVisualStyle")) as Style;
            if (focusVisualStyle == null)
            {
                return;
            }

            var adorner = new EditableComboBoxFocusAdorner(comboBox, adornerLayer, focusVisualStyle);
            adornerLayer.Add(adorner);
            comboBox.SetValue(ActiveFocusAdornerProperty, adorner);
        }

        private static void RemoveEditableComboBoxFocusAdorner(ComboBox comboBox)
        {
            if (comboBox.GetValue(ActiveFocusAdornerProperty) is EditableComboBoxFocusAdorner activeAdorner)
            {
                comboBox.ClearValue(ActiveFocusAdornerProperty);
                activeAdorner.Detach();
            }

            var adornerLayer = AdornerLayer.GetAdornerLayer(comboBox);
            var adorners = adornerLayer?.GetAdorners(comboBox);
            if (adorners != null)
            {
                foreach (var adorner in adorners)
                {
                    if (adorner is EditableComboBoxFocusAdorner focusAdorner)
                    {
                        focusAdorner.Detach();
                    }
                }
            }
        }

        private sealed class EditableComboBoxFocusAdorner : Adorner
        {
            internal const double OuterRingThickness = 2.0;
            internal const double InnerRingThickness = 1.0;

            private readonly AdornerLayer _ownerLayer;
            private readonly Control _child;

            public AdornerLayer OwnerLayer => _ownerLayer;

            public EditableComboBoxFocusAdorner(UIElement adornedElement, AdornerLayer ownerLayer, Style focusVisualStyle)
                : base(adornedElement)
            {
                _ownerLayer = ownerLayer ?? throw new ArgumentNullException(nameof(ownerLayer));
                IsHitTestVisible = false;
                Focusable = false;
                ClipToBounds = true;
                SnapsToDevicePixels = true;

                _child = new Control
                {
                    IsHitTestVisible = false,
                    Focusable = false,
                    IsTabStop = false,
                    ClipToBounds = true,
                    Margin = new Thickness(0),
                    Style = focusVisualStyle ?? throw new ArgumentNullException(nameof(focusVisualStyle))
                };

                AddVisualChild(_child);
                SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            }

            protected override int VisualChildrenCount => 1;

            protected override Visual GetVisualChild(int index)
            {
                if (index != 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return _child;
            }

            protected override Geometry GetLayoutClip(Size layoutSlotSize)
            {
                return new RectangleGeometry(new Rect(new Point(0, 0), AdornedElement.RenderSize));
            }

            protected override Size MeasureOverride(Size constraint)
            {
                Size renderSize = AdornedElement.RenderSize;
                _child.Measure(renderSize);
                return renderSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                Size renderSize = AdornedElement.RenderSize;
                _child.Arrange(new Rect(new Point(0, 0), renderSize));
                return renderSize;
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                base.OnRender(drawingContext);

                // Fallback inset dual-ring focus track if template visual tree has not populated
                if (_child.Template != null)
                {
                    return;
                }

                Size renderSize = AdornedElement.RenderSize;
                if (renderSize.Width <= (OuterRingThickness * 2) || renderSize.Height <= (OuterRingThickness * 2))
                {
                    return;
                }

                Brush outerBrush = SystemParameters.HighContrast
                    ? SystemColors.HighlightBrush
                    : ((AdornedElement as FrameworkElement)?.TryFindResource("FocusBorderBrush") as Brush ?? Brushes.DeepSkyBlue);
                Brush innerBrush = SystemParameters.HighContrast
                    ? SystemColors.WindowBrush
                    : ((AdornedElement as FrameworkElement)?.TryFindResource("FocusInnerRingBrush") as Brush ?? Brushes.White);

                double halfOuter = OuterRingThickness / 2.0;
                Rect outerRect = new Rect(
                    halfOuter,
                    halfOuter,
                    Math.Max(0, renderSize.Width - OuterRingThickness),
                    Math.Max(0, renderSize.Height - OuterRingThickness));
                drawingContext.DrawRoundedRectangle(null, new Pen(outerBrush, OuterRingThickness), outerRect, 4.0, 4.0);

                double innerInset = OuterRingThickness + (InnerRingThickness / 2.0);
                Rect innerRect = new Rect(
                    innerInset,
                    innerInset,
                    Math.Max(0, renderSize.Width - (innerInset * 2.0)),
                    Math.Max(0, renderSize.Height - (innerInset * 2.0)));
                drawingContext.DrawRoundedRectangle(null, new Pen(innerBrush, InnerRingThickness), innerRect, 2.0, 2.0);
            }

            private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.PropertyName) ||
                    string.Equals(e.PropertyName, nameof(SystemParameters.HighContrast), StringComparison.Ordinal))
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(InvalidateVisual));
                }
            }

            public void Detach()
            {
                SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
                _ownerLayer.Remove(this);
                if (VisualTreeHelper.GetParent(this) is AdornerLayer parentLayer &&
                    !ReferenceEquals(parentLayer, _ownerLayer))
                {
                    parentLayer.Remove(this);
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                CollationModifier.ViewModels.MainViewModel.WaitForAllActiveOperations(TimeSpan.FromSeconds(30));
                _logger?.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error during application exit cleanup: {ex.Message}");
            }
            base.OnExit(e);
        }

        public void RegisterExceptionHandlers()
        {
            lock (_syncLock)
            {
                if (_handlersRegistered) return;

                this.DispatcherUnhandledException += OnDispatcherUnhandledException;
                AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
                TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

                _handlersRegistered = true;
            }
        }

        public void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = GlobalExceptionHandler.HandleDispatcherException(
                e.Exception,
                _logger,
                InteractiveRecoveryPromptHandler ?? DefaultPromptHandler,
                ShutdownHandler ?? (() => Shutdown()));
        }

        public void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            GlobalExceptionHandler.HandleAppDomainException(e.ExceptionObject, e.IsTerminating, _logger);
        }

        public void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            GlobalExceptionHandler.HandleUnobservedTaskException(e.Exception, () => e.SetObserved(), _logger);
        }

        internal static Window? ResolveLoadedOwnerWindow(Window? excludeWindow = null)
        {
            var app = Current;
            if (app?.Dispatcher == null || !app.Dispatcher.CheckAccess())
            {
                return null;
            }

            foreach (Window? candidate in app.Windows)
            {
                if (candidate != null &&
                    !ReferenceEquals(candidate, excludeWindow) &&
                    candidate.IsLoaded &&
                    candidate.IsActive)
                {
                    return candidate;
                }
            }

            var mainWindow = app.MainWindow;
            if (mainWindow != null &&
                !ReferenceEquals(mainWindow, excludeWindow) &&
                mainWindow.IsLoaded)
            {
                return mainWindow;
            }

            return null;
        }

        private static bool DefaultPromptHandler(string message, string caption)
        {
            var owner = ResolveLoadedOwnerWindow();
            var result = owner != null
                ? MessageBox.Show(owner, message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                : MessageBox.Show(message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            return result == MessageBoxResult.Yes;
        }
    }
}
