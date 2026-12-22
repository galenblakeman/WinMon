using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
[Category("Integration")]
public sealed class ClaudeRegistrationTests
{
    private const string Hash = "3c0bcad9fa80";
    private string _directory = null!;
    private string _pathFolder = null!;
    private string _profile = null!;
    private string _roaming = null!;
    private string _local = null!;
    private string _target = null!;
    private string _records = null!;
    private string _configuration = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "WinMon Claude & Registration " + Guid.NewGuid().ToString("N"));
        _pathFolder = Path.Combine(_directory, "on path");
        _profile = Path.Combine(_directory, "user profile");
        _roaming = Path.Combine(_profile, "AppData", "Roaming");
        _local = Path.Combine(_profile, "AppData", "Local");
        _target = CreateFile(_directory, "install dir", "WinMon.Mcp.exe");
        _records = Path.Combine(_directory, "records.json");
        _configuration = Path.Combine(_directory, "claude.json");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [Test]
    public void LookupUsesEachLocationInOrder()
    {
        string[] expected =
        [
            CreateFile(_pathFolder, "claude.exe"),
            CreateFile(_pathFolder, "claude.cmd"),
            CreateFile(_pathFolder, "claude.ps1"),
            CreateFile(_profile, ".local", "bin", "claude.exe"),
            CreateFile(_roaming, "npm", "claude.cmd"),
            CreateBundled("2.1.354")
        ];

        foreach (var executable in expected)
        {
            Assert.That(Resolve().Path, Is.EqualTo(executable));
            File.Delete(executable);
        }

        Assert.That(Resolve().Path, Is.Null);
        Assert.That(Resolve().Diagnostic, Is.EqualTo("Claude Code CLI not found."));
    }

    [TestCase("2.1.99", "2.1.100")]
    [TestCase("2.9.0", "2.10.0")]
    [TestCase("9.0.0", "10.0.0")]
    public void BundledLookupComparesVersionsNumerically(string lower, string higher)
    {
        CreateBundled(lower);
        var expected = CreateBundled(higher);

        Assert.That(Resolve().Path, Is.EqualTo(expected));
    }

    [TestCase(@"AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude", Hash)]
    [TestCase(@"AppData\Roaming\Claude", Hash)]
    [TestCase(@"AppData\Roaming\Claude", "")]
    public void BundledLookupCoversOtherDesktopBuilds(string dataFolder, string hash)
    {
        CreateBundled("2.1.99");
        var expected = CreateFile(_profile, dataFolder, "claude-code", "2.1.100", hash, "claude.exe");

        Assert.That(Resolve().Path, Is.EqualTo(expected));
    }

    [Test]
    public void BundledLookupIgnoresUnexpectedContent()
    {
        var data = Path.Combine(_local, "Claude-Data");
        CreateFile(data, "claude_file");
        CreateFile(data, "claude_other", "claude-code");
        CreateFile(data, "claude_test", "claude-code", "latest", Hash, "claude.exe");
        CreateFile(data, "claude_test", "claude-code", "predownload-version");
        Directory.CreateDirectory(Path.Combine(data, "claude_test", "claude-code", "9.9.9", Hash));
        Directory.CreateDirectory(Path.Combine(data, "claude_test", "claude-code", "9.9.8", Hash, "claude.exe"));
        Assert.That(Resolve().Path, Is.Null);

        var expected = CreateBundled("2.1.354");
        Assert.That(Resolve().Path, Is.EqualTo(expected));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("relative")]
    public void UnusableFoldersAreSkipped(string? folder)
    {
        Assert.That(ClaudeDiscovery.Resolve(folder, folder, folder, folder).Path, Is.Null);
    }

    [Test]
    public void BatchLauncherReceivesArgumentsWithSpacesAndAmpersandsIntact()
    {
        var output = Path.Combine(_directory, "arguments.txt");
        var launcher = CreateFile(_roaming, "npm", "claude.cmd");
        File.WriteAllText(launcher, "@echo off\r\n>\"%~dp0..\\..\\..\\..\\arguments.txt\" (\r\nfor %%A in (%*) do echo %%~A\r\n)\r\n");

        var result = ProcessRunner.Run("claude", ["mcp", "add", "--", _target], _ => Resolve(),
            (path, arguments) => ProcessRunner.RunProcess(ProcessRunner.CreateStartInfo(path, arguments)));

        Assert.That(result.ExitCode, Is.Zero, result.Output + result.Diagnostic);
        Assert.That(File.ReadAllLines(output), Is.EqualTo(new[] { "mcp", "add", "--", _target }));
    }

    [Test]
    public void MissingCliIsReportedSeparately()
    {
        using var error = new StringWriter();

        var result = Registration([]).Register("claude", _target, error);

        Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.ClientUnavailable));
        Assert.That(error.ToString(), Does.Contain("Claude Code CLI not found.").And.Not.Contain("Claude Code CLI: "));
        Assert.That(File.Exists(_records), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FailingCliIsReportedWithItsPath(bool couldNotStart)
    {
        var cli = CreateBundled("2.1.354");
        using var error = new StringWriter();

        var result = Registration([], new ProcessResult(couldNotStart ? -1 : 1, "private", couldNotStart))
            .Register("claude", _target, error);

        Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Failed));
        Assert.That(error.ToString(), Does.EndWith("Claude Code CLI: " + cli + Environment.NewLine)
            .And.Not.Contain("private"));
        Assert.That(File.Exists(_configuration), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MatchingEntrySucceedsWithoutACliAndStaysUnowned(bool afterFailedAttempt)
    {
        WriteEntry(_target);
        if (afterFailedAttempt)
            File.WriteAllText(_records, JsonSerializer.Serialize(new[]
                { new InstallerRegistrationRecord("claude", _target, "") { Pending = true } }));
        var before = File.ReadAllText(_configuration);
        var calls = new List<string>();

        var registered = Registration(calls).Register("claude", _target, TextWriter.Null);
        var removed = Registration(calls).Unregister("claude", _target, TextWriter.Null);

        Assert.That(registered, Is.EqualTo(InstallerRegistrationExitCode.Success));
        Assert.That(removed, Is.EqualTo(afterFailedAttempt
            ? InstallerRegistrationExitCode.Conflict
            : InstallerRegistrationExitCode.Success));
        Assert.That(calls, Is.Empty);
        Assert.That(File.ReadAllText(_configuration), Is.EqualTo(before));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ConflictingOrCustomizedEntryIsNeverChanged(bool customized)
    {
        var cli = CreateBundled("2.1.354");
        WriteEntry(customized ? _target : Path.Combine(_directory, "other.exe"), customized ? "--custom" : null);
        var before = File.ReadAllText(_configuration);
        var calls = new List<string>();
        using var error = new StringWriter();

        var result = Registration(calls).Register("claude", _target, error);

        Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Conflict));
        Assert.That(error.ToString(), Does.Contain("Claude Code CLI: " + cli));
        Assert.That(calls, Is.Empty);
        Assert.That(File.ReadAllText(_configuration), Is.EqualTo(before));
        Assert.That(File.Exists(_records), Is.False);
    }

    [Test]
    public void UninstallFindsTheCliAgainAfterTheBundledVersionChanges()
    {
        var first = CreateBundled("2.1.99");
        var calls = new List<string>();
        Assert.That(Registration(calls).Register("claude", _target, TextWriter.Null),
            Is.EqualTo(InstallerRegistrationExitCode.Success));
        Assert.That(File.ReadAllText(_records), Does.Not.Contain("claude.exe"));

        Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(first))!, true);
        var second = CreateBundled("2.1.100");
        Assert.That(Registration(calls).Unregister("claude", _target, TextWriter.Null),
            Is.EqualTo(InstallerRegistrationExitCode.Success));

        Assert.That(calls, Is.EqualTo(new[] { first, second }));
        Assert.That(JsonNode.Parse(File.ReadAllText(_configuration))!["mcpServers"]!["winmon"], Is.Null);
        Assert.That(File.Exists(_records), Is.False);
    }

    private ExecutableResolution Resolve()
    {
        return ClaudeDiscovery.Resolve(_pathFolder, _profile, _roaming, _local);
    }

    private InstallerRegistration Registration(List<string> calls, ProcessResult? failure = null)
    {
        return new InstallerRegistration((command, arguments) => ProcessRunner.Run(command, arguments,
            _ => Resolve(), (path, args) =>
            {
                calls.Add(path);
                if (failure is not null) return failure;
                if (args[1] == "add") WriteEntry(args[^1]);
                else File.WriteAllText(_configuration, "{\"mcpServers\":{}}");
                return new ProcessResult(0, "");
            }), _records, _configuration, claudeCli: () => Resolve().Path);
    }

    private void WriteEntry(string command, params string?[] arguments)
    {
        File.WriteAllText(_configuration, JsonSerializer.Serialize(new
        {
            mcpServers = new
            {
                winmon = new { type = "stdio", command, args = arguments.OfType<string>(), env = new { } }
            }
        }));
    }

    private string CreateBundled(string version)
    {
        return CreateFile(_local, "Claude-Data", "claude_pzs8sxrjxfjjc", "claude-code", version, Hash, "claude.exe");
    }

    private static string CreateFile(params string[] parts)
    {
        var file = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "fixture");
        return file;
    }
}
