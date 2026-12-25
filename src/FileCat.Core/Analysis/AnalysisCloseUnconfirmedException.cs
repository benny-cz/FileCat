using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

/// <summary>An existing analysis owner could not confirm release. Do not reclaim its session admission.</summary>
public sealed class AnalysisCloseUnconfirmedException : IOException
{
    public AnalysisCloseUnconfirmedException(Exception inner) : this(AnalysisMsg.AnalysisResourceNotConfirmedClosedText, inner) { }
    private AnalysisCloseUnconfirmedException(LocalizedText text, Exception inner) : base(text.ToString(), inner) => Fault.Attach(this, text);

    internal static AnalysisCloseUnconfirmedException From(Exception error) => error as AnalysisCloseUnconfirmedException ?? new(error);

    /// <summary>Includes publication/operation wrappers that retain a resource-close failure as evidence.</summary>
    public static bool IsPresent(Exception? error)
    {
        if (error is AnalysisCloseUnconfirmedException) return true;
        if (error is AggregateException aggregate) return aggregate.InnerExceptions.Any(IsPresent);
        return error?.InnerException is { } inner && IsPresent(inner);
    }
}
