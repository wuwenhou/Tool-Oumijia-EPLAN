using System;
using System.Collections.Generic;
using System.Linq;

namespace Oumijia.OfflineLease
{
    public enum LeaseStatus
    {
        ACTIVE,
        LIMIT_REACHED,
        LEASE_EXPIRED,
        REAUTH_REQUIRED,
        WORKER_UNAVAILABLE,
        SUSPENDED,
        REVOKED,
        R2_UNAVAILABLE,
        OFFLINE_ONLY
    }

    public enum OutageDetail
    {
        None,
        LicenseServerUnavailable,
        WorkerUnavailable,
        R2Unavailable,
        InternetUnavailable
    }

    public sealed class LeaseStatusContext
    {
        public bool WorkerAvailable { get; set; } = true;
        public bool R2Available { get; set; } = true;
        public bool InternetAvailable { get; set; } = true;
        public bool LicenseServerAvailable { get; set; } = true;
        public bool RequiresOnlineOperation { get; set; }
        public bool Suspended { get; set; }
        public int LocalRemaining { get; set; }
        public string GrantId { get; set; }
        public string LeaseId { get; set; }
        public string LicenseId { get; set; }
        public string DeviceHash { get; set; }
        public DateTime NowUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class LeaseStatusResult
    {
        public LeaseStatus Status { get; set; }
        public OutageDetail Detail { get; set; }
        public string Message { get; set; }
        public bool RevocationPending { get; set; }
        public DateTime? LeaseExpiresAtUtc { get; set; }
        public bool CanStartNewDownload { get; set; }
    }

    public sealed class DeviceKeyEnrollmentResult
    {
        public bool Enrolled { get; set; }
        public string KeyId { get; set; }
        public string PublicKeyBase64Url { get; set; }
        public string ErrorCode { get; set; }
    }

    public sealed class CachedLease
    {
        public string Token { get; set; }
        public string CachedAtUtc { get; set; }
        public string LastReconciledUtc { get; set; }
        public string LastReconciliationError { get; set; }
        public string DeviceKeyId { get; set; }
        public string LicenseId { get; set; }
        public string DeviceHash { get; set; }
    }

    public sealed class LocalQuotaState
    {
        public int PeriodIndex { get; set; }
        public int CreditsGranted { get; set; }
        public List<string> UsedDownloadIds { get; set; }
        public string UpdatedAtUtc { get; set; }
    }

    public sealed class ReconciliationResult
    {
        public bool Due { get; set; }
        public DateTime? LastReconciledUtc { get; set; }
        public DateTime? NextDueUtc { get; set; }
        public string LastError { get; set; }
    }

    public sealed class OfflineLeaseOptions
    {
        public string StateDirectory { get; set; }
        public LeaseKeyRing KeyRing { get; set; }
        public Func<DateTime> Clock { get; set; }
        public TimeSpan ReconciliationInterval { get; set; } = TimeSpan.FromHours(12);
        public TimeSpan MaxLease { get; set; } = TimeSpan.FromHours(72);
    }

    /// <summary>
    /// Isolated offline lease v2 client. It never stores a License Key and never contacts the network.
    /// The local quota counter is UI/cache only; Worker/D1 remains the authorization authority.
    /// </summary>
    public sealed class OfflineLeaseClient
    {
        private const string LeaseStateName = "lease-cache";
        private const string QuotaStateName = "local-quota";
        private readonly OfflineLeaseOptions _options;
        private readonly Func<DateTime> _clock;
        private readonly DpapiStateStore _store;

        public OfflineLeaseClient(OfflineLeaseOptions options)
        {
            if (options == null || String.IsNullOrWhiteSpace(options.StateDirectory)) throw new ArgumentException("StateDirectory is required.", "options");
            if (options.KeyRing == null) throw new ArgumentException("KeyRing is required.", "options");
            _options = options;
            _clock = options.Clock ?? (() => DateTime.UtcNow);
            _store = new DpapiStateStore(options.StateDirectory);
            DeviceKeys = new DeviceKeyStore(_store, _clock);
            Revocations = new RevocationCache(_store);
            Nonces = new DeviceProofNonceStore(_store);
            DownloadIds = new StableDownloadIdStore(_store);
        }

        public DeviceKeyStore DeviceKeys { get; private set; }
        public RevocationCache Revocations { get; private set; }
        public DeviceProofNonceStore Nonces { get; private set; }
        public StableDownloadIdStore DownloadIds { get; private set; }

        /// <summary>
        /// Enrols the device public key through an authenticated online session. The callback is the
        /// only network seam; the private key never leaves the DPAPI-protected local state.
        /// </summary>
        public DeviceKeyEnrollmentResult EnrollDeviceKey(Func<DeviceKeyInfo, bool> authenticatedOnlineEnrollment)
        {
            if (authenticatedOnlineEnrollment == null) throw new ArgumentNullException("authenticatedOnlineEnrollment");
            DeviceKeyInfo info = DeviceKeys.CurrentKeyInfo;
            bool ok = authenticatedOnlineEnrollment(info);
            return new DeviceKeyEnrollmentResult
            {
                Enrolled = ok,
                KeyId = info.KeyId,
                PublicKeyBase64Url = info.PublicKeyBase64Url,
                ErrorCode = ok ? null : "ENROLLMENT_FAILED"
            };
        }

