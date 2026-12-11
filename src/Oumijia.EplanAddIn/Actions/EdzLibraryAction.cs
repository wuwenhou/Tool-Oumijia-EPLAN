using System;
using Eplan.EplApi.ApplicationFramework;
using Oumijia.EplanUi;

namespace Oumijia.EplanAddIn.Actions
{
    /// <summary>Opens the private OUMIJIA EDZ catalog browser.</summary>
    public sealed class EdzLibraryAction : IEplAction
    {
        public bool Execute(ActionCallingContext oActionCallingContext)
        {
            try
            {
                using (var form = new EdzLibraryForm())
                    form.ShowDialog();
                return true;
            }
            catch (Exception ex)
            {
                AddinLog.WriteError("EdzLibrary", ex);
                return false;
            }
        }

        public bool OnRegister(ref string Name, ref int Ordinal)
        {
            Name = "OumijiaEdzLibrary";
            Ordinal = 27;
            return true;
        }

        public void GetActionProperties(ref ActionProperties actionProperties)
        {
            // EPLAN 2022: ActionProperties exposes no writable public members.
        }
    }
}
