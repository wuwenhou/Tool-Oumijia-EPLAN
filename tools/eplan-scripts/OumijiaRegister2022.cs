// Registration for Electric P8 2022.0.3 ONLY. Run from inside that EPLAN process:
//   W3u.exe /Auto /Quiet /NoSplash /NoLicenseDialog /NoUserRightsDialog /NoLoadWorkspace
//     ExecuteScript /ScriptFile:"...\OumijiaRegister2022.cs"
//     /AssemblyPath:"%APPDATA%\Tool Oumijia\AddIn\2022.staging\Oumijia.EplAddin.EDZ.dll"
//     /Operation:Register
// The installer must take a verified settings backup before this script runs.
using System;
using System.IO;
using System.Reflection;
using Eplan.EplApi.Base;
using Eplan.EplApi.Scripting;

public class OumijiaRegister2022
{
    private const string ModuleName = "Oumijia.EplAddin.EDZ";
    private const string ModuleType = "Oumijia.EplanAddIn.AddIn";
    private const string ModulePath = "STATION.EplanEplApiModule.Module.Oumijia@EplAddin@EDZ";
    private const string ActionsPath = "STATION.EplanEplApiModule.Services.AsmActions.";

    private static readonly string[] ActionNames = {
        "OumijiaImportEdz", "OumijiaExportEdz", "OumijiaSelfTest",
        "OumijiaDiagParts", "OumijiaDataPortal", "OumijiaToggleMainMenu", "OumijiaEdzLibrary"
    };
    private static readonly string[] ActionTypes = {
        "Oumijia.EplanAddIn.Actions.ImportEdzAction",
        "Oumijia.EplanAddIn.Actions.ExportEdzAction",
        "Oumijia.EplanAddIn.Actions.SelfTestAction",
        "Oumijia.EplanAddIn.Actions.DiagPartsAction",
        "Oumijia.EplanAddIn.Actions.DataPortalAction",
        "Oumijia.EplanAddIn.Actions.ToggleMainMenuAction",
        "Oumijia.EplanAddIn.Actions.EdzLibraryAction"
    };
    // 27 was historically allocated to OumijiaAutomationExport; legacy slots extend
    // through 33. Do not derive new ordinals from array position: reserve 34 explicitly.
    private static readonly int[] ActionOrdinals = { 21, 22, 23, 24, 25, 26, 34 };
    private static readonly string[] ActionFields = {
        "AssemblyName", "AssemblyPath", "TypeName", "ModuleName",
        "EnableInterface", "CheckInterface", "EnableCondition", "ActionLicense"
    };
    private static readonly string[] ModuleFields = {
        "AssemblyName", "AssemblyPath", "TypeName", "LoadOnStart"
    };
    private static readonly string[] StaleActionNames = {
        "OumijiaOpenTool", "OumijiaArrangeOnGrid", "OumijiaAutomationConnections",
        "OumijiaAutomationDevices", "OumijiaAutomationExport", "OumijiaAutomationPlc",
        "OumijiaCreateTable", "OumijiaEnsureRibbon", "OumijiaEplanClassic"
    };
    private static readonly int[] StaleActionOrdinals = { 20, 33, 25, 28, 27, 26, 29, 31, 25 };

    [Start]
    public void Run(string AssemblyPath, string Operation)
    {
        string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tool Oumijia", "logs", "register-2022.log");
        try
        {
            ValidateEnvironment(AssemblyPath, Operation);
            ValidateActionMap();
            Settings settings = new Settings();
            try
            {
                if (String.Equals(Operation, "Register", StringComparison.OrdinalIgnoreCase))
                    Register(settings, AssemblyPath, log);
                else if (String.Equals(Operation, "Unregister", StringComparison.OrdinalIgnoreCase))
                    Unregister(settings, AssemblyPath, log);
                else if (String.Equals(Operation, "VerifyPrevious", StringComparison.OrdinalIgnoreCase))
                {
                    VerifyPrevious(settings, AssemblyPath, AssemblyName.GetAssemblyName(AssemblyPath).FullName);
                    WriteLog(log, "OK: verified-previous " + AssemblyPath);
                }
                else if (String.Equals(Operation, "Verify", StringComparison.OrdinalIgnoreCase))
                {
                    Verify(settings, AssemblyPath, AssemblyName.GetAssemblyName(AssemblyPath).FullName);
                    WriteLog(log, "OK: verified " + AssemblyPath);
                }
                else
                    throw new InvalidOperationException("Operation must be Register, Verify, or Unregister.");
            }
            finally { settings.Dispose(); }
        }
        catch (Exception ex)
        {
            WriteLog(log, "ERROR: " + ex);
            // EPLAN may still exit with code 0; the installer MUST inspect this fresh marker.
        }
    }

