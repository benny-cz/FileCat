using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>The complete inventory cannot fit a requested finite cap; no partial inventory was published.</summary>
internal sealed class AnalysisInventoryWriteLimitException : IOException
{
    internal AnalysisInventoryWriteLimitException(long maximumBytes) : this(AnalysisMsg.InventoryExceedsByteLimitText, maximumBytes) { }
    private AnalysisInventoryWriteLimitException(LocalizedText text, long maximumBytes) : base(text.ToString())
    {
        MaximumBytes = maximumBytes;
        Fault.Attach(this, text);
    }
    internal long MaximumBytes { get; }
}
