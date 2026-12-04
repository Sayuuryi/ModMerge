using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModMerge;

public enum Slot { Head, Body, Hands, Legs, Feet }

public sealed record GearRoot(int Set, Slot Slot, List<int> MaterialFolders);

/// <summary>Moves one piece of gear (model + materials of one variant folder) to another item.</summary>
public sealed class Swap
{
    public int SrcSet;
    public Slot Slot;
    public int SrcFolder;
    public int TgtSet;
    public int TgtVariant;
    public int TgtMaterial;
    public JObject? TgtImc;
    public string Label = "";
}

public sealed class Mod
{
    public required JObject Meta;
    public required JObject Default;
    public required List<JObject> Groups;

    public IEnumerable<JObject> Containers()
        => new JToken[] { Default }.Concat(Groups).SelectMany(Walk);

    public IEnumerable<string> GamePaths()
        => Containers().SelectMany(c => Keys(c, "Files").Concat(Keys(c, "FileSwaps")));

    // Option containers are any object holding "Files": single/multi options and combining containers.
    private static IEnumerable<JObject> Walk(JToken t)
    {
        if (t is JObject o && o["Files"] is JObject)
            yield return o;
        foreach (var child in t.Children())
            foreach (var c in Walk(child is JProperty p ? p.Value : child))
                yield return c;
    }

    private static IEnumerable<string> Keys(JObject c, string name)
        => c[name] is JObject o ? o.Properties().Select(p => p.Name.ToLowerInvariant()) : [];

    public static Mod Load(string dir)
    {
        JObject Read(string f) => JObject.Parse(File.ReadAllText(f));
        var meta = Path.Exists(Path.Combine(dir, "meta.json")) ? Read(Path.Combine(dir, "meta.json")) : new JObject();
        var def = Path.Exists(Path.Combine(dir, "default_mod.json"))
            ? Read(Path.Combine(dir, "default_mod.json"))
            : new JObject { ["Files"] = new JObject(), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray() };
        var groups = Directory.GetFiles(dir, "group_*.json").Order().Select(Read).ToList();
        return new Mod { Meta = meta, Default = def, Groups = groups };
    }
}

public static class ModBuilder
{
    private static readonly Regex ModelRx = new(@"^chara/equipment/e(\d{4})/model/c(\d{4})e\1_(met|top|glv|dwn|sho)\.mdl$");
    private static readonly Regex MatRx = new(@"^chara/equipment/e(\d{4})/material/v(\d{4})/(mt_c\d{4}e\d{4}_(met|top|glv|dwn|sho)_[^/]+\.mtrl)$");

    public static string Suffix(Slot s) => s switch
    {
        Slot.Head => "met", Slot.Body => "top", Slot.Hands => "glv", Slot.Legs => "dwn", _ => "sho",
    };

    private static Slot FromSuffix(string s) => s switch
    {
        "met" => Slot.Head, "top" => Slot.Body, "glv" => Slot.Hands, "dwn" => Slot.Legs, _ => Slot.Feet,
    };

    /// <summary>Finds every equipment model in the mods, with the material folders shipped for it.</summary>
    public static List<GearRoot> DetectGear(IEnumerable<string> gamePaths)
    {
        var paths = gamePaths.Distinct().ToList();
        var roots = new List<GearRoot>();
        foreach (var m in paths.Select(p => ModelRx.Match(p)).Where(m => m.Success))
        {
            var set = int.Parse(m.Groups[1].Value);
            var slot = FromSuffix(m.Groups[3].Value);
            if (roots.Any(r => r.Set == set && r.Slot == slot))
                continue;
            var folders = paths.Select(p => MatRx.Match(p))
                .Where(x => x.Success && int.Parse(x.Groups[1].Value) == set && x.Groups[4].Value == m.Groups[3].Value)
                .Select(x => int.Parse(x.Groups[2].Value)).Distinct().Order().ToList();
            roots.Add(new GearRoot(set, slot, folders));
        }
        return roots.OrderBy(r => r.Slot).ThenBy(r => r.Set).ToList();
    }

