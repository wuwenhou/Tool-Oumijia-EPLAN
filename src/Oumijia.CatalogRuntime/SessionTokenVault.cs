using System;
using System.Globalization;
using System.Web.Script.Serialization;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime
{
    /// <summary>
    /// Holds only the short-lived session token, protected with DPAPI CurrentUser.
    /// The License Key is never written to disk. Nothing here logs the token.
    /// </summary>
    public sealed class SessionTokenVault
    {
        private readonly DpapiSessionStore _store;
        private readonly string _name;

        public SessionTokenVault(string directory, string name = CatalogRuntimeOptions.SessionStoreName)
        {
            _store = new DpapiSessionStore(directory);
            _name = String.IsNullOrEmpty(name) ? CatalogRuntimeOptions.SessionStoreName : name;
        }

        public void Save(string token, DateTime expiresAtUtc, string licenseRef)
        {
            if (String.IsNullOrWhiteSpace(token)) throw new CatalogException("SESSION_REQUIRED", "Session token is required.");
            var payload = new System.Collections.Generic.Dictionary<string, object>
            {
                ["token"] = token,
                ["expires_at_utc"] = expiresAtUtc.ToString("o", CultureInfo.InvariantCulture),
                ["license_ref"] = licenseRef ?? ""
            };
            _store.Save(_name, new JavaScriptSerializer().Serialize(payload));
        }

        /// <summary>Returns null when absent, expired, malformed or bound to a different user.</summary>
        public string TryGetToken()
        {
            string json = _store.TryLoad(_name);
            if (String.IsNullOrEmpty(json)) return null;
            System.Collections.Generic.Dictionary<string, object> payload;
            try { payload = new JavaScriptSerializer().DeserializeObject(json) as System.Collections.Generic.Dictionary<string, object>; }
            catch { return null; }
            if (payload == null) return null;
            object rawToken, rawExpiry;
            if (!payload.TryGetValue("token", out rawToken) || !payload.TryGetValue("expires_at_utc", out rawExpiry))
                return null;
            string token = Convert.ToString(rawToken);
            DateTime expiry;
            if (String.IsNullOrEmpty(token) ||
                !DateTime.TryParse(Convert.ToString(rawExpiry), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out expiry))
                return null;
            if (expiry <= DateTime.UtcNow) { Clear(); return null; }
            return token;
        }

        public bool HasToken()
        {
            return !String.IsNullOrEmpty(TryGetToken());
        }

        public void Clear()
        {
            _store.Delete(_name);
        }
    }
}
