using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace ModMerge;

public sealed class MainWindow : Window
{
    private sealed record GameItem(string Name, int Set, int Variant);

    private readonly Penumbra penumbra;
    private Dictionary<string, string> mods = [];
    private string? addon, original;
    private string addonFilter = "", originalFilter = "";
    private List<GearRoot> gear = [];
    private int gearIdx, folderIdx;
    private string itemFilter = "";
    private readonly Dictionary<Slot, List<GameItem>> itemCache = [];
    private readonly List<Swap> swaps = [];
    private string newName = "";
    private string status = "";
    private bool busy;

    public MainWindow(Penumbra penumbra) : base("Mod Merge###ModMerge")
    {
        this.penumbra = penumbra;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 420), MaximumSize = new Vector2(4000, 4000) };
    }

    public override void OnOpen() => mods = penumbra.Mods();

    public override void Draw()
    {
        var root = penumbra.ModDirectory();
        if (string.IsNullOrEmpty(root))
        {
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "Penumbra is not available.");
            return;
        }
        if (ImGui.Button("Refresh mod list"))
            mods = penumbra.Mods();

        ImGui.Separator();
        ImGui.TextUnformatted("1. The mod you want (e.g. the EXQB / body conversion)");
        if (ModPicker("##addon", ref addon, ref addonFilter))
            OnModsChanged(root);
        ImGui.TextUnformatted("2. The original mod it needs for textures (optional)");
        if (ModPicker("##original", ref original, ref originalFilter))
            OnModsChanged(root);

        ImGui.Separator();
        DrawSwaps();

        ImGui.Separator();
        ImGui.TextUnformatted("Name of the new mod");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##name", ref newName, 256);

        using (ImRaii.Disabled(busy || addon == null || string.IsNullOrWhiteSpace(newName)))
            if (ImGui.Button(original != null ? "Merge into a new mod" : "Create new mod"))
                Create(root);
        if (status.Length > 0)
            ImGui.TextWrapped(status);
    }

    /// <summary>Combo with a search box. Returns true when the selection changed.</summary>
    private bool ModPicker(string id, ref string? selected, ref string filter)
    {
        var changed = false;
        ImGui.SetNextItemWidth(-1);
        var preview = selected != null && mods.TryGetValue(selected, out var n) ? n : "(none)";
        if (ImGui.BeginCombo(id, preview, ImGuiComboFlags.HeightLarge))
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.InputTextWithHint("##filter", "Search...", ref filter, 128);
            if (ImGui.Selectable("(none)", selected == null))
            {
                selected = null;
                changed = true;
            }
            foreach (var (dir, name) in mods.OrderBy(m => m.Value))
            {
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ImGui.Selectable($"{name}##{dir}", dir == selected))
                {
                    selected = dir;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    private void OnModsChanged(string root)
    {
        swaps.Clear();
        gear = [];
        gearIdx = folderIdx = 0;
        if (addon == null)
            return;
        newName = mods.GetValueOrDefault(addon, addon) + (original != null ? " (merged)" : " (swapped)");
        try
        {
            var paths = Mod.Load(Path.Combine(root, addon)).GamePaths();
            if (original != null)
                paths = paths.Concat(Mod.Load(Path.Combine(root, original)).GamePaths());
            gear = ModBuilder.DetectGear(paths);
            status = "";
        }
        catch (Exception e)
        {
            status = "Could not read the mod: " + e.Message;
        }
    }

    private void DrawSwaps()
    {
        ImGui.TextUnformatted("3. Swap gear to another item (optional)");
        if (gear.Count == 0)
        {
            ImGui.TextDisabled("No gear models found in the selected mods.");
            return;
        }

        string Label(GearRoot g) => $"{g.Slot} e{g.Set:D4}";
        gearIdx = Math.Clamp(gearIdx, 0, gear.Count - 1);
        var cur = gear[gearIdx];
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Gear in the mod", Label(cur)))
        {
            for (var i = 0; i < gear.Count; i++)
                if (ImGui.Selectable($"{Label(gear[i])}##{i}", i == gearIdx))
                {
                    gearIdx = i;
                    folderIdx = 0;
                }
            ImGui.EndCombo();
        }

        if (cur.MaterialFolders.Count > 1)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120);
            folderIdx = Math.Clamp(folderIdx, 0, cur.MaterialFolders.Count - 1);
            if (ImGui.BeginCombo("Material set", $"v{cur.MaterialFolders[folderIdx]:D4}"))
            {
                for (var i = 0; i < cur.MaterialFolders.Count; i++)
                    if (ImGui.Selectable($"v{cur.MaterialFolders[i]:D4}", i == folderIdx))
                        folderIdx = i;
                ImGui.EndCombo();
            }
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##item", $"Search a {cur.Slot} item to put it on...", ref itemFilter, 128);
        if (itemFilter.Length >= 2 && ImGui.BeginChild("##items", new Vector2(-1, 120), true))
        {
            foreach (var item in Items(cur.Slot).Where(i => i.Name.Contains(itemFilter, StringComparison.OrdinalIgnoreCase)).Take(100))
                if (ImGui.Selectable($"{item.Name}  ({item.Set}-{item.Variant})##{item.Set}-{item.Variant}-{item.Name}"))
                    AddSwap(cur, item);
            ImGui.EndChild();
        }

        for (var i = 0; i < swaps.Count; i++)
        {
            if (ImGui.SmallButton($"X##swap{i}"))
            {
                swaps.RemoveAt(i);
                break;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(swaps[i].Label);
        }
    }

    private void AddSwap(GearRoot g, GameItem item)
    {
        var imc = ReadImc(item.Set, g.Slot, item.Variant);
        var folder = g.MaterialFolders.Count > 0 ? g.MaterialFolders[Math.Clamp(folderIdx, 0, g.MaterialFolders.Count - 1)] : 1;
        swaps.RemoveAll(s => s.SrcSet == g.Set && s.Slot == g.Slot);
        swaps.Add(new Swap
        {
            SrcSet = g.Set,
            Slot = g.Slot,
            SrcFolder = folder,
            TgtSet = item.Set,
            TgtVariant = item.Variant,
            TgtMaterial = imc?["MaterialId"]?.ToObject<int>() is > 0 and var m ? m : Math.Max(item.Variant, 1),
            TgtImc = imc,
            Label = $"{g.Slot} e{g.Set:D4} (v{folder:D4}) -> {item.Name} ({item.Set}-{item.Variant})",
        });
        itemFilter = "";
    }

    private static JObject? ReadImc(int set, Slot slot, int variant)
    {
        try
        {
            var file = Plugin.Data.GetFile<ImcFile>($"chara/equipment/e{set:D4}/e{set:D4}.imc");
            if (file == null)
                return null;
            var part = file.GetPart((int)slot);
            var v = variant == 0 ? part.DefaultVariant : part.Variants[variant - 1];
            return new JObject
            {
                ["MaterialId"] = v.MaterialId,
                ["DecalId"] = v.DecalId,
                ["VfxId"] = v.VfxId,
                ["MaterialAnimationId"] = v.MaterialAnimationId,
                ["AttributeMask"] = v.AttributeMask,
                ["SoundId"] = v.SoundId,
            };
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, $"Could not read IMC for e{set:D4}");
            return null;
        }
    }

    private List<GameItem> Items(Slot slot)
    {
        if (itemCache.TryGetValue(slot, out var list))
            return list;
        list = [];
        foreach (var it in Plugin.Data.GetExcelSheet<Item>())
        {
            if (it.ModelMain == 0 || !it.EquipSlotCategory.IsValid)
                continue;
            var cat = it.EquipSlotCategory.Value;
            var fits = slot switch
            {
                Slot.Head => cat.Head == 1,
                Slot.Body => cat.Body == 1,
                Slot.Hands => cat.Gloves == 1,
                Slot.Legs => cat.Legs == 1,
                _ => cat.Feet == 1,
            };
            var name = it.Name.ExtractText();
            if (fits && name.Length > 0)
                list.Add(new GameItem(name, (int)(it.ModelMain & 0xFFFF), (int)((it.ModelMain >> 16) & 0xFF)));
        }
        list = list.DistinctBy(i => (i.Name, i.Set, i.Variant)).OrderBy(i => i.Name).ToList();
        itemCache[slot] = list;
        return list;
    }

    private void Create(string root)
    {
        busy = true;
        status = "Working...";
        var (a, o, n, s) = (Path.Combine(root, addon!), original != null ? Path.Combine(root, original) : null, newName, swaps.ToList());
        Task.Run(() =>
        {
            try
            {
                var folder = ModBuilder.Build(root, a, o, n, s, msg => status = msg);
                var ec = penumbra.AddMod(folder);
                status = ec == 0
                    ? $"Done! \"{n}\" was added to Penumbra. Enable it in your collection (and disable the two old mods)."
                    : $"Mod created in {Path.Combine(root, folder)}, but Penumbra returned error {ec} when adding it. Try reloading mods in Penumbra.";
                mods = penumbra.Mods();
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e, "Merge failed");
                status = "Failed: " + e.Message;
            }
            finally
            {
                busy = false;
            }
        });
    }
}
