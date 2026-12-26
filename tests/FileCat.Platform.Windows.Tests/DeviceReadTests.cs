using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Recovery;
using FileCat.Recovery;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// Reading drives for recovery (P10, ADR-08) without elevation: the helper's read protocol runs over a real named pipe
/// with a file standing in for the device, and the plan and disk checks run as they do for FileCat.
/// </summary>
public sealed class DeviceReadTests : IDisposable
{
    // Hosted ARM64 runners can pause the dedicated pipe-serving thread after the client closes.
    // Keep a finite exit bound and still require the server's exact close acknowledgement.
    private static readonly TimeSpan ServerExitTimeout = TimeSpan.FromSeconds(20);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filecat-device-tests", Guid.NewGuid().ToString("N")[..10]);

    public DeviceReadTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>A pipe session serving <paramref name="file"/> as a device with the given sector size, and FileCat's end of it.</summary>
    private static (PipeDeviceSource Client, Task<LocalizedText> Server) Session(string file, int sector)
    {
        string name = "FileCat-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None);
        // Serving is synchronous on its dedicated thread; an overlapped pipe would depend on pool callbacks.
        var serving = Task.Factory.StartNew(() =>
        {
            using (server)
            using (var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                server.WaitForConnection();
                return RawReadProtocol.Serve(server, handle, new FileInfo(file).Length, sector);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        client.Connect(5000);
        return (new PipeDeviceSource(client, "test drive"), serving);
    }

    [Fact]
    public async Task Reads_come_back_exact_at_any_offset_and_size_and_stop_at_the_end()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The read helper is part of FileCat for Windows.");
        var bytes = new byte[5 * 1024 * 1024 + 777];
        new Random(42).NextBytes(bytes);
        string file = Path.Combine(_dir, "device.bin");
        File.WriteAllBytes(file, bytes);
        var (source, server) = Session(file, 4096);
        using (source)
        {
            Assert.Equal(bytes.Length, source.Length);
            Assert.Equal(4096, source.SectorSize);
            foreach (var (offset, length) in new[] { (0L, 1), (1L, 511), (4095L, 2), (100_000L, 70_001), (0L, bytes.Length), (bytes.Length - 10L, 100) })
            {
                var buffer = new byte[length];
                int n = source.Read(offset, buffer);
                int expected = (int)Math.Min(length, bytes.Length - offset);
                Assert.Equal(expected, n);
                Assert.True(bytes.AsSpan((int)offset, expected).SequenceEqual(buffer.AsSpan(0, n)), $"{offset}+{length}");
            }
            Assert.Equal(0, source.Read(bytes.Length + 5L, new byte[10]));
        }
        Assert.Equal("FileCat closed the session.", await server.WaitAsync(ServerExitTimeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_disk_image_scans_through_the_helper_session_like_the_file_itself()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The read helper is part of FileCat for Windows.");
        string image = Path.Combine(_dir, "fat16.img");
        using (var input = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "fat16.img.gz")), CompressionMode.Decompress))
        using (var output = File.Create(image))
            input.CopyTo(output);
        var (source, server) = Session(image, 512);
        using (source)
        {
            var volume = Assert.Single(RecoveryScanner.Scan(source, TestContext.Current.CancellationToken));
            var report = volume.Root.Children.Single(c => c.Name == "docs").Children.Single(c => c.Name == "report.txt");
            Assert.Equal(RecoveryState.Recoverable, report.State);
            using var content = new RecoveryContent(new WindowSource(source, volume.Offset, volume.Length, "volume"), report);
            var data = new byte[report.Size];
            Assert.Equal(data.Length, content.Read(0, data));
            Assert.StartsWith("report.txt:00000000\n", System.Text.Encoding.UTF8.GetString(data), StringComparison.Ordinal);
        }
        Assert.Equal("FileCat closed the session.", await server.WaitAsync(ServerExitTimeout, TestContext.Current.CancellationToken));
    }

    /// <summary>TV-09: what the helper's pipe costs a scan and a whole-file read, compared with reading the image directly.</summary>
    [Fact]
    public async Task Reading_through_the_helper_costs_a_small_factor()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The read helper is part of FileCat for Windows.");
        string image = Path.Combine(_dir, "fat16.img");
        using (var input = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "fat16.img.gz")), CompressionMode.Decompress))
        using (var output = File.Create(image))
            input.CopyTo(output);
        // Whole known fixture bytes: a short or different answer must not make a performance control pass.
        var expected = new byte[70000];
        for (int offset = 0, line = 0; offset < expected.Length; line++)
        {
            byte[] part = Encoding.UTF8.GetBytes($"a.jpg:{line:D8}\n");
            int count = Math.Min(part.Length, expected.Length - offset);
            part.AsSpan(0, count).CopyTo(expected.AsSpan(offset)); offset += count;
        }
        TimeSpan Measure(IBlockSource source)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int round = 0; round < 5; round++)
            {
                var volume = RecoveryScanner.Scan(source, TestContext.Current.CancellationToken)[0];
                var photo = volume.Root.Children.Single(c => c.Name == "photos").Children.Single(c => c.Name == "a.jpg");
                using var content = new RecoveryContent(new WindowSource(source, volume.Offset, volume.Length, "volume"), photo);
                Assert.Equal(expected.Length, photo.Size);
                var buffer = new byte[photo.Size];
                Assert.Equal(buffer.Length, content.Read(0, buffer));
                Assert.Equal(expected, buffer);
            }
            return clock.Elapsed;
        }
        // Each path is warmed up (the first scan also compiles the code), then the best of three runs counts: a shared CI
        // machine can stall any single run for seconds.
        TimeSpan Best(IBlockSource source, string path)
        {
            var warmup = Measure(source);
            var samples = Enumerable.Range(0, 3).Select(_ => Measure(source)).ToArray();
            ThreadPool.GetAvailableThreads(out int workers, out int completionPorts);
            TestContext.Current.TestOutputHelper?.WriteLine("TV09_SAMPLES " + JsonSerializer.Serialize(new
            {
                path, WarmupTicks = warmup.Ticks, SampleTicks = samples.Select(s => s.Ticks),
                WholeFileBytes = expected.Length, WholeFileSHA256 = Convert.ToHexString(SHA256.HashData(expected)),
                AvailableWorkerThreads = workers, AvailableCompletionPorts = completionPorts,
            }));
            return samples.Min();
        }
        TimeSpan direct;
        using (var file = new ImageFileSource(image)) direct = Best(file, "direct");
        var (piped, server) = Session(image, 512);
        TimeSpan through;
        using (piped) through = Best(piped, "pipe");
        Assert.Equal("FileCat closed the session.", await server.WaitAsync(ServerExitTimeout, TestContext.Current.CancellationToken));
        TestContext.Current.TestOutputHelper?.WriteLine($"TV-09: five scans and reads: direct {direct.TotalMilliseconds:F0} ms, through the helper's pipe {through.TotalMilliseconds:F0} ms.");
        Assert.True(through < direct * 20 + TimeSpan.FromSeconds(2), $"The pipe costs too much: {through} against {direct}.");
    }

    /// <summary>
    /// A FileCat that runs as administrator reads a volume itself (the helper would ask for rights it has): read-only,
    /// with unaligned reads widened to whole sectors. Without those rights the volume is refused, and says why.
    /// </summary>
    [Fact]
    public void An_elevated_FileCat_reads_a_volume_itself()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Drives are read directly on Windows.");
        string root = Path.GetPathRoot(_dir)!;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                string unprivileged = DeviceTopology.VolumeDevice(root)!;
                var refused = Assert.Throws<UnauthorizedAccessException>(() => DirectDeviceSource.Open(unprivileged, "drive " + root));
                Assert.Contains("administrator", refused.Message, StringComparison.Ordinal);
                return;
            }
        }
        // Some systems refuse direct reads of their system volume for everyone; read one this computer allows.
        string device = RawReadableVolume.VolumeDevice();
        using var source = DirectDeviceSource.Open(device, "drive " + root);
        Assert.True(source.Length > 1024 * 1024);
        Assert.InRange(source.SectorSize, 512, 65536);
        // The volume's boot sector (NTFS, FAT, and exFAT all end it with 55 AA).
        var boot = new byte[512];
        Assert.Equal(512, source.Read(0, boot));
        Assert.Equal([0x55, 0xAA], boot[510..512]);
        // Reads at any offset and size agree with the whole sectors around them (the boot area does not change).
        var whole = new byte[3 * 4096];
        Assert.Equal(whole.Length, source.Read(0, whole));
        foreach (var (offset, length) in new[] { (1, 1), (511, 2), (777, 5000), (4095, 4097) })
        {
            var part = new byte[length];
            Assert.Equal(length, source.Read(offset, part));
            Assert.True(whole.AsSpan(offset, length).SequenceEqual(part), $"{offset}+{length}");
        }
        // More than one helper-sized read at once. On a mounted volume the data after the
        // boot sector can change between calls, so compare only the stable sector here.
        var large = new byte[RawReadProtocol.MaxRead + 1000];
        Assert.Equal(large.Length, source.Read(0, large));
        Assert.Equal(boot, large[..boot.Length]);
        Assert.Equal(0, source.Read(source.Length, new byte[16]));
    }

    [Fact]
    public void A_request_the_protocol_does_not_know_ends_the_session()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The read helper is part of FileCat for Windows.");
        string file = Path.Combine(_dir, "small.bin");
        File.WriteAllBytes(file, new byte[4096]);
        using var pipe = new MemoryPipe([(byte)9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        using var handle = File.OpenHandle(file);
        Assert.Contains("does not know", RawReadProtocol.Serve(pipe, handle, 4096, 512), StringComparison.Ordinal);
        // Negative offsets and oversized reads are refused with an error code, never served.
        var bad = new byte[26];
        bad[0] = RawReadProtocol.Read;
        BitConverter.TryWriteBytes(bad.AsSpan(1), -1L);
        bad[13] = RawReadProtocol.Read;
        BitConverter.TryWriteBytes(bad.AsSpan(22), RawReadProtocol.MaxRead + 1);
        using var refused = new MemoryPipe(bad);
        RawReadProtocol.Serve(refused, handle, 4096, 512);
        Assert.Equal(87, BitConverter.ToInt32(refused.Written, 0));
        Assert.Equal(0, BitConverter.ToInt32(refused.Written, 4));
        Assert.Equal(87, BitConverter.ToInt32(refused.Written, 8));
    }

    [Fact]
    public void Physical_disks_are_listed_without_rights_with_their_drives()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Physical disks are listed by FileCat for Windows.");
        var disks = DeviceTopology.Disks();
        foreach (var disk in disks) TestContext.Current.TestOutputHelper?.WriteLine($"{disk.Device}: {disk.Model} · {disk.BusText} · {disk.Length:N0} bytes · {string.Join(", ", disk.Drives)}{(disk.Removable ? " · removable" : "")}");
        Assert.NotEmpty(disks);
        Assert.All(disks, d => Assert.True(d.Length > 0));
        Assert.All(disks, d =>
        {
            Assert.NotNull(d.InterfacePath);
            Assert.True(DeviceTopology.IsDiskInterfacePath(d.InterfacePath));
            Assert.Equal([d.Number], DeviceTopology.DisksOf(d.InterfacePath));
        });
        // The drive Windows runs from lies on one of them, and that disk is the one its volume says.
        string system = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        var holder = Assert.Single(disks, d => d.Drives.Contains(system, StringComparer.OrdinalIgnoreCase));
        Assert.Contains(holder.Number, DeviceTopology.DisksOf(DeviceTopology.VolumeDevice(system + "\\")!)!);
        Assert.True(DeviceTopology.SharesDisk(holder.Device, Environment.SystemDirectory));
    }

    /// <summary>A stream that plays given request bytes and records what the server writes.</summary>
    private sealed class MemoryPipe(byte[] requests) : Stream
    {
        private readonly MemoryStream _in = new(requests), _out = new();
        public byte[] Written => _out.ToArray();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
    }

    private static ElevationPlan Plan(params ElevatedStep[] steps) => new()
    {
        Nonce = ElevationPlanCodec.NewNonce(),
        CreatedUtc = DateTime.UtcNow,
        UserSid = WindowsIdentity.GetCurrent().User!.Value,
        UserName = "tester",
        RequesterProcessId = Environment.ProcessId,
        Title = "Read drive E: to find deleted files",
        Steps = steps,
    };

    [Fact]
    public void A_read_session_plan_names_one_device_and_nothing_else()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The read helper is part of FileCat for Windows.");
        const string volume = @"\\?\Volume{12345678-1234-1234-1234-123456789abc}";
        string session = BrokeredDeviceSource.PipeName(ElevationPlanCodec.NewNonce());
        var good = Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = volume, Name = session });
        Assert.Empty(ElevationPlanCodec.Validate(ElevationPlanCodec.Parse(ElevationPlanCodec.Serialize(good)), DateTime.UtcNow));
        Assert.Empty(ElevationPlanCodec.Validate(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = @"\\.\PhysicalDrive1", Name = session }), DateTime.UtcNow));
        string diskInterface = DeviceTopology.Disks().First().InterfacePath!;
        Assert.Empty(ElevationPlanCodec.Validate(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = diskInterface, Name = session }), DateTime.UtcNow));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = diskInterface + "X", Name = session }));
        Assert.Contains("Nothing on it", ElevationPlanCodec.Describe(good.Steps[0], good.UserSid).ToString().Replace("nothing on it", "Nothing on it"), StringComparison.Ordinal);

        void Refused(ElevationPlan plan) => Assert.NotEmpty(ElevationPlanCodec.Validate(plan, DateTime.UtcNow));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = volume + @"\Windows", Name = session }));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = @"C:\Windows\System32\config\SAM", Name = session }));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = @"\\.\C:", Name = session }));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = volume, Name = @"..\pipe\other" }));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = volume, Name = session, Destination = volume + @"\x" }));
        Refused(Plan(new ElevatedStep(ElevatedVerb.ReadDevice) { Path = volume, Name = session },
            new ElevatedStep(ElevatedVerb.DeleteTree) { Path = volume + @"\a" }));
    }

    [Fact]
    public void Destinations_are_judged_by_the_physical_disks_they_share()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Disk topology is read from Windows.");
        string root = Path.GetPathRoot(_dir)!;
        string? device = DeviceTopology.VolumeDevice(root);
        Assert.NotNull(device);
        Assert.StartsWith(@"\\?\Volume{", device, StringComparison.OrdinalIgnoreCase);
        var disks = DeviceTopology.DisksOf(device);
        Assert.NotNull(disks);
        Assert.NotEmpty(disks);
        Assert.Equal(disks, DeviceTopology.DisksOf(_dir));
        Assert.True(DeviceTopology.SharesDisk(device, _dir));
        Assert.False(DeviceTopology.SharesDisk(device, @"\\server.invalid\share\recovered"));
        Assert.Equal([3], DeviceTopology.DisksOf(@"\\.\PhysicalDrive3"));
        // A folder that is not there yet is placed by the nearest one that is.
        Assert.True(DeviceTopology.SharesDisk(device, Path.Combine(_dir, "new", "deeper")));
        // Release plan V09 (I09): a share this computer serves is on one of its own disks, which one is not known here.
        Assert.Null(DeviceTopology.SharesDisk(device, @"\\localhost\C$\recovered"));
        Assert.Null(DeviceTopology.SharesDisk(device, @"\\127.0.0.1\share\recovered"));
        Assert.Null(DeviceTopology.SharesDisk(device, $@"\\{Environment.MachineName}\share\recovered"));
    }

    [Fact]
    public void Where_writing_goes_on_this_system_is_what_the_tester_expects()
    {
        // Release plan V09 (I09), checked by hand on real systems: FILECAT_TOPOLOGY_DEVICE (read), FILECAT_TOPOLOGY_FOLDER
        // (written to) and FILECAT_TOPOLOGY_EXPECT (true, false or unknown) name a case such as a VHD whose file lies on
        // the device's disk, or a share this computer serves.
        string? device = Environment.GetEnvironmentVariable("FILECAT_TOPOLOGY_DEVICE");
        string? folder = Environment.GetEnvironmentVariable("FILECAT_TOPOLOGY_FOLDER");
        string? expect = Environment.GetEnvironmentVariable("FILECAT_TOPOLOGY_EXPECT");
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(device) || string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(expect))
            Assert.Skip("Set FILECAT_TOPOLOGY_DEVICE, FILECAT_TOPOLOGY_FOLDER and FILECAT_TOPOLOGY_EXPECT (true, false, unknown) on Windows.");
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"{device} is on: {string.Join(", ", DeviceTopology.DisksOf(device)?.Select(d => d.ToString()) ?? ["unknown"])}");
        output?.WriteLine($"{folder} is on: {string.Join(", ", DeviceTopology.DisksOf(folder)?.Select(d => d.ToString()) ?? ["unknown or a share"])}");
        bool? shares = DeviceTopology.SharesDisk(device, folder);
        output?.WriteLine($"shares: {shares?.ToString() ?? "unknown"}");
        Assert.Equal(expect, shares switch { true => "true", false => "false", null => "unknown" });
    }

    [Fact]
    public void A_folder_reached_through_a_link_is_placed_where_the_link_leads()
    {
        // Release plan V09 (I09): a link on one volume to a folder on another writes to the other one.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Disk topology is read from Windows.");
        string? elsewhere = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName)
            .FirstOrDefault(root => !string.Equals(root, Path.GetPathRoot(_dir), StringComparison.OrdinalIgnoreCase) && DeviceTopology.VolumeDevice(root) is not null);
        if (elsewhere is null) Assert.Skip("There is no other local volume here.");
        string link = Path.Combine(_dir, "to-system");
        try { Directory.CreateSymbolicLink(link, elsewhere); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Assert.Skip("Symbolic links cannot be made here."); }
        string system = DeviceTopology.VolumeDevice(Path.GetPathRoot(elsewhere)!)!;
        Assert.Equal(DeviceTopology.DisksOf(system), DeviceTopology.DisksOf(Path.Combine(link, "out")));
        Assert.True(DeviceTopology.SharesDisk(system, Path.Combine(link, "out")));
        // From this folder's volume, the link's target is judged exactly as the volume it leads to. Disk numbers alone do not
        // decide it: a VHD whose file lies on this volume's disk is written there too (the test VM's S: is such a VHD on C:).
        string here = DeviceTopology.VolumeDevice(Path.GetPathRoot(_dir)!)!;
        Assert.Equal(DeviceTopology.SharesDisk(here, elsewhere), DeviceTopology.SharesDisk(here, Path.Combine(link, "out")));
    }
}
