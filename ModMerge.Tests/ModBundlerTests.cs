using System.Text;
using System.Text.Json.Nodes;
using ModMerge.Core;

/// <summary>Packing many mods into one, each as an option.</summary>
internal static class ModBundlerTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("Bundling mods: each mod becomes one option with its chosen settings baked in", SettingsAreBaked),
        ("Bundling mods: pick-one categories start with Nothing, large pick-any ones are split", GroupShapes),
        ("Bundling mods: the written bundle loads and holds every file", WrittenBundleLoads),
        ("Bundling mods: options marked on by default and descriptions carry over", DefaultsAndDescriptions),
    ];

    private static void DefaultsAndDescriptions()
    {
        using var a = Outfit("A");
        using var b = Outfit("B");
        using var c = Outfit("C");
        var plan = ModBundler.Plan("Bundle", "me",
        [
            new BundleCategory("Any", false,
                [new BundleItem(a.Path, "A", null, DefaultOn: true), new BundleItem(b.Path, "B", null, "My note", DefaultOn: true)],
                "Group note"),
            new BundleCategory("One", true, [new BundleItem(c.Path, "C", null, DefaultOn: true)]),
        ]);

        var any = plan.Result.Groups[0];
        Assert.Equal(0b11, Json.GetInt(any.Node["DefaultSettings"], -1));
        Assert.Equal("Group note", Json.GetString(any.Node["Description"]));
        Assert.Equal("My note", Json.GetString(any.Options.ElementAt(1)["Description"]));
        Assert.Equal(1, Json.GetInt(plan.Result.Groups[1].Node["DefaultSettings"], -1)); // C, after Nothing
    }

    private const string Top = "chara/equipment/e0100/model/c0201e0100_top.mdl";
    private const string Tex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";

    /// <summary>A mod with a default model and a colour group of two textures.</summary>
    private static TempDir Outfit(string name)
    {
        var dir = new TempDir();
        dir.Json("meta.json", $$$"""
            {"FileVersion":4,"Name":"{{{name}}}","Author":"Someone",
             "DefaultData":{"Files":{"{{{Top}}}":"top.mdl"},"FileSwaps":{},"Manipulations":[]},
             "Groups":[{"Type":"Single","Name":"Colour","Priority":0,"DefaultSettings":0,"Options":[
               {"Name":"Red","Files":{"{{{Tex}}}":"red.tex"}},
               {"Name":"Blue","Files":{"{{{Tex}}}":"blue.tex"}}]}]}
            """);
        dir.File("top.mdl", [1]);
        dir.File("red.tex", [2]);
        dir.File("blue.tex", [3]);
        return dir;
    }

    private static void SettingsAreBaked()
    {
        using var a = Outfit("Outfit A");
        using var b = Outfit("Outfit B");
        var plan = ModBundler.Plan("Bundle", "me",
        [
            new BundleCategory("Outfits", false,
            [
                new BundleItem(a.Path, "001 Outfit A", null),
                new BundleItem(b.Path, "002 Outfit B", new Dictionary<string, IReadOnlyList<string>> { ["Colour"] = ["Blue"] }),
            ]),
        ]);

        var group = plan.Result.Groups.Single();
        Assert.Equal("Multi", group.Type);
        var options = group.Options.ToList();
        Assert.Equal(new[] { "001 Outfit A", "002 Outfit B" }, options.Select(o => Json.GetString(o["Name"])).ToArray());

        string Local(JsonObject option, string key) => Json.GetString(option["Files"]![key])!;
        Assert.Equal("mods\\001\\red.tex", Local(options[0], Tex));   // the mod's default colour
        Assert.Equal("mods\\002\\blue.tex", Local(options[1], Tex));  // the colour chosen in the settings
        Assert.Equal("mods\\002\\top.mdl", Local(options[1], Top));
        Assert.Equal(1, Json.GetInt(options[1]["Priority"], 0));       // a later mod wins an overlap
        Assert.Equal(("Outfits", "002 Outfit B"), plan.Placement[b.Path]);
    }

    private static void GroupShapes()
    {
        var dirs = Enumerable.Range(0, 34).Select(i => Outfit($"Mod {i}")).ToList();
        try
        {
            var plan = ModBundler.Plan("Bundle", "me",
            [
                new BundleCategory("Signboard", true, [new BundleItem(dirs[0].Path, "Board", null)]),
                new BundleCategory("Misc", false, dirs.Skip(1).Select(d => new BundleItem(d.Path, Path.GetFileName(d.Path), null)).ToList()),
            ]);

            var groups = plan.Result.Groups;
            Assert.Equal(new[] { "Signboard", "Misc", "Misc (2)" }, groups.Select(g => g.Name).ToArray());
            Assert.Equal("Single", groups[0].Type);
            Assert.Equal(new[] { ModBundler.NothingOption, "Board" }, groups[0].Options.Select(o => Json.GetString(o["Name"])).ToArray());
            Assert.Equal(32, groups[1].Options.Count());
            Assert.Equal(1, groups[2].Options.Count());
            Assert.True(plan.Notes.Any(n => n.Contains("split")), "the split is reported");
        }
        finally
        {
            foreach (var d in dirs) d.Dispose();
        }
    }

    private static void WrittenBundleLoads()
    {
        using var a = Outfit("Outfit A");
        using var output = new TempDir(create: false);
        var plan = ModBundler.Plan("Bundle", "me", [new BundleCategory("Outfits", false, [new BundleItem(a.Path, "A", null)])]);
        ModBundler.Write(plan, output.Path);

        var loaded = PenumbraMod.Load(output.Path);
        Assert.Equal("Bundle", loaded.Name);
        Assert.True(loaded.Meta["ModTags"]!.AsArray().Any(t => Json.GetString(t) == ModBundler.Tag), "the bundle is tagged");
        foreach (var (_, local) in loaded.Containers.SelectMany(c => c.FileEntries()))
            Assert.True(File.Exists(Path.Combine(output.Path, local.Replace('\\', Path.DirectorySeparatorChar))), $"{local} was copied");
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir(bool create = true)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "modmerge-bundle-" + Guid.NewGuid().ToString("N"));
            if (create) Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Json(string relative, string text) => File(relative, Encoding.UTF8.GetBytes(text));

        public void File(string relative, byte[] bytes)
        {
            var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { }
        }
    }
}
