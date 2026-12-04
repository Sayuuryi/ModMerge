# Mod Merge

Dalamud plugin for Penumbra mods that say "requires the original mod for textures".

- Pick the mod you want (for example an EXQB or body conversion) and the original mod it depends on.
- The plugin creates one new Penumbra mod with both. Anything the add-on changes wins; the original only fills in the rest (textures, materials, other pieces, its color options).
- Optionally move a piece of gear onto another item of the same slot. The model and one material set are moved, and IMC/EQDP entries are added so the new item shows every part and uses the right race model.

The two source mods are not changed.

## Install

Add this custom repository in Dalamud settings (Experimental tab):

```
https://raw.githubusercontent.com/Sayuuryi/ModMerge/main/repo.json
```

Then install "Mod Merge" and open it with `/modmerge`.

## Limits

- Gear only (head, body, hands, legs, feet). No accessories, hair or animations.
- A swap stays in the same slot.
