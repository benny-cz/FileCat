namespace FileCat.Localization.Tests.Support;

/// <summary>For tests that change what every text of the process depends on. They run after all others, one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessSettings
{
    public const string Name = "Process settings";
}
