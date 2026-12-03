using System;

namespace CollationModifier.Models
{
    public sealed class CollationAlterationResult
    {
        public bool Succeeded { get; init; }
        public bool WasCancelled { get; init; }
        public bool SingleUserStarted { get; init; }
        public bool RollbackAttempted { get; init; }
        public bool RollbackSucceeded { get; init; }
        public bool MultiUserRestored { get; init; }
        public string RestoredUserAccessMode { get; init; } = DatabaseWritabilityInfo.MultiUserMode;
        public Exception? PrimaryException { get; init; }
        public Exception? RollbackException { get; init; }
    }
}
