using System.Text.Json;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Tests;

namespace FileCat.App.Tests;

/// <summary>
/// The record of an external edit keeps facts alone: the three members that word it for people are not in its file, and a
/// record that an earlier FileCat wrote with them loads as before.
/// </summary>
public sealed class SessionRecordTextTests : IDisposable
{
    private static readonly string[] s_displayMembers =
        [nameof(EditSessionRecord.DisplayName), nameof(EditSessionRecord.DisplayContainer), nameof(EditSessionRecord.DisplayTarget)];

    // As FileCat 1.2.0 wrote them, but for the folders.
    private const string ArchiveBaseline = """
        {
          "Version": 2,
          "Id": "9e5679b1f3a748b28b1df7c4427227df",
          "Kind": "archive",
          "CreatedUtc": "2026-12-23T18:21:41.4537758Z",
          "ArchivePath": "<folder>papers.zip",
          "ArchiveFormat": "Zip",
          "ArchiveProfile": null,
          "ArchiveIdentity": "",
          "ArchiveParentIdentity": "",
          "ArchiveMetadataDigest": "",
          "MemberCatalogRevision": "",
          "MemberOccurrence": 0,
          "MemberMetadataSha256": "",
          "WorkingIdentity": "",
          "WorkingDirectoryIdentity": "",
          "StorageRootIdentity": "",
          "SessionDirectoryIdentity": "",
          "StorageRevision": 0,
          "PreviousRecordSha256": "",
          "ProfileId": "",
          "ServerDisplay": "",
          "RemotePath": "",
          "RemoteBaseline": {
            "Length": 0,
            "ModifiedTicks": 0,
            "NativeId": null
          },
          "IsRemote": false,
          "DisplayName": "notes.txt",
          "DisplayContainer": "letters/notes.txt in <folder>papers.zip",
          "DisplayTarget": "papers.zip",
          "MemberPath": "letters/notes.txt",
          "Baseline": {
            "Length": 143,
            "LastWriteUtcTicks": 639336469014019976,
            "Sha256Hex": "281C8A0DEABF379C6341A4E2D618787796B0E6AA1682A67B4D7D15FE78D71025"
          },
          "MemberCrc32": 3731504181,
          "MemberLength": 9,
          "BaseSha256": "3887C2CD3BEC16420DC71507A74CF7F0A5EFFDD361F6D9CBE27B77831DE8F65F",
          "WorkingPath": "<session>notes.txt",
          "LastCommitUtc": null
        }
        """;

