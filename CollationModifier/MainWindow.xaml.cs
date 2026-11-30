using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using CollationModifier.Services;
using CollationModifier.ViewModels;

namespace CollationModifier
{
    public partial class MainWindow : Window
    {
        private MainViewModel? _subscribedViewModel;
        private DependencyPropertyDescriptor? _targetCollationTemplateDescriptor;
        private bool _isClosed;
        private bool _hasCachedTargetCollationAutomationProperties;
        private string? _cachedTargetCollationName;
        private UIElement? _cachedTargetCollationLabeledBy;
        private string? _cachedTargetCollationHelpText;

        public MainWindow()
            : this((Application.Current as App)?.Logger)
        {
        }

        public MainWindow(LoggerService? logger)
        {
            InitializeComponent();
            CacheTargetCollationInputAutomationProperties();
            DataContextChanged += MainWindow_DataContextChanged;
            Closed += MainWindow_Closed;

            if (TargetCollationInput != null)
            {
                _targetCollationTemplateDescriptor = DependencyPropertyDescriptor.FromProperty(Control.TemplateProperty, typeof(ComboBox));
                _targetCollationTemplateDescriptor?.AddValueChanged(TargetCollationInput, TargetCollationInput_TemplateChanged);
            }

            DataContext = new MainViewModel(logger: logger);
            AttachViewModel(DataContext as MainViewModel);
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is MainViewModel oldViewModel && !ReferenceEquals(oldViewModel, _subscribedViewModel))
            {
                oldViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            }

            AttachViewModel(e.NewValue as MainViewModel);
        }

        private void AttachViewModel(MainViewModel? viewModel)
        {
            if (ReferenceEquals(_subscribedViewModel, viewModel))
            {
                return;
            }

            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            if (viewModel != null)
            {
                _subscribedViewModel = viewModel;
                _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != nameof(MainViewModel.StatusMessage))
            {
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                RaiseStatusLiveRegionChanged();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(RaiseStatusLiveRegionChanged));
            }
        }

        private void RaiseStatusLiveRegionChanged()
        {
            if (_isClosed || !IsLoaded || StatusTextBlock == null)
            {
                return;
            }

            var peer = UIElementAutomationPeer.FromElement(StatusTextBlock)
                ?? UIElementAutomationPeer.CreatePeerForElement(StatusTextBlock);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            _isClosed = true;
            Closed -= MainWindow_Closed;
            DataContextChanged -= MainWindow_DataContextChanged;

            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            if (_targetCollationTemplateDescriptor != null && TargetCollationInput != null)
            {
                _targetCollationTemplateDescriptor.RemoveValueChanged(TargetCollationInput, TargetCollationInput_TemplateChanged);
                _targetCollationTemplateDescriptor = null;
            }

            (DataContext as IDisposable)?.Dispose();
        }

        private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (this.DataContext is ViewModels.MainViewModel viewModel)
            {
                viewModel.Password = ((System.Windows.Controls.PasswordBox)sender).Password;
            }
        }

        private void TargetCollationInput_TemplateChanged(object? sender, EventArgs e)
        {
            SyncTargetCollationInputAutomationProperties();
        }

        private void TargetCollationInput_Loaded(object sender, RoutedEventArgs e)
        {
            SyncTargetCollationInputAutomationProperties();
        }

        private void CacheTargetCollationInputAutomationProperties()
        {
            if (TargetCollationInput == null)
            {
                return;
            }

            string name = AutomationProperties.GetName(TargetCollationInput);
            UIElement? labeledBy = AutomationProperties.GetLabeledBy(TargetCollationInput);
            string helpText = AutomationProperties.GetHelpText(TargetCollationInput);

            if (!_hasCachedTargetCollationAutomationProperties)
            {
                _cachedTargetCollationName = name;
                _cachedTargetCollationLabeledBy = labeledBy ?? TargetCollationLabel;
                _cachedTargetCollationHelpText = helpText;
                _hasCachedTargetCollationAutomationProperties = true;
            }
            else
            {
                if (!string.IsNullOrEmpty(name))
                {
                    _cachedTargetCollationName = name;
                }
                if (labeledBy != null)
                {
                    _cachedTargetCollationLabeledBy = labeledBy;
                }
                if (!string.IsNullOrEmpty(helpText))
                {
                    _cachedTargetCollationHelpText = helpText;
                }
            }
        }

        private void SyncTargetCollationInputAutomationProperties()
        {
            if (TargetCollationInput == null)
            {
                return;
            }

            CacheTargetCollationInputAutomationProperties();

            TargetCollationInput?.ApplyTemplate();
            if (TargetCollationInput?.Template != null)
            {
                var textBox = TargetCollationInput.Template.FindName("PART_EditableTextBox", TargetCollationInput) as TextBox;
                if (textBox != null)
                {
                    AutomationProperties.SetName(textBox, _cachedTargetCollationName ?? string.Empty);
                    AutomationProperties.SetLabeledBy(textBox, _cachedTargetCollationLabeledBy);
                    AutomationProperties.SetHelpText(textBox, _cachedTargetCollationHelpText ?? string.Empty);

                    TargetCollationInput.ClearValue(AutomationProperties.NameProperty);
                    TargetCollationInput.ClearValue(AutomationProperties.LabeledByProperty);
                    TargetCollationInput.ClearValue(AutomationProperties.HelpTextProperty);
                }
            }
        }
    }

    public class RawViewTextBlock : TextBlock
    {
        public RawViewTextBlock()
        {
            SetResourceReference(StyleProperty, typeof(TextBlock));
        }

        protected override AutomationPeer OnCreateAutomationPeer()
        {
            return new RawViewTextBlockAutomationPeer(this);
        }

        private sealed class RawViewTextBlockAutomationPeer : TextBlockAutomationPeer
        {
            public RawViewTextBlockAutomationPeer(RawViewTextBlock owner)
                : base(owner)
            {
            }

            protected override bool IsControlElementCore() => false;

            protected override bool IsContentElementCore() => false;
        }
    }
}
