using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Commands;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Platform.Windows;
using FileCat.Remote.Sftp;
using FileCat.Remote.Tests;
using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The words that a person types to confirm what cannot be undone, where the language of the interface has words of its own
/// (<see cref="WordLanguage"/>): its word and the English one both confirm, and no other text does.
/// </summary>
public sealed class TypedWordTests
{
    /// <summary>The English words, which confirm in every language (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §5.6).</summary>
    public static TheoryData<string, string> EnglishWords => new()
    {
        { "Delete", "delete" }, { "Replace", "replace" }, { "Discard", "discard" }, { "Rebase", "rebase" }, { "Finish", "finish" },
        { "Rollback", "rollback" }, { "Plain", "PLAIN" }, { "Move", "move" }, { "MoveAndReplace", "move and replace" }, { "Create", "create" },
        { "Overwrite", "overwrite" }, { "Trust", "trust" }, { "Change", "CHANGE" },
    };

    [Theory]
    [MemberData(nameof(EnglishWords))]
    public void UI_language_word_and_English_word_are_accepted(string action, string english)
    {
        var word = Enum.Parse<TypedWord>(action);
        Assert.Equal(english, LocalTerminalSession.WordText(word).ToString());
        using var language = WordLanguage.Use();
        string own = WordLanguage.Words.GetValueOrDefault(word, english);
        Assert.Equal(own, LocalTerminalSession.WordText(word).ToString());
        foreach (string typed in new[] { own, own.ToUpperInvariant(), english, english.ToUpperInvariant(), english.ToLowerInvariant() })
            Assert.True(LocalTerminalSession.Typed(typed, word), typed);
    }

    /// <summary>A letter with an accent can arrive as two characters. A space before or after the word is not forgiven, as before the translation.</summary>
    [Fact]
    public void Input_is_normalized_to_NFC_and_keeps_its_spaces()
    {
        string twoCharacters = "lo" + (char)0x0308 + "schen";
        Assert.False(LocalTerminalSession.Typed(twoCharacters, TypedWord.Delete));
        using var language = WordLanguage.Use();
        Assert.True(LocalTerminalSession.Typed(twoCharacters, TypedWord.Delete));
        foreach (string typed in new[] { " löschen", "löschen ", " delete", "delete ", "neu  verschieben" })
            Assert.DoesNotContain(Enum.GetValues<TypedWord>(), word => LocalTerminalSession.Typed(typed, word));
    }

    [Fact]
    public void Word_without_its_diacritics_is_refused()
    {
        using var language = WordLanguage.Use();
        Assert.False(LocalTerminalSession.Typed("loschen", TypedWord.Delete));
        Assert.False(LocalTerminalSession.Typed("ruckgangig", TypedWord.Rollback));
    }

    /// <summary>No word of one action confirms another, in either language, and an empty field confirms nothing.</summary>
    [Fact]
    public void Another_word_is_refused()
    {
        using var language = WordLanguage.Use();
        var typed = Enum.GetValues<TypedWord>().SelectMany(word => new[] { (word, LocalTerminalSession.WordText(word).ToString()), (word, LocalTerminalSession.WordText(word).ToEnglish()) });
        foreach (var (word, text) in typed)
            Assert.Equal([word], Enum.GetValues<TypedWord>().Where(other => LocalTerminalSession.Typed(text, other)));
        foreach (string text in new[] { "", " ", "y", "lösche", "delet", "deletes" })
            Assert.DoesNotContain(Enum.GetValues<TypedWord>(), word => LocalTerminalSession.Typed(text, word));
    }

    [Theory]
    [MemberData(nameof(EnglishWords))]
    public void Or_form_is_shown_only_when_the_two_words_differ(string action, string english)
    {
        var word = Enum.Parse<TypedWord>(action);
        Assert.Equal(english, LocalTerminalSession.WordToType(word).ToString());
        using var language = WordLanguage.Use();
        Assert.Equal(WordLanguage.Words.TryGetValue(word, out string? own) ? $"{own} or {english}" : english, LocalTerminalSession.WordToType(word).ToString());
    }

    [Theory]
    [InlineData("Plain", "PLAIN")]
    [InlineData("Change", "CHANGE")]
    public void PLAIN_is_the_same_in_every_language(string action, string english)
    {
        var word = Enum.Parse<TypedWord>(action);
        foreach (var language in CatalogForTests.Shipped)
            using (Loc.UseForTest(language)) Assert.Equal(english, LocalTerminalSession.WordText(word).ToString());
        using (WordLanguage.Use()) Assert.Equal(english, LocalTerminalSession.WordToType(word).ToString());
    }

