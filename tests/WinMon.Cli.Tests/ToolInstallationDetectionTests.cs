using NUnit.Framework;
using WinMon.Tests;
using WinMon.Updates;

namespace WinMon.Cli.Tests;

[TestFixture]
public sealed class ToolInstallationDetectionTests : ToolInstallationDetectionTestsBase
{
    private protected override ToolUpdateProduct Template => ToolUpdateProduct.Cli;
}