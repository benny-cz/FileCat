using FileCat.Core.Localization;
using FileCat.Recovery;
using FileCat.Recovery.Unix;

namespace FileCat.Core.Tests;

/// <summary>How a disk is attached: code decides by the bus, rows show its words (rule T-02 of <c>CONVERSION_RULES.md</c> §5).</summary>
public sealed class DiskBusTests
{
    /// <summary>Windows' numbers, and the words that the rows have shown for them since before there was an enum.</summary>
    private static readonly Dictionary<int, (DiskBus Bus, string Words)> Windows = new()
    {
        [1] = (DiskBus.Scsi, "SCSI"), [3] = (DiskBus.Ata, "ATA"), [4] = (DiskBus.FireWire, "FireWire"), [7] = (DiskBus.Usb, "USB"),
        [8] = (DiskBus.Raid, "RAID"), [9] = (DiskBus.Iscsi, "iSCSI"), [0xA] = (DiskBus.Sas, "SAS"), [0xB] = (DiskBus.Sata, "SATA"),
        [0xC] = (DiskBus.SdCard, "SD card"), [0xD] = (DiskBus.Mmc, "MMC"), [0xE] = (DiskBus.Virtual, "virtual"), [0xF] = (DiskBus.Virtual, "virtual"),
        [0x10] = (DiskBus.StorageSpaces, "Storage Spaces"), [0x11] = (DiskBus.NVMe, "NVMe"), [0x13] = (DiskBus.Ufs, "UFS"),
    };

    [Fact]
    public void Producer_sets_the_value_on_Windows()
    {
        for (int number = -1; number <= 0x20; number++)
        {
            var (bus, words) = Windows.GetValueOrDefault(number, (DiskBus.Unknown, ""));
            Assert.Equal((number, bus, words), (number, DiskBuses.OfWindows(number), DiskBuses.OfWindows(number).DisplayName()));
        }
    }

    /// <summary>macOS names more buses than FileCat, and the row shows its word for each of them, as before.</summary>
    [Theory]
    [InlineData("USB", DiskBus.Usb)]
    [InlineData("SATA", DiskBus.Sata)]
    [InlineData("SAS", DiskBus.Sas)]
    [InlineData("SCSI", DiskBus.Scsi)]
    [InlineData("ATA", DiskBus.Ata)]
    [InlineData("FireWire", DiskBus.FireWire)]
    [InlineData("Disk Image", DiskBus.DiskImage)]
    [InlineData("PCI-Express", DiskBus.Unknown)]
    [InlineData("Apple Fabric", DiskBus.Unknown)]
    [InlineData("Secure Digital", DiskBus.Unknown)]
    [InlineData("", DiskBus.Unknown)]
    [InlineData(null, DiskBus.Unknown)]
    public void Producer_sets_the_value_on_macOS(string? protocol, DiskBus bus)
    {
        Assert.Equal(bus, DiskBuses.OfDiskutil(protocol));
        Assert.Equal(protocol ?? "", Disk(DiskBuses.OfDiskutil(protocol), protocol).BusText);
    }

    /// <summary>Linux gives no word: the device's name tells the bus, or its place in /sys.</summary>
    [Theory]
    [InlineData("nvme0n1", "", DiskBus.NVMe, "NVMe")]
    [InlineData("mmcblk0", "", DiskBus.SdCard, "SD card")]
    [InlineData("loop3", "", DiskBus.LoopDevice, "loop device")]
    [InlineData("vda", "", DiskBus.Virtual, "virtual")]
    [InlineData("dm-1", "", DiskBus.MappedVolume, "mapped volume")]
    [InlineData("md0", "", DiskBus.RaidVolume, "RAID volume")]
    [InlineData("sda", "", DiskBus.Unknown, "")]
    [InlineData("sda", "usb1", DiskBus.Usb, "USB")]
    [InlineData("sda", "virtio2", DiskBus.Virtual, "virtual")]
    [InlineData("sda", "ata3", DiskBus.Sata, "SATA")]
    public void Producer_sets_the_value_on_Linux(string name, string place, DiskBus bus, string words)
    {
        if (place.Length > 0 && OperatingSystem.IsWindows()) Assert.Skip("The place of a device in /sys is a path of Linux.");
        using var root = new TempDir();
        string sys = Path.Combine(root.Path, place), device = Directory.CreateDirectory(Path.Combine(sys, "block", name)).FullName;
        File.WriteAllText(Path.Combine(device, "size"), "204800\n");

        var found = Assert.Single(UnixDisks.Linux(sys, Path.Combine(root.Path, "no mount table")));

        Assert.Equal((name, bus, words), (found.Name, found.Bus, found.BusText));
    }

    /// <summary>An attached disk image is written to the disk that holds its file, which other buses are not.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);

        Assert.Equal(["disk4"], Disks("USB"));
        Assert.Equal(["disk4"], Disks("PCI-Express"));
        Assert.Equal(["disk4", "disk0"], Disks("Disk Image"));

        static IReadOnlyList<string>? Disks(string protocol) => UnixDisks.MacWholeDisks("disk4s1", written: true,
            target => $"<plist><dict><key>ParentWholeDisk</key><string>disk4</string><key>BusProtocol</key><string>{protocol}</string></dict></plist>",
            image => ["disk0"]);
    }

    private static UnixBlockDevice Disk(DiskBus bus, string? word) => new("/dev/rdisk4", 1, null, bus, false, null, [], null) { SystemBusName = word };
}
