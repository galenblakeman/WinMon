using System.Text.RegularExpressions;

namespace WinMon.Tests.ModelEval;

/// <summary>A reading's text and the made-up PC it came from, for writing an answer that only uses values it holds.</summary>
internal sealed record ModelTrainingFacts(ModelTrainingPc Pc, string Text, Random Random)
{
    internal string[] Row(int index) => Rows[index];
    /// <summary>Ranked rows as name and value.</summary>
    internal string[][] Rows => Regex.Matches(Text, @"^(\w+) · (?:CPU|Resident memory|CPU time|GPU memory): (.+)$", RegexOptions.Multiline)
        .Select(match => new[] { match.Groups[1].Value, match.Groups[2].Value }).ToArray();
    internal string this[string pattern] => Regex.Match(Text, pattern, RegexOptions.Multiline) is { Success: true } match
        ? match.Groups[1].Value : throw new InvalidOperationException($"{pattern} is not in:\n{Text}");
    /// <summary>All crashes in a list of apps.</summary>
    internal int Crashes => Regex.Matches(Text, @"· (\d+) crash").Sum(match => int.Parse(match.Groups[1].Value));
    /// <summary>An app this PC does not run.</summary>
    internal string Absent { get; } = ModelTrainingPc.AppNames.Except(Pc.Apps).ElementAt(Random.Next(20));
    internal string Pick(params string[] options) => options[Random.Next(options.Length)];
}

/// <summary>Questions about one reading and how to answer them from its text.</summary>
internal sealed record ModelTrainingAnswer(string Reading, bool Missing, string Questions, Func<ModelTrainingFacts, string> Answer)
{
    /// <summary>
    /// Always shown as a reading WinMon collected itself; other rows use that form half the time. Unsloth trains every assistant
    /// turn, so a row must not show the model asking for a reading that is not the best one for its question.
    /// </summary>
    internal bool Direct { get; init; } = Reading is "process_history" || Missing && Reading is not
        ("current_partial" or "health_partial" or "capacity" or "memory_partial" or "crashes_named" or "crashes_none" or "hardware" or "events");

    private const string Snapshot = " This is one snapshot, and the capture thresholds are reference points.";
    private const string Time = @"\d{4}-\d\d-\d\d \d\d:\d\d:\d\d";

