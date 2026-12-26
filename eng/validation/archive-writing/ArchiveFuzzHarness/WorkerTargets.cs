using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Pipelines;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Tests;

// Test-only FZ07/FZ08 targets. Both call the real public parent conversations (assessment, fresh verification) through the
// real ArchiveWorkerSession; only the process boundary is replaced by an in-memory stand-in.

/// <summary>Small deterministic TARs and their real in-process assessments: the frozen expectations of FZ07/FZ08.</summary>
static class WorkerFixtures
{
    internal static readonly ArchiveWriteProfile Tar = new(ArchiveWriteFormat.Tar);
    internal static readonly ArchiveWriteProfile Cab = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
    internal static readonly byte[][] Archives = [Build(0), Build(1), Build(2)];
    internal static readonly byte[] Cabinet = CabFixtures.B1().Build();
    private static ArchiveAssessment[]? assessments;
    private static ArchiveAssessment? cabAssessment;
    internal static ArchiveAssessment Assessment(int index) => (assessments ??= Archives.Select(Assess).ToArray())[index];
    internal static ArchiveAssessment CabAssessment() => cabAssessment ??= Assess(Cabinet, Cab);
    internal static ArchiveWriteManifest Manifest(int index) => Assessment(index).Manifest;
    internal static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static ArchiveObjectVersion Version(byte[] bytes) => new("fuzz-stage", bytes.Length, Sha(bytes));
    internal static readonly ArchiveWorkerQueue Queue = new();

    private static byte[] Build(int shape)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true))
        {
            var time = DateTimeOffset.FromUnixTimeSeconds(1700000000);
            void File(string name, byte[] data) => writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
                { DataStream = new MemoryStream(data), ModificationTime = time, Mode = (UnixFileMode)0x1a4 });
            void Folder(string name) => writer.WriteEntry(new UstarTarEntry(TarEntryType.Directory, name) { ModificationTime = time, Mode = (UnixFileMode)0x1ed });
            switch (shape)
            {
                case 0: File("a.txt", "alpha"u8.ToArray()); break;
                case 1: Folder("d/"); File("d/b.bin", Enumerable.Range(0, 700).Select(i => (byte)(i * 7)).ToArray()); File("e", []); break;
                default: Folder("x/"); Folder("x/y/"); File("x/y/z.txt", "zeta"u8.ToArray()); File("x/w.txt", "omega omega"u8.ToArray()); break;
            }
        }
        return output.ToArray();
    }

    private static ArchiveAssessment Assess(byte[] archive) => Assess(archive, Tar);
    private static ArchiveAssessment Assess(byte[] archive, ArchiveWriteProfile profile)
    {
        var client = new ArchiveAssessmentClient((nonce, _) => new InProcessWorker(nonce, verification: false, ArchiveWorkerProtocol.SecretVersion),
            Queue, ArchiveWorkerProtocol.SecretVersion);
        return client.AssessAsync(new(profile, archive.Length, Sha(archive)), () => new MemoryStream(archive, false), CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    internal static ArchiveRetainedBinding CabBinding()
    {
        var held = new CabHeld(Cabinet);
        return new(held, held.Observe(CancellationToken.None));
    }

    private sealed class CabHeld(byte[] bytes) : IArchiveRetainedFile
    {
        private readonly ArchiveFileObservation observation = new(new("cab-worker-seed", bytes.Length, Sha(bytes)),
            "parent", "cabinet.cab", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier), null, null);
        public string ObjectIdentity => "cab-worker-seed";
        public ArchiveFileObservation Observe(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return observation; }
        public void Review(ArchiveFileObservation expected, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (!observation.Matches(expected)) throw new IOException("Changed CAB source."); }
        public Stream OpenReadView(ArchiveFileObservation expected, CancellationToken ct)
        { Review(expected, ct); return new MemoryStream(bytes, false); }
    }
}