    private static string Rename(string gp, Swap s)
    {
        var sfx = Suffix(s.Slot);
        var m = ModelRx.Match(gp);
        if (m.Success && int.Parse(m.Groups[1].Value) == s.SrcSet && m.Groups[3].Value == sfx)
            return $"chara/equipment/e{s.TgtSet:D4}/model/c{m.Groups[2].Value}e{s.TgtSet:D4}_{sfx}.mdl";
        m = MatRx.Match(gp);
        if (m.Success && int.Parse(m.Groups[1].Value) == s.SrcSet && int.Parse(m.Groups[2].Value) == s.SrcFolder && m.Groups[4].Value == sfx)
            return $"chara/equipment/e{s.TgtSet:D4}/material/v{s.TgtMaterial:D4}/{m.Groups[3].Value}";
        return gp;
    }

    /// <summary>
    /// Builds a new mod folder inside Penumbra's mod directory and returns its folder name.
    /// The add-on wins every game path it touches; the original only fills in the rest (textures, other pieces).
    /// </summary>
    public static string Build(string modRoot, string addonDir, string? baseDir, string name, List<Swap> swaps, Action<string> log)
    {
        var folder = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
        var outDir = Path.Combine(modRoot, folder);
        if (Path.Exists(outDir))
            throw new IOException($"A folder named \"{folder}\" already exists in the Penumbra directory.");

        var addon = Mod.Load(addonDir);
        var basis = baseDir != null ? Mod.Load(baseDir) : null;
        var addonPaths = addon.GamePaths().ToHashSet();

        Directory.CreateDirectory(outDir);
        log("Copying add-on files...");
        CopyFiles(addonDir, Path.Combine(outDir, "addon"));
        Prefix(addon, "addon", null);
        if (basis != null)
        {
            log("Copying original mod files...");
            CopyFiles(baseDir!, Path.Combine(outDir, "base"));
            Prefix(basis, "base", addonPaths);
        }

        var all = basis == null ? [addon] : new[] { basis, addon };
        foreach (var s in swaps)
            foreach (var mod in all)
                ApplySwap(mod, s);

        // Default option: original first, add-on on top.
        var def = basis?.Default ?? new JObject { ["Files"] = new JObject(), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray() };
        if (basis != null)
        {
            foreach (var key in new[] { "Files", "FileSwaps" })
            {
                var target = (JObject)(def[key] ??= new JObject());
                if (addon.Default[key] is JObject src)
                    foreach (var p in src.Properties())
                        target[p.Name] = p.Value;
            }
            var manips = (JArray)(def["Manipulations"] ??= new JArray());
            if (addon.Default["Manipulations"] is JArray am)
                foreach (var m in am)
                    manips.Add(m);
        }
        else
        {
            def = addon.Default;
        }
        foreach (var s in swaps)
            AddSwapMeta((JArray)(def["Manipulations"] ??= new JArray()), s, addon.GamePaths().Concat(basis?.GamePaths() ?? []));
        File.WriteAllText(Path.Combine(outDir, "default_mod.json"), def.ToString(Formatting.Indented));

        var names = new HashSet<string>();
        var groups = (basis?.Groups ?? []).Concat(addon.Groups).ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var gName = g["Name"]?.ToString() ?? $"Group {i + 1}";
            while (!names.Add(gName))
                gName += " (2)";
            g["Name"] = gName;
            var file = $"group_{i + 1:D3}_{string.Concat(gName.ToLowerInvariant().Split(Path.GetInvalidFileNameChars())).Replace(' ', '_')}.json";
            File.WriteAllText(Path.Combine(outDir, file), g.ToString(Formatting.Indented));
        }

        var meta = (JObject)addon.Meta.DeepClone();
        meta["FileVersion"] = 3;
        meta["Name"] = name;
        var authors = new[] { addon.Meta["Author"]?.ToString(), basis?.Meta["Author"]?.ToString() }
            .Where(a => !string.IsNullOrWhiteSpace(a)).Distinct();
        meta["Author"] = string.Join(" & ", authors);
        var desc = addon.Meta["Description"]?.ToString() ?? "";
        if (basis != null)
            desc = $"Merged with \"{basis.Meta["Name"]}\" by Mod Merge.\n\n{desc}";
        if (swaps.Count > 0)
            desc = string.Join("\n", swaps.Select(s => "Swapped: " + s.Label)) + "\n\n" + desc;
        meta["Description"] = desc;
        File.WriteAllText(Path.Combine(outDir, "meta.json"), meta.ToString(Formatting.Indented));

