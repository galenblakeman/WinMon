using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using MonCore.Headless;
using MonCore.Mcp;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed record HardwareResponse(
    int SchemaVersion,
    DateTimeOffset TimestampUtc,
    string Status,
    bool Truncated,
    HardwareInventorySnapshot? Data)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RetryAfterSeconds { get; init; }

    internal static HardwareResponse From(HardwareInventorySnapshot inventory, bool includeIdentifiers)
    {
        var data = HardwareProjection.Safe(inventory with { IdentifiersIncluded = includeIdentifiers },
            out var changed);
        var status = data.Status is "ok" or "partial" or "unavailable" ? data.Status : "unavailable";
        return new(data.SchemaVersion, data.CollectionCompletedUtc,
            changed && status == "ok" ? "partial" : status, data.Truncated || changed, data);
    }
}

internal static class Responses
{
    internal const int MaximumBytes = McpResponseBudget.MaximumBytes;
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
        { Converters = { new UtcTimestampConverter() } };

    internal static string Text(string value) => McpText.Safe(value);

    internal static DiagnosticResponse Envelope(HeadlessRuntime owner, PublishedFrame? published,
        object? data, string status = "ok", int count = 0, bool truncated = false, bool allowHistorical = false)
    {
        var envelope = McpObservationEnvelope.Create(published, owner.UtcNow,
            published is not null && owner.IsFresh(published), data, status, count, truncated, allowHistorical);
        return new DiagnosticResponse(1, envelope.TimestampUtc, envelope.Status, envelope.Freshness,
            envelope.CollectionIntervalSeconds, envelope.IsGap, envelope.UnavailableProcesses,
            envelope.CollectionError, envelope.Data, envelope.Truncated, envelope.ReturnedCount);
    }

    internal static CallToolResult Result(DiagnosticResponse response)
    {
        return McpResponseBudget.Fit(response, current =>
        {
            var trimmed = TrimDiagnosticData(current.Data);
            return current with { Data = trimmed.Data, ReturnedCount = trimmed.Count, Truncated = true };
        }, current => current.Status is "invalidInput" or "busy" or "identityMismatch" or "approvalRequired" or
            "fileExists", Json);
    }

    internal static (object? Data, int Count) TrimDiagnosticData(object? data)
    {
        return data switch
        {
            UsageResult usage => (usage with { Apps = usage.Apps.Take(usage.Apps.Length / 2).ToArray() },
                usage.Apps.Length / 2),
            BackgroundTrafficResult traffic => (traffic with { Apps = traffic.Apps.Take(traffic.Apps.Length / 2).ToArray() },
                traffic.Apps.Length / 2),
            ArchivedUsageResult usage => (usage with { Apps = usage.Apps.Take(usage.Apps.Length / 2).ToArray() },
                usage.Apps.Length / 2),
            RollingUsageResult usage => (usage with { Apps = usage.Apps.Take(usage.Apps.Length / 2).ToArray() },
                usage.Apps.Length / 2),
            PortOwnerResult ports => (ports with { Owners = ports.Owners.Take(ports.Owners.Length / 2).ToArray() },
                ports.Owners.Length / 2),
            StartupInventoryObservation startup => (startup with { Entries = startup.Entries.Take(startup.Entries.Length / 2).ToArray() },
                startup.Entries.Length / 2),
            ResourceTrendsResult trends when trends.Points.Length > 1 => TrimTrends(trends),
            IncidentBundleResult incident when incident.Points.Length > 0 || incident.Events.Length > 0 =>
                TrimIncident(incident),
            DetailedHistoryResult detailed when detailed.Points.Length > 0 => TrimDetailed(detailed),
            HistoryResult history => (
                history with { Points = history.Points.TakeLast(history.Points.Length / 2).ToArray() },
                history.Points.Length / 2),
            PerformanceResult performance => (
                performance with { Trend = performance.Trend.Take(performance.Trend.Length / 2).ToArray() },
                performance.Trend.Length / 2),
            ConnectionResult connections => (
                connections with
                {
                    Connections = connections.Connections.Take(connections.Connections.Length / 2).ToArray()
                }, connections.Connections.Length / 2),
            TrafficResult traffic => (
                traffic with { Processes = traffic.Processes.Take(traffic.Processes.Length / 2).ToArray() },
                traffic.Processes.Length / 2),
            CrashListResult crashes => TrimCrash(crashes),
            Array entries => TrimList(entries),
            _ => (null, 0)
        };
    }

    // Plain lists have no page cursor to fetch dropped rows, so drop a sixteenth at a time instead of half.
    private static (object Data, int Count) TrimList(Array entries)
    {
        var count = Math.Max(0, entries.Length - Math.Max(1, entries.Length / 16));
        return (entries.Cast<object>().Take(count).ToArray(), count);
    }

