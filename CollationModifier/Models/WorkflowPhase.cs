namespace CollationModifier.Models
{
    public enum WorkflowPhase
    {
        Idle = 0,
        Connecting = 1,
        Preflight = 2,
        Confirmation = 3,
        Backup = 4,
        Alteration = 5,
        Rollback = 6,
        Faulted = 7
    }
}
