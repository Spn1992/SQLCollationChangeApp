using System;
using System.Windows.Input;

namespace CollationModifier.ViewModels
{
    public class RelayCommand : ICommand
    {
        private readonly Action<object?> _execute;
        private readonly Predicate<object?>? _canExecute;
        private event EventHandler? _canExecuteChanged;

        public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
            : this(
                execute != null ? _ => execute() : throw new ArgumentNullException(nameof(execute)),
                canExecute != null ? _ => canExecute() : null)
        {
        }

        public bool CanExecute(object? parameter)
        {
            return _canExecute == null || _canExecute(parameter);
        }

        public void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
            {
                return;
            }

            _execute(parameter);
        }

        public void RaiseCanExecuteChanged()
        {
            _canExecuteChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler? CanExecuteChanged
        {
            add
            {
                _canExecuteChanged += value;
#if NETFRAMEWORK || WINDOWS
                try
                {
                    CommandManager.RequerySuggested += value;
                }
                catch
                {
                    // Ignore outside WPF runtime environment
                }
#endif
            }
            remove
            {
                _canExecuteChanged -= value;
#if NETFRAMEWORK || WINDOWS
                try
                {
                    CommandManager.RequerySuggested -= value;
                }
                catch
                {
                    // Ignore outside WPF runtime environment
                }
#endif
            }
        }
    }
}
