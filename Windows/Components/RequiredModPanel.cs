using System;
using System.Linq;
using System.Numerics;
using ModMerge.Session;
using ModMerge.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace ModMerge.Windows.Components;

/// <summary>
/// One line under the mod header: "needs another mod?", a picker with the likely originals first,
/// and a button that merges both into one mod.
/// </summary>
public sealed class RequiredModPanel(RequiredModSession required, ConverterSession session)
{
    private string _filter = string.Empty;

    public void Draw()
    {
        required.Tick();

        var highlight = required.SaysItNeedsAnother;
        Widgets.Icon(FontAwesomeIcon.Link, highlight ? Theme.Warning : Theme.Muted);
        ImGui.SameLine();
        if (highlight)
            ImGui.TextColored(Theme.Warning, "Needs another mod:");
        else
            ImGui.TextUnformatted("Needs another mod?");
        Widgets.Tooltip("For mods that only work together with another one, like an upscale that needs the " +
                        "original mod for its textures. Both are merged into one new mod; this one wins where both " +
                        "change the same file. The two mods themselves are not changed.");

        ImGui.SameLine();
        var buttonWidth = 170f * Theme.Scale;
        var checkWidth = ImGui.CalcTextSize("Switch in collection").X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(Math.Max(120f * Theme.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - checkWidth - spacing * 2));
        DrawPicker();

        ImGui.SameLine();
        if (Widgets.Button("Merge into one mod##MergeRequired", required.MergeBlockReason, new Vector2(buttonWidth, 0),
                primary: required.MergeBlockReason == null))
            required.Merge();

        ImGui.SameLine();
        var switchIt = required.SwitchInCollection;
        if (ImGui.Checkbox("Switch in collection", ref switchIt))
            required.SwitchInCollection = switchIt;
        Widgets.Tooltip("After merging, enable the merged mod and disable the two old ones in Penumbra's current collection.");

        DrawSwapToo();

        if (required.IsSearching)
            Widgets.Muted("Looking for the mod it needs...");
        else if (highlight && required.Suggested.Count == 0)
            Widgets.MutedWrapped("Its description says it needs another mod, but no installed mod changes the same items. " +
                                 "Install the original mod first.");
    }

    /// <summary>"Also swap": the item swap chosen in the converter, done in the merged mod right after merging.</summary>
    private void DrawSwapToo()
    {
        var swaps = session.CarriableSwaps();
        using (ImRaii.Disabled(swaps.Count == 0))
        {
            var swapToo = required.SwapToo;
            var label = swaps.Count switch
            {
                0 => "Also swap the outfit",
                1 => $"Also swap: {swaps[0].Description}",
                _ => $"Also swap {swaps.Count} items from the plan",
            };
            if (ImGui.Checkbox($"{label}##SwapToo", ref swapToo))
                required.SwapToo = swapToo;
        }
        Widgets.Tooltip(swaps.Count == 0
            ? "Choose the item to swap to below (From and To), or add swaps to the plan, and the merge will do them too."
            : "Right after merging, the merged mod is converted in place with this swap, so the outfit moves in the same step. " +
              "The two original mods are not changed. If the preview finds a problem, the swap waits in the plan instead.\n\n" +
              string.Join("\n", swaps.Select(s => s.Description)));
    }

    private void DrawPicker()
    {
        var current = required.Required;
        using var combo = ImRaii.Combo("##RequiredMod", current == null ? "Choose the mod it needs" : required.ModName(current),
            ImGuiComboFlags.HeightLarge);
        if (!combo.Success) return;

        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##RequiredFilter", "Filter", ref _filter, 128);

        var text = _filter;
        bool Matches(ModEntry m) => text.Length == 0 || m.Name.Contains(text, StringComparison.OrdinalIgnoreCase);

        var suggested = required.Suggested.Where(Matches).ToList();
        if (suggested.Count > 0)
        {
            Widgets.Muted("Suggested (same name or same items):");
            foreach (var mod in suggested)
                Selectable(mod, current);
            ImGui.Separator();
        }

        var mods = session.Mods
            .Where(m => Matches(m) && !ConverterSession.SamePath(m.Directory, session.ModDirectory))
            .ToList();
        if (mods.Count == 0) Widgets.Muted("No mod matches.");
        Widgets.Clipped(mods.Count, ImGui.GetTextLineHeightWithSpacing(), i => Selectable(mods[i], current));
    }

    private void Selectable(ModEntry mod, string? current)
    {
        if (ImGui.Selectable($"{mod.Name}##req{mod.Directory}", current != null && ConverterSession.SamePath(mod.Directory, current)))
            required.SetRequired(mod.Directory);
    }
}
