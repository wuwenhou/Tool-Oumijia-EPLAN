using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Oumijia.EdzReader.Catalog;

namespace Oumijia.EdzReader.Tests
{
    /// <summary>
    /// Minimal console test harness for the strict catalog client version parser.
    /// Fixture-driven: the single source of expected values is
    /// tests/fixtures/catalog_client_version_fixtures.v1.json (copied next to the exe).
    /// </summary>
    internal static class Program
    {
        private const string FixtureName = "catalog_client_version_fixtures.v1.json";
        private const string ExpectedFixtureSha256 =
            "0b92bf64bba69e6c00c1e4600010981c4d4410fe9cb9dbc86cc044e8848be9da";

        private static int _pass;
        private static int _fail;
        private static readonly StringBuilder Failures = new StringBuilder();

        private static int Main()
        {
            string fixturePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FixtureName);
            if (!File.Exists(fixturePath))
            {
                Console.Error.WriteLine("Fixture not found: " + fixturePath);
                return 2;
            }

            string actualHash = Sha256File(fixturePath);
            Check("fixture_sha256", ExpectedFixtureSha256, actualHash, actualHash == ExpectedFixtureSha256);

            var serializer = new JavaScriptSerializer();
            var root = (Dictionary<string, object>)serializer.DeserializeObject(File.ReadAllText(fixturePath, Encoding.UTF8));

            Check("meta_schema_version", 1, Int(root["schema_version"]), Int(root["schema_version"]) == 1);
            Check("meta_format", "MAJOR.MINOR.PATCH.BUILD", Str(root["format"]), Str(root["format"]) == "MAJOR.MINOR.PATCH.BUILD");
            Check("meta_component_count", 4, Int(root["component_count"]), Int(root["component_count"]) == 4);
            Check("meta_component_min", 0, Int(root["component_min"]), Int(root["component_min"]) == 0);
            Check("meta_component_max", int.MaxValue, Int(root["component_max"]), Int(root["component_max"]) == int.MaxValue);
            Check("meta_leading_zero_policy", "REJECT", Str(root["leading_zero_policy"]), Str(root["leading_zero_policy"]) == "REJECT");

            foreach (object raw in (object[])root["valid"])
            {
                var item = (Dictionary<string, object>)raw;
                string id = Str(item["id"]);
                string value = Str(item["value"]);
                var components = (object[])item["components"];

                CatalogClientVersion version;
                CatalogClientVersionError error;
                bool ok = CatalogClientVersion.TryParse(value, out version, out error);
                Check("valid:" + id + ":parses", true, ok, ok);
                Check("valid:" + id + ":error", CatalogClientVersionError.None, error,
                    error == CatalogClientVersionError.None);
                if (ok)
                {
                    int[] actual = { version.Major, version.Minor, version.Patch, version.Build };
                    int[] expected = { Int(components[0]), Int(components[1]), Int(components[2]), Int(components[3]) };
                    Check("valid:" + id + ":components", Join(expected), Join(actual), Join(expected) == Join(actual));
                    Check("valid:" + id + ":roundtrip", value, version.ToString(), version.ToString() == value);
                }
            }

            foreach (object raw in (object[])root["invalid"])
            {
                var item = (Dictionary<string, object>)raw;
                string id = Str(item["id"]);
                object rawValue = item["value"];
                string value = rawValue == null ? null : Convert.ToString(rawValue, CultureInfo.InvariantCulture);
                string reason = Str(item["reason"]);

                CatalogClientVersion version;
                CatalogClientVersionError error;
                bool ok = CatalogClientVersion.TryParse(value, out version, out error);
                Check("invalid:" + id + ":rejected", false, ok, !ok);
                Check("invalid:" + id + ":no_default_version", "null", version, version == null);
                CatalogClientVersionError expectedError = MapReason(reason);
                Check("invalid:" + id + ":reason", expectedError, error, error == expectedError);

                bool threw = false;
                try { CatalogClientVersion.Parse(value); }
                catch (FormatException) { threw = true; }
                Check("invalid:" + id + ":parse_throws", true, threw, threw);
            }

            foreach (object raw in (object[])root["comparisons"])
            {
                var item = (Dictionary<string, object>)raw;
                string id = Str(item["id"]);
                string leftValue = Str(item["left"]);
                string rightValue = Str(item["right"]);
                int expectedOrder = Int(item["expected_order"]);

                CatalogClientVersion left = CatalogClientVersion.Parse(leftValue);
                CatalogClientVersion right = CatalogClientVersion.Parse(rightValue);
                int actualOrder = Math.Sign(left.CompareTo(right));
                Check("compare:" + id, expectedOrder, actualOrder, expectedOrder == actualOrder);
                Check("compare:" + id + ":static", expectedOrder,
                    Math.Sign(CatalogClientVersion.Compare(leftValue, rightValue)),
                    Math.Sign(CatalogClientVersion.Compare(leftValue, rightValue)) == expectedOrder);
            }

            // Additional regressions required by the milestone, kept separate from the fixture-driven cases.
            Check("regression:numeric_not_lexical", true,
                CatalogClientVersion.Compare("0.10.0.0", "0.8.0.8") > 0,
                CatalogClientVersion.Compare("0.10.0.0", "0.8.0.8") > 0);

