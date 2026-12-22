using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Updates;

namespace WinMon.Tests;

[Category("Integration")]
public abstract class ToolUpdateTests
{
    private protected abstract ToolUpdateProduct Product { get; }

    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "WinMon.ToolUpdateTests", Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Test]
    public async Task Check_NewSignedCliOffer_ReportsItWithoutWritingFiles()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        var responses = Release(key, Product, "9.0.0");
        var output = new StringWriter();

        var result = await Run(ToolUpdateAction.Check, responses, key, output);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(output.ToString(), Does.Contain("9.0.0"));
            Assert.That(Directory.Exists(_root), Is.False, "A check must not create the staging directory.");
        });
    }

    [Test]
    public async Task Check_StaleRelease_ReportsCurrentVersion()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        var output = new StringWriter();
        var result = await Run(ToolUpdateAction.Check, Release(key, Product, "1.0.0"), key, output);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(output.ToString(), Does.Contain("up to date"));
            Assert.That(Directory.Exists(_root), Is.False);
        });
    }

    [Test]
    public async Task Check_RejectsTamperedSignatureAndProductMismatch()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        var tampered = Release(key, Product, "9.0.0") with { Signature = "invalid" };
        var error = new StringWriter();
        Assert.That(await Run(ToolUpdateAction.Check, tampered, key, new StringWriter(), error), Is.EqualTo(1));

        var mismatch =
            Release(key, Product == ToolUpdateProduct.Cli ? ToolUpdateProduct.Mcp : ToolUpdateProduct.Cli,
                    "9.0.0") with
                {
                    Product = Product
                };
        error = new StringWriter();
        Assert.That(await Run(ToolUpdateAction.Check, mismatch, key, new StringWriter(), error), Is.EqualTo(1));
        Assert.That(Directory.Exists(_root), Is.False);
    }

    [Test]
    public async Task Check_Cancellation_ReturnsFailureWithoutMutation()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var result = await Run(ToolUpdateAction.Check, Release(key, Product, "9.0.0"), key,
            new StringWriter(), new StringWriter(), cancelled.Token);

        Assert.That(result, Is.EqualTo(130));
        Assert.That(Directory.Exists(_root), Is.False);
    }

    [Test]
    public async Task Install_CleansOnlyOldProductInstallers()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        var responses = Release(key, Product, "1.0.0");
        var old = Stage($"{Product.AssetStem}-1.0.0-Setup-x64.exe", true);
        var recent = Stage($"{Product.AssetStem}-2.0.0-Setup-x64.exe", false);
        var portable = Stage($"{Product.AssetStem}-1.0.0-win-x64.zip", true);
        var invalidVersion = Stage($"{Product.AssetStem}-notes-Setup-x64.exe", true);
        var revision = Stage($"{Product.AssetStem}-1.2.3.4-Setup-x64.exe", true);
        var missingBuild = Stage($"{Product.AssetStem}-1.2-Setup-x64.exe", true);
        var badCase = Stage($"{Product.AssetStem.ToLowerInvariant()}-2.1.0-Setup-x64.exe", true);
        var unrelatedFolder = Stage($"{Product.AssetStem}-1.0.0-Setup-x64.exe", true, "personal");
        var mixedFolder = Guid.NewGuid().ToString("N");
        var mixedInstaller = Stage($"{Product.AssetStem}-1.0.0-Setup-x64.exe", true, mixedFolder);
        var mixedNote = Stage("readme.txt", true, mixedFolder);
        var active = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;
        var locked = Stage($"{Product.AssetStem}-3.0.0-Setup-x64.exe", true);
        using var inUse = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.That(await Run(ToolUpdateAction.Check, responses, key, new StringWriter()), Is.Zero);
        Assert.That(File.Exists(old), Is.True, "Checking for updates must leave downloads alone.");
        Assert.That(await Run(ToolUpdateAction.Install, responses, key, new StringWriter()), Is.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(Path.GetDirectoryName(old)), Is.False);
            Assert.That(File.Exists(recent), Is.True);
            Assert.That(File.Exists(portable), Is.True);
            Assert.That(File.Exists(invalidVersion), Is.True);
            Assert.That(File.Exists(revision), Is.True);
            Assert.That(File.Exists(missingBuild), Is.True);
            Assert.That(File.Exists(badCase), Is.True);
            Assert.That(File.Exists(unrelatedFolder), Is.True);
            Assert.That(File.Exists(mixedInstaller), Is.False);
            Assert.That(File.Exists(mixedNote), Is.True);
            Assert.That(Directory.Exists(active), Is.True);
            Assert.That(File.Exists(locked), Is.True);
        });

        string Stage(string name, bool old, string? folder = null)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, folder ?? Guid.NewGuid().ToString("N")))
                .FullName;
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, "fixture");
            if (old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-8));
            return path;
        }
    }

    [Test]
    public async Task Install_StalledPayload_TimesOutWithoutLaunching()
    {
        RequireGitHubUpdates();
        using var key = TestUpdateSigningKey.Create();
        var responses = Release(key, Product, "9.0.0");
        var launched = false;
        var dependencies = new ToolUpdateDependencies
        {
            Handler = new FakeGitHubRelease(request =>
                request.RequestUri!.AbsolutePath.EndsWith("Setup-x64.exe", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StreamContent(new FakeGitHubRelease.StalledStream()) }
                    : responses.Respond(request)),
            PublicKey = key.ExportSubjectPublicKeyInfoPem(), StagingRoot = _root,
            IsInstalled = (_, _) => true, StartInstaller = _ =>
            {
                launched = true;
                return true;
            },
            DownloadStallTimeout = TimeSpan.FromMilliseconds(10)
        };

        var result = await ToolUpdateCommand.RunAsync(Product, ToolUpdateAction.Install, new StringWriter(),
            new StringWriter(), CancellationToken.None, dependencies);

        Assert.That(result, Is.EqualTo(1));
        Assert.That(launched, Is.False);
        Assert.That(Directory.GetFiles(_root, "*", SearchOption.AllDirectories), Is.Empty);
    }

    private static void RequireGitHubUpdates()
    {
        if (!UpdatePolicy.GitHubUpdatesEnabled)
            Assert.Ignore("GitHub updates are disabled for Microsoft Store builds.");
    }

    private static SignedToolRelease Release(RSA key, ToolUpdateProduct product, string version)
    {
        return SignedToolRelease.Create(key, product, version, Encoding.UTF8.GetBytes("payload"));
    }

    private Task<int> Run(ToolUpdateAction action, SignedToolRelease responses, RSA key, StringWriter output,
        StringWriter? error = null,
        CancellationToken cancellationToken = default)
    {
        return ToolUpdateCommand.RunAsync(Product, action, output,
            error ?? new StringWriter(), cancellationToken, new ToolUpdateDependencies
            {
                Handler = new FakeGitHubRelease(responses.Respond), PublicKey = key.ExportSubjectPublicKeyInfoPem(),
                StagingRoot = _root,
                IsInstalled = (_, _) => false
            });
    }
}

