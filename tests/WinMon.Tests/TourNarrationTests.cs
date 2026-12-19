using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

public sealed class TourNarrationTests
{
    [Test]
    [Category("Integration")]
    [Apartment(ApartmentState.STA)]
    public void EmptyNarrationPurgesTheLocalVoiceQueueAndCanBeDisposed()
    {
        using var narration = new TourNarration();
        Assert.That(narration.IsSpeaking, Is.False);
        if (!narration.Read("")) Assert.Ignore("The Windows SAPI voice is unavailable.");

        narration.Stop();
        narration.Dispose();

        Assert.That(narration.IsSpeaking, Is.False);
    }
}
