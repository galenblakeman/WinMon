using System.Security.Cryptography;

namespace WinMon.Tests;

internal static class TestUpdateSigningKey
{
    private static readonly Lazy<RSAParameters> Parameters = new(() =>
    {
        using var key = RSA.Create(2048);
        return key.ExportParameters(includePrivateParameters: true);
    });

    internal static RSA Create() => RSA.Create(Parameters.Value);
}
