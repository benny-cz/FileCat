using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public sealed partial class AnalysisPrivateInventoryStore
{
    internal AnalysisPrivateDirectory BorrowDirectory()
    { lock (_gate) { Guard(); return new BorrowedDirectory(this, directory); } }
    internal AnalysisPrivateFile OpenCatalogLock(CancellationToken cancellation)
    {
        lock (_gate)
        {
            Guard(); cancellation.ThrowIfCancellationRequested();
            // l10n: technical (the content of a lock file)
            const string marker = "FileCat catalog write lock v1\n";
            byte[] expected = System.Text.Encoding.ASCII.GetBytes(marker); AnalysisPrivateFile file;
            try { file = directory.OpenRead(AnalysisPrivateNames.CatalogWriteLock); }
            catch (FileNotFoundException)
            {
                try { WriteMetadataNew(AnalysisPrivateNames.CatalogWriteLock, expected, cancellation); }
                catch (AnalysisPublicationUncertainException error) { throw Fault.New<IOException>(AnalysisMsg.PrivateCatalogLockDurabilityUncertainNoText, error); }
                catch (IOException error) when (!AnalysisCloseUnconfirmedException.IsPresent(error))
                {
                    // Accept an actual concurrent create-new winner. A failed create without
                    // a winner must retain its useful cause (for example the space reserve).
                    try { file = directory.OpenRead(AnalysisPrivateNames.CatalogWriteLock); }
                    catch (FileNotFoundException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw(); throw; }
                    return ValidateCatalogLock(file, expected);
                }
                file = directory.OpenRead(AnalysisPrivateNames.CatalogWriteLock);
            }
            return ValidateCatalogLock(file, expected);
        }
    }
    private static AnalysisPrivateFile ValidateCatalogLock(AnalysisPrivateFile file, byte[] expected)
    {
            try
            {
                file.Verify(); if (file.Stream.Length != expected.Length) throw Fault.New<InvalidDataException>(AnalysisMsg.UnsupportedPrivateCatalogLockExistingBytesText);
                byte[] actual = new byte[expected.Length]; file.Stream.ReadExactly(actual); file.Verify();
                if (!actual.AsSpan().SequenceEqual(expected)) throw Fault.New<InvalidDataException>(AnalysisMsg.UnsupportedPrivateCatalogLockExistingBytesText);
                if (!file.TryLockCapacity()) throw Fault.New<IOException>(AnalysisMsg.AnotherSavedAnalysisWriterActiveKeepText);
                return file;
            }
            catch { AnalysisIo.CloseOnWorker(file); throw; }
    }
    private sealed class BorrowedDirectory(AnalysisPrivateInventoryStore owner, AnalysisPrivateDirectory source) : AnalysisPrivateDirectory
    {
        private bool _closed;
        internal override void Verify() { ObjectDisposedException.ThrowIf(_closed, this); owner.Guard(); source.Verify(); }
        internal override (UInt128 Capacity, UInt128 Available) Space() { Verify(); return source.Space(); }
        internal override AnalysisPrivateFile CreateStaging() { Verify(); return source.CreateStaging(); }
        internal override AnalysisPrivateScratchFile CreateScratch() { Verify(); return source.CreateScratch(); }
        internal override AnalysisPrivateFile OpenRead(string name) { Verify(); return source.OpenRead(name); }
        internal override AnalysisPrivateFile OpenMaintenance(string name) { Verify(); return source.OpenMaintenance(name); }
        internal override AnalysisPrivateFile OpenReplacementFile(string name) { Verify(); return source.OpenReplacementFile(name); }
        internal override string[] Entries(CancellationToken cancellation) { Verify(); return source.Entries(cancellation); }
        public override bool MatchesRoot(IAnalysisBackend root) { Verify(); return source.MatchesRoot(root); }
        public override void Dispose() => _closed = true;
    }
}
