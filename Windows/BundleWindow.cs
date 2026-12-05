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
/// Packs many mods into one: installed mods on the left, the bundle on the right drawn the way
/// Penumbra shows a mod's options. Mods and categories are dragged into place, renamed with a
/// double click, and switched on by default with the circle in front of them.
/// State lives in <see cref="BundleSession"/>; this window only lays it out.
/// </summary>
public sealed class BundleWindow : LinkUi.ToolWindow, IDisposable
{
    private const string Payload = "MM_BUNDLE";
    private const string DescriptionPopup = "Edit description##BundleDescription";

    private readonly BundleSession _bundle;
    private readonly ConverterSession _session;

    private string _filter = string.Empty;
    private int _target;

    /// <summary>What is being dragged: an installed mod, a bundled mod or a category.</summary>
    private (ModEntry? Installed, BundleDraftMod? Mod, BundleDraftCategory? Category)? _drag;

    /// <summary>A change asked for while drawing, applied once the list is drawn.</summary>
    private Action? _pending;

    private object? _renaming;
    private string _renameText = string.Empty;
    private bool _focusRename;

    private object? _describing;
    private string _descriptionText = string.Empty;
    private bool _openDescription;

    public BundleWindow(Plugin plugin) : base("Bundle mods###MMBundle", ImGuiWindowFlags.NoCollapse)
    {
        _bundle = plugin.Bundle;
        _session = plugin.Session;
        Size = new Vector2(960, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    public override void OnOpen() => _session.EnsureInitialized();

    protected override void DrawContent()
    {
        var draft = _bundle.Draft;
        Widgets.BeginAutoCard("##BundleOutput");
        try { DrawOutput(draft); }
        finally { Widgets.EndAutoCard(); }
        ImGui.Spacing();

        var height = ImGui.GetContentRegionAvail().Y;
        var left = Math.Clamp(ImGui.GetContentRegionAvail().X * 0.32f, 220f * Theme.Scale, 380f * Theme.Scale);
        using (var child = ImRaii.Child("##BundleMods", new Vector2(left, height), true))
            if (child.Success) DrawInstalled(draft);
        ImGui.SameLine();
        using (var child = ImRaii.Child("##BundleLayout", new Vector2(-1, height), true))
            if (child.Success) DrawLayout(draft);

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.GetDragDropPayload().IsNull) _drag = null;
        DrawDescriptionPopup();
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
        Widgets.MutedWrapped("Drag a mod into the bundle, or click it to add it to:");

        if (draft.Categories.Count > 0)
        {
            _target = Math.Clamp(_target, 0, draft.Categories.Count - 1);
            ImGui.SetNextItemWidth(-1);
            using (var combo = ImRaii.Combo("##AddTo", CategoryName(draft.Categories[_target], _target)))
                if (combo.Success)
                    for (var i = 0; i < draft.Categories.Count; i++)
                        if (ImGui.Selectable($"{CategoryName(draft.Categories[i], i)}##to{i}", i == _target))
                            _target = i;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##BundleFilter", "Filter", ref _filter, 128);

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
            if (!added && ImGui.BeginDragDropSource())
            {
                _drag = (mod, null, null);
                ImGui.SetDragDropPayload(Payload, ReadOnlySpan<byte>.Empty, ImGuiCond.None);
                ImGui.TextUnformatted(mod.Name);
                ImGui.EndDragDropSource();
            }
        });
    }

    private static string CategoryName(BundleDraftCategory category, int index)
        => category.Name.Trim().Length > 0 ? category.Name : $"Category {index + 1}";

    // ── The bundle, drawn like Penumbra's option list ───────────────────────

    private static uint Col(Vector4 colour) => ImGui.GetColorU32(colour);
    private static Vector4 Line => Theme.Accent.WithAlpha(0.75f);

