using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
internal sealed class ChartPaletteFileTests
{
    private string _directory = null!;
    private string FilePath => Path.Combine(_directory, "palettes" + ChartPaletteFile.Extension);

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Directory.CreateTempSubdirectory("WinMon.Palettes.").FullName;
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Directory.Delete(_directory, true);
    }

    [Test]
    public void SingleAndBulkExportsRoundTripOriginalColorsWithFreshIdsAndUniqueNames()
    {
        var midnight = new NamedChartPalette(Guid.NewGuid(), "Midnight", ChartPalettes.Copy("Ocean", false));
        var ember = new NamedChartPalette(Guid.NewGuid(), "Ember",
            ChartPalettes.Copy("Classic", false) with { Temperature = "#C3AB4C" });
        var occupied = midnight with { Id = Guid.NewGuid(), Name = "midnight (2)" };

        ChartPaletteFile.Write(FilePath, [midnight]);
        var single = ChartPaletteFile.Read(FilePath, [midnight, occupied]).Single();
        Assert.That(single.Name, Is.EqualTo("Midnight (3)"));
        Assert.That(single.Id, Is.Not.EqualTo(midnight.Id));
        Assert.That(single.Colors, Is.EqualTo(midnight.Colors));
        Assert.That(File.ReadAllText(FilePath), Does.Not.Contain(midnight.Id.ToString()));

        ChartPaletteFile.Write(FilePath, [midnight, ember, midnight]);
        var bulk = ChartPaletteFile.Read(FilePath, []);
        Assert.That(bulk.Select(entry => entry.Name), Is.EqualTo(new[] { "Midnight", "Ember", "Midnight (2)" }));
        Assert.That(bulk.Select(entry => entry.Colors),
            Is.EqualTo(new[] { midnight.Colors, ember.Colors, midnight.Colors }));
        Assert.That(bulk.Select(entry => entry.Id).Distinct().Count(), Is.EqualTo(3));
        Assert.That(Directory.GetFiles(_directory), Is.EqualTo(new[] { FilePath }));
    }

    [Test]
    public void InvalidEntryAndUnsupportedVersionRejectEntireImport()
    {
        var valid = new NamedChartPalette(Guid.NewGuid(), "Night", ChartPalettes.Copy("Ocean", false));
        ChartPaletteFile.Write(FilePath,
            [valid, valid with { Name = "Other", Colors = valid.Colors with { Cpu = "#12" } }]);
        var exception = Assert.Throws<InvalidDataException>(() => ChartPaletteFile.Read(FilePath, [valid]));
        Assert.That(exception!.Message, Is.EqualTo(Strings.Format(Strings.PaletteFileInvalidEntry, 2)));

        var json = File.ReadAllText(FilePath).Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);
        File.WriteAllText(FilePath, json);
        exception = Assert.Throws<InvalidDataException>(() => ChartPaletteFile.Read(FilePath, [valid]));
        Assert.That(exception!.Message, Is.EqualTo(Strings.PaletteFileVersion));
    }

    [Test]
    public void ImportReportsTruncatedJsonAsAnInvalidPaletteFile()
    {
        File.WriteAllText(FilePath, """{"format":"winmon.chart-palettes","version":1,"palettes":[""");

        var exception = Assert.Throws<InvalidDataException>(() => ChartPaletteFile.Read(FilePath, []));

        Assert.That(exception!.Message, Is.EqualTo(Strings.PaletteFileInvalid));
    }

    [Test]
    public void ImportRejectsFilesOverItsByteLimit()
    {
        using (var file = File.Create(FilePath))
        {
            file.SetLength(ChartPaletteFile.MaxFileBytes + 1);
        }

        var exception = Assert.Throws<InvalidDataException>(() => ChartPaletteFile.Read(FilePath, []));
        Assert.That(exception!.Message, Is.EqualTo(Strings.PaletteFileTooLarge));
    }
}