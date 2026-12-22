namespace WinMon.Controls;

/// <summary>Process confirmations and outcomes use the shared application dialog style.</summary>
internal sealed class ProcessActionDialog(string message, bool confirmation, string? title = null)
    : MessageDialog(title ?? Strings.EndProcess, message, confirmation ? title ?? Strings.EndProcess : null);