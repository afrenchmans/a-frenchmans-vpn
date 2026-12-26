using Xunit;

// Stage6 tests exercise process-wide UI singletons (LocalizationService, settings paths,
// WPF Application state), so running test classes in parallel makes assertions flaky.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
