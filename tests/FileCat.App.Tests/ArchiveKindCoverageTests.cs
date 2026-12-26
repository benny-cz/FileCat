using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Archives;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Tests;

namespace FileCat.App.Tests;

public sealed class ArchiveKindCoverageTests
{
    [AvaloniaFact]
    public async Task Every_kind_has_an_explicit_arm()
    {
        string root = Directory.CreateTempSubdirectory("filecat-kind-").FullName;
        try
        {
            using var services = AppServices.CreateForPaths(AppPaths.Resolve(overrideRoot: Path.Combine(root, "state")));
            _ = new MainViewModel(services);
            var prepare = services.Archives.PreparePasswordNavigation!;
            var ct = TestContext.Current.CancellationToken;
            string missing = Path.Combine(root, "missing.bin");
            foreach (ArchiveKind kind in Enum.GetValues<ArchiveKind>().Append((ArchiveKind)999))
            {
                var location = ArchiveProvider.ForFile(missing, kind);
                var error = await Record.ExceptionAsync(() => prepare(location, ct));
                if (kind is ArchiveKind.Rar or ArchiveKind.SevenZip) Assert.IsAssignableFrom<IOException>(error);
                else Assert.IsType<NotSupportedException>(error);
            }

            var fromName = ArchiveProvider.ForFile(Path.Combine(root, "missing.7z"));
            var defaultError = await Record.ExceptionAsync(() => prepare(fromName, ct));
            Assert.IsAssignableFrom<IOException>(defaultError);
            foreach (string session in new[] { "sevenzip", "SevenZip ", "999", "Tar, Rar", "Zip" })
            {
                var location = new Location(Schemes.Archive, "", fromName.Container, session);
                var error = await Record.ExceptionAsync(() => prepare(location, ct));
                Assert.IsType(defaultError!.GetType(), error);
            }
        }
        finally { TestCleanup.DeleteTree(root); }
    }
}
