using NUnit.Framework;
using WinMon.Tests;
using WinMon.Updates;

namespace WinMon.Mcp.Tests;

[TestFixture]
public sealed class ToolInstallationDetectionTests : ToolInstallationDetectionTestsBase
{
    private protected override ToolUpdateProduct Template => ToolUpdateProduct.Mcp;
}