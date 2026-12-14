using System;
using System.Collections.Generic;
using System.Linq;

namespace SrankFlag;

// Keep the existing prefs.json keys. An explicitly empty world selection is valid.
internal sealed class DcFilter
{
    public List<string> worlds { get; set; } = [];
    public bool worldsSet { get; set; }
    public List<string> patches { get; set; } = [];
    public bool onlyOpen { get; set; } = true;
    public string search { get; set; } = "";
}

internal sealed class MainFilters
{
    private readonly HashSet<string> worlds = new(StringComparer.Ordinal);
    private readonly HashSet<string> patches = new(StringComparer.Ordinal);
    internal string Search { get; private set; } = "";
    internal bool OnlyOpen { get; private set; } = true;
    internal int WorldCount => worlds.Count;
    internal bool IncludesWorld(string world) => worlds.Contains(world);
    internal bool PatchChecked(string patch) => patch == "ALL" ? patches.Count == 0 : patches.Contains(patch);
    internal bool Matches(string patch, string cn, string en, string map) =>
        (patches.Count == 0 || patches.Contains(patch)) &&
        (Search.Length == 0 || (cn + " " + en + " " + map).Contains(Search, StringComparison.OrdinalIgnoreCase));

    internal void Load(DcFilter? saved, string[] available)
    {
        if (saved?.worldsSet != true) saved = null;
        worlds.Clear();
        foreach (string world in available)
            if (saved == null || saved.worlds?.Contains(world, StringComparer.OrdinalIgnoreCase) == true)
                worlds.Add(world);
        patches.Clear();
        if (saved?.patches != null) patches.UnionWith(saved.patches);
        OnlyOpen = saved?.onlyOpen ?? true;
        Search = saved?.search ?? "";
    }

    internal DcFilter Capture() => new()
    {
        worldsSet = true, worlds = [.. worlds], patches = [.. patches], onlyOpen = OnlyOpen, search = Search
    };

    internal void SetSearch(string text) => Search = text;
    internal void ToggleOpen() => OnlyOpen = !OnlyOpen;

    internal void SetWorlds(IEnumerable<string> selection)
    {
        worlds.Clear();
        worlds.UnionWith(selection);
    }

    internal void ToggleWorld(string world)
    {
        if (!worlds.Remove(world)) worlds.Add(world);
    }

    internal void SelectPatch(string patch, bool exclusive)
    {
        if (exclusive || patch == "ALL") patches.Clear();
        if (patch != "ALL" && !patches.Remove(patch)) patches.Add(patch);
    }
}

// Keep the same order as the hunt catalogue so A+B and B+A share one filter.
internal static class BoardDcs
{
    internal static string[] Restore(string[] available, string[]? saved, string fallback)
    {
        var valid = available.Where(dc => saved?.Contains(dc) == true).ToArray();
        if (valid.Length != 0) return valid;
        return available.Contains(fallback) ? [fallback] : available.Take(1).ToArray();
    }

    internal static string[] Toggle(string[] available, string[] selected, string choice)
    {
        if (!available.Contains(choice) || selected.Length == 1 && selected[0] == choice) return selected;
        return available.Where(dc => selected.Contains(dc) != (dc == choice)).ToArray();
    }

    internal static string[] Parse(string[] available, string[] args, string? local)
    {
        if (args.Length == 1)
        {
            if (args[0] is "全部" or "全选" or "全区" || args[0].Equals("all", StringComparison.OrdinalIgnoreCase)) return available;
            if (args[0] is "CURRENT" or "本区" or "仅本区") return local != null && available.Contains(local) ? [local] : [];
        }
        var names = string.Join(' ', args).Split([' ', ',', '，', '、', '+'], StringSplitOptions.RemoveEmptyEntries);
        return names.Any(name => !available.Contains(name)) ? [] : available.Where(names.Contains).ToArray();
    }
}
