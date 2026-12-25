using FileCat.Application.Messages;
using FileCat.Archives.Messages;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Platform.Windows.Messages;
using FileCat.Recovery.Messages;
using FileCat.Remote.Messages;

namespace FileCat.App.Messages;

/// <summary>The texts of every component that the application's process contains.</summary>
internal static class ProcessCatalogs
{
    internal static readonly MessageTable[] All =
        [CoreCatalog.Table, ApplicationCatalog.Table, ArchivesCatalog.Table, RecoveryCatalog.Table, RemoteCatalog.Table, PlatformWindowsCatalog.Table, AppCatalog.Table];
}
