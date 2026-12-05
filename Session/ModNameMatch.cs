using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModMerge.Session;

/// <summary>
/// Matches mods by name with body and format tags left out, so "Aqua Bandeau RueXB" finds
/// "Aqua Bandeau" and "LM's Xhmas Girl EXQB" finds "[Lao~Meo] Xhmas Girl".
/// </summary>
public static class ModNameMatch
{
    /// <summary>Similarity from which a mod is picked on its own.</summary>
    public const double AutoPick = 0.6;

    private static readonly HashSet<string> Tags = new(StringComparer.OrdinalIgnoreCase)
    {
        "rue", "ruexb", "exqb", "exqbrd", "qb", "bibo", "tbse", "yab", "eve", "gen", "gen2", "gen3", "rd", "rt", "tl",
        "mega", "dayum", "ultra", "lavabod", "otopop", "sz", "bpj", "upscale", "upscaled", "upscaling", "body",
        "conversion", "converted", "convert", "port", "edit", "fix", "fixed", "sfw", "nsfw", "the", "and", "for",
        "by", "of", "mod", "mods", "female", "male", "hq", "remake", "update", "updated", "new", "version", "ver",
        "addon", "add", "on", "original", "base", "textures", "texture", "requires", "needs",
    };

    private static readonly Regex Bracketed = new(@"\[[^\]]*\]|\([^)]*\)|\{[^}]*\}");
    private static readonly Regex NonWord = new("[^a-z0-9]+");
    private static readonly Regex Number = new(@"^v?\d+$");

    private static HashSet<string> Words(string name)
        => NonWord.Split(name.ToLowerInvariant())
            .Where(w => w.Length >= 2 && !Tags.Contains(w) && !Number.IsMatch(w))
            .ToHashSet();

    private static double Dice(HashSet<string> a, HashSet<string> b)
        => a.Count == 0 || b.Count == 0 ? 0 : 2.0 * a.Intersect(b).Count() / (a.Count + b.Count);

    /// <summary>0 to 1: how much the two names agree once tags are left out, with and without bracketed parts.</summary>
    public static double Similarity(string a, string b)
        => Math.Max(Dice(Words(a), Words(b)), Dice(Words(Bracketed.Replace(a, " ")), Words(Bracketed.Replace(b, " "))));

    /// <summary>The installed mod whose name best matches <paramref name="name"/>, if it matches well enough.</summary>
    public static ModEntry? Best(string name, string directory, IEnumerable<ModEntry> mods)
        => mods.Where(m => !ConverterSession.SamePath(m.Directory, directory))
            .Select(m => (Mod: m, Score: Similarity(name, m.Name)))
            .Where(m => m.Score >= AutoPick)
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Mod.Name.Length) // "Aqua Bandeau" before "Aqua Bandeau EXQB"
            .Select(m => m.Mod)
            .FirstOrDefault();
}
