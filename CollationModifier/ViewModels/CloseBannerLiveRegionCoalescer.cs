using System;

namespace CollationModifier.ViewModels
{
    /// <summary>
    /// Coalesces synchronous bursts of close-protection banner notifications into a single
    /// deferred accessibility live-region announcement while suppressing duplicate announcements
    /// for unchanged banner state.
    /// </summary>
    internal sealed class CloseBannerLiveRegionCoalescer
    {
        private readonly Action<Action> _scheduleCallback;
        private readonly Func<(bool IsActive, string Title, string Message)> _stateProvider;
        private readonly Action _raiseAnnouncement;

        private bool _isPending;
        private bool _pendingForceReannounce;
        private string? _lastAnnouncedSignature;

        public CloseBannerLiveRegionCoalescer(
            Action<Action> scheduleCallback,
            Func<(bool IsActive, string Title, string Message)> stateProvider,
            Action raiseAnnouncement)
        {
            _scheduleCallback = scheduleCallback ?? throw new ArgumentNullException(nameof(scheduleCallback));
            _stateProvider = stateProvider ?? throw new ArgumentNullException(nameof(stateProvider));
            _raiseAnnouncement = raiseAnnouncement ?? throw new ArgumentNullException(nameof(raiseAnnouncement));
        }

        public void RequestAnnouncement(bool forceReannounce = false)
        {
            var (isActive, title, message) = _stateProvider();
            if (!isActive)
            {
                Reset();
                return;
            }

            string signature = BuildSignature(title, message);
            if (!forceReannounce &&
                !_pendingForceReannounce &&
                string.Equals(_lastAnnouncedSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            _pendingForceReannounce |= forceReannounce;
            if (_isPending)
            {
                return;
            }

            _isPending = true;
            _scheduleCallback(FlushPendingAnnouncement);
        }

        public void Reset()
        {
            _lastAnnouncedSignature = null;
            _pendingForceReannounce = false;
        }

        private void FlushPendingAnnouncement()
        {
            _isPending = false;
            bool force = _pendingForceReannounce;
            _pendingForceReannounce = false;

            var (isActive, title, message) = _stateProvider();
            if (!isActive)
            {
                _lastAnnouncedSignature = null;
                return;
            }

            string signature = BuildSignature(title, message);
            if (!force && string.Equals(_lastAnnouncedSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            _lastAnnouncedSignature = signature;
            _raiseAnnouncement();
        }

        private static string BuildSignature(string? title, string? message)
        {
            return $"{title ?? string.Empty}\n{message ?? string.Empty}";
        }
    }
}
