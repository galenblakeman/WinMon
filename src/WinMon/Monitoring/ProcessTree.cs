using MonCore.Monitoring;

namespace WinMon.Monitoring;

/// <summary>One process in tree order.</summary>
/// <param name="Usage">The process as ranked.</param>
/// <param name="Depth">Zero for a process whose parent is not running or cannot be identified.</param>
/// <param name="HasChildren">Whether it has children in the tree, shown or collapsed.</param>
/// <param name="Parent">The running parent, or null at the top level.</param>
internal readonly record struct ProcessTreeRow(ProcessUsage Usage, int Depth, bool HasChildren, ProcessUsage? Parent);

/// <summary>Arranges processes under the parents that started them, using the parent rule of <see cref="ProcessParent" />.</summary>
internal static class ProcessTree
{
    /// <summary>
    ///     Orders <paramref name="ranked" /> as a tree. Siblings follow the best-ranked process in their subtree, so busy
    ///     branches come first.
    /// </summary>
    /// <param name="ranked">Every process, in ranked order.</param>
    /// <param name="matches">Which processes to show, or null for all. The parents of a match are shown with it.</param>
    /// <param name="collapsed">Processes whose children are hidden.</param>
    internal static ProcessTreeRow[] Build(IReadOnlyList<ProcessUsage> ranked, Func<ProcessUsage, bool>? matches = null,
        IReadOnlySet<(int ProcessId, long CreationTicks)>? collapsed = null)
    {
        var parents = FindParents(ranked);
        var shown = new bool[ranked.Count];
        var children = new List<int>?[ranked.Count];
        var roots = new List<int>();
        // Walking the ranking and adding each unseen ancestor chain puts every branch at its best-ranked member.
        for (var i = 0; i < ranked.Count; i++)
        {
            if (matches?.Invoke(ranked[i]) == false) continue;
            for (var node = i; !shown[node]; node = parents[node])
            {
                shown[node] = true;
                if (parents[node] < 0)
                {
                    roots.Add(node);
                    break;
                }

                (children[parents[node]] ??= []).Add(node);
            }
        }

        var rows = new List<ProcessTreeRow>(ranked.Count);
        var pending = new Stack<(int Node, int Depth)>();
        Push(roots, 0);
        while (pending.TryPop(out var next))
        {
            var usage = ranked[next.Node];
            var parent = parents[next.Node] < 0 ? null : ranked[parents[next.Node]];
            var below = children[next.Node];
            rows.Add(new ProcessTreeRow(usage, next.Depth, below is not null, parent));
            if (below is not null && collapsed?.Contains((usage.ProcessId, usage.CreationTicks)) != true)
                Push(below, next.Depth + 1);
        }

        return rows.ToArray();

        void Push(List<int> nodes, int depth)
        {
            for (var i = nodes.Count - 1; i >= 0; i--) pending.Push((nodes[i], depth));
        }
    }

    /// <summary>The process and everything it started that is still running, parents before children.</summary>
    internal static ProcessTreeRow[] Subtree(ProcessUsage root, IReadOnlyList<ProcessUsage> current)
    {
        var rows = Build(current);
        var start = Array.FindIndex(rows, row => row.Usage.ProcessId == root.ProcessId &&
                                                 row.Usage.CreationTicks == root.CreationTicks);
        if (start < 0) return [];
        var end = start + 1;
        while (end < rows.Length && rows[end].Depth > rows[start].Depth) end++;
        return rows[start..end].Select(row => row with { Depth = row.Depth - rows[start].Depth }).ToArray();
    }

    // Parents are always older than their children, so the links cannot form a cycle.
    private static int[] FindParents(IReadOnlyList<ProcessUsage> processes)
    {
        var byId = new Dictionary<int, int>(processes.Count);
        for (var i = 0; i < processes.Count; i++) byId[processes[i].ProcessId] = i;
        var parents = new int[processes.Count];
        for (var i = 0; i < parents.Length; i++)
            parents[i] = processes[i].ParentProcessId > 0 &&
                         byId.TryGetValue(processes[i].ParentProcessId, out var candidate) &&
                         ProcessParent.Started(processes[candidate], processes[i])
                ? candidate
                : -1;
        return parents;
    }
}
