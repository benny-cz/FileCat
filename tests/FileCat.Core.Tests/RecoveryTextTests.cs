using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Recovery;
using FileCat.Recovery.Messages;
using FileCat.Recovery.Unix;

namespace FileCat.Core.Tests;

/// <summary>What FileCat.Recovery decides by a value and not by the words of a text, so that it holds in every language.</summary>
public sealed class RecoveryTextTests
{
    private sealed class Rows : IEnumerationSink
    {
        public List<EntryData> Items { get; } = [];
        public void AddBatch(ReadOnlySpan<EntryData> entries) => Items.AddRange(entries.ToArray());
        public void ReportIssue(LocalizedText message) { }
        public void ReportProgress(string text) { }
    }

    [Theory]
    [InlineData(true, false, "InUse")]
    [InlineData(false, true, "Unreadable")]
    [InlineData(true, true, "Both")]
    public void The_cause_of_a_loss_follows_from_what_was_found(bool inUse, bool unreadable, string cause) =>
        Assert.Equal(cause, new RecoveryLoss(512, 1024, inUse, unreadable, Guessed: false).Cause.ToString());

    /// <summary>A terminal words the loss itself: the notes it shows beside must not say it again, in any language.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task The_notes_leave_out_the_sentence_about_the_loss(string language)
    {
        using var scope = Loc.UseForTest(language);
        var recovery = new RecoveryProvider();
        var rows = new Rows();
        try { await recovery.EnumerateAsync(RecoveryProvider.ForImage(RecoveryFixtures.Image("fat12"), 1), rows, TestContext.Current.CancellationToken); }
        finally { recovery.CloseAll(); }

        var file = Assert.IsType<RecoveryEntryTag>(Assert.Single(rows.Items, e => e.Name == "frag-a.bin").Tag);
        var loss = RecoveryMsg.BytesNotFoundText(LossCause.InUse, 24576, 40960);
        Assert.Contains(loss.ToString(), file.Reasons.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(loss.ToString(), file.Notes.ToString(), StringComparison.Ordinal);
        Assert.Equal("24.0 KiB of 40.0 KiB were not found: the one run FileCat reads continues into space other data uses now; those bytes come back as zeros.",
            loss.ToEnglish());
        Assert.StartsWith("FAT", file.Notes.ToEnglish(), StringComparison.Ordinal);
        Assert.Equal(loss.ToEnglish() + " " + file.Notes.ToEnglish(), file.Reasons.ToEnglish());
    }

    [Theory]
    [InlineData("org.freedesktop.DBus.Error.ServiceUnknown", "UDisks2 is not running here.")]
    [InlineData("org.freedesktop.DBus.Error.NameHasNoOwner", "UDisks2 is not running here.")]
    [InlineData("org.freedesktop.DBus.Error.UnknownMethod", "this UDisks2 is too old to hand out drives (2.7.3 or later can).")]
    public void What_keeps_FileCat_from_asking_for_a_drive_is_named(string error, string why)
    {
        using var scope = Loc.UseForTest("qps-ploc");
        var cause = new IOException("bus");
        var refused = Assert.IsType<NotSupportedException>(UDisks.Failure("/dev/sdx", error, "", exclusive: true, cause));
        Assert.StartsWith("FileCat cannot ask for access to /dev/sdx: " + why + " Run FileCat as root", Fault.English(refused), StringComparison.Ordinal);
        Assert.NotEqual(Fault.English(refused), refused.Message);
        Assert.Same(cause, refused.InnerException);
    }

    /// <summary>The broker's own words follow FileCat's sentence about the kind of refusal; those of an unknown refusal are quoted as a message of the system.</summary>
    [Theory]
    [InlineData("System.Error.EXDEV")]
    [InlineData("System.Error.EOPNOTSUPP")]
    [InlineData("System.Error.EACCES")]
    [InlineData("System.Error.EPERM")]
    [InlineData("System.Error.ESTALE")]
    [InlineData("System.Error.EROFS")]
    [InlineData("System.Error.EMLINK")]
    [InlineData("System.Error.EIO", false)]
    public void A_broker_s_refusal_is_explained_by_its_name(string name, bool known = true)
    {
        using var scope = Loc.UseForTest("qps-ploc");
        const string Broker = "the broker's own words";
        var refusal = new DBusException(name, Broker).PermissionsRefusal;
        string english = refusal.ToEnglish();
        if (known) Assert.EndsWith(Broker, english.TrimEnd('.', ')'), StringComparison.Ordinal);
        Assert.Equal(known, english != $"The operation failed. System message: “{Broker}” (DBusException).");
        Assert.Contains(Broker, refusal.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(Broker, english);
        Assert.NotEqual(english, refusal.ToString());
    }
}
