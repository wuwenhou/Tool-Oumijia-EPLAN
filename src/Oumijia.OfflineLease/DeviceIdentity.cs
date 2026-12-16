using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Oumijia.OfflineLease
{
    public sealed class DeviceKeyInfo
    {
        public string KeyId { get; set; }
        public string PublicKeyBase64Url { get; set; }
    }

    public sealed class DeviceKeyEntry
    {
        public string KeyId { get; set; }
        public string PublicKeyBase64Url { get; set; }
        public string PrivateSeedBase64 { get; set; }   // inside the DPAPI-protected state only
        public string CreatedAtUtc { get; set; }
        public string RetiredAfterUtc { get; set; }
    }

    public sealed class DeviceKeyState
    {
        public DeviceKeyEntry Current { get; set; }
        public List<DeviceKeyEntry> Previous { get; set; }
    }

    public sealed class PlatformKeyProbeResult
    {
        public bool CngEcdsaP256Created { get; set; }
        public bool TpmKeyCreated { get; set; }
        public bool CngEd25519Supported { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Device Ed25519 keypair. Private seed is stored only inside a DPAPI CurrentUser state file.
    /// CNG/TPM is probed; Windows CNG does not expose Ed25519, so the DPAPI fallback is used.
    /// </summary>
    public sealed class DeviceKeyStore
    {
        private const string StateName = "device-key";
        private readonly DpapiStateStore _store;
        private readonly Func<DateTime> _clock;
        private DeviceKeyState _state;

        public DeviceKeyStore(DpapiStateStore store, Func<DateTime> clock = null)
        {
            _store = store;
            _clock = clock ?? (() => DateTime.UtcNow);
            _state = store.Load<DeviceKeyState>(StateName) ?? new DeviceKeyState { Previous = new List<DeviceKeyEntry>() };
            if (_state.Previous == null) _state.Previous = new List<DeviceKeyEntry>();
        }

        public DeviceKeyInfo CurrentKeyInfo
        {
            get
            {
                DeviceKeyEntry current = EnsureKey();
                return new DeviceKeyInfo { KeyId = current.KeyId, PublicKeyBase64Url = current.PublicKeyBase64Url };
            }
        }

        public DeviceKeyEntry EnsureKey()
        {
            if (_state.Current == null)
            {
                _state.Current = Generate();
                Save();
            }
            return _state.Current;
        }

        public DeviceKeyInfo Rotate(DateTime retireCurrentAfterUtc)
        {
            DeviceKeyEntry current = EnsureKey();
            current.RetiredAfterUtc = retireCurrentAfterUtc.ToUniversalTime().ToString("o");
            _state.Previous.Add(current);
            _state.Current = Generate();
            Save();
            return new DeviceKeyInfo { KeyId = _state.Current.KeyId, PublicKeyBase64Url = _state.Current.PublicKeyBase64Url };
        }

        public IReadOnlyList<DeviceKeyInfo> ActivePublicKeys(DateTime nowUtc)
        {
            var list = new List<DeviceKeyInfo>();
            DateTime now = nowUtc.ToUniversalTime();
            foreach (DeviceKeyEntry entry in _state.Previous)
            {
                DateTime retired;
                if (entry.RetiredAfterUtc != null &&
                    DateTime.TryParse(entry.RetiredAfterUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out retired) &&
                    retired <= now) continue;
                list.Add(new DeviceKeyInfo { KeyId = entry.KeyId, PublicKeyBase64Url = entry.PublicKeyBase64Url });
            }
            DeviceKeyEntry current = EnsureKey();
            list.Add(new DeviceKeyInfo { KeyId = current.KeyId, PublicKeyBase64Url = current.PublicKeyBase64Url });
            return list;
        }

        public byte[] Sign(byte[] message)
        {
            DeviceKeyEntry current = EnsureKey();
            byte[] seed = Convert.FromBase64String(current.PrivateSeedBase64);
            try
            {
                var signer = new Ed25519Signer();
                signer.Init(true, new Ed25519PrivateKeyParameters(seed, 0));
                signer.BlockUpdate(message, 0, message.Length);
                return signer.GenerateSignature();
            }
            finally { Array.Clear(seed, 0, seed.Length); }
        }

        private DeviceKeyEntry Generate()
        {
            byte[] seed = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(seed);
            var privateKey = new Ed25519PrivateKeyParameters(seed, 0);
            byte[] publicKey = privateKey.GeneratePublicKey().GetEncoded();
            string keyId = "dev-" + Hex.Encode(RevocationEventVerifier.Sha256(publicKey)).Substring(0, 16);
            var entry = new DeviceKeyEntry
            {
                KeyId = keyId,
                PublicKeyBase64Url = Base64Url.Encode(publicKey),
                PrivateSeedBase64 = Convert.ToBase64String(seed),
                CreatedAtUtc = _clock().ToUniversalTime().ToString("o")
            };
            Array.Clear(seed, 0, seed.Length);
            return entry;
        }

        private void Save() { _store.Save(StateName, _state); }

        public static PlatformKeyProbeResult ProbePlatformKeyStore()
        {
            var result = new PlatformKeyProbeResult { CngEd25519Supported = false };
            string softwareName = "OumijiaM3Probe-" + Guid.NewGuid().ToString("N");
            CngKey software = null;
            try
            {
                software = CngKey.Create(CngAlgorithm.ECDsaP256, softwareName,
                    new CngKeyCreationParameters
                    {
                        ExportPolicy = CngExportPolicies.None,
                        Provider = new CngProvider("Microsoft Software Key Storage Provider")
                    });
                result.CngEcdsaP256Created = true;
            }
            catch { result.CngEcdsaP256Created = false; }
            finally { if (software != null) software.Delete(); }

            string tpmName = "OumijiaM3Probe-" + Guid.NewGuid().ToString("N");
            CngKey tpm = null;
            try
            {
                tpm = CngKey.Create(CngAlgorithm.ECDsaP256, tpmName,
                    new CngKeyCreationParameters { Provider = new CngProvider("Microsoft Platform Crypto Provider") });
                result.TpmKeyCreated = true;
            }
            catch { result.TpmKeyCreated = false; }
            finally { if (tpm != null) tpm.Delete(); }

            result.Detail = "Windows CNG exposes ECDSA P-256 (software" +
                (result.TpmKeyCreated ? " and TPM" : "") +
                "), not Ed25519. The lease device proof requires Ed25519, so the DPAPI-protected Ed25519 fallback is used.";
            return result;
        }
    }

    public sealed class DeviceProofHeaders
    {
        public string Proof { get; set; }
        public string Nonce { get; set; }
        public long Timestamp { get; set; }
        public string KeyId { get; set; }

        /// <summary>Canonical device-proof headers only (the lease header is added separately).</summary>
        public Dictionary<string, string> ToHeaders()
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [DeviceProof.ProofHeader] = Proof ?? "",
                [DeviceProof.NonceHeader] = Nonce ?? "",
                [DeviceProof.TimestampHeader] = Timestamp.ToString(CultureInfo.InvariantCulture)
            };
        }

        /// <summary>All four canonical Offline Lease headers (§14.2).</summary>
        public Dictionary<string, string> ToOfflineHeaders(string leaseToken)
        {
            Dictionary<string, string> headers = ToHeaders();
            headers[DeviceProof.LeaseHeader] = leaseToken ?? "";
            return headers;
        }
    }

    public enum DeviceProofError
    {
        None = 0, MissingHeader, InvalidTimestamp, StaleTimestamp, InvalidNonce, BadSignature
    }

    /// <summary>
    /// Device proof-of-possession:
    /// <c>oumj-device-proof1\ngrant_id\ndownload_id\nnonce\ntimestamp</c> (UTF-8, LF, no trailing LF,
    /// decimal Unix seconds), signed by the device Ed25519 key.
    /// </summary>
    public static class DeviceProof
    {
        public const string Domain = "oumj-device-proof1";
        public const string LeaseHeader = "X-OUMIJIA-Offline-Lease";
        public const string ProofHeader = "X-OUMIJIA-Device-Proof";
        public const string NonceHeader = "X-OUMIJIA-Device-Nonce";
        public const string TimestampHeader = "X-OUMIJIA-Device-Timestamp";
        public const string KeyIdHeader = "X-OUMIJIA-Device-Key-Id";
        public const long FreshnessSeconds = 120;

        public static byte[] BuildMessage(string grantId, string downloadId, string nonce, long timestampSeconds)
        {
            if (grantId == null) throw new ArgumentNullException("grantId");
            if (downloadId == null) throw new ArgumentNullException("downloadId");
            if (nonce == null) throw new ArgumentNullException("nonce");
            string message = Domain + "\n" + grantId + "\n" + downloadId + "\n" + nonce + "\n" +
                             timestampSeconds.ToString(CultureInfo.InvariantCulture);
            return Encoding.UTF8.GetBytes(message);
        }

        public static DeviceProofHeaders Create(DeviceKeyStore keys, string grantId, string downloadId,
            string nonce, DateTime nowUtc)
        {
            long timestamp = UnixTime.FromUtc(nowUtc);
            byte[] signature = keys.Sign(BuildMessage(grantId, downloadId, nonce, timestamp));
            DeviceKeyInfo key = keys.CurrentKeyInfo;
            return new DeviceProofHeaders
            {
                Proof = Base64Url.Encode(signature),
                Nonce = nonce,
                Timestamp = timestamp,
                KeyId = key.KeyId
            };
        }

        public static DeviceProofError Verify(DeviceProofHeaders headers, string grantId, string downloadId,
            string publicKeyBase64Url, DateTime nowUtc)
        {
            if (headers == null || String.IsNullOrEmpty(headers.Proof) || String.IsNullOrEmpty(headers.Nonce) ||
                String.IsNullOrEmpty(headers.KeyId)) return DeviceProofError.MissingHeader;
            if (headers.Timestamp <= 0) return DeviceProofError.InvalidTimestamp;
            long now = UnixTime.FromUtc(nowUtc);
            if (Math.Abs(now - headers.Timestamp) > FreshnessSeconds) return DeviceProofError.StaleTimestamp;
            if (!IsValidNonce(headers.Nonce)) return DeviceProofError.InvalidNonce;
            byte[] publicKey;
            byte[] signature;
            try
            {
                publicKey = Base64Url.Decode(publicKeyBase64Url);
                signature = Base64Url.Decode(headers.Proof);
            }
            catch (OfflineLeaseException) { return DeviceProofError.BadSignature; }
            return LeaseTokenVerifier.VerifyEd25519(publicKey,
                BuildMessage(grantId, downloadId, headers.Nonce, headers.Timestamp), signature)
                ? DeviceProofError.None
                : DeviceProofError.BadSignature;
        }

        public static bool IsValidNonce(string nonce)
        {
            if (String.IsNullOrEmpty(nonce) || nonce.Length < 8 || nonce.Length > 128) return false;
            foreach (char ch in nonce)
                if (!((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_'))
                    return false;
            return true;
        }
    }

    public sealed class UsedNonce
    {
        public string Nonce { get; set; }
        public long Timestamp { get; set; }
        public string RecordedAtUtc { get; set; }
    }

    public sealed class NonceState
    {
        public Dictionary<string, string> NonceByDownload { get; set; }
        public List<UsedNonce> Used { get; set; }
    }

    /// <summary>Stable nonce per logical download; a fresh timestamp per attempt is allowed.</summary>
    public sealed class DeviceProofNonceStore
    {
        private const string StateName = "device-nonces";
        private readonly DpapiStateStore _store;
        private NonceState _state;

        public DeviceProofNonceStore(DpapiStateStore store)
        {
            _store = store;
            _state = store.Load<NonceState>(StateName) ?? new NonceState();
            if (_state.NonceByDownload == null) _state.NonceByDownload = new Dictionary<string, string>();
            if (_state.Used == null) _state.Used = new List<UsedNonce>();
        }

        public string GetOrCreate(string downloadId)
        {
            string nonce;
            if (_state.NonceByDownload.TryGetValue(downloadId, out nonce)) return nonce;
            byte[] bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            nonce = Base64Url.Encode(bytes);
            _state.NonceByDownload[downloadId] = nonce;
            Save();
            return nonce;
        }

        public bool IsExactReplay(string nonce, long timestamp)
        {
            return _state.Used.Any(x => x.Nonce == nonce && x.Timestamp == timestamp);
        }

        public void Record(string nonce, long timestamp, DateTime nowUtc)
        {
            if (IsExactReplay(nonce, timestamp)) return;
            _state.Used.Add(new UsedNonce { Nonce = nonce, Timestamp = timestamp, RecordedAtUtc = nowUtc.ToUniversalTime().ToString("o") });
            Prune(nowUtc);
            Save();
        }

        public void Prune(DateTime nowUtc)
        {
            DateTime cutoff = nowUtc.ToUniversalTime().AddHours(-24);
            _state.Used.RemoveAll(x =>
            {
                DateTime recorded;
                return DateTime.TryParse(x.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out recorded) && recorded < cutoff;
            });
        }

        private void Save() { _store.Save(StateName, _state); }
    }

    public sealed class DownloadIdState
    {
        public Dictionary<string, string> Ids { get; set; }
    }

    /// <summary>
    /// download_id is generated once per logical download and reused across retry/resume/URL refresh.
    /// The logical key must not contain the signed URL or attempt number.
    /// </summary>
    public sealed class StableDownloadIdStore
    {
        private const string StateName = "download-ids";
        private readonly DpapiStateStore _store;
        private readonly DownloadIdState _state;

        public StableDownloadIdStore(DpapiStateStore store)
        {
            _store = store;
            _state = store.Load<DownloadIdState>(StateName) ?? new DownloadIdState { Ids = new Dictionary<string, string>() };
            if (_state.Ids == null) _state.Ids = new Dictionary<string, string>();
        }

        public string GetOrCreate(string logicalKey)
        {
            if (String.IsNullOrEmpty(logicalKey)) throw new ArgumentException("Logical key is required.", "logicalKey");
            string id;
            if (_state.Ids.TryGetValue(logicalKey, out id)) return id;
            id = Guid.NewGuid().ToString("N");
            _state.Ids[logicalKey] = id;
            _store.Save(StateName, _state);
            return id;
        }
    }
}
