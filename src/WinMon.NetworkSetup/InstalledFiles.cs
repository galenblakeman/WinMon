using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMon.NetworkSetup;

internal static class InstalledFiles
{
    internal const string FileName = "installed-files.json";
#if COLLECTION_SETUP
    private const string Owner = "WinMonCollection.v1";
#elif SENSOR_SETUP
    private const string Owner = "WinMonSensorMonitor.v1";
#else
    private const string Owner = "WinMonNetworkMonitor.v1";
#endif

    internal static void Write(string root)
    {
        var files = ProtectedInstallation.Tree(root).OfType<FileInfo>()
            .Select(file => Path.GetRelativePath(root, file.FullName)).ToArray();
        var manifest = new InstalledFileList(Owner, files);
        using var stream = ProtectedInstallation.CreateFile(Path.Combine(root, FileName), FileMode.CreateNew,
            FileAccess.Write, FileShare.None);
        stream.Write(JsonSerializer.SerializeToUtf8Bytes(manifest, InstallationJsonContext.Default.InstalledFileList));
        stream.Flush(true);
    }

    internal static IReadOnlyList<FileSystemInfo> Validate(string root)
    {
        return Validate(root, false, out _);
    }

    internal static IReadOnlyList<FileSystemInfo> Validate(string root, bool allowMissing, out bool complete)
    {
        var tree = ProtectedInstallation.Tree(root);
        var path = Path.Combine(root, FileName);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        complete = ValidateContents(ReadList(stream),
            tree.OfType<FileInfo>().Select(file => Path.GetRelativePath(root, file.FullName)),
            tree.OfType<DirectoryInfo>().Select(directory => Path.GetRelativePath(root, directory.FullName)),
            allowMissing);
        return tree;
    }

    internal static InstalledFileList ReadList(Stream stream)
    {
        if (stream.Length is <= 0 or > 64 * 1024) throw new InvalidDataException("Invalid installed file list.");
        return JsonSerializer.Deserialize(stream, InstallationJsonContext.Default.InstalledFileList)
               ?? throw new InvalidDataException("Missing installed file list.");
    }

#if COLLECTION_SETUP
    // Only the explicitly marked, administrator-protected developer installation may
    // bypass an absent inventory. Never synthesize an inventory or delete this tree.
    internal static bool IsLegacyCollection(string root)
    {
        if (File.Exists(Path.Combine(root, FileName))) return false;
        var tree = ProtectedInstallation.Tree(root);
        var marker = tree.OfType<FileInfo>().SingleOrDefault(file =>
            file.FullName.Equals(Path.Combine(root, "unsigned-local-test.txt"), StringComparison.OrdinalIgnoreCase));
        if (marker is null) return false;
        if (marker.Length is <= 0 or > 128 || File.ReadAllText(marker.FullName).Trim() !=
            "Unsigned developer test; managed by artifacts/local-collection-test/Service.ps1")
            throw new InvalidDataException("Unrecognized collection installation marker.");
        if (!File.Exists(Path.Combine(root, SetupPaths.ServiceExecutableName)))
            throw new InvalidDataException("The developer collection executable is missing.");
        _ = AuthorizationPolicy.Load(Path.Combine(root, SetupPaths.PolicyFileName));
        return true;
    }
#endif

    internal static bool ValidateContents(InstalledFileList manifest, IEnumerable<string> files,
        IEnumerable<string> directoryNames, bool allowMissing)
    {
        var expected = ValidateList(manifest);
        var actual = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var complete = actual.SetEquals(expected);
        if (!actual.Contains(FileName) || !actual.IsSubsetOf(expected) || (!allowMissing && !complete))
            throw new InvalidDataException("Installation contains missing or unrelated files.");
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "." };
        foreach (var file in expected)
            for (var parent = Path.GetDirectoryName(file);
                 !string.IsNullOrEmpty(parent);
                 parent = Path.GetDirectoryName(parent))
                directories.Add(parent);
        if (directoryNames.Any(directory => !directories.Contains(directory)))
            throw new InvalidDataException("Installation contains unrelated directories.");
        return complete;
    }

    internal static HashSet<string> ValidateList(InstalledFileList manifest)
    {
        if (manifest.Owner != Owner || manifest.Files is null || manifest.Files.Length is < 3 or > 4095)
            throw new InvalidDataException("Invalid installed file list.");
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FileName };
        foreach (var file in manifest.Files)
            if (!result.Add(PackageExtraction.ValidateEntryName(file)))
                throw new InvalidDataException("Duplicate installed file.");
        if (!result.Contains(SetupPaths.ServiceExecutableName) || !result.Contains(SetupPaths.SetupExecutableName) ||
            !result.Contains(SetupPaths.PolicyFileName))
            throw new InvalidDataException("Incomplete installed file list.");
        return result;
    }
}

internal sealed record InstalledFileList(string Owner, string[] Files);

[JsonSerializable(typeof(InstalledFileList))]
internal sealed partial class InstallationJsonContext : JsonSerializerContext;