/// <summary>A signed release for one tool whose installer and archive share one payload.</summary>
internal sealed record SignedToolRelease(
    ToolUpdateProduct Product,
    string Version,
    byte[] Manifest,
    string Signature,
    byte[] Payload)
{
    internal static SignedToolRelease Create(RSA key, ToolUpdateProduct product, string version, byte[] payload)
    {
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, version, runtime = "win-x64", portable = Asset(false), installer = Asset(true)
        });
        return new SignedToolRelease(product, version, manifest,
            Convert.ToBase64String(key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
            payload);

        object Asset(bool installer)
        {
            return new
            {
                name = AssetName(product, version, installer), sha256 = Convert.ToHexString(SHA256.HashData(payload)),
                size = payload.Length
            };
        }
    }

    internal static string AssetName(ToolUpdateProduct product, string version, bool installer)
    {
        return product.AssetStem + "-" + version + (installer ? "-Setup-x64.exe" : "-win-x64.zip");
    }

    internal HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/latest", StringComparison.Ordinal)) return Latest();
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name == Product.ManifestName) return Bytes(Manifest);
        if (name == Product.SignatureName) return Bytes(Encoding.UTF8.GetBytes(Signature));
        if (name == AssetName(Product, Version, true) || name == AssetName(Product, Version, false))
            return Bytes(Payload);
        throw new AssertionException(path);
    }

    internal HttpResponseMessage Latest(bool draft = false, bool prerelease = false, string? tag = null,
        string? missing = null)
    {
        string[] names =
        [
            Product.ManifestName, Product.SignatureName, AssetName(Product, Version, false),
            AssetName(Product, Version, true)
        ];
        return Bytes(JsonSerializer.SerializeToUtf8Bytes(new
        {
            draft, prerelease, tag_name = tag ?? "v" + Version,
            assets = names.Where(name => name != missing).Select(name => new { name })
        }));
    }

    internal static HttpResponseMessage Bytes(byte[] bytes)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
}
