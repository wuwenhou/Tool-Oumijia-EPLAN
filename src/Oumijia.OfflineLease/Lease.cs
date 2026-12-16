using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Oumijia.OfflineLease
{
    public enum LeaseError
    {
        None = 0,
        MalformedToken,
        UnknownKeyId,
        BadSignature,
        InvalidPayload,
        Expired,
        NotYetValid,
        LeaseTooLong,
        PeriodMismatch,
        LicenseMismatch,
        DeviceMismatch
    }

    public sealed class LeaseClaims
    {
        public long V { get; set; }
        public string Typ { get; set; }
        public string Iss { get; set; }
        public string Aud { get; set; }
        public string Kid { get; set; }
        public string Sub { get; set; }
        public string Dev { get; set; }
        public string Plan { get; set; }
        public long PeriodStart { get; set; }
        public long PeriodEnd { get; set; }
        public long PeriodIndex { get; set; }
        public string GrantId { get; set; }
        public string LeaseId { get; set; }
        public long CreditsGranted { get; set; }
        public long Iat { get; set; }
        public long Exp { get; set; }

        public DateTime IssuedAtUtc { get { return UnixTime.ToUtc(Iat); } }
        public DateTime ExpiresAtUtc { get { return UnixTime.ToUtc(Exp); } }
        public DateTime PeriodStartUtc { get { return UnixTime.ToUtc(PeriodStart); } }
        public DateTime PeriodEndUtc { get { return UnixTime.ToUtc(PeriodEnd); } }
    }

    public sealed class LeaseValidationResult
    {
        public bool IsValid { get; set; }
        public LeaseError Error { get; set; }
        public string Message { get; set; }
        public LeaseClaims Claims { get; set; }
    }

    public sealed class LeaseKeyRing
    {
        private readonly Dictionary<string, byte[]> _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        public LeaseKeyRing(IEnumerable<KeyValuePair<string, string>> kidToPublicKeyHex)
        {
            foreach (var pair in kidToPublicKeyHex)
                _keys[pair.Key] = Hex.Decode(pair.Value);
        }

        public bool TryGet(string kid, out byte[] publicKey)
        {
            publicKey = null;
            return kid != null && _keys.TryGetValue(kid, out publicKey) && publicKey.Length == 32;
        }

        public IEnumerable<string> Kids { get { return _keys.Keys; } }
    }

    /// <summary>
    /// Verifies <c>oumj-lease1.&lt;payload&gt;.&lt;sig&gt;</c>. Signature input is the ASCII bytes
    /// <c>oumj-lease1.</c> plus the exact payload segment (never re-serialized JSON).
    /// Only public keys are used; no private key exists on Windows.
    /// </summary>
    public static class LeaseTokenVerifier
    {
        public const string Prefix = "oumj-lease1";
        public const long MaxLeaseSeconds = 72 * 3600;
        public const long ClockSkewSeconds = 120;

        public static LeaseValidationResult Verify(string token, LeaseKeyRing keys, DateTime nowUtc,
            string expectedLicenseId = null, string expectedDeviceHash = null)
        {
            var result = new LeaseValidationResult { Error = LeaseError.None };
            if (String.IsNullOrEmpty(token)) return Fail(result, LeaseError.MalformedToken, "Token is empty.");
            string[] parts = token.Split('.');
            if (parts.Length != 3 || parts[0] != Prefix) return Fail(result, LeaseError.MalformedToken, "Token must have three segments and the oumj-lease1 prefix.");

            LeaseClaims claims;
            try
            {
                byte[] payload = Base64Url.Decode(parts[1]);
                var json = StrictJson.ParseObject(Encoding.UTF8.GetString(payload));
                claims = ParseClaims(json);
            }
            catch (OfflineLeaseException ex) { return Fail(result, LeaseError.InvalidPayload, ex.Message); }
            catch (Exception ex) { return Fail(result, LeaseError.InvalidPayload, ex.GetType().Name + ": " + ex.Message); }
            result.Claims = claims;

            byte[] publicKey;
            if (!keys.TryGet(claims.Kid, out publicKey)) return Fail(result, LeaseError.UnknownKeyId, "Unknown kid: " + claims.Kid);

            byte[] signature;
            try { signature = Base64Url.Decode(parts[2]); }
            catch (OfflineLeaseException ex) { return Fail(result, LeaseError.BadSignature, ex.Message); }
            byte[] signingInput = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
            if (!VerifyEd25519(publicKey, signingInput, signature)) return Fail(result, LeaseError.BadSignature, "Ed25519 signature is invalid.");

            if (claims.V != 2) return Fail(result, LeaseError.InvalidPayload, "Unsupported lease version: " + claims.V);
            if (claims.Typ != "offline-lease") return Fail(result, LeaseError.InvalidPayload, "Unexpected typ.");
            if (claims.Iss != "oumijia-license-server") return Fail(result, LeaseError.InvalidPayload, "Unexpected iss.");
            if (claims.Aud != "oumijia-catalog") return Fail(result, LeaseError.InvalidPayload, "Unexpected aud.");
            if (claims.Exp <= claims.Iat) return Fail(result, LeaseError.InvalidPayload, "exp must be after iat.");
            if (claims.Exp - claims.Iat > MaxLeaseSeconds) return Fail(result, LeaseError.LeaseTooLong, "Lease exceeds 72 hours.");
            if (claims.Exp > claims.PeriodEnd) return Fail(result, LeaseError.PeriodMismatch, "Lease expires after the period end.");
            if (claims.PeriodEnd <= claims.PeriodStart) return Fail(result, LeaseError.PeriodMismatch, "Invalid period bounds.");
            if (claims.Iat < claims.PeriodStart || claims.Iat >= claims.PeriodEnd) return Fail(result, LeaseError.PeriodMismatch, "iat is outside the period.");
            if (claims.CreditsGranted <= 0) return Fail(result, LeaseError.InvalidPayload, "credits_granted must be positive.");

            DateTime now = nowUtc.ToUniversalTime();
            if (now < UnixTime.ToUtc(claims.Iat).AddSeconds(-ClockSkewSeconds)) return Fail(result, LeaseError.NotYetValid, "Lease iat is in the future.");
            if (now >= UnixTime.ToUtc(claims.Exp)) return Fail(result, LeaseError.Expired, "Lease has expired.");

            if (!String.IsNullOrEmpty(expectedLicenseId) && !String.Equals(expectedLicenseId, claims.Sub, StringComparison.Ordinal))
                return Fail(result, LeaseError.LicenseMismatch, "Lease license does not match the active license.");
            if (!String.IsNullOrEmpty(expectedDeviceHash) && !String.Equals(expectedDeviceHash, claims.Dev, StringComparison.Ordinal))
                return Fail(result, LeaseError.DeviceMismatch, "Lease device does not match this device.");

            result.IsValid = true;
            return result;
        }

        public static byte[] BuildSigningInput(string payloadSegment)
        {
            return Encoding.ASCII.GetBytes(Prefix + "." + payloadSegment);
        }

        public static bool VerifyEd25519(byte[] publicKey, byte[] message, byte[] signature)
        {
            if (publicKey == null || publicKey.Length != 32 || signature == null || signature.Length != 64) return false;
            try
            {
                var verifier = new Ed25519Signer();
                verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
                verifier.BlockUpdate(message, 0, message.Length);
                return verifier.VerifySignature(signature);
            }
            catch { return false; }
        }

        private static LeaseClaims ParseClaims(Dictionary<string, object> json)
        {
            return new LeaseClaims
            {
                V = RequiredLong(json, "v"),
                Typ = RequiredString(json, "typ"),
                Iss = RequiredString(json, "iss"),
                Aud = RequiredString(json, "aud"),
                Kid = RequiredString(json, "kid"),
                Sub = RequiredString(json, "sub"),
                Dev = RequiredString(json, "dev"),
                Plan = RequiredString(json, "plan"),
                PeriodStart = RequiredLong(json, "period_start"),
                PeriodEnd = RequiredLong(json, "period_end"),
                PeriodIndex = RequiredLong(json, "period_index"),
                GrantId = RequiredString(json, "grant_id"),
                LeaseId = RequiredString(json, "lease_id"),
                CreditsGranted = RequiredLong(json, "credits_granted"),
                Iat = RequiredLong(json, "iat"),
                Exp = RequiredLong(json, "exp")
            };
        }

        private static string RequiredString(Dictionary<string, object> json, string key)
        {
            object value;
            if (!json.TryGetValue(key, out value) || !(value is string) || ((string)value).Length == 0)
                throw new OfflineLeaseException("CLAIM_INVALID", "Missing or invalid string claim: " + key);
            return (string)value;
        }

        private static long RequiredLong(Dictionary<string, object> json, string key)
        {
            object value;
            if (!json.TryGetValue(key, out value) || !(value is long))
                throw new OfflineLeaseException("CLAIM_INVALID", "Missing or invalid integer claim: " + key);
            return (long)value;
        }

        private static LeaseValidationResult Fail(LeaseValidationResult result, LeaseError error, string message)
        {
            result.IsValid = false;
            result.Error = error;
            result.Message = message;
            return result;
        }
    }
}
