// The code under test reads configuration from process-wide environment variables (and the calendar function uses the
// working directory), so tests run sequentially and each one sets exactly the variables it needs via EnvironmentScope.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
