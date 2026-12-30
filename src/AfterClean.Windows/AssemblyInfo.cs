using System.Runtime.InteropServices;

// Load system libraries from System32 only, never from the folder the app was started in.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
