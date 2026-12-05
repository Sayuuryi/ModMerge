using System.Text.Json.Nodes;

namespace ModMerge.Core;

/// <summary>One mod in a bundle, shown as one option.</summary>
/// <param name="Directory">The mod's folder.</param>
/// <param name="OptionName">The option's name in the bundle.</param>
/// <param name="Settings">The options switched on in the mod, per group name; null for the mod's own defaults.</param>
/// <param name="Description">The option's description; empty for the mod's name and author.</param>
/// <param name="DefaultOn">Whether the option is on when the bundle is first enabled.</param>
public sealed record BundleItem(string Directory, string OptionName, IReadOnlyDictionary<string, IReadOnlyList<string>>? Settings,
    string Description = "", bool DefaultOn = false);

/// <summary>A group of the bundle: either any of its mods can be on, or exactly one (or none).</summary>
public sealed record BundleCategory(string Name, bool PickOne, IReadOnlyList<BundleItem> Items, string Description = "");

public sealed class ModBundlePlan
{
    public required PenumbraMod Result { get; init; }
    public required IReadOnlyList<MergeCopy> Copies { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Where each bundled mod ended up: its folder → (group name, option name).</summary>
    public required IReadOnlyDictionary<string, (string Group, string Option)> Placement { get; init; }
}

/// <summary>
/// Packs many mods into one, each as an option of a group, like the big community collections.
/// A mod's own option groups cannot live on inside one option, so each mod is taken as it is set
/// up: its default files plus the options switched on, applied in Penumbra's order (default
/// first, then groups by priority, multi options by priority), later ones winning.
/// </summary>
public static class ModBundler
{
    /// <summary>Tag that marks a mod as a bundle made here, so it may be rebuilt in place.</summary>
    public const string Tag = "ModMerge Bundle";

    public const string NothingOption = "Nothing";

    /// <summary>Penumbra's limit for a multi-selection group.</summary>
    private const int MaxMultiOptions = 32;

    public static ModBundlePlan Plan(string name, string author, IReadOnlyList<BundleCategory> categories)
    {
        if (categories.Sum(c => c.Items.Count) == 0)
            throw new InvalidOperationException("Add at least one mod to the bundle.");

        var copies = new List<MergeCopy>();
        var notes = new List<string>();
        var placement = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var groups = new JsonArray();
        var usedGroupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var number = 0;

        foreach (var category in categories.Where(c => c.Items.Count > 0))
        {
            var chunks = category.PickOne
                ? [category.Items.ToList()]
                : category.Items.Chunk(MaxMultiOptions).Select(c => c.ToList()).ToList();
            for (var chunk = 0; chunk < chunks.Count; chunk++)
            {
                var groupName = Unique(usedGroupNames, chunk == 0 ? category.Name : $"{category.Name} ({chunk + 1})");
                if (chunk == 1)
                    notes.Add($"'{category.Name}' has more than {MaxMultiOptions} mods, Penumbra's limit for one group, so it was split.");

                var options = new JsonArray();
                if (category.PickOne)
                    options.Add(ModGroupBuilder.Option(NothingOption, "None of these.", new JsonObject()));

                var usedOptionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { NothingOption };
                var defaults = 0;
                foreach (var item in chunks[chunk])
                {
                    if (item.DefaultOn)
                        defaults = category.PickOne
                            ? (defaults == 0 ? options.Count : defaults) // the first one marked, after Nothing
                            : defaults | (1 << options.Count);
                    number++;
                    var option = BakeOption(item, $"mods\\{number:D3}", copies, notes);
                    var optionName = Unique(usedOptionNames, item.OptionName);
                    option["Name"] = optionName;
                    if (!category.PickOne) option["Priority"] = options.Count; // a later mod wins an overlap
                    options.Add(option);
                    placement[item.Directory] = (groupName, optionName);
                }

                groups.Add(new JsonObject
                {
                    ["Id"] = Guid.NewGuid().ToString(),
                    ["Name"] = groupName,
                    ["Description"] = category.Description,
                    ["Priority"] = groups.Count, // a later group wins an overlap
                    ["Type"] = category.PickOne ? "Single" : "Multi",
                    ["DefaultSettings"] = defaults,
                    ["Options"] = options,
                });
            }
        }

        var meta = new JsonObject
        {
            ["FileVersion"] = PenumbraMod.UnifiedFileVersion,
            ["Identifier"] = Guid.NewGuid().ToString(),
            ["Name"] = name,
            ["Author"] = author,
            ["Description"] = $"{number} mod(s) bundled with Mod Merge.",
            ["Version"] = string.Empty,
            ["Website"] = string.Empty,
            ["ModTags"] = new JsonArray(Tag),
            ["Groups"] = groups,
        };

        return new ModBundlePlan
        {
            Result = PenumbraMod.FromJson(meta),
            Copies = copies,
            Notes = notes,
            Placement = placement,
        };
    }

