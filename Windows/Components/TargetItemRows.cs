using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ModMerge.Services;
using ModMerge.Session;
using ModMerge.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace ModMerge.Windows.Components;

/// <summary>
/// The gear target list as both the converter and the merge window draw it: one row per item,
/// red when another mod changes it, and a "+N" badge when other items wear the same model, so
/// the conversion would change them too.
/// </summary>
public static class TargetItemRows
{
    public const string SingleLabel = "Single item only";

    public const string SingleTooltip =
        "List only items whose model no other item wears. The game loads one model for every item of a set, " +
        "so converting to an item with a \"+N\" badge changes those other items too.";

    /// <summary>Draws <paramref name="items"/> in the current child window; returns the clicked one, or null.</summary>
    public static GameItem? Draw(ConverterSession session, IReadOnlyList<GameItem> items, GameItem? selected)
    {
        GameItem? clicked = null;
        var rowHeight = ImGui.GetTextLineHeight() * 1.5f;
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        Widgets.Clipped(items.Count, rowHeight + spacing, i =>
        {
            var item    = items[i];
            var modded  = session.Modded.Item(item);
            var sharing = session.SharingModel(item);
            using var id = ImRaii.PushId(i);
            var start = ImGui.GetCursorPos();
            if (ImGui.Selectable("##row", ReferenceEquals(item, selected), ImGuiSelectableFlags.None, new Vector2(0, rowHeight)))
                clicked = item;
            Widgets.Tooltip(modded, SharingTooltip(sharing));
            ImGui.SetCursorPos(start);
            Widgets.GameIcon(item.Icon, rowHeight);
            ImGui.SameLine();
            ImGui.SetCursorPosY(start.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2);
            if (modded != null) ImGui.TextColored(Theme.Danger, item.Name);
            else ImGui.TextUnformatted(item.Name);

            var idText = item.ModelIdDisplay;
            var right = ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(idText).X;
            if (sharing.Count > 0)
            {
                var badge = $"+{sharing.Count}";
                ImGui.SameLine(right - Widgets.BadgeWidth(badge) - ImGui.GetStyle().ItemSpacing.X);
                Widgets.Badge(badge, Theme.Warning);
            }
            ImGui.SameLine(right);
            Widgets.Muted(idText);
        });
        return clicked;
    }

    /// <summary>Under the chosen target: which other items change with it, when any do.</summary>
    public static void DrawSharingNote(ConverterSession session, GameItem target)
    {
        var sharing = session.SharingModel(target);
        if (sharing.Count == 0)
        {
            Widgets.Icon(FontAwesomeIcon.CheckCircle, Theme.Success);
            ImGui.SameLine();
            Widgets.ColoredWrapped(Theme.Success, "Only this item wears this model, so nothing else changes.");
            return;
        }

        Widgets.Icon(FontAwesomeIcon.ExclamationTriangle, Theme.Warning);
        ImGui.SameLine();
        Widgets.ColoredWrapped(Theme.Warning,
            $"{Count(sharing.Count)} wear the same model ({target.ModelIdPadded}) and change too: {Names(sharing, 6)}. " +
            "To change only one item, pick one without a \"+N\" badge, or tick \"{SingleLabel}\".");
    }

    private static string? SharingTooltip(IReadOnlyList<GameItem> sharing)
        => sharing.Count == 0 ? null : $"Also changes {Count(sharing.Count).ToLowerInvariant()} with the same model:\n" + Names(sharing, 12, "\n");

    private static string Count(int count) => count == 1 ? "One other item" : $"{count} other items";

    private static string Names(IReadOnlyList<GameItem> items, int max, string separator = ", ")
    {
        var names = items.Take(max).Select(i => $"{i.Name} ({i.ModelIdDisplay})");
        var more = items.Count > max ? $"{separator}and {items.Count - max} more" : string.Empty;
        return string.Join(separator, names) + more;
    }
}