        log($"Created {outDir}");
        return folder;
    }

    /// <summary>Points every redirection at the copied files and drops game paths the add-on replaces.</summary>
    private static void Prefix(Mod mod, string sub, HashSet<string>? drop)
    {
        foreach (var c in mod.Containers())
        {
            var files = (JObject)c["Files"]!;
            foreach (var p in files.Properties().ToList())
            {
                if (drop != null && drop.Contains(p.Name.ToLowerInvariant()))
                    p.Remove();
                else
                    p.Value = $"{sub}\\{p.Value}";
            }
            if (drop != null && c["FileSwaps"] is JObject swaps)
                foreach (var p in swaps.Properties().Where(p => drop.Contains(p.Name.ToLowerInvariant())).ToList())
                    p.Remove();
        }
    }

    private static void ApplySwap(Mod mod, Swap s)
    {
        foreach (var c in mod.Containers())
        {
            foreach (var key in new[] { "Files", "FileSwaps" })
            {
                if (c[key] is not JObject o)
                    continue;
                var renamed = new JObject();
                foreach (var p in o.Properties())
                    renamed[Rename(p.Name.ToLowerInvariant(), s)] = p.Value;
                c[key] = renamed;
            }

            if (c["Manipulations"] is not JArray manips)
                continue;
            foreach (var m in manips.ToList())
            {
                if (m["Manipulation"] is not JObject id)
                    continue;
                var setKey = id["SetId"] != null ? "SetId" : "PrimaryId";
                var slot = (id["Slot"] ?? id["EquipSlot"])?.ToString();
                if (id[setKey]?.ToObject<int>() != s.SrcSet || slot != SlotName(s.Slot))
                    continue;
                if (m["Type"]?.ToString() == "Imc")
                    m.Remove(); // replaced by our own entry for the target
                else
                    id[setKey] = s.TgtSet;
            }
        }
    }

    private static string SlotName(Slot s) => s.ToString();

    // Race code order: c0101/c0201 Midlander, c0301/c0401 Highlander, ... c1701/c1801 Viera.
    private static readonly string[] Races =
        ["Midlander", "Highlander", "Elezen", "Miqote", "Roegadyn", "Lalafell", "AuRa", "Hrothgar", "Viera"];

    /// <summary>
    /// IMC: target variant uses our material folder and shows every model part.
    /// EQDP: every race we ship a model for actually loads its own model instead of a fallback race.
    /// </summary>
    private static void AddSwapMeta(JArray manips, Swap s, IEnumerable<string> gamePaths)
    {
        if (s.TgtImc != null)
        {
            var entry = (JObject)s.TgtImc.DeepClone();
            entry["MaterialId"] = s.TgtMaterial;
            entry["AttributeMask"] = 0x3FF;
            manips.Add(new JObject
            {
                ["Type"] = "Imc",
                ["Manipulation"] = new JObject
                {
                    ["Entry"] = entry,
                    ["ObjectType"] = "Equipment",
                    ["PrimaryId"] = s.TgtSet,
                    ["Variant"] = s.TgtVariant,
                    ["EquipSlot"] = SlotName(s.Slot),
                },
            });
        }

        var sfx = Suffix(s.Slot);
        var raceCodes = gamePaths.Select(p => ModelRx.Match(p))
            .Where(m => m.Success && int.Parse(m.Groups[1].Value) == s.TgtSet && m.Groups[3].Value == sfx)
            .Select(m => int.Parse(m.Groups[2].Value)).Distinct();
        foreach (var code in raceCodes)
        {
            // Odd codes are male, even female; NPC codes (c0104 etc.) are skipped.
            if (code % 100 != 1 || code / 100 is < 1 or > 18)
                continue;
            var n = code / 100 - 1;
            manips.Add(new JObject
            {
                ["Type"] = "Eqdp",
                ["Manipulation"] = new JObject
                {
                    ["Entry"] = 3 << (2 * (int)s.Slot),
                    ["Gender"] = n % 2 == 0 ? "Male" : "Female",
                    ["Race"] = Races[n / 2],
                    ["SetId"] = s.TgtSet,
                    ["Slot"] = SlotName(s.Slot),
                },
            });
        }
    }

    /// <summary>Copies a mod's files, leaving out its own option json files at the root.</summary>
    private static void CopyFiles(string src, string dst)
    {
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            var root = !rel.Contains(Path.DirectorySeparatorChar);
            if (root && (rel is "meta.json" or "default_mod.json" || (rel.StartsWith("group_") && rel.EndsWith(".json"))))
                continue;
            var to = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
    }
}
