using System;
using System.Reflection;

namespace Oumijia.EdzReader.Catalog
{
    /// <summary>
    /// Reads the optional catalog-client-version build metadata.
    /// This is separate from the Tool product version and from the DLL file version.
    /// The current Tool release is NOT_ENABLED / UNASSIGNED; <c>0.0.0.0</c> is never used as a fake assignment.
    /// </summary>
    public static class CatalogClientVersionConfiguration
    {
        public const string UnassignedValue = "UNASSIGNED";
        public const string MetadataKey = "Oumijia.CatalogClientVersion";
        public const string ProductVersionMetadataKey = "Oumijia.ToolProductVersion";

        private sealed class State
        {
            public string CatalogClientVersion;
            public string ToolProductVersion;
            public bool IsAssigned;
            public CatalogClientVersion Parsed;
            public CatalogClientVersionError Error;
        }

        private static readonly Lazy<State> Cached = new Lazy<State>(ReadState);

        public static string ToolProductVersion { get { return Cached.Value.ToolProductVersion; } }
        public static string CatalogClientVersion { get { return Cached.Value.CatalogClientVersion; } }

        /// <summary>True only when a value was supplied AND it passed the strict grammar.</summary>
        public static bool IsAssigned { get { return Cached.Value.IsAssigned; } }
        public static CatalogClientVersionError LastError { get { return Cached.Value.Error; } }

        /// <summary>Fail closed: unassigned or invalid metadata returns false and a null version.</summary>
        public static bool TryGetAssigned(out CatalogClientVersion version)
        {
            State state = Cached.Value;
            version = state.IsAssigned ? state.Parsed : null;
            return version != null;
        }

        public static string Describe()
        {
            State state = Cached.Value;
            if (String.Equals(state.CatalogClientVersion, UnassignedValue, StringComparison.Ordinal))
                return "NOT_ENABLED (UNASSIGNED) - Tool " + state.ToolProductVersion +
                       " is not a supported catalog client.";
            if (!state.IsAssigned)
                return "INVALID (" + state.Error + ") - treated as unassigned, never as newest.";
            return "ENABLED " + state.Parsed;
        }

        private static State ReadState()
        {
            Assembly assembly = typeof(CatalogClientVersionConfiguration).Assembly;
            string value = ReadMetadata(assembly, MetadataKey);
            string product = ReadMetadata(assembly, ProductVersionMetadataKey) ?? "";
            if (String.IsNullOrEmpty(value)) value = UnassignedValue;

            if (String.Equals(value, UnassignedValue, StringComparison.Ordinal))
            {
                return new State
                {
                    CatalogClientVersion = UnassignedValue,
                    ToolProductVersion = product,
                    IsAssigned = false,
                    Error = CatalogClientVersionError.None
                };
            }

            CatalogClientVersion parsed;
            CatalogClientVersionError error;
            // Qualify the type: the static property below has the same name.
            bool ok = Oumijia.EdzReader.Catalog.CatalogClientVersion.TryParse(value, out parsed, out error);
            return new State
            {
                CatalogClientVersion = value,
                ToolProductVersion = product,
                IsAssigned = ok,
                Parsed = ok ? parsed : null,
                Error = ok ? CatalogClientVersionError.None : error
            };
        }

        private static string ReadMetadata(Assembly assembly, string key)
        {
            object[] attributes = assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false);
            for (int i = 0; i < attributes.Length; i++)
            {
                var metadata = (AssemblyMetadataAttribute)attributes[i];
                if (String.Equals(metadata.Key, key, StringComparison.Ordinal)) return metadata.Value;
            }
            return null;
        }
    }
}
