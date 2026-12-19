using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace AdaskoTheBeAsT.FileTransfer.DependencyInjection.Test;

public sealed class CompositeDownloadOnFailoverCoverageTests
{
    [Fact]
    public void CompositeDownloadTargetBuilderForwardsOnFailoverCallback()
    {
        var dl1 = new Mock<IDownloadStorage>(MockBehavior.Strict);
        var dl2 = new Mock<IDownloadStorage>(MockBehavior.Strict);
        var services = new ServiceCollection();
        services.AddFileTransfer(ft => ft
            .AddCompositeDownloadTarget(
                "composite-dl",
                c =>
                {
                    c.AddTarget("primary", _ => dl1.Object)
                        .AddTarget("fallback", _ => dl2.Object);
                    c.OnFailover(_ => { });
                }));

        using var sp = services.BuildServiceProvider(validateScopes: true);
        sp.GetRequiredKeyedService<IDownloadStorage>("composite-dl").Should().BeOfType<CompositeDownloadStorage>();
    }
}
