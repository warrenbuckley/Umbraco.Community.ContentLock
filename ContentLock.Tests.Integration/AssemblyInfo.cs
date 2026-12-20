using Xunit;

// Each test class boots its own copy of ContentLock.Website. They share its content root, and on boot the Clean
// starter kit writes its views there, so two sites booting at once fail on files in use. Run the classes one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
