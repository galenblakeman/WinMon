using System.Net.NetworkInformation;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[SetUICulture("de-DE")]
public sealed class ConnectionStateCharacterizationTests
{
    [TestCase(TcpState.Closed, "ConnectionsTcpStateClosed")]
    [TestCase(TcpState.SynSent, "ConnectionsTcpStateSynSent")]
    [TestCase(TcpState.SynReceived, "ConnectionsTcpStateSynReceived")]
    [TestCase(TcpState.FinWait1, "ConnectionsTcpStateFinWait1")]
    [TestCase(TcpState.FinWait2, "ConnectionsTcpStateFinWait2")]
    [TestCase(TcpState.CloseWait, "ConnectionsTcpStateCloseWait")]
    [TestCase(TcpState.Closing, "ConnectionsTcpStateClosing")]
    [TestCase(TcpState.LastAck, "ConnectionsTcpStateLastAck")]
    [TestCase(TcpState.TimeWait, "ConnectionsTcpStateTimeWait")]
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