    // The pages. Each asks for its own action's word, takes it in the language of the interface or in English, and does nothing
    // for another action's word or for the word without the key that confirms.

    private static bool Linux()
    {
        if (OperatingSystem.IsLinux()) return true;
        Assert.Skip("The private terminal fixture requires Linux.");
        return false;
    }

    /// <summary>The page does nothing for the word of another action, and for an empty field it says which words it waits for.</summary>
    private static void Refused(TerminalSessionFixture fixture, string otherWord, Func<bool> pending, string refusal, string confirm = "Enter")
    {
        Retype(fixture, otherWord);
        fixture.Key(confirm);
        Assert.True(pending(), fixture.Frame());
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Key(confirm);
        Assert.True(pending(), fixture.Frame());
        string frame = fixture.Frame(160, 40);
        Assert.True(frame.Contains(refusal, StringComparison.Ordinal), frame);
    }

    private static void Retype(TerminalSessionFixture fixture, string word)
    {
        fixture.Key("U", KeyMods.Ctrl);
        fixture.Type(word);
    }

    [Theory]
    [InlineData("löschen")]
    [InlineData("Löschen")]
    [InlineData("delete")]
    public void A_permanent_delete_takes_either_word(string typed)
    {
        if (!Linux()) return;
        using var language = WordLanguage.Use();
        using var fixture = new TerminalSessionFixture("typed-delete");
        string path = Path.Join(fixture.Source, "a.txt");
        File.WriteAllText(path, "a");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.txt"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("F8", KeyMods.Shift);
        Assert.True(fixture.WaitFor(frame => frame.Contains("Type löschen >", StringComparison.Ordinal) &&
            !frame.Contains("Checking each item", StringComparison.Ordinal)), fixture.Frame());
        // The label names the word of this language alone, and the sentence both.
        Refused(fixture, "loschen", () => File.Exists(path), "This cannot be undone: type löschen or delete, then press Enter.");
        Assert.Empty(fixture.Journals());
        Retype(fixture, typed);
        Assert.True(File.Exists(path));
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => !File.Exists(path)), fixture.Frame());
    }

    [Fact]
    public void The_two_sync_prompts_take_their_own_words_in_turn()
    {
        if (!Linux()) return;
        using var language = WordLanguage.Use();
        using var fixture = new TerminalSessionFixture("typed-sync");
        var stamp = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        string changed = Path.Join(fixture.Destination, "changed.txt"), extra = Path.Join(fixture.Destination, "extra.txt");
        File.WriteAllText(Path.Join(fixture.Source, "changed.txt"), "new contents");
        File.SetLastWriteTimeUtc(Path.Join(fixture.Source, "changed.txt"), stamp.AddHours(1));
        File.WriteAllText(changed, "old");
        File.SetLastWriteTimeUtc(changed, stamp);
        File.WriteAllText(extra, "extra");
        fixture.Start(TerminalConfirmationWordTests.Replacing(fixture));
        Assert.True(fixture.WaitFor(frame => frame.Contains("changed.txt", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnKey(new KeyChord("=", KeyMods.None), "=");
        Assert.True(fixture.WaitFor(frame => frame.Contains("COMPARE DIRECTORIES", StringComparison.Ordinal)), fixture.Frame());
        for (int i = 0; i < 3; i++) fixture.Key("Down");
        fixture.Session.OnKey(new KeyChord("Space", KeyMods.None), " ");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => frame.Contains("SYNCHRONIZE", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("M");
        fixture.Key("P");
        fixture.Key("Enter");
        Assert.Contains("Type löschen >", fixture.Frame(), StringComparison.Ordinal);
        Refused(fixture, "ersetzen", () => fixture.Journals().Length == 0 && fixture.Frame().Contains("Type löschen >", StringComparison.Ordinal),
            "Type löschen or delete, then press Enter, to approve permanent removal.");
        Retype(fixture, "löschen");
        fixture.Key("Enter");
        Assert.Contains("Type ersetzen >", fixture.Frame(), StringComparison.Ordinal);
        Refused(fixture, "löschen", () => fixture.Journals().Length == 0 && fixture.Frame().Contains("Type ersetzen >", StringComparison.Ordinal),
            "Type ersetzen or replace, then press Enter, to replace the target's files, whose old bytes are deleted.");
        Assert.True(File.Exists(extra));
        Assert.Equal("old", File.ReadAllText(changed));
        Retype(fixture, "Ersetzen");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length > 0), fixture.Frame());
    }

    [Fact]
    public void Archive_add_asks_for_move_and_for_move_and_replace()
    {
        if (!Linux()) return;
        using var language = WordLanguage.Use();
        using var fixture = new TerminalSessionFixture("typed-archive");
        string source = Path.Join(fixture.Source, "notes.txt"), archive = Path.Join(fixture.Destination, "notes.tar");
        File.WriteAllText(source, "moved in");
        TerminalArchiveEditTests.WriteTar(archive, extra: false);
        byte[] before = File.ReadAllBytes(archive);
        fixture.Start((files, providers) => new JobManager(files, providers, fixture.Paths!.Journals,
            new([UnixArchiveJobBackend.Create(ArchiveWriteFormat.Tar, (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-assess-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-transform-v2"),
                (nonce, _) => TerminalArchiveEditTests.ProbeChild.Start(nonce, "archive-verify-v2"))]),
            new NoStorageTransforms(), mutationCoordinator: fixture.Paths.MutationOwner));
        Assert.True(fixture.WaitFor(frame => frame.Contains("notes.txt", StringComparison.Ordinal) &&
            frame.Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(frame => fixture.Session!.ActiveListingReady &&
            frame.Split('\n')[1].Contains("notes.tar", StringComparison.Ordinal)), fixture.Frame());
        fixture.Key("Tab");
        fixture.Key("End");
        fixture.Key("F6");
        Assert.True(fixture.WaitFor(frame => frame.Contains("MOVE INTO ARCHIVE", StringComparison.Ordinal) &&
            frame.Contains("Local roots and the complete archive are reviewed", StringComparison.Ordinal)), fixture.Frame());
        bool Untouched() => fixture.Journals().Length == 0 && File.Exists(source) && before.AsSpan().SequenceEqual(File.ReadAllBytes(archive));
        Assert.Contains("Type verschieben, then Enter   F9 Queue", fixture.Frame(120, 24), StringComparison.Ordinal);
        Refused(fixture, "ersetzen", Untouched, "Type verschieben or move, then press Enter, to remove the local originals after they are added.");
        // Each step of the conflict rule asks for the word of what would happen then.
        foreach (string rule in new[] { "SKIP", "REPLACE" })
        {
            fixture.Key("F2");
            Assert.True(fixture.WaitFor(frame => frame.Contains("CONFLICTS  " + rule, StringComparison.Ordinal) &&
                frame.Contains("Source roots reviewed again", StringComparison.Ordinal)), fixture.Frame());
        }
        Assert.Contains("Type neu verschieben, then Enter   F9 Queue", fixture.Frame(120, 24), StringComparison.Ordinal);
        Refused(fixture, "verschieben", Untouched,
            "Type neu verschieben or move and replace, then press Enter, to remove the local originals and replace the archive members of the same names.");
        Retype(fixture, "neu verschieben");
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && !File.Exists(source)), fixture.Frame());
        Assert.NotEqual(before, File.ReadAllBytes(archive));
    }

    [Theory]
    [InlineData(false, "anlegen", "schreiben", "Type anlegen or create, then press Enter, to create the server file again from this edit.")]
    [InlineData(false, "CREATE", "overwrite", "Type anlegen or create, then press Enter, to create the server file again from this edit.")]
    [InlineData(true, "schreiben", "anlegen", "Type schreiben or overwrite, then press Enter, to replace the server's changed file with this edit.")]
    [InlineData(true, "Overwrite", "create", "Type schreiben or overwrite, then press Enter, to replace the server's changed file with this edit.")]
    public void Each_commit_of_a_remote_edit_takes_its_own_word(bool changed, string word, string otherWord, string refusal)
    {
        if (!Linux()) return;
        using var language = WordLanguage.Use();
        var server = new FakeSftpServer();
        server.File("/home/user/a.txt", "server baseline");
        using var fixture = new TerminalSessionFixture("typed-remote-edit");
        fixture.Start().RegisterRemoteForTests(new FakeConnector(server));
        TerminalRemoteEditTests.Connect(fixture);
        fixture.Key("End");
        fixture.Key("F4");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Private copy retained", StringComparison.Ordinal)), fixture.Frame());
        TerminalRemoteEditTests.OpenAndChange(fixture, "my work");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Working copy: Modified", StringComparison.Ordinal)), fixture.Frame());
        if (changed) server.File("/home/user/a.txt", "another writer");
        else lock (server.Lock) server.Lookup("/home/user", true)!.Children.Remove("a.txt");
        fixture.Key("Enter");
        string label = changed ? "Type schreiben >" : "Type anlegen >";
        Assert.True(fixture.WaitFor(frame => frame.Contains(label, StringComparison.Ordinal)), fixture.Frame());
        Refused(fixture, otherWord, () => fixture.Journals().Length == 0 &&
            (changed ? server.Read("/home/user/a.txt") == "another writer" : !server.Exists("/home/user/a.txt")), refusal);
        Retype(fixture, word);
        fixture.Key("Enter");
        Assert.True(fixture.WaitIdle(() => fixture.Journals().Length == 1 && server.Exists("/home/user/a.txt") &&
            server.Read("/home/user/a.txt") == "my work"), fixture.Frame());
    }

    [Theory]
    [InlineData(HostKeyStatus.Unknown, "vertrauen", "Type vertrauen >", "Type vertrauen or trust first, then O to trust this identity until FileCat exits, or R to remember it.")]
    [InlineData(HostKeyStatus.Unknown, "Trust", "Type vertrauen >", "Type vertrauen or trust first, then O to trust this identity until FileCat exits, or R to remember it.")]
    [InlineData(HostKeyStatus.Changed, "change", "Type CHANGE >", "Type CHANGE first, then O to trust this changed identity until FileCat exits, or R to remember it.")]
    public async Task The_trust_and_change_prompts_take_their_own_words(HostKeyStatus status, string word, string label, string refusal)
    {
        if (!Linux()) return;
        using var language = WordLanguage.Use();
        using var fixture = new TerminalSessionFixture("typed-trust");
        var session = fixture.Start();
        var question = new TerminalRemoteQuestion(TerminalRemoteQuestionKind.HostKey, new RemoteProfile { Host = "example.test", User = "guest" })
        {
            HostKey = new HostKeyCheck(status, "example.test", 22, "ssh-ed25519", "SHA256:shown", status == HostKeyStatus.Changed ? "SHA256:previous" : null, null),
        };
        session.PresentRemoteQuestionForTests(question);
        Assert.Contains(label, fixture.Frame(), StringComparison.Ordinal);
        Refused(fixture, status == HostKeyStatus.Changed ? "vertrauen" : "CHANGE", () => !question.Answer.IsCompleted, refusal, confirm: "O");
        Retype(fixture, word);
        // Enter is the key of other prompts and confirms nothing here.
        fixture.Key("Enter");
        Assert.False(question.Answer.IsCompleted);
        fixture.Key("O");
        Assert.Equal(HostKeyDecision.AcceptOnce, (await question.Answer)!.Trust);
    }

    [Theory]
    [InlineData(false, "beenden", "rückgängig", new byte[] { 0x61, 0x42, 0x63 })]
    [InlineData(true, "rückgängig", "beenden", new byte[] { 0x41, 0x42, 0x43 })]
    public void Finish_and_rollback_keep_their_own_routes(bool rollback, string word, string otherWord, byte[] expected)
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var language = WordLanguage.Use();
        using var fixture = new TerminalSessionFixture("typed-hex");
        string path = Path.Join(fixture.Source, "notes.bin"), recovery = Path.Join(fixture.Root, "hex-recovery");
        Directory.CreateDirectory(recovery, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllBytes(path, [0x41, 0x42, 0x43]);
        using (var file = new ProtectedHexFile(path))
        using (var overlay = new HexPatchOverlay(file))
        {
            overlay.Write(0, [0x61]);
            overlay.Write(2, [0x63]);
            Assert.Throws<HexSaveInterruptedException>(() => HexSaveJournal.Save(file, overlay, recovery,
                step => { if (step == 1) throw new IOException("Injected stop after the first range."); }));
        }
        fixture.Start();
        TerminalHexEditingTests.Open(fixture, "Interrupted in-place save");
        fixture.Key(rollback ? "B" : "F");
        Assert.Contains($"Type {word} >", fixture.Frame(), StringComparison.Ordinal);
        Refused(fixture, otherWord, () => Directory.GetFiles(recovery, "*.fcj").Length == 1 && File.ReadAllBytes(path).AsSpan().SequenceEqual((byte[])[0x61, 0x42, 0x43]),
            rollback ? "Type rückgängig or rollback, then press Enter, to roll the file back." : "Type beenden or finish, then press Enter, to finish the save.");
        Retype(fixture, word);
        fixture.Key("Enter");
        Assert.True(fixture.WaitFor(_ => Directory.GetFiles(recovery, "*.fcj").Length == 0), fixture.Frame());
        Assert.Equal(expected, File.ReadAllBytes(path));
    }
}
