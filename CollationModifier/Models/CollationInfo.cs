namespace CollationModifier.Models
{
    public sealed class CollationInfo
    {
        public string Name { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

        public override string ToString() => Name;
    }
}
