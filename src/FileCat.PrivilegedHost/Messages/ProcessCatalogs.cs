using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Platform.Windows.Messages;
using FileCat.Recovery.Messages;

namespace FileCat.PrivilegedHost.Messages;

/// <summary>The texts of every component that the administrator helper's process contains.</summary>
internal static class ProcessCatalogs
{
    internal static readonly MessageTable[] All = [CoreCatalog.Table, RecoveryCatalog.Table, PlatformWindowsCatalog.Table, PrivilegedHostCatalog.Table];
}
