using System;
using System.Windows.Forms;
using Eplan.EplApi.ApplicationFramework;
using Oumijia.EplanUi;

namespace Oumijia.EplanAddIn.Actions
{
    /// <summary>
    /// Action "OumijiaCatalog": opens the M3 catalog browser wired to the real runtime facade.
    /// It does not touch the EDZ import/export actions or the native EPLAN Data Portal command.
    /// </summary>
    public class CatalogAction : IEplAction
    {
        public bool Execute(ActionCallingContext oActionCallingContext)
        {
            try
            {
                if (!CatalogAddInServices.IsInitialized) CatalogAddInServices.Initialize();
                if (CatalogAddInServices.Facade == null)
                {
                    MessageBox.Show("Catalog runtime is not initialized. See addin.log.",
                        "Tool Oumijia - Catalog", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                using (var form = new CatalogBrowserForm(CatalogAddInServices.Facade))
                    form.ShowDialog();
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.WriteError("OumijiaCatalog", ex);
                return false;
            }
        }

        public bool OnRegister(ref string Name, ref int Ordinal)
        {
            Name = "OumijiaCatalog";
            Ordinal = 26;
            return true;
        }

        public void GetActionProperties(ref ActionProperties actionProperties)
        {
            // EPLAN 2022: ActionProperties exposes no writable public members.
        }
    }
}
