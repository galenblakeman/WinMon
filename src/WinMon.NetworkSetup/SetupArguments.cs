using System.Security.Cryptography;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

internal sealed record SetupArguments(string? PipeName, byte[]? Token, bool Uninstall, string? RevokeUser)
{
    internal bool Batch { get; init; }

    internal static SetupArguments Parse(string[] args)
    {
        if (args.Length == 5 && args[0] == "--batch" && args[1] == "--pipe" && args[3] == "--token" &&
            ServiceSetupBatchWire.IsPipe(args[2], ServiceSetupBatchWire.PipePrefix) &&
            ServiceSetupBatchWire.IsHex(args[4], 64))
            return new SetupArguments(args[2], Convert.FromHexString(args[4]), false, null) { Batch = true };
        if (args.Length == 1 && string.Equals(args[0], "--uninstall", StringComparison.Ordinal))
            return new SetupArguments(null, null, true, null);
#if !COLLECTION_SETUP
        if (args.Length == 2 && string.Equals(args[0], "--revoke-user", StringComparison.Ordinal))
            return new SetupArguments(null, null, false, AuthorizationPolicy.ValidateSid(args[1]));
#endif
        if (args.Length != 4 || !string.Equals(args[0], "--pipe", StringComparison.Ordinal) ||
            !string.Equals(args[2], "--token", StringComparison.Ordinal) || !IsPipeName(args[1]))
            throw new ArgumentException("Invalid setup invocation.");

        var tokenText = args[3];
        if (tokenText.Length != 64 || tokenText.Any(static c => !Uri.IsHexDigit(c)))
            throw new ArgumentException("Invalid setup invocation.");
        return new SetupArguments(args[1], Convert.FromHexString(tokenText), false, null);
    }

    internal bool MatchesToken(string token)
    {
        return Token is { Length: 32 } && token.Length == 64 &&
               token.All(Uri.IsHexDigit) &&
               CryptographicOperations.FixedTimeEquals(Token, Convert.FromHexString(token));
    }

    private static bool IsPipeName(string value)
    {
#if COLLECTION_SETUP
        const string prefix = "WinMon.CollectionSetup.";
#elif SENSOR_SETUP
        const string prefix = "WinMon.SensorSetup.";
#else
        const string prefix = "WinMon.NetworkSetup.";
#endif
        return value.Length == prefix.Length + 32 && value.StartsWith(prefix, StringComparison.Ordinal) &&
               value.AsSpan(prefix.Length).ToString().All(Uri.IsHexDigit);
    }
}
