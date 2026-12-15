using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Oumijia.OfflineLease;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Oumijia.OfflineLease.Tests
{
    internal static class Program
    {
        private static int _pass, _fail;
        private static readonly StringBuilder Failures = new StringBuilder();
        private static string _work;
        private static Dictionary<string, object> _lease;
        private static Dictionary<string, object> _rev;
        private static Dictionary<string, object> _leasePayload;
        private static byte[] _seed;
        private static string _kid, _publicHex, _token;
        private static long _iat, _exp;
        private static DateTime _validNow;

        private sealed class TestClock
        {
            public DateTime NowUtc;
            public TestClock(DateTime now) { NowUtc = now; }
            public DateTime Now() { return NowUtc; }
        }

        private static int Main()
        {
            _work = Path.Combine(Path.GetTempPath(), "oumijia-offline-lease-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_work);
            try
            {
                LoadGolden();
                Section("A. Lease v2 verification");
                RunLeaseTests();
                Section("B. Revocation v1");
                RunRevocationTests();
                Section("C. Device identity and proof");
                RunDeviceTests();
                Section("D. Download id, quota and status");
                RunDownloadQuotaStatusTests();
                Section("E. Reconciliation");
                RunReconciliationTests();
            }
            finally { try { Directory.Delete(_work, true); } catch { } }

            Console.WriteLine();
            Console.WriteLine("TOTAL=" + (_pass + _fail) + " PASS=" + _pass + " FAIL=" + _fail);
            if (_fail > 0) { Console.WriteLine(Failures.ToString()); return 1; }
            return 0;
        }

        private static void LoadGolden()
        {
            var json = new JavaScriptSerializer();
            _lease = (Dictionary<string, object>)json.DeserializeObject(File.ReadAllText(FindFixture("offline_lease_v2_golden.json"), Encoding.UTF8));
            _rev = (Dictionary<string, object>)json.DeserializeObject(File.ReadAllText(FindFixture("revocation_event_v1_golden.json"), Encoding.UTF8));
            _leasePayload = (Dictionary<string, object>)_lease["payload"];
            _seed = Hex.Decode((string)_lease["test_only_private_seed_hex"]);
            _kid = (string)_lease["kid"];
            _publicHex = (string)_lease["public_key_hex"];
            _token = (string)_lease["token"];
            _iat = Convert.ToInt64(_leasePayload["iat"], CultureInfo.InvariantCulture);
            _exp = Convert.ToInt64(_leasePayload["exp"], CultureInfo.InvariantCulture);
            _validNow = UnixTime.ToUtc(_iat).AddHours(1);
        }

        private static string FindFixture(string name)
        {
            string direct = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (File.Exists(direct)) return direct;
            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "tests", "Oumijia.OfflineLease.Tests", "Fixtures", name);
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new FileNotFoundException("Fixture not found: " + name);
        }

        // =================================================================== lease
        private static void RunLeaseTests()
        {
            LeaseValidationResult golden = LeaseTokenVerifier.Verify(_token, Ring(), _validNow);
            Check("L-01", "golden lease verifies", "valid", golden.IsValid + "/" + golden.Error,
                golden.IsValid && golden.Error == LeaseError.None);
            Check("L-02", "golden claims match payload", "sub/dev/plan/exp",
                golden.Claims == null ? "null" : golden.Claims.Sub + "/" + golden.Claims.Dev + "/" + golden.Claims.Plan + "/" + golden.Claims.Exp,
                golden.Claims != null && golden.Claims.Sub == (string)_leasePayload["sub"] &&
                golden.Claims.Dev == (string)_leasePayload["dev"] && golden.Claims.Plan == (string)_leasePayload["plan"] &&
                golden.Claims.Exp == _exp);

            string payloadJson = Encoding.UTF8.GetString(Base64Url.Decode((string)_lease["payload_base64url_no_padding"]));
            string tamperedPayload = payloadJson.Replace("\"plan\":\"FREE\"", "\"plan\":\"VIP\"");
            string tamperedToken = "oumj-lease1." + Base64Url.Encode(Encoding.UTF8.GetBytes(tamperedPayload)) + "." + (string)_lease["signature_base64url_no_padding"];
            Check("L-03", "tampered payload rejected", LeaseError.BadSignature,
                LeaseTokenVerifier.Verify(tamperedToken, Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(tamperedToken, Ring(), _validNow).Error == LeaseError.BadSignature);

            byte[] sig = Base64Url.Decode((string)_lease["signature_base64url_no_padding"]);
            sig[0] ^= 0xFF;
            string badSigToken = "oumj-lease1." + (string)_lease["payload_base64url_no_padding"] + "." + Base64Url.Encode(sig);
            Check("L-04", "wrong signature rejected", LeaseError.BadSignature,
                LeaseTokenVerifier.Verify(badSigToken, Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(badSigToken, Ring(), _validNow).Error == LeaseError.BadSignature);

            DateTime afterExpiry = UnixTime.ToUtc(_exp).AddSeconds(1);
            Check("L-05", "expired lease rejected", LeaseError.Expired,
                LeaseTokenVerifier.Verify(_token, Ring(), afterExpiry).Error,
                LeaseTokenVerifier.Verify(_token, Ring(), afterExpiry).Error == LeaseError.Expired);

            DateTime beforeIat = UnixTime.ToUtc(_iat).AddSeconds(-121);
            Check("L-06", "not-yet-valid lease rejected", LeaseError.NotYetValid,
                LeaseTokenVerifier.Verify(_token, Ring(), beforeIat).Error,
                LeaseTokenVerifier.Verify(_token, Ring(), beforeIat).Error == LeaseError.NotYetValid);

            Check("L-07", "license mismatch rejected", LeaseError.LicenseMismatch,
                LeaseTokenVerifier.Verify(_token, Ring(), _validNow, "lic_other").Error,
                LeaseTokenVerifier.Verify(_token, Ring(), _validNow, "lic_other").Error == LeaseError.LicenseMismatch);
            Check("L-08", "device mismatch rejected", LeaseError.DeviceMismatch,
                LeaseTokenVerifier.Verify(_token, Ring(), _validNow, null, "device-other").Error,
                LeaseTokenVerifier.Verify(_token, Ring(), _validNow, null, "device-other").Error == LeaseError.DeviceMismatch);

            var tooLong = new Dictionary<string, object>(_leasePayload);
            tooLong["exp"] = _iat + 72 * 3600 + 1;
            tooLong["period_end"] = _iat + 80 * 3600;
            Check("L-09", "lease longer than 72h rejected", LeaseError.LeaseTooLong,
                LeaseTokenVerifier.Verify(SignLease(Json(tooLong)), Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(SignLease(Json(tooLong)), Ring(), _validNow).Error == LeaseError.LeaseTooLong);

            var badPeriod = new Dictionary<string, object>(_leasePayload);
            badPeriod["period_end"] = _iat + 100;
            badPeriod["exp"] = _iat + 200;
            Check("L-10", "exp beyond period_end rejected", LeaseError.PeriodMismatch,
                LeaseTokenVerifier.Verify(SignLease(Json(badPeriod)), Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(SignLease(Json(badPeriod)), Ring(), _validNow).Error == LeaseError.PeriodMismatch);

            Check("L-11", "malformed token rejected", LeaseError.MalformedToken,
                LeaseTokenVerifier.Verify("x.y.z", Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify("x.y.z", Ring(), _validNow).Error == LeaseError.MalformedToken);
            Check("L-12", "padded base64 rejected", LeaseError.InvalidPayload,
                LeaseTokenVerifier.Verify("oumj-lease1." + (string)_lease["payload_base64url_no_padding"] + "=." + (string)_lease["signature_base64url_no_padding"], Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify("oumj-lease1." + (string)_lease["payload_base64url_no_padding"] + "=." + (string)_lease["signature_base64url_no_padding"], Ring(), _validNow).Error == LeaseError.InvalidPayload);

            var unknownKid = new Dictionary<string, object>(_leasePayload);
            unknownKid["kid"] = "unknown-kid";
            Check("L-13", "unknown kid rejected", LeaseError.UnknownKeyId,
                LeaseTokenVerifier.Verify(SignLease(Json(unknownKid)), Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(SignLease(Json(unknownKid)), Ring(), _validNow).Error == LeaseError.UnknownKeyId);

            string duplicate = payloadJson.Substring(0, payloadJson.Length - 1) + ",\"plan\":\"VIP\"}";
            Check("L-14", "duplicate JSON key rejected", LeaseError.InvalidPayload,
                LeaseTokenVerifier.Verify(SignLease(duplicate), Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(SignLease(duplicate), Ring(), _validNow).Error == LeaseError.InvalidPayload);

            string floatClaim = payloadJson.Replace("\"iat\":1800000000", "\"iat\":1800000000.5");
            Check("L-15", "non-integer claim rejected", LeaseError.InvalidPayload,
                LeaseTokenVerifier.Verify(SignLease(floatClaim), Ring(), _validNow).Error,
                LeaseTokenVerifier.Verify(SignLease(floatClaim), Ring(), _validNow).Error == LeaseError.InvalidPayload);
        }

        // ============================================================== revocation
        private static void RunRevocationTests()
        {
            RevocationEvent golden = GoldenRevocation();
            RevocationVerifyResult verified = RevocationEventVerifier.Verify(golden, Ring());
            Check("V-01", "golden revocation verifies", "valid", verified.IsValid + "/" + verified.ErrorCode, verified.IsValid);
            Check("V-02", "event_id recomputed equals golden", golden.EventId, verified.ComputedEventId,
                verified.ComputedEventId == golden.EventId);

            RevocationEvent badId = Clone(golden);
            badId.EventId = "rev_" + new string('0', 64);
            Check("V-03", "tampered event_id rejected", "REVOCATION_EVENT_ID_MISMATCH",
                RevocationEventVerifier.Verify(badId, Ring()).ErrorCode,
                RevocationEventVerifier.Verify(badId, Ring()).ErrorCode == "REVOCATION_EVENT_ID_MISMATCH");

            RevocationEvent badField = Clone(golden);
            badField.Reason = "other_reason";
            Check("V-04", "tampered signed field rejected", "REVOCATION_EVENT_ID_MISMATCH",
                RevocationEventVerifier.Verify(badField, Ring()).ErrorCode,
                RevocationEventVerifier.Verify(badField, Ring()).ErrorCode == "REVOCATION_EVENT_ID_MISMATCH");

            var cache = new RevocationCache(new DpapiStateStore(Path.Combine(_work, "revocation")));
            RevocationApplyStatus v05 = cache.Apply(golden);
            Check("V-05", "apply sequence 1", RevocationApplyStatus.Applied, v05, v05 == RevocationApplyStatus.Applied);
            RevocationApplyStatus v06 = cache.Apply(golden);
            Check("V-06", "duplicate is ACKed as duplicate", RevocationApplyStatus.Duplicate, v06, v06 == RevocationApplyStatus.Duplicate);
            Check("V-07", "isRevoked matches grant/lease/license+device", true, cache.IsRevoked(golden.GrantId, golden.LeaseId, golden.LicenseId, golden.DeviceHash), cache.IsRevoked(golden.GrantId, golden.LeaseId, golden.LicenseId, golden.DeviceHash));

            var cache2 = new RevocationCache(new DpapiStateStore(Path.Combine(_work, "revocation2")));
            RevocationEvent seq1b = MakeRevocation(1, "gr_b1", "le_b1", "lic_b1", "device-b1", "2026-12-15T00:00:00Z", "device_rebind");
            cache2.Apply(seq1b);
            RevocationEvent seq3 = MakeRevocation(3, "gr_other", "le_other", "lic_other", "device-other", "2026-12-15T00:00:00Z", "device_rebind");
            RevocationEvent seq2 = MakeRevocation(2, "gr_other_b", "le_other_b", "lic_other_b", "device-other-b", "2026-12-15T00:00:00Z", "device_rebind");
            RevocationApplyStatus v08 = cache2.Apply(seq3);
            Check("V-08", "out-of-order sequence is held as gap", RevocationApplyStatus.Gap, v08, v08 == RevocationApplyStatus.Gap);
            RevocationApplyStatus v09 = cache2.Apply(seq2);
            Check("V-09", "gap is drained when the missing sequence arrives", RevocationApplyStatus.Applied, v09, v09 == RevocationApplyStatus.Applied && cache2.LastSequence == 3 && cache2.PendingCount == 0);
            RevocationEvent sameIdentityA = MakeRevocation(10, "gr_same", "le_same", "lic_same", "dev_same", "2026-12-15T00:00:00Z", "device_rebind");
            RevocationEvent sameIdentityB = MakeRevocation(11, "gr_same", "le_same", "lic_same", "dev_same", "2026-12-15T00:00:00Z", "device_rebind");
            Check("V-10", "event_id excludes sequence (documented nuance)", sameIdentityA.EventId, sameIdentityB.EventId,
                sameIdentityA.EventId == sameIdentityB.EventId);
        }

        // ================================================================== device
        private static void RunDeviceTests()
        {
            var clock = new TestClock(_validNow);
            var store = new DpapiStateStore(Path.Combine(_work, "device"));
            var keys = new DeviceKeyStore(store, clock.Now);
            DeviceKeyInfo info = keys.CurrentKeyInfo;

            string expectedMessage = "oumj-device-proof1\ngr_golden_0001\ndl_0001\nnonce-12345678\n1800000000";
            string actualMessage = Encoding.UTF8.GetString(DeviceProof.BuildMessage("gr_golden_0001", "dl_0001", "nonce-12345678", 1800000000));
            Check("K-01", "device proof message bytes exact", expectedMessage, actualMessage, actualMessage == expectedMessage);
            Check("K-02", "message has four LF separators and no trailing LF", "4/true",
                actualMessage.Count(ch => ch == '\n') + "/" + !actualMessage.EndsWith("\n"),
                actualMessage.Count(ch => ch == '\n') == 4 && !actualMessage.EndsWith("\n"));

            DeviceProofHeaders headers = DeviceProof.Create(keys, "gr_golden_0001", "dl_0001", "nonce-12345678", _validNow);
            Check("K-03", "device proof verifies", DeviceProofError.None,
                DeviceProof.Verify(headers, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(headers, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow) == DeviceProofError.None);
            Check("K-04", "tampered grant rejected", DeviceProofError.BadSignature,
                DeviceProof.Verify(headers, "gr_other", "dl_0001", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(headers, "gr_other", "dl_0001", info.PublicKeyBase64Url, _validNow) == DeviceProofError.BadSignature);
            Check("K-05", "tampered download id rejected", DeviceProofError.BadSignature,
                DeviceProof.Verify(headers, "gr_golden_0001", "dl_other", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(headers, "gr_golden_0001", "dl_other", info.PublicKeyBase64Url, _validNow) == DeviceProofError.BadSignature);

            var stale = new DeviceProofHeaders { Proof = headers.Proof, Nonce = headers.Nonce, KeyId = headers.KeyId, Timestamp = headers.Timestamp - 121 };
            Check("K-06", "timestamp older than 120s rejected", DeviceProofError.StaleTimestamp,
                DeviceProof.Verify(stale, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(stale, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow) == DeviceProofError.StaleTimestamp);
            var future = new DeviceProofHeaders { Proof = headers.Proof, Nonce = headers.Nonce, KeyId = headers.KeyId, Timestamp = headers.Timestamp + 121 };
            Check("K-07", "timestamp in future beyond 120s rejected", DeviceProofError.StaleTimestamp,
                DeviceProof.Verify(future, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(future, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow) == DeviceProofError.StaleTimestamp);
            var invalidNonce = new DeviceProofHeaders { Proof = headers.Proof, Nonce = "bad nonce!", KeyId = headers.KeyId, Timestamp = headers.Timestamp };
            Check("K-08", "invalid nonce rejected", DeviceProofError.InvalidNonce,
                DeviceProof.Verify(invalidNonce, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow),
                DeviceProof.Verify(invalidNonce, "gr_golden_0001", "dl_0001", info.PublicKeyBase64Url, _validNow) == DeviceProofError.InvalidNonce);

            var nonces = new DeviceProofNonceStore(store);
            string n1 = nonces.GetOrCreate("dl_0001");
            Check("K-09", "nonce stable per download", n1, nonces.GetOrCreate("dl_0001"), n1 == nonces.GetOrCreate("dl_0001"));
            Check("K-10", "different download gets a different nonce", true, n1 != nonces.GetOrCreate("dl_0002"), n1 != nonces.GetOrCreate("dl_0002"));
            nonces.Record(n1, headers.Timestamp, _validNow);
            Check("K-11", "exact nonce+timestamp replay detected", true, nonces.IsExactReplay(n1, headers.Timestamp), nonces.IsExactReplay(n1, headers.Timestamp));
            Check("K-12", "new timestamp with the same nonce is not an exact replay", false, nonces.IsExactReplay(n1, headers.Timestamp + 1), !nonces.IsExactReplay(n1, headers.Timestamp + 1));

            var keys2 = new DeviceKeyStore(new DpapiStateStore(Path.Combine(_work, "device")), clock.Now);
            Check("K-13", "device key persists across store instances", info.KeyId, keys2.CurrentKeyInfo.KeyId,
                keys2.CurrentKeyInfo.KeyId == info.KeyId && keys2.CurrentKeyInfo.PublicKeyBase64Url == info.PublicKeyBase64Url);

            string keyFile = Path.Combine(_work, "device", "device-key.dpapi");
            byte[] keyBytes = File.ReadAllBytes(keyFile);
            bool dpapiMagic = keyBytes.Length > 20 && keyBytes[0] == 0x01 && keyBytes[1] == 0x00 && keyBytes[2] == 0x00 && keyBytes[3] == 0x00;
            bool noPrivateApi = typeof(DeviceKeyStore).GetProperties().All(p => !p.Name.ToLowerInvariant().Contains("private")) &&
                               typeof(DeviceKeyStore).GetMethods().All(m => !m.Name.ToLowerInvariant().Contains("private"));
            Check("K-14", "private key is DPAPI-protected and not exposed", "dpapi=true/privateApi=false",
                "dpapi=" + dpapiMagic + "/privateApiExposed=" + !noPrivateApi, dpapiMagic && noPrivateApi);

            DeviceKeyInfo rotated = keys.Rotate(clock.NowUtc.AddHours(1));
            bool bothActive = keys.ActivePublicKeys(clock.NowUtc).Any(k => k.KeyId == info.KeyId) &&
                              keys.ActivePublicKeys(clock.NowUtc).Any(k => k.KeyId == rotated.KeyId);
            bool oldRetired = !keys.ActivePublicKeys(clock.NowUtc.AddHours(2)).Any(k => k.KeyId == info.KeyId);
            Check("K-15", "rotation keeps the old public key until retirement", true, bothActive, bothActive);
            Check("K-16", "old public key retires after the configured time", true, oldRetired, oldRetired);
            Check("K-17", "new private key signs verifiable proofs", DeviceProofError.None,
                DeviceProof.Verify(DeviceProof.Create(keys, "gr", "dl", "nonce-abcdefgh", clock.NowUtc), "gr", "dl", rotated.PublicKeyBase64Url, clock.NowUtc),
                DeviceProof.Verify(DeviceProof.Create(keys, "gr", "dl", "nonce-abcdefgh", clock.NowUtc), "gr", "dl", rotated.PublicKeyBase64Url, clock.NowUtc) == DeviceProofError.None);

            PlatformKeyProbeResult probe = DeviceKeyStore.ProbePlatformKeyStore();
            Console.WriteLine("PROBE cng=" + probe.CngEcdsaP256Created + " tpm=" + probe.TpmKeyCreated + " detail=" + probe.Detail);
            Check("K-18", "platform probe reports no CNG Ed25519", false, probe.CngEd25519Supported, !probe.CngEd25519Supported);
            Dictionary<string, string> wire = DeviceProof.Create(keys, "gr", "dl", "nonce-abcdefgh", clock.NowUtc).ToOfflineHeaders("oumj-lease1.x.y");
            Check("K-19", "canonical Offline Lease header set", "4 headers, no key-id header",
                String.Join(",", wire.Keys.OrderBy(k => k)),
                wire.Count == 4 && wire.ContainsKey("X-OUMIJIA-Offline-Lease") && wire.ContainsKey("X-OUMIJIA-Device-Proof") &&
                wire.ContainsKey("X-OUMIJIA-Device-Nonce") && wire.ContainsKey("X-OUMIJIA-Device-Timestamp") &&
                !wire.ContainsKey("X-OUMIJIA-Device-Key-Id"));
        }

        // ==================================================== download id / quota
        private static void RunDownloadQuotaStatusTests()
        {
            var store = new DpapiStateStore(Path.Combine(_work, "download-ids"));
            var ids = new StableDownloadIdStore(store);
            string key = @"ver-1|C:\out\part.edz";
            string first = ids.GetOrCreate(key);
            Check("Q-01", "same logical download reuses download_id", first, ids.GetOrCreate(key), first == ids.GetOrCreate(key));
            Check("Q-02", "retry in a new store instance reuses download_id", first, new StableDownloadIdStore(store).GetOrCreate(key), first == new StableDownloadIdStore(store).GetOrCreate(key));
            Check("Q-03", "different logical download gets a different id", true, first != ids.GetOrCreate(@"ver-2|C:\out\part.edz"), first != ids.GetOrCreate(@"ver-2|C:\out\part.edz"));

            var clock = new TestClock(_validNow);
            OfflineLeaseClient client = NewClient("quota-client", clock);
            client.AcceptLease(_token);
            Check("Q-04", "local quota cannot authorize without server authorization", false,
                client.CanStartDownload(false, "dl-q1"), !client.CanStartDownload(false, "dl-q1"));
            Check("Q-05", "server authorization + valid lease allows", true,
                client.CanStartDownload(true, "dl-q1"), client.CanStartDownload(true, "dl-q1"));
            for (int i = 0; i < 30; i++) client.RecordDownloadCompleted("dl-q" + i);
            Check("Q-06", "local remaining reaches zero (UI only)", 0, client.LocalRemainingForUi(), client.LocalRemainingForUi() == 0);
            Check("Q-07", "local counter can deny even when server says yes", false,
                client.CanStartDownload(true, "dl-q-new"), !client.CanStartDownload(true, "dl-q-new"));
            client.RecordDownloadCompleted("dl-q0");
            Check("Q-08", "duplicate completion does not double count", 0, client.LocalRemainingForUi(), client.LocalRemainingForUi() == 0);

            LeaseStatusResult active = client.EvaluateStatus(new LeaseStatusContext { LocalRemaining = 5 });
            Check("Q-09", "ACTIVE", "ACTIVE/canDownload=true", active.Status + "/" + active.CanStartNewDownload, active.Status == LeaseStatus.ACTIVE && active.CanStartNewDownload);
            Check("Q-10", "LIMIT_REACHED", LeaseStatus.LIMIT_REACHED,
                client.EvaluateStatus(new LeaseStatusContext { LocalRemaining = 0 }).Status,
                client.EvaluateStatus(new LeaseStatusContext { LocalRemaining = 0 }).Status == LeaseStatus.LIMIT_REACHED);
            Check("Q-11", "WORKER_UNAVAILABLE when Worker is down but Internet is up", LeaseStatus.WORKER_UNAVAILABLE,
                client.EvaluateStatus(new LeaseStatusContext { WorkerAvailable = false, InternetAvailable = true, LocalRemaining = 5 }).Status,
                client.EvaluateStatus(new LeaseStatusContext { WorkerAvailable = false, InternetAvailable = true, LocalRemaining = 5 }).Status == LeaseStatus.WORKER_UNAVAILABLE);
            LeaseStatusResult offline = client.EvaluateStatus(new LeaseStatusContext { InternetAvailable = false, LocalRemaining = 5 });
            Check("Q-12", "OFFLINE_ONLY when Internet is down (no new download)", "OFFLINE_ONLY/canDownload=false",
                offline.Status + "/" + offline.CanStartNewDownload,
                offline.Status == LeaseStatus.OFFLINE_ONLY && !offline.CanStartNewDownload);
            Check("Q-13", "R2_UNAVAILABLE is distinct from Worker down", LeaseStatus.R2_UNAVAILABLE,
                client.EvaluateStatus(new LeaseStatusContext { R2Available = false, LocalRemaining = 5 }).Status,
                client.EvaluateStatus(new LeaseStatusContext { R2Available = false, LocalRemaining = 5 }).Status == LeaseStatus.R2_UNAVAILABLE);
            Check("Q-14", "SUSPENDED", LeaseStatus.SUSPENDED,
                client.EvaluateStatus(new LeaseStatusContext { Suspended = true, LocalRemaining = 5 }).Status,
                client.EvaluateStatus(new LeaseStatusContext { Suspended = true, LocalRemaining = 5 }).Status == LeaseStatus.SUSPENDED);
            Check("Q-15", "Ubuntu down, no online operation -> ACTIVE with detail", "ACTIVE/LicenseServerUnavailable",
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, LocalRemaining = 5 }).Status + "/" +
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, LocalRemaining = 5 }).Detail,
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, LocalRemaining = 5 }).Status == LeaseStatus.ACTIVE &&
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, LocalRemaining = 5 }).Detail == OutageDetail.LicenseServerUnavailable);
            Check("Q-16", "Ubuntu down + online operation -> REAUTH_REQUIRED", "REAUTH_REQUIRED/LicenseServerUnavailable",
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, RequiresOnlineOperation = true, LocalRemaining = 5 }).Status + "/" +
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, RequiresOnlineOperation = true, LocalRemaining = 5 }).Detail,
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, RequiresOnlineOperation = true, LocalRemaining = 5 }).Status == LeaseStatus.REAUTH_REQUIRED &&
                client.EvaluateStatus(new LeaseStatusContext { LicenseServerAvailable = false, RequiresOnlineOperation = true, LocalRemaining = 5 }).Detail == OutageDetail.LicenseServerUnavailable);

            OfflineLeaseClient noLease = NewClient("no-lease", clock);
            Check("Q-17", "REAUTH_REQUIRED without a lease", LeaseStatus.REAUTH_REQUIRED,
                noLease.EvaluateStatus(new LeaseStatusContext()).Status,
                noLease.EvaluateStatus(new LeaseStatusContext()).Status == LeaseStatus.REAUTH_REQUIRED);

            var expiredClock = new TestClock(_validNow);
            OfflineLeaseClient expired = NewClient("expired", expiredClock);
            expired.AcceptLease(_token);
            expiredClock.NowUtc = UnixTime.ToUtc(_exp).AddSeconds(1);
            LeaseStatus expiredStatus = expired.EvaluateStatus(new LeaseStatusContext()).Status;
            Check("Q-18", "LEASE_EXPIRED after exp", LeaseStatus.LEASE_EXPIRED, expiredStatus, expiredStatus == LeaseStatus.LEASE_EXPIRED);

            // Revocation pending (gap) does not revoke; the lease keeps residual validity until exp.
            RevocationEvent pending = MakeRevocation(2, "gr_pending", "le_pending", "lic_pending", "device-pending", "2026-12-15T00:00:00Z", "device_rebind");
            client.ApplyRevocation(pending);
            LeaseStatusResult pendingStatus = client.EvaluateStatus(new LeaseStatusContext { LocalRemaining = 5 });
            Check("Q-19", "pending revocation keeps residual lease validity", "ACTIVE/true",
                pendingStatus.Status + "/" + pendingStatus.RevocationPending,
                pendingStatus.Status == LeaseStatus.ACTIVE && pendingStatus.RevocationPending);

            client.ApplyRevocation(GoldenRevocation());
            LeaseStatus revokedStatus = client.EvaluateStatus(new LeaseStatusContext { LocalRemaining = 5 }).Status;
            bool revokedDirect = client.Revocations.IsRevoked("gr_golden_0001", "le_golden_0001", "lic_golden_0001", "device-hash-golden-01");
            Check("Q-20", "received revocation event -> REVOKED", LeaseStatus.REVOKED,
                "status=" + revokedStatus + " direct=" + revokedDirect + " last=" + client.Revocations.LastSequence,
                revokedStatus == LeaseStatus.REVOKED);

            string enrolledKey = null;
            DeviceKeyEnrollmentResult enrollment = client.EnrollDeviceKey(info =>
            {
                enrolledKey = info.PublicKeyBase64Url;
                return true;
            });
            Check("Q-21", "device public key enrolment uses an authenticated callback", "enrolled/true",
                enrollment.Enrolled + "/" + (enrolledKey == client.DeviceKeys.CurrentKeyInfo.PublicKeyBase64Url),
                enrollment.Enrolled && enrolledKey == client.DeviceKeys.CurrentKeyInfo.PublicKeyBase64Url);
            DeviceKeyEnrollmentResult failedEnrollment = client.EnrollDeviceKey(info => false);
            Check("Q-22", "failed enrolment is not treated as enrolled", "false/ENROLLMENT_FAILED",
                failedEnrollment.Enrolled + "/" + failedEnrollment.ErrorCode,
                !failedEnrollment.Enrolled && failedEnrollment.ErrorCode == "ENROLLMENT_FAILED");
        }

        private static void RunReconciliationTests()
        {
            var clock = new TestClock(_validNow);
            OfflineLeaseClient client = NewClient("reconcile", clock);
            client.AcceptLease(_token);
            Check("R-01", "reconciliation due initially", true, client.ReconciliationDue(clock.NowUtc).Due, client.ReconciliationDue(clock.NowUtc).Due);
            client.RecordReconciliation(clock.NowUtc, true);
            Check("R-02", "not due before 12h", false, client.ReconciliationDue(clock.NowUtc.AddHours(11)).Due, !client.ReconciliationDue(clock.NowUtc.AddHours(11)).Due);
            Check("R-03", "due at 12h", true, client.ReconciliationDue(clock.NowUtc.AddHours(12)).Due, client.ReconciliationDue(clock.NowUtc.AddHours(12)).Due);
            client.RecordReconciliation(clock.NowUtc.AddHours(12), false, "license server unavailable");
            ReconciliationResult failed = client.ReconciliationDue(clock.NowUtc.AddHours(12).AddMinutes(1));
            Check("R-04", "failed reconciliation does not advance the checkpoint", "true/license server unavailable",
                failed.Due + "/" + failed.LastError,
                failed.Due && failed.LastError == "license server unavailable");
        }

        // ================================================================= helpers
        private static OfflineLeaseClient NewClient(string name, TestClock clock)
        {
            string dir = Path.Combine(_work, name);
            Directory.CreateDirectory(dir);
            return new OfflineLeaseClient(new OfflineLeaseOptions
            {
                StateDirectory = dir,
                Clock = clock.Now,
                KeyRing = Ring()
            });
        }

        private static LeaseKeyRing Ring()
        {
            return new LeaseKeyRing(new[] { new KeyValuePair<string, string>(_kid, _publicHex) });
        }

        private static string SignLease(string payloadJson)
        {
            string segment = Base64Url.Encode(Encoding.UTF8.GetBytes(payloadJson));
            byte[] input = LeaseTokenVerifier.BuildSigningInput(segment);
            var signer = new Ed25519Signer();
            signer.Init(true, new Ed25519PrivateKeyParameters(_seed, 0));
            signer.BlockUpdate(input, 0, input.Length);
            return "oumj-lease1." + segment + "." + Base64Url.Encode(signer.GenerateSignature());
        }

        private static string SignBytes(byte[] message)
        {
            var signer = new Ed25519Signer();
            signer.Init(true, new Ed25519PrivateKeyParameters(_seed, 0));
            signer.BlockUpdate(message, 0, message.Length);
            return Base64Url.Encode(signer.GenerateSignature());
        }

        private static string Json(object value)
        {
            return new JavaScriptSerializer().Serialize(value);
        }

        private static RevocationEvent GoldenRevocation()
        {
            var e = (Dictionary<string, object>)_rev["event"];
            return new RevocationEvent
            {
                Sequence = Convert.ToInt64(e["sequence"], CultureInfo.InvariantCulture),
                GrantId = (string)e["grant_id"],
                LeaseId = (string)e["lease_id"],
                LicenseId = (string)e["license_id"],
                DeviceHash = (string)e["device_hash"],
                RevokedAt = (string)e["revoked_at"],
                Reason = (string)e["reason"],
                EventId = (string)e["event_id"],
                Signature = (string)e["signature"]
            };
        }

        private static RevocationEvent MakeRevocation(long sequence, string grantId, string leaseId,
            string licenseId, string deviceHash, string revokedAt, string reason)
        {
            var ev = new RevocationEvent
            {
                Sequence = sequence, GrantId = grantId, LeaseId = leaseId, LicenseId = licenseId,
                DeviceHash = deviceHash, RevokedAt = revokedAt, Reason = reason
            };
            string canonical = RevocationEventVerifier.CanonicalIdentityJson(ev);
            ev.EventId = "rev_" + Hex.Encode(RevocationEventVerifier.Sha256(Encoding.UTF8.GetBytes(canonical)));
            ev.Signature = SignBytes(RevocationEventVerifier.BuildSignatureMessage(ev));
            return ev;
        }

        private static RevocationEvent Clone(RevocationEvent ev)
        {
            return new RevocationEvent
            {
                Sequence = ev.Sequence, GrantId = ev.GrantId, LeaseId = ev.LeaseId, LicenseId = ev.LicenseId,
                DeviceHash = ev.DeviceHash, RevokedAt = ev.RevokedAt, Reason = ev.Reason,
                EventId = ev.EventId, Signature = ev.Signature
            };
        }

        private static void Section(string title)
        {
            Console.WriteLine();
            Console.WriteLine("== " + title + " ==");
        }

        private static void Check(string id, string name, object expected, object actual, bool ok)
        {
            if (ok) { _pass++; Console.WriteLine("PASS | " + id + " | " + name); }
            else
            {
                _fail++;
                Console.WriteLine("FAIL | " + id + " | " + name + " | expected=" + expected + " | actual=" + actual);
                Failures.AppendLine(id + " " + name + ": expected=" + expected + " actual=" + actual);
            }
        }
    }
}
