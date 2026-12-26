namespace FileCat.Core.Verification;

/// <summary>How far gpg trusts that a key belongs to the person it names (its TRUST_… status lines).</summary>
internal enum KeyTrust
{
    /// <summary>gpg said nothing about the key.</summary>
    Unknown,
    UltimatelyTrusted,
    FullyTrusted,
    MarginallyTrusted,
    NotCertifiedAsTrusted,
    MarkedNeverToBeTrusted,
}
