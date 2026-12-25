using System.Net.Sockets;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

/// <summary>
/// The Flatpak's side of the protocol with its host service, against a stand-in on a private socket. The service itself,
/// its locks and their release are checked by eng/validation/flatpak-account-bridge-service-test.py, as root.
/// </summary>
public sealed class FlatpakBridgeGuardTests
{
    [Theory]
    [InlineData(1, 0, 0, (int)LaunchRefusalCause.HostServiceOutdated)]
    [InlineData(1, 2, 3, (int)LaunchRefusalCause.FlatpakOutdated)]
    [InlineData(2, 1, 1, (int)LaunchRefusalCause.UnverifiableEndpoint)]
    [InlineData(3, 1, 1, (int)LaunchRefusalCause.ScanBusy)]
    [InlineData(4, 1, 1, (int)LaunchRefusalCause.LegacyPeer)]
    [InlineData(5, 1, 1, (int)LaunchRefusalCause.CensusIncomplete)]
    [InlineData(6, 1, 1, (int)LaunchRefusalCause.HostServiceFailed)]
    [InlineData(7, 1, 1, (int)LaunchRefusalCause.HostServiceCrowded)]
    [InlineData(8, 1, 1, (int)LaunchRefusalCause.HostKernelOutdated)]
    [InlineData(9, 1, 1, (int)LaunchRefusalCause.HostServiceFailed)]
    [InlineData(200, 1, 9, (int)LaunchRefusalCause.HostServiceFailed)]
    public void A_refusal_names_its_cause(byte reason, byte oldest, byte newest, int cause)
    {
        RequireLinux();
        using var service = new Service([(byte)'D', reason, oldest, newest]);
        var refusal = Assert.Throws<IOException>(() => FlatpakBridgeGuard.Open(service.Path, crowdedWait: TimeSpan.Zero));
        Assert.Equal((LaunchRefusalCause)cause, LaunchRefusal.CauseOf(refusal));
        // The first message names the protocol, so either side can tell which of the two is older.
        Assert.Equal(new byte[] { (byte)'B', FlatpakBridgeGuard.Protocol }, service.Received());
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)'D' })]
    [InlineData(new byte[] { (byte)'D', 3, 1 })]
    [InlineData(new byte[] { (byte)'F' })] // a grant without its lock
    [InlineData(new byte[] { (byte)'?' })]
    public void A_service_that_breaks_off_or_answers_nonsense_has_failed(byte[] answer)
    {
        RequireLinux();
        using var service = new Service(answer);
        var refusal = Assert.Throws<IOException>(() => FlatpakBridgeGuard.Open(service.Path));
        Assert.Equal(LaunchRefusalCause.HostServiceFailed, LaunchRefusal.CauseOf(refusal));
    }

    [Fact]
    public void A_service_that_is_not_there_is_missing()
    {
        RequireLinux();
        string folder = Directory.CreateTempSubdirectory("fc-bridge-").FullName;
        try
        {
            string path = Path.Combine(folder, "bridge.sock");
            Assert.Equal(LaunchRefusalCause.HostServiceMissing, LaunchRefusal.CauseOf(Assert.Throws<IOException>(() => FlatpakBridgeGuard.Open(path))));
            // A socket file whose service is gone.
            using (var gone = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                gone.Bind(new UnixDomainSocketEndPoint(path));
                Assert.Equal(LaunchRefusalCause.HostServiceMissing, LaunchRefusal.CauseOf(Assert.Throws<IOException>(() => FlatpakBridgeGuard.Open(path))));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_start_waits_while_the_service_answers_other_starts()
    {
        RequireLinux();
        using var service = new Service([(byte)'D', 7, 1, 1], [(byte)'D', 7, 1, 1], [(byte)'D', 4, 1, 1]);
        var refusal = Assert.Throws<IOException>(() => FlatpakBridgeGuard.Open(service.Path));
        Assert.Equal(LaunchRefusalCause.LegacyPeer, LaunchRefusal.CauseOf(refusal));
        Assert.Equal(3 * 2, service.Received().Length); // its first message each time
    }

    private static void RequireLinux()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Flatpak is Linux's.");
    }

    /// <summary>Takes one start for each answer: it reads the start's first message, then gives that answer.</summary>
    private sealed class Service : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("fc-bridge-").FullName;
        private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly Task<byte[]> _received;

        public Service(params byte[][] answers)
        {
            _listener.Bind(new UnixDomainSocketEndPoint(Path));
            _listener.Listen(1);
            _received = Task.Factory.StartNew(() =>
            {
                var received = new List<byte>();
                foreach (byte[] answer in answers)
                {
                    using var connection = _listener.Accept();
                    var hello = new byte[8];
                    received.AddRange(hello[..connection.Receive(hello)]);
                    if (answer.Length > 0) connection.Send(answer);
                    connection.Shutdown(SocketShutdown.Send);
                    while (connection.Receive(new byte[8]) > 0) { }
                }
                return received.ToArray();
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public string Path => System.IO.Path.Combine(_folder, "bridge.sock");

        public byte[] Received()
        {
            Assert.True(_received.Wait(10_000, TestContext.Current.CancellationToken), "FileCat did not end its connection.");
            return _received.Result;
        }

        public void Dispose()
        {
            _listener.Dispose();
            try { _received.Wait(5_000); }
            catch (AggregateException) { }
            Directory.Delete(_folder, recursive: true);
        }
    }
}
