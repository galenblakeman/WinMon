using System.IO.Compression;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class PackageExtractionTests
{
    private static readonly string Service = SetupPaths.ServiceExecutableName;
    private static readonly string[] ProvisionedNames = ["allowed-users.json", SetupPaths.SetupExecutableName, "installed-files.json"];

    [TestCaseSource(nameof(ProvisionedNames))]
    [Category("Integration")]
    public void ExtractServiceArchive_RejectsProvisionedState(string name)
    {
        using var archive = Archive((Service, "service"), (name, "injected"));
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        try
        {
            Assert.That(() => Extract(archive, root), Throws.TypeOf<InvalidDataException>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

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

    [Test]
    [Category("Integration")]
    public void ExtractServiceArchive_RejectsCaseCollisionsBeforeWritingSecondFile()
    {
        using var archive = Archive((Service, "a"), (Service.ToLowerInvariant(), "b"));
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        try
        {
            Assert.That(() => Extract(archive, root), Throws.InstanceOf<InvalidDataException>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    [Category("Integration")]
    public void ExtractServiceArchive_ExtractsBoundedRelativeTree()
    {
        using var archive = Archive((Service, "service"), ("runtime/dep.dll", "dependency"));
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        try
        {
            Extract(archive, root);
            Assert.That(File.ReadAllText(Path.Combine(root, "runtime", "dep.dll")), Is.EqualTo("dependency"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    [Category("Integration")]
    public void ExtractServiceArchive_UsesCreationFactoriesForEveryStageChild()
    {
        using var archive = Archive((Service, "service"), ("runtime/dep.dll", "dependency"));
        var root = Path.Combine(Path.GetTempPath(), $"WinMon-network-setup-{Guid.NewGuid():N}");
        var directories = new List<string>();
        var files = new List<string>();
        try
        {
            PackageExtraction.ExtractServiceArchive(archive, root,
                path =>
                {
                    directories.Add(path);
                    Directory.CreateDirectory(path);
                },
                path =>
                {
                    files.Add(path);
                    return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                });
            Assert.That(directories, Does.Contain(root));
            Assert.That(directories, Does.Contain(Path.Combine(root, "runtime")));
            Assert.That(files,
                Is.EquivalentTo(new[]
                    { Path.Combine(root, Service), Path.Combine(root, "runtime", "dep.dll") }));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static MemoryStream Archive(params (string Name, string Value)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (name, value) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(value);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private static void Extract(Stream archive, string root)
    {
        PackageExtraction.ExtractServiceArchive(archive, root,
            path => { Directory.CreateDirectory(path); },
            path => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
    }
}
