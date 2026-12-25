using FileCat.Application.Messages;
using FileCat.Archives.Messages;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Platform.Windows.Messages;
using FileCat.Recovery.Messages;
using FileCat.Remote.Messages;

namespace FileCat.Terminal.Messages;

/// <summary>The texts of every component that a process of filecat-tui contains.</summary>
internal static class ProcessCatalogs
{
    internal static readonly MessageTable[] All =
        [CoreCatalog.Table, ApplicationCatalog.Table, ArchivesCatalog.Table, RecoveryCatalog.Table, RemoteCatalog.Table, PlatformWindowsCatalog.Table, TerminalCatalog.Table];
}