    /// <summary>Writes the bundle into <paramref name="outputDirectory"/>, which must be empty or absent.</summary>
    public static void Write(ModBundlePlan plan, string outputDirectory, Action<string>? log = null)
    {
        Directory.CreateDirectory(outputDirectory);
        if (Directory.EnumerateFileSystemEntries(outputDirectory).Any())
            throw new IOException($"The output directory is not empty: {outputDirectory}");

        foreach (var copy in plan.Copies)
        {
            var destination = PathSafety.ResolveRelative(outputDirectory, copy.Destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(PathSafety.ResolveRelative(copy.SourceDirectory, copy.SourceLocal), destination, overwrite: false);
        }
        plan.Result.Save(outputDirectory);
        log?.Invoke($"Copied {plan.Copies.Count} file(s) and wrote the bundle definition.");
    }

    /// <summary>One mod, as set up, flattened into a single option whose files live under <paramref name="folder"/>.</summary>
    private static JsonObject BakeOption(BundleItem item, string folder, List<MergeCopy> copies, List<string> notes)
    {
        var mod = PenumbraMod.Load(item.Directory);
        var modName = mod.Name.Length > 0 ? mod.Name : Path.GetFileName(item.Directory.TrimEnd('\\', '/'));
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var swaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manips = new Dictionary<string, JsonNode>(StringComparer.Ordinal);

        void Apply(ModContainer container)
        {
            foreach (var (key, local) in container.FileEntries()) files[key] = local;
            foreach (var (key, target) in container.SwapEntries()) swaps[key] = target;
            if (container.Manipulations is { } list)
                foreach (var manip in list.OfType<JsonObject>())
                    manips[ManipulationKey(manip)] = manip.DeepClone();
        }

        Apply(mod.Default);
        foreach (var group in mod.Groups.OrderBy(g => Json.GetInt(g.Node["Priority"], 0)).ThenBy(g => g.Index))
        {
            if (group.IsImc)
            {
                notes.Add($"'{modName}': the IMC group '{group.Name}' cannot be bundled and was left out.");
                continue;
            }

            var names = group.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToList();
            var selected = Selected(group, names, item.Settings);
            if (group.IsCombining)
            {
                var mask = selected.Aggregate(0, (m, i) => m | (1 << i));
                if (mask < group.Containers.Count) Apply(group.Containers[mask]);
            }
            else if (group.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var i in selected.Where(i => i < group.Containers.Count)
                             .OrderBy(i => Json.GetInt(group.Containers[i].Node["Priority"], 0)).ThenBy(i => i))
                    Apply(group.Containers[i]);
            }
            else if (selected.FirstOrDefault() is var index && index < group.Containers.Count)
            {
                Apply(group.Containers[index]);
            }
        }

        var outFiles = new JsonObject();
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, local) in files)
        {
            if (!copied.TryGetValue(local, out var destination))
            {
                if (!File.Exists(PathSafety.ResolveRelative(item.Directory, local)))
                {
                    notes.Add($"'{modName}': {local} is missing from the mod folder and was left out.");
                    continue;
                }
                destination = $"{folder}\\{local.Replace('/', '\\')}";
                copied[local] = destination;
                copies.Add(new MergeCopy(item.Directory, local, destination));
            }
            outFiles[key] = destination;
        }

        var outSwaps = new JsonObject();
        foreach (var (key, target) in swaps) outSwaps[key] = target;

        var author = Json.GetString(mod.Meta["Author"]);
        var description = item.Description.Trim().Length > 0 ? item.Description
            : string.IsNullOrWhiteSpace(author) ? modName : $"{modName} by {author}";
        var option = ModGroupBuilder.Option(item.OptionName, description, outFiles, outSwaps);
        option["Manipulations"] = new JsonArray([.. manips.Values]);
        return option;
    }

    /// <summary>Indices of the options switched on in a group: from the settings given, else the group's defaults.</summary>
    private static List<int> Selected(ModGroup group, List<string> names,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? settings)
    {
        if (settings != null && settings.TryGetValue(group.Name, out var on))
            return on.Select(n => names.FindIndex(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Where(i => i >= 0).ToList();

        var defaults = Json.GetInt(group.Node["DefaultSettings"], 0);
        if (group.IsCombining || group.Type.Equals("Multi", StringComparison.OrdinalIgnoreCase))
            return Enumerable.Range(0, Math.Min(names.Count, 32)).Where(i => (defaults & (1 << i)) != 0).ToList();
        return [defaults];
    }

    /// <summary>What a metadata entry changes, without the value it sets, so a later entry replaces it.</summary>
    private static string ManipulationKey(JsonObject manip)
    {
        var identity = manip["Manipulation"]?.DeepClone() as JsonObject ?? new JsonObject();
        identity.Remove("Entry");
        return $"{Json.GetString(manip["Type"])}|{identity.ToJsonString()}";
    }

    private static string Unique(HashSet<string> used, string name)
    {
        var result = name;
        for (var i = 2; !used.Add(result); i++) result = $"{name} ({i})";
        return result;
    }
}
