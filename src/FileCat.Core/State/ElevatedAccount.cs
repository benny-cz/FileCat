namespace FileCat.Core.State;

/// <summary>What a FileCat process runs as when it is elevated: an administrator on Windows, root on Linux and macOS.</summary>
public enum ElevatedAccount
{
    Administrator,
    Root,
}