    private static void ValidateActionMap()
    {
        if (ActionNames.Length != ActionTypes.Length || ActionNames.Length != ActionOrdinals.Length)
            throw new InvalidOperationException("Action registration tables have different lengths.");
        if (StaleActionNames.Length != StaleActionOrdinals.Length)
            throw new InvalidOperationException("Stale action registration tables have different lengths.");
        for (int i = 0; i < ActionNames.Length; ++i)
        {
            if (String.IsNullOrWhiteSpace(ActionNames[i]) || String.IsNullOrWhiteSpace(ActionTypes[i]) ||
                ActionOrdinals[i] <= 0)
                throw new InvalidOperationException("Invalid action registration entry at index " + i + ".");
            for (int j = i + 1; j < ActionNames.Length; ++j)
            {
                if (String.Equals(ActionNames[i], ActionNames[j], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Duplicate action name: " + ActionNames[i]);
                if (ActionOrdinals[i] == ActionOrdinals[j])
                    throw new InvalidOperationException("Duplicate action ordinal: " + ActionOrdinals[i]);
            }
        }
    }

    private static void ValidateEnvironment(string dll, string operation)
    {
        DirectoryInfo bin = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'));
        if (bin.Parent == null || bin.Parent.Parent == null ||
            !String.Equals(bin.Name, "Bin", StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(bin.Parent.Name, "2022.0.3", StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(bin.Parent.Parent.Name, "Platform", StringComparison.OrdinalIgnoreCase) ||
            Environment.CommandLine.IndexOf("/Variant:\"Electric P8\"", StringComparison.OrdinalIgnoreCase) < 0)
            throw new InvalidOperationException("Refusing registration outside Electric P8 2022.0.3.");

        if (String.IsNullOrWhiteSpace(dll) || !Path.IsPathRooted(dll) ||
            !String.Equals(Path.GetFileName(dll), ModuleName + ".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AssemblyPath must point to the 2022 add-in DLL.");

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string root = Path.Combine(appData, "Tool Oumijia", "AddIn");
        string parent = Path.GetFullPath(Path.GetDirectoryName(dll)).TrimEnd('\\');
        bool staging = String.Equals(parent, Path.Combine(root, "2022.staging"), StringComparison.OrdinalIgnoreCase);
        bool final = String.Equals(parent, Path.Combine(root, "2022"), StringComparison.OrdinalIgnoreCase);
        if (!staging && !final)
            throw new InvalidOperationException("AssemblyPath must be in the isolated 2022 or 2022.staging folder.");
        if (!String.Equals(operation, "Register", StringComparison.OrdinalIgnoreCase) &&
            !String.Equals(operation, "Verify", StringComparison.OrdinalIgnoreCase) &&
            !String.Equals(operation, "VerifyPrevious", StringComparison.OrdinalIgnoreCase) &&
            !String.Equals(operation, "Unregister", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Operation must be Register, VerifyPrevious, Verify, or Unregister.");
        if (!String.Equals(operation, "Unregister", StringComparison.OrdinalIgnoreCase) && !File.Exists(dll))
            throw new FileNotFoundException("2022 DLL not found", dll);
    }

    private static void Register(Settings settings, string dll, string log)
    {
        string name = AssemblyName.GetAssemblyName(dll).FullName;
        if (!String.Equals(new AssemblyName(name).Name, ModuleName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DLL has the wrong assembly identity.");

        string previous = ReadString(settings, ModulePath + ".AssemblyPath");
        WriteLog(log, "BEFORE AssemblyPath=" + (previous ?? "(absent)"));
        if (previous != null &&
            previous.IndexOf("Oumijia.EplAddin.EDZ.dll", StringComparison.OrdinalIgnoreCase) < 0)
            throw new InvalidOperationException("Existing module is not an Oumijia DLL; refusing to replace it.");

        foreach (string field in ModuleFields) Delete(settings, ModulePath + "." + field);
        for (int i = 0; i < StaleActionNames.Length; ++i)
            DeleteAction(settings, StaleActionNames[i], StaleActionOrdinals[i]);
        // Remove the failed 0.8.8 candidate's historical Kho EDZ key before creating
        // the new ordinal 34 entry.
        DeleteAction(settings, "OumijiaEdzLibrary", 27);
        for (int i = 0; i < ActionNames.Length; ++i)
            DeleteAction(settings, ActionNames[i], ActionOrdinals[i]);

        SetString(settings, ModulePath + ".AssemblyName", name);
        SetString(settings, ModulePath + ".AssemblyPath", dll);
        SetString(settings, ModulePath + ".TypeName", ModuleType);
        SetBool(settings, ModulePath + ".LoadOnStart", true);

        for (int i = 0; i < ActionNames.Length; ++i)
            WriteAction(settings, ActionNames[i], ActionOrdinals[i], ActionTypes[i], dll, name, log);

        Verify(settings, dll, name);
        WriteLog(log, "OK: registered " + dll);
    }

    private static void VerifyModule(Settings settings, string dll, string name)
    {
        AssertString(settings, ModulePath + ".AssemblyName", name);
        AssertString(settings, ModulePath + ".AssemblyPath", dll);
        AssertString(settings, ModulePath + ".TypeName", ModuleType);
        if (!settings.GetBoolSetting(ModulePath + ".LoadOnStart", 0))
            throw new InvalidOperationException("LoadOnStart read-back is false.");
    }

    // The source runtime being upgraded from MSI 0.8.7 predates the Kho EDZ action.
    // Verify only the six actions it was required to register; the new candidate's
    // Verify operation below requires all seven, including ordinal 34.
    private static void VerifyPrevious(Settings settings, string dll, string name)
    {
        VerifyModule(settings, dll, name);
        for (int i = 0; i < 6; ++i)
        {
            string baseKey = ActionsPath + ActionNames[i] + "." + ActionOrdinals[i];
            AssertString(settings, baseKey + ".AssemblyPath", dll);
            AssertString(settings, baseKey + ".TypeName", ActionTypes[i]);
            AssertString(settings, baseKey + ".ModuleName", ModuleName);
        }
        WriteLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tool Oumijia", "logs", "register-2022.log"),
            "VERIFY PREVIOUS OK: six legacy actions; new EDZ Library action intentionally not required");
    }

    private static void Verify(Settings settings, string dll, string name)
    {
        VerifyModule(settings, dll, name);
        for (int i = 0; i < ActionNames.Length; ++i)
        {
            string baseKey = ActionsPath + ActionNames[i] + "." + ActionOrdinals[i];
            AssertString(settings, baseKey + ".AssemblyPath", dll);
            AssertString(settings, baseKey + ".TypeName", ActionTypes[i]);
            AssertString(settings, baseKey + ".ModuleName", ModuleName);
        }
    }

    private static void Unregister(Settings settings, string dll, string log)
    {
        string registered = ReadString(settings, ModulePath + ".AssemblyPath");
        if (!String.Equals(registered, dll, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to unregister a different or missing AssemblyPath: " +
                (registered ?? "(absent)"));
        foreach (string field in ModuleFields) Delete(settings, ModulePath + "." + field);
        DeleteAction(settings, "OumijiaEdzLibrary", 27);
        for (int i = 0; i < ActionNames.Length; ++i)
            DeleteAction(settings, ActionNames[i], ActionOrdinals[i]);
        if (settings.ExistSetting(ModulePath + ".AssemblyPath"))
            throw new InvalidOperationException("AssemblyPath still exists after unregister.");
        WriteLog(log, "OK: unregistered " + dll);
    }

    private static void WriteAction(Settings settings, string action, int ordinal,
        string type, string dll, string name, string log)
    {
        string key = ActionsPath + action + "." + ordinal;
        WriteLog(log, "ACTION WRITE BEGIN " + action + " ordinal=" + ordinal);
        SetString(settings, key + ".AssemblyName", name);
        SetString(settings, key + ".AssemblyPath", dll);
        SetString(settings, key + ".TypeName", type);
        SetString(settings, key + ".ModuleName", ModuleName);
        SetBool(settings, key + ".EnableInterface", false);
        SetBool(settings, key + ".CheckInterface", false);
        SetString(settings, key + ".EnableCondition", "");
        SetBool(settings, key + ".ActionLicense", false);

        // Verify every newly written action before moving on. This produces a precise
        // action/ordinal marker if EPLAN Settings refuses a particular registration key.
        AssertString(settings, key + ".AssemblyName", name);
        AssertString(settings, key + ".AssemblyPath", dll);
        AssertString(settings, key + ".TypeName", type);
        AssertString(settings, key + ".ModuleName", ModuleName);
        WriteLog(log, "ACTION WRITE READBACK OK " + action + " ordinal=" + ordinal);
    }

    private static void DeleteAction(Settings settings, string action, int ordinal)
    {
        string key = ActionsPath + action + "." + ordinal;
        foreach (string field in ActionFields) Delete(settings, key + "." + field);
    }

    private static void Delete(Settings settings, string key)
    {
        if (settings.ExistSetting(key)) settings.DeleteSetting(key);
    }

    private static string ReadString(Settings settings, string key)
    {
        return settings.ExistSetting(key) ? settings.GetStringSetting(key, 0) : null;
    }

    private static void SetString(Settings settings, string key, string value)
    {
        if (!settings.ExistSetting(key))
            settings.AddStringSetting(key, new string[0], new string[0], ISettings.CreationFlag.Insert);
        settings.SetStringSetting(key, value);
    }

    private static void SetBool(Settings settings, string key, bool value)
    {
        if (!settings.ExistSetting(key))
            settings.AddBoolSetting(key, new bool[0], ISettings.CreationFlag.Insert);
        settings.SetBoolSetting(key, value);
    }

    private static void AssertString(Settings settings, string key, string expected)
    {
        string actual = ReadString(settings, key);
        if (!String.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Read-back mismatch: " + key + " => " + (actual ?? "(absent)"));
    }

    private static void WriteLog(string path, string message)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.AppendAllText(path, DateTime.Now.ToString("o") + " " + message + Environment.NewLine);
    }
}
