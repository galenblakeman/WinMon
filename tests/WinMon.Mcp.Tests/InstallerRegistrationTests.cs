using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace WinMon.Mcp.Tests;

[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class InstallerRegistrationTests
{
    private string _directory = null!;
    private string _target = null!;
    private string _recordPath = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "WinMon-McpRegistration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _target = Path.Combine(_directory, "WinMon.Mcp.exe");
        File.WriteAllText(_target, "test");
        _recordPath = Path.Combine(_directory, "records.json");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [Test]
    public void RegisterAddsAbsentCodexEntryAndRecordsOnlyTheInstalledPath()
    {
        var calls = new List<IReadOnlyList<string>>();
        var registration = new InstallerRegistration((_, arguments) =>
        {
            calls.Add(arguments);
            return arguments[1] != "get"
                ? new ProcessResult(0, "added")
                : calls.Count == 1
                    ? new ProcessResult(1, "Error: No MCP server named 'winmon' found.")
                    : new ProcessResult(0, CodexEntry(_target));
        }, _recordPath);

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Success));
            Assert.That(calls, Has.Count.EqualTo(3));
            Assert.That(calls[1], Is.EqualTo(new[] { "mcp", "add", "winmon", "--", _target }));
            Assert.That(File.ReadAllText(_recordPath), Does.Contain(_target.Replace("\\", "\\\\")));
        });
    }

    [Test]
    public void RegisterPreservesExistingEntry()
    {
        var calls = 0;
        var registration = new InstallerRegistration((_, _) =>
        {
            calls++;
            return new ProcessResult(0, CodexEntry(Path.Combine(_directory, "other.exe")));
        }, _recordPath);

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Conflict));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void RegisterLeavesAnEquivalentManualEntryAlone()
    {
        var calls = 0;
        var registration = new InstallerRegistration((_, _) =>
        {
            calls++;
            return new ProcessResult(0, CodexEntry(_target));
        }, _recordPath);

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Success));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void RegisterReportsMissingClientWithoutRecordingOwnership()
    {
        var registration = new InstallerRegistration((_, _) => new ProcessResult(-1, "", true), _recordPath);

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.ClientUnavailable));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void PowerShellShimRunsRegardlessOfTheMachineScriptPolicy()
    {
        var info = ProcessRunner.CreateStartInfo(@"C:\npm\codex.ps1", ["mcp", "list"]);
        Assert.That(info.ArgumentList, Is.EqualTo(new[]
            { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", @"C:\npm\codex.ps1", "mcp", "list" }));
    }

    [TestCase(".exe")]
    [TestCase(".ps1")]
    public void CodexOnPathTakesPrecedenceOverDesktop(string extension)
    {
        var executable = Path.Combine(_directory, "codex" + extension);
        File.WriteAllText(executable, "fixture");

        var result = ProcessRunner.Resolve("codex", _directory,
            () => throw new AssertionException("PATH should take precedence over package discovery."));

        Assert.That(result.Path, Is.EqualTo(executable));
    }

    [Test]
    public void DesktopRegistrationUsesOnlyTheHealthyRegisteredPackage()
    {
        var desktop = Path.Combine(_directory, "current");
        var executable = Path.Combine(desktop, "app", "resources", "codex.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "fixture");
        var calls = new List<string>();
        var registration = CreateDesktopRegistration(
            [Package(Path.Combine(_directory, "obsolete"), status: "NeedsRemediation"), Package(desktop)],
            (path, args) =>
            {
                Assert.That(path, Is.EqualTo(executable));
                calls.Add(args[1]);
                return calls.Count == 1
                    ? new ProcessResult(1, "Error: No MCP server named 'winmon' found.")
                    : new ProcessResult(0, CodexEntry(_target));
            });

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Success));
            Assert.That(calls, Is.EqualTo(new[] { "get", "add", "get" }));
            Assert.That(File.ReadAllText(_recordPath), Does.Contain(Fingerprint(_target)));
        });
    }

    [TestCase("absent", "no registered OpenAI.Codex package")]
    [TestCase("different publisher", "no registered OpenAI.Codex package")]
    [TestCase("development", "no healthy Store-signed Codex Desktop package")]
    [TestCase("ambiguous", "Multiple healthy Codex Desktop packages")]
    [TestCase("missing", "bundled Codex CLI is missing")]
    [TestCase("inaccessible", "could not be accessed")]
    [TestCase("redirected", "not a regular file")]
    public void UnusableDesktopPackageDoesNotLaunchAClientOrRecordOwnership(string scenario, string reason)
    {
        var desktop = Path.Combine(_directory, "current");
        object[] packages = scenario switch
        {
            "absent" => [],
            "different publisher" => [Package(desktop, family: "OpenAI.Codex_other")],
            "development" => [Package(desktop, development: true)],
            "ambiguous" => [Package(desktop), Package(Path.Combine(_directory, "another"))],
            _ => [Package(desktop)]
        };
        var registration = CreateDesktopRegistration(packages,
            (_, _) => throw new AssertionException("An unusable package must never be executed."),
            path => scenario switch
            {
                "missing" when Path.GetExtension(path) == ".exe" => throw new FileNotFoundException(),
                "inaccessible" when Path.GetExtension(path) == ".exe" => throw new UnauthorizedAccessException(),
                "redirected" when Path.GetExtension(path) == ".exe" => FileAttributes.ReparsePoint,
                "missing" or "inaccessible" or "redirected" => FileAttributes.Directory,
                _ => throw new AssertionException("Do not inspect files without a unique healthy package.")
            });
        using var error = new StringWriter();

        var result = registration.Register("codex", _target, error);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.ClientUnavailable));
            Assert.That(error.ToString(), Does.Contain(reason));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void CustomCodexHomeStopsRegistrationBeforePackageDiscovery()
    {
        var registration = new InstallerRegistration(
            (_, _) => throw new AssertionException("Do not resolve or launch Codex with a custom home."),
            _recordPath, codexHome: () => Path.Combine(_directory, "custom-home"));
        using var error = new StringWriter();

        var result = registration.Register("codex", _target, error);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Failed));
            Assert.That(error.ToString(), Does.Contain("custom CODEX_HOME"));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void DesktopRegistrationPreservesAConflict()
    {
        var registration = CreateDesktopRegistration([Package(_directory)],
            (_, args) =>
            {
                Assert.That(args[1], Is.EqualTo("get"));
                return new ProcessResult(0, CodexEntry(Path.Combine(_directory, "other.exe")));
            }, path => Path.GetExtension(path) == ".exe" ? FileAttributes.Normal : FileAttributes.Directory);

        var result = registration.Register("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Conflict));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void RegistrationDiagnosticReportsClientExitWithoutLoggingCommandOutput()
    {
        var registration = new InstallerRegistration((_, _) => new ProcessResult(7, "private configuration data"),
            _recordPath);
        using var error = new StringWriter();

        var result = registration.Register("codex", _target, error);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Failed));
            Assert.That(error.ToString(), Does.Contain("Looking up").And.Contain("client exit 7"));
            Assert.That(error.ToString(), Does.Not.Contain("private configuration data"));
        });
    }

    private InstallerRegistration CreateDesktopRegistration(object[] packages,
        Func<string, IReadOnlyList<string>, ProcessResult> execute, Func<string, FileAttributes>? attributes = null)
    {
        var packageResult = new ProcessResult(0, JsonSerializer.Serialize(packages));
        return new InstallerRegistration((command, args) => ProcessRunner.Run(command, args,
            name => ProcessRunner.Resolve(name, _directory,
                () => CodexDesktopDiscovery.Resolve(() => packageResult, attributes ?? File.GetAttributes)),
            execute), _recordPath);
    }

    private static object Package(string location, string status = "Ok", string family = "OpenAI.Codex_2p2nqsd0c76g0",
        bool development = false)
    {
        return new { Family = family, Status = status, SignatureKind = "Store", IsDevelopmentMode = development,
            InstallLocation = location };
    }

    [Test]
    public void UnregisterRemovesOnlyAnOwnedUnchangedEntry()
    {
        File.WriteAllText(_recordPath,
            "[{\"Client\":\"codex\",\"ExecutablePath\":\"" + _target.Replace("\\", "\\\\") + "\",\"Fingerprint\":\"" +
            Fingerprint(_target) + "\"}]");
        var calls = new List<IReadOnlyList<string>>();
        var registration = new InstallerRegistration((_, arguments) =>
        {
            calls.Add(arguments);
            return new ProcessResult(0, CodexEntry(_target));
        }, _recordPath);

        var result = registration.Unregister("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Success));
            Assert.That(calls[1], Is.EqualTo(new[] { "mcp", "remove", "winmon" }));
            Assert.That(File.Exists(_recordPath), Is.False);
        });
    }

    [Test]
    public void UnregisterPreservesAnOwnedEntryChangedAfterInstallation()
    {
        File.WriteAllText(_recordPath,
            "[{\"Client\":\"codex\",\"ExecutablePath\":\"" + _target.Replace("\\", "\\\\") +
            "\",\"Fingerprint\":\"old\"}]");
        var calls = 0;
        var registration = new InstallerRegistration((_, _) =>
        {
            calls++;
            return new ProcessResult(0, CodexEntry(_target));
        }, _recordPath);

        var result = registration.Unregister("codex", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Conflict));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(File.Exists(_recordPath), Is.True);
        });
    }

    [Test]
    public void ClaudeRegistrationUsesUserScopeAndAcceptsItsEmptyEnvironmentShape()
    {
        var config = Path.Combine(_directory, ".claude.json");
        var calls = new List<IReadOnlyList<string>>();
        var registration = new InstallerRegistration((_, arguments) =>
        {
            calls.Add(arguments);
            if (arguments[1] == "add")
                File.WriteAllText(config, ClaudeConfiguration(_target, "{}"));
            return new ProcessResult(0, "ok");
        }, _recordPath, config);

        var result = registration.Register("claude", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Success));
            Assert.That(calls[0],
                Is.EqualTo(new[] { "mcp", "add", "--scope", "user", "--transport", "stdio", "winmon", "--", _target }));
            Assert.That(File.Exists(_recordPath), Is.True);
        });
    }

    [Test]
    public void ClaudeUnregisterPreservesAnEntryWithEditedEnvironment()
    {
        var config = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(config, ClaudeConfiguration(_target, "{\"EXTRA\":\"changed\"}"));
        File.WriteAllText(_recordPath,
            "[{\"Client\":\"claude\",\"ExecutablePath\":\"" + _target.Replace("\\", "\\\\") +
            "\",\"Fingerprint\":\"old\"}]");
        var calls = 0;
        var registration = new InstallerRegistration((_, _) =>
        {
            calls++;
            return new ProcessResult(0, "ok");
        }, _recordPath, config);

        var result = registration.Unregister("claude", _target, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(InstallerRegistrationExitCode.Conflict));
            Assert.That(calls, Is.Zero);
            Assert.That(File.Exists(_recordPath), Is.True);
        });
    }

    [TestCase("{")]
    [TestCase("{\"mcpServers\":null}")]
    [TestCase("{\"mcpServers\":[]}")]
    public void ClaudeRegistrationRefusesMalformedConfiguration(string contents)
    {
        var config = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(config, contents);
        var registration = new InstallerRegistration((_, _) => new ProcessResult(0, "ok"), _recordPath, config);

        Assert.That(registration.Register("claude", _target, TextWriter.Null),
            Is.EqualTo(InstallerRegistrationExitCode.Failed));
    }

    [TestCase(null, false)]
    [TestCase("relative", true)]
    [TestCase("C:\\different", true)]
    public void CodexHomeAllowsOnlyTheStandardUserLocation(string? value, bool expected)
    {
        var home = value == "C:\\different" ? Path.Combine(Path.GetTempPath(), "different") : value;
        Assert.That(InstallerRegistration.UsesCustomCodexHome(home), Is.EqualTo(expected));
    }

    [Test]
    public void CodexHomeAllowsStandardUserLocation()
    {
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        Assert.That(InstallerRegistration.UsesCustomCodexHome(standard), Is.False);
    }

    [Test]
    public void ProcessRunnerBoundsAnUnresponsiveClient()
    {
        var script = Path.Combine(_directory, "hold.ps1");
        File.WriteAllText(script, "Start-Sleep -Seconds 10\r\n");
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", _directory + Path.PathSeparator + originalPath);
        try
        {
            var started = Stopwatch.GetTimestamp();
            var result = ProcessRunner.Run("hold", [], TimeSpan.FromMilliseconds(250));
            var elapsed = Stopwatch.GetElapsedTime(started);
            Assert.Multiple(() =>
            {
                Assert.That(result.ExitCode, Is.EqualTo(-1));
                Assert.That(elapsed, Is.LessThan(TimeSpan.FromSeconds(4)));
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }

    private static string CodexEntry(string path)
    {
        return "{\"transport\":{\"type\":\"stdio\",\"command\":\"" + path.Replace("\\", "\\\\") +
               "\",\"args\":[],\"env\":null,\"cwd\":null}}";
    }

    private static string Fingerprint(string path)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(CodexEntry(path))));
    }

    private static string ClaudeConfiguration(string path, string environment)
    {
        return "{\"mcpServers\":{\"winmon\":{\"command\":\"" + path.Replace("\\", "\\\\") + "\",\"args\":[],\"env\":" +
               environment + "}}}";
    }
}
