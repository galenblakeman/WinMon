using MonCore.Windows.Monitoring;

namespace WinMon.Ai;

internal static class AiHardwareSkill
{
    internal const string AnswerGuidance =
        "Summarize only the hardware facts shown below. Copy model names, counts and units exactly. " +
        "Unavailable means WinMon could not read the value. Do not infer missing hardware or add estimates.";

    private const int ItemLimit = 8;
    private const int LabelLimit = 160;
    private static readonly WindowsHardwareInventoryProvider Inventory = new();
    private static readonly SemaphoreSlim ReadSlot = new(1, 1);

    internal static async Task<string?> ReadAsync(CancellationToken token,
        Func<CancellationToken, Task<HardwareInventorySnapshot>>? read = null)
    {
        if (!await ReadSlot.WaitAsync(0, token)) return null;
        Task<HardwareInventorySnapshot> worker;
        try
        {
            worker = read is null ? Inventory.ReadAsync(new(IncludeIdentifiers: false), token) : read(token);
        }
        catch
        {
            ReadSlot.Release();
            throw;
        }

        // A Windows inventory query can still be unwinding when the chat is canceled.
        _ = worker.ContinueWith(completed =>
        {
            _ = completed.Exception;
            ReadSlot.Release();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Format(await worker.WaitAsync(token));
    }

    private static IEnumerable<string> ProcessorFacts(HardwareCpu? cpu) => new[]
    {
        cpu?.PhysicalCores is { } cores ? Strings.Format(Strings.PhysicalCores, cores) : "",
        cpu?.LogicalProcessors is { } logical ? Strings.Format(Strings.LogicalProcessorsHeading, logical) : ""
    }.Concat(Models(cpu?.Names).Concat(Models(cpu?.Processors.Select(item => item.Name))).Distinct());

    private static IEnumerable<string> MemoryFacts(HardwareMemory? memory) =>
        new[] { Size(memory?.InstalledBytes) }.Concat(
            Models(memory?.Modules.Select(item => item.MemoryTypeName)).Distinct());

    internal static string? Format(HardwareInventorySnapshot inventory)
    {
        var lines = new List<string>
        {
            Strings.MenuHardwareInfo,
            AiSkillData.Timestamp(inventory.CollectionCompletedUtc)
        };
        var known = false;
        var limited = inventory.Truncated;
        AddSection(Strings.CPU, ProcessorFacts(inventory.Cpu.Data));
        AddSection(Strings.Motherboard, inventory.Motherboard.Data?.Items.Select(item =>
            Join(Label(item.Manufacturer), Label(item.Product), Label(item.Version))));
        AddSection(Strings.InstalledMemory, MemoryFacts(inventory.Memory.Data));
        AddSection(Strings.GraphicsAdapters, inventory.Graphics.Data?.Adapters.Select(item =>
            Strings.Format(Strings.DedicatedVideoMemoryGiB, Label(item.Name), item.DedicatedBytes / 1_073_741_824d)));
        AddSection(Strings.PhysicalDrives, inventory.Disks.Data?.Items.Select(item =>
            Join(Label(item.Model), Size(item.CapacityBytes), Label(item.MediaTypeName), Label(item.BusTypeName))));
        AddSection(Strings.NetworkAdapters,
            Models(inventory.Network.Data?.Adapters.Select(item => item.Description)).Distinct());
        if (limited || inventory.Status != "ok") lines.Add(Strings.HardwarePartialInformation);
        return known ? string.Join("\n", lines) : null;

        void AddSection(string title, IEnumerable<string>? values)
        {
            var items = values?.Where(value => value.Length > 0).Take(ItemLimit + 1).ToArray() ?? [];
            limited |= items.Length > ItemLimit;
            known |= items.Length > 0;
            lines.Add($"{title}: " + (items.Length == 0 ? Strings.Unavailable : string.Join("; ", items.Take(ItemLimit))));
        }
    }

    private static IEnumerable<string> Models(IEnumerable<string?>? values) => values?.Select(Label) ?? [];

    private static string Label(string? value) => string.IsNullOrWhiteSpace(value) ? "" :
        new string(value.Trim().Take(LabelLimit).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());

    private static string Size(ulong? bytes) =>
        bytes is { } value ? Strings.Format(Strings.CapacityGiB, value / 1_073_741_824d) : "";

    private static string Join(params string[] values) => string.Join(" · ", values.Where(value => value.Length > 0));
}
