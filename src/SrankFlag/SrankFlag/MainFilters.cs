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
