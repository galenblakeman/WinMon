namespace WinMon.Controls;

/// <summary>Localized names for well-known crash exception codes; shared with the CLI.</summary>
internal static class CrashExceptionText
{
    internal static string? Name(uint? code)
    {
        return code switch
        {
            0xC0000005 => Strings.FlightRecorderCrashAccessViolation,
            0xC0000409 => Strings.FlightRecorderCrashStackBufferOverrun,
            0xE0434352 => Strings.FlightRecorderCrashUnhandledDotNetException,
            _ => null
        };
    }
}
