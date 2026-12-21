using System.Net.NetworkInformation;

namespace WinMon.Controls;

/// <summary>Display table measurements in a unit chosen for each value.</summary>
internal static class TableMetricText
{
    internal static string Percent(double? value) =>
        value is { } number ? Strings.Format(Strings.PercentOneDecimal, number) : Strings.MissingReading;

    internal static string Memory(ulong bytes)
    {
        double value = bytes;
        var format = Strings.TableBytes;
        if (bytes >= 1_099_511_627_776)
        {
            value /= 1_099_511_627_776d;
            format = Strings.TableTiB;
        }
        else if (bytes >= 1_073_741_824)
        {
            value /= 1_073_741_824d;
            format = Strings.TableGiB;
        }
        else if (bytes >= 1_048_576)
        {
            value /= 1_048_576d;
            format = Strings.TableMiB;
        }
        else if (bytes >= 1024)
        {
            value /= 1024d;
            format = Strings.TableKiB;
        }

        return Strings.Format(format, value);
    }

    internal static string IoRate(double bytesPerSecond)
    {
        return Strings.Format(Strings.TablePerSecond, UsageText.Bytes(bytesPerSecond));
    }

    /// <summary>Localized TCP state; UDP, unknown and out-of-range states read as missing.</summary>
    internal static string ConnectionState(TcpState? state)
    {
        return state switch
        {
            TcpState.Closed => Strings.ConnectionsTcpStateClosed,
            TcpState.Listen => Strings.ConnectionsTcpStateListen,
            TcpState.SynSent => Strings.ConnectionsTcpStateSynSent,
            TcpState.SynReceived => Strings.ConnectionsTcpStateSynReceived,
            TcpState.Established => Strings.ConnectionsTcpStateEstablished,
            TcpState.FinWait1 => Strings.ConnectionsTcpStateFinWait1,
            TcpState.FinWait2 => Strings.ConnectionsTcpStateFinWait2,
            TcpState.CloseWait => Strings.ConnectionsTcpStateCloseWait,
            TcpState.Closing => Strings.ConnectionsTcpStateClosing,
            TcpState.LastAck => Strings.ConnectionsTcpStateLastAck,
            TcpState.TimeWait => Strings.ConnectionsTcpStateTimeWait,
            TcpState.DeleteTcb => Strings.ConnectionsTcpStateDeleteTcb,
            _ => Strings.MissingReading
        };
    }
}