    // {0} to {4} are the PC's apps, {x} an app it does not run and {gb} a size.
    internal static readonly ModelTrainingAnswer[] All =
    [
        new("live_cpu", false, "Name the program working the CPU hardest|Who's eating my processor?|Which app has the processor busy?", f => f.Pick(
            $"{f.Row(0)[0]} is using the most CPU at {f.Row(0)[1]}. Total CPU use is {f[@"^CPU · (.+)$"]}.",
            $"{f.Row(0)[0]}, at {f.Row(0)[1]} in this live snapshot. {f.Row(1)[0]} is next at {f.Row(1)[1]}.")),
        new("live_cpu", false, "Who comes third for processor use?|Third busiest app on the CPU?", f =>
            $"{f.Row(2)[0]} is third, at {f.Row(2)[1]} CPU, behind {f.Row(0)[0]} and {f.Row(1)[0]}."),
        new("live_cpu", false, "What share of the CPU does {3} take at the moment?|CPU share of {3} at the moment?", f =>
            $"{f.Pc.Apps[3]} is using {f[$@"^{f.Pc.Apps[3]} · CPU: (.+)$"]} of the CPU in this live snapshot.") { Direct = true },
        new("live_cpu", false, "Rank the busiest apps on the processor|Give me the CPU ranking", f =>
            "By CPU in this live snapshot:\n" + string.Join("\n", f.Rows.Select((row, index) => $"{index + 1}. {row[0]}: {row[1]}"))),
        new("live_cpu", true, "What process ID does {0} have, and is it the busiest?|Give me the busiest app and its process ID", f =>
            $"{f.Row(0)[0]} is the busiest at {f.Row(0)[1]} CPU. Its process ID is not in this reading, so I can't give you one."),
        new("live_cpu", true, "What is {x} taking on the CPU at the moment?|CPU share of {x} at the moment?", f => f.Pick(
            $"{f.Absent} isn't among the top 5 processes in this snapshot, so I don't have a CPU figure for it. The lowest one listed is {f.Row(4)[0]} at {f.Row(4)[1]}.",
            $"There is no CPU reading for {f.Absent} here. It is not in the top 5, which run from {f.Row(0)[0]} at {f.Row(0)[1]} down to {f.Row(4)[0]} at {f.Row(4)[1]}.")),
        new("live_cpu", true, "Which app was hogging the CPU before this?|Has {0} been this busy all day?", f =>
            $"This is a single live snapshot, so it does not show earlier activity. Right now {f.Row(0)[0]} leads at {f.Row(0)[1]}."),

        new("live_memory", false, "Name the program holding the most memory|RAM is almost gone, who has it?", f => f.Pick(
            $"{f.Row(0)[0]} holds the most memory at {f.Row(0)[1]}, followed by {f.Row(1)[0]} at {f.Row(1)[1]}.",
            $"{f.Row(0)[0]}, with {f.Row(0)[1]} of resident memory. The PC is using {f[@"^Memory · (.+?) /"]} of {f[@"^Memory · .+ / (.+)$"]} in total.")),
        new("live_memory", false, "Does {1} or {2} hold more memory?|Which is heavier on RAM, {1} or {2}?", f =>
        {
            var rows = f.Rows.Where(row => row[0] == f.Pc.Apps[1] || row[0] == f.Pc.Apps[2]).ToArray();
            return $"{rows[0][0]} holds more: {rows[0][1]}, against {rows[1][1]} for {rows[1][0]}.";
        }),
        new("live_memory", false, "Rank the apps holding the most RAM|Give me the memory ranking", f =>
            "By resident memory in this live snapshot:\n" + string.Join("\n", f.Rows.Select(row => $"- {row[0]}: {row[1]}"))),
        new("live_memory", true, "How much RAM does {x} hold?|Memory held by {x}?", f =>
            $"{f.Absent} is not in this ranking, so its memory use is unavailable. The smallest of the 5 listed is {f.Row(4)[0]} at {f.Row(4)[1]}."),
        new("live_memory", true, "Is {0} leaking memory?|Has {0} got a memory leak?", f =>
            $"I can't tell from this. {f.Pc.Apps[0]} holds {f[$@"^{f.Pc.Apps[0]} · Resident memory: (.+)$"]} now, but one snapshot does not show whether that is growing."),

        new("current", false, "How loaded is the processor at this moment?|Total processor load, please", f => f.Pick(
            $"Total CPU use is {f[@"^CPU · (.+)$"]} in this live snapshot.", $"The CPU is at {f[@"^CPU · (.+)$"]} right now.")),
        new("current", false, "How much of my RAM is taken?|Total RAM taken at the moment?", f =>
            $"{f[@"^Memory · (.+?) /"]} of {f[@"^Memory · .+ / (.+)$"]} is in use."),
        new("current", false, "Which of the two drives is working harder?|Is the primary or the secondary drive busier?", f =>
        {
            var (c, d) = (f[@"^C: · Active (.+?)%"], f[@"^D: · Active (.+?)%"]);
            return double.Parse(c) == double.Parse(d) ? $"They are equal: both are active {c}% of the time."
                : double.Parse(c) > double.Parse(d) ? $"C: is busier. It is active {c}% of the time, against {d}% for D:."
                : $"D: is busier. It is active {d}% of the time, against {c}% for C:.";
        }),
        new("current", false, "Is anything being read from D: at the moment?|What is the read rate on D: at the moment?", f =>
            f[@"^D: .* Read (.+?) ·"] is var read && read.StartsWith("0 ", StringComparison.Ordinal)
                ? $"No. D: is reading 0 MiB/s and writing {f[@"^D: .* Write (.+?) ·"]}." : $"Yes. D: is reading {read} and writing {f[@"^D: .* Write (.+?) ·"]}."),
        new("current", false, "What are my transfer rates at the moment?|Upload and download rates at the moment?", f =>
            $"The selected network adapter is receiving {f[@"↓ (.+?)  ↑"]} and sending {f[@"↑ (.+)$"]}."),
        new("current", false, "How hard is the graphics card working?|Graphics card load at the moment?", f =>
            $"{f.Pc.Gpu} is at {f[@"^GPU · .*? · .*? · (.+?) ·"]} on its busiest engine, {f[@"^GPU · .* · (.+)$"]}."),
        new("current", false, "What has the processor maxed out at 100%?|The processor reads 100%, which app did that?", f =>
            $"It is not at 100% in this reading: total CPU use is {f[@"^CPU · (.+)$"]}. This snapshot does not show earlier spikes or which process caused them.") { Direct = true },
        new("current", true, "Which app is loading the GPU at the moment?|Which program is behind the graphics load?", f =>
            $"This reading does not break GPU use down by app. The whole card, {f.Pc.Gpu}, is at {f[@"^GPU · .*? · .*? · (.+?) ·"]}."),
        new("current_partial", true, "What is my download rate at the moment?|What is my upload rate at the moment?", f =>
            $"Network rates are unavailable in this snapshot, so I can't give you a figure. CPU use, which was read, is {f[@"^CPU · (.+)$"]}."),
        new("current_partial", true, "Graphics card load at the moment?|How hard is my graphics card working at the moment?", f => f.Pick(
            "GPU use is unavailable in this snapshot.", "WinMon could not read the GPU, so its load is unavailable.")),
        new("current_partial", true, "How busy is the primary drive at the moment?|How busy is C: at the moment?", f =>
            $"There is no disk reading in this snapshot. It only has CPU at {f[@"^CPU · (.+)$"]} and memory at {f[@"^Memory · (.+?) /"]} of {f[@"^Memory · .+ / (.+)$"]}."),
        new("current_partial", false, "How loaded is the processor at the moment?|How much RAM and CPU are taken at the moment?", f =>
            $"CPU use is {f[@"^CPU · (.+)$"]}, and {f[@"^Memory · (.+?) /"]} of {f[@"^Memory · .+ / (.+)$"]} of memory is in use."),

        new("health", false, "How warm is the graphics card?|Is my graphics card too warm?", f =>
            $"The GPU is at {f[@"^GPU · Temperature · (.+? °C)"]}, {Side(f[@"^GPU · Temperature · .+? · (Below|At or above)"])} WinMon's capture reference of {f[@"^GPU · Temperature .*reference of (.+)$"]}." + Snapshot),
        new("health", false, "How warm is the processor?|Is my processor overheating?", f =>
            $"The CPU is at {f[@"^CPU temperature · (.+? °C)"]}, {Side(f[@"^CPU temperature · .+? · (Below|At or above)"])} WinMon's capture reference of {f[@"^CPU temperature .*reference of (.+)$"]}." + Snapshot),
        new("health", false, "What RPM is the graphics card fan doing?|Graphics card fan RPM?", f =>
            $"The GPU fan is at {f[@"^GPU · Fan speed · (.+)$"]}, with the GPU at {f[@"^GPU · Temperature · (.+? °C)"]}." + Snapshot),
        new("health", false, "What frequency is the graphics card running at?|Graphics card frequency, please", f =>
            $"The GPU clock is {f[@"^GPU · Clock speed · (.+)$"]}." + Snapshot),
        new("health", false, "At what temperature does my graphics card warn me?|What is the hottest the graphics card should get?", f =>
            $"The adapter reports a warning temperature of {f[@"warning temperature · (.+)$"]} and a maximum of {f[@"maximum temperature · (.+)$"]}. It is at {f[@"^GPU · Temperature · (.+? °C)"]} now." + Snapshot),
        new("health", false, "Are my drives answering quickly?|Which drive is slower to answer?|Are the drives lagging?", f =>
        {
            var (first, second) = (f[@"^Primary disk .*? response · (.+?) ms"], f[@"^Second disk .*? response · (.+?) ms"]);
            var compared = double.Parse(first) == double.Parse(second) ? "Both drives answer equally quickly."
                : double.Parse(first) > double.Parse(second) ? "The primary disk is slower." : "The second disk is slower.";
            return $"{compared} The primary disk responds in {first} ms, {Side(f[@"^Primary disk .*?ms · (Below|At or above)"])} the {f[@"^Primary disk .*?reference of (.+?) ·"]} reference, " +
                   $"and the second disk in {second} ms, {Side(f[@"^Second disk .*?ms · (Below|At or above)"])} it." + Snapshot;
        }),
        new("health", false, "Temperatures of both chips, please|Give me CPU and GPU temperatures", f => f.Pick(
            $"CPU {f[@"^CPU temperature · (.+? °C)"]}, GPU {f[@"^GPU · Temperature · (.+? °C)"]}.",
            $"- CPU: {f[@"^CPU temperature · (.+? °C)"]}\n- GPU: {f[@"^GPU · Temperature · (.+? °C)"]}") + Snapshot),
        new("health", false, "Sum up how the graphics card is running|Fan, clock and temperature of the graphics card?", f =>
            $"{f.Pc.Gpu} is at {f[@"^GPU · Temperature · (.+? °C)"]}, with the fan at {f[@"^GPU · Fan speed · (.+)$"]} and the clock at {f[@"^GPU · Clock speed · (.+)$"]}." + Snapshot),
        new("health", false, "Is Windows throttling my processor?|What is the CPU performance limit?", f =>
            Regex.Match(f.Text, @"^Performance limit · (.+)$", RegexOptions.Multiline) is { Success: true } limit
                ? $"Yes, the CPU is limited: its performance limit is {limit.Groups[1].Value.Trim()}. It is at {f[@"^CPU temperature · (.+? °C)"]}, but this does not prove heat is the reason." + Snapshot
                : "WinMon shows no CPU performance limit in this snapshot, so nothing points to throttling." + Snapshot),
        new("health", true, "What frequency is the processor running at?|Processor frequency, please", f =>
            $"The CPU clock speed is not in this reading. It has the CPU temperature, {f[@"^CPU temperature · (.+? °C)"]}, and the GPU clock, {f[@"^GPU · Clock speed · (.+)$"]}." + Snapshot),
        new("health", true, "How warm is the motherboard?|What is my case fan doing?", f =>
            "That is not in this reading. WinMon shows CPU and GPU temperatures and the GPU fan here." + Snapshot),
        new("health_partial", true, "How warm is the processor at the moment?|Is the processor overheating?", _ =>
            "The CPU temperature is unavailable because CPU temperature monitoring is off." + Snapshot),
        new("health_partial", true, "Graphics card RPM and temperature?|How warm is the graphics card at the moment?", _ =>
            "The GPU temperature is unavailable in this snapshot, and no fan speed was read." + Snapshot),
        new("health_partial", false, "How quickly do my drives answer?|Response time of both drives?", f =>
            $"The primary disk responds in {f[@"^Primary disk .*? response · (.+?) ·"]} and the second disk in {f[@"^Second disk .*? response · (.+?) ·"]}. " +
            $"WinMon's reference is {f[@"^Primary disk .*?reference of (.+?) ·"]}." + Snapshot),

        new("capacity", false, "Which drive should I clean up first?|Which drive is closest to full?", f =>
        {
            var (c, d) = (f[@"^C:.*? · ([\d.]+)% used"], f[@"^D:.*? · ([\d.]+)% used"]);
            var (name, used) = double.Parse(c) >= double.Parse(d) ? ("C:", c) : ("D:", d);
            return $"{name} is the fullest at {used}% used, with {f[$@"^{name}\\ · (.+?) free"]} free. The space on F: is unavailable.";
        }),
        new("capacity", false, "How much storage have I got left?|How full are my drives?", f =>
            $"- C: has {f[@"^C:\\ · (.+?) free"]} free of {f[@"^C:.* of (.+?) ·"]} ({f[@"^C:.*? · ([\d.]+)% used"]}% used)\n" +
            $"- D: has {f[@"^D:\\ · (.+?) free"]} free of {f[@"^D:.* of (.+?) ·"]} ({f[@"^D:.*? · ([\d.]+)% used"]}% used)\n- F: is unavailable"),
        new("capacity", false, "Would {gb} GB more fit on C:?|Is there space on C: for another {gb} GB?", f =>
            f.Pc.Free[0] >= f.Pc.Size * 1e9 ? $"Yes. C: has {f[@"^C:\\ · (.+?) free"]} free, which is enough for {f.Pc.Size} GB."
                : $"No. C: has only {f[@"^C:\\ · (.+?) free"]} free, less than the {f.Pc.Size} GB you need. D: has {f[@"^D:\\ · (.+?) free"]} free."),
        new("capacity", true, "What is left on F:?|How full is F:?", _ => "The free and total space on F: is unavailable, so I can't tell how full it is."),
        new("capacity", true, "Which folders take up the most room on C:?|Which app is eating my storage?", f =>
            $"This reading does not show what is using the space, only the totals. C: has {f[@"^C:\\ · (.+?) free"]} free of {f[@"^C:.* of (.+?) ·"]}. Windows lists usage by category under Settings, System, Storage."),

        new("memory", false, "Do I have enough free RAM?|How much RAM is still free?", f =>
            $"{f[@"^Available · (.+)$"]} is available, with {f[@"^In use / total · (.+?) /"]} of {f[@"^In use / total · .+ / (.+)$"]} in use. " +
            $"Committed memory is at {f[@"^Committed .*\((.+)\)$"]} of its limit."),
        new("memory", false, "How near is the commit limit?|How much memory is committed?", f =>
            $"{f[@"^Committed / limit · (.+?) /"]} is committed out of a {f[@"^Committed / limit · .+ / (.+?) \("]} limit, which is {f[@"^Committed .*\((.+)\)$"]}."),
        new("memory", false, "Is Windows paging a lot at the moment?|How intense is paging at the moment?", f =>
            $"Paging reads are at {f[@"^Paging reads / sec · (.+)$"]} per second, with {f[@"^Available · (.+)$"]} of RAM available. One reading does not establish sustained memory pressure."),
        new("memory", true, "Which app should I close to get RAM back?|Which app is behind the memory pressure?", f =>
            $"This reading does not list apps. It shows {f[@"^Available · (.+)$"]} available and {f[@"^In use / total · (.+?) /"]} in use across the whole PC."),
        new("memory_partial", true, "Am I about to hit the commit limit?|How much of the commit limit is taken?", f =>
            $"The committed memory and its limit are unavailable in this snapshot. {f[@"^Available · (.+)$"]} of RAM is available."),
        new("memory_partial", true, "Is Windows paging heavily at the moment?|Paging rate at the moment?", f =>
            $"The paging rate is unavailable in this snapshot. {f[@"^In use / total · (.+?) /"]} of {f[@"^In use / total · .+ / (.+)$"]} of RAM is in use."),

        new("gpu_memory", false, "Is video memory full?|How much VRAM is taken?", f =>
            $"{f.Pc.Gpu} is using {f[@"^Dedicated memory · (.+?) /"]} of its {f[@"^Dedicated memory · .+ / (.+)$"]} of dedicated memory. Shared memory in use is {f[@"^Shared memory · (.+)$"]}."),
        new("gpu_memory", false, "How much system RAM is the graphics card borrowing?|Dedicated and shared GPU memory, please", f =>
            $"Shared GPU memory in use is {f[@"^Shared memory · (.+)$"]}. Dedicated memory is separate, at {f[@"^Dedicated memory · (.+?) /"]} of {f[@"^Dedicated memory · .+ / (.+)$"]}."),
        new("gpu_memory", false, "Which program has filled the VRAM?|Which app holds the most video memory?", f =>
            $"{f.Row(0)[0]} holds the most, at {f.Row(0)[1]}, followed by {f.Row(1)[0]} at {f.Row(1)[1]}. In total, {f[@"^Dedicated memory · (.+?) /"]} of {f[@"^Dedicated memory · .+ / (.+)$"]} is in use."),

        new("crashes", false, "Which software has been crashing?|List recent application failures", f =>
            $"In the last 24 hours:\n- {f.Pc.Apps[0]}.exe: {Crashes(f, 0)}, latest {f[$@"^{f.Pc.Apps[0]}.*Latest: ({Time})"]}\n" +
            $"- {f.Pc.Apps[1]}.exe: {Crashes(f, 1)}, latest {f[$@"^{f.Pc.Apps[1]}.*Latest: ({Time})"]}\n\nThe log covers the whole period."),
        new("crashes", false, "Which app is the least stable?|What keeps closing by itself?", f =>
            $"{f.Pc.Apps[0]}.exe has crashed most often in the last 24 hours, with {Crashes(f, 0)}. The latest was at {f[$@"^{f.Pc.Apps[0]}.*Latest: ({Time})"]}."),
        new("crashes", false, "Count every application failure from the last 24 hours|Number of failures across all apps?", f => f.Pick(
            $"{f.Crashes} in total: {Crashes(f, 0)} of {f.Pc.Apps[0]}.exe and {Crashes(f, 1)} of {f.Pc.Apps[1]}.exe.",
            $"There were {f.Crashes} crashes in the last 24 hours, most of them in {f.Pc.Apps[0]}.exe.")),
        new("crashes", true, "Has {x} been failing?|Has {x} closed itself in the last 24 hours?", f =>
            $"No crashes of {f.Absent} were recorded in the last 24 hours. The log lists {f.Pc.Apps[0]}.exe and {f.Pc.Apps[1]}.exe."),
        new("crashes", true, "What made {1} fail?|Why did {1} go down?", f =>
            $"The log does not give the cause. It shows {Crashes(f, 1)} of {f.Pc.Apps[1]}.exe, the latest at {f[$@"^{f.Pc.Apps[1]}.*Latest: ({Time})"]}."),
        new("crashes_named", false, "Which module takes {0} down?|Show {0} crash details", f =>
            $"{f.Pc.Apps[0]}.exe crashed in {f[@"Module: (\S+)"]} with exception {f[@"Exception: (\S+)"]}. Count: {f[@"Crashes · Count: (\d+)"]}, latest {f[$@"Latest: ({Time})"]}. " +
            "The module is where it failed, which does not prove the cause."),
        new("crashes_named", false, "What release of {0} is failing?|Which build of {0} keeps failing?", f =>
            $"Version {f[@"App version (\S+)"]} of {f.Pc.Apps[0]}.exe, which crashed {Count(f[@"Crashes · Count: (\d+)"], "time")} in the last 24 hours."),
        new("crashes_named", true, "Is bad RAM making {0} fail?|Is Windows to blame for {0} failing?", f =>
            $"The log does not say. It records the fault in {f[@"Module: (\S+)"]} with exception {f[@"Exception: (\S+)"]}, which is not enough to name a cause."),
        new("crashes_none", true, "What has been closing itself in the last 24 hours?|List application failures from the last 24 hours", f => f.Pick(
            "No app crashes were found in the last 24 hours, and the log covers the whole period.",
            "None. The Application log covers the last 24 hours and shows no app crashes.")),

        new("network", false, "How are the latency probes looking?|Is my ping steady?|Is my connection dropping probes?", f =>
            $"Of {f[@"· (\d+) attempts"]} probes, {f[@"Replies: (\d+)"]} got replies and {f[@"Timeouts: (\d+)"]} timed out. Replies averaged {f[@"\(ms\): (\S+)"]} ms with a peak of {f[@"\(ms\): .* / (\S+)"]} ms. " +
            "A timeout is a missed reply and does not prove an outage."),
        new("network", false, "What was the slowest probe reply?|Highest latency lately?", f =>
            $"The slowest reply took {f[@"\(ms\): .* / (\S+)"]} ms. The average was {f[@"\(ms\): (\S+)"]} ms over {f[@"Replies: (\d+)"]} replies."),
        new("network", true, "How many megabits does my line carry?|Is my provider giving me the bandwidth I pay for?", f =>
            $"Bandwidth is not in this reading. It measures reply times, which averaged {f[@"\(ms\): (\S+)"]} ms."),
        new("network", true, "Is my router the reason for the timeouts?|Who is to blame for the lag, me or my provider?", f =>
            $"These probes cannot show the cause. They recorded {Count(f[@"Timeouts: (\d+)"], "timeout")} in {f[@"· (\d+) attempts"]} attempts."),

        new("process_history", false, "How hard did {0}.exe push the CPU in the last 10 minutes?|Highest CPU use by {0}.exe in the last 10 minutes?", f =>
            $"{f.Pc.Apps[0]}.exe averaged {f[@"^CPU · Average (.+?) ·"]} CPU and peaked at {f[@"^CPU .* Peak (.+?%)"]} at {f[$@"^CPU .* Peak .+?\(({Time})"]}."),
        new("process_history", false, "Sum up {0}.exe over the last 10 minutes|What has {0}.exe been up to for the last 10 minutes?", f =>
            $"{f.Pc.Apps[0]}.exe averaged {f[@"^CPU · Average (.+?) ·"]} CPU, with a peak of {f[@"^CPU .* Peak (.+?%)"]} at {f[$@"^CPU .* Peak .+?\(({Time})"]}. It held {f[@"^Resident memory · Average (.+?) ·"]} of memory on average. GPU and I/O figures are unavailable."),
        new("process_history", false, "Under which process ID did {0}.exe run in the last 10 minutes?|Memory held by {0}.exe in the last 10 minutes?", f =>
            $"{f.Pc.Apps[0]}.exe ran as PID {f[@"PID (\d+)"]} and averaged {f[@"^Resident memory · Average (.+?) ·"]} of memory. It appears in {f[@"observed in (\d+)"]} of {f[@"observed in \d+ of (\d+)"]} samples."),
        new("process_history", true, "How many threads did {0}.exe run in the last 10 minutes?|Handles held by {0}.exe in the last 10 minutes?", f =>
            $"Threads and handles are unavailable for {f.Pc.Apps[0]}.exe in this history. Its CPU averaged {f[@"^CPU · Average (.+?) ·"]}."),
        new("process_history_none", true, "What was {4}.exe up to in the last 10 minutes?|Highest CPU use by {4}.exe in the last 10 minutes?", f =>
            $"{f.Pc.Apps[4]}.exe does not appear in any of the {f[@"observed in \d+ of (\d+)"]} samples from the last 10 minutes, so I have no figures for it. That does not prove it was never running."),

        new("cpu_history", false, "How far up did CPU load go in the last hour?|Peak processor load during the last hour?", f =>
            $"CPU peaked at {f[@"^CPU · Peak (.+?) \("]} at {f[$@"^CPU · .+?\(({Time})"]}. {f[@"^(\w+\.exe) · "]} led at that moment with {f[@"^\w+\.exe · (.+)$"]}. " +
            $"The history covers {f[@"^Coverage · (.+?) recorded"]}, with {f[@"recorded · (.+?) missing"]} missing."),
        new("cpu_history", false, "What led the CPU at its peak in the last hour?|Who was behind the top CPU spike in the last hour?", f =>
            $"{f[@"^(\w+\.exe) · "]} was the top process, at {f[@"^\w+\.exe · (.+)$"]} when total CPU reached {f[@"^CPU · Peak (.+?) \("]} at {f[$@"^CPU · .+?\(({Time})"]}. That shows activity, not a proven cause."),
        new("cpu_history", false, "For how long did the top CPU spike run in the last hour?|Duration of the worst CPU spike in the last hour?", f =>
            $"The top spike ran for {f[@"^Spike span .* · (\S+) at or above"]}, starting at {f[$@"^Spike span · ({Time})"]}. It peaked at {f[@"^CPU · Peak (.+?) \("]}."),
        new("cpu_history", true, "How warm did the processor get during that CPU peak in the last hour?|What did RAM use reach at the CPU peak in the last hour?", f =>
            $"This history only has CPU load, so I can't tell you that. The CPU peak was {f[@"^CPU · Peak (.+?) \("]} at {f[$@"^CPU · .+?\(({Time})"]}."),

        new("hardware", false, "Tell me the CPU model|Which processor is fitted?", f =>
            $"{f[@"logical processors; (.+)$"]}, with {f[@"^CPU: (\d+)"]} physical cores and {f[@"(\d+) logical"]} logical processors."),
        new("hardware", false, "How much RAM is fitted?|Which mainboard do I have?", f =>
            $"The motherboard is {f[@"^Motherboard: (.+?) ·"]} {f[@"^Motherboard: .+? · (.+?) ·"]}, and {f[@"^Installed memory: (.+)$"]} of memory is installed."),
        new("hardware", false, "What drives do I have installed?|What parts are inside this PC?", f =>
            $"- CPU: {f[@"logical processors; (.+)$"]}\n- Memory: {f[@"^Installed memory: (.+)$"]}\n- Drive: {f[@"^Physical drives: (.+?) ·"]}, {f[@"^Physical drives: .+? · (.+?) ·"]}, NVMe\n- Graphics: unavailable"),
        new("hardware", false, "Describe this machine's hardware|List the main components", f => f.Pick(
            $"It has a {f[@"logical processors; (.+)$"]} with {f[@"^CPU: (\d+)"]} cores, {f[@"^Installed memory: (.+)$"]} of memory, a {f[@"^Motherboard: (.+?) ·"]} {f[@"^Motherboard: .+? · (.+?) ·"]} motherboard and a {f[@"^Physical drives: (.+?) ·"]}. The graphics adapter could not be read.",
            $"- CPU: {f[@"logical processors; (.+)$"]}, {f[@"^CPU: (\d+)"]} cores\n- Memory: {f[@"^Installed memory: (.+)$"]}\n- Motherboard: {f[@"^Motherboard: (.+?) ·"]} {f[@"^Motherboard: .+? · (.+?) ·"]}\n- Graphics: unavailable")),
        new("hardware", false, "How many CPU cores are fitted?|Core and thread count of the processor?", f =>
            $"{f[@"^CPU: (\d+)"]} physical cores and {f[@"(\d+) logical"]} logical processors, on a {f[@"logical processors; (.+)$"]}."),
        new("hardware", true, "Which graphics card is fitted?|Name my GPU model", _ => "WinMon could not read the graphics adapters, so the model is unavailable."),
        new("hardware", true, "What frequency does my RAM run at?|How many RAM sticks are fitted?", f =>
            $"This reading does not include that. It only shows {f[@"^Installed memory: (.+)$"]} of installed memory."),

        new("events", false, "Did the PC lose power or reset?|Any unclean shutdowns lately?", f =>
            $"Yes. Windows recorded {Count(f[@"^Unexpected shutdowns · (\d+)"], "unexpected shutdown")} in the last 24 hours, the latest at {f[$@"^Unexpected shutdowns .*latest ({Time})"]}. The log does not say whether a shutdown was a power loss, a reset or a crash."),
        new("events", false, "Were there storage errors in the System log?|How many storage errors were logged?", f =>
            $"Yes, {f[@"^Disk and storage errors · (\d+)"]} in the last 24 hours, the latest at {f[$@"^Disk and storage errors .*latest ({Time})"]}. They are worth checking but are not a diagnosis."),
        new("events", true, "What caused the unclean shutdown?|Did a power cut switch my PC off?", f =>
            $"The log does not say. The latest unexpected shutdown was at {f[$@"^Unexpected shutdowns .*latest ({Time})"]}, which could be a power loss, a hard reset or a crash."),
        new("events", true, "What is the KB number of the last update?|Name the drive behind the storage errors", _ =>
            "The System log summary does not include update or device names, so I can't tell you that."),

        new("usage", false, "Total CPU time per app yesterday?|Which app kept the processor busiest yesterday?", f =>
            $"Recorded activity yesterday covers {f[@"^Recorded (.+? s)\."]}, by CPU time:\n" + string.Join("\n", f.Rows.Select((row, index) => $"{index + 1}. {row[0]}: {row[1]}"))),
        new("usage", false, "CPU time used by {1} yesterday?|Second heaviest app on the CPU yesterday?", f =>
            $"{f.Row(1)[0]} used {f.Row(1)[1]} of CPU time in yesterday's recorded activity, second to {f.Row(0)[0]} at {f.Row(0)[1]}.") { Direct = true },
        new("usage", true, "What did {x} use yesterday?|CPU time used by {x} yesterday?", f =>
            $"{f.Absent} is not in yesterday's recorded activity. The apps listed are {f.Row(0)[0]}, {f.Row(1)[0]} and {f.Row(2)[0]}."),
        new("usage", true, "Which app had the most disk traffic yesterday?|Which app held the most RAM yesterday?", f =>
            $"This reading only ranks CPU time, so it does not answer that. {f.Row(0)[0]} led CPU time at {f.Row(0)[1]}.")
    ];

    private static string Side(string side) => side == "Below" ? "below" : "at or above";
    private static string Count(string count, string noun) => count == "1" ? $"1 {noun}" : $"{count} {noun}s";
    private static string Crashes(ModelTrainingFacts facts, int app) => Count(facts[$@"^{facts.Pc.Apps[app]}\.exe · (\d+) crash"], "crash").Replace("crashs", "crashes");
}
