using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace CollationModifier.ViewModels
{
    public abstract class ViewModelBase : INotifyPropertyChanged, INotifyDataErrorInfo
    {
        private static readonly ConcurrentDictionary<string, PropertyChangedEventArgs> CachedPropertyChangedArgs =
            new(StringComparer.Ordinal);
        private static readonly PropertyChangedEventArgs NullPropertyChangedArgs = new(null);

        private readonly Dictionary<string, List<string>> _errorsByPropertyName = new(StringComparer.Ordinal);

        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

        public bool HasErrors => _errorsByPropertyName.Count > 0;

        public IEnumerable GetErrors(string? propertyName)
        {
            if (string.IsNullOrEmpty(propertyName))
            {
                if (_errorsByPropertyName.Count == 0)
                {
                    return Array.Empty<string>();
                }

                return _errorsByPropertyName.Values.SelectMany(errors => errors).ToArray();
            }

            if (_errorsByPropertyName.TryGetValue(propertyName, out var propertyErrors))
            {
                return propertyErrors.ToArray();
            }

            return Array.Empty<string>();
        }

        protected string GetFirstError(string propertyName)
        {
            if (_errorsByPropertyName.Count > 0 &&
                !string.IsNullOrEmpty(propertyName) &&
                _errorsByPropertyName.TryGetValue(propertyName, out var propertyErrors) &&
                propertyErrors.Count > 0)
            {
                return propertyErrors[0];
            }

            return string.Empty;
        }

        protected bool SetError(string propertyName, string? errorMessage)
        {
            if (string.IsNullOrEmpty(propertyName))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(errorMessage))
            {
                return ClearErrors(propertyName);
            }

            if (_errorsByPropertyName.TryGetValue(propertyName, out var existing) &&
                existing.Count == 1 &&
                string.Equals(existing[0], errorMessage, StringComparison.Ordinal))
            {
                return false;
            }

            bool hadErrors = HasErrors;
            _errorsByPropertyName[propertyName] = new List<string> { errorMessage };
            OnErrorsChanged(propertyName);
            if (!hadErrors)
            {
                OnPropertyChanged(nameof(HasErrors));
            }

            return true;
        }

        protected bool ClearErrors(string propertyName)
        {
            if (_errorsByPropertyName.Count == 0 || string.IsNullOrEmpty(propertyName) || !_errorsByPropertyName.Remove(propertyName))
            {
                return false;
            }

            OnErrorsChanged(propertyName);
            if (!HasErrors)
            {
                OnPropertyChanged(nameof(HasErrors));
            }

            return true;
        }

        protected void OnErrorsChanged(string propertyName)
        {
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler == null)
            {
                return;
            }

            PropertyChangedEventArgs args = propertyName == null
                ? NullPropertyChangedArgs
                : CachedPropertyChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name));
            handler.Invoke(this, args);
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }
    }
}
