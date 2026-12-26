namespace FileCat.Core.Jobs;

/// <summary>Whether the administrator helper went on, and if not, whose decision that was.</summary>
public enum RefusalKind
{
    None,

    /// <summary>The person closed the helper's window without approving the plan.</summary>
    Declined,

    /// <summary>The helper would not run the plan.</summary>
    Refused,
}
