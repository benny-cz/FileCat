using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FileCat.Core.Archives;

// Test-only AW2 task 5 target: the worker ZIP profile through the real plan, the real transform and assessment worker roles
// (in-process) and the real fresh verifier, with the runtime's ZipArchive as the independent oracle.

/// <summary>
/// Input: [level][mode][rest].
/// Mode 0 (FZ05): [count][name, payload]… become a new ZIP; the fresh verifier accepts it and the runtime reads every payload.
/// Mode 1 (FZ06): [count][name, payload]… make a source with the runtime's writer, which is assessed by the real worker; then
///   [shape][payload] deletes, renames, replaces or adds one member (or attempts a forbidden change that must be refused), and
///   the runtime reads exactly the expected members.
/// Mode 2 (FZ07): [payload][position, xor…] mutates a valid stage; whatever the fresh verifier accepts reads as the payload.
/// Mode 3 (assessment): [bytes] are assessed as a ZIP: a typed refusal, or members whose order, names, lengths and SHA-256 equal
///   the runtime's reading of the same bytes.
/// In modes 0 to 2 the one stage the fresh verifier may refuse is a ZIP whose member content forms a second possible end
/// record (<see cref="RebuildAndVerify"/>); that refusal is the profile's rule, and the input counts as refused.
/// </summary>
static class ZipArchives
{
    private const ushort Version = ArchiveWorkerProtocol.SecretVersion;

