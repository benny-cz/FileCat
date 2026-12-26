namespace FileCat.App.Views;

/// <summary>Which of two items with one name a sentence is about, and whether that one was changed later than the other.</summary>
internal enum ConflictSide { Incoming, IncomingNewer, Existing, ExistingNewer }
