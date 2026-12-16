using System;
using Oumijia.CatalogRuntime;
using Oumijia.EplanUi;

namespace Oumijia.EplanAddIn
{
    /// <summary>
    /// Add-in composition holder. Created once in AddIn.OnInit and disposed in AddIn.OnExit.
    /// The configuration file defaults to Disabled: no Worker route, production endpoint or
    /// customer activation is turned on by installing the add-in.
    /// </summary>
    public static class CatalogAddInServices
    {
        private static readonly object Gate = new object();
        private static CatalogCompositionRoot _root;

        public static ICatalogFacade Facade
        {
            get { lock (Gate) return _root == null ? null : _root.Facade; }
        }

        public static bool IsInitialized
        {
            get { lock (Gate) return _root != null; }
        }

        public static string Describe()
        {
            lock (Gate)
            {
                if (_root == null) return "not initialized";
                return "mode=" + _root.Options.Mode + " status=" + _root.Facade.Status +
                       " client=" + _root.Facade.ClientVersionDisplay;
            }
        }

        public static void Initialize(string configPath = null)
        {
            lock (Gate)
            {
                if (_root != null) return;
                CatalogRuntimeOptions options;
                try { options = CatalogRuntimeConfig.Load(configPath); }
                catch (Exception ex)
                {
                    AddinLog.Write("catalog runtime config invalid; staying Disabled: " + ex.Message);
                    options = CatalogRuntimeOptions.CreateDefault();
                }
                var log = new RedactingCatalogLog(message => AddinLog.Write("catalog: " + message));
                try
                {
                    _root = CatalogCompositionRoot.Create(options, log);
                    AddinLog.Write("catalog runtime initialized: mode=" + options.Mode +
                                   " client=" + _root.Facade.ClientVersionDisplay);
                }
                catch (Exception ex)
                {
                    AddinLog.WriteError("CatalogAddInServices.Initialize", ex);
                }
            }
        }

        public static void Shutdown()
        {
            CatalogCompositionRoot root;
            lock (Gate)
            {
                root = _root;
                _root = null;
            }
            if (root != null) root.Shutdown();
        }
    }
}
