using FileCat.Core.Localization;
using FileCat.Recovery.Messages;

namespace FileCat.Recovery;

/// <summary>How a disk is attached, or what makes it: code decides by this, rows show <see cref="DiskBusText.DisplayName"/>.</summary>
public enum DiskBus
{
    /// <summary>The system does not say, or names a bus FileCat has no name for.</summary>
    Unknown,
    Scsi,
    Ata,
    FireWire,
    Usb,
    Raid,
    Iscsi,
    Sas,
    Sata,
    SdCard,
    Mmc,
    /// <summary>A disk that Windows or a virtual machine makes, from a file for example.</summary>
    Virtual,
    StorageSpaces,
    NVMe,
    Ufs,
    /// <summary>A Linux device-mapper volume.</summary>
    MappedVolume,
    /// <summary>A Linux software RAID.</summary>
    RaidVolume,
    /// <summary>A file attached as a disk on Linux.</summary>
    LoopDevice,
    /// <summary>A file attached as a disk on macOS.</summary>
    DiskImage,
}

public static class DiskBusText
{
    /// <summary>The bus as a row names it; empty for an unknown one.</summary>
    public static LocalizedText DisplayName(this DiskBus bus) => bus == DiskBus.Unknown ? LocalizedText.Empty : NamesMsg.DiskBusNameText(bus);
}

/// <summary>The words and numbers that the systems use for a bus.</summary>
public static class DiskBuses
{
    /// <summary>Windows' STORAGE_BUS_TYPE.</summary>
    public static DiskBus OfWindows(int busType) => busType switch
    {
        1 => DiskBus.Scsi, 3 => DiskBus.Ata, 4 => DiskBus.FireWire, 7 => DiskBus.Usb, 8 => DiskBus.Raid, 9 => DiskBus.Iscsi,
        0xA => DiskBus.Sas, 0xB => DiskBus.Sata, 0xC => DiskBus.SdCard, 0xD => DiskBus.Mmc, 0xE or 0xF => DiskBus.Virtual,
        0x10 => DiskBus.StorageSpaces, 0x11 => DiskBus.NVMe, 0x13 => DiskBus.Ufs, _ => DiskBus.Unknown,
    };

    /// <summary>
    /// The BusProtocol that diskutil names. Its other words ("PCI-Express", "Apple Fabric", "Secure Digital") stay the
    /// system's own: <see cref="UnixBlockDevice.SystemBusName"/>.
    /// </summary>
    internal static DiskBus OfDiskutil(string? protocol) => protocol switch
    {
        "SCSI" => DiskBus.Scsi, "ATA" => DiskBus.Ata, "FireWire" => DiskBus.FireWire, "USB" => DiskBus.Usb, "SAS" => DiskBus.Sas,
        "SATA" => DiskBus.Sata, "Disk Image" => DiskBus.DiskImage, _ => DiskBus.Unknown,
    };
}
