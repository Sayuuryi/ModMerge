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

## Bundle many mods into one

The **Bundle mods** button opens a window to pack any number of mods into a single Penumbra mod, like the big community collections:

- Make categories and choose for each one: **Pick any** (checkboxes) or **Pick one** (a list that starts with "Nothing").
- Click mods on the left to add them, then reorder, rename or move them between categories.
- Options are numbered 001, 002... if you want.
- Each mod is packed with the options you have set for it in Penumbra right now, or with its defaults.
- With **Switch in collection** on, the bundle is enabled with the mods that were on, and those mods are turned off.
- The layout is saved, so you can add more mods later and click **Update bundle**.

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
