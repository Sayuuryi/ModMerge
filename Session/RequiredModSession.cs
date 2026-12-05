using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ModMerge.Core;
using ModMerge.Models;
using ModMerge.Services;

namespace ModMerge.Session;

/// <summary>
/// For a mod that only works together with another one, like an upscale or body conversion that
/// says "requires the original mod for textures": finds the likely original among the installed
/// mods and merges both into one mod, which then opens for converting.
/// </summary>
public sealed class RequiredModSession(Plugin plugin)
{
    private static readonly Regex SetRx = new(@"^chara/(?:equipment|accessory)/([ea]\d{4})/", RegexOptions.IgnoreCase);

    private static readonly string[] NeedsWords =
        ["require", "needs ", "need the", "original mod", "base mod", "for textures", "for the textures"];

    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "mod", "mods", "exqb", "upscale", "upscaled", "gen", "rd", "rt", "tl", "mega", "dayum",
        "ultra", "bibo", "gen2", "gen3", "tbse", "yab", "rue", "eve", "body", "female", "male", "conversion", "version",
    };

    private ConverterSession Main => plugin.Session;

    /// <summary>The mod the selected one needs, chosen by the user.</summary>
    public string? Required { get; private set; }

    /// <summary>After merging, enable the merged mod and disable the two old ones in Penumbra's current collection.</summary>
    public bool SwitchInCollection { get; set; } = true;

    /// <summary>Installed mods that change the same items as the selected one, best match first.</summary>
    public IReadOnlyList<ModEntry> Suggested { get; private set; } = [];

    /// <summary>Whether the selected mod's description says it needs another mod.</summary>
    public bool SaysItNeedsAnother { get; private set; }

    public bool IsSearching { get; private set; }

    private string _searchedFor = string.Empty;

    public string ModName(string directory)
        => Main.Mods.FirstOrDefault(m => ConverterSession.SamePath(m.Directory, directory))?.Name
           ?? Path.GetFileName(directory.TrimEnd('\\', '/'));

    public void SetRequired(string? directory) => Required = directory;

    /// <summary>Called every frame the workspace is drawn: looks for candidates once per selected mod.</summary>
    public void Tick()
    {
        var dir = Main.ModDirectory;
        if (IsSearching || ConverterSession.SamePath(dir, _searchedFor)) return;

        _searchedFor = dir;
        Required = null;
        Suggested = [];
        SaysItNeedsAnother = false;
        if (dir.Length == 0) return;

        IsSearching = true;
        var mods = Main.Mods;
        Task.Run(() => Search(dir, mods)).ContinueWith(t =>
        {
            IsSearching = false;
            if (!ConverterSession.SamePath(dir, Main.ModDirectory) || t.IsFaulted) return;
            (SaysItNeedsAnother, Suggested) = t.Result;
            if (Suggested.Count > 0 && SaysItNeedsAnother) Required ??= Suggested[0].Directory;
        });
    }

    private static (bool Says, IReadOnlyList<ModEntry> Suggested) Search(string dir, IReadOnlyList<ModEntry> mods)
    {
        var mod = PenumbraMod.Load(dir);
        var description = mod.Meta["Description"]?.ToString() ?? string.Empty;
        var says = NeedsWords.Any(w => description.Contains(w, StringComparison.OrdinalIgnoreCase));
        var sets = Sets(mod);
        var words = Words(mod.Name);
        if (sets.Count == 0) return (says, []);

        var scored = new List<(ModEntry Mod, int Score)>();
        foreach (var entry in mods)
        {
            if (ConverterSession.SamePath(entry.Directory, dir)) continue;
            try
            {
                var shared = Sets(PenumbraMod.Load(entry.Directory)).Intersect(sets).Count();
                if (shared > 0) scored.Add((entry, shared * 10 + Words(entry.Name).Intersect(words).Count() * 3));
            }
            catch
            {
                // A broken or outdated mod is simply not suggested.
            }
        }
        return (says, scored.OrderByDescending(s => s.Score).ThenBy(s => s.Mod.Name).Take(8).Select(s => s.Mod).ToList());
    }

    /// <summary>The equipment and accessory sets a mod changes, like e6038.</summary>
    private static HashSet<string> Sets(PenumbraMod mod)
        => mod.Containers
            .SelectMany(c => c.FileEntries().Select(e => e.Key).Concat(c.SwapEntries().Select(e => e.Key)))
            .Select(k => SetRx.Match(k))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .ToHashSet();

    private static HashSet<string> Words(string name)
        => Regex.Split(name.ToLowerInvariant(), "[^a-z0-9]+")
            .Where(w => w.Length >= 3 && !CommonWords.Contains(w))
            .ToHashSet();

    public string? MergeBlockReason
    {
        get
        {
            if (Main.IsBusy) return "Wait for the current operation to finish.";
            if (!Main.HasMod) return "Select a mod first.";
            if (Required == null) return "Choose the mod it needs first.";
            if (ConverterSession.SamePath(Required, Main.ModDirectory)) return "Choose a different mod.";
            return null;
        }
    }

    /// <summary>
    /// Merges the needed mod (below) and the selected one (on top, it wins every overlap) into a
    /// new mod beside them, adds it to Penumbra and opens it in the converter.
    /// </summary>
    public void Merge()
    {
        if (MergeBlockReason != null || Required is not { } required) return;

        var top = Main.ModDirectory;
        var topName = Main.ModName;
        var requiredName = ModName(required);
        var root = Main.PenumbraAvailable && !string.IsNullOrWhiteSpace(Main.PenumbraModDirectory)
            ? Main.PenumbraModDirectory!
            : Path.GetDirectoryName(top.TrimEnd('\\', '/'))!;

        var name = $"{topName} (merged)";
        var path = Path.Combine(root, ModConverterService.SanitizeFolderName(name));
        for (var i = 2; Main.PathExists(path); i++)
        {
            name = $"{topName} (merged {i})";
            path = Path.Combine(root, ModConverterService.SanitizeFolderName(name));
        }

        var description = $"Merged '{requiredName}' into '{topName}'";
        Main.Log.BeginOperation(isConversion: true);
        Main.Log.Add($"{description} as '{name}'");
        void Post(string message) => Main.Runner.Post(() => Main.Log.Add(message));

        Main.Runner.TryRun("Merging", () =>
        {
            var plan = ModMerger.Plan(required, top, name);
            plan.Result.Meta["Name"] = name;
            return (Output: plugin.Converter.PublishMerge(plan, path, Post), plan.BaseName);
        }, result =>
        {
            plugin.History.Record(new ConversionTask
            {
                ModDirectory  = required,
                OutputMode    = ConversionOutputMode.NewMod,
                PublishedPath = result.Output,
                IsApplied     = true,
            }, description, result.BaseName);

            if (!Main.PenumbraAvailable)
            {
                Main.Log.Add(LogLevel.Success, $"'{name}' was written. Use 'Rediscover Mods' in Penumbra to load it.");
                return;
            }

            var folder = Path.GetFileName(result.Output);
            var loaded = plugin.PenumbraIpc.AddMod(folder) && plugin.PenumbraIpc.ReloadMod(folder);
            if (loaded && SwitchInCollection && plugin.PenumbraIpc.GetCurrentCollection() is { } collection)
            {
                plugin.PenumbraIpc.TrySetMod(collection.Id, folder, true);
                plugin.PenumbraIpc.TrySetMod(collection.Id, Path.GetFileName(top.TrimEnd('\\', '/')), false);
                plugin.PenumbraIpc.TrySetMod(collection.Id, Path.GetFileName(required.TrimEnd('\\', '/')), false);
                Main.Log.Add($"In '{collection.Name}': enabled '{name}', disabled '{topName}' and '{requiredName}'.");
            }
            Main.RefreshMods();
            Main.Log.Add(loaded ? LogLevel.Success : LogLevel.Warning,
                loaded ? $"'{name}' is now one mod in Penumbra and is open here, ready to convert."
                       : $"'{name}' was created but Penumbra did not load it. Use 'Rediscover Mods' in Penumbra.");
            Main.SelectMod(result.Output);
        }, ex => Main.Log.Add(LogLevel.Error, $"Merging failed: {ex.Message}"));
    }
}