            // Only variants NOT already present in the fixture; the fixture covers one case per category.
            ExpectError("regression:leading_zero_extra:", new[] { "1.2.0.00", "00.0.0.0" },
                CatalogClientVersionError.LeadingZero);
            ExpectError("regression:whitespace_extra:", new[] { "1. 2.0.0", "1.2.0.0\t" },
                CatalogClientVersionError.InvalidCharacter);
            ExpectError("regression:unicode_digit_extra:", new[] { "\uFF11.2.0.0" },
                CatalogClientVersionError.NonAsciiDigit);
            ExpectError("regression:overflow_extra:", new[] { "1.2.3.2147483648" },
                CatalogClientVersionError.ComponentOverflow);

            Check("regression:equals_operator", true,
                CatalogClientVersion.Parse("1.2.3.4") == CatalogClientVersion.Parse("1.2.3.4"), true);
            Check("regression:hash_consistent", true,
                CatalogClientVersion.Parse("1.2.3.4").GetHashCode() == CatalogClientVersion.Parse("1.2.3.4").GetHashCode(), true);

            // Catalog client version metadata is separate from the product version. The UI v0.8.x
            // base keeps product version 0.8.0; the catalog client stays UNASSIGNED / NOT_ENABLED.
            Check("metadata:tool_product_version", "0.8.0", CatalogClientVersionConfiguration.ToolProductVersion,
                CatalogClientVersionConfiguration.ToolProductVersion == "0.8.0");
            Check("metadata:catalog_version_unassigned", "UNASSIGNED", CatalogClientVersionConfiguration.CatalogClientVersion,
                CatalogClientVersionConfiguration.CatalogClientVersion == "UNASSIGNED");
            Check("metadata:not_enabled", false, CatalogClientVersionConfiguration.IsAssigned,
                !CatalogClientVersionConfiguration.IsAssigned);
            CatalogClientVersion assigned;
            Check("metadata:try_get_assigned_false", false, CatalogClientVersionConfiguration.TryGetAssigned(out assigned),
                !CatalogClientVersionConfiguration.TryGetAssigned(out assigned) && assigned == null);
            Check("metadata:never_zero_version", true,
                CatalogClientVersionConfiguration.CatalogClientVersion != "0.0.0.0", true);
            Check("metadata:describe_not_enabled", true,
                CatalogClientVersionConfiguration.Describe().StartsWith("NOT_ENABLED", StringComparison.Ordinal), true);

            Console.WriteLine();
            Console.WriteLine("TOTAL=" + (_pass + _fail) + " PASS=" + _pass + " FAIL=" + _fail);
            if (_fail > 0)
            {
                Console.WriteLine(Failures.ToString());
                return 1;
            }
            return 0;
        }

        private static void ExpectError(string prefix, string[] values, CatalogClientVersionError expected)
        {
            foreach (string value in values)
            {
                CatalogClientVersion version;
                CatalogClientVersionError error;
                CatalogClientVersion.TryParse(value, out version, out error);
                Check(prefix + Escape(value), expected, error, error == expected && version == null);
            }
        }

        private static CatalogClientVersionError MapReason(string reason)
        {
            switch (reason)
            {
                case "NULL_INPUT": return CatalogClientVersionError.NullInput;
                case "EMPTY": return CatalogClientVersionError.Empty;
                case "LEADING_ZERO": return CatalogClientVersionError.LeadingZero;
                case "COMPONENT_COUNT": return CatalogClientVersionError.ComponentCount;
                case "EMPTY_COMPONENT": return CatalogClientVersionError.EmptyComponent;
                case "NON_NUMERIC": return CatalogClientVersionError.NonNumeric;
                case "INVALID_CHARACTER": return CatalogClientVersionError.InvalidCharacter;
                case "COMPONENT_OVERFLOW": return CatalogClientVersionError.ComponentOverflow;
                case "NON_ASCII_DIGIT": return CatalogClientVersionError.NonAsciiDigit;
                default: throw new InvalidOperationException("Unknown fixture reason: " + reason);
            }
        }

        private static void Check(string name, object expected, object actual, bool ok)
        {
            if (ok)
            {
                _pass++;
                Console.WriteLine("PASS | " + name);
            }
            else
            {
                _fail++;
                Console.WriteLine("FAIL | " + name + " | expected=" + Display(expected) + " | actual=" + Display(actual));
                Failures.AppendLine(name + ": expected=" + Display(expected) + " actual=" + Display(actual));
            }
        }

        private static string Display(object value)
        {
            if (value == null) return "null";
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            // Keep the console/log ASCII-safe; escape non-ASCII code points.
            var sb = new StringBuilder();
            foreach (char ch in text)
            {
                if (ch < 128) sb.Append(ch);
                else sb.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Escape(string value)
        {
            return Display(value).Replace(" ", "_").Replace("\t", "\\t");
        }

        private static string Join(int[] values)
        {
            return String.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray());
        }

        private static string Str(object value) { return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture); }
        private static int Int(object value) { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }

        private static string Sha256File(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
