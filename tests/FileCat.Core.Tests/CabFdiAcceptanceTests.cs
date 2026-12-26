using System.Diagnostics;
using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class CabFdiAcceptanceTests
{
    [Fact]
    public async Task Windows_extracts_the_frame_guard_cabinet()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_FDI") != "1")
            Assert.Skip("The pinned Windows CAB extractor control requires FILECAT_CAB_FDI=1.");

        // The four-frame configuration and input of the frame-guard test, a second file behind it in the same CAB
        // folder, written through CabArchiveWriter.
        byte[] guard = CabLzxEncoderTests.FrameGuardInput();
        byte[] second = CabFixtureInputs.Lines(40_000, 0x46);
        var encoder = new CabLzxEncoder(unitFrames: 4) { Parse = CabLzxParse.Literals };
        var (cabinet, frames) = CabLzxEncoderTests.LzxCabinet(encoder, 21, CabLzxLevel.Normal,
            ("guard.bin", guard), ("second.txt", second));
        Assert.Equal(1, encoder.FrameGuardCount);
        var blocks = LzxEncodedStream.Blocks(frames);
        Assert.Equal((3, guard.Length), (blocks[0].Type, blocks[0].Size));
        Assert.InRange(blocks[^1].Type, 1, 2);
        Assert.All(frames, frame => Assert.InRange(frame.Payload.Length, 1, CabLzxEncoder.MaxFramePayload));
        await ExpandsToAsync(cabinet, ("guard.bin", guard), ("second.txt", second));
    }

    [Fact]
    public async Task Windows_extracts_every_window_and_both_levels()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_FDI") != "1")
            Assert.Skip("The pinned Windows CAB extractor control requires FILECAT_CAB_FDI=1.");

        CabFixtureInputs.Input[] inputs = CabFixtureInputs.All();
        byte[] text = inputs[0].Bytes, code = inputs[1].Bytes;
        var encoder = new CabLzxEncoder();
        for (int window = 15; window <= 21; window++)
            foreach (CabLzxLevel level in new[] { CabLzxLevel.Normal, CabLzxLevel.Best })
            {
                var (cabinet, _) = CabLzxEncoderTests.LzxCabinet(encoder, window, level,
                    (inputs[0].Name, text), (inputs[1].Name, code));
                await ExpandsToAsync(cabinet, (inputs[0].Name, text), (inputs[1].Name, code));
            }
    }

    /// <summary>expand.exe -F:* extracts exactly these files with these bytes from the cabinet.</summary>
    private static async Task ExpandsToAsync(byte[] cabinet, params (string Name, byte[] Bytes)[] files)
    {
        string system = Environment.SystemDirectory;
        Assert.Equal(CabFixtureRecipes.CabinetDllHash,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(system, "cabinet.dll")))));
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "lzx.cab"), output = temp.Dir("out");
        File.WriteAllBytes(path, cabinet);
        var start = new ProcessStartInfo(Path.Combine(system, "expand.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-F:*", path, output }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("expand.exe did not start.");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
        foreach (var (name, bytes) in files) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(output, name)));
        Assert.Equal(files.Length, Directory.EnumerateFiles(output).Count());
    }

    [Fact]
    public async Task Windows_extracts_the_MSZIP_worst_case_block()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FILECAT_CAB_FDI") != "1")
            Assert.Skip("The pinned Windows CAB extractor control requires FILECAT_CAB_FDI=1.");

        byte[] first = CabFixtureInputs.Random(32768, 0x46434240UL);
        byte[] second = "bravo"u8.ToArray();
        using var stage = new MemoryStream();
        var writer = new CabArchiveWriter(stage,
            new CabOutputHeader(0, 0, 0, 0, 0, 0, Convert.ToHexString(SHA256.HashData([]))),
            [new CabOutputFolderEntry(1, -1, 2)],
            [new CabOutputEntry((uint)first.Length, 0, 0, 0x5c2f, 0x6c5d, 0x20, "first.bin"u8.ToArray()),
             new CabOutputEntry((uint)second.Length, (uint)first.Length, 0, 0x5c2f, 0x6c5d, 0x20, "second.bin"u8.ToArray())],
            null, TestContext.Current.CancellationToken);
        writer.WriteTables(); writer.BeginFolder(0);
        byte[] payload = new byte[CabMszipEncoder.MaxBlock];
        int length = CabMszipEncoder.EncodeFrame(first, 2, payload);
        Assert.Equal(32775, length);
        writer.WriteBlock(payload.AsSpan(0, length), first.Length);
        length = CabMszipEncoder.EncodeFrame(second, 2, payload);
        writer.WriteBlock(payload.AsSpan(0, length), second.Length);
        writer.EndFolder(); writer.Complete();
        byte[] cabinet = stage.ToArray();
        var catalog = StrictCabCatalog.Read(new MemoryStream(cabinet, false),
            Convert.ToHexString(SHA256.HashData(cabinet)), TestContext.Current.CancellationToken);
        Assert.Equal(2, catalog.Files.Count);

        string system = Environment.SystemDirectory;
        Assert.Equal(CabFixtureRecipes.CabinetDllHash,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(system, "cabinet.dll")))));
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "worst.cab"), output = temp.Dir("out");
        File.WriteAllBytes(path, cabinet);
        var start = new ProcessStartInfo(Path.Combine(system, "expand.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string arg in new[] { "-F:*", path, output }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("expand.exe did not start.");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(output, "first.bin")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(output, "second.bin")));
        Assert.Equal(2, Directory.EnumerateFiles(output).Count());
    }
}