/// <summary>The real worker role (assessment, fresh verification or transform) on a thread, connected by in-memory pipes.</summary>
sealed class InProcessWorker : IArchiveWorkerProcess
{
    private readonly Task<int> run;
    public Stream Input { get; }
    public Stream Output { get; }
    public InProcessWorker(Guid nonce, bool verification, ushort version)
        : this(nonce, version, verification ? ArchiveAssessmentWorker.RunVerificationAfterIsolation : ArchiveAssessmentWorker.RunAfterIsolation) { }
    internal static InProcessWorker Transform(Guid nonce, ushort version) => new(nonce, version, ArchiveTransformWorker.RunAfterIsolation);
    private InProcessWorker(Guid nonce, ushort version, Func<Stream, Stream, Guid, CancellationToken, ushort, int> role)
    {
        var toWorker = new Pipe(); var fromWorker = new Pipe();
        Input = toWorker.Writer.AsStream(); Output = fromWorker.Reader.AsStream();
        Stream workerInput = toWorker.Reader.AsStream(), workerOutput = fromWorker.Writer.AsStream();
        // Each role gets its own thread, as each real role gets its own process: the large LZMA match-finder tables its
        // encoders return to the shared array pool stay in that thread's cache and are released when the thread ends,
        // instead of accumulating in thread-pool threads across thousands of in-process conversations.
        run = Task.Factory.StartNew(() =>
        {
            try { return role(workerInput, workerOutput, nonce, CancellationToken.None, version); }
            finally { workerOutput.Dispose(); workerInput.Dispose(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    public bool HasExited => run.IsCompleted;
    public uint ExitCode => run.IsCompletedSuccessfully ? unchecked((uint)run.Result) : 70u;
    public TimeSpan TotalProcessorTime => TimeSpan.Zero;
    public bool ErrorLimitExceeded => false;
    public void Kill() { Input.Dispose(); }
    public async ValueTask DisposeAsync()
    {
        Input.Dispose();
        try { await run.ConfigureAwait(false); } catch { /* The role's own failure is observed through ExitCode. */ }
        Output.Dispose();
    }
}

/// <summary>A worker whose complete output is a fixed script; everything the parent sends is discarded.</summary>
sealed class ScriptedWorker(byte[] output) : IArchiveWorkerProcess
{
    public Stream Input { get; } = Stream.Null;
    public Stream Output { get; } = new MemoryStream(output, writable: false);
    public bool HasExited => true;
    public uint ExitCode => 0;
    public TimeSpan TotalProcessorTime => TimeSpan.Zero;
    public bool ErrorLimitExceeded => false;
    public void Kill() { }
    public ValueTask DisposeAsync() => default;
}

/// <summary>
/// FZ08: hostile worker output against the real parent assessment and fresh-verification conversations.
/// Input: [mode][role][frames…]. mode bit0 = start with the raw script (no correct hello), bit1 = append the remainder
/// unframed, bit2 = protocol 1 instead of 2. Bit4 marks the deterministic alien-witness seeds; mutations of that bit
/// do not imply that a complete witness record reached the parent. Frame spec: [kind][length u16 LE][payload], encoded with the real framer
/// (correct header, nonce and sequence) so mutations reach the record and catalog logic behind the framing checks.
/// Mode bit6 on a CAB assessment splits the real worker's complete folder-witness record at two fuzz-selected offsets.
/// </summary>
static class WorkerFrames
{
    private static readonly Lazy<byte[]> CabAssessmentScript = new(() => CabSeed(0)[2..]);

    internal static bool Exercise(ReadOnlySpan<byte> data, bool expectAlienWitness = false)
    {
        if (data.Length < 2) return false;
        byte mode = data[0]; int role = data[1] % 2; byte[] script = data[2..].ToArray();
        bool cab = (mode & 8) != 0;
        // Keep the worker's real CAB response intact while varying the three wire fragments of its folder-witness
        // record. Other seeds still mutate raw frame kinds, lengths and payloads, including malformed witness records.
        if (cab && role == 0 && (mode & 64) != 0) script = ChunkCabWitness(data[2..]);
        if ((mode & 32) != 0)
        {
            byte[] content = "schema-four"u8.ToArray();
            var input = new ArchiveTransformInput(1, content.Length, WorkerFixtures.Sha(content),
                ArchiveTimestamp.FromUnixSeconds(1700000700), dosAttributes: FuzzInputAttributes.FromByte(data[1]));
            var invocation = ArchiveTransformWire.Prepare(ArchiveTarTransformPlan.Create(WorkerFixtures.Tar, null,
                [input], [], [new("schema-four.bin", ArchiveMemberType.File, 1)], CancellationToken.None));
            FuzzInputAttributes.VerifySchema4(invocation);
        }
        ushort version = (mode & 4) != 0 ? ArchiveWorkerProtocol.Version : ArchiveWorkerProtocol.SecretVersion;
        byte[] source = cab ? WorkerFixtures.Cabinet : WorkerFixtures.Archives[data[1] / 2 % WorkerFixtures.Archives.Length];
        IArchiveWorkerProcess Launch(Guid nonce, TimeSpan cpu) => new ScriptedWorker(Encode(nonce, version, mode, role == 1, script));
        try
        {
            if (role == 0)
            {
                var result = new ArchiveAssessmentClient(Launch, WorkerFixtures.Queue, version)
                    .AssessAsync(new(cab ? WorkerFixtures.Cab : WorkerFixtures.Tar, source.Length, WorkerFixtures.Sha(source)),
                        () => new MemoryStream(source, false), CancellationToken.None)
                    .GetAwaiter().GetResult();
                // A parent may accept a worker's claims only for the exact request it sent.
                if (result.SourceLength != source.Length || result.SourceSha256 != WorkerFixtures.Sha(source) ||
                    result.Manifest.Profile.Format != (cab ? ArchiveWriteFormat.Cab : ArchiveWriteFormat.Tar) ||
                    cab && (result.FolderWitnesses is null || result.FolderWitnesses.Count != WorkerFixtures.CabAssessment().FolderWitnesses!.Count))
                    throw new InvalidOperationException("FZ08 oracle: an assessment receipt was accepted for another request.");
                if (cab)
                {
                    var sent = ScriptWitnesses(script, result.FolderWitnesses!.Count);
                    if (sent is null || !sent.SequenceEqual(result.FolderWitnesses))
                        throw new InvalidOperationException("FZ08 oracle: the CAB witness record changed in the parent.");
                    Stats.MarkReach("record-kind-9");
                }
                if (expectAlienWitness)
                    throw new InvalidOperationException("FZ08 oracle: a TAR assessment accepted a CAB witness record.");
                return true;
            }
            int index = cab ? -1 : Array.IndexOf(WorkerFixtures.Archives, source);
            var assessment = cab ? WorkerFixtures.CabAssessment() : WorkerFixtures.Assessment(index);
            var binding = cab ? WorkerFixtures.CabBinding() : null;
            var verified = new ArchiveVerificationClient(Launch, WorkerFixtures.Queue, version)
                .VerifyAsync(WorkerFixtures.Version(source), assessment.Manifest, () => new MemoryStream(source, false), CancellationToken.None,
                    requiredWitnesses: cab ? assessment.FolderWitnesses!.Select((witness, folder) => (folder, witness.Sha256)).ToArray() : null,
                    encodedFolders: cab ? [] : null,
                    cabProof: cab ? ArchiveCabVerificationProof.ForSnapshot(binding!) : null)
                .GetAwaiter().GetResult();
            if (verified.ManifestDigest != assessment.Manifest.Digest)
                throw new InvalidOperationException("FZ08 oracle: a verification receipt was accepted for another manifest.");
            if (expectAlienWitness)
                throw new InvalidOperationException("FZ08 oracle: a TAR verification accepted a CAB witness record.");
            return true;
        }
        catch (ArchiveWriteException error)
        {
            if (expectAlienWitness && error.Reason != ArchiveWriteReason.ProtocolViolation)
                throw new InvalidOperationException("FZ08 oracle: a CAB witness record in a TAR transcript had another refusal.", error);
            return false;
        }
    }

    private static IReadOnlyList<ArchiveCabFolderWitness>? ScriptWitnesses(byte[] script, int count)
    {
        byte[]? record = null;
        int copied = 0;
        for (int at = 0; at + 3 <= script.Length;)
        {
            var kind = (ArchiveWorkerMessage)script[at];
            int size = BinaryPrimitives.ReadUInt16LittleEndian(script.AsSpan(at + 1));
            at += 3;
            if (size > script.Length - at) return null;
            var fragment = script.AsSpan(at, size); at += size;
            if (kind != ArchiveWorkerMessage.Control || fragment.Length < 10 ||
                fragment[0] != (byte)ArchiveControlRecord.FolderWitnesses) continue;
            int total = BinaryPrimitives.ReadInt32LittleEndian(fragment[1..]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(fragment[5..]);
            if (total is <= 0 or > 65536 || offset < 0 || fragment.Length - 9 > total - offset) return null;
            if (offset == 0) { record = new byte[total]; copied = 0; }
            if (record is null || total != record.Length || offset != copied) return null;
            fragment[9..].CopyTo(record.AsSpan(copied)); copied += fragment.Length - 9;
            if (copied == total)
            {
                try { return ArchiveAssessmentWire.ReadFolderWitnesses(record, count); }
                catch (ArchiveWriteException) { return null; }
            }
        }
        return null;
    }

    private static byte[] ChunkCabWitness(ReadOnlySpan<byte> choices)
    {
        byte[] script = CabAssessmentScript.Value;
        for (int at = 0; at + 3 <= script.Length;)
        {
            int start = at;
            byte kind = script[at];
            int length = BinaryPrimitives.ReadUInt16LittleEndian(script.AsSpan(at + 1));
            at += 3;
            if (length > script.Length - at) break;
            ReadOnlySpan<byte> frame = script.AsSpan(at, length);
            at += length;
            if (kind != (byte)ArchiveWorkerMessage.Control || frame.Length < 12 ||
                frame[0] != (byte)ArchiveControlRecord.FolderWitnesses) continue;
            int total = BinaryPrimitives.ReadInt32LittleEndian(frame[1..]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(frame[5..]);
            if (offset != 0 || total != frame.Length - 9) break;

            int first = 1 + (choices.Length > 0 ? choices[0] : 0) % (total - 2);
            int second = first + 1 + (choices.Length > 1 ? choices[1] : 0) % (total - first - 1);
            using var output = new MemoryStream();
            output.Write(script.AsSpan(0, start));
            byte[] record = frame[9..].ToArray();
            WriteChunk(0, first);
            WriteChunk(first, second - first);
            WriteChunk(second, total - second);
            output.Write(script.AsSpan(at));
            return output.ToArray();

            void WriteChunk(int position, int count)
            {
                Span<byte> header = stackalloc byte[3];
                header[0] = (byte)ArchiveWorkerMessage.Control;
                BinaryPrimitives.WriteUInt16LittleEndian(header[1..], checked((ushort)(9 + count)));
                output.Write(header);
                Span<byte> prefix = stackalloc byte[9];
                prefix[0] = (byte)ArchiveControlRecord.FolderWitnesses;
                BinaryPrimitives.WriteInt32LittleEndian(prefix[1..], total);
                BinaryPrimitives.WriteInt32LittleEndian(prefix[5..], position);
                output.Write(prefix);
                output.Write(record.AsSpan(position, count));
            }
        }
        throw new InvalidOperationException("The recorded CAB response lost its complete folder-witness frame.");
    }

    internal static byte[] Encode(Guid nonce, ushort version, byte mode, bool verification, byte[] script)
    {
        using var output = new MemoryStream();
        if ((mode & 1) != 0) { output.Write(script); return output.ToArray(); }
        var framer = new ArchiveWorkerProtocol(nonce, ArchiveWritePolicy.MaxWorkerWireBytes, version);
        framer.Write(output, ArchiveWorkerMessage.Hello, ArchiveAssessmentWire.HelloFor(verification, version));
        int offset = 0;
        while (offset + 3 <= script.Length)
        {
            var kind = (ArchiveWorkerMessage)script[offset]; int length = BinaryPrimitives.ReadUInt16LittleEndian(script.AsSpan(offset + 1));
            offset += 3; length = Math.Min(length, script.Length - offset);
            try { framer.Write(output, kind, script.AsSpan(offset, length)); }
            catch (ArchiveWriteException) { break; } // The real framer refuses this frame; stop the script here.
            offset += length;
        }
        if ((mode & 2) != 0 && offset < script.Length) output.Write(script.AsSpan(offset));
        return output.ToArray();
    }

    /// <summary>Real worker transcripts for the seed corpus: the frames a correct worker sends for each fixture and role.</summary>
    internal static IEnumerable<(string Name, byte[] Seed)> Seeds()
    {
        for (int index = 0; index < WorkerFixtures.Archives.Length; index++)
            for (int role = 0; role < 2; role++)
            {
                byte[] source = WorkerFixtures.Archives[index]; List<(ArchiveWorkerMessage Kind, byte[] Payload)> frames = [];
                IArchiveWorkerProcess Launch(Guid nonce, TimeSpan cpu) => new RecordingWorker(new InProcessWorker(nonce, role == 1, ArchiveWorkerProtocol.SecretVersion), nonce, frames);
                if (role == 0)
                    new ArchiveAssessmentClient(Launch, WorkerFixtures.Queue, ArchiveWorkerProtocol.SecretVersion)
                        .AssessAsync(new(WorkerFixtures.Tar, source.Length, WorkerFixtures.Sha(source)), () => new MemoryStream(source, false), CancellationToken.None).GetAwaiter().GetResult();
                else
                    new ArchiveVerificationClient(Launch, WorkerFixtures.Queue, ArchiveWorkerProtocol.SecretVersion)
                        .VerifyAsync(WorkerFixtures.Version(source), WorkerFixtures.Manifest(index), () => new MemoryStream(source, false), CancellationToken.None).GetAwaiter().GetResult();
                using var seed = new MemoryStream(); seed.WriteByte(0); seed.WriteByte((byte)(index * 2 + role));
                Span<byte> length = stackalloc byte[2];
                foreach (var (kind, payload) in frames.Skip(1)) // The encoder supplies the hello.
                {
                    if (payload.Length > ushort.MaxValue) break;
                    seed.WriteByte((byte)kind); BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)payload.Length);
                    seed.Write(length); seed.Write(payload);
                }
                yield return ($"worker-{(role == 0 ? "assess" : "verify")}-{index}.bin", seed.ToArray());
                if (index == 1 && role == 0)
                {
                    byte[] schema = seed.ToArray(); schema[0] = 32;
                    yield return ("worker-schema4-attributes.bin", schema);
                }
                if (index == 0)
                {
                    byte[] witness = ArchiveAssessmentWire.FolderWitnesses(WorkerFixtures.CabAssessment().FolderWitnesses!);
                    byte[] record = new byte[9 + witness.Length];
                    record[0] = (byte)ArchiveControlRecord.FolderWitnesses;
                    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(1), witness.Length);
                    witness.CopyTo(record.AsSpan(9));
                    using var alien = new MemoryStream();
                    alien.WriteByte(16); alien.WriteByte((byte)role);
                    foreach (var (kind, payload) in frames.Skip(1))
                    {
                        if (kind == ArchiveWorkerMessage.Completed)
                            WriteFrame(alien, ArchiveWorkerMessage.Control, record);
                        WriteFrame(alien, kind, payload);
                    }
                    byte[] alienSeed = alien.ToArray();
                    _ = Exercise(alienSeed, expectAlienWitness: true);
                    yield return ($"worker-tar-alien-witness-{role}.bin", alienSeed);
                }
            }
        for (int role = 0; role < 2; role++)
        {
            yield return ($"worker-cab-{(role == 0 ? "assess" : "verify")}.bin", CabSeed(role));
            if (role == 0)
            {
                yield return ("worker-cab-witness-chunks-a.bin", [72, 0, 1, 1]);
                yield return ("worker-cab-witness-chunks-b.bin", [72, 0, 73, 91]);
            }
        }

        static void WriteFrame(Stream output, ArchiveWorkerMessage kind, byte[] payload)
        {
            if (payload.Length > ushort.MaxValue) throw new InvalidOperationException("Worker seed frame exceeded its bound.");
            output.WriteByte((byte)kind);
            Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)payload.Length);
            output.Write(length); output.Write(payload);
        }
    }

    private static byte[] CabSeed(int role)
    {
        byte[] source = WorkerFixtures.Cabinet;
        List<(ArchiveWorkerMessage Kind, byte[] Payload)> frames = [];
        IArchiveWorkerProcess Launch(Guid nonce, TimeSpan cpu) =>
            new RecordingWorker(new InProcessWorker(nonce, role == 1, ArchiveWorkerProtocol.SecretVersion), nonce, frames);
        if (role == 0)
            new ArchiveAssessmentClient(Launch, WorkerFixtures.Queue, ArchiveWorkerProtocol.SecretVersion)
                .AssessAsync(new(WorkerFixtures.Cab, source.Length, WorkerFixtures.Sha(source)),
                    () => new MemoryStream(source, false), CancellationToken.None).GetAwaiter().GetResult();
        else
        {
            var assessment = WorkerFixtures.CabAssessment();
            new ArchiveVerificationClient(Launch, WorkerFixtures.Queue, ArchiveWorkerProtocol.SecretVersion)
                .VerifyAsync(WorkerFixtures.Version(source), assessment.Manifest,
                    () => new MemoryStream(source, false), CancellationToken.None,
                    requiredWitnesses: assessment.FolderWitnesses!.Select((witness, folder) => (folder, witness.Sha256)).ToArray(),
                    encodedFolders: [], cabProof: ArchiveCabVerificationProof.ForSnapshot(WorkerFixtures.CabBinding()))
                .GetAwaiter().GetResult();
        }
        using var seed = new MemoryStream(); seed.WriteByte(8); seed.WriteByte((byte)role);
        Span<byte> length = stackalloc byte[2];
        foreach (var (kind, payload) in frames.Skip(1))
        {
            if (payload.Length > ushort.MaxValue) throw new InvalidOperationException("Worker seed frame exceeded its bound.");
            seed.WriteByte((byte)kind);
            BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)payload.Length);
            seed.Write(length); seed.Write(payload);
        }
        return seed.ToArray();
    }

