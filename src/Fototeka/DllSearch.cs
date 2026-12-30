using System.Runtime.InteropServices;

// Every [DllImport] in Fototeka names a part of Windows (user32, shell32, ole32…): only System32 is searched for it,
// never the program's own folder or the current one, where a planted file of the same name could wait.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
