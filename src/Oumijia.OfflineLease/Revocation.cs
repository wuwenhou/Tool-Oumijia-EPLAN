using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Oumijia.OfflineLease
{
    public sealed class RevocationEvent
    {
        public long Sequence { get; set; }
        public string GrantId { get; set; }
        public string LeaseId { get; set; }
        public string LicenseId { get; set; }
        public string DeviceHash { get; set; }
        public string RevokedAt { get; set; }
        public string Reason { get; set; }
        public string EventId { get; set; }
        public string Signature { get; set; }
    }

    public sealed class RevocationVerifyResult
    {
        public bool IsValid { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string ComputedEventId { get; set; }
    }

    public enum RevocationApplyStatus { Applied, Duplicate, Gap, Conflict, Invalid }

    public sealed class RevocationEntry
    {
        public string EventId { get; set; }
        public long Sequence { get; set; }
        public string GrantId { get; set; }
        public string LeaseId { get; set; }
        public string LicenseId { get; set; }
        public string DeviceHash { get; set; }
        public string RevokedAt { get; set; }
        public string Reason { get; set; }
    }

    public sealed class RevocationState
    {
        public long LastSequence { get; set; }
        public List<RevocationEntry> Applied { get; set; }
        public List<RevocationEntry> Pending { get; set; }
    }

    /// <summary>
    /// Revocation event v1: the received event_id is never trusted; it is recomputed from the
    /// canonical JSON of the six identity fields, then the Ed25519 signature is verified.
    /// </summary>
    public static class RevocationEventVerifier
    {
        public const string Domain = "oumj-revocation1";

        public static RevocationVerifyResult Verify(RevocationEvent ev, LeaseKeyRing keys)
        {
            if (ev == null) return Fail("REVOCATION_EVENT_INVALID", "Event is null.", null);
            string canonical = CanonicalIdentityJson(ev);
            string computed = "rev_" + Hex.Encode(Sha256(Encoding.UTF8.GetBytes(canonical)));
            if (!String.Equals(ev.EventId, computed, StringComparison.Ordinal))
                return Fail("REVOCATION_EVENT_ID_MISMATCH", "event_id does not match the canonical identity fields.", computed);

            byte[] message = BuildSignatureMessage(ev);
            byte[] signature;
            try { signature = Base64Url.Decode(ev.Signature); }
            catch (OfflineLeaseException ex) { return Fail("REVOCATION_SIGNATURE_INVALID", ex.Message, computed); }
            foreach (string kid in keys.Kids)
            {
                byte[] publicKey;
                if (keys.TryGet(kid, out publicKey) && LeaseTokenVerifier.VerifyEd25519(publicKey, message, signature))
                    return new RevocationVerifyResult { IsValid = true, ComputedEventId = computed };
            }
            return Fail("REVOCATION_SIGNATURE_INVALID", "No configured public key verifies the event signature.", computed);
        }

        /// <summary>Canonical JSON: sorted keys, no whitespace, UTF-8 (used for event_id).</summary>
        public static string CanonicalIdentityJson(RevocationEvent ev)
        {
            return "{" +
                "\"device_hash\":" + Quote(ev.DeviceHash) + "," +
                "\"grant_id\":" + Quote(ev.GrantId) + "," +
                "\"lease_id\":" + Quote(ev.LeaseId) + "," +
                "\"license_id\":" + Quote(ev.LicenseId) + "," +
                "\"reason\":" + Quote(ev.Reason) + "," +
                "\"revoked_at\":" + Quote(ev.RevokedAt) +
            "}";
        }

        /// <summary>LF-joined UTF-8 message, no trailing LF.</summary>
        public static byte[] BuildSignatureMessage(RevocationEvent ev)
        {
            string message = Domain + "\n" + ev.GrantId + "\n" + ev.LeaseId + "\n" + ev.LicenseId +
                             "\n" + ev.DeviceHash + "\n" + ev.RevokedAt + "\n" + ev.Reason + "\n" +
                             ev.Sequence.ToString(CultureInfo.InvariantCulture);
            return Encoding.UTF8.GetBytes(message);
        }

        public static byte[] Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        private static string Quote(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char ch in value)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static RevocationVerifyResult Fail(string code, string message, string computed)
        {
            return new RevocationVerifyResult { IsValid = false, ErrorCode = code, Message = message, ComputedEventId = computed };
        }
    }

    /// <summary>
    /// Applies verified revocation events in strict sequence order. Gaps are held as pending;
    /// duplicates are ACKed as duplicate; a conflicting sequence is rejected.
    /// Residual validity of an un-revoked cached lease is bounded by the lease exp (max 72h).
    /// </summary>
    public sealed class RevocationCache
    {
        private const string StateName = "revocation-state";
        private readonly DpapiStateStore _store;
        private RevocationState _state;

        public RevocationCache(DpapiStateStore store)
        {
            _store = store;
            _state = store.Load<RevocationState>(StateName) ?? new RevocationState
            {
                Applied = new List<RevocationEntry>(),
                Pending = new List<RevocationEntry>()
            };
            if (_state.Applied == null) _state.Applied = new List<RevocationEntry>();
            if (_state.Pending == null) _state.Pending = new List<RevocationEntry>();
        }

        public long LastSequence { get { return _state.LastSequence; } }
        public int PendingCount { get { return _state.Pending.Count; } }

        public RevocationApplyStatus Apply(RevocationEvent verifiedEvent)
        {
            if (verifiedEvent == null) return RevocationApplyStatus.Invalid;
            RevocationEntry entry = ToEntry(verifiedEvent);
            if (_state.Applied.Any(x => x.EventId == entry.EventId)) return RevocationApplyStatus.Duplicate;
            if (_state.Pending.Any(x => x.EventId == entry.EventId)) return RevocationApplyStatus.Duplicate;
            if (entry.Sequence <= _state.LastSequence)
            {
                RevocationEntry same = _state.Applied.FirstOrDefault(x => x.Sequence == entry.Sequence);
                return same != null && same.EventId != entry.EventId
                    ? RevocationApplyStatus.Conflict
                    : RevocationApplyStatus.Duplicate;
            }
            if (entry.Sequence > _state.LastSequence + 1)
            {
                _state.Pending.Add(entry);
                _state.Pending.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
                Save();
                return RevocationApplyStatus.Gap;
            }
            _state.Applied.Add(entry);
            _state.LastSequence = entry.Sequence;
            bool drained = true;
            while (drained)
            {
                drained = false;
                RevocationEntry next = _state.Pending.FirstOrDefault(x => x.Sequence == _state.LastSequence + 1);
                if (next != null)
                {
                    _state.Pending.Remove(next);
                    _state.Applied.Add(next);
                    _state.LastSequence = next.Sequence;
                    drained = true;
                }
            }
            Save();
            return RevocationApplyStatus.Applied;
        }

        public bool IsRevoked(string grantId, string leaseId, string licenseId, string deviceHash)
        {
            return _state.Applied.Any(x =>
                (!String.IsNullOrEmpty(grantId) && x.GrantId == grantId) ||
                (!String.IsNullOrEmpty(leaseId) && x.LeaseId == leaseId) ||
                (!String.IsNullOrEmpty(licenseId) && !String.IsNullOrEmpty(deviceHash) &&
                 x.LicenseId == licenseId && x.DeviceHash == deviceHash));
        }

        public bool HasPendingGap { get { return _state.Pending.Count > 0; } }

        private void Save() { _store.Save(StateName, _state); }

        private static RevocationEntry ToEntry(RevocationEvent ev)
        {
            return new RevocationEntry
            {
                EventId = ev.EventId, Sequence = ev.Sequence, GrantId = ev.GrantId, LeaseId = ev.LeaseId,
                LicenseId = ev.LicenseId, DeviceHash = ev.DeviceHash, RevokedAt = ev.RevokedAt, Reason = ev.Reason
            };
        }
    }
}