    private static (ResourceTrendsResult Data, int Count) TrimTrends(ResourceTrendsResult source)
    {
        var points = source.Points.TakeLast(source.Points.Length / 2).ToArray();
        return (source with { Points = points, NextBeforeUtc = points[0].MinuteUtc }, points.Length);
    }

    internal static (IncidentBundleResult Data, int Count) TrimIncident(IncidentBundleResult source)
    {
        if (source.DiskTrace is { Processes.Length: > 0 } trace)
        {
            var processes = trace.Processes.Take(trace.Processes.Length / 2).ToArray();
            return (source with { DiskTrace = trace with { Processes = processes } }, source.Points.Length);
        }

        if (source.Points.Length > 1)
        {
            var points = source.Points.Take(source.Points.Length / 2).ToArray();
            return (source with { Points = points }, points.Length);
        }

        if (source.Events.Length > 0)
            return (source with { Events = source.Events.Take(source.Events.Length / 2).ToArray() },
                source.Points.Length);
        // Keep the page cursor moving even when one unusually large observation exceeds the budget.
        var point = source.Points[0];
        return (source with
        {
            Points =
            [
                point with
                {
                    Processes = [], Started = point.Started is null ? null : [],
                    Stopped = point.Stopped is null ? null : [], Traffic = point.Traffic is null ? null : [],
                    MoreProcesses = point.MoreProcesses || point.Processes.Length > 0
                }
            ]
        }, 1);
    }

    private static (DetailedHistoryResult Data, int Count) TrimDetailed(DetailedHistoryResult source)
    {
        if (source.Points.Length > 1)
        {
            var points = source.Points.Take(Math.Max(1, source.Points.Length / 2)).ToArray();
            return (source with { Points = points, NextOffset = source.Offset + points.Length }, points.Length);
        }

        var point = source.Points[0];
        return (source with
        {
            Points = [point with { Processes = [], MoreProcesses = point.MoreProcesses || point.Processes.Length > 0 }]
        }, 1);
    }

    internal static CallToolResult HardwareResult(HardwareResponse response)
    {
        return McpResponseBudget.Fit(response, current =>
        {
            var trimmed = current.Data is null ? null : HardwareProjection.Trim(current.Data);
            if (trimmed is null) return null;
            return current with
            {
                Data = trimmed with
                {
                    Truncated = true,
                    Status = trimmed.Status == "ok" ? "partial" : trimmed.Status
                },
                Truncated = true,
                Status = current.Status == "ok" ? "partial" : current.Status
            };
        }, current => current.Status == "busy", Json);
    }

    private static CrashListResult Trim(CrashListResult source)
    {
        if (source.Groups.Length > 1)
            return source with { Groups = source.Groups.Take((source.Groups.Length + 1) / 2).ToArray() };
        if (source.Groups.Length == 0) return source;
        var group = source.Groups[0];
        return group.Versions.Length > 1
            ? source with
            {
                Groups = [group with { Versions = group.Versions.Take((group.Versions.Length + 1) / 2).ToArray() }]
            }
            : source with { Groups = [] };
    }

    private static (object? Data, int Count) TrimCrash(CrashListResult source)
    {
        var trimmed = Trim(source);
        return (trimmed, trimmed.Groups.Length);
    }
}

/// <summary>Samples carry local offsets, so every timestamp is converted once, where responses are written.</summary>
internal sealed class UtcTimestampConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.GetDateTimeOffset();
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToUniversalTime());
    }
}

