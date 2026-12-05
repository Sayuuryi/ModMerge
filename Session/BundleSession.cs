using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModMerge.Core;
using ModMerge.Models;
using ModMerge.Services;

namespace ModMerge.Session;

/// <summary>
/// Many mods packed into one, each an option in a category the user arranges. The layout is
/// kept in the configuration, so a bundle can be rebuilt later with mods added or moved.
/// </summary>
public sealed class BundleSession(Plugin plugin)
{
    private ConverterSession Main => plugin.Session;
    public BundleDraft Draft => plugin.Configuration.Bundle;

    public string Status { get; private set; } = string.Empty;
    public bool StatusIsError { get; private set; }

    public void Save() => plugin.Configuration.Save();

    public int Count => Draft.Categories.Sum(c => c.Mods.Count);

    public bool Contains(string directory)
        => Draft.Categories.Any(c => c.Mods.Any(m => ConverterSession.SamePath(m.Directory, directory)));

    /// <summary>The option name a mod gets: its place in the whole bundle and its name.</summary>
    public string OptionName(BundleDraftCategory category, BundleDraftMod mod)
    {
        if (!Draft.Numbered) return mod.Name;
        var number = 1;
        foreach (var c in Draft.Categories)
        {
            if (c == category) return $"{number + c.Mods.IndexOf(mod):D3} {mod.Name}";
            number += c.Mods.Count;
        }
        return mod.Name;
    }

    // ── Editing ──────────────────────────────────────────────────────────

    public void Add(ModEntry mod, int category)
    {
        if (Contains(mod.Directory) || IsOutput(mod.Directory)) return;
        if (Draft.Categories.Count == 0) Draft.Categories.Add(new BundleDraftCategory { Name = "Mods" });
        category = Math.Clamp(category, 0, Draft.Categories.Count - 1);
        Draft.Categories[category].Mods.Add(new BundleDraftMod { Directory = mod.Directory, Name = mod.Name });
        Save();
    }

    public void Remove(BundleDraftCategory category, int index)
    {
        category.Mods.RemoveAt(index);
        Save();
    }

    public BundleDraftCategory AddCategory()
    {
        var category = new BundleDraftCategory { Name = $"Category {Draft.Categories.Count + 1}" };
        Draft.Categories.Add(category);
        Save();
        return category;
    }

    /// <summary>An installed mod dropped at <paramref name="index"/> of a category (its end when past it).</summary>
    public void AddAt(ModEntry mod, BundleDraftCategory category, int index)
    {
        if (Contains(mod.Directory) || IsOutput(mod.Directory)) return;
        category.Mods.Insert(Math.Clamp(index, 0, category.Mods.Count), new BundleDraftMod { Directory = mod.Directory, Name = mod.Name });
        Save();
    }

    /// <summary>A bundled mod dragged to <paramref name="index"/> of a category, from wherever it was.</summary>
    public void MoveMod(BundleDraftMod mod, BundleDraftCategory to, int index)
    {
        var from = Draft.Categories.First(c => c.Mods.Contains(mod));
        var old = from.Mods.IndexOf(mod);
        from.Mods.RemoveAt(old);
        if (from == to && old < index) index--;
        to.Mods.Insert(Math.Clamp(index, 0, to.Mods.Count), mod);
        if (to.PickOne && mod.DefaultOn) SetDefault(to, mod, true);
        Save();
    }

    /// <summary>A category dragged to <paramref name="index"/> in the list of categories.</summary>
    public void MoveCategory(BundleDraftCategory category, int index)
    {
        var old = Draft.Categories.IndexOf(category);
        Draft.Categories.RemoveAt(old);
        if (old < index) index--;
        Draft.Categories.Insert(Math.Clamp(index, 0, Draft.Categories.Count), category);
        Save();
    }

    /// <summary>Marks a mod on by default; in a pick-one category that unmarks the others.</summary>
    public void SetDefault(BundleDraftCategory category, BundleDraftMod? mod, bool on)
    {
        if (category.PickOne)
            foreach (var other in category.Mods) other.DefaultOn = false;
        if (mod != null) mod.DefaultOn = on;
        Save();
    }

    public void SetPickOne(BundleDraftCategory category, bool pickOne)
    {
        category.PickOne = pickOne;
        if (pickOne && category.Mods.FirstOrDefault(m => m.DefaultOn) is { } first) SetDefault(category, first, true);
        Save();
    }

    public void RemoveCategory(int index)
    {
        Draft.Categories.RemoveAt(index);
        Save();
    }

    public void Clear()
    {
        plugin.Configuration.Bundle = new BundleDraft { Name = Draft.Name };
        Save();
    }

    // ── Output ───────────────────────────────────────────────────────────

    private string? Root => Main.PenumbraAvailable && !string.IsNullOrWhiteSpace(Main.PenumbraModDirectory)
        ? Main.PenumbraModDirectory
        : null;

    public string? OutputPath => Root is { } root && !string.IsNullOrWhiteSpace(Draft.Name)
        ? Path.Combine(root, ModConverterService.SanitizeFolderName(Draft.Name.Trim()))
        : null;

    private bool IsOutput(string directory) => OutputPath is { } path && ConverterSession.SamePath(path, directory);