    private void DrawLayout(BundleDraft draft)
    {
        Widgets.SectionTitle($"Bundle ({_bundle.Count} mods)", FontAwesomeIcon.LayerGroup);
        Widgets.Muted("Drag to reorder · double-click to rename · right-click for more · circle = on by default");
        ImGui.Spacing();

        for (var c = 0; c < draft.Categories.Count; c++)
        {
            using var id = ImRaii.PushId($"cat{c}");
            DrawCategory(draft, draft.Categories[c], c);
            ImGui.Spacing();
        }

        // Dropping a mod here starts a new category with it; a category goes to the end.
        if (Widgets.IconTextButton(FontAwesomeIcon.Plus, "New category"))
        {
            _bundle.AddCategory();
            _target = draft.Categories.Count - 1;
        }
        Widgets.Tooltip("Drop a mod here to put it in a new category.");
        DropTarget(() => Drop(null, draft.Categories.Count, newCategory: true));

        if (_bundle.Count > 0)
        {
            ImGui.SameLine();
            if (Widgets.IconTextButton(FontAwesomeIcon.Eraser, "Start over", ImGui.GetIO().KeyCtrl ? null : "Hold Ctrl to clear the whole layout."))
                _bundle.Clear();
        }

        _pending?.Invoke();
        _pending = null;
    }

