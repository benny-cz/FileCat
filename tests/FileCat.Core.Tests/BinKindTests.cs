using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Tests;

/// <summary>Where the system keeps deleted items, as the value that a text's wording follows (rule E-04 of <c>CONVERSION_RULES.md</c> §6).</summary>
public sealed class BinKindTests
{
    [Fact]
    public void Producer_sets_the_value()
    {
        Assert.Equal(BinKind.RecycleBin, RecycleText.KindOn(HostSystem.Windows));
        Assert.Equal(BinKind.MacTrash, RecycleText.KindOn(HostSystem.MacOS));
        Assert.Equal(BinKind.Trash, RecycleText.KindOn(HostSystem.Linux));
        Assert.Equal(OperatingSystem.IsWindows() ? BinKind.RecycleBin : OperatingSystem.IsMacOS() ? BinKind.MacTrash : BinKind.Trash, RecycleText.Kind);
    }

    [Fact]
    public void Consumer_decides_by_the_value()
    {
        bool windows = RecycleText.Kind == BinKind.RecycleBin;
        Assert.Equal(windows ? "Recycle Bin" : "Trash", JobsMsg.BinName(RecycleText.Kind));
        Assert.Equal(windows ? "Restored from the Recycle Bin." : "Restored from the Trash.", JobsMsg.RestoredFromBin(RecycleText.Kind));
        Assert.Equal(windows ? "This location has no Recycle Bin (network shares and most removable drives)."
            : "This location has no usable Trash (some network and removable locations have none).", RecycleText.Refusal(RecycleClassification.NoRecycleBin));
        Assert.Equal(windows ? "The path is too long for the Recycle Bin." : "The path is too long for the Trash.", RecycleText.Refusal(RecycleClassification.NameTooLong));
    }
}