        public LeaseValidationResult AcceptLease(string token, string expectedLicenseId = null, string expectedDeviceHash = null)
        {
            LeaseValidationResult result = LeaseTokenVerifier.Verify(token, _options.KeyRing, _clock().ToUniversalTime(),
                expectedLicenseId, expectedDeviceHash);
            if (result.IsValid)
            {
                var current = DeviceKeys.CurrentKeyInfo;
                _store.Save(LeaseStateName, new CachedLease
                {
                    Token = token,
                    CachedAtUtc = _clock().ToUniversalTime().ToString("o"),
                    LastReconciledUtc = null,
                    DeviceKeyId = current.KeyId,
                    LicenseId = result.Claims.Sub,
                    DeviceHash = result.Claims.Dev
                });
            }
            return result;
        }

        public LeaseValidationResult CurrentLease()
        {
            CachedLease cached = _store.Load<CachedLease>(LeaseStateName);
            if (cached == null) return new LeaseValidationResult
            {
                IsValid = false, Error = LeaseError.MalformedToken, Message = "No cached lease."
            };
            return LeaseTokenVerifier.Verify(cached.Token, _options.KeyRing, _clock().ToUniversalTime(),
                cached.LicenseId, cached.DeviceHash);
        }

        public DeviceProofHeaders CreateDeviceProof(string grantId, string downloadId)
        {
            DateTime now = _clock().ToUniversalTime();
            string nonce = Nonces.GetOrCreate(downloadId);
            DeviceProofHeaders headers = DeviceProof.Create(DeviceKeys, grantId, downloadId, nonce, now);
            Nonces.Record(nonce, headers.Timestamp, now);
            return headers;
        }

        public RevocationApplyStatus ApplyRevocation(RevocationEvent ev)
        {
            RevocationVerifyResult verified = RevocationEventVerifier.Verify(ev, _options.KeyRing);
            if (!verified.IsValid) throw new OfflineLeaseException(verified.ErrorCode, verified.Message);
            return Revocations.Apply(ev);
        }

        public LeaseStatusResult EvaluateStatus(LeaseStatusContext context)
        {
            context = context ?? new LeaseStatusContext { NowUtc = _clock().ToUniversalTime() };
            LeaseValidationResult cachedNow = CurrentLeaseOrNull();
            if (context.LeaseId == null && cachedNow != null && cachedNow.Claims != null)
            {
                context.GrantId = context.GrantId ?? cachedNow.Claims.GrantId;
                context.LeaseId = context.LeaseId ?? cachedNow.Claims.LeaseId;
                context.LicenseId = context.LicenseId ?? cachedNow.Claims.Sub;
                context.DeviceHash = context.DeviceHash ?? cachedNow.Claims.Dev;
            }
            if (Revocations.IsRevoked(context.GrantId, context.LeaseId, context.LicenseId, context.DeviceHash))
                return Status(LeaseStatus.REVOKED, OutageDetail.None, "Giấy phép đã bị thu hồi.");
            if (context.Suspended)
                return Status(LeaseStatus.SUSPENDED, OutageDetail.None, "Tài khoản tạm bị tạm ngưng.");

            LeaseValidationResult lease = CurrentLease();
            bool valid = lease.IsValid;
            DateTime? expires = lease.Claims == null ? (DateTime?)null : lease.Claims.ExpiresAtUtc;
            bool pending = Revocations.HasPendingGap;
            if (!valid && lease.Error == LeaseError.Expired)
                return Status(LeaseStatus.LEASE_EXPIRED, OutageDetail.None, "Lease đã hết hạn; cần kết nối lại.", pending, expires);
            if (!valid)
                return Status(LeaseStatus.REAUTH_REQUIRED, OutageDetail.None, "Cần kích hoạt/kết nối lại kho EDZ.", pending, expires);

            if (!context.InternetAvailable)
                return Status(LeaseStatus.OFFLINE_ONLY, OutageDetail.InternetUnavailable, "Không có Internet; không thể tải mới. Chỉ tìm kiếm trên catalog đã đồng bộ.", pending, expires);
            if (!context.WorkerAvailable)
                return Status(LeaseStatus.WORKER_UNAVAILABLE, OutageDetail.WorkerUnavailable, "Máy chủ OUMIJIA không phản hồi.", pending, expires);
            if (!context.R2Available)
                return Status(LeaseStatus.R2_UNAVAILABLE, OutageDetail.R2Unavailable, "Kho tải xuống R2 không khả dụng.", pending, expires);
            if (context.LocalRemaining <= 0)
                return Status(LeaseStatus.LIMIT_REACHED, OutageDetail.None, "Đã hết lượt tải trong kỳ (hiển thị cục bộ; máy chủ là nguồn quyết định).", pending, expires);
            if (!context.LicenseServerAvailable && context.RequiresOnlineOperation)
                return Status(LeaseStatus.REAUTH_REQUIRED, OutageDetail.LicenseServerUnavailable, "License Server không khả dụng; thao tác này cần kết nối lại.", pending, expires);
            return Status(LeaseStatus.ACTIVE,
                context.LicenseServerAvailable ? OutageDetail.None : OutageDetail.LicenseServerUnavailable,
                "Lease còn hiệu lực.", pending, expires, true);
        }

