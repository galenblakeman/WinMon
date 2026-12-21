using System.Net.NetworkInformation;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[SetUICulture("de-DE")]
public sealed class ConnectionStateCharacterizationTests
{
    [TestCase(TcpState.Listen, "ConnectionsTcpStateListen")]
    [TestCase(TcpState.Established, "ConnectionsTcpStateEstablished")]
    [TestCase(TcpState.DeleteTcb, "ConnectionsTcpStateDeleteTcb")]
    [TestCase(null, "MissingReading")]
    [TestCase(TcpState.Unknown, "MissingReading")]
    [TestCase((TcpState)13, "MissingReading")]
    public void StateLabelsAreLocalizedAndUnknownStatesReadAsMissing(TcpState? state, string resourceKey)
    {
        Assert.That(TableMetricText.ConnectionState(state), Is.EqualTo(Strings.ResourceManager.GetString(resourceKey)));
    }
}
