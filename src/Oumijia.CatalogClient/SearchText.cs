using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Oumijia.CatalogClient
{
    /// <summary>
    /// Search-only normalization. It never rewrites the canonical EPLAN part key.
    /// NFD → strip combining marks → đ/Đ→d → lowercase → NFC.
    /// </summary>
    public static class SearchTextNormalizer
    {
        public const int MaxInputLength = 1024;

        public static string Normalize(string input)
        {
            if (String.IsNullOrEmpty(input)) return String.Empty;
            string bounded = input.Length > MaxInputLength ? input.Substring(0, MaxInputLength) : input;
            string decomposed = bounded.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char raw in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(raw) == UnicodeCategory.NonSpacingMark) continue;
                char ch = raw;
                if (ch == '\u0110' || ch == '\u0111') ch = 'd'; // Đ/đ
                sb.Append(Char.ToLowerInvariant(ch));
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>Counts Unicode code points, so a surrogate pair counts as one character.</summary>
        public static int UnicodeLength(string value)
        {
            if (String.IsNullOrEmpty(value)) return 0;
            int count = 0;
            for (int i = 0; i < value.Length; i++)
            {
                count++;
                if (Char.IsHighSurrogate(value[i]) && i + 1 < value.Length && Char.IsLowSurrogate(value[i + 1])) i++;
            }
            return count;
        }
    }

    /// <summary>
    /// Production FTS5 query escaping. SQL parameter binding prevents SQL structure changes,
    /// but FTS5 still parses the bound value as a query language, so every user token is quoted.
    /// </summary>
    public static class FtsQueryEscaper
    {
        public const int MaxQueryLength = 512;
        public const int MaxTokens = 16;

        /// <summary>Quoted phrase for trigram substring search (whole input, quotes doubled).</summary>
        public static string EscapePhrase(string input)
        {
            string value = Bound(input);
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>AND of quoted tokens for unicode61 token search. Drops punctuation-only tokens.</summary>
        public static string EscapeAndQuery(string input)
        {
            List<string> tokens = Tokenize(input);
            if (tokens.Count == 0) return String.Empty;
            var parts = new List<string>(tokens.Count);
            foreach (string token in tokens) parts.Add("\"" + token.Replace("\"", "\"\"") + "\"");
            return String.Join(" AND ", parts.ToArray());
        }

        public static bool HasSearchableTerm(string input)
        {
            return Tokenize(input).Count > 0;
        }

        public static bool IsShortForTrigram(string normalizedInput)
        {
            return SearchTextNormalizer.UnicodeLength(normalizedInput ?? String.Empty) < 3;
        }

        private static List<string> Tokenize(string input)
        {
            var tokens = new List<string>();
            string value = Bound(input);
            foreach (string raw in value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                bool hasLetterOrDigit = false;
                foreach (char ch in raw)
                    if (Char.IsLetterOrDigit(ch)) { hasLetterOrDigit = true; break; }
                if (!hasLetterOrDigit) continue;
                tokens.Add(raw);
                if (tokens.Count >= MaxTokens) break;
            }
            return tokens;
        }

        private static string Bound(string input)
        {
            if (String.IsNullOrEmpty(input)) return String.Empty;
            var sb = new StringBuilder(Math.Min(input.Length, MaxQueryLength));
            foreach (char ch in input)
            {
                if (ch == '\0') continue;
                if (Char.IsControl(ch) && ch != '\t') continue;
                sb.Append(ch);
                if (sb.Length >= MaxQueryLength) break;
            }
            return sb.ToString();
        }
    }
}
