using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.Jobs;

namespace FileCat.Core.Tests;

public sealed class CopyReceiptScanTests
{
    [Fact]
    public void Interrupted_copy_reports_capped_and_unsupported_receipts_without_generic_cleanup()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Directory.CreateTempSubdirectory("filecat-copy-receipts-").FullName;
        try
        {
            var lines = new StringBuilder();
            Add(new JsonObject
            {
                ["t"] = "begin", ["kind"] = "Copy", ["title"] = "Reviewed copy", ["sourceCount"] = 1,
                ["sources"] = new JsonArray("/tmp/source"), ["dest"] = "/tmp/destination", ["copyReviewVersion"] = 1,
            });
            Add(new JsonObject
            {
                ["t"] = "copy-artifact", ["v"] = 2, ["src"] = "/tmp/source", ["dst"] = "/tmp/destination",
                ["path"] = "/tmp/destination/newer", ["identity"] = "newer",
            });
            for (int i = 0; i <= RecoverableTransferIntent.RootLimit; i++)
            {
                Add(new JsonObject
                {
                    ["t"] = "copy-artifact", ["v"] = 1, ["src"] = "/tmp/source", ["dst"] = "/tmp/destination",
                    ["path"] = $"/tmp/destination/file-{i}", ["identity"] = $"artifact-{i}",
                });
                Add(new JsonObject
                {
                    ["t"] = "copy-anonymous", ["v"] = 1, ["src"] = "/tmp/source", ["dst"] = "/tmp/destination",
                    ["identity"] = $"unnamed-{i}",
                });
            }
            File.WriteAllText(Path.Join(root, "job-receipts.fcj"), lines.ToString());

            var job = Assert.Single(JournalRecovery.Scan(root, prune: false));
            Assert.True(job.IsReviewedLocalCopy);
            Assert.Equal(RecoverableTransferIntent.RootLimit, job.CopyArtifacts.Count);
            Assert.Equal(RecoverableTransferIntent.RootLimit, job.AnonymousCopies.Count);
            Assert.True(job.CopyArtifactsCut);
            Assert.True(job.AnonymousCopiesCut);
            Assert.True(job.CopyReceiptsInvalid);
            Assert.True(JournalRecovery.ReviewCopies(job).LimitReached);
            Assert.Empty(JournalRecovery.ReviewCopies(job).Incomplete);

            void Add(JsonObject node)
            {
                string json = node.ToJsonString();
                uint checksum = Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json));
                lines.Append(checksum.ToString("X8")).Append(' ').Append(json).Append('\n');
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
