using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestCollectionOrderer(typeof(CodexMobile.Tests.WindowsCollectionOrderer))]

namespace CodexMobile.Tests;

public sealed class WindowsCollectionOrderer : ITestCollectionOrderer
{
    public IReadOnlyCollection<TCollection> OrderTestCollections<TCollection>(
        IReadOnlyCollection<TCollection> testCollections) where TCollection : ITestCollection
    {
        var randomized = DefaultTestCollectionOrderer.Instance.OrderTestCollections(testCollections);
        if (!OperatingSystem.IsWindows()) return randomized;

        // These long collections start many independent hosts. Start them while
        // other workers still have work, retaining xUnit order within each group.
        return randomized.OrderByDescending(collection => collection.TestCollectionDisplayName is
            nameof(NativeDesktopQueueAdmissionTests) or nameof(SharedNativeQuestionRouteTests)).ToArray();
    }
}
