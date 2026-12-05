using System;
using System.Collections.Generic;

namespace CollationModifier.Models
{
    public class ServerInitializationData
    {
        public string? DefaultBackupDirectory { get; set; }

        public List<DatabaseInfo> Databases { get; set; } = new();

        public List<string> SupportedCollations { get; set; } = new();

        public List<CollationInfo> CollationCatalog { get; set; } = new();

        public Dictionary<string, string> CollationDescriptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        internal HashSet<string>? SupportedCollationLookup { get; set; }

        internal bool IsCanonicalCatalog { get; set; }
    }
}
