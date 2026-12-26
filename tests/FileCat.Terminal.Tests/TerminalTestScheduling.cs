// Native file jobs, listing retirement and short UI deadlines share the test host's disk and thread pool.
// Keep independent terminal fixtures concurrent without letting a large suite starve those deadlines.
[assembly: CollectionBehavior(MaxParallelThreads = 2)]
