using System;
using System.Collections.Generic;
using System.Linq;
using ModMerge.Core;
using ModMerge.Models;
using ModMerge.Services;

namespace ModMerge.Session;

/// <summary>
/// Gear swaps a merge takes along: chosen before merging, they run on the merged mod as soon as
/// it opens here. The merged mod is a new copy, so they convert it in place, whatever output mode
/// is chosen for ordinary conversions, and only once their preview has no problems.
/// </summary>
public sealed partial class ConverterSession
{
    private List<QueuedConversion>? _carried;
    private string? _carriedTo;
    private bool _carriedQueued;

    /// <summary>Set while carried swaps run, so they convert the merged mod in place.</summary>
    private ConversionOutputMode? _outputOverride;

    /// <summary>Whether swaps chosen before a merge are still on their way into the merged mod.</summary>
    public bool HasCarriedSwaps => _carried != null;

    /// <summary>
    /// The gear swaps of the selected mod a merge can take along: the ticked gear entries of the
    /// plan, or, with nothing planned, the swap the From and To cards describe.
    /// </summary>
    public IReadOnlyList<QueuedConversion> CarriableSwaps()
    {
        if (_queue.Count > 0)
            return RunEntries.Where(e => IsItemSwap(e.Task)).ToList();
        if (Source is { IsCustomization: false, Animation: null } source && !IsGearRaceConversion &&
            TargetItem is { } target && SelectionBlockReason == null)
            return [GearSwap(source, TargetSlot, target, ModDirectory)];
        return [];
    }

    private static bool IsItemSwap(ConversionTask task)
        => task.Kind is AssetKind.Gear or AssetKind.Facewear && task.TargetGenderRace == null && task.NewIdPadded.Length > 0;

    /// <summary>A conversion of <paramref name="source"/> to <paramref name="target"/> in <paramref name="targetSlot"/>.</summary>
    public static QueuedConversion GearSwap(DetectedItem source, EquipSlot targetSlot, GameItem target, string modDirectory)
    {
        var description = $"{source.ItemName} ({source.ModelIdDisplay}) → {target.Name} ({target.ModelIdDisplay})";
        return new QueuedConversion
        {
            Kind        = source.Kind,
            Description = description,
            Source      = SideOf(source),
            Target      = new ConversionSide
            {
                Icon   = target.Icon,
                Kind   = source.Kind,
                Name   = target.Name,
                Detail = $"{(target.IsAccessory ? 'a' : 'e')}{target.ModelIdDisplay}",
            },
            Task = new ConversionTask
            {
                Kind            = source.Kind,
                ModDirectory    = modDirectory,
                OutputMode      = ConversionOutputMode.InPlace,
                Slot            = source.Slot,
                OldIdPadded     = source.ModelIdPadded,
                NewIdPadded     = target.ModelIdPadded,
                TargetVariant   = target.Variant,
                SourceVariant   = source.Variant,
                TargetSlot      = targetSlot != source.Slot ? targetSlot : null,
                ConvertedOption = new ConvertedOptionRequest(target.Name.Length > 0 ? target.Name : target.ModelIdDisplay,
                    $"{source.ItemName} ({source.ModelIdDisplay}), converted to {target.Name} ({target.ModelIdDisplay})."),
            },
        };
    }

    /// <summary>
    /// Opens <paramref name="mergedDirectory"/> and, once it is scanned, plans <paramref name="swaps"/>
    /// on it and converts it in place when the plan has no problems.
    /// </summary>
    public void RunSwapsOn(string mergedDirectory, IReadOnlyList<QueuedConversion> swaps)
    {
        SelectMod(mergedDirectory);
        if (swaps.Count == 0) return;
        _carried = swaps.Select(e => new QueuedConversion
        {
            Kind        = e.Kind,
            Description = e.Description,
            Source      = e.Source,
            Target      = e.Target,
            Task        = WithDirectory(e.Task.CloneInputs(), ModDirectory),
        }).ToList();
        _carriedTo = ModDirectory;
        _carriedQueued = false;
        Log.Add($"After merging: swapping {string.Join(", ", _carried.Select(e => e.Description))} in the merged mod.");
    }

    private static ConversionTask WithDirectory(ConversionTask task, string directory)
    {
        task.ModDirectory = directory;
        task.OutputMode = ConversionOutputMode.InPlace;
        return task;
    }

    /// <summary>Called from <see cref="Tick"/> while nothing runs: moves carried swaps on a step.</summary>
    private void TickCarriedSwaps()
    {
        if (_carried == null) return;
        if (!SamePath(ModDirectory, _carriedTo))
        {
            DropCarriedSwaps("another mod was opened before they could run");
            return;
        }
        if (ModError != null)
        {
            DropCarriedSwaps(ModError);
            return;
        }

        if (!_carriedQueued)
        {
            // The scan of the merged mod has finished; its plan starts from these swaps alone.
            _queue.Clear();
            _queue.AddRange(_carried);
            _outputOverride = ConversionOutputMode.InPlace;
            _carriedQueued = true;
            MarkPlanDirty();
            return;
        }

        // Wait for the preview of these swaps; one that failed is finished too.
        if (_plannedVersion != _planVersion) return;
        var swaps = _carried;
        _carried = null;
        var reason = Task.IsPlanned ? ApplyBlockReason : Task.ErrorMessage ?? "the preview failed.";
        if (reason != null)
        {
            _outputOverride = null;
            MarkPlanDirty();
            Log.Add(LogLevel.Warning, $"The swap was not applied to the merged mod: {reason} It stays in the plan to check.");
            Result = new ResultBanner(BannerKind.Warning, "Merged, swap not applied yet",
                $"The mods were merged, but the swap needs a look first: {reason}");
            return;
        }

        Log.Add($"Swapping {swaps.Count} item(s) in the merged mod.");
        Apply();
        _outputOverride = null;
    }

    private void DropCarriedSwaps(string why)
    {
        if (_carried == null) return;
        Log.Add(LogLevel.Warning, $"The swap chosen for the merge did not run: {why}");
        _carried = null;
        _outputOverride = null;
    }
}
