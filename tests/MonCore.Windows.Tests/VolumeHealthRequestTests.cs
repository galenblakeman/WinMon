using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class VolumeHealthRequestTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("C")]
    [TestCase("C:\\")]
    [TestCase("1:")]
    [TestCase("C;")]
    public void InvalidVolumeIsRejectedBeforeNativeSampling(string? volume)
    {
        var error = Assert.ThrowsAsync<ArgumentException>(async () =>
            await WindowsResourceSampler.ReadVolumeHealthAsync(volume!, CancellationToken.None));
        Assert.That(error!.ParamName, Is.EqualTo("volume"));
    }

    [Test]
    public void CancelledRequestStopsBeforeNativeSampling()
    {
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await WindowsResourceSampler.ReadVolumeHealthAsync("C:", new CancellationToken(true)));
    }
}
