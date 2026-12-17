// Several tests start whole services and some send a hundred requests at once with a three-second budget.
// Run side by side they starve each other of threads and fail at random, so classes run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
