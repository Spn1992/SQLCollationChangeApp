using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace CollationModifier.ViewModels
{
    public class AsyncRelayCommand : ICommand
    {
        private readonly Func<object?, Task> _execute;
        private readonly Predicate<object?>? _canExecute;
        private int _isExecuting;
        private Task? _executionTask;
        private event EventHandler? _canExecuteChanged;

        public AsyncRelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
            : this(
                execute != null ? _ => execute() : throw new ArgumentNullException(nameof(execute)),
                canExecute != null ? _ => canExecute() : null)
        {
        }

        public bool IsExecuting => Volatile.Read(ref _isExecuting) == 1;

        public Task ExecutionTask => _executionTask ?? Task.CompletedTask;

        public bool CanExecute(object? parameter)
        {
            return !IsExecuting && (_canExecute == null || _canExecute(parameter));
        }

        public void Execute(object? parameter)
        {
            var task = ExecuteAsync(parameter);
            if (task.IsFaulted)
            {
                _ = task.Exception;
            }
            else if (!task.IsCompleted)
            {
                _ = task.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        public Task ExecuteAsync(object? parameter = null)
        {
            if (IsExecuting)
            {
                return Task.CompletedTask;
            }

            if (_canExecute != null && !_canExecute(parameter))
            {
                return Task.CompletedTask;
            }

            if (Interlocked.CompareExchange(ref _isExecuting, 1, 0) != 0)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>();
            Volatile.Write(ref _executionTask, tcs.Task);
            _ = RunCoreAsync(parameter, tcs);
            return tcs.Task;
        }

        private async Task RunCoreAsync(object? parameter, TaskCompletionSource<bool> tcs)
        {
            OperationCanceledException? canceledException = null;
            Exception? capturedException = null;

            try
            {
                RaiseCanExecuteChanged();
                var task = _execute(parameter);
                if (task != null)
                {
                    await task;
                }
            }
            catch (OperationCanceledException oce)
            {
                canceledException = oce;
            }
            catch (Exception ex)
            {
                capturedException = ex;
            }
            finally
            {
                Interlocked.Exchange(ref _isExecuting, 0);
                try
                {
                    RaiseCanExecuteChanged();
                }
                catch (Exception notifyEx)
                {
                    capturedException ??= notifyEx;
                }

                if (canceledException != null)
                {
                    tcs.TrySetCanceled(canceledException.CancellationToken);
                }
                else if (capturedException != null)
                {
                    tcs.TrySetException(capturedException);
                }
                else
                {
                    tcs.TrySetResult(true);
                }
            }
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
