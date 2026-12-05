using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ModMerge.Core;
using ModMerge.Models;
using ModMerge.Services;

namespace ModMerge.Session;

/// <summary>
/// State of the Merge modpacks window: two modpacks, which one wins on a conflict, and the name
/// of the merged mod. The merge is planned as soon as that is complete, like a conversion
/// preview, and shares the converter's runner so it never writes while a conversion does.
/// </summary>
public sealed class MergeSession(Plugin plugin)
{
    private ConverterSession Main => plugin.Session;
    private BackgroundRunner Runner => Main.Runner;

    public string FirstDirectory { get; private set; } = string.Empty;
    public string SecondDirectory { get; private set; } = string.Empty;

    /// <summary>Which modpack is kept where both change the same thing: 0 the first, 1 the second, null not chosen yet.</summary>
    public int? Winner { get; private set; }

    public string Name { get; private set; } = string.Empty;
    private bool _nameIsDefault = true;

    public ModMergePlan? Plan { get; private set; }
    public string? PlanError { get; private set; }
    public ResultBanner? Result { get; set; }

    /// <summary>
    /// The folder the last merge created. Its "already exists" error stays hidden until the
    /// inputs change or the user presses Create again with the same name.
    /// </summary>
    private string? _createdPath;

    private int _version;
    private int _plannedVersion = -1;
    private bool _planning;

    public bool IsBusy => Runner.IsBusy;
    public bool PlanIsCurrent => _plannedVersion == _version && !_planning;

    public string FirstName => ModName(FirstDirectory);
    public string SecondName => ModName(SecondDirectory);

    // The window asks for names and readiness every frame; the answers only change with the
    // inputs or Penumbra's mod list, and working them out touches the disk.
    private IReadOnlyList<ModEntry>? _namesFor;
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private (string First, string Second, DateTime At, string? Error) _checkedDirectories;
    private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(1);

    public string ModName(string directory)
    {
        if (directory.Length == 0) return string.Empty;
        if (!ReferenceEquals(_namesFor, Main.Mods))
        {
            _names.Clear();
            _namesFor = Main.Mods;
        }
        if (_names.TryGetValue(directory, out var name)) return name;
        return _names[directory] = Main.Mods.FirstOrDefault(m => ConverterSession.SamePath(m.Directory, directory))?.Name
                                   ?? Path.GetFileName(directory.TrimEnd('\\', '/'));
    }

    // ── Inputs ───────────────────────────────────────────────────────────────

    public void SetFirst(string directory)
    {
        directory = directory.Trim().Trim('"');
        if (ConverterSession.SamePath(FirstDirectory, directory)) return;
        FirstDirectory = directory;
        PickSecondByName();
        Changed();
        UpdateDefaultName();
    }

    /// <summary>Whether the second modpack was picked from the first one's name rather than by the user.</summary>
    public bool SecondIsAuto { get; private set; }

    /// <summary>
    /// "Aqua Bandeau RueXB" picks "Aqua Bandeau" as the second modpack, unless the user chose one.
    /// The first modpack, usually the conversion, then wins conflicts unless a winner was chosen.
    /// </summary>
    private void PickSecondByName()
    {
        if (SecondDirectory.Length > 0 && !SecondIsAuto) return;
        var match = FirstDirectory.Length > 0 ? ModNameMatch.Best(ModName(FirstDirectory), FirstDirectory, Main.Mods) : null;
        SecondDirectory = match?.Directory ?? string.Empty;
        SecondIsAuto = match != null;
        if (match != null) Winner ??= 0;
    }

    public void SetSecond(string directory)
    {
        directory = directory.Trim().Trim('"');
        if (ConverterSession.SamePath(SecondDirectory, directory)) return;
        SecondDirectory = directory;
        SecondIsAuto = false;
        Changed();
        UpdateDefaultName();
    }

    public void Swap()
    {
        SecondIsAuto = false;
        (FirstDirectory, SecondDirectory) = (SecondDirectory, FirstDirectory);
        if (Winner is { } winner) Winner = 1 - winner;
        Changed();
        UpdateDefaultName();
    }

    public void SetWinner(int winner)
    {
        if (Winner == winner) return;
        Winner = winner;
        Changed();
    }