        public ReconciliationResult ReconciliationDue(DateTime nowUtc)
        {
            CachedLease cached = _store.Load<CachedLease>(LeaseStateName);
            DateTime? lastUtc = null;
            if (cached != null && !String.IsNullOrEmpty(cached.LastReconciledUtc))
            {
                DateTime parsed;
                if (DateTime.TryParse(cached.LastReconciledUtc, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out parsed))
                    lastUtc = parsed.ToUniversalTime();
            }
            DateTime? next = lastUtc.HasValue ? lastUtc.Value.Add(_options.ReconciliationInterval) : (DateTime?)null;
            return new ReconciliationResult
            {
                Due = !next.HasValue || nowUtc.ToUniversalTime() >= next.Value,
                LastReconciledUtc = lastUtc,
                NextDueUtc = next,
                LastError = cached == null ? null : cached.LastReconciliationError
            };
        }

        public void RecordReconciliation(DateTime nowUtc, bool success, string error = null)
        {
            CachedLease cached = _store.Load<CachedLease>(LeaseStateName);
            if (cached == null) return;
            if (success)
            {
                cached.LastReconciledUtc = nowUtc.ToUniversalTime().ToString("o");
                cached.LastReconciliationError = null;
            }
            else cached.LastReconciliationError = error ?? "reconciliation failed";
            _store.Save(LeaseStateName, cached);
        }

        /// <summary>
        /// Local gate only. It can deny, never grant: a valid lease and server authorization are both required.
        /// </summary>
        public bool CanStartDownload(bool serverAuthorized, string downloadId)
        {
            LeaseValidationResult lease = CurrentLease();
            if (!lease.IsValid || !serverAuthorized) return false;
            if (Revocations.IsRevoked(lease.Claims.GrantId, lease.Claims.LeaseId, lease.Claims.Sub, lease.Claims.Dev)) return false;
            LocalQuotaState quota = LoadQuota(lease.Claims);
            if (quota.UsedDownloadIds.Contains(downloadId)) return false;
            return LocalRemaining(lease.Claims, quota) > 0;
        }

        public int LocalRemainingForUi()
        {
            LeaseValidationResult lease = CurrentLease();
            if (!lease.IsValid) return 0;
            return LocalRemaining(lease.Claims, LoadQuota(lease.Claims));
        }

        public void RecordDownloadCompleted(string downloadId)
        {
            LeaseValidationResult lease = CurrentLease();
            if (!lease.IsValid || String.IsNullOrEmpty(downloadId)) return;
            LocalQuotaState quota = LoadQuota(lease.Claims);
            if (!quota.UsedDownloadIds.Contains(downloadId))
            {
                quota.UsedDownloadIds.Add(downloadId);
                quota.UpdatedAtUtc = _clock().ToUniversalTime().ToString("o");
                _store.Save(QuotaStateName, quota);
            }
        }

        private LeaseValidationResult CurrentLeaseOrNull()
        {
            try { return CurrentLease(); } catch { return null; }
        }

        private LocalQuotaState LoadQuota(LeaseClaims claims)
        {
            LocalQuotaState quota = _store.Load<LocalQuotaState>(QuotaStateName);
            if (quota == null || quota.PeriodIndex != (int)claims.PeriodIndex)
                quota = new LocalQuotaState
                {
                    PeriodIndex = (int)claims.PeriodIndex,
                    CreditsGranted = (int)claims.CreditsGranted,
                    UsedDownloadIds = new List<string>(),
                    UpdatedAtUtc = _clock().ToUniversalTime().ToString("o")
                };
            if (quota.UsedDownloadIds == null) quota.UsedDownloadIds = new List<string>();
            return quota;
        }

        private static int LocalRemaining(LeaseClaims claims, LocalQuotaState quota)
        {
            return Math.Max(0, (int)claims.CreditsGranted - quota.UsedDownloadIds.Count);
        }

        private static LeaseStatusResult Status(LeaseStatus status, OutageDetail detail, string message,
            bool pending = false, DateTime? expires = null, bool canDownload = false)
        {
            return new LeaseStatusResult
            {
                Status = status, Detail = detail, Message = message,
                RevocationPending = pending, LeaseExpiresAtUtc = expires, CanStartNewDownload = canDownload
            };
        }
    }
}