internal static class HardwareProjection
{
    internal static HardwareInventorySnapshot Safe(HardwareInventorySnapshot source, out bool changed)
    {
        var cpu = ProjectCpu();
        var board = ProjectMotherboard();
        var memory = ProjectMemory();
        var graphics = ProjectGraphics();
        var disks = ProjectDisks();
        var volumes = ProjectVolumes();
        var network = ProjectNetwork();
        cpu = Clipped(cpu, CpuClipped());
        board = Clipped(board, MotherboardClipped());
        memory = Clipped(memory, MemoryClipped());
        graphics = Clipped(graphics, GraphicsClipped());
        disks = Clipped(disks, DisksClipped());
        volumes = Clipped(volumes, VolumesClipped());
        network = Clipped(network, NetworkClipped());
        IHardwareSection[] sections = [cpu, board, memory, graphics, disks, volumes, network];
        changed = sections.Any(section => section.Truncated);
        return source with
        {
            Status = changed && source.Status == "ok" ? "partial" : source.Status,
            Truncated = source.Truncated || changed, Cpu = cpu, Motherboard = board, Memory = memory,
            Graphics = graphics, Disks = disks, Volumes = volumes, Network = network
        };

        // Local functions share the identifier-policy capture across both passes.
        HardwareSection<HardwareCpu> ProjectCpu()
        {
            return SafeSection(source.Cpu) with
            {
                Data = source.Cpu.Data is { } cpuData
                    ? cpuData with
                    {
                        Names = cpuData.Names.Take(256).Select(x => Text(x) ?? "").ToArray(),
                        Processors = cpuData.Processors.Take(256).Select(Safe).ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareMotherboards> ProjectMotherboard()
        {
            return SafeSection(source.Motherboard) with
            {
                Data = source.Motherboard.Data is { } boardData
                    ? boardData with
                    {
                        Items = boardData.Items.Take(256).Select(x => x with
                        {
                            Manufacturer = Text(x.Manufacturer), Product = Text(x.Product),
                            Version = Text(x.Version),
                            SerialNumber = source.IdentifiersIncluded ? Text(x.SerialNumber) : null
                        }).ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareMemory> ProjectMemory()
        {
            return SafeSection(source.Memory) with
            {
                Data = source.Memory.Data is { } memoryData
                    ? memoryData with
                    {
                        Modules = memoryData.Modules.Take(256).Select(x => x with
                        {
                            DeviceLocator = Text(x.DeviceLocator), BankLabel = Text(x.BankLabel),
                            Manufacturer = Text(x.Manufacturer), PartNumber = Text(x.PartNumber)
                        }).ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareGraphics> ProjectGraphics()
        {
            return SafeSection(source.Graphics) with
            {
                Data = source.Graphics.Data is { } graphicsData
                    ? graphicsData with
                    {
                        Adapters = graphicsData.Adapters.Take(256).Select(x => x with { Name = Text(x.Name) })
                            .ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareDisks> ProjectDisks()
        {
            return SafeSection(source.Disks) with
            {
                Data = source.Disks.Data is { } disksData
                    ? disksData with
                    {
                        Items = disksData.Items.Take(256).Select(x => x with
                        {
                            Model = Text(x.Model), Manufacturer = Text(x.Manufacturer),
                            DriveLetters = x.DriveLetters?.Take(256).Select(Text).Where(x => x is not null)
                                .Cast<string>().ToArray()
                        }).ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareVolumes> ProjectVolumes()
        {
            return SafeSection(source.Volumes) with
            {
                Data = source.Volumes.Data is { } volumesData
                    ? volumesData with
                    {
                        Items = volumesData.Items.Take(256).Select(x => x with
                        {
                            Name = Text(x.Name) ?? "",
                            Label = source.IdentifiersIncluded ? Text(x.Label) : null,
                            FileSystem = Text(x.FileSystem)
                        }).ToArray()
                    }
                    : null
            };
        }

        HardwareSection<HardwareNetwork> ProjectNetwork()
        {
            return SafeSection(source.Network) with
            {
                Data = source.Network.Data is { } networkData
                    ? networkData with
                    {
                        Adapters = networkData.Adapters.Take(256).Select(x => x with
                        {
                            Name = source.IdentifiersIncluded ? Text(x.Name) : null,
                            Description = Text(x.Description)
                        }).ToArray()
                    }
                    : null
            };
        }

        bool CpuClipped()
        {
            return source.Cpu.Data is { } c && (c.Names.Length > 256 || c.Processors.Length > 256 ||
                                                c.Names.Any(ClippedText) || c.Processors.Any(p =>
                                                    new[] { p.Name, p.Manufacturer, p.SocketDesignation, p.DeviceId }
                                                        .Any(ClippedText)));
        }

        bool MotherboardClipped()
        {
            return source.Motherboard.Data is { } b && (b.Items.Length > 256 || b.Items.Any(x =>
                new[] { x.Manufacturer, x.Product, x.Version, source.IdentifiersIncluded ? x.SerialNumber : null }.Any(
                    ClippedText)));
        }

        bool MemoryClipped()
        {
            return source.Memory.Data is { } m && (m.Modules.Length > 256 || m.Modules.Any(x =>
                new[] { x.DeviceLocator, x.BankLabel, x.Manufacturer, x.PartNumber }.Any(ClippedText)));
        }

        bool GraphicsClipped()
        {
            return source.Graphics.Data is { } g &&
                   (g.Adapters.Length > 256 || g.Adapters.Any(x => ClippedText(x.Name)));
        }

        bool DisksClipped()
        {
            return source.Disks.Data is { } d && (d.Items.Count > 256 || d.Items.Any(x =>
                ClippedText(x.Model) || ClippedText(x.Manufacturer) || x.DriveLetters?.Length > 256 ||
                x.DriveLetters?.Any(ClippedText) == true));
        }

        bool VolumesClipped()
        {
            return source.Volumes.Data is { } v && (v.Items.Length > 256 || v.Items.Any(x =>
                new[] { x.Name, x.FileSystem, source.IdentifiersIncluded ? x.Label : null }.Any(ClippedText)));
        }

        bool NetworkClipped()
        {
            return source.Network.Data is { } n && (n.Adapters.Length > 256 || n.Adapters.Any(x =>
                ClippedText(x.Description) || (source.IdentifiersIncluded && ClippedText(x.Name))));
        }
    }

    internal static HardwareInventorySnapshot? Trim(HardwareInventorySnapshot source)
    {
        var counts = new[]
        {
            source.Cpu.Data?.Processors.Length ?? 0, source.Motherboard.Data?.Items.Length ?? 0,
            source.Memory.Data?.Modules.Length ?? 0, source.Graphics.Data?.Adapters.Length ?? 0,
            source.Disks.Data?.Items.Count ?? 0, source.Volumes.Data?.Items.Length ?? 0,
            source.Network.Data?.Adapters.Length ?? 0,
            source.Cpu.Data?.Names.Length ?? 0
        };
        var index = Array.IndexOf(counts, counts.Max());
        if (counts[index] == 0) return null;
        return index switch
        {
            0 => source with
            {
                Cpu = Take(source.Cpu,
                    source.Cpu.Data! with
                    {
                        Processors = source.Cpu.Data!.Processors.Take(Half(counts[0])).ToArray()
                    })
            },
            1 => source with
            {
                Motherboard = Take(source.Motherboard,
                    source.Motherboard.Data! with
                    {
                        Items = source.Motherboard.Data!.Items.Take(Half(counts[1])).ToArray()
                    })
            },
            2 => source with
            {
                Memory = Take(source.Memory,
                    source.Memory.Data! with
                    {
                        Modules = source.Memory.Data!.Modules.Take(Half(counts[2])).ToArray()
                    })
            },
            3 => source with
            {
                Graphics = Take(source.Graphics,
                    source.Graphics.Data! with
                    {
                        Adapters = source.Graphics.Data!.Adapters.Take(Half(counts[3])).ToArray()
                    })
            },
            4 => source with
            {
                Disks = Take(source.Disks,
                    source.Disks.Data! with { Items = source.Disks.Data!.Items.Take(Half(counts[4])).ToArray() })
            },
            5 => source with
            {
                Volumes = Take(source.Volumes,
                    source.Volumes.Data! with
                    {
                        Items = source.Volumes.Data!.Items.Take(Half(counts[5])).ToArray()
                    })
            },
            6 => source with
            {
                Network = Take(source.Network,
                    source.Network.Data! with
                    {
                        Adapters = source.Network.Data!.Adapters.Take(Half(counts[6])).ToArray()
                    })
            },
            _ => source with
            {
                Cpu = Take(source.Cpu,
                    source.Cpu.Data! with { Names = source.Cpu.Data!.Names.Take(Half(counts[7])).ToArray() })
            }
        };
    }

    private static HardwareProcessor Safe(HardwareProcessor value)
    {
        return value with
        {
            Name = Text(value.Name), Manufacturer = Text(value.Manufacturer),
            SocketDesignation = Text(value.SocketDesignation), DeviceId = Text(value.DeviceId)
        };
    }

    private static bool ClippedText(string? value)
    {
        return value is not null && (value.Length > 512 || value.Any(char.IsControl));
    }

    private static HardwareSection<T> Clipped<T>(HardwareSection<T> section, bool clipped)
    {
        return clipped ? Take(section, section.Data!) : section;
    }

    private static HardwareSection<T> SafeSection<T>(HardwareSection<T> section)
    {
        return section with
        {
            Status = section.Status is "ok" or "partial" or "unavailable" ? section.Status : "unavailable",
            Issues = section.Issues.Take(16).Where(x => x is "providerUnavailable" or "readFailed" or "truncated")
                .Distinct().ToArray()
        };
    }

    private static HardwareSection<T> Take<T>(HardwareSection<T> section, T data)
    {
        return section with
        {
            Data = data, Truncated = true, Issues = section.Issues.Append("truncated").Distinct().ToArray(),
            Status = section.Status == "ok" ? "partial" : section.Status
        };
    }

    private static int Half(int count)
    {
        return Math.Max(0, count / 2);
    }

    private static string? Text(string? value)
    {
        return value is null ? null : Responses.Text(value);
    }
}
