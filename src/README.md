# Source root
Claude creates AfterClean.Core (net10.0), AfterClean.Windows (net10.0-windows), AfterClean.App (WinForms net10.0-windows) here in T01. No application code in starter kit. Core has no dependency on Windows; App composes both. Use explicit assembly name AfterClean.App so publish script can locate it.
