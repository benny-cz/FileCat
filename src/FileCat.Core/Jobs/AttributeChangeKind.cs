namespace FileCat.Core.Jobs;

/// <summary>What a change of attributes and times covers: the selector of the texts that say so.</summary>
internal enum AttributeChangeKind { AttributesAndTimes, Attributes, FileTimes, ModifiedTime, CreationTime }
