using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;

namespace FileCat.Core.Tests;

/// <summary>Bounded metadata-only CAB assessments for planner limits that cannot allocate a cabinet-sized test input.</summary>
internal static class CabPlanFixtures
{
    internal sealed record File(string Name, long Length, ushort Attributes = 0x20,
        ushort Date = 0x5C2F, ushort Time = 0x6C5D);
    internal sealed record Folder(ushort Method, uint Size, long RunBytes,
        int BlocksWithoutChecksum, params File[] Files);

    internal static ArchiveAssessment Forged(long sourceLength, params Folder[] folders)
    {
        var members = new List<ArchiveManifestMember>();
        var featureFolders = new List<(ushort TypeCompress, ushort CCFData, uint Size, ushort Files)>();
        var witnesses = new List<ArchiveCabFolderWitness>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < folders.Length; index++)
        {
            var folder = folders[index];
            if (folder.Files.Sum(file => file.Length) != folder.Size)
                throw new ArgumentException("The forged CAB folder size must equal its files.");
            ushort blocks = checked((ushort)((folder.Size + CabFormat.FrameBytes - 1L) / CabFormat.FrameBytes));
            featureFolders.Add((folder.Method, blocks, folder.Size, checked((ushort)folder.Files.Length)));
            witnesses.Add(new(Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(index))),
                folder.RunBytes, folder.BlocksWithoutChecksum, 0));
            foreach (var file in folder.Files)
            {
                byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(file.Name);
                int occurrence = occurrences.GetValueOrDefault(file.Name);
                occurrences[file.Name] = occurrence + 1;
                members.Add(new(file.Name, ArchiveMemberType.File, occurrence, file.Length,
                    Convert.ToHexString(SHA256.HashData(file.Length == 0 ? [] : [1])),
                    ArchiveCabMetadata.Encode(file.Attributes, file.Date, file.Time, nameBytes)));
            }
        }
        byte[] features = ArchiveCabFeatures.Encode(false, 0, 0, 0, 0, 0, 0, [], featureFolders);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        var manifest = new ArchiveWriteManifest(profile, members, features);
        string revision = Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(sourceLength)));
        return new(manifest, revision, sourceLength, revision)
        { FolderWitnesses = witnesses.AsReadOnly() };
    }
}
