using System;
using System.Globalization;

namespace Oumijia.EdzReader.Catalog
{
    /// <summary>Machine-readable failure category for catalog client version parsing.</summary>
    public enum CatalogClientVersionError
    {
        None = 0,
        NullInput,
        Empty,
        ComponentCount,
        EmptyComponent,
        NonNumeric,
        InvalidCharacter,
        NonAsciiDigit,
        LeadingZero,
        ComponentOverflow
    }

    /// <summary>
    /// Strict catalog client version <c>MAJOR.MINOR.PATCH.BUILD</c>.
    /// Exactly four ASCII decimal components, each in 0..2147483647, no leading zeros.
    /// Comparison is always on the integer tuple, never on the string form.
    /// Invalid input never produces a default or "newest" version.
    /// </summary>
    public sealed class CatalogClientVersion : IComparable<CatalogClientVersion>, IComparable,
        IEquatable<CatalogClientVersion>
    {
        public const int ComponentCount = 4;
        public const int ComponentMin = 0;
        public const int ComponentMax = int.MaxValue;

        public CatalogClientVersion(int major, int minor, int patch, int build)
        {
            if (major < ComponentMin || minor < ComponentMin || patch < ComponentMin || build < ComponentMin)
                throw new ArgumentOutOfRangeException("components", "Catalog client version components must be non-negative.");
            Major = major;
            Minor = minor;
            Patch = patch;
            Build = build;
        }

        public int Major { get; private set; }
        public int Minor { get; private set; }
        public int Patch { get; private set; }
        public int Build { get; private set; }

        public static bool TryParse(string value, out CatalogClientVersion version)
        {
            CatalogClientVersionError error;
            return TryParse(value, out version, out error);
        }

        /// <summary>
        /// Parses the canonical grammar. Returns false and a stable <paramref name="error"/> category on failure;
        /// never returns a partially parsed or default version.
        /// </summary>
        public static bool TryParse(string value, out CatalogClientVersion version, out CatalogClientVersionError error)
        {
            version = null;
            if (value == null) { error = CatalogClientVersionError.NullInput; return false; }
            if (value.Length == 0) { error = CatalogClientVersionError.Empty; return false; }

            string[] parts = value.Split('.');
            if (parts.Length != ComponentCount) { error = CatalogClientVersionError.ComponentCount; return false; }

            int[] numbers = new int[ComponentCount];
            for (int i = 0; i < ComponentCount; i++)
            {
                string part = parts[i];
                if (part.Length == 0) { error = CatalogClientVersionError.EmptyComponent; return false; }
                for (int k = 0; k < part.Length; k++)
                {
                    char ch = part[k];
                    if (ch >= '0' && ch <= '9') continue;
                    if (ch > 127)
                    {
                        error = Char.IsDigit(ch)
                            ? CatalogClientVersionError.NonAsciiDigit
                            : CatalogClientVersionError.InvalidCharacter;
                        return false;
                    }
                    if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
                    {
                        error = CatalogClientVersionError.NonNumeric;
                        return false;
                    }
                    error = CatalogClientVersionError.InvalidCharacter;
                    return false;
                }
                if (part.Length > 1 && part[0] == '0') { error = CatalogClientVersionError.LeadingZero; return false; }

                int number;
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                {
                    error = CatalogClientVersionError.ComponentOverflow;
                    return false;
                }
                numbers[i] = number;
            }

            version = new CatalogClientVersion(numbers[0], numbers[1], numbers[2], numbers[3]);
            error = CatalogClientVersionError.None;
            return true;
        }

        /// <summary>Strict parse; throws <see cref="FormatException"/> with the failure category on invalid input.</summary>
        public static CatalogClientVersion Parse(string value)
        {
            CatalogClientVersion version;
            CatalogClientVersionError error;
            if (!TryParse(value, out version, out error))
                throw new FormatException("Catalog client version is invalid (" + error + ").");
            return version;
        }

        /// <summary>Numeric tuple comparison. Invalid input throws; it is never treated as newest.</summary>
        public static int Compare(string left, string right)
        {
            return Parse(left).CompareTo(Parse(right));
        }

        public int CompareTo(CatalogClientVersion other)
        {
            if (ReferenceEquals(other, null)) return 1;
            int result = Major.CompareTo(other.Major);
            if (result != 0) return result;
            result = Minor.CompareTo(other.Minor);
            if (result != 0) return result;
            result = Patch.CompareTo(other.Patch);
            if (result != 0) return result;
            return Build.CompareTo(other.Build);
        }

        int IComparable.CompareTo(object obj)
        {
            if (obj == null) return 1;
            if (!(obj is CatalogClientVersion)) throw new ArgumentException("Object is not a CatalogClientVersion.", "obj");
            return CompareTo((CatalogClientVersion)obj);
        }

        public bool Equals(CatalogClientVersion other)
        {
            return !ReferenceEquals(other, null) && CompareTo(other) == 0;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as CatalogClientVersion);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Major;
                hash = (hash * 397) ^ Minor;
                hash = (hash * 397) ^ Patch;
                hash = (hash * 397) ^ Build;
                return hash;
            }
        }

        public override string ToString()
        {
            return Major.ToString(CultureInfo.InvariantCulture) + "." +
                   Minor.ToString(CultureInfo.InvariantCulture) + "." +
                   Patch.ToString(CultureInfo.InvariantCulture) + "." +
                   Build.ToString(CultureInfo.InvariantCulture);
        }

        public static bool operator <(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) < 0; }
        public static bool operator >(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) > 0; }
        public static bool operator <=(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) <= 0; }
        public static bool operator >=(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) >= 0; }
        public static bool operator ==(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) == 0; }
        public static bool operator !=(CatalogClientVersion left, CatalogClientVersion right) { return CompareNullSafe(left, right) != 0; }

        private static int CompareNullSafe(CatalogClientVersion left, CatalogClientVersion right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (ReferenceEquals(left, null)) return -1;
            return left.CompareTo(right);
        }
    }
}