    internal static bool Exercise(ReadOnlySpan<byte> data)
    {
        var reader = new FuzzReader(data);
        var profile = new ArchiveWriteProfile(ArchiveWriteFormat.Zip, compressionLevel: reader.Byte() % 4);
        int mode = reader.Byte() % 4;
        try
        {
            switch (mode)
            {
                case 0:
                {
                    var members = Members(ref reader, 8);
                    var inputs = members.Select((m, i) => Input(m.Payload, i + 1)).ToArray();
                    var plan = ArchiveZipTransformPlan.Create(profile, null, inputs, [],
                        members.Select((m, i) => new ArchiveTransformAddition(m.Name, ArchiveMemberType.File, i + 1)).ToArray(), CancellationToken.None);
                    byte[]? stage = RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None), WriterRun.Throwing,
                        id => new MemoryStream(members[id - 1].Payload, false));
                    if (stage is null) return false;
                    Same(members.Select(m => (m.Name, m.Payload)).ToArray(), Read(stage), "created ZIP");
                    return true;
                }
                case 1:
                {
                    var members = Members(ref reader, 6); byte shape = reader.Byte(); byte[] payload = reader.Bytes(reader.UInt16() % 4097);
                    if (members.Length == 0) return false;
                    byte[] original = Runtime(members);
                    var source = Assess(profile, original);
                    var target = members[shape / 8 % members.Length];
                    var key = new ArchiveMemberKey(source.CatalogRevision, target.Name, ArchiveMemberType.File,
                        members.Take(Array.IndexOf(members, target)).Count(m => m.Name == target.Name));
                    var input = Input(payload, 1);
                    var expected = members.Select(m => (m.Name, m.Payload)).ToList(); int index = Array.IndexOf(members, target);
                    ArchiveZipTransformPlan plan;
                    try
                    {
                        switch (shape % 8)
                        {
                            case 0: plan = ArchiveZipTransformPlan.Create(profile, source, [], [new(ArchiveChangeKind.Delete, key)], [], CancellationToken.None); expected.RemoveAt(index); break;
                            case 1: plan = ArchiveZipTransformPlan.Create(profile, source, [], [new(ArchiveChangeKind.Rename, key, "renamed/" + target.Name)], [], CancellationToken.None);
                                expected[index] = ("renamed/" + target.Name, target.Payload); break;
                            case 2: plan = ArchiveZipTransformPlan.Create(profile, source, [input], [new(ArchiveChangeKind.Replace, key, inputId: 1)], [], CancellationToken.None);
                                expected[index] = (target.Name, payload); break;
                            case 3: plan = ArchiveZipTransformPlan.Create(profile, source, [input], [], [new("added/payload", ArchiveMemberType.File, 1)], CancellationToken.None);
                                expected.Add(("added/payload", payload)); break;
                            // Stale revisions, unknown occurrences and unused grants are refused before any worker exists.
                            case 4: plan = ArchiveZipTransformPlan.Create(profile, source, [], [new(ArchiveChangeKind.Delete,
                                new ArchiveMemberKey(WorkerFixtures.Sha(payload), target.Name, ArchiveMemberType.File, key.Occurrence))], [], CancellationToken.None); break;
                            case 5: plan = ArchiveZipTransformPlan.Create(profile, source, [], [new(ArchiveChangeKind.Delete, new ArchiveMemberKey(key.CatalogRevision, key.RawPath, key.Type, key.Occurrence + 64))], [], CancellationToken.None); break;
                            case 6: plan = ArchiveZipTransformPlan.Create(profile, source, [input], [], [], CancellationToken.None); break;
                            default: plan = ArchiveZipTransformPlan.Create(profile, source, [], [new(ArchiveChangeKind.Rename, key, "../" + target.Name)], [], CancellationToken.None); break;
                        }
                    }
                    catch (ArchiveWriteException) { return false; }
                    if (shape % 8 >= 4) throw new InvalidOperationException("ZIP oracle: a stale, unknown, unused or unsafe change was planned.");
                    byte[]? stage = RebuildAndVerify(ArchiveTransformWire.Prepare(plan, CancellationToken.None), () => new MemoryStream(original, false),
                        _ => new MemoryStream(payload, false));
                    if (stage is null) return false;
                    Same(expected.ToArray(), Read(stage), "updated ZIP");
                    return true;
                }
                case 2:
                {
                    byte[] payload = reader.Bytes(reader.UInt16() % 8193);
                    var plan = ArchiveZipTransformPlan.Create(profile, null, [Input(payload, 1)], [], [new("payload", ArchiveMemberType.File, 1)], CancellationToken.None);
                    var invocation = ArchiveTransformWire.Prepare(plan, CancellationToken.None);
                    byte[]? mutated = RebuildAndVerify(invocation, WriterRun.Throwing, _ => new MemoryStream(payload, false)); int changes = 0;
                    if (mutated is null) return false;
                    while (!reader.End && changes++ < 8)
                    {
                        int position = reader.UInt16(); byte value = reader.Byte();
                        if (position % 4096 == 4095) { Array.Resize(ref mutated, Math.Max(0, mutated.Length - 1 - value % 16)); continue; }
                        if (position % 4096 == 4094) { mutated = [.. mutated, value]; continue; }
                        if (mutated.Length != 0) mutated[position % mutated.Length] ^= value == 0 ? (byte)1 : value;
                    }
                    try
                    {
                        new ArchiveVerificationClient((nonce, _) => new InProcessWorker(nonce, verification: true, Version), WorkerFixtures.Queue, Version)
                            .VerifyAsync(WorkerFixtures.Version(mutated), invocation.Expected, () => new MemoryStream(mutated, false), CancellationToken.None)
                            .GetAwaiter().GetResult();
                    }
                    catch (ArchiveWriteException) { return false; }
                    Same([("payload", payload)], Read(mutated), "verified mutated ZIP");
                    return true;
                }
                default:
                {
                    byte[] bytes = reader.Bytes(1 << 20);
                    var assessed = Assess(profile, bytes);
                    var expected = assessed.Manifest.Members.Select(m => (m.Name, m.Length, m.Sha256)).ToArray();
                    (string, long, string)[] actual;
                    try
                    {
                        using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
                        actual = archive.Entries.Select(e => { byte[] content = Content(e); return (e.FullName, (long)content.Length, WorkerFixtures.Sha(content)); }).ToArray();
                    }
                    catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException)
                    { throw new InvalidOperationException("ZIP oracle: the runtime's reader rejects an admitted ZIP.", error); }
                    if (!expected.SequenceEqual(actual)) throw new InvalidOperationException("ZIP oracle: the admitted members differ from the runtime's reading.");
                    return true;
                }
            }
        }
        catch (ArgumentException) { return false; } // Request constructors validate their own arguments.
    }

    private sealed record Member(string Name, byte[] Payload);

    /// <summary>
    /// The writer oracle of <see cref="WriterRun.RebuildAndVerify"/> for a ZIP, with the profile's one intended refusal: a stage
    /// in which a member's content forms a second possible end record. Stored bytes can hold an end record whose comment length,
    /// read across the writer's own data descriptor and central directory, reaches the physical end; readers could then
    /// disagree about the archive, so fresh verification refuses it and FileCat publishes nothing (ZIP worker profile,
    /// framing; fuzz finding of 4 December 2026). The profile leaves the writer no layout to avoid it (no padding extra fields;
    /// the archive comment is the user's), and that content is only ever crafted. Such a refusal returns null, but only when
    /// <see cref="EndRecordCandidates"/>, which shares no code with the product's catalog, finds the second end record; every
    /// other refusal of a completed stage is still the writer oracle's failure.
    /// </summary>
    private static byte[]? RebuildAndVerify(ArchiveTransformInvocation invocation, Func<Stream> original, Func<int, Stream> input)
    {
        using var stage = new MemoryStream();
        using (var target = new WriterRun.NonClosing(stage))
            new ArchiveTransformClient((nonce, _) => InProcessWorker.Transform(nonce, Version), WorkerFixtures.Queue, Version)
                .RebuildAsync(invocation, target, original, input, CancellationToken.None).GetAwaiter().GetResult();
        byte[] bytes = stage.ToArray();
        try
        {
            var verified = new ArchiveVerificationClient((nonce, _) => new InProcessWorker(nonce, verification: true, Version), WorkerFixtures.Queue, Version)
                .VerifyAsync(WorkerFixtures.Version(bytes), invocation.Expected, () => new MemoryStream(bytes, false), CancellationToken.None)
                .GetAwaiter().GetResult();
            if (verified.ManifestDigest != invocation.Expected.Digest) throw new InvalidOperationException("Writer oracle: verification returned another manifest.");
        }
        // No reach counter: the campaign verifier admits only each family's listed counters, and the zip family has none.
        catch (ArchiveWriteException error) when (error.Reason == ArchiveWriteReason.UnsupportedFeature && EndRecordCandidates(bytes) >= 2)
        { return null; }
        catch (ArchiveWriteException error)
        { throw new InvalidOperationException("Writer oracle: the fresh verifier rejected a stage the real writer completed: " + error.Reason, error); }
        return bytes;
    }

    /// <summary>
    /// The end records a reader searching back from the physical end could take: an end signature, within the 65,535-byte
    /// comment range, whose comment length reaches the end exactly. Counted from the raw bytes, independently of the strict catalog.
    /// </summary>
    internal static int EndRecordCandidates(byte[] zip)
    {
        int count = 0;
        for (int at = zip.Length - 22; at >= 0 && at >= zip.Length - 22 - ushort.MaxValue; at--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(at)) == 0x06054b50 &&
                BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 20)) == zip.Length - at - 22)
                count++;
        return count;
    }

    private static Member[] Members(ref FuzzReader reader, int maximum)
    {
        int count = reader.Byte() % (maximum + 1); var result = new Member[count];
        for (int i = 0; i < count; i++)
        {
            // Mostly valid relative names: a short stem from the fuzz bytes, kept printable, with a fixed folder sometimes.
            string stem = new(reader.Text(24).Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or 'é' or '暗').ToArray());
            string name = (i % 3 == 2 ? "folder/" : "") + (stem.Length == 0 ? "member" + i : stem) + ".bin";
            result[i] = new(name, reader.Bytes(reader.UInt16() % 2049));
        }
        return result;
    }

    private static ArchiveTransformInput Input(byte[] payload, int id) =>
        new(id, payload.Length, WorkerFixtures.Sha(payload), ArchiveTimestamp.FromUnixSeconds(1700000000), 0x1a4,
            localOffsetMinutes: 60, dosAttributes: FuzzInputAttributes.FromPayload(payload));

    private static byte[] Runtime(Member[] members)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var member in members)
            {
                var entry = archive.CreateEntry(member.Name, member.Payload.Length % 2 == 0 ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2021, 6, 7, 8, 9, 10, TimeSpan.Zero);
                using var output = entry.Open(); output.Write(member.Payload);
            }
        return stream.ToArray();
    }

    private static ArchiveAssessment Assess(ArchiveWriteProfile profile, byte[] bytes) =>
        new ArchiveAssessmentClient((nonce, _) => new InProcessWorker(nonce, verification: false, Version), WorkerFixtures.Queue, Version)
            .AssessAsync(new(profile, bytes.Length, WorkerFixtures.Sha(bytes)), () => new MemoryStream(bytes, false), CancellationToken.None)
            .GetAwaiter().GetResult();

    private static (string Name, byte[] Payload)[] Read(byte[] zip)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
            return archive.Entries.Select(e => (e.FullName, Content(e))).ToArray();
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException)
        { throw new InvalidOperationException("ZIP oracle: the runtime's reader rejects a verified ZIP.", error); }
    }

    private static byte[] Content(ZipArchiveEntry entry)
    { using var stream = entry.Open(); using var copy = new MemoryStream(); stream.CopyTo(copy); return copy.ToArray(); }

    private static void Same((string Name, byte[] Payload)[] expected, (string Name, byte[] Payload)[] actual, string what)
    {
        if (expected.Length != actual.Length || expected.Zip(actual).Any(p => p.First.Name != p.Second.Name || !p.First.Payload.AsSpan().SequenceEqual(p.Second.Payload)))
            throw new InvalidOperationException("ZIP oracle: the " + what + " reads as other members or bytes.");
    }

    /// <summary>One valid request per mode, plus the runtime's and an Info-ZIP-style archive for assessment.</summary>
    internal static IEnumerable<(string Name, byte[] Seed)> Seeds()
    {
        byte[] text = "a ZIP payload, a ZIP payload, a ZIP payload"u8.ToArray();
        static byte[] Entry(string name, byte[] payload) => [(byte)name.Length, .. Encoding.UTF8.GetBytes(name), (byte)payload.Length, (byte)(payload.Length >> 8), .. payload];
        yield return ("create.bin", [0, 0, 2, .. Entry("first", text), .. Entry("second", [])]);
        yield return ("create-store.bin", [3, 0, 1, .. Entry("stored", text)]);
        for (byte shape = 0; shape < 8; shape++)
            yield return ($"update-{shape}.bin", [0, 1, 3, .. Entry("one", text), .. Entry("two", [1, 2, 3]), .. Entry("three", text), shape, 4, 0, .. "four"u8]);
        yield return ("mutate.bin", [0, 2, (byte)text.Length, 0, .. text, 40, 0, 1]);
        using var runtime = new MemoryStream();
        using (var archive = new ZipArchive(runtime, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.Comment = "comment";
            var file = archive.CreateEntry("folder/a.txt");
            file.LastWriteTime = new DateTimeOffset(2021, 6, 7, 8, 9, 10, TimeSpan.Zero);
            using (var output = file.Open()) output.Write(text);
            archive.CreateEntry("folder/").LastWriteTime = file.LastWriteTime;
        }
        yield return ("assess-runtime.bin", [0, 3, .. runtime.ToArray()]);
    }
}
