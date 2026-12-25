namespace FileCat.Platform.Windows.Elevation;

/// <summary>What the administrator helper is wanted for: it words why the helper is not available.</summary>
public enum BrokerPurpose
{
    /// <summary>Doing a file operation again as administrator.</summary>
    AdministratorOperations,
    /// <summary>Reading a drive directly, to find deleted files.</summary>
    DirectDriveReading,
}