    /// <summary>Whether the output folder holds an earlier version of this bundle, which is then rebuilt.</summary>
    public bool IsUpdate
    {
        get
        {
            if (OutputPath is not { } path || !Main.PathExists(path)) return false;
            // Asked every frame; reading the mod's meta.json once a second is enough.
            var now = DateTime.UtcNow;
            if (_bundleCheck.Path != path || now - _bundleCheck.At > TimeSpan.FromSeconds(1))
                _bundleCheck = (path, now, ModConverterService.IsBundle(path));
            return _bundleCheck.IsBundle;
        }
    }

    private (string Path, DateTime At, bool IsBundle) _bundleCheck = (string.Empty, DateTime.MinValue, false);

    public string? CreateBlockReason
    {
        get
        {
            if (Main.IsBusy) return "Wait for the current operation to finish.";
            if (!Main.PenumbraAvailable) return "Penumbra is not available.";
            if (Count == 0) return "Add mods to the bundle first.";
            if (string.IsNullOrWhiteSpace(Draft.Name)) return "Enter a name for the bundle.";
            if (OutputPath is not { } path) return "Cannot determine where to create the bundle.";
            if (Main.PathExists(path) && !IsUpdate) return $"Another mod already uses the folder '{Path.GetFileName(path)}'.";
            return null;
        }
    }

    public void Create()
    {
        if (CreateBlockReason != null || OutputPath is not { } path) return;

        var name = Draft.Name.Trim();
        var update = IsUpdate;
        var collection = plugin.PenumbraIpc.GetCurrentCollection();
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Read the settings here, on the framework thread, where IPC belongs.
        var categories = Draft.Categories.Select(c => new BundleCategory(c.Name.Trim().Length > 0 ? c.Name.Trim() : "Mods", c.PickOne,
            c.Mods.Select(m =>
            {
                IReadOnlyDictionary<string, IReadOnlyList<string>>? settings = null;
                if (collection is { } col && plugin.PenumbraIpc.GetModSettings(col.Id, Folder(m.Directory)) is { } s)
                {
                    if (s.Enabled) enabled.Add(m.Directory);
                    if (Draft.UseCurrentSettings)
                        settings = s.Groups.ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Value);
                }
                return new BundleItem(m.Directory, OptionName(c, m), settings, m.Description, m.DefaultOn);
            }).ToList(), c.Description)).ToList();

        Status = update ? "Updating the bundle..." : "Creating the bundle...";
        StatusIsError = false;
        Main.Log.BeginOperation(isConversion: true);
        Main.Log.Add($"{(update ? "Updating" : "Creating")} the bundle '{name}' with {Count} mod(s)");
        void Post(string message) => Main.Runner.Post(() => Main.Log.Add(message));

        Main.Runner.TryRun("Bundling", () =>
        {
            var plan = ModBundler.Plan(name, "Mod Merge", categories);
            return (Output: plugin.Converter.PublishBundle(plan, path, update, Post), plan);
        }, result =>
        {
            foreach (var note in result.plan.Notes) Main.Log.Add(LogLevel.Warning, note);

            var folder = Path.GetFileName(result.Output);
            var loaded = update
                ? plugin.PenumbraIpc.ReloadMod(folder)
                : plugin.PenumbraIpc.AddMod(folder) && plugin.PenumbraIpc.ReloadMod(folder);
            if (loaded && Draft.SwitchInCollection && collection is { } col)
                Switch(col.Id, folder, result.plan, enabled);
            Main.RefreshMods();

            StatusIsError = !loaded;
            Status = loaded
                ? $"'{name}' is ready in Penumbra with {Count} mod(s)." +
                  (result.plan.Notes.Count > 0 ? $" {result.plan.Notes.Count} note(s) in the converter's log." : string.Empty)
                : $"'{name}' was written but Penumbra did not load it. Use 'Rediscover Mods' in Penumbra.";
            Main.Log.Add(loaded ? LogLevel.Success : LogLevel.Warning, Status);
        }, ex =>
        {
            StatusIsError = true;
            Status = $"Bundling failed: {ex.Message}";
            Main.Log.Add(LogLevel.Error, Status);
        });
    }

    /// <summary>
    /// Enables the bundle with the options of the mods that were enabled, and disables those
    /// mods, so the character looks the same as before but uses one mod.
    /// </summary>
    private void Switch(Guid collection, string folder, ModBundlePlan plan, HashSet<string> enabled)
    {
        var ipc = plugin.PenumbraIpc;
        ipc.TrySetMod(collection, folder, true);
        var groups = plan.Result.Groups.ToDictionary(g => g.Name,
            g => (Single: g.Type == "Single", On: new List<string>()), StringComparer.OrdinalIgnoreCase);
        foreach (var directory in enabled)
        {
            if (!plan.Placement.TryGetValue(directory, out var place)) continue;
            var group = groups[place.Group];
            if (!group.Single || group.On.Count == 0) group.On.Add(place.Option);
            ipc.TrySetMod(collection, Folder(directory), false);
        }
        foreach (var (group, state) in groups)
            ipc.TrySetModSettings(collection, folder, group, state.On.Count > 0 || !state.Single ? state.On : [ModBundler.NothingOption]);
        Main.Log.Add($"Enabled the bundle and turned off {enabled.Count} bundled mod(s) that were on.");
    }

    private static string Folder(string directory) => Path.GetFileName(directory.TrimEnd('\\', '/'));
}
