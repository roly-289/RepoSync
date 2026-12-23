using System.Windows.Media;
using BranchKit;

namespace RepoSync;

/// <summary>Builds the BranchKit commit tree shown beside the repo list.</summary>
public static class CommitGraph
{
    // Branch and tag names are badges before the message: green = checked out, blue = local branch, hollow = remote branch, amber = tag.
    // Each badge's Tag says what it is, "local:master", "remote:master" or "tag:v1.2.0", for clicks.
    public static List<BranchBadge> Badges(string refs) =>
        refs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x != "HEAD" && x != "origin/HEAD" && !x.EndsWith("/HEAD"))
            .Select(x => x.StartsWith("HEAD -> ") ? new BranchBadge(x["HEAD -> ".Length..], Color.FromRgb(0x3F, 0xB9, 0x50), Tag: "local:" + x["HEAD -> ".Length..])
                : x.StartsWith("tag: ") ? new BranchBadge("⚑ " + x["tag: ".Length..], Color.FromRgb(0xD2, 0x99, 0x22), Tag: "tag:" + x["tag: ".Length..])
                : x.StartsWith("origin/") ? new BranchBadge(x, Color.FromRgb(0x8B, 0x94, 0x9E), Outline: true, Tag: "remote:" + x["origin/".Length..])
                : new BranchBadge(x, Color.FromRgb(0x58, 0xA6, 0xFF), Tag: "local:" + x)).ToList();

    // Commit graph (first-parent tree, latest 300 commits across all refs). Current = HEAD.
    public static (BranchTree? tree, string info) Build(string dir, IReadOnlyList<(string Commit, string Text)>? markers = null, int max = 300)
    {
        var Max = max;
        var (code, log) = GitService.Run(dir, $"log --all --topo-order --reverse -n {Max} --format=%H%x1f%P%x1f%ct%x1f%D%x1f%s");
        if (code != 0 || log == "") return (null, "no commits");

        var map = new Dictionary<string, BranchNode>();
        BranchTree? tree = null;
        BranchNode? root = null;
        var merges = 0;
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split('\x1f');
            if (f.Length < 5) continue;
            var label = f[4];
            if (markers != null && markers.Where(m => m.Commit != "" && f[0].StartsWith(m.Commit, StringComparison.OrdinalIgnoreCase)).Select(m => m.Text).Distinct().ToList() is { Count: > 0 } here)
                label += "  ⇪ " + string.Join(", ", here);
            var time = DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[2])).LocalDateTime;
            var node = new BranchNode<string>(f[0], label, time) { Badges = Badges(f[3]) };
            var parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tree == null) { tree = new BranchTree(node); root = node; }
            else
            {
                // First parent = the line it continues; further parents = branches merged in (needs BranchKit with merge support).
                var first = parents.Length > 0 && map.TryGetValue(parents[0], out var p) ? p : root;
                var merged = parents.Skip(1).Select(h => map.GetValueOrDefault(h))
                    .Where(m => m != null && m != first).Distinct().Select(m => m!).ToList();
                if (merged.Count > 0) merges++;
                tree.Add(node, first, merged.Count > 0 ? merged : null);
            }
            map[f[0]] = node;
        }
        if (tree == null) return (null, "no commits");

        var head = GitService.Run(dir, "rev-parse HEAD").output;
        if (map.TryGetValue(head, out var h)) tree.Select(h);
        return (tree, $"{map.Count} commits, {merges} merges" + (map.Count == Max ? " (latest shown)" : ""));
    }
}
