using System.Net.Sockets;
using System.Runtime.InteropServices;
using FileCat.Core.Search;

namespace FileCat.Core.Tests;

/// <summary>
/// Content search and duplicate hashing beside a FIFO, a socket and a link to the FIFO (the second terminal UX review's
/// H2): an open of a FIFO for reading waits for a writer, so the search hung, could not be stopped, and left FileCat as
/// the pipe's reader. Special files are now never opened for their content.
/// </summary>
public sealed partial class SearchSpecialFileTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Pipes_and_sockets_never_block_a_text_search_and_no_reader_is_left()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix FIFOs and sockets.");
        File.WriteAllText(Path.Combine(_dir.Path, "a-normal.txt"), "the needle is here");
        File.WriteAllText(Path.Combine(_dir.Path, "z-normal.txt"), "nothing to see");
        string fifo = Path.Combine(_dir.Path, "m.fifo");
        Assert.Equal(0, MakeFifo(fifo, Convert.ToUInt32("600", 8)));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(Path.Combine(_dir.Path, "s.sock")));
        File.CreateSymbolicLink(Path.Combine(_dir.Path, "to-fifo.txt"), fifo);

        List<string>? found = null;
        var search = Task.Factory.StartNew(() =>
        {
            var set = new ResultSet("t", "t", "t");
            new SearchSession(new SearchQuery { Roots = [_dir.Path], Text = "needle", IncludeDirectories = false }, set)
                .Run(TestContext.Current.CancellationToken);
            found = [.. set.Snapshot().Select(i => i.Item.Name).Order()];
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool finished = await Task.WhenAny(search, Task.Delay(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)) == search;
        if (!finished) ReleaseReader(fifo);
        Assert.True(finished, "The text search waited on a special file.");
        await search; // finished: rethrows what the search threw, and publishes its result
        Assert.Equal(["a-normal.txt"], found);
        AssertNoReader(fifo);
    }

    [Fact]
    public void A_text_search_reads_no_link_target_and_counts_only_the_files_it_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix links and FIFOs.");
        File.WriteAllText(Path.Combine(_dir.Path, "plain.txt"), "the needle is here");
        File.CreateSymbolicLink(Path.Combine(_dir.Path, "link-to-plain.txt"), Path.Combine(_dir.Path, "plain.txt"));
        Assert.Equal(0, MakeFifo(Path.Combine(_dir.Path, "p.fifo"), Convert.ToUInt32("600", 8)));
        var set = new ResultSet("t", "t", "t");
        var session = new SearchSession(new SearchQuery { Roots = [_dir.Path], Text = "needle", IncludeDirectories = false }, set);
        session.Run(TestContext.Current.CancellationToken);
        // Links are never followed (the third review read a linked file's text and counted the link and FIFO as searched).
        Assert.Equal(["plain.txt"], set.Snapshot().Select(i => i.Item.Name).Order().ToArray());
        Assert.Equal(1, session.FilesExamined);
    }

    [Fact]
    public void Duplicate_hashing_skips_a_pipe_of_the_same_size()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix FIFOs.");
        File.WriteAllText(Path.Combine(_dir.Path, "empty-a"), "");
        File.WriteAllText(Path.Combine(_dir.Path, "empty-b"), "");
        string fifo = Path.Combine(_dir.Path, "empty.fifo");
        Assert.Equal(0, MakeFifo(fifo, Convert.ToUInt32("600", 8)));
        // The size key groups the zero-length pipe with the empty files; only the files may be hashed.
        Assert.Null(SearchContentFile.Open(fifo, 4096));
        using (var stream = SearchContentFile.Open(Path.Combine(_dir.Path, "empty-a"), 4096))
            Assert.NotNull(stream);
        AssertNoReader(fifo);
    }

    private static void AssertNoReader(string fifo)
    {
        int writer = OpenNative(fifo, OWriteOnly | NonBlock);
        int errno = Marshal.GetLastPInvokeError();
        if (writer >= 0) _ = Close(writer);
        Assert.True(writer < 0 && errno == 6 /* ENXIO: no reader */, $"A writer found a reader (fd {writer}, errno {errno}).");
    }

    /// <summary>A writer that opens and closes releases a reader blocked in open(), so a failed run does not hang.</summary>
    private static void ReleaseReader(string fifo)
    {
        int writer = OpenNative(fifo, OWriteOnly | NonBlock);
        if (writer >= 0) _ = Close(writer);
    }

    private const int OWriteOnly = 1;
    private static int NonBlock => OperatingSystem.IsMacOS() ? 0x4 : 0x800;

    [LibraryImport("libc", EntryPoint = "mkfifo", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MakeFifo(string path, uint mode);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenNative(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int fd);
}
