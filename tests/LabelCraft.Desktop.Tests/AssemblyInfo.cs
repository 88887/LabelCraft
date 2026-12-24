using Xunit;

// WPF Application.LoadComponent / BAML PackagePart resource loading is not thread-safe across concurrent STA threads.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
