using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>An explicitly selected native output, with private unpublished bytes and create-new publication only.</summary>
public abstract class AnalysisExportDestination : IAnalysisScratchOwned
{
    internal AnalysisExportDestination() { }
    internal abstract Stream Stream { get; }
    internal abstract void Verify();
    internal abstract (UInt128 Capacity, UInt128 Available) Space();
    internal abstract void FlushDurable();
    internal abstract void PublishNew(string name);
    public abstract void Dispose();

    public static void ValidateFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!Path.IsPathFullyQualified(folder) || folder.Contains('\0') || !AnalysisPrivateInventoryStore.WellFormedText(folder) ||
            System.Text.Encoding.UTF8.GetByteCount(folder) > AnalysisLimits.LocatorBytes ||
            folder.Split(Path.DirectorySeparatorChar).Any(component => component is "." or ".."))
            throw Fault.New<ArgumentException>(AnalysisMsg.ChooseAbsoluteLocalOutputFolderWhoseText);
    }
    public static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 120 || !AnalysisNames.IsOrdinaryChild(name, windows: true) ||
            !AnalysisPrivateInventoryStore.WellFormedText(name) || System.Text.Encoding.UTF8.GetByteCount(name) > 240 ||
            name.StartsWith(".", StringComparison.Ordinal) || ReportFormatOf(name) is null && !new[] { ".fcdsa", ".fcdsc", ".jsonl", ".svg", ".png" }.Any(extension => name.EndsWith(extension, StringComparison.Ordinal)))
            throw Fault.New<ArgumentException>(AnalysisMsg.ChoosePortableOutputFilenameWithSelectedText);
    }

    /// <summary>
    /// L-27: the human report format a filename's extension selects, in any letter case: .md Markdown, .html or .htm HTML,
    /// .csv CSV; null for any other name.
    /// </summary>
    public static AnalysisReportFormat? ReportFormatOf(string name) =>
        name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? AnalysisReportFormat.Markdown
        : name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ? AnalysisReportFormat.Html
        : name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? AnalysisReportFormat.Csv
        : null;
}

public sealed record AnalysisExportReceipt(string Name, long Bytes);
public sealed class AnalysisExportTargetExistsException : IOException
{
    public AnalysisExportTargetExistsException(string name, Exception inner) : this(AnalysisMsg.OutputNameAlreadyExistsText, name, inner) { }
    private AnalysisExportTargetExistsException(LocalizedText text, string name, Exception inner) : base(text.ToString(), inner)
    {
        OutputName = name;
        Fault.Attach(this, text);
    }
    public string OutputName { get; }
}

/// <summary>Complete output reached its new name, but its final binding/durability or release is unconfirmed. Never replace on retry.</summary>
public sealed class AnalysisExportUncertainException : IOException
{
    public AnalysisExportUncertainException(string name, Exception inner) : this(AnalysisMsg.OutputPublicationUncertainText, name, inner) { }
    private AnalysisExportUncertainException(LocalizedText text, string name, Exception inner) : base(text.ToString(), inner)
    {
        OutputName = name;
        Fault.Attach(this, text);
    }
    public string OutputName { get; }
}

internal interface IAnalysisInventoryWriteSink
{
    Stream Stream { get; }
    void FlushBatch();
}