    public void SetName(string name)
    {
        if (Name != name) _createdPath = null;
        Name = name;
        _nameIsDefault = false;
    }

    public void ResetName()
    {
        _nameIsDefault = true;
        var name = Name;
        UpdateDefaultName();
        if (Name != name) _createdPath = null;
    }

    private void UpdateDefaultName()
    {
        if (!_nameIsDefault) return;
        Name = FirstDirectory.Length > 0 ? FirstName : string.Empty;
    }

    private void Changed()
    {
        _createdPath = null;
        _version++;
        Plan = null;
        PlanError = null;
    }

    /// <summary>
    /// Where the merged mod is created: beside the other mods. The name is usually the first
    /// modpack's, whose folder already exists, so a free folder name like "Name (2)" is used.
    /// </summary>
    public string? OutputPath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name)) return null;
            if (_createdPath != null) return _createdPath;
            var root = Main.PenumbraAvailable ? Main.PenumbraModDirectory : null;
            if (string.IsNullOrWhiteSpace(root) && FirstDirectory.Length > 0)
                root = Path.GetDirectoryName(FirstDirectory.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(root) ? null : FreeFolder(root, Name, PathExists);
        }
    }

    /// <summary>A folder for a mod called <paramref name="name"/> in <paramref name="root"/> that does not exist yet.</summary>
    public static string FreeFolder(string root, string name, Func<string, bool> exists)
    {
        var folder = ModConverterService.SanitizeFolderName(name);
        var path = Path.Combine(root, folder);
        for (var i = 2; exists(path); i++)
            path = Path.Combine(root, $"{folder} ({i})");
        return path;
    }

    // ── Swap ─────────────────────────────────────────────────────────────────

    /// <summary>After merging, also move one item of the merged mod to another item.</summary>
    public bool SwapToo { get; private set; }

    /// <summary>The gear and facewear the two modpacks change, the merged mod's items to swap from.</summary>
    public IReadOnlyList<DetectedItem> SwapSources { get; private set; } = [];

    public bool IsScanningSources { get; private set; }

    public DetectedItem? SwapSource { get; private set; }
    public EquipSlot SwapSlot { get; private set; } = EquipSlot.Body;
    public GameItem? SwapTarget { get; private set; }
    public string SwapFilter { get; private set; } = string.Empty;

    private (string First, string Second) _scannedFor = (string.Empty, string.Empty);

    public void SetSwapToo(bool on) => SwapToo = on;

    public void SetSwapSource(DetectedItem source)
    {
        if (ReferenceEquals(source, SwapSource)) return;
        SwapSource = source;
        if (SwapSlot != source.Slot) SetSwapSlot(source.Slot);
    }

    public void SetSwapSlot(EquipSlot slot)
    {
        if (slot == SwapSlot) return;
        SwapSlot = slot;
        SwapTarget = null;
    }

    public void SetSwapTarget(GameItem target) => SwapTarget = target;

    public void SetSwapFilter(string filter) => SwapFilter = filter;

    /// <summary>The items the swap may go to: the slot's, filtered by name or model ID, and by "Single item only".</summary>
    public IReadOnlyList<GameItem> SwapCandidates
    {
        get
        {
            if (!Main.GameData.ItemsReady) return [];
            var q = SwapFilter.Trim();
            var single = Main.OnlySingleItemTargets;
            var key = (SwapSlot, q, single);
            if (_candidatesFor == key && _candidates != null) return _candidates;
            bool Matches(GameItem i) => q.Length == 0 || i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                        i.ModelIdDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
            _candidatesFor = key;
            return _candidates = Main.GameData.GetAllItemsForSlot(SwapSlot)
                .Where(i => Matches(i) && (!single || Main.SharingModel(i).Count == 0))
                .OrderByDescending(i => q.Length > 0 && i.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private (EquipSlot, string, bool)? _candidatesFor;
    private IReadOnlyList<GameItem>? _candidates;

    /// <summary>Called every frame the window is drawn: reads what the two modpacks change once per pair.</summary>
    public void TickSwapSources()
    {
        var pair = (FirstDirectory, SecondDirectory);
        if (IsScanningSources || _scannedFor == pair) return;
        _scannedFor = pair;
        SwapSources = [];
        SwapSource = null;
        if (FirstDirectory.Length == 0 && SecondDirectory.Length == 0) return;

        IsScanningSources = true;
        var data = Main.GameData;
        Task.Run(() =>
        {
            // The merged mod has every item of both; one root per slot, model and variant.
            var items = new List<DetectedItem>();
            foreach (var directory in new[] { pair.FirstDirectory, pair.SecondDirectory })
            {
                if (directory.Length == 0 || !PenumbraMod.IsModDirectory(directory, out _)) continue;
                foreach (var item in data.ScanModForItems(directory))
                    if (item.Kind is AssetKind.Gear or AssetKind.Facewear &&
                        !items.Any(i => i.Slot == item.Slot && i.ModelIdPadded == item.ModelIdPadded && i.Variant == item.Variant))
                        items.Add(item);
            }
            return items;
        }).ContinueWith(t => Runner.Post(() =>
        {
            IsScanningSources = false;
            if (_scannedFor != pair) return;
            SwapSources = t.IsFaulted ? [] : t.Result;
            if (SwapSources.Count == 1) SetSwapSource(SwapSources[0]);
        }));
    }

    /// <summary>Why the swap cannot go with the merge, or null; also null when no swap is wanted.</summary>
    private string? SwapBlockReason
    {
        get
        {
            if (!SwapToo) return null;
            if (SwapSource == null) return "Choose the item to swap, or untick \"Also swap the outfit\".";
            if (SwapTarget == null) return "Choose the item to swap it to.";
            if (SwapSource.Slot == SwapSlot && SwapSource.ModelIdPadded == SwapTarget.ModelIdPadded && SwapSource.Variant == SwapTarget.Variant)
                return "The item to swap to is the same as the one being swapped.";
            return null;
        }
    }

    // ── Readiness ────────────────────────────────────────────────────────────

    public string? PlanBlockReason
    {
        get
        {
            if (FirstDirectory.Length == 0 || SecondDirectory.Length == 0) return "Choose the two modpacks to merge.";
            if (ConverterSession.SamePath(FirstDirectory, SecondDirectory)) return "Choose two different modpacks.";
            if (DirectoryError() is { } error) return error;
            if (Winner == null) return "Choose which modpack wins when both change the same file.";
            return null;
        }
    }

    public string? CreateBlockReason
    {
        get
        {
            if (Runner.IsBusy) return "Wait for the current operation to finish.";
            if (PlanBlockReason is { } reason) return reason;
            if (!PlanIsCurrent) return "Planning the merge";
            if (PlanError != null) return PlanError;
            if (string.IsNullOrWhiteSpace(Name)) return "Enter a name for the merged mod.";
            if (OutputPath is not { } path) return "Cannot determine where to create the merged mod.";
            if (IsJustCreated(path)) return "Merged. Change the name or the modpacks to merge again.";
            return SwapBlockReason;
        }
    }

    /// <summary>Whether <paramref name="path"/> is the folder the last merge created and the inputs have not changed since.</summary>
    public bool IsJustCreated(string path) => _createdPath != null && ConverterSession.SamePath(_createdPath, path);

    /// <summary>Why one of the two folders is not a mod, or null; checked at most once a second.</summary>
    private string? DirectoryError()
    {
        var now = DateTime.UtcNow;
        if (_checkedDirectories.First == FirstDirectory && _checkedDirectories.Second == SecondDirectory &&
            now - _checkedDirectories.At < RecheckAfter)
            return _checkedDirectories.Error;

        string? error = null;
        foreach (var directory in new[] { FirstDirectory, SecondDirectory })
            if (!PenumbraMod.IsModDirectory(directory, out var reason))
            {
                error = reason;
                break;
            }
        _checkedDirectories = (FirstDirectory, SecondDirectory, now, error);
        return error;
    }

    /// <summary>Whether a folder or file exists at <paramref name="path"/>; see <see cref="ConverterSession.PathExists"/>.</summary>
    public bool PathExists(string path) => Main.PathExists(path);

    // ── Planning and creating ────────────────────────────────────────────────

    /// <summary>Called every framework tick: plans the merge once the inputs are complete.</summary>
    public void Tick()
    {
        if (_planning || Runner.IsBusy || _plannedVersion == _version || PlanBlockReason != null) return;

        var version = _version;
        var (baseDir, overlayDir) = Winner == 0 ? (SecondDirectory, FirstDirectory) : (FirstDirectory, SecondDirectory);
        var name = Name;
        _planning = Runner.TryRun("Planning the merge", () => ModMerger.Plan(baseDir, overlayDir, name), plan =>
        {
            _planning = false;
            if (version != _version) return;
            Plan = plan;
            PlanError = null;
            _plannedVersion = version;
        }, ex =>
        {
            _planning = false;
            if (version != _version) return;
            Plan = null;
            PlanError = ex.Message;
            _plannedVersion = version;
        });
    }

    public void Create()
    {
        if (CreateBlockReason != null || Plan is not { } plan || OutputPath is not { } path) return;
        var name = Name.Trim();
        var description = $"Merged '{FirstName}' and '{SecondName}'";
        var baseDir = Winner == 0 ? SecondDirectory : FirstDirectory;
        var swap = SwapToo && SwapSource is { } source && SwapTarget is { } target
            ? new SwapChoice(source, SwapSlot, target)
            : null;
        plan.Result.Meta["Name"] = name;
        Result = null;
        Main.Log.BeginOperation(isConversion: true);
        Main.Log.Add($"{description} into '{name}', keeping '{plan.OverlayName}' where both change the same thing");

        void Post(string message) => Runner.Post(() => Main.Log.Add(message));

        Runner.TryRun("Merging", () => plugin.Converter.PublishMerge(plan, path, Post), output =>
        {
            var task = new ConversionTask
            {
                ModDirectory  = baseDir,
                OutputMode    = ConversionOutputMode.NewMod,
                PublishedPath = output,
                IsApplied     = true,
            };
            var record = plugin.History.Record(task, description, plan.BaseName);
            Changed(); // The folder exists now; creating again needs a new name.
            _createdPath = output;
            var swapNote = swap == null ? string.Empty
                : $" {swap.From.ItemName} is being swapped to {swap.To.Name} in it; the main window shows how that went.";
            if (!Main.PenumbraAvailable)
            {
                Result = new ResultBanner(BannerKind.Info, "Merged mod created",
                    $"'{name}' was written. Use 'Rediscover Mods' in Penumbra to load it." + swapNote, output, record.Id);
                RunSwap(swap, output);
                return;
            }

            var folder = Path.GetFileName(output);
            var loaded = plugin.PenumbraIpc.AddMod(folder) && plugin.PenumbraIpc.ReloadMod(folder);
            Main.RefreshMods();
            Main.Log.Add(loaded ? LogLevel.Success : LogLevel.Warning,
                loaded ? $"'{name}' is now available in Penumbra." : $"'{name}' was created but Penumbra did not load it.");
            Result = loaded
                ? new ResultBanner(BannerKind.Success, "Merged mod created",
                    $"'{name}' is now available in Penumbra. The two original modpacks are unchanged; " +
                    "disable them so they do not override the merged mod." + swapNote, output, record.Id)
                : new ResultBanner(BannerKind.Warning, "Created, but not loaded by Penumbra",
                    $"'{name}' was written but Penumbra did not pick it up. Use 'Rediscover Mods' in Penumbra." + swapNote,
                    output, record.Id);
            RunSwap(swap, output);
        }, ex =>
        {
            Main.Log.Add(LogLevel.Error, $"Merging failed: {ex.Message}");
            Result = new ResultBanner(BannerKind.Error, "Merging failed", ex.Message);
        });
    }

    private sealed record SwapChoice(DetectedItem From, EquipSlot Slot, GameItem To);

    /// <summary>Opens the merged mod in the converter, which swaps the chosen item there, in place.</summary>
    private void RunSwap(SwapChoice? swap, string output)
    {
        if (swap == null) return;
        Main.RunSwapsOn(output, [ConverterSession.GearSwap(swap.From, swap.Slot, swap.To, output)]);
        plugin.OpenMainUi();
    }
}
