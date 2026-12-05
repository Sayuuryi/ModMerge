using System;
using System.Linq;
using System.Numerics;
using ModMerge.Session;
using ModMerge.Windows.Ui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace ModMerge.Windows;

/// <summary>
/// Packs many mods into one: installed mods on the left, the bundle's categories on the right.
/// State lives in <see cref="BundleSession"/>; this window only lays it out.
/// </summary>
public sealed class BundleWindow : LinkUi.ToolWindow, IDisposable
{
    private readonly BundleSession _bundle;
    private readonly ConverterSession _session;

    private string _filter = string.Empty;
    private int _target;

    public BundleWindow(Plugin plugin) : base("Bundle mods###MMBundle", ImGuiWindowFlags.NoCollapse)
    {
        _bundle = plugin.Bundle;
        _session = plugin.Session;
        Size = new Vector2(900, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 400),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    public override void OnOpen() => _session.EnsureInitialized();

    protected override void DrawContent()
    {
        var draft = _bundle.Draft;
        Widgets.MutedWrapped("Put many mods into one. Each mod becomes an option in a category: \"Pick any\" categories " +
                             "are checkboxes, \"Pick one\" categories are a list with \"Nothing\". The mods themselves are not changed.");
        ImGui.Spacing();

        Widgets.BeginAutoCard("##BundleOutput");
        try { DrawOutput(draft); }
        finally { Widgets.EndAutoCard(); }
        ImGui.Spacing();

        var height = ImGui.GetContentRegionAvail().Y;
        var left = Math.Max(240f * Theme.Scale, ImGui.GetContentRegionAvail().X * 0.35f);
        using (var child = ImRaii.Child("##BundleMods", new Vector2(left, height), true))
            if (child.Success) DrawInstalled(draft);
        ImGui.SameLine();
        using (var child = ImRaii.Child("##BundleLayout", new Vector2(-1, height), true))
            if (child.Success) DrawLayout(draft);
    }

    // ── Name, options and the create button ─────────────────────────────────

    private void DrawOutput(BundleDraft draft)
    {
        var name = draft.Name;
        ImGui.TextUnformatted("Bundle name");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(260f * Theme.Scale);
        if (ImGui.InputText("##BundleName", ref name, 256))
            draft.Name = name;
        if (ImGui.IsItemDeactivatedAfterEdit()) _bundle.Save();

        ImGui.SameLine();
        var reason = _bundle.CreateBlockReason;
        var label = _bundle.IsUpdate ? "Update bundle##CreateBundle" : "Create bundle##CreateBundle";
        if (Widgets.Button(label, reason, new Vector2(150f * Theme.Scale, 0), primary: reason == null))
            _bundle.Create();
        if (_bundle.IsUpdate)
        {
            ImGui.SameLine();
            Widgets.Muted("(rebuilds the existing bundle)");
        }

        Checkbox("Number the options (001, 002...)", draft.Numbered, v => draft.Numbered = v, null);
        ImGui.SameLine();
        Checkbox("Use my current settings", draft.UseCurrentSettings, v => draft.UseCurrentSettings = v,
            "Each mod is bundled with the options you have set for it in Penumbra's current collection. " +
            "Off: with the mod's default options.");
        ImGui.SameLine();
        Checkbox("Switch in collection", draft.SwitchInCollection, v => draft.SwitchInCollection = v,
            "After creating, enable the bundle with the mods that were on, and turn those mods off.");

        if (_session.IsBusy && _session.Runner.CurrentLabel == "Bundling")
        {
            Widgets.Spinner(Theme.Accent);
            ImGui.SameLine();
            ImGui.TextUnformatted($"Bundling {_session.Runner.Elapsed.TotalSeconds:0}s");
        }
        else if (_bundle.Status.Length > 0)
            Widgets.ColoredWrapped(_bundle.StatusIsError ? Theme.Danger : Theme.Success, _bundle.Status);
        else if (reason != null)
            Widgets.MutedWrapped(reason);
    }

    private void Checkbox(string label, bool value, Action<bool> set, string? tooltip)
    {
        if (ImGui.Checkbox(label, ref value))
        {
            set(value);
            _bundle.Save();
        }
        if (tooltip != null) Widgets.Tooltip(tooltip);
    }

    // ── Installed mods ──────────────────────────────────────────────────────

    private void DrawInstalled(BundleDraft draft)
    {
        Widgets.SectionTitle("Installed mods", FontAwesomeIcon.List);

        if (draft.Categories.Count > 0)
        {
            _target = Math.Clamp(_target, 0, draft.Categories.Count - 1);
            ImGui.TextUnformatted("Add to");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            using (var combo = ImRaii.Combo("##AddTo", CategoryName(draft.Categories[_target], _target)))
                if (combo.Success)
                    for (var i = 0; i < draft.Categories.Count; i++)
                        if (ImGui.Selectable($"{CategoryName(draft.Categories[i], i)}##to{i}", i == _target))
                            _target = i;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##BundleFilter", "Filter", ref _filter, 128);
        Widgets.Muted("Click a mod to add it.");

        var text = _filter;
        var mods = _session.Mods
            .Where(m => text.Length == 0 || m.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        using var list = ImRaii.Child("##InstalledList", new Vector2(-1, -1));
        if (!list.Success) return;
        Widgets.Clipped(mods.Count, ImGui.GetTextLineHeightWithSpacing(), i =>
        {
            var mod = mods[i];
            var added = _bundle.Contains(mod.Directory);
            if (ImGui.Selectable($"{(added ? "✓ " : string.Empty)}{mod.Name}##add{mod.Directory}", false,
                    added ? ImGuiSelectableFlags.Disabled : ImGuiSelectableFlags.None))
                _bundle.Add(mod, _target);
        });
    }

    private static string CategoryName(BundleDraftCategory category, int index)
        => category.Name.Trim().Length > 0 ? category.Name : $"Category {index + 1}";

    // ── Categories and their mods ───────────────────────────────────────────

    private void DrawLayout(BundleDraft draft)
    {
        Widgets.SectionTitle($"Bundle ({_bundle.Count} mods)", FontAwesomeIcon.LayerGroup);

        for (var c = 0; c < draft.Categories.Count; c++)
        {
            var category = draft.Categories[c];
            using var id = ImRaii.PushId($"cat{c}");
            ImGui.Separator();

            var name = category.Name;
            ImGui.SetNextItemWidth(220f * Theme.Scale);
            if (ImGui.InputTextWithHint("##CatName", "Category name", ref name, 128))
                category.Name = name;
            if (ImGui.IsItemDeactivatedAfterEdit()) _bundle.Save();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110f * Theme.Scale);
            var type = category.PickOne ? 1 : 0;
            if (ImGui.Combo("##CatType", ref type, "Pick any\0Pick one\0"))
            {
                category.PickOne = type == 1;
                _bundle.Save();
            }
            ImGui.SameLine();
            if (Widgets.IconButton("##CatUp", FontAwesomeIcon.ArrowUp, "Move the category up", c == 0 ? "Already first." : null))
                _bundle.Move(draft.Categories, c, -1);
            ImGui.SameLine();
            if (Widgets.IconButton("##CatDown", FontAwesomeIcon.ArrowDown, "Move the category down",
                    c == draft.Categories.Count - 1 ? "Already last." : null))
                _bundle.Move(draft.Categories, c, 1);
            ImGui.SameLine();
            if (Widgets.IconButton("##CatDelete", FontAwesomeIcon.Trash, "Remove the category and its mods from the bundle",
                    ImGui.GetIO().KeyCtrl ? null : "Hold Ctrl to remove the category."))
            {
                _bundle.RemoveCategory(c);
                return;
            }

            if (category.Mods.Count == 0)
                Widgets.Muted("    Empty: choose it under \"Add to\" and click mods on the left.");
            for (var m = 0; m < category.Mods.Count; m++)
                if (!DrawMod(draft, category, m))
                    return;
        }

        ImGui.Separator();
        if (Widgets.IconTextButton(FontAwesomeIcon.Plus, "New category"))
        {
            _bundle.AddCategory();
            _target = draft.Categories.Count - 1;
        }
        if (_bundle.Count > 0)
        {
            ImGui.SameLine();
            if (Widgets.IconTextButton(FontAwesomeIcon.Eraser, "Start over", ImGui.GetIO().KeyCtrl ? null : "Hold Ctrl to clear the whole layout."))
                _bundle.Clear();
        }
    }

    /// <summary>One mod row. Returns false when the layout changed and drawing should stop this frame.</summary>
    private bool DrawMod(BundleDraft draft, BundleDraftCategory category, int index)
    {
        var mod = category.Mods[index];
        using var id = ImRaii.PushId($"mod{index}");

        ImGui.Dummy(new Vector2(12f * Theme.Scale, 0));
        ImGui.SameLine();
        if (Widgets.IconButton("##Up", FontAwesomeIcon.ArrowUp, "Move up", index == 0 ? "Already first." : null))
        {
            _bundle.Move(category.Mods, index, -1);
            return false;
        }
        ImGui.SameLine();
        if (Widgets.IconButton("##Down", FontAwesomeIcon.ArrowDown, "Move down", index == category.Mods.Count - 1 ? "Already last." : null))
        {
            _bundle.Move(category.Mods, index, 1);
            return false;
        }
        ImGui.SameLine();
        if (Widgets.IconButton("##Remove", FontAwesomeIcon.Times, "Remove from the bundle"))
        {
            _bundle.Remove(category, index);
            return false;
        }

        if (draft.Categories.Count > 1)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(ImGui.GetFrameHeight());
            using var combo = ImRaii.Combo("##MoveTo", string.Empty, ImGuiComboFlags.NoPreview);
            if (combo.Success)
            {
                Widgets.Muted("Move to");
                foreach (var other in draft.Categories.Where(o => o != category))
                    if (ImGui.Selectable($"{CategoryName(other, draft.Categories.IndexOf(other))}##move{draft.Categories.IndexOf(other)}"))
                    {
                        _bundle.MoveTo(category, index, other);
                        return false;
                    }
            }
        }

        ImGui.SameLine();
        var name = mod.Name;
        ImGui.SetNextItemWidth(-1);
        if (draft.Numbered)
        {
            var number = _bundle.OptionName(category, mod)[..3];
            ImGui.TextUnformatted(number);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
        }
        if (ImGui.InputText("##ModName", ref name, 256))
            mod.Name = name;
        if (ImGui.IsItemDeactivatedAfterEdit()) _bundle.Save();
        Widgets.Tooltip($"Option name in the bundle. Folder: {mod.Directory}");
        return true;
    }
}
