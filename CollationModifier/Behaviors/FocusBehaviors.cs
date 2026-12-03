using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CollationModifier.Behaviors
{
    /// <summary>
    /// Declarative XAML behavior that retains keyboard focus on an enabled, visible control
    /// across connect, disconnect, catalog refresh, pre-flight check, and collation change transitions.
    /// </summary>
    public static class FocusHandoffBehavior
    {
        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsEnabled",
                typeof(bool),
                typeof(FocusHandoffBehavior),
                new PropertyMetadata(false, OnIsEnabledChanged));

        public static readonly DependencyProperty IsBusyProperty =
            DependencyProperty.RegisterAttached(
                "IsBusy",
                typeof(bool),
                typeof(FocusHandoffBehavior),
                new PropertyMetadata(false, OnTransitionPropertyChanged));

        public static readonly DependencyProperty IsConnectingProperty =
            DependencyProperty.RegisterAttached(
                "IsConnecting",
                typeof(bool),
                typeof(FocusHandoffBehavior),
                new PropertyMetadata(false, OnTransitionPropertyChanged));

        public static readonly DependencyProperty IsConnectedProperty =
            DependencyProperty.RegisterAttached(
                "IsConnected",
                typeof(bool),
                typeof(FocusHandoffBehavior),
                new PropertyMetadata(false, OnTransitionPropertyChanged));

        private static readonly DependencyProperty StateProperty =
            DependencyProperty.RegisterAttached(
                "State",
                typeof(FocusHandoffState),
                typeof(FocusHandoffBehavior),
                new PropertyMetadata(null));

        private static readonly HashSet<string> AuthControlNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "ServerNameInput",
            "AuthTypeInput",
            "UsernameInput",
            "PasswordBoxInput",
            "TrustServerCertificateCheckBox",
            "btnConnect"
        };

        private static readonly HashSet<string> OperationControlNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "btnDisconnect",
            "SelectDatabaseInput",
            "btnRefreshDatabases",
            "TargetCollationInput",
            "BackupDirectory",
            "btnRunPreflightCheck",
            "btnProcessCollationChange"
        };

        public static bool GetIsEnabled(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(IsEnabledProperty);
        }

        public static void SetIsEnabled(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(IsEnabledProperty, value);
        }

        public static bool GetIsBusy(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(IsBusyProperty);
        }

        public static void SetIsBusy(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(IsBusyProperty, value);
        }

        public static bool GetIsConnecting(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(IsConnectingProperty);
        }

        public static void SetIsConnecting(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(IsConnectingProperty, value);
        }

        public static bool GetIsConnected(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(IsConnectedProperty);
        }

        public static void SetIsConnected(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(IsConnectedProperty, value);
        }

        /// <summary>
        /// Resolves the ordered list of candidate named controls to receive keyboard focus for a state transition.
        /// </summary>
        public static IReadOnlyList<string> ResolveCandidateTargetNames(
            bool wasBusy,
            bool isBusy,
            bool wasConnecting,
            bool isConnecting,
            bool wasConnected,
            bool isConnected,
            string? preTransitionFocusedControlName)
        {
            // 1. Entering connection attempt -> focus active Cancel Connection button
            if (!wasConnecting && isConnecting)
            {
                return new[] { "btnCancelConnect" };
            }

            // 2. Connection succeeded and idle -> focus database selector in Database Operations
            if (!wasConnected && isConnected && !isBusy)
            {
                return new[] { "SelectDatabaseInput", "btnDisconnect", "TargetCollationInput" };
            }

            // 3. Connection cancelled or failed -> restore focus to prior authentication control or Connect button
            if (wasConnecting && !isConnecting && !isConnected && !isBusy)
            {
                if (!string.IsNullOrWhiteSpace(preTransitionFocusedControlName) &&
                    AuthControlNames.Contains(preTransitionFocusedControlName!))
                {
                    return new[] { preTransitionFocusedControlName!, "btnConnect", "ServerNameInput" };
                }

                return new[] { "btnConnect", "ServerNameInput" };
            }

            // 4. Disconnected from an active session -> restore focus to Connect button or Server Name input
            if (wasConnected && !isConnected && !isBusy)
            {
                return new[] { "btnConnect", "ServerNameInput" };
            }

            // 5. Starting an in-session busy operation (Refresh, Pre-flight Check, Process Collation Change) -> focus operation Cancel button
            if (!wasBusy && isBusy && isConnected && !isConnecting)
            {
                return new[] { "btnCancel" };
            }

            // 6. Completing or cancelling an in-session busy operation -> restore prior operational control or enabled fallback
            if (wasBusy && !isBusy && isConnected)
            {
                var candidates = new List<string>(5);
                if (!string.IsNullOrWhiteSpace(preTransitionFocusedControlName) &&
                    OperationControlNames.Contains(preTransitionFocusedControlName!))
                {
                    candidates.Add(preTransitionFocusedControlName!);
                }

                if (!candidates.Contains("TargetCollationInput"))
                {
                    candidates.Add("TargetCollationInput");
                }
                if (!candidates.Contains("SelectDatabaseInput"))
                {
                    candidates.Add("SelectDatabaseInput");
                }
                if (!candidates.Contains("btnRunPreflightCheck"))
                {
                    candidates.Add("btnRunPreflightCheck");
                }
                if (!candidates.Contains("btnRefreshDatabases"))
                {
                    candidates.Add("btnRefreshDatabases");
                }

                return candidates;
            }

            return Array.Empty<string>();
        }

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement host)
            {
                return;
            }

            host.Loaded -= OnHostLoaded;
            host.Unloaded -= OnHostUnloaded;
            Keyboard.RemoveGotKeyboardFocusHandler(host, OnHostGotKeyboardFocus);

            if (e.NewValue is true)
            {
                EnsureStateInitialized(host);
                host.Loaded += OnHostLoaded;
                host.Unloaded += OnHostUnloaded;
                Keyboard.AddGotKeyboardFocusHandler(host, OnHostGotKeyboardFocus);
            }
            else
            {
                host.ClearValue(StateProperty);
            }
        }

        private static void OnHostLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement host)
            {
                return;
            }

            EnsureStateInitialized(host);
            Keyboard.RemoveGotKeyboardFocusHandler(host, OnHostGotKeyboardFocus);
            Keyboard.AddGotKeyboardFocusHandler(host, OnHostGotKeyboardFocus);
            RecordCurrentFocus(host);
        }

        private static void OnHostUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement host)
            {
                Keyboard.RemoveGotKeyboardFocusHandler(host, OnHostGotKeyboardFocus);
            }
        }

        private static void OnHostGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is not FrameworkElement host)
            {
                return;
            }

            var state = EnsureStateInitialized(host);
            string? resolvedName = ResolveOwningControlName(e.NewFocus as DependencyObject, host);
            if (string.IsNullOrEmpty(resolvedName))
            {
                return;
            }

            if (!state.WasConnecting && AuthControlNames.Contains(resolvedName))
            {
                state.LastFocusedAuthControlName = resolvedName;
            }

            if (!state.WasBusy && OperationControlNames.Contains(resolvedName))
            {
                state.LastFocusedOperationControlName = resolvedName;
            }
        }

        private static void OnTransitionPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement host || !GetIsEnabled(host))
            {
                return;
            }

            if (DesignerProperties.GetIsInDesignMode(host))
            {
                return;
            }

            var state = EnsureStateInitialized(host);
            if (state.EvaluationQueued)
            {
                return;
            }

            RecordCurrentFocus(host);
            state.EvaluationQueued = true;

            host.Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() => EvaluateTransitionOnDispatcher(host, state)));
        }

        private static void EvaluateTransitionOnDispatcher(FrameworkElement host, FocusHandoffState state)
        {
            state.EvaluationQueued = false;
            if (!GetIsEnabled(host))
            {
                return;
            }

            bool isBusy = GetIsBusy(host);
            bool isConnecting = GetIsConnecting(host);
            bool isConnected = GetIsConnected(host);

            // Preserve focus if the inline close-protection banner is actively holding keyboard focus
            if (IsCloseProtectionBannerFocused(host))
            {
                state.WasBusy = isBusy;
                state.WasConnecting = isConnecting;
                state.WasConnected = isConnected;
                return;
            }

            string? preFocusName = (!state.WasConnecting && isConnecting) || (state.WasConnecting && !isConnecting)
                ? state.LastFocusedAuthControlName
                : state.LastFocusedOperationControlName;

            var candidates = ResolveCandidateTargetNames(
                state.WasBusy,
                isBusy,
                state.WasConnecting,
                isConnecting,
                state.WasConnected,
                isConnected,
                preFocusName);

            state.WasBusy = isBusy;
            state.WasConnecting = isConnecting;
            state.WasConnected = isConnected;

            if (candidates.Count == 0)
            {
                return;
            }

            if (host.IsLoaded)
            {
                host.UpdateLayout();
            }

            foreach (string candidateName in candidates)
            {
                if (TryFocusNamedControl(host, candidateName))
                {
                    return;
                }
            }
        }

        private static bool TryFocusNamedControl(FrameworkElement host, string controlName)
        {
            if (host.FindName(controlName) is not UIElement target || !target.IsVisible || !target.IsEnabled)
            {
                return false;
            }

            if (target is ComboBox comboBox && comboBox.IsEditable)
            {
                comboBox.ApplyTemplate();
                if (comboBox.Template?.FindName("PART_EditableTextBox", comboBox) is TextBox editableTextBox &&
                    editableTextBox.IsVisible &&
                    editableTextBox.IsEnabled)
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

        private static bool IsCloseProtectionBannerFocused(FrameworkElement host)
        {
            if (host.FindName("CloseProtectionBanner") is not UIElement banner || !banner.IsVisible)
            {
                return false;
            }

            return banner.IsKeyboardFocusWithin;
        }

        private static void RecordCurrentFocus(FrameworkElement host)
        {
            var state = EnsureStateInitialized(host);
            string? currentName = ResolveOwningControlName(Keyboard.FocusedElement as DependencyObject, host);
            if (string.IsNullOrEmpty(currentName))
            {
                return;
            }

            if (!state.WasConnecting && AuthControlNames.Contains(currentName))
            {
                state.LastFocusedAuthControlName = currentName;
            }

            if (!state.WasBusy && OperationControlNames.Contains(currentName))
            {
                state.LastFocusedOperationControlName = currentName;
            }
        }

        private static string? ResolveOwningControlName(DependencyObject? element, FrameworkElement stopAtHost)
        {
            DependencyObject? current = element;
            while (current != null && !ReferenceEquals(current, stopAtHost))
            {
                if (current is FrameworkElement fe &&
                    !string.IsNullOrEmpty(fe.Name) &&
                    (AuthControlNames.Contains(fe.Name) || OperationControlNames.Contains(fe.Name)))
                {
                    return fe.Name;
                }

                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }

            return null;
        }

        private static FocusHandoffState EnsureStateInitialized(FrameworkElement host)
        {
            if (host.GetValue(StateProperty) is FocusHandoffState existing)
            {
                return existing;
            }

            var created = new FocusHandoffState
            {
                WasBusy = GetIsBusy(host),
                WasConnecting = GetIsConnecting(host),
                WasConnected = GetIsConnected(host)
            };
            host.SetValue(StateProperty, created);
            return created;
        }

        private sealed class FocusHandoffState
        {
            public bool WasBusy { get; set; }
            public bool WasConnecting { get; set; }
            public bool WasConnected { get; set; }
            public bool EvaluationQueued { get; set; }
            public string? LastFocusedAuthControlName { get; set; }
            public string? LastFocusedOperationControlName { get; set; }
        }
    }

    /// <summary>
    /// Attached XAML behavior for read-only diagnostic TextBox controls that enables a visible caret
    /// for keyboard text selection while preventing Enter/Return from invoking dialog IsDefault buttons.
    /// </summary>
    public static class ReadOnlyDiagnosticTextBoxBehavior
    {
        public static readonly DependencyProperty EnableReadOnlyKeyboardNavigationProperty =
            DependencyProperty.RegisterAttached(
                "EnableReadOnlyKeyboardNavigation",
                typeof(bool),
                typeof(ReadOnlyDiagnosticTextBoxBehavior),
                new PropertyMetadata(false, OnEnableReadOnlyKeyboardNavigationChanged));

        public static bool GetEnableReadOnlyKeyboardNavigation(DependencyObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            return (bool)obj.GetValue(EnableReadOnlyKeyboardNavigationProperty);
        }

        public static void SetEnableReadOnlyKeyboardNavigation(DependencyObject obj, bool value)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            obj.SetValue(EnableReadOnlyKeyboardNavigationProperty, value);
        }

        public static bool ShouldSuppressEnterKey(Key key, ModifierKeys modifiers, bool acceptsReturn)
        {
            if (acceptsReturn)
            {
                return false;
            }

            if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != ModifierKeys.None)
            {
                return false;
            }

            return key == Key.Return || key == Key.Enter;
        }

        private static void OnEnableReadOnlyKeyboardNavigationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBox textBox)
            {
                return;
            }

            textBox.Loaded -= OnTextBoxLoaded;
            textBox.PreviewKeyDown -= OnTextBoxPreviewKeyDown;

            if (e.NewValue is true)
            {
                textBox.IsReadOnlyCaretVisible = true;
                textBox.Loaded += OnTextBoxLoaded;
                textBox.PreviewKeyDown += OnTextBoxPreviewKeyDown;
            }
            else
            {
                textBox.IsReadOnlyCaretVisible = false;
            }
        }

        private static void OnTextBoxLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox && GetEnableReadOnlyKeyboardNavigation(textBox))
            {
                textBox.IsReadOnlyCaretVisible = true;
            }
        }

        private static void OnTextBoxPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox textBox || e == null)
            {
                return;
            }

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (ShouldSuppressEnterKey(key, Keyboard.Modifiers, textBox.AcceptsReturn))
            {
                e.Handled = true;
            }
        }
    }
}