    private void DrawCategory(BundleDraft draft, BundleDraftCategory category, int index)
    {
        var dl = ImGui.GetWindowDrawList();
        var h = ImGui.GetFrameHeight();
        var origin = ImGui.GetCursorScreenPos();
        var lead = 10f * Theme.Scale;

        // Header: a pill with the arrow, the name and an "i" when it has a description.
        var arrow = category.Collapsed ? FontAwesomeIcon.CaretRight : FontAwesomeIcon.CaretDown;
        var name = CategoryName(category, index);
        var nameWidth = ImGui.CalcTextSize(name).X;
        var iconWidth = IconWidth(arrow);
        var infoWidth = category.Description.Length > 0 ? IconWidth(FontAwesomeIcon.InfoCircle) + 8f * Theme.Scale : 0;
        var pillWidth = Math.Max(nameWidth + iconWidth + infoWidth + 30f * Theme.Scale, 140f * Theme.Scale);
        var pillMin = origin + new Vector2(lead, 0);

        ImGui.SetCursorScreenPos(pillMin);
        if (ReferenceEquals(_renaming, category))
            DrawRename(pillWidth);
        else
        {
            // Collapses on release, so starting a drag does not fold the category.
            if (ImGui.InvisibleButton("##header", new Vector2(pillWidth, h)))
                _pending ??= () => { category.Collapsed = !category.Collapsed; _bundle.Save(); };
            var hovered = ImGui.IsItemHovered();
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                _pending = () => StartRename(category, category.Name);
            if (hovered && _drag == null && category.Description.Length > 0) Widgets.Tooltip(category.Description);
            DragSource(category, name);
            DropTarget(() => Drop(category, category.Mods.Count, header: true));
            CategoryMenu(draft, category);

            Pill(dl, pillMin, new Vector2(pillWidth, h), hovered);
            var textY = pillMin.Y + (h - ImGui.GetTextLineHeight()) / 2;
            IconAt(dl, arrow, new Vector2(pillMin.X + 10f * Theme.Scale, textY), Theme.Text);
            dl.AddText(new Vector2(pillMin.X + 16f * Theme.Scale + iconWidth, textY), Col(Theme.Text), name);
            if (infoWidth > 0)
                IconAt(dl, FontAwesomeIcon.InfoCircle, new Vector2(pillMin.X + pillWidth - infoWidth - 4f * Theme.Scale, textY), Theme.Muted);
        }

        // The line in from the left, like Penumbra's.
        dl.AddLine(new Vector2(origin.X, origin.Y + h / 2), new Vector2(pillMin.X, origin.Y + h / 2), Col(Line), 1.5f);

        if (category.PickOne) DrawDefaultPicker(dl, category, pillMin + new Vector2(pillWidth + 8f * Theme.Scale, 0), h);

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + h + ImGui.GetStyle().ItemSpacing.Y));

        if (category.Collapsed) return;

        if (category.Mods.Count == 0)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + lead + 24f * Theme.Scale);
            Widgets.Muted("Empty: drag mods here.");
            DropTarget(() => Drop(category, 0));
            return;
        }

        var lineX = pillMin.X + 12f * Theme.Scale;
        var lastY = origin.Y + h;
        for (var m = 0; m < category.Mods.Count; m++)
        {
            using var id = ImRaii.PushId($"mod{m}");
            lastY = DrawMod(dl, category, category.Mods[m], m, lineX);
        }
        dl.AddLine(new Vector2(lineX, origin.Y + h), new Vector2(lineX, lastY), Col(Line), 1.5f);
    }

    /// <summary>One mod: the circle that marks it on by default, its number and name. Returns its centre line.</summary>
    private float DrawMod(ImDrawListPtr dl, BundleDraftCategory category, BundleDraftMod mod, int index, float lineX)
    {
        var h = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        var y = start.Y + h / 2;
        var circleX = lineX + 18f * Theme.Scale;
        var radius = h * 0.36f;

        // The connector from the tree line.
        dl.AddLine(new Vector2(lineX, y), new Vector2(circleX - radius, y), Col(Line), 1.5f);

        // The circle: on by default.
        ImGui.SetCursorScreenPos(new Vector2(circleX - radius, start.Y));
        if (ImGui.InvisibleButton("##on", new Vector2(radius * 2, h)))
            _pending = () => _bundle.SetDefault(category, mod, !mod.DefaultOn);
        Widgets.Tooltip(category.PickOne ? "Chosen when the bundle is first enabled" : "On when the bundle is first enabled");
        var circleHovered = ImGui.IsItemHovered();
        dl.AddCircleFilled(new Vector2(circleX, y), radius, Col(new Vector4(0, 0, 0, 0.35f)));
        dl.AddCircle(new Vector2(circleX, y), radius, Col(circleHovered ? Theme.Accent : Theme.Muted), 0, 1.5f);
        if (mod.DefaultOn)
        {
            if (category.PickOne)
                dl.AddCircleFilled(new Vector2(circleX, y), radius * 0.5f, Col(Theme.Text));
            else
                IconAt(dl, FontAwesomeIcon.Check, new Vector2(circleX - IconWidth(FontAwesomeIcon.Check) / 2,
                    y - ImGui.GetTextLineHeight() / 2), Theme.Text);
        }

        // The label: drag it, drop on it, double-click to rename.
        var labelX = circleX + radius + 8f * Theme.Scale;
        ImGui.SetCursorScreenPos(new Vector2(labelX, start.Y));
        var width = Math.Max(ImGui.GetContentRegionAvail().X, 60f * Theme.Scale);
        var label = _bundle.OptionName(category, mod);
        if (ReferenceEquals(_renaming, mod))
            DrawRename(width);
        else
        {
            ImGui.InvisibleButton("##row", new Vector2(width, h));
            var hovered = ImGui.IsItemHovered();
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                _pending = () => StartRename(mod, mod.Name);
            if (hovered && _drag == null)
                Widgets.Tooltip(mod.Description.Length > 0 ? mod.Description : null, $"Folder: {mod.Directory}");
            DragSource(mod, label);
            DropTarget(() => Drop(category, index));
            ModMenu(category, mod, index);

            if (hovered)
                dl.AddRectFilled(new Vector2(labelX - 4f * Theme.Scale, start.Y), new Vector2(labelX + width, start.Y + h),
                    Col(Theme.Accent.WithAlpha(0.12f)), 4f * Theme.Scale);
            var textY = start.Y + (h - ImGui.GetTextLineHeight()) / 2;
            dl.AddText(new Vector2(labelX, textY), Col(Theme.Text), label);
            if (mod.Description.Length > 0)
                IconAt(dl, FontAwesomeIcon.InfoCircle, new Vector2(labelX + ImGui.CalcTextSize(label).X + 6f * Theme.Scale, textY), Theme.Muted);
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h + 2f * Theme.Scale));
        return y;
    }

    /// <summary>For a pick-one category: the "Nothing ▼" box, which chooses the default option.</summary>
    private void DrawDefaultPicker(ImDrawListPtr dl, BundleDraftCategory category, Vector2 at, float h)
    {
        var chosen = category.Mods.FirstOrDefault(m => m.DefaultOn);
        var text = chosen != null ? _bundle.OptionName(category, chosen) : "Nothing";
        var width = Math.Clamp(ImGui.CalcTextSize(text).X + 40f * Theme.Scale, 160f * Theme.Scale, 320f * Theme.Scale);
        ImGui.SetCursorScreenPos(at);
        if (ImGui.InvisibleButton("##default", new Vector2(width, h))) ImGui.OpenPopup("##defaultPopup", ImGuiPopupFlags.None);
        Widgets.Tooltip("What is chosen when the bundle is first enabled.");
        var hovered = ImGui.IsItemHovered();

        dl.AddRectFilled(at, at + new Vector2(width, h), Col(new Vector4(0, 0, 0, hovered ? 0.5f : 0.35f)), h / 2);
        dl.AddRect(at, at + new Vector2(width, h), Col(Line), h / 2, ImDrawFlags.None, 1.5f);
        dl.PushClipRect(at, at + new Vector2(width - 24f * Theme.Scale, h), true);
        dl.AddText(at + new Vector2(12f * Theme.Scale, (h - ImGui.GetTextLineHeight()) / 2), Col(Theme.Text), text);
        dl.PopClipRect();
        IconAt(dl, FontAwesomeIcon.CaretDown, at + new Vector2(width - 18f * Theme.Scale, (h - ImGui.GetTextLineHeight()) / 2), Theme.Text);

        using var popup = ImRaii.Popup("##defaultPopup");
        if (!popup.Success) return;
        if (ImGui.Selectable("Nothing", chosen == null)) _pending = () => _bundle.SetDefault(category, null, false);
        foreach (var mod in category.Mods)
            if (ImGui.Selectable($"{_bundle.OptionName(category, mod)}##def{category.Mods.IndexOf(mod)}", mod == chosen))
                _pending = () => _bundle.SetDefault(category, mod, true);
    }

    // ── Drag and drop ───────────────────────────────────────────────────────

    private void DragSource(object item, string label)
    {
        if (!ImGui.BeginDragDropSource()) return;
        _drag = item is BundleDraftCategory category ? (null, null, category) : (null, (BundleDraftMod)item, null);
        ImGui.SetDragDropPayload(Payload, ReadOnlySpan<byte>.Empty, ImGuiCond.None);
        ImGui.TextUnformatted(label);
        ImGui.EndDragDropSource();
    }

    /// <summary>Makes the last item a drop target, with a line above it while something is held over it.</summary>
    private void DropTarget(Action onDrop)
    {
        if (_drag == null || !ImGui.BeginDragDropTarget()) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, min.Y - 1), new Vector2(max.X, min.Y - 1), Col(Theme.Accent), 3f);
        if (!ImGui.AcceptDragDropPayload(Payload, ImGuiDragDropFlags.AcceptNoDrawDefaultRect).IsNull)
            _pending = onDrop;
        ImGui.EndDragDropTarget();
    }

    /// <summary>
    /// Something dropped before mod <paramref name="index"/> of <paramref name="category"/>; a
    /// category dropped on a mod or header goes before that category.
    /// </summary>
    private void Drop(BundleDraftCategory? category, int index, bool header = false, bool newCategory = false)
    {
        if (_drag is not { } drag) return;
        var draft = _bundle.Draft;

        if (drag.Category is { } moved)
        {
            _bundle.MoveCategory(moved, category != null ? draft.Categories.IndexOf(category) : draft.Categories.Count);
            return;
        }

        if (newCategory || category == null)
        {
            category = _bundle.AddCategory();
            index = 0;
        }
        else if (header)
            index = category.Mods.Count;

        if (drag.Installed is { } installed) _bundle.AddAt(installed, category, index);
        else if (drag.Mod is { } mod) _bundle.MoveMod(mod, category, index);
        _drag = null;
    }

    // ── Menus, renaming and descriptions ────────────────────────────────────

    private void CategoryMenu(BundleDraft draft, BundleDraftCategory category)
    {
        using var menu = ImRaii.ContextPopupItem("##categoryMenu");
        if (!menu.Success) return;
        if (ImGui.MenuItem("Rename")) _pending = () => StartRename(category, category.Name);
        if (ImGui.MenuItem("Edit description")) _pending = () => StartDescription(category, category.Description);
        if (ImGui.MenuItem("Pick any (checkboxes)", string.Empty, !category.PickOne)) _pending = () => _bundle.SetPickOne(category, false);
        if (ImGui.MenuItem("Pick one (list)", string.Empty, category.PickOne)) _pending = () => _bundle.SetPickOne(category, true);
        ImGui.Separator();
        if (ImGui.MenuItem(category.Mods.Count == 0 ? "Delete" : $"Delete with its {category.Mods.Count} mod(s)"))
            _pending = () => _bundle.RemoveCategory(draft.Categories.IndexOf(category));
    }

    private void ModMenu(BundleDraftCategory category, BundleDraftMod mod, int index)
    {
        using var menu = ImRaii.ContextPopupItem("##modMenu");
        if (!menu.Success) return;
        if (ImGui.MenuItem("Rename")) _pending = () => StartRename(mod, mod.Name);
        if (ImGui.MenuItem("Edit description")) _pending = () => StartDescription(mod, mod.Description);
        if (ImGui.MenuItem(category.PickOne ? "Chosen by default" : "On by default", string.Empty, mod.DefaultOn))
            _pending = () => _bundle.SetDefault(category, mod, !mod.DefaultOn);
        var others = _bundle.Draft.Categories.Where(c => c != category).ToList();
        if (others.Count > 0)
        {
            using var move = ImRaii.Menu("Move to");
            if (move.Success)
                foreach (var other in others)
                    if (ImGui.MenuItem($"{CategoryName(other, _bundle.Draft.Categories.IndexOf(other))}##move{_bundle.Draft.Categories.IndexOf(other)}"))
                        _pending = () => _bundle.MoveMod(mod, other, other.Mods.Count);
        }
        ImGui.Separator();
        if (ImGui.MenuItem("Remove from the bundle")) _pending = () => _bundle.Remove(category, index);
    }

    private void StartRename(object item, string text)
    {
        _renaming = item;
        _renameText = text;
        _focusRename = true;
    }

    private void DrawRename(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (_focusRename)
        {
            ImGui.SetKeyboardFocusHere();
            _focusRename = false;
        }
        var enter = ImGui.InputText("##rename", ref _renameText, 256, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _renaming = null;
            return;
        }
        if (!enter && !ImGui.IsItemDeactivated()) return;

        var text = _renameText.Trim();
        if (text.Length > 0)
        {
            if (_renaming is BundleDraftCategory category) category.Name = text;
            else if (_renaming is BundleDraftMod mod) mod.Name = text;
            _bundle.Save();
        }
        _renaming = null;
    }

    private void StartDescription(object item, string text)
    {
        _describing = item;
        _descriptionText = text;
        _openDescription = true;
    }

    private void DrawDescriptionPopup()
    {
        if (_openDescription)
        {
            ImGui.OpenPopup(DescriptionPopup, ImGuiPopupFlags.None);
            _openDescription = false;
        }

        using var popup = ImRaii.Popup(DescriptionPopup);
        if (!popup.Success) return;
        ImGui.TextUnformatted("Shown with the \"i\" next to it in Penumbra.");
        ImGui.InputTextMultiline("##description", ref _descriptionText, 2000, new Vector2(420f * Theme.Scale, 120f * Theme.Scale));
        if (ImGui.Button("Save"))
        {
            if (_describing is BundleDraftCategory category) category.Description = _descriptionText.Trim();
            else if (_describing is BundleDraftMod mod) mod.Description = _descriptionText.Trim();
            _bundle.Save();
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
    }

    // ── Drawing helpers ─────────────────────────────────────────────────────

    private static void Pill(ImDrawListPtr dl, Vector2 min, Vector2 size, bool hovered)
    {
        dl.AddRectFilled(min, min + size, Col(new Vector4(0, 0, 0, hovered ? 0.5f : 0.35f)), size.Y / 2);
        dl.AddRect(min, min + size, Col(Line), size.Y / 2, ImDrawFlags.None, 1.5f);
    }

    private static float IconWidth(FontAwesomeIcon icon)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            return ImGui.CalcTextSize(icon.ToIconString()).X;
    }

    private static void IconAt(ImDrawListPtr dl, FontAwesomeIcon icon, Vector2 at, Vector4 colour)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            dl.AddText(at, Col(colour), icon.ToIconString());
    }
}
