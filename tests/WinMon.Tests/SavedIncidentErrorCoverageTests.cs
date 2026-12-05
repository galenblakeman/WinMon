using System.Text.Json;
using NUnit.Framework;
using WinMon.Controls;

namespace WinMon.Tests;

public sealed class SavedIncidentErrorCoverageTests
{
    [Test]
    public void ReadErrorFilterAcceptsSupportedFailuresAndDerivedTypes()
    {
        Exception[] accepted =
        [
            new IOException(), new UnauthorizedAccessException(), new JsonException(),
            new InvalidDataException(), new ArgumentException(), new NotSupportedException(),
            new OverflowException(), new FileNotFoundException(), new ArgumentNullException()
        ];
        foreach (var failure in accepted)
            Assert.That(FlightRecorderWindow.IsSavedIncidentReadError(failure), Is.True,
                failure.GetType().Name);
    }

    [Test]
    public void ReadErrorFilterLeavesUnexpectedFailuresUnhandled()
    {
        Assert.That(FlightRecorderWindow.IsSavedIncidentReadError(new InvalidOperationException()), Is.False);
        Assert.That(FlightRecorderWindow.IsSavedIncidentReadError(new OperationCanceledException()), Is.False);
    }
}
