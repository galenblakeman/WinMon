using System.Text.Json;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Preferences;

namespace WinMon.Tests;

[TestFixture]
public sealed class PreferenceStoreTests
{
    [Test]
    [NonParallelizable]
    public async Task OllamaAddressUsesEnvironmentWhenMissingAndKeepsSavedUrl()
    {
        const string variable = "OLLAMA_HOST";
        var original = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "127.0.0.1:11435");
            var store = new PreferenceStore(settingsPath);
            Assert.That((await store.LoadAsync()).Ai.LocalAddress, Is.EqualTo("http://127.0.0.1:11435/v1/"));

            Directory.CreateDirectory(testDirectory);
            await File.WriteAllTextAsync(settingsPath, """{"Ai":{"LocalModel":"saved-model"}}""");
            var loaded = await store.LoadAsync();
            Assert.That(loaded.Ai.LocalAddress, Is.EqualTo("http://127.0.0.1:11435/v1/"));

            const string saved = "http://127.0.0.1:11434/v1/";
            await store.SaveAsync(loaded with { Ai = loaded.Ai with { LocalAddress = saved } });
            Assert.That((await store.LoadAsync()).Ai.LocalAddress, Is.EqualTo(saved));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, original);
        }
    }

    [Test]
    public async Task LocalRunnerSettingsAndEndpointScopedKeysSurviveReload()
    {
        Directory.CreateDirectory(testDirectory);
        var store = new PreferenceStore(settingsPath);
        await File.WriteAllTextAsync(settingsPath, """
            {"Ai":{"Provider":"LmStudio","LocalRunner":"LmStudio","LocalAddress":"http://localhost:4321/v1","LocalModel":"old-model"}}
            """);
        var initial = await store.LoadAsync();
        var keyId = Guid.NewGuid();
        var jan = initial.Ai.SelectProvider(AiProvider.Jan) with { LocalModel = "jan-model" };
        jan = jan.WithCredential(AiProvider.Jan, keyId);
        var unsloth = jan.SelectProvider(AiProvider.UnslothDesktop) with
        {
            LocalAddress = "http://localhost:8000", LocalModel = "unsloth-model"
        };
        await store.SaveAsync((initial with { Ai = unsloth }).WithAiDataMode(AiDataMode.Review));
        var saved = await store.LoadAsync();

        Assert.That(saved.Ai.Provider, Is.EqualTo(AiProvider.UnslothDesktop));
        Assert.That(saved.Ai.LocalAddress, Is.EqualTo("http://127.0.0.1:8000/v1/"));
        Assert.That(saved.DataMode, Is.EqualTo(AiDataMode.Review));
        var restoredJan = saved.Ai.SelectProvider(AiProvider.Jan);
        Assert.That(restoredJan.Model, Is.EqualTo("jan-model"));
        Assert.That(restoredJan.ActiveCredentialId, Is.EqualTo(keyId));
        Assert.That((restoredJan with { LocalAddress = "http://127.0.0.1:9999/v1/" }).ActiveCredentialId, Is.Null);
        var restoredLmStudio = saved.Ai.SelectProvider(AiProvider.LmStudio);
        Assert.That(restoredLmStudio.LocalAddress, Is.EqualTo("http://127.0.0.1:4321/v1/"));
        Assert.That(restoredLmStudio.Model, Is.EqualTo("old-model"));
    }

    [TestCase(AiProvider.UnslothDesktop)]
    [TestCase(AiProvider.Jan)]
    public async Task BlankSavedUnslothAddressUsesTheDefault(AiProvider activeProvider)
    {
        Directory.CreateDirectory(testDirectory);
        var store = new PreferenceStore(settingsPath);
        var blank = new AiPreferences().SelectProvider(AiProvider.UnslothDesktop) with
        {
            LocalAddress = "", LocalModel = "unsloth-model"
        };
        await store.SaveAsync((await store.LoadAsync()) with { Ai = blank.SelectProvider(activeProvider) });

        var restored = (await store.LoadAsync()).Ai.SelectProvider(AiProvider.UnslothDesktop);
        Assert.That(restored.LocalAddress, Is.EqualTo(AiEndpoint.UnslothDesktop));
        Assert.That(restored.Model, Is.EqualTo("unsloth-model"));
    }

    [Test]
    public async Task WinMonDataModesDefaultToCloudReviewAndPersistPerProvider()
    {
        Directory.CreateDirectory(testDirectory);
        var store = new PreferenceStore(settingsPath);
        var initial = await store.LoadAsync();
        Assert.That(initial.DataMode, Is.EqualTo(AiDataMode.Off));
        var openAi = initial.Ai with { Provider = AiProvider.OpenAi };
        var claude = initial.Ai with { Provider = AiProvider.Claude };
        var cloudDefaults = initial with { Ai = openAi };
        Assert.That(cloudDefaults.DataMode, Is.EqualTo(AiDataMode.Review));
        Assert.That((initial with { Ai = claude }).DataMode, Is.EqualTo(AiDataMode.Review));
        var openAiOff = cloudDefaults.WithAiDataMode(AiDataMode.Off);
        Assert.That((openAiOff with { Ai = claude }).DataMode, Is.EqualTo(AiDataMode.Review));
        Assert.That((openAiOff with { Ai = initial.Ai }).DataMode, Is.EqualTo(AiDataMode.Off));

        await store.SaveAsync(initial with { AllowWinMonData = true });
        var enabled = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.That(enabled.DataMode, Is.EqualTo(AiDataMode.Review));
        enabled = enabled with { Ai = openAi };
        Assert.That(enabled.DataMode, Is.EqualTo(AiDataMode.Review));
        var optedIn = enabled.WithAiDataMode(AiDataMode.AutoApprove);
        var switched = SettingsWindow.ApplySettings(optedIn, new MonitorPreferences { Ai = claude });
        Assert.That(switched.DataMode, Is.EqualTo(AiDataMode.Review));

        await store.SaveAsync(switched.WithAiDataMode(AiDataMode.Off));
        var restored = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.That(restored.DataMode, Is.EqualTo(AiDataMode.Off));
        Assert.That((restored with { Ai = openAi }).DataMode, Is.EqualTo(AiDataMode.AutoApprove));
        Assert.That((restored with { Ai = initial.Ai }).DataMode, Is.EqualTo(AiDataMode.Review));

        await File.WriteAllTextAsync(settingsPath, """{"AllowWinMonData":true,"Ai":{"Provider":"OpenAi"},"AiDataSharing":{"OpenAi":"Unknown"}}""");
        Assert.That((await store.LoadAsync()).DataMode, Is.EqualTo(AiDataMode.Off));
    }

    [Test]
    public async Task NetworkProbesDefaultOffAndPersistOnlyThreeValidDistinctTargets()
    {
        Directory.CreateDirectory(testDirectory);
        var store = new PreferenceStore(settingsPath);
        Assert.That((await store.LoadAsync()).NetworkProbesEnabled, Is.False);
        await store.SaveAsync(new MonitorPreferences
        {
            NetworkProbesEnabled = true,
            NetworkProbeTargets =
            [
                "Router.example", "router.example", "https://invalid.example", "192.0.2.1", "2001:db8::1",
                "extra.example"
            ]
        });
        var saved = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(saved.NetworkProbesEnabled, Is.True);
            Assert.That(saved.NetworkProbeTargets, Is.EqualTo(new[] { "Router.example", "192.0.2.1", "2001:db8::1" }));
        });
    }

    [TestCase("Ocean")]
    [TestCase(" custom ")]
    [Category("Integration")]
    public async Task LegacyCustomPaletteMigratesAndKeepsSelectionAcrossRestart(string selection)
    {
        var colors = ChartPalettes.Copy("Ocean", false) with { Cpu = "#abcdef", Temperature = "#123456" };
        Directory.CreateDirectory(testDirectory);
        var legacy = new MonitorPreferences { ChartPalette = selection, CustomPalette = colors };
        await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(legacy));
        var store = new PreferenceStore(settingsPath);
        var migrated = await store.LoadAsync();

        var palette = migrated.CustomPalettes!.Single();
        var expected = selection == "Ocean" ? "Ocean" : palette.Selection;
        Assert.That(palette.Colors, Is.EqualTo(colors with { Cpu = "#ABCDEF" }));
        Assert.That(palette.Id, Is.EqualTo((await store.LoadAsync()).CustomPalettes!.Single().Id));
        Assert.That(migrated.ChartPalette, Is.EqualTo(expected));

        var renamed = palette with { Name = "Night" };
        var second = new NamedChartPalette(Guid.NewGuid(), "Day", ChartPalettes.Copy("Classic", true));
        await store.SaveAsync(migrated with { CustomPalettes = [renamed, second] });
        var saved = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.That(saved.ChartPalette, Is.EqualTo(expected));
        Assert.That(saved.CustomPalettes, Is.EqualTo(new[] { renamed, second }));
        Assert.That(saved.CustomPalette, Is.Null);
    }

    [Test]
    [Category("Integration")]
    public async Task EmptyLibraryPreventsLegacyResurrectionAndMalformedEntriesAreSkipped()
    {
        Directory.CreateDirectory(testDirectory);
        var id = Guid.NewGuid();
        var valid = new NamedChartPalette(id, "Night", ChartPalettes.Copy("Ocean", false));
        var entry = JsonSerializer.Serialize(valid);
        await File.WriteAllTextAsync(settingsPath,
            $$"""{"ChartPalette":"{{valid.Selection}}","Theme":"Light","CustomPalettes":[42,{"Id":false},{{entry}}]}""");
        var store = new PreferenceStore(settingsPath);
        var loaded = await store.LoadAsync();
        Assert.That(loaded.CustomPalettes, Is.EqualTo(new[] { valid }));
        Assert.That(loaded.ChartPalette, Is.EqualTo(valid.Selection));

        await store.SaveAsync(loaded with { CustomPalettes = [], CustomPalette = valid.Colors });
        var restarted = await store.LoadAsync();
        Assert.That(restarted.CustomPalettes, Is.Empty);
        Assert.That(restarted.ChartPalette, Is.EqualTo("Classic"));
        Assert.That(restarted.Theme, Is.EqualTo("Light"));
    }

    [TestCase("null", TestName = "CustomPaletteNullFallsBackWithoutDiscardingOtherPreferences")]
    [TestCase("[]", TestName = "CustomPaletteArrayFallsBackWithoutDiscardingOtherPreferences")]
    [TestCase("{\"Cpu\":42}", TestName = "CustomPaletteNonStringColorFallsBackWithoutDiscardingOtherPreferences")]
    [TestCase("{\"Cpu\":\"#ABCDEF\",\"Memory\":\"#123\"}",
        TestName = "CustomPaletteIncompleteColorsFallBackWithoutDiscardingOtherPreferences")]
    [Category("Integration")]
    public async Task MalformedCustomPaletteFallsBackWithoutDiscardingOtherPreferences(string malformed)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath,
            $$"""{"ChartPalette":"Custom","Theme":"Light","CustomPalette":{{malformed}}}""");
        var loaded = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.That(loaded.ChartPalette, Is.EqualTo("Classic"));
        Assert.That(loaded.CustomPalette, Is.Null);
        Assert.That(loaded.Theme, Is.EqualTo("Light"));
    }

    [Test]
    [Category("Integration")]
    public async Task GpuDeviceChoiceRoundTripsAndLegacySettingsDefaultToAutomatic()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{}");
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).GpuDeviceId, Is.Null);
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { GpuDeviceId = "  PCI\\GPU-A  " });
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).GpuDeviceId, Is.EqualTo("PCI\\GPU-A"));
        await store.SaveAsync(new MonitorPreferences { GpuDeviceId = " " });
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).GpuDeviceId, Is.Null);
    }

    [TestCase(20, 0, 0, true)]
    [TestCase(5, 1, 1, false)]
    [TestCase(10, 2, 2, true)]
    [TestCase(0, 3, 2, false)]
    [TestCase(20, 3, 99, false)]
    [TestCase(20, -1, -1, true)]
    [Category("Integration")]
    public async Task ServiceFiltersRoundTripWithSupportedSortAndStatus(int count, int sort, int status, bool workers)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
        {
            TopServiceCount = count, ServiceSortColumn = sort,
            ServiceStatusFilter = status, ServiceIncludeWorkers = workers
        });
        var loaded = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.ServiceSortColumn,
                Is.EqualTo(sort is >= 0 and <= 2 || (count == 0 && sort == 3) ? sort : 0));
            Assert.That(loaded.ServiceStatusFilter, Is.EqualTo(status is >= 0 and <= 2 ? status : 0));
            Assert.That(loaded.ServiceIncludeWorkers, Is.EqualTo(workers));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task LegacyServiceFiltersKeepExistingDefaults()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{}");
        var loaded = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.ServiceSortColumn, Is.Zero);
            Assert.That(loaded.ServiceStatusFilter, Is.Zero);
            Assert.That(loaded.ServiceIncludeWorkers, Is.True);
        });
    }

    [TestCase(0, 0)]
    [TestCase(3, 3)]
    [TestCase(99, 0)]
    [Category("Integration")]
    public async Task StartupStatusFilterRoundTripsAndNormalizesInvalidValues(int saved, int expected)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { StartupStatusFilter = saved });
        var loaded = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.That(loaded.StartupStatusFilter, Is.EqualTo(expected));
    }

    [Test]
    [Category("Integration")]
    public async Task ServicePinsRoundTripAndNormalizeNullsBlanksAndCaseDuplicates()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
        {
            PinnedServices = [" BuildAgent ", "buildagent", "", null!, "Spooler"], ServicePinnedOnly = true
        });
        var loaded = await store.LoadAsync();
        Assert.That(loaded.PinnedServices, Is.EqualTo(new[] { "BuildAgent", "Spooler" }));
        Assert.That(loaded.ServicePinnedOnly, Is.True);
        await File.WriteAllTextAsync(settingsPath, "{\"PinnedServices\":null}");
        loaded = await store.LoadAsync();
        Assert.That(loaded.PinnedServices, Is.Empty);
        Assert.That(loaded.ServicePinnedOnly, Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task ConnectionPins_NormalizeDuplicatesNullsAndInconsistentIdentities()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences());
        await File.WriteAllTextAsync(settingsPath, """
                                                   {"PinnedConnections":[null,{},
                                                     {"ProcessId":42,"CreationTicks":123,"Name":"sample","ImagePath":"C:\\sample.exe","Grouped":true},
                                                     {"ProcessId":43,"CreationTicks":456,"Name":"sample","ImagePath":"c:\\SAMPLE.exe","Grouped":true},
                                                     {"ProcessId":44,"CreationTicks":789,"Name":"no path","Grouped":true},
                                                     {"ProcessId":45,"CreationTicks":789,"Name":"foreign","LifetimeDomain":1}]}
                                                   """);
        Assert.That((await store.LoadAsync()).PinnedConnections, Has.Length.EqualTo(1));
    }

    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [Category("Integration")]
    public async Task ConnectionsRanking_RoundTripsAndNormalizesInvalidChoices(int sort)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
        {
            TopConnectionCount = 20, ConnectionSortColumn = sort, ConnectionAppsOnly = true,
            ConnectionPinnedOnly = true, ConnectionTrafficSeconds = 60, ConnectionBackgroundHours = 168,
            PinnedConnections = [new SavedProcessPin(42, 123, "sample", @"C:\sample.exe", Grouped: true)]
        });
        var loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.TopConnectionCount, Is.EqualTo(20));
            Assert.That(loaded.ConnectionSortColumn, Is.EqualTo(sort));
            Assert.That(loaded.ConnectionAppsOnly, Is.True);
            Assert.That(loaded.ConnectionPinnedOnly, Is.True);
            Assert.That(loaded.ConnectionTrafficSeconds, Is.EqualTo(60));
            Assert.That(loaded.ConnectionBackgroundHours, Is.EqualTo(168));
            Assert.That(loaded.PinnedConnections.Single().ImagePath, Is.EqualTo(@"C:\sample.exe"));
        });
        await File.WriteAllTextAsync(settingsPath,
            "{\"TopConnectionCount\":-1,\"ConnectionSortColumn\":99,\"ConnectionBackgroundHours\":5}");
        loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.TopConnectionCount, Is.EqualTo(10));
            Assert.That(loaded.ConnectionSortColumn, Is.Zero);
            Assert.That(loaded.ConnectionAppsOnly, Is.False);
            Assert.That(loaded.ConnectionPinnedOnly, Is.False);
            Assert.That(loaded.ConnectionTrafficSeconds, Is.EqualTo(300));
            Assert.That(loaded.ConnectionBackgroundHours, Is.Zero);
            Assert.That(loaded.PinnedConnections, Is.Empty);
        });
    }

    [TestCaseSource(typeof(ThemeFinishes), nameof(ThemeFinishes.Names))]
    [Category("Integration")]
    public async Task AppearanceFinish_RoundTripsWithoutChangingGaugeOrPalette(string theme)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
        {
            Theme = theme, GaugeStyle = GaugeStyle.SegmentedBar, ChartPalette = "Ocean"
        });

        var loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Theme, Is.EqualTo(theme));
            Assert.That(loaded.GaugeStyle, Is.EqualTo(GaugeStyle.SegmentedBar));
            Assert.That(loaded.ChartPalette, Is.EqualTo("Ocean"));
        });
    }

    [TestCase("BrushedSteel")]
    [TestCase("BrushedNickel")]
    [Category("Integration")]
    public async Task RemovedLightMetalTheme_LoadsAsPorcelain(string theme)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, $"{{\"Theme\":\"{theme}\"}}");

        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).Theme, Is.EqualTo("Porcelain"));
    }

    [Test]
    [Category("Integration")]
    public async Task RemovedGlassTheme_LoadsAsCrystal()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{\"Theme\":\"GlassRim\"}");

        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).Theme, Is.EqualTo("Crystal"));
    }

    [Test]
    [Category("Integration")]
    public async Task ProcessActionsHidden_DefaultsForLegacySettings_AndRoundTripsBothStates()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{\"TopProcessCount\":10}");
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).ProcessActionsHidden, Is.False);
        foreach (var hidden in new[] { true, false })
        {
            await new PreferenceStore(settingsPath).SaveAsync(new MonitorPreferences { ProcessActionsHidden = hidden });
            Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).ProcessActionsHidden, Is.EqualTo(hidden));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [Category("Integration")]
    public async Task ActivityPanel_RestoresCollapsedStateAndSplitWithoutChangingOtherPreferences(bool collapsed)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{\"TopProcessCount\":10}");
        var store = new PreferenceStore(settingsPath);
        var legacy = await store.LoadAsync();
        Assert.That(legacy.ActivityPanelCollapsed, Is.False);
        Assert.That(legacy.ChartPanelCollapsed, Is.False);
        Assert.That(legacy.ActivityPanelRatio, Is.EqualTo(1.25));
        await store.SaveAsync(legacy with
        {
            ActivityPanelCollapsed = collapsed, ChartPanelCollapsed = collapsed, ActivityPanelRatio = 2.4
        });
        var restored = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(restored.ActivityPanelCollapsed, Is.EqualTo(collapsed));
            Assert.That(restored.ChartPanelCollapsed, Is.EqualTo(collapsed));
            Assert.That(restored.ActivityPanelRatio, Is.EqualTo(2.4));
            Assert.That(restored.TopProcessCount, Is.EqualTo(10));
        });
    }

    [TestCase(double.NaN, 1.25)]
    [TestCase(double.PositiveInfinity, 1.25)]
    [TestCase(-1, 0.05)]
    [TestCase(0, 0.05)]
    [TestCase(100, 20)]
    public void ActivityPanel_ValidatesSavedSplit(double ratio, double expected)
    {
        Assert.That(PreferenceStore.Validate(new MonitorPreferences { ActivityPanelRatio = ratio }).ActivityPanelRatio,
            Is.EqualTo(expected));
    }

    [Test]
    [Category("Integration")]
    public async Task AppsOnly_DefaultsToAllProcesses_AndRoundTrips()
    {
        var store = new PreferenceStore(settingsPath);
        Assert.That((await store.LoadAsync()).AppsOnly, Is.False);
        await store.SaveAsync(new MonitorPreferences { AppsOnly = true });
        Assert.That((await store.LoadAsync()).AppsOnly, Is.True);
    }

    [Test]
    [Category("Integration")]
    public async Task NormalHistory_OptsInAndUsesTheSelectedSettingsFolder()
    {
        var store = new PreferenceStore(settingsPath);
        Assert.That((await store.LoadAsync()).KeepHistoryAcrossRestarts, Is.False);
        Assert.That(store.NormalHistoryPath, Is.EqualTo(Path.Combine(testDirectory, RestartHistory.NormalFileName)));

        await store.SaveAsync(new MonitorPreferences { KeepHistoryAcrossRestarts = true });
        Assert.That((await store.LoadAsync()).KeepHistoryAcrossRestarts, Is.True);
    }

    [Test]
    [Category("Integration")]
    public async Task ResourceTrends_DefaultToOnRoundTripAndUseTheSelectedSettingsFolder()
    {
        var store = new PreferenceStore(settingsPath);
        var defaults = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(defaults.KeepResourceTrends, Is.True);
            Assert.That(store.ResourceTrendArchivePath,
                Is.EqualTo(Path.Combine(testDirectory, "resource-trends.json.gz")));
        });

        await store.SaveAsync(new MonitorPreferences { KeepResourceTrends = false });
        Assert.That((await store.LoadAsync()).KeepResourceTrends, Is.False);
    }

    private string testDirectory = null!;
    private string settingsPath = null!;

    [SetUp]
    public void SetUp()
    {
        testDirectory = Path.Combine(Path.GetTempPath(), "WinMon.Tests", Guid.NewGuid().ToString("N"));
        settingsPath = Path.Combine(testDirectory, "settings.json");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(testDirectory)) Directory.Delete(testDirectory, true);
    }

    [Test]
    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public async Task StorageMode_LoadsAndSavesOnlySelectedProfile(bool portable)
    {
        var applicationDirectory = Path.Combine(testDirectory, "app");
        var localDirectory = Path.Combine(testDirectory, "local");
        var portablePath = Path.Combine(applicationDirectory, "settings.json");
        var installedPath = Path.Combine(localDirectory, "WinMon", "settings.json");
        Directory.CreateDirectory(applicationDirectory);
        await new PreferenceStore(portablePath).SaveAsync(new MonitorPreferences { Theme = "Light" });
        await new PreferenceStore(installedPath).SaveAsync(new MonitorPreferences { Theme = "Dark" });
        if (portable) await File.WriteAllTextAsync(Path.Combine(applicationDirectory, "portable.flag"), "");

        var store = new PreferenceStore(applicationDirectory, localDirectory);
        Assert.That((await store.LoadAsync()).Theme, Is.EqualTo(portable ? "Light" : "Dark"));
        await store.SaveAsync(new MonitorPreferences { Theme = "System" });

        var saved = await new PreferenceStore(portable ? portablePath : installedPath).LoadAsync();
        var untouched = await new PreferenceStore(portable ? installedPath : portablePath).LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(saved.Theme, Is.EqualTo("System"));
            Assert.That(untouched.Theme, Is.EqualTo(portable ? "Dark" : "Light"));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task PortableMode_MissingSettingsUsesDefaults_AndKeepsPathUntilRestart()
    {
        var applicationDirectory = Path.Combine(testDirectory, "app");
        var localDirectory = Path.Combine(testDirectory, "local");
        var installedPath = Path.Combine(localDirectory, "WinMon", "settings.json");
        Directory.CreateDirectory(applicationDirectory);
        var markerPath = Path.Combine(applicationDirectory, "portable.flag");
        await File.WriteAllTextAsync(markerPath, "");
        await new PreferenceStore(installedPath).SaveAsync(new MonitorPreferences { Theme = "Light" });
        var store = new PreferenceStore(applicationDirectory, localDirectory);

        Assert.That((await store.LoadAsync()).Theme, Is.EqualTo("Dark"));
        File.Delete(markerPath);
        await store.SaveAsync(new MonitorPreferences { Theme = "System" });

        Assert.That((await new PreferenceStore(Path.Combine(applicationDirectory, "settings.json")).LoadAsync()).Theme,
            Is.EqualTo("System"));
        Assert.That((await new PreferenceStore(applicationDirectory, localDirectory).LoadAsync()).Theme,
            Is.EqualTo("Light"));
    }

    [Test]
    [TestCase("{")]
    [TestCase("null")]
    [Category("Integration")]
    public async Task LoadAsync_CorruptOrNullConfiguration_ReturnsDefaults(string content)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, content);
        PreferenceStore store = new(settingsPath);

        var preferences = await store.LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(preferences.Width, Is.EqualTo(600));
            Assert.That(preferences.Height, Is.EqualTo(840));
            Assert.That(preferences.Theme, Is.EqualTo("Dark"));
            Assert.That(preferences.RetentionSeconds, Is.EqualTo(1800));
        });
    }

    [TestCase(null, 1800)]
    [TestCase("{\"RetentionSeconds\":600}", 600)]
    [TestCase("{\"RetentionSeconds\":1800}", 1800)]
    [TestCase("{\"RetentionSeconds\":3600}", 3600)]
    [Category("Integration")]
    public async Task Retention_DefaultsToThirtyMinutes_AndPreservesSavedChoices(string? content, int expected)
    {
        if (content is not null)
        {
            Directory.CreateDirectory(testDirectory);
            await File.WriteAllTextAsync(settingsPath, content);
        }

        var store = new PreferenceStore(settingsPath);
        var preferences = await store.LoadAsync();
        Assert.That(preferences.RetentionSeconds, Is.EqualTo(expected));
        await store.SaveAsync(preferences);
        Assert.That((await store.LoadAsync()).RetentionSeconds, Is.EqualTo(expected));
    }

    [TestCase("{")]
    [TestCase("{\"Width\":null}")]
    [Category("Integration")]
    public async Task LoadAsync_UnreadableConfiguration_KeepsACopyBeforeDefaultsReplaceIt(string content)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, content);
        var store = new PreferenceStore(settingsPath);

        Assert.That((await store.LoadAsync()).Theme, Is.EqualTo("Dark"));
        await store.SaveAsync(new MonitorPreferences());

        Assert.That(await File.ReadAllTextAsync(store.InvalidCopyPath), Is.EqualTo(content));
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_FailedInvalidCopy_BlocksReplacementUntilTheOriginalCanBePreserved()
    {
        const string content = "{\"Theme\":\"Light\", broken";
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, content);
        var store = new PreferenceStore(settingsPath);
        Directory.CreateDirectory(store.InvalidCopyPath);

        var defaults = await store.LoadAsync();
        Assert.That(async () => await store.SaveAsync(defaults), Throws.TypeOf<IOException>());
        Assert.That(await File.ReadAllTextAsync(settingsPath), Is.EqualTo(content));

        Directory.Delete(store.InvalidCopyPath);
        await store.SaveAsync(defaults);
        Assert.That(await File.ReadAllTextAsync(store.InvalidCopyPath), Is.EqualTo(content));
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_ReadDeniedConfiguration_IsNotReplacedWithDefaults()
    {
        const string content = "{\"Theme\":\"Light\"}";
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, content);
        var file = new FileInfo(settingsPath);
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ReadData,
            System.Security.AccessControl.AccessControlType.Deny);
        var security = file.GetAccessControl();
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        var store = new PreferenceStore(settingsPath);

        var defaults = await store.LoadAsync();
        Assert.That(async () => await store.SaveAsync(defaults), Throws.TypeOf<IOException>());

        security.RemoveAccessRule(deny);
        file.SetAccessControl(security);
        Assert.That(await File.ReadAllTextAsync(settingsPath), Is.EqualTo(content));
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_LockedConfiguration_IsCopiedBeforeTheNextSaveReplacesIt()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { Theme = "Light" });
        var saved = await File.ReadAllTextAsync(settingsPath);

        await using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.That((await store.LoadAsync()).Theme, Is.EqualTo("Dark"));
        }

        Assert.That(File.Exists(store.InvalidCopyPath), Is.False, "The lock also blocked the copy.");
        await store.SaveAsync(new MonitorPreferences());

        Assert.That(await File.ReadAllTextAsync(store.InvalidCopyPath), Is.EqualTo(saved));
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_ValidConfiguration_KeepsNoCopy()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { Theme = "Light" });

        Assert.That((await store.LoadAsync()).Theme, Is.EqualTo("Light"));
        Assert.That(File.Exists(store.InvalidCopyPath), Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_EnumNamesFromANewerBuild_ResetOnlyThoseSettings()
    {
        // A newer build may add gauge styles, chart types, sorts or capture metrics that this one lacks.
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, """
                                                   { "Theme": "Light", "GaugeStyle": "Hologram", "ResourceChartType": "Radar", "ProcessSort": "Energy",
                                                     "AutoCapture": { "Enabled": true, "Rules": [ { "Metric": "Battery", "Enabled": true,
                                                       "Threshold": 50, "Seconds": 10 }, { "Metric": "memory", "Enabled": true, "Threshold": 80,
                                                       "Seconds": 20 } ] } }
                                                   """);
        var store = new PreferenceStore(settingsPath);

        var loaded = await store.LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Theme, Is.EqualTo("Light"));
            Assert.That(loaded.GaugeStyle, Is.EqualTo(GaugeStyle.Bowl));
            Assert.That(loaded.ResourceChartType, Is.EqualTo(ResourceChartType.Overlay));
            Assert.That(loaded.ProcessSort, Is.EqualTo(ProcessSort.Cpu));
            Assert.That(loaded.AutoCapture.Enabled, Is.True);
            Assert.That(loaded.AutoCapture.Rules.Select(rule => rule.Metric),
                Is.EqualTo(CaptureRuleSetting.Defaults.Select(rule => rule.Metric)));
            Assert.That(loaded.AutoCapture.Rules.Single(rule => rule.Metric == CaptureMetric.Memory).Threshold,
                Is.EqualTo(80));
            Assert.That(File.Exists(store.InvalidCopyPath), Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task SaveAsync_StoresEnumsByName()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
            { GaugeStyle = GaugeStyle.SegmentedBar, ProcessSort = ProcessSort.Gpu });

        var json = await File.ReadAllTextAsync(settingsPath);
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("\"GaugeStyle\": \"SegmentedBar\""));
            Assert.That(json, Does.Contain("\"ProcessSort\": \"Gpu\""));
            Assert.That(json, Does.Contain("\"Metric\": \"Cpu\""));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task LoadAsync_OutOfRangeConfiguration_NormalizesValues()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, """
                                                   { "Width": -1, "Height": 9000, "Theme": "unsupported", "RetentionSeconds": 9999,
                                                     "TopUsageCount": 7, "UsageSortColumn": 9 }
                                                   """);
        PreferenceStore store = new(settingsPath);

        var preferences = await store.LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(preferences.Width, Is.EqualTo(600));
            Assert.That(preferences.Height, Is.EqualTo(1500));
            Assert.That(preferences.Theme, Is.EqualTo("Dark"));
            Assert.That(preferences.RetentionSeconds, Is.EqualTo(3600));
            Assert.That(preferences.TopUsageCount, Is.EqualTo(20));
            Assert.That(preferences.UsageSortColumn, Is.Zero);
            Assert.That(preferences.UsageAppsOnly, Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task AskAiTokenUsage_DefaultsToHiddenAndSavesTheOnChoice()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, """{"Ai":{"Enabled":true}}""");
        var store = new PreferenceStore(settingsPath);
        var previous = await store.LoadAsync();
        Assert.That(previous.Ai.ShowTokenUsage, Is.False);

        await store.SaveAsync(previous with { Ai = previous.Ai with { ShowTokenUsage = true } });
        Assert.That((await store.LoadAsync()).Ai.ShowTokenUsage, Is.True);
    }

    [Test]
    [Category("Integration")]
    public async Task AskAiPanelWidth_DefaultsForOlderPreferencesAndRoundTrips()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{}");
        var store = new PreferenceStore(settingsPath);
        var old = await store.LoadAsync();
        Assert.That(old.AskAiPanelWidth, Is.EqualTo(MonitorPreferences.AskAiDefaultWidth));

        await store.SaveAsync(old with { AskAiPanelWidth = MonitorPreferences.AskAiMinimumWidth });
        Assert.That((await store.LoadAsync()).AskAiPanelWidth, Is.EqualTo(MonitorPreferences.AskAiMinimumWidth));

        await store.SaveAsync(old with { AskAiPanelWidth = 520.5 });
        Assert.That((await store.LoadAsync()).AskAiPanelWidth, Is.EqualTo(520.5));
        Assert.That(PreferenceStore.Validate(old with { AskAiPanelWidth = 900 }).AskAiPanelWidth,
            Is.EqualTo(MonitorPreferences.AskAiMaximumWidth));
    }

    [Test]
    [Category("Integration")]
    public async Task SaveAsync_RoundTripsValidatedPreferencesWithoutTemporaryFiles()
    {
        PreferenceStore store = new(settingsPath);
        MonitorPreferences supplied = new()
        {
            Width = 100,
            Height = 100,
            Theme = "system",
            RetentionSeconds = 1,
            MinimizeToTray = true
        };

        await store.SaveAsync(supplied);
        var loaded = await store.LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Width, Is.EqualTo(600));
            Assert.That(loaded.Height, Is.EqualTo(160));
            Assert.That(loaded.Theme, Is.EqualTo("System"));
            Assert.That(loaded.RetentionSeconds, Is.EqualTo(600));
            Assert.That(loaded.MinimizeToTray, Is.True);
            Assert.That(Directory.GetFiles(testDirectory, "*.tmp"), Is.Empty);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task GpuVisibility_OldPreferencesEnableGpu_AndHiddenStateRoundTrips()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, "{\"VisibleMetrics\":5}");
        var store = new PreferenceStore(settingsPath);
        var old = await store.LoadAsync();
        Assert.That(old.SeriesMask, Is.EqualTo(21));
        await store.SaveAsync(old with { ShowGpu = false });
        var loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.ShowGpu, Is.False);
            Assert.That(loaded.SeriesMask, Is.EqualTo(5));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task ProcessGpuRanking_DefaultsToCpu_AndRoundTrips()
    {
        var store = new PreferenceStore(settingsPath);
        Assert.That((await store.LoadAsync()).ProcessSort, Is.EqualTo(ProcessSort.Cpu));
        await store.SaveAsync(new MonitorPreferences { ProcessSort = ProcessSort.Gpu });
        Assert.That((await store.LoadAsync()).ProcessSort, Is.EqualTo(ProcessSort.Gpu));
    }

    [TestCase(600, 0, new[] { 120, 600 }, 120)]
    [TestCase(3600, 3600, new[] { 120, 600, 1800, 3600 }, 3600)]
    [TestCase(3600, 1800, new[] { 120, 600, 1800, 3600 }, 1800)]
    [TestCase(1800, 600, new[] { 120, 600, 1800 }, 600)]
    [TestCase(600, 1800, new[] { 120, 600 }, 120)]
    [TestCase(1800, 300, new[] { 120, 600, 1800 }, 120)]
    public void ChartRanges_AreFixedChoicesUpToRetention(int retention, int chosen, int[] ranges, int effective)
    {
        var preferences = new MonitorPreferences { RetentionSeconds = retention, ChartRangeSeconds = chosen };
        Assert.Multiple(() =>
        {
            Assert.That(preferences.ChartRanges, Is.EqualTo(ranges));
            Assert.That(preferences.EffectiveChartRange, Is.EqualTo(effective));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task GroupProcesses_DefaultsToIndividual_AndRoundTrips()
    {
        var store = new PreferenceStore(settingsPath);
        Assert.That((await store.LoadAsync()).GroupProcesses, Is.False);
        Assert.That((await store.LoadAsync()).ProcessTree, Is.False);
        await store.SaveAsync(new MonitorPreferences { GroupProcesses = true });
        Assert.That((await store.LoadAsync()).GroupProcesses, Is.True);
        await store.SaveAsync(new MonitorPreferences { ProcessTree = true });
        Assert.That((await store.LoadAsync()).ProcessTree, Is.True);
    }

    [Test]
    [Category("Integration")]
    public async Task ChartRange_RoundTrips_AndLegacyExpandedSettingStillLoads()
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath,
            "{\"Expanded\":true,\"RetentionSeconds\":1800,\"TopProcessCount\":10}");
        var store = new PreferenceStore(settingsPath);
        var legacy = await store.LoadAsync();
        await store.SaveAsync(legacy with { ChartRangeSeconds = 1800 });
        var loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(legacy.TopProcessCount, Is.EqualTo(10));
            Assert.That(legacy.EffectiveChartRange, Is.EqualTo(120));
            Assert.That(loaded.EffectiveChartRange, Is.EqualTo(1800));
        });
    }

    [TestCase(ResourceChartType.Focus)]
    [TestCase(ResourceChartType.LogicalProcessors)]
    [Category("Integration")]
    public async Task ResourceChartChoice_RoundTrips_AndRejectsInvalidValues(ResourceChartType type)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
        {
            ResourceChartType = type,
            FocusMetric = 5,
            SecondaryDrive = "D:"
        });
        var loaded = await store.LoadAsync();
        var saved = await File.ReadAllTextAsync(settingsPath);
        var invalid = PreferenceStore.Validate(new MonitorPreferences
        {
            ResourceChartType = (ResourceChartType)99,
            FocusMetric = 99,
            SecondaryDrive = "D:"
        });
        Assert.Multiple(() =>
        {
            Assert.That(loaded.ResourceChartType, Is.EqualTo(type));
            Assert.That(saved, Does.Contain($"\"ResourceChartType\": \"{type}\""));
            Assert.That(loaded.FocusMetric, Is.EqualTo(5));
            Assert.That(invalid.ResourceChartType, Is.EqualTo(ResourceChartType.Overlay));
            Assert.That(invalid.FocusMetric, Is.EqualTo(5));
            Assert.That(PreferenceStore.Validate(new MonitorPreferences { FocusMetric = 5 }).FocusMetric,
                Is.EqualTo(0));
        });
    }

    [TestCase("{}", GaugeStyle.Bowl)]
    [TestCase("{\"GaugeStyle\":\"Needle\"}", GaugeStyle.Needle)]
    [TestCase("{\"GaugeStyle\":\"None\"}", GaugeStyle.None)]
    [TestCase("{\"GaugeStyle\":42}", GaugeStyle.Bowl)]
    [Category("Integration")]
    public async Task GaugeStyle_DefaultsToTheBowl_AndSavesByName(string json, GaugeStyle expected)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, json);
        var store = new PreferenceStore(settingsPath);
        var loaded = await store.LoadAsync();
        await store.SaveAsync(loaded);
        var saved = await File.ReadAllTextAsync(settingsPath);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.GaugeStyle, Is.EqualTo(expected));
            Assert.That(saved, Does.Contain($"\"GaugeStyle\": \"{expected}\""));
        });
    }

    [Test]
    public void TemperatureUnit_DefaultsToCelsius_RejectsUnknownValues_AndSettingsApplyIt()
    {
        var defaulted = PreferenceStore.Validate(new MonitorPreferences());
        var invalid = PreferenceStore.Validate(new MonitorPreferences { TemperatureUnit = (TemperatureUnit)42 });
        var applied = SettingsWindow.ApplySettings(new MonitorPreferences { TemperatureUnit = TemperatureUnit.Celsius },
            new MonitorPreferences { TemperatureUnit = TemperatureUnit.Fahrenheit });
        Assert.Multiple(() =>
        {
            Assert.That(defaulted.TemperatureUnit, Is.EqualTo(TemperatureUnit.Celsius));
            Assert.That(invalid.TemperatureUnit, Is.EqualTo(TemperatureUnit.Celsius));
            Assert.That(applied.TemperatureUnit, Is.EqualTo(TemperatureUnit.Fahrenheit));
        });
    }

    [Test]
    [Category("Integration")]
    public async Task TemperatureUnit_RoundTripsAsItsNamedJsonValue()
    {
        Directory.CreateDirectory(testDirectory);
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { TemperatureUnit = TemperatureUnit.Fahrenheit });
        var loaded = await store.LoadAsync();
        var json = await File.ReadAllTextAsync(settingsPath);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.TemperatureUnit, Is.EqualTo(TemperatureUnit.Fahrenheit));
            Assert.That(json, Does.Contain("\"TemperatureUnit\": \"Fahrenheit\""));
        });
    }

    [TestCase("{}", 120)]
    [TestCase("{\"GaugePeakDisplay\":\"NativeValue\",\"GaugePeakWindowSeconds\":300}", 300)]
    [TestCase("{\"GaugePeakDisplay\":42,\"GaugePeakWindowSeconds\":42}", 120)]
    [Category("Integration")]
    public async Task GaugePeakWindow_DefaultsAndRejectsUnsupportedValues(string json, int seconds)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, json);
        var store = new PreferenceStore(settingsPath);
        var loaded = await store.LoadAsync();
        await store.SaveAsync(loaded);
        var saved = await File.ReadAllTextAsync(settingsPath);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.GaugePeakWindowSeconds, Is.EqualTo(seconds));
            Assert.That(saved, Does.Contain($"\"GaugePeakWindowSeconds\": {seconds}"));
            Assert.That(saved, Does.Not.Contain("\"GaugePeakDisplay\""));
        });
    }

    [TestCase("{\"SortByGpu\":true}", ProcessSort.Gpu)]
    [TestCase("{\"SortByGpu\":false}", ProcessSort.Cpu)]
    [TestCase("{\"ProcessSort\":\"Memory\"}", ProcessSort.Memory)]
    [TestCase("{\"ProcessSort\":\"Threads\"}", ProcessSort.Threads)]
    [TestCase("{\"ProcessSort\":\"Handles\"}", ProcessSort.Handles)]
    [TestCase("{\"ProcessSort\":\"Io\",\"SortByGpu\":true}", ProcessSort.Io)]
    [TestCase("{\"ProcessSort\":42}", ProcessSort.Cpu)]
    [Category("Integration")]
    public async Task ProcessSort_MigratesLegacyGpuFlag_AndRejectsUnknownValues(string json, ProcessSort expected)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, json);
        var store = new PreferenceStore(settingsPath);
        var loaded = await store.LoadAsync();
        await store.SaveAsync(loaded);
        var saved = await File.ReadAllTextAsync(settingsPath);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.ProcessSort, Is.EqualTo(expected));
            Assert.That(saved, Does.Contain($"\"ProcessSort\": \"{expected}\""));
            Assert.That(saved, Does.Not.Contain("SortByGpu"));
        });
    }

    [Test]
    [Category("Integration")]
    public void SaveAsync_CanceledBeforeWriting_ThrowsWithoutCreatingPreferences()
    {
        PreferenceStore store = new(settingsPath);
        using CancellationTokenSource cancellationSource = new();
        cancellationSource.Cancel();

        Assert.That(async () => await store.SaveAsync(new MonitorPreferences(), cancellationSource.Token),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(File.Exists(settingsPath), Is.False);
    }

    [TestCase(5)]
    [TestCase(10)]
    [TestCase(15)]
    [TestCase(20)]
    [TestCase(50)]
    [TestCase(0)]
    [Category("Integration")]
    public async Task TopProcessCount_RoundTrips(int count)
    {
        PreferenceStore store = new(settingsPath);
        await store.SaveAsync(new MonitorPreferences { TopProcessCount = count });
        Assert.That((await store.LoadAsync()).TopProcessCount, Is.EqualTo(count));
    }

    [TestCase("{}")]
    [TestCase("{\"TopProcessCount\":7}")]
    [TestCase("{\"TopProcessCount\":1000000}")]
    [Category("Integration")]
    public async Task TopProcessCount_MissingOrUnsupported_UsesFive(string json)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, json);
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).TopProcessCount, Is.EqualTo(5));
    }

    [TestCase(0)]
    [TestCase(5)]
    [TestCase(10)]
    [TestCase(15)]
    [TestCase(20)]
    [TestCase(50)]
    [Category("Integration")]
    public async Task ServiceAndProcessCountsRoundTripIndependently(int serviceCount)
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { TopProcessCount = 0, TopServiceCount = serviceCount });
        var loaded = await new PreferenceStore(settingsPath).LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.TopProcessCount, Is.Zero);
            Assert.That(loaded.TopServiceCount, Is.EqualTo(serviceCount));
        });
    }

    [TestCase("{}")]
    [TestCase("{\"TopServiceCount\":7}")]
    [TestCase("{\"TopServiceCount\":-1}")]
    [Category("Integration")]
    public async Task ServiceCountMissingOrInvalidDefaultsToTwenty(string json)
    {
        Directory.CreateDirectory(testDirectory);
        await File.WriteAllTextAsync(settingsPath, json);
        Assert.That((await new PreferenceStore(settingsPath).LoadAsync()).TopServiceCount, Is.EqualTo(20));
    }

    [TestCase("C:\\Program Files\\WinMon\\WinMon.exe", true)]
    [TestCase("C:\\Program Files\\dotnet\\dotnet.exe", false)]
    [TestCase("C:\\Program Files\\dotnet\\testhost.exe", false)]
    [TestCase(null, false)]
    public void CanRegisterExecutablePath_DevelopmentHostsAreRejected(string? executablePath, bool expected)
    {
        Assert.That(StartupRegistration.CanRegisterExecutablePath(executablePath), Is.EqualTo(expected));
    }

    [TestCase("\"C:\\Tools\\WinMon\\WinMon.exe\"", true)]
    [TestCase("c:\\tools\\winmon\\WINMON.EXE", true)]
    [TestCase("\"D:\\Old\\WinMon\\WinMon.exe\"", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsRegistration_OnlyThisExecutableCounts(string? value, bool expected)
    {
        Assert.That(StartupRegistration.IsRegistration(value, "C:\\Tools\\WinMon\\WinMon.exe"), Is.EqualTo(expected));
    }

    [Test]
    public void ApplySettings_TakesOnlyDialogSettings_AndKeepsChoicesMadeInTheWindowMeanwhile()
    {
        var opened = new MonitorPreferences
            { Theme = "Dark", RetentionSeconds = 600, GroupProcesses = false, CompactMode = false };
        var confirmed = opened with
        {
            Theme = "Light", RetentionSeconds = 1800, MinimizeToTray = !opened.MinimizeToTray,
            GaugeStyle = GaugeStyle.SegmentedBar, StartupView = StartupViewMode.Full,
            NetworkInterfaceId = "chosen-adapter", GaugePeakWindowSeconds = 300,
            KeepResourceTrends = false, RecordPerformanceLog = true
        };
        // While the confirmed settings were being saved, the user grouped processes and pinned one.
        var current = opened with
        {
            GroupProcesses = true, CompactMode = true,
            PinnedProcesses = [new SavedProcessPin(10, 100, "pinned", "", "", null, false)]
        };

        var applied = SettingsWindow.ApplySettings(current, confirmed);

        Assert.Multiple(() =>
        {
            Assert.That(applied.Theme, Is.EqualTo("Light"));
            Assert.That(applied.RetentionSeconds, Is.EqualTo(1800));
            Assert.That(applied.MinimizeToTray, Is.EqualTo(confirmed.MinimizeToTray));
            Assert.That(applied.GaugeStyle, Is.EqualTo(GaugeStyle.SegmentedBar));
            Assert.That(applied.GaugePeakWindowSeconds, Is.EqualTo(300));
            Assert.That(applied.StartupView, Is.EqualTo(StartupViewMode.Full));
            Assert.That(applied.NetworkInterfaceId, Is.EqualTo("chosen-adapter"));
            Assert.That(applied.KeepResourceTrends, Is.False);
            Assert.That(applied.RecordPerformanceLog, Is.True);
            Assert.That(applied.GroupProcesses, Is.True);
            Assert.That(applied.CompactMode, Is.True);
            Assert.That(applied.PinnedProcesses.Single().Name, Is.EqualTo("pinned"));
        });
    }

    [TestCase(StartupViewMode.LastUsed, false, false)]
    [TestCase(StartupViewMode.LastUsed, true, true)]
    [TestCase(StartupViewMode.Full, true, false)]
    [TestCase(StartupViewMode.Compact, false, true)]
    public void StartupView_ResolvesWithoutChangingTheLastUsedChoice(StartupViewMode mode,
        bool lastUsedCompact, bool expectedCompact)
    {
        var preferences = new MonitorPreferences { StartupView = mode, CompactMode = lastUsedCompact };

        Assert.Multiple(() =>
        {
            Assert.That(preferences.StartCompact, Is.EqualTo(expectedCompact));
            Assert.That(preferences.CompactMode, Is.EqualTo(lastUsedCompact));
        });
    }

    [Test]
    public void StartupView_UnknownValueFallsBackToLastUsed()
    {
        var validated = PreferenceStore.Validate(new MonitorPreferences
            { StartupView = (StartupViewMode)99, CompactMode = true });

        Assert.Multiple(() =>
        {
            Assert.That(validated.StartupView, Is.EqualTo(StartupViewMode.LastUsed));
            Assert.That(validated.StartCompact, Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task StartupView_RoundTripsAsAChoiceSeparateFromTheLastUsedView()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences
            { StartupView = StartupViewMode.Full, CompactMode = true });

        var loaded = await store.LoadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(loaded.StartupView, Is.EqualTo(StartupViewMode.Full));
            Assert.That(loaded.CompactMode, Is.True);
            Assert.That(loaded.StartCompact, Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task NetworkInterfaceId_RoundTripsAndBlankValueResetsToAutomatic()
    {
        var store = new PreferenceStore(settingsPath);
        await store.SaveAsync(new MonitorPreferences { NetworkInterfaceId = " {adapter-guid} " });
        Assert.That((await store.LoadAsync()).NetworkInterfaceId, Is.EqualTo("{adapter-guid}"));

        await store.SaveAsync(new MonitorPreferences { NetworkInterfaceId = "  " });
        Assert.That((await store.LoadAsync()).NetworkInterfaceId, Is.Null);
    }

    [Test]
    [Category("Integration")]
    public async Task ProcessNetworkMonitoring_DefaultsDisabledAndRoundTrips()
    {
        var store = new PreferenceStore(settingsPath);

        Assert.That((await store.LoadAsync()).ProcessNetworkMonitoringEnabled, Is.False);
        await store.SaveAsync(new MonitorPreferences { ProcessNetworkMonitoringEnabled = true });

        Assert.That((await store.LoadAsync()).ProcessNetworkMonitoringEnabled, Is.True);
    }
}
