using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class PackageExtractionTests
{
    [TestCase("../WinMon.NetworkService.exe")]
    [TestCase("dir/../WinMon.NetworkService.exe")]
    [TestCase("C:/WinMon.NetworkService.exe")]
    [TestCase("\\server\\share")]
    [TestCase("NUL.dll")]
    [TestCase("x/COM1")]
    [TestCase("x/evil. ")]
    public void ValidateEntryName_RejectsUnsafeOrAliasedPaths(string path)
    {
        Assert.That(() => PackageExtraction.ValidateEntryName(path), Throws.InstanceOf<InvalidDataException>());
    }
}
