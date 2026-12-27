using Xunit;

// WPF tests share a single STA Dispatcher and window focus; run test collections sequentially
// for deterministic CI runs on Windows runners.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
