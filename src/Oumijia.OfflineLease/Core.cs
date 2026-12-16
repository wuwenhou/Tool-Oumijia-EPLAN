using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Oumijia.OfflineLease
{
    public sealed class OfflineLeaseException : Exception
    {
        public OfflineLeaseException(string errorCode, string message) : base(message) { ErrorCode = errorCode; }
        public string ErrorCode { get; private set; }
    }

    public static class Base64Url
    {
        public static string Encode(byte[] bytes)
        {
            if (bytes == null) return null;
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Canonical unpadded Base64URL only. Rejects padding and non-canonical encodings.</summary>
        public static byte[] Decode(string value)
        {
            if (value == null) throw new OfflineLeaseException("BASE64URL_INVALID", "Value is null.");
            if (value.IndexOf('=') >= 0) throw new OfflineLeaseException("BASE64URL_INVALID", "Padding is not allowed.");
            string s = value.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 0: break;
                case 2: s += "=="; break;
                case 3: s += "="; break;
                default: throw new OfflineLeaseException("BASE64URL_INVALID", "Invalid Base64URL length.");
            }
            byte[] bytes;
            try { bytes = Convert.FromBase64String(s); }
            catch (FormatException) { throw new OfflineLeaseException("BASE64URL_INVALID", "Invalid Base64URL characters."); }
            if (Encode(bytes) != value)
                throw new OfflineLeaseException("BASE64URL_INVALID", "Non-canonical Base64URL encoding.");
            return bytes;
        }
    }

    public static class Hex
    {
        public static string Encode(byte[] bytes) { return bytes == null ? null : BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

        public static byte[] Decode(string hex)
        {
            if (hex == null || hex.Length % 2 != 0) throw new OfflineLeaseException("HEX_INVALID", "Hex length is invalid.");
            try
            {
                byte[] bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                    bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return bytes;
            }
            catch (FormatException) { throw new OfflineLeaseException("HEX_INVALID", "Hex characters are invalid."); }
        }
    }

    public static class UnixTime
    {
        public static DateTime ToUtc(long seconds) { return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime; }
        public static long FromUtc(DateTime value) { return new DateTimeOffset(value.ToUniversalTime()).ToUnixTimeSeconds(); }
    }

    /// <summary>
    /// Strict JSON parser for contract payloads: rejects duplicate keys, trailing data, floats/exponents
    /// and malformed escapes. Objects become Dictionary&lt;string,object&gt;, arrays List&lt;object&gt;,
    /// strings string, integers long, booleans bool, null null.
    /// </summary>
    public static class StrictJson
    {
        public static object Parse(string text)
        {
            if (text == null) throw new OfflineLeaseException("JSON_INVALID", "JSON is null.");
            int index = 0;
            object value = ParseValue(text, ref index);
            SkipWhitespace(text, ref index);
            if (index != text.Length) throw new OfflineLeaseException("JSON_TRAILING_DATA", "Trailing data after JSON value.");
            return value;
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            var value = Parse(text) as Dictionary<string, object>;
            if (value == null) throw new OfflineLeaseException("JSON_TYPE", "Expected a JSON object.");
            return value;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) throw new OfflineLeaseException("JSON_INVALID", "Unexpected end of JSON.");
            char ch = s[i];
            if (ch == '{') return ParseObjectBody(s, ref i);
            if (ch == '[') return ParseArray(s, ref i);
            if (ch == '"') return ParseString(s, ref i);
            if (ch == 't') { Expect(s, ref i, "true"); return true; }
            if (ch == 'f') { Expect(s, ref i, "false"); return false; }
            if (ch == 'n') { Expect(s, ref i, "null"); return null; }
            return ParseInteger(s, ref i);
        }

        private static Dictionary<string, object> ParseObjectBody(string s, ref int i)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            i++; // {
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return result; }
            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new OfflineLeaseException("JSON_INVALID", "Expected object key.");
                string key = ParseString(s, ref i);
                if (result.ContainsKey(key)) throw new OfflineLeaseException("JSON_DUPLICATE_KEY", "Duplicate JSON key: " + key);
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new OfflineLeaseException("JSON_INVALID", "Expected ':'.");
                i++;
                result[key] = ParseValue(s, ref i);
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new OfflineLeaseException("JSON_INVALID", "Unterminated object.");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return result; }
                throw new OfflineLeaseException("JSON_INVALID", "Expected ',' or '}'.");
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var result = new List<object>();
            i++; // [
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return result; }
            while (true)
            {
                result.Add(ParseValue(s, ref i));
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new OfflineLeaseException("JSON_INVALID", "Unterminated array.");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return result; }
                throw new OfflineLeaseException("JSON_INVALID", "Expected ',' or ']'.");
            }
        }

        private static string ParseString(string s, ref int i)
        {
            i++; // opening quote
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char ch = s[i++];
                if (ch == '"') return sb.ToString();
                if (ch == '\\')
                {
                    if (i >= s.Length) throw new OfflineLeaseException("JSON_INVALID", "Unterminated escape.");
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new OfflineLeaseException("JSON_INVALID", "Truncated \\u escape.");
                            string hex = s.Substring(i, 4); i += 4;
                            int code;
                            if (!Int32.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                throw new OfflineLeaseException("JSON_INVALID", "Invalid \\u escape.");
                            sb.Append((char)code);
                            break;
                        default: throw new OfflineLeaseException("JSON_INVALID", "Invalid escape.");
                    }
                }
                else
                {
                    if (ch < 0x20) throw new OfflineLeaseException("JSON_INVALID", "Control character in string.");
                    sb.Append(ch);
                }
            }
            throw new OfflineLeaseException("JSON_INVALID", "Unterminated string.");
        }

        private static long ParseInteger(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && s[i] == '-') i++;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            if (start == i) throw new OfflineLeaseException("JSON_INVALID", "Expected value.");
            if (i < s.Length && (s[i] == '.' || s[i] == 'e' || s[i] == 'E'))
                throw new OfflineLeaseException("JSON_NON_INTEGER", "Only integer numbers are allowed in contract JSON.");
            string raw = s.Substring(start, i - start);
            long value;
            if (!Int64.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                throw new OfflineLeaseException("JSON_NUMBER_OVERFLOW", "Integer is out of range.");
            if (raw.Length > 1 && raw[0] == '0') throw new OfflineLeaseException("JSON_INVALID", "Leading zero in number.");
            if (raw.Length > 2 && raw[0] == '-' && raw[1] == '0') throw new OfflineLeaseException("JSON_INVALID", "Leading zero in number.");
            return value;
        }

        private static void Expect(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length || String.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new OfflineLeaseException("JSON_INVALID", "Expected " + literal + ".");
            i += literal.Length;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }
    }

    /// <summary>DPAPI CurrentUser state store. Used for lease cache, quota UI cache, nonces and device keys.</summary>
    public sealed class DpapiStateStore
    {
        private readonly string _directory;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public DpapiStateStore(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory)) throw new ArgumentException("State directory is required.", "directory");
            _directory = directory;
        }

        public string DirectoryPath { get { return _directory; } }

        public bool Exists(string name) { return File.Exists(Path.Combine(_directory, name + ".dpapi")); }

        public T Load<T>(string name) where T : class
        {
            string path = Path.Combine(_directory, name + ".dpapi");
            if (!File.Exists(path)) return null;
            byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try { return _json.Deserialize<T>(Encoding.UTF8.GetString(clear)); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        public void Save<T>(string name, T value)
        {
            Directory.CreateDirectory(_directory);
            string path = Path.Combine(_directory, name + ".dpapi");
            string temp = path + ".tmp";
            byte[] clear = Encoding.UTF8.GetBytes(_json.Serialize(value));
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            try
            {
                File.WriteAllBytes(temp, encrypted);
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            }
            finally
            {
                Array.Clear(clear, 0, clear.Length);
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public void Delete(string name)
        {
            try { string path = Path.Combine(_directory, name + ".dpapi"); if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
