namespace FileCat.Localization.Tool;

/// <summary>What a verb needs is not on this machine: exit code 3, with this message alone.</summary>
internal sealed class ToolFailure(string message) : Exception(message);
