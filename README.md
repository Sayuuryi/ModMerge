# Mod Merge

Dalamud plugin for Penumbra mods.

## Mods that need another mod

Many mods (EXQB, Rue, upscales) say "requires the original mod for textures", so you end up with two mods for one outfit.
Select the mod in the plugin and the **Needs another mod** line shows up under its name:

1. The plugin looks through your installed mods and lists the ones that change the same items first. If the mod's description says it needs another mod, the best match is picked for you.
2. Click **Merge into one mod**. A new mod is created with both: this mod wins where both change the same file, the original fills in the rest (textures, materials, its options).
3. With **Switch in collection** on, the merged mod is enabled and the two old ones are disabled in your current Penumbra collection.
4. The merged mod opens right away, so you can move the outfit to another item.

The two old mods are not changed.

## Other features

- Convert gear, facewear, hair, face, tail, Viera ears and skin to other items, slots and races.
- Swap and retarget idle and emote animations.
- Merge any two modpacks into one (Merge modpacks button).
- Preview every change and revert conversions from the History tab.

## Install

Add this custom repository in Dalamud settings (Experimental tab):

```
https://raw.githubusercontent.com/Sayuuryi/ModMerge/main/repo.json
```

Then install **Mod Merge** and open it with `/modmerge` (settings: `/modmergeconfig`).

## License

AGPL-3.0, see [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