    private const string ServerBaseline = """
        {
          "Version": 2,
          "Id": "b563ed756f114fcaba49ea215bce9201",
          "Kind": "sftp",
          "CreatedUtc": "2026-12-23T18:21:41.2300198Z",
          "ArchivePath": "",
          "ArchiveFormat": "Zip",
          "ArchiveProfile": null,
          "ArchiveIdentity": "",
          "ArchiveParentIdentity": "",
          "ArchiveMetadataDigest": "",
          "MemberCatalogRevision": "",
          "MemberOccurrence": 0,
          "MemberMetadataSha256": "",
          "WorkingIdentity": "",
          "WorkingDirectoryIdentity": "",
          "StorageRootIdentity": "",
          "SessionDirectoryIdentity": "",
          "StorageRevision": 0,
          "PreviousRecordSha256": "",
          "ProfileId": "5f0c8a52",
          "ServerDisplay": "tester@server.example",
          "RemotePath": "/home/tester/notes.txt",
          "RemoteBaseline": {
            "Length": 9,
            "ModifiedTicks": 0,
            "NativeId": null
          },
          "IsRemote": true,
          "DisplayName": "notes.txt",
          "DisplayContainer": "tester@server.example:/home/tester/notes.txt",
          "DisplayTarget": "tester@server.example",
          "MemberPath": "",
          "Baseline": {
            "Length": 0,
            "LastWriteUtcTicks": 0,
            "Sha256Hex": ""
          },
          "MemberCrc32": 0,
          "MemberLength": 0,
          "BaseSha256": "3887C2CD3BEC16420DC71507A74CF7F0A5EFFDD361F6D9CBE27B77831DE8F65F",
          "WorkingPath": "<session>notes.txt",
          "LastCommitUtc": null
        }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("filecat-session-record-").FullName;
    private readonly IDisposable _ordinary = ProcessAuthorityScopes.Ordinary();
    private readonly EditSessionStore _store;

    public SessionRecordTextTests() => _store = new EditSessionStore(Path.Combine(_folder, "edits"), new PortableFileOperations());

    public void Dispose()
    {
        _ordinary.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private EditSessionRecord NewServerEdit()
    {
        using var source = new MemoryContentSource("notes.txt", "one line\n"u8.ToArray());
        return _store.CreateRemote("5f0c8a52", "tester@server.example", "/home/tester/notes.txt", source, source.GetRevision()!.Value, null,
            TestContext.Current.CancellationToken);
    }

    private JsonElement Saved(EditSessionRecord record)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_store.Root, record.Id, "session.json")));
        return document.RootElement.Clone();
    }

    /// <summary>Puts a record of an earlier FileCat, with its working copy, into the store's folder.</summary>
    private void WriteBaseline(string baseline)
    {
        using var document = JsonDocument.Parse(baseline);
        string folder = Path.Combine(_store.Root, document.RootElement.GetProperty(nameof(EditSessionRecord.Id)).GetString()!), files = Path.Combine(folder, "files");
        Directory.CreateDirectory(files);
        File.WriteAllText(Path.Combine(files, "notes.txt"), "one line\n");
        File.WriteAllText(Path.Combine(folder, "session.json"), baseline.Replace("<folder>", Escaped(_folder)).Replace("<session>", Escaped(files)));

        static string Escaped(string path) => JsonEncodedText.Encode(path + Path.DirectorySeparatorChar).ToString();
    }

    [Fact]
    public void Display_members_are_not_written()
    {
        using var language = Loc.UseForTest("qps-ploc");
        var saved = Saved(NewServerEdit());
        using var before = JsonDocument.Parse(ServerBaseline);
        Assert.Equal(before.RootElement.EnumerateObject().Select(member => member.Name).Except(s_displayMembers), saved.EnumerateObject().Select(member => member.Name));
        Assert.DoesNotContain("[", saved.GetProperty(nameof(EditSessionRecord.WorkingPath)).GetString());
    }

    [Fact]
    public void Baseline_record_with_the_three_display_members_loads()
    {
        WriteBaseline(ArchiveBaseline);
        WriteBaseline(ServerBaseline);
        var records = _store.LoadAll();
        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.True(record.IsSupported, record.UnsupportedReason?.ToString()));

        var member = records.Single(record => !record.IsRemote);
        string archive = Path.Combine(_folder, "papers.zip");
        Assert.Equal(("notes.txt", $"letters/notes.txt in {archive}", "papers.zip"), (member.DisplayName, member.DisplayContainer.ToString(), member.DisplayTarget));
        Assert.Equal((archive, "letters/notes.txt", ArchiveWriteFormat.Zip, 9L), (member.ArchivePath, member.MemberPath, member.ArchiveFormat, member.MemberLength));

        var server = records.Single(record => record.IsRemote);
        Assert.Equal(("notes.txt", "tester@server.example:/home/tester/notes.txt", "tester@server.example"),
            (server.DisplayName, server.DisplayContainer.ToString(), server.DisplayTarget));
    }

    [Fact]
    public void Display_texts_are_rendered_from_messages()
    {
        WriteBaseline(ArchiveBaseline);
        WriteBaseline(ServerBaseline);
        using var language = Loc.UseForTest("qps-ploc");
        var records = _store.LoadAll();
        string member = records.Single(record => !record.IsRemote).DisplayContainer, server = records.Single(record => record.IsRemote).DisplayContainer;
        Assert.StartsWith("[", member);
        Assert.EndsWith("]", member);
        Assert.Contains("letters/notes.txt", member);
        Assert.Contains(Path.Combine(_folder, "papers.zip"), member);
        Assert.DoesNotContain(" in ", member);
        // A place on a server has no words, so there is nothing to translate.
        Assert.Equal("tester@server.example:/home/tester/notes.txt", server);
    }
}
