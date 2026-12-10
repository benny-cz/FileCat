using FileCat.Archives;
using FileCat.Core.Archives;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private Task<PreparedLocation> PrepareArchiveReadNavigationAsync(Location location, CancellationToken ct)
    {
        var format = ArchiveFormats.KindOf(location.Session, location.Container?.Path ?? "") switch
        {
            ArchiveKind.Rar => ArchiveWriteFormat.Rar5,
            ArchiveKind.SevenZip => ArchiveWriteFormat.SevenZip,
            _ => throw new NotSupportedException(),
        };
        return PrepareReadNavigationAsync(location, format, Services.Archives.GetDeviceKey(location),
            (password, token) => Services.Archives.OpenReadView(location, password, token), ct);
    }

    /// <summary>Reread on a ZIP with protected members (ZipProvider.Passwords.cs): the same question as for RAR and 7z.</summary>
    private Task<PreparedLocation> PrepareZipReadNavigationAsync(Location location, CancellationToken ct) =>
        PrepareReadNavigationAsync(location, ArchiveWriteFormat.Zip, Services.Zip.GetDeviceKey(location),
            (password, token) => Services.Zip.OpenReadView(location, password, token), ct);

    private async Task<PreparedLocation> PrepareReadNavigationAsync(Location location, ArchiveWriteFormat format, string deviceKey,
        Func<ArchiveJobPassword?, CancellationToken, PreparedLocation> open, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, Services.Io.StoppingToken);
        ArchiveJobPassword? password = null;
        try
        {
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    var ready = await Services.Io.RunOwned(deviceKey, IoPriority.Interactive, token => open(password, token), stop.Token);
                    if (!stop.IsCancellationRequested) return ready;
                    ready.Dispose(); stop.Token.ThrowIfCancellationRequested();
                }
                catch (ArchiveReadPasswordRequiredException)
                {
                    if (QuietConnect || _dialogs is null)
                        return new(location); // Restore the address/listing; explicit Refresh can ask later.
                }
                catch (InvalidDataException) when (password is not null)
                {
                    // Password checks and decompressor failures may both mean incorrect input or damage.
                    // The question deliberately promises neither a correct password nor a repaired archive.
                }
                bool retry = password is not null;
                password?.Dispose(); password = null;
                stop.Token.ThrowIfCancellationRequested();
                password = await AskArchivePasswordAsync(location.Container?.Path ?? "Archive", format, retry, stop.Token, reading: true);
                if (password is null) throw new OperationCanceledException(stop.Token);
            }
        }
        finally { password?.Dispose(); }
    }
}