    private sealed class RecordingWorker(InProcessWorker inner, Guid nonce, List<(ArchiveWorkerMessage, byte[])> frames) : IArchiveWorkerProcess
    {
        public Stream Input => inner.Input;
        public Stream Output { get; } = new Tap(inner.Output, nonce, frames);
        public bool HasExited => inner.HasExited;
        public uint ExitCode => inner.ExitCode;
        public TimeSpan TotalProcessorTime => inner.TotalProcessorTime;
        public bool ErrorLimitExceeded => inner.ErrorLimitExceeded;
        public void Kill() => inner.Kill();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Passes the worker's bytes through and parses a copy with a separate real reader to record each frame.</summary>
    private sealed class Tap(Stream inner, Guid nonce, List<(ArchiveWorkerMessage, byte[])> frames) : Stream
    {
        private readonly MemoryStream copy = new(); private readonly ArchiveWorkerProtocol reader = new(nonce, ArchiveWritePolicy.MaxWorkerWireBytes, ArchiveWorkerProtocol.SecretVersion);
        private long parsed;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer); copy.Write(buffer[..read]);
            Span<byte> header = stackalloc byte[ArchiveWorkerProtocol.HeaderBytes];
            while (true)
            {
                copy.Position = parsed;
                if (copy.Length - parsed < ArchiveWorkerProtocol.HeaderBytes) break;
                copy.ReadExactly(header);
                long length = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
                if (copy.Length - parsed < ArchiveWorkerProtocol.HeaderBytes + length) break;
                copy.Position = parsed; var frame = reader.Read(copy); frames.Add((frame.Kind, frame.Payload.ToArray()));
                parsed = copy.Position;
            }
            copy.Position = copy.Length; return read;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>
/// FZ07: hostile staged output against the real fresh verifier and its expected manifest. Input: [expectation][stage bytes].
/// Oracle: whatever the verifier accepts, an independent decoder (System.Formats.Tar) must read as exactly the expected
/// members, types, lengths and contents. A self-consistent checksum or our own writer's provenance never suffices.
/// </summary>
static class VerifyOutput
{
    internal static bool Exercise(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1) return false;
        int index = data[0] % WorkerFixtures.Archives.Length; byte[] stage = data[1..].ToArray(); var expected = WorkerFixtures.Manifest(index);
        try
        {
            new ArchiveVerificationClient((nonce, _) => new InProcessWorker(nonce, verification: true, ArchiveWorkerProtocol.SecretVersion),
                    WorkerFixtures.Queue, ArchiveWorkerProtocol.SecretVersion)
                .VerifyAsync(WorkerFixtures.Version(stage), expected, () => new MemoryStream(stage, false), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (ArchiveWriteException) { return false; }
        Independent(stage, index);
        return true;
    }

    private static readonly List<Member>?[] Baselines = new List<Member>?[WorkerFixtures.Archives.Length];
    internal readonly record struct Member(string Name, TarEntryType Type, long Length, string Sha, UnixFileMode Mode, int Uid, int Gid,
        string User, string Group, DateTimeOffset Modified);

    // The independent decoding of the accepted stage must equal the independent decoding of the unmutated fixture: names,
    // types, lengths, contents and every metadata field the TAR manifest binds (mode, owner IDs and names, time).
    private static void Independent(byte[] stage, int index)
    {
        var baseline = Baselines[index] ??= Decode(WorkerFixtures.Archives[index]);
        List<Member> actual;
        try { actual = Decode(stage); }
        catch (Exception error) when (error is InvalidDataException or FormatException or EndOfStreamException or ArgumentException or OverflowException)
        { throw new InvalidOperationException("FZ07 oracle: the fresh verifier accepted output an independent TAR decoder rejects.", error); }
        if (!actual.SequenceEqual(baseline))
            throw new InvalidOperationException("FZ07 oracle: the fresh verifier accepted output whose independent members or metadata differ from the expectation.");
    }

    internal static List<Member> Decode(byte[] archive)
    {
        var members = new List<Member>();
        using var reader = new TarReader(new MemoryStream(archive, false));
        while (reader.GetNextEntry(copyData: true) is { } entry)
        {
            if (members.Count > 4096) throw new InvalidOperationException("FZ07 oracle: verified output has more members than any expectation.");
            byte[] bytes = entry.DataStream is null ? [] : ReadAll(entry.DataStream);
            string user = entry is PosixTarEntry posix ? posix.UserName : "", group = entry is PosixTarEntry posixGroup ? posixGroup.GroupName : "";
            members.Add(new(entry.Name.TrimEnd('/'), entry.EntryType == TarEntryType.V7RegularFile ? TarEntryType.RegularFile : entry.EntryType,
                bytes.Length, WorkerFixtures.Sha(bytes), entry.Mode, entry.Uid, entry.Gid, user, group, entry.ModificationTime));
        }
        return members;
    }

    private static byte[] ReadAll(Stream stream) { using var copy = new MemoryStream(); stream.CopyTo(copy); return copy.ToArray(); }
}
