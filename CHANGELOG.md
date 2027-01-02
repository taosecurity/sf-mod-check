# Changelog

## 0.44.0 (2027-01-02)

### What's new

The new command `version-patch` makes a patch from two versions of a mod, or from a plugin and the one that replaces it. **Nobody has tried a patch made by `version-patch` in the game yet.** Try it on a copy of a save first.

`check`, `find`, `conflict`, `patch`, `edit`, and `clean` now know the links of a placed actor to its pack-in. `check` reports such a link when it points to nothing.

`edit --make-partial` turns an override into a partial form, which sets only some fields. **Nobody has tried a record made this way in the game yet.** Try it on a copy of a save first.

`patch`, `conflict`, `find`, and `summary` now take a 0 that a partial form holds as a value that it sets.

`check` and `skips` take several plugins in one run. In one measured list of 8 plugins, `check` took 41 seconds, against 94 seconds for single runs.

A preview of `edit` now tells more of what the run would say.

### Example

Two versions of our own Astroneer Reloaded, 1.3.1 and 1.3.2. Not every line is shown, and `--data` is left out.

    > sf-mod-check version-patch 1.3.1\AstroneerReloaded.esm 1.3.2\AstroneerReloaded.esm --out AstroneerReloaded-patch.esm
    changed: QUST ParentQuest [00080D:AstroneerReloaded.esm]
    STAYS: FLST ShipPartsTrident [0008D8:AstroneerReloaded.esm]: the new version doesn't have it, and a patch can't take a record out
    STAYS: RSPJ SupplyChainResearchTrident [0008DE:AstroneerReloaded.esm]: the new version doesn't have it, and a patch can't take a record out
    RESULT: INCOMPLETE (1 record: 1 changed; the old version keeps 2 things named above; 4 proofs passed; AstroneerReloaded-patch.esm; 9.3 s)

### Added

- **The command `version-patch` writes a patch that holds what a new version of a plugin changes.** It loads after the old version, and both versions stay as they are.
- **The patch is kept only when four proofs pass on it.** One of them reads the old version with the patch and compares it with the new version.
- **The report names what a patch can't do.** An example is a record that only the old version has. The result is then `INCOMPLETE`.
- **`check` and `skips` take several plugins in one run.** `--plugins-from` names them in a text file, one on each line. One more `RESULT` line for all ends the run.
- **`find` shows a placed actor's links to its pack-in as `GNAM`, `HNAM`, and `JNAM`.** `find --refs` lists an actor that links to a record this way.
- **`edit --make-partial` makes an override of an interior cell, location, quest, or worldspace a partial form.** It refuses a change that no official partial form of that type makes.
- **`find` names the fields that each partial form of a record sets.** `conflict` does this for a record with a lost change. Both also name a field when the file can't tell whether the form sets it.

### Changed

- **`check` reports a placed actor's link to its pack-in that points to nothing.** It is a `links` ERROR, so a plugin that was OK in 0.43.0 can now FAIL.
- **`conflict` and `patch` name a lost change of such a link.** They don't merge it, and `patch` then ends with exit code 2.
- **A preview with `--as-overrides` and `--out` refuses a new plugin's name that the run would refuse.**
- **A 0, a false, or an empty value that a partial form holds now counts as set.** This is our assumption about the game. An empty list counts too.
- **`patch` leaves a record out when the file can't tell whether a partial form sets a field.** `conflict` gives such a copy the class `unclear` in conflicts.json.

### Fixed

- **`edit --drop-master` didn't give a placed actor's broken link to its pack-in the new number.** `clean` didn't either when it dropped a master.
- **`clean` left a deleted placed actor with links to a pack-in deleted when its numbers had to change.** It brings the actor back now.
- **`copy` of a placed actor with a broken link to its pack-in could end with `NOT KEPT`.**
- **A preview of `edit` with `--as-overrides` and `--set-light` or `--set-medium` didn't name the new plugin's type.**
- **A preview of `edit` didn't warn that a new file name loses the plugin's texts and archives.**
- **0.43.0's `patch` could write a location's second list of properties over the first.** This could happen when a partial form changed only the second.
- **Two fields of a partial NPC without its `ACBS` part couldn't be read.** Its flags and level are the earlier copy's.
- **A `recipe` could choose records by old packed data.** This could happen when a recipe wrote a file of the same name more than once. After one line's `--where` had looked inside packed data of more than 65,535 bytes in that file, a later line's `--where` still saw the data as it was then. The later line could leave out a record that fits, or change one that doesn't, and the recipe still ended with `KEPT`. If you made a plugin with such a recipe in 0.42.0 or 0.43.0, run the recipe again.

## 0.43.0 (2027-01-01)

### What's new

`check` has six new rules for faults of dialogue, quests, scripts, and scenes, and for old values that put back a game update's change. `release --profile creations` has one more rule. `conflict`, `patch`, and `triage` no longer take a missing text for an empty one. `copy --as-new` no longer writes a dialogue line with another topic's dialogue group.

The new command `skips` is for a mod that sets or skips the game's quest stages. It lists what those stages do and what the player misses.

`edit` can work a new value out from the old one, read a table that you changed in a spreadsheet, and take out every record that a filter chooses.

`copy --into` can now replace records, with `--overwrite`: when two plugins change the same record, one run writes a new copy of one of them with the other's version. `copy` also takes climates now.

`find` can compare every field of two records, and list why a plugin needs a master. `check` no longer calls a quest stage unset that the game's default scripts set. Two sets of flag names were one bit off and are corrected.

`new` starts a plugin with nothing in it, and `edit --new-record` makes simple records from nothing. Nobody has yet tried such a record in the game: look at it in the game before you share the mod. `edit` can also take the light flag off, set or clear the master flag, and change the author and the description.

### Example

Your mod, here called `MyMod.esm`, and the game change the same record, and you want the game's version in a new copy of your mod. Not every line is shown, and `--data` is left out.

    > sf-mod-check copy Starfield.esm --record COM_Event_Action_Arrival --into MyMod.esm --overwrite --out MyPatch.esm
    replaced AFFE COM_Event_Action_Arrival [00E382:Starfield.esm]: field that changed: ActorReactions
    from MyMod.esm: 1053 other records
    RESULT: KEPT (1 record copied, 1 of them in place of MyMod.esm's; 4 proofs passed; MyPatch.esm; 34.3 s)

### Added

- **`copy --into --overwrite` replaces records.** A record that you name and that the `--into` plugin changes too gets the version of the plugin you copy from, in a new file. The report names each replaced record and the fields that differ, and counts what stays under it. `--with-children` also replaces what both plugins hold under it.
- **`copy --overwrite` warns when records of the `--into` plugin name an alias, stage, phase, action, or rank that the new version doesn't have, or has for another part.** It doesn't look at numbers in scripts, at the rank in a `GetPerkRank` condition or a research project, or at another quest's alias in a collection alias.
- **The command `new` writes a new plugin with nothing in it:** full, light, or medium, with no records and no masters.
- **`edit --new-record` makes a message, form list, global, keyword, recipe, misc item, leveled item list, or material swap from nothing.**
- **`edit --clear-light` makes a light plugin a full one,** and dialogue lines keep their voice files.
- **`edit --set-esm` and `--clear-esm` set and clear the master flag, and bring the header's ONAM list up to date.** `--clear-esm` keeps the list, and nobody has tested for sf-mod-check how the game loads a plugin without the flag.
- **`edit --set-author` and `--set-description` change the texts in the plugin's header.** An empty text takes the old one out.
- **`edit --json` has new kinds of edit.** A `new-record` entry has `type` and `editorId`. The `record` of `clear-light`, `set-esm`, `clear-esm`, `set-author`, and `set-description` is null.
- **`find --compare --every-field` compares every field of two records of one type,** or of a plugin's copy and the winning one. Each value that differs is one line, and what couldn't be read is listed as not checked. `--json` has `compare.fields`, beside `compared`, `complete`, and `equal`.
- **`find --plugin <plugin> --needs <master>` lists why a plugin needs a master:** the records it overrides, each field that links to one, and apart from those the numbers that may be links. `--json` has `plugin` and `needs`.
- **`clean` names `find --needs` in its report when every master is still used,** and so does `edit --drop-master` when it refuses because of something that `--needs` lists.
- **`find` shows the name of a planet, a star, a material type, a movement type, a collision layer, and a reference group.**
- **The command `skips` lists what the quest stages that a mod sets or skips do.** It takes a plugin, a folder, or a release zip, and it changes nothing.
- **An answers file holds your reason for each effect of `skips`.** With `--strict`, exit code 1 means that a lasting effect has no answer.
- **`skips --like` compares the mod with a quest that does such a skip itself,** such as `MQ401`.
- **`skips` says what it couldn't read.** Its last line counts those things, also when every effect has an answer, and `--json` gives the number as `notReadCount`.
- **`check` reports a dialogue line whose dialogue group belongs to another topic.** The rule is `line-group`, an ERROR, so a plugin that was OK in 0.42.0 can now FAIL.
- **`check` warns when your copy of a game record puts back a value that a later update of the game changed.** The rule is `undoes-official`.
- **`check` warns about four faults of quests, scripts, and scenes.** `listens-after-end` is a script that keeps an event it no longer needs. `waits-for-alias` is a quest that starts with the game and needs an alias that may be empty. `never-completed` is a script that asks whether a quest is completed when nothing completes it. `scene-no-ending` is a scene with no ending for a value that a script sets.
- **`release` runs the six new rules of `check`.**
- **`release --profile creations` warns about a message that sends the player to the Papyrus log or the console,** a box or a notification. A message that says it is for PC passes. The rule is `console-log-text`.
- **`edit --set` can work a new value out from the old one,** as in `--set "Value*=1.25"`, with `--round`, `--min`, and `--max`.
- **`find --export` writes a table to a new file, and `edit --import-table` reads it back after changes.** `--export` writes the file itself, with every letter. A table that goes through a console with `--tsv` and `>` can lose letters.
- **`edit --remove-chosen` takes out every record that `--type` and `--where` choose,** navmeshes too. It doesn't take out the navmesh map.
- **`edit --fix-lists` also repairs leveled lists, containers, the items of NPCs, and the properties of scripts.** The plan of `check --fix-plan` uses it for them too.

### Changed

- **`--copy-field` of only the script, or only the fragments, of a quest, perk, terminal menu, or scene is refused when the two would not fit.**
- **The names of a scene actor's flags and of a key's flags are corrected.** A scene actor's 0x4 is `CanBeRemoved` (was `RunOnlyScenePackages`), 0x8 is `RunOnlyScenePackages` (was `NoCommandState`), and 0x10 is `NoCommandState` (had no name). A key's 0x1 is `AllowQuestItemCrafting` (was `NonInstancedKey`), and 0x2 is `NonInstancedKey` (had no name). **A saved `find --where` filter or a spec that uses one of these names now means another bit.** A number means the same as before. `edit` takes the two names of a key and `RunOnlyScenePackages` now; 0.42.0 refused them all. For `CanBeRemoved` and `NoCommandState` it still asks for the number.
- **`find --full` shows the key and value of each entry of a package's data and of a race's body slots,** also in `--json`.
- **A text that isn't in the plugin's string files shows in `find --full` as `(a text that isn't in the plugin's string files)`,** no longer as empty.
- **`check` prints no HINT line for a check that has only NOTEs.** A NOTE isn't a fault, so there is nothing to fix.
- **The note that packed data hasn't been tried in the game is gone.** Packed data that `edit` wrote passed a test in the game on 2026-12-29.
- **An archive that an INI lists under a network path isn't opened any more.** A `note` names it.
- **The RESULT line of `conflict` counts the plugins whose texts weren't compared apart from read problems.**
- **`copy --json` has `withoutGroup`.** It lists the new lines that got no dialogue group.
- **Each `copied` entry of `copy --json` has `replaces`, `changedFields`, `staysUnderIt`, and `namedByNumber`.**
- **The refusal of a record that the `--into` plugin holds now names `--overwrite`,** when it can replace that record.
- **`diff` and `find --full` no longer show a climate's phase length.** Starfield stores none.
- **A `fix-lists` edit in `--json` has the record's `type`, and an edit of a script has `property`.**
- **In the tables of `find --tsv`, a share has up to four decimals:** `24.6094%`, no longer `25%`. A share of nothing is `0%`, no longer an empty cell.
- **After `--rename-editorids` of an AVMD record that other AVMD records name, the WARNING gives the `edit` options that give them the new name,** when the names are made of letters, digits, and `_`.

### Fixed

- **`edit --set` could give a quest's stage, a perk's effect, or a menu's item another number and leave its script fragment with the old one.** It is refused now unless both change.
- **With `--as-overrides`, the count of texts was of the record before the change.**
- **`check` said that nothing sets a quest stage that one of the game's default scripts sets from its `StageToSet` property.** It follows that call now. It can also report a few more `quest-stage-missing` warnings, for stages that such a script sets on a quest that doesn't have them.
- **`find --full` didn't show the values of a package's data and of a race's body slots.**
- **`conflict`, `patch`, `triage`, and `find --versions` compared empty texts when a localized plugin's string files were missing.** They leave those texts out of the compare now, and they say so. `find --versions` can still list a text inside a larger value.
- **`copy --as-new` could give a line in a new topic the dialogue group of another topic.** The line gets no group now, and a NOTE says so and names the group.
- **`patch` called missing string files a fault of its own** when it couldn't copy a plugin's texts. It names the plugin now.
- **`copy --into` didn't keep a copy that lacked fields which a later master's version has.** It keeps it now, and a `WARNING` names the record and the fields.
- **`copy` refused climates,** even the game's own: its proof compared a phase length that Starfield doesn't store. `edit --as-overrides` takes them now too.
- **The warning about a line that its topic doesn't list named the line as the plugin it came from had it,** so the command in the warning could be refused. It names the line as the new file has it now.

## 0.42.0 (2026-12-29)

### What's new

`edit` can change nearly any field, in every record type but navmeshes. That includes rows of a list, conditions, and packed data such as material swaps. `find` now shows packed data by name, and `conflict` is faster.

The packed data that sf-mod-check writes has not yet been tried in the game: look at the changed object in the game before you share the mod.

`edit` also adds, moves, and removes rows of a list, changes the flags in a record's header, copies a field from another record, and renames one record. Old faults of `patch`, `edit`, `copy`, and `spec-check` are fixed too.

### Example

Swap the material of an official outfit swap, as an override in a new plugin.

    > sf-mod-check edit sfta01.esm --out MyMod.esm --type LMSW --where "EditorID = SFTA01_LMS_Outfit_Ranger_TrackersAlliance" --as-overrides --set "REFL.Entries[0].OverrideMaterialPath=Clothes\MyMod\Ranger_LowerBody_Blue.mat"
    changed LMSW SFTA01_LMS_Outfit_Ranger_TrackersAlliance [0039A2:sfta01.esm]: REFL.Entries[0].OverrideMaterialPath: "Clothes\SFTA01\Outfit_Ranger_01_TrackersAlliance\Outfit_Ranger_LowerBody_M_01_TrackersAlliance.mat" -> "Clothes\MyMod\Ranger_LowerBody_Blue.mat"
    ...
    RESULT: KEPT (3 proofs passed; MyMod.esm; 1 record changed; 13.0 s)

### Added

- **`edit --set` takes any path that `find --full` prints.** It reaches a part of a field, a row of a list, and a part of a row. A field that the record doesn't store yet is added.
- **More record types.** Cells, worldspaces, placed objects, topics, lines, scenes, and dialogue branches can be changed now. Only navmeshes and the navmesh map stay out.
- **More kinds of value.** A point, a color, a share, a GUID, a time, a code of four letters, and raw bytes are taken.
- **The parts of a condition.** `Function`, `First`, `Second`, `Third`, `Value`, `Operator`, `RunOn`, `Reference`, and `Or` can be set.
- **`edit --set-raw`.** It gives one stored subrecord new bytes, with a warning that sf-mod-check can't tell what they mean.
- **Packed data.** `find` shows the values in `REFL`, `Reflection`, `ReflectionDiff`, `PTCL`, `PCCC`, and `XNSE` by name, and `edit` changes them by the same names. The reader is by Krawphish37, from his fork of Mutagen (GPL-3.0).

- **`edit --add-row`, `--remove-row`, `--move-row`, and `--clear`.** They change the rows of nearly every list and take a field out. Many numbers that name a row, such as the numbers of a destructible object's stages, follow it, and many changes that would break one are refused. Not all are: see Known limits in the README.
- **Flags of a record.** `--add-to` and `--remove-from "MajorRecordFlagsRaw=<flag>"` change the flags in a record's header, such as Constant.
- **`edit --copy-field`.** It gives a record a field as another record has it, scripts with their settings included. It refuses a copy when it can't keep the number of a row right, such as a quest's aliases that its scripts name, or scripts that name the aliases of the quest they come from. It refuses some other copies too, such as packed data from another plugin.
- **`--set "EditorID=<new name>"`.** It renames one record.

### Changed

- **`conflict` is faster.** It looks up only the names that a report shows, and it finds the names of placed objects, placed people, and navmeshes without reading every cell in full. The findings are the same.
- **`find --full --json` gives a field of packed data as an object,** no longer as a text.
- **`--add-to` and `--remove-from` change a flag at any path,** such as `Aliases[0].Flags`.
- **A path of a file that needs UTF-8 has a `WARNING` line of its own.** That line counted it as a text before.
- **The string files that `localize` writes were read by the game** in a test on 2026-12-28. The note and the words "not yet tried in the game" are gone. `localize --json` no longer has the top-level `note` member, so a program that reads it has to change.
- **Every finding line of `check` ends with a period,** and the RESULT line says `1 error` and `1 warning`.
- **`sf-mod-check --help` has a short first page** with the list of commands, and `check --help` has a page of its own.
- **`patch --help` has an entry for `--pick`.**
- **`edit --json` gives the notes of a bulk change in one list, `notes`.**

### Fixed

- **`edit` showed some letters of a text garbled in its report.** This happened with letters that Windows-1252 doesn't have. The plugin's bytes were right.
- **A game setting that is a whole number without a sign can change,** such as `uSecurityMaxKeysAverage`. Up to 0.41.0 it was refused with "its RawData would change too".
- **A link takes a record of any type that the game's own files use in that field,** as `check` does. Before, `edit` refused a few that `check` accepts, such as an IMAD as a PMFT's ImageSpace.
- **`--set "Flags=,"` cleared every flag.** It is refused now, and so is a list of flags with a comma and nothing after it. `Flags=0` clears them.
- **`spec-check` read a spell's `Type` as a set of flags.** It reads it as one named value now.

- **With two `--pick` options for the same field that named different plugins, `patch` reported the last one and built the first one.** Now it refuses the run and names both options. One pick gives the same patch as before.
- **`edit` and `copy` threw away a good new file for one of Bethesda's own plugins under another name.** This happened when the input had an old fault that `check` passes over in that plugin.

## 0.41.0 (2026-12-28)

### What's new

`conflict` says how bad each conflict is, and you can list the conflicts you accept. `patch` keeps your choices in a file and writes what it decided as data.

`check` can write the fixes it can make into a recipe, and `recipe` can list, add, and remove lines. `edit` gives one record a new FormID, sets the medium flag, rebuilds the ONAM list, and repairs more broken links.

A new command, `localize`, moves a plugin's texts into string files or back. The string files that it writes have not yet been tried in the game.

### Example

Turn a check into a recipe of fixes, with a made-up plugin name. Fill in any blank in the plan before you run it.

    sf-mod-check check MyMod.esm --fix-plan MyMod-fixes.txt
    sf-mod-check recipe MyMod-fixes.txt --out MyMod-build

`sf-mod-check localize` on our own Vanguard Simulator Pass 1.0.0:

    > sf-mod-check localize VanguardSimulatorPass.esm --out step1
    107 texts in 28 records of VanguardSimulatorPass.esm go into string files for 9 languages: en, de, es, fr, it, ja, pl, ptbr, zhhans. Each language has the same texts until you translate them.
    RESULT: KEPT (107 texts in string files for 9 languages; 2 proofs passed; 2.0 s)

### Added

- **Conflict classes.** `conflicts.json` and `find --versions --json` give each record and each copy a class, from `same` to `critical-clash`. The reports count the records of each class.
- **`conflict --accept-file`.** A text file of lost changes, or a `.modgroups` file, takes the conflicts you accept out of the count. They stay in the reports. `patch` doesn't read these files. No real mod's `.modgroups` file has been tried.
- **`patch --choices`.** Your choices come from a file, and a `leave-alone` line keeps a record out of the patch.
- **`patch-decisions.json`.** `patch` writes, for each record and field, every plugin's value, the value it took, and why.
- **`check --fix-plan`.** It writes a new recipe with the fixes for what `check` found, with a blank where you must decide.
- **More in `recipe`.** A recipe takes `clean`, `check`, and `start` lines. `--list`, `--add`, and `--remove` with `--stamp` change its lines.
- **`edit --change-id`.** It gives one record a new FormID, also in a master's range.
- **`edit --set-medium`, `--clear-medium`, and `--rebuild-onam`.** They set and clear the medium flag and write the ONAM list again.
- **`edit --unlink-injected`.** It takes out links to records that another plugin put into a master's range. No installed plugin was found with such a link, so it was proven only on a test file.
- **`localize`.** It moves texts into string files, back into the plugin, or writes one language's files from a translation table. The string files that it writes have not yet been tried in the game.

### Changed

- **`edit --redirect` also works from a record that doesn't exist.** This repairs the broken links to it, where a field says which types it takes.
- **`text --export` reads a localized plugin,** in one `--language`.
- **`recipe` refuses more bad lines before it runs any.** A line with an option that its command doesn't take, or without one that it needs, or that reads a missing file, stops the run at the start.

### Fixed

- **`patch` could replace or delete a plugin of yours.** A plugin with the patch's name in the `--out` folder that your load order didn't list was replaced by the patch, or deleted when there was nothing to patch, and nothing said so. Now `patch` replaces or removes only an older patch. For any other plugin it stops with exit code 2 and leaves the file as it is.
- **`patch` said `1 records not built`** when there was nothing to patch. It says `1 record not built` now.

## 0.40.0 (2026-12-28)

### What's new

`conflict` knows about BA2 Limit Fix. With more than 256 archives of one kind, it says whether the fix is there and whether its log shows it working.

`check` has three new rules. It finds perk effects that the game skips, scenes that stop their quest too early, and leveled lists that contain themselves.

`edit` now changes named values, true/false values, file paths, and flags. A new command, `kept-files`, lists what sf-mod-check keeps on your disk and removes it.

### Example

`sf-mod-check conflict` on a test load order with 288 general archives, with the fix's log in place. We wrote that log from lines a user reported.

    note: 288 general (GNRL) archives load, over the game's 256 slots, and BA2 Limit Fix raises that limit: its log (C:\Users\You\Documents\My Games\Starfield\SFSE\Logs\BA2LimitSF.log) shows it working on Starfield 1.16.244.0; on its last start the game registered GNRL=347 (91 overflow), DX10=207 (0 overflow). Counted here: general 288, texture 52

`sf-mod-check check AstroneerReloaded.esm`, on our own Astroneer Reloaded 1.3.3:

    WARNING [perk-tab-count] ResearchCargoBuff [PERK:0008CF:AstroneerReloaded.esm]: rank 1, effect 1 (entry point 170, ModShipCargoMax) stores a condition tab count of 0, where the game has 2 for this entry point (12 official effects), so the game skips the effect

`edit` on a copy of Starfield.esm, setting two flags of the game's ammo list `LL_Ammo_Kore`:

    changed LVLI LL_Ammo_Kore [0ED7D4:Starfield.esm]: Flags: CalculateFromAllLevelsLessThanOrEqualPlayer added, now CalculateFromAllLevelsLessThanOrEqualPlayer, CalculateForEachItemInCount
    changed LVLI LL_Ammo_Kore [0ED7D4:Starfield.esm]: Flags: CalculateForEachItemInCount added, now CalculateFromAllLevelsLessThanOrEqualPlayer, CalculateForEachItemInCount

### Added

- **`edit` changes more kinds of field.** `--set` takes a named value, true or false, a file's path, or a whole set of flags. `--add-to` and `--remove-from` set and clear one flag. A name is taken only when it is proven for Starfield. For any other name, the message gives the number to use.
- **One record by FormKey.** `--where "FormKey = 000800:MyMod.esm"` works in `find` and `edit`.
- **A flag by its number.** `--where "Flags has 0x40000000"` finds a flag that has no name. The number works in both kinds of quest alias.
- **`kept-files`.** It lists the plugin copies, caches, and leftover temporary folders that sf-mod-check keeps. `--remove` previews, and `--remove` with `--yes` deletes. A cache or a temporary folder is removed whole, with anything else saved in it, and a copy goes with a plugin you saved in it. Deleting was tested on made-up folders only.
- **Perk effects that the game skips.** `check` warns with `perk-tab-count` when a perk effect stores another number of condition tabs than the game has for its entry point (read in the game's program, not tested in the game). Astroneer Reloaded 1.3.3 gets 20 of these warnings and 1.3.4 gets none.
- **Scenes that stop their quest.** `check` warns with `scene-stops-quest` when a scene has "Stop quest on end" and its quest has other scenes.
- **Leveled lists that contain themselves.** `check` warns with `leveled-list-loop` for all five kinds of leveled list. One released mod has such a list. We found none in one Data folder of 176 plugins, which held the game's own files and mods. What the game does with such a list hasn't been tested.

### Changed

- **Messages name sf-mod-check's own commands first.** A HINT line or a refusal names the command that does the fix. Where there is none yet, it says that sf-mod-check can't do it, names the Creation Kit step, or says what to change in the mod.
- **`find` shows nameless flags as 0x numbers.** This holds in plain, `--full`, and `--json` output, and with `--fields` when the field is named by itself. `--fields` on a whole group or list still shows one bare number.
- **`has` is refused on a spell's `Type` and a legendary item's slot.** Both are lists of values. A misspelled value after `=` or `!=` is refused with the values that exist.
- **The archive-limit warning knows about BA2 Limit Fix.** The warning goes away when the fix's log, newer than its DLL, shows it working on the installed game version. It comes back above the fix's limit of 65535 archives of one kind. A log from another game version keeps the warning High and says to look for an update of the fix. conflicts.json has a new key, `archiveLimitFix`.
- **The detection wasn't tried with a real run of the fix.** It was checked with log lines that a user reported and with the fix's published source, version 1.0.0.

### Fixed

- **`--where` with `=` and a 0x number found nothing on a flags field.** It finds the records now.
- **Linux showed no names or texts for a translated plugin when an archive was in its folder.** Every command reads them now. It was tried on Debian under WSL, not on a PC that runs the game with Proton.
- **`summary` listed fields as changed that a mod didn't touch.** This happened where a master held the record as a partial form.
- **`summary` showed an added list entry as if the list had been empty.** This happened with long lists that start the same. The row now shows both lists from their first difference on.
- **`text` listed names as changed that a mod didn't change.** This happened where a master held the record as a partial form.
- **`copy` failed its own check on records of real mods.** A climate or aim model whose stored values end early, a number in an effect sequence that looked like a link, a component that Mutagen doesn't know, and a light plugin's own numbering no longer stop it. A record with damaged script data is left out and named.
- **`copy` refused a whole plugin that holds the game's navmesh map.** It leaves that record out, names it, and copies the rest.
- **`find --json` ended with a raw error on a very large result.** It now says that the result is too large and what to do.
- **`copy` and `edit` said the output was the input when a folder above the input couldn't be read.** They name that folder now.

## 0.39.0 (2026-12-26)

### What's new

You can now change many records at once, check one mod against your load order before you install it, and keep your `edit` and `copy` commands in a file that runs them again. `edit` and `copy` now take records from Starfield.esm.

### Example

`edit AstroneerReloaded.esm --type MISC --where "Name ~ Salvage" --set Weight=0.5 --preview`, on our own Astroneer Reloaded 1.3.4:

    would change MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Weight: 2 -> 0.5
    would change MISC ResourceSalvageHauler [0008BB:AstroneerReloaded.esm]: Weight: 2 -> 0.5
    ...
    RESULT: PREVIEW (5 records would change; nothing was written; 5.1 s)

### Added

- **Change many records at once.** `edit` with `--type`, `--where` and `--set` changes a number, a text or a link in every record that matches. `--add-to` and `--remove-from` do the same for an entry of a list, such as a keyword. `--preview` shows each old and new value first, and `--as-overrides` puts the changed records in a new plugin of overrides.
- **Patches of vanilla records.** `edit --as-overrides` and `copy` take records from Starfield.esm and other localized plugins. The new plugin holds their English texts itself. `copy` used to refuse such a plugin.
- **Check a mod before you install it.** `conflict --candidate` takes a mod archive or folder and reports only what involves that mod.
- **Recipes.** The new command `recipe` runs a text file of `edit` and `copy` commands into a new folder. `recipe --check` says whether what they were made from has changed.

### Changed

- **`copy` is much faster when it takes records from a large plugin.**
- **`edit --out` isn't needed with `--preview`.**
- **`clean` says that dropping unused masters is on top of Quick Auto Clean.** xEdit's Quick Auto Clean doesn't drop them. Its separate Clean Masters command does.

### Fixed

- **A lock's level and flags show right.** 9 placed locks of Starfield.esm, and locks in its terminal menus, showed a wrong level such as 6225177, and a level of 25 now shows as `Novice25`. 28 locks of sfta02.esm showed flags 16385 and now show 1 (`0x1` in the list of `find --where`). This affects `find`, `diff`, `conflict` and `spec-check`.
- **`triage` reports console commands only for calls that run one.** It goes by the function's name, so a mod's own function named `ExecuteCommand` is reported too. Before, any function with "Console" in its name counted.

## 0.38.1 (2026-12-26)

Fixes for links that `edit`, `copy`, `clean`, `conflict` and `patch` got wrong, two new commands (`asset-use` and `spec-check`), a compare of two item lists and of two builds after a rename, and Vortex load orders.

**Run `edit`, `copy` and `clean` again** when you changed the masters of a plugin with 0.37.0, 0.37.1 or 0.38.0 and the plugin names a record with an ID below 000800 (the first item under Fixed). Use the original plugin.

**Rebuild your merged patches.** A patch made with 0.38.0 or older can miss a mod's change to a snap link or a condition (the third item under Fixed). `patch check` doesn't report this. Run `patch` again with 0.38.1.

**Check the plugins you cleaned.** `clean` in 0.34.0 to 0.38.0 could remove an override that changed something (the fourth item under Fixed; 0.37.1 fixed only a part of this). Compare each cleaned plugin with its original.

### Fixed

- **`edit`, `copy` and `clean` left some links to records below 000800 behind.** When the masters changed, such a link kept its old number and then named another record or none, and the result still said KEPT or CLEANED. It happened with `edit --add-master`, `--drop-master` and `--sort-masters`, with `copy`, and with `clean` when it dropped a master. The links are those that Mutagen gives as plain numbers or bytes, for example the gameplay option of a condition (GetGamePlayOptionCurrentValue), the keyword of a condition that runs on a linked reference, and an object's effect sequence. Only plugins that name records below 000800 are affected, and most of these are light or medium. 0.37.0, 0.37.1 and 0.38.0 were run on made-up plugins, and all three have the fault. **If you used one of these on such a plugin, run it again on the original with 0.38.1.** `check` finds a link that names no record. It can't tell that a link names the wrong one.
- **`edit`, `copy` and `clean` tell a link by its place, never by its number alone.** A link to an ID below 000800 stayed behind when the same four bytes stood elsewhere in the record. A plain number, such as an object's bounds, was changed when it was the same as a link's. Now the first follows, and the second is refused with the record's name. Links in the block editor's list of surface blocks and in a legendary item's costs follow a new master list too. The proofs of `edit` and `copy` now check a condition's hidden links themselves, so one left at its old number fails.
- **`conflict` and `patch` missed a change to some links.** Mutagen gives some links as plain numbers, such as a placed object's snap links and a condition's gameplay option. What such a number means depends on the plugin's masters, so two plugins can hold the same number and name two different records. `conflict`, `patch` and `find --versions` called such a link unchanged. `conflict` didn't list the lost change, and `patch` kept the other mod's link and ended `RESULT: OK`. The output of `check`, `clean`, `summary`, `triage` and `release` changes for the same reason. They now compare the records in the places sf-mod-check knows, and `conflict` and `find --versions` name them. The README lists the places where `conflict` and `patch` still compare the number. `patch` finds them in a quest's stages too. This was seen on made-up plugins and on one test plugin made from a real mod's records. All 13 versions that were run have it: 0.15.0, 0.16.1, 0.19.0, 0.25.0, 0.29.0, 0.31.0, 0.33.0, 0.35.1, 0.36.0, 0.36.1, 0.37.0, 0.37.1, and 0.38.0.
- **`clean` could remove an override that changed something.** The link was one Mutagen gives as a plain number, to a record with an ID below 000800 (light and medium plugins, and some full ones, have those), and the number was the same as the master's although it named another mod's record. `check` called such an override identical too. 0.34.0, 0.35.0, 0.35.1, 0.36.0, 0.36.1, 0.37.0, 0.37.1, and 0.38.0 were run on a made-up plugin, and all removed it. No real plugin with such an override is known.
- **`patch` could write one mod's condition with another mod's record, or with a record that doesn't exist.** It happened when several mods changed the conditions of the same record and used the same stored numbers for records of their own. The run ended `RESULT: OK`. It also happened with a single link, when the link's plugin wasn't a master of the patch. `patch` now works out which record each link means from the plugin that has it, makes that record's plugin a master of the patch, and writes the number the link has there. The same goes for the pattern that the Creation Kit's notes on a surface block name. Seen on made-up plugins; 0.37.1 was run.
- **`patch` keeps the rank of an owner.** A container item that belongs to a faction of another plugin and has the rank -1 got another rank in the patch, and an item that two mods both have was in the merged list twice. Other ranks went wrong when a mod's first master wasn't the patch's first, and so did an item count equal to the rank. The run ended `RESULT: OK`. The same happened to an item that belongs to an actor and has no global variable (-1): it got another number and was in the list twice, or the run ended with an error and no patch. A number that isn't a link now stays as the mod has it. Seen on made-up plugins; 0.37.1 was run.
- **`copy` keeps the -1 beside the owner of a container's item.** It wrote another number there and kept the file. `edit --add-master` ended NOT KEPT for such a plugin and now keeps it. 0.38.0 was run on a made-up plugin.
- **`check` no longer reports a faction owner's rank as a missing link.** The number behind the owner of an item, in a container or on an NPC, is a rank when the owner is a faction. `check` took it for a link when the faction was another plugin's. It did the same with a number behind an item that has no owner. 0.38.0 was run on made-up plugins.
- **The same link under other masters is no change any more.** When two plugins had their masters in another order, `conflict` listed a lost change for a snap link or a condition that was the same in both, `patch` copied it, and `find --versions` called it changed. For the same reason `check` and `clean` missed identical overrides, and `summary` listed a link that only got another number.
- **An identical container with an owner is found.** `check` and `clean` didn't see that a container was identical to its master's when one of its items belongs to a faction or an NPC of another plugin. `conflict` listed its items as lost changes, `patch` merged them, and `find --versions` called the copy changed. `clean` kept such a container and said it could be read only in part. 0.37.0, 0.37.1, and 0.38.0 were run.
- **`check` gave a false ERROR for such a container in a plugin with a ship from the ship builder.** It said `ERROR [read]` with a `NullReferenceException`, and `conflict` counted a record that wasn't read in full. 0.38.0 was run on a made-up plugin.
- **`diff` no longer lists a line or the navmesh map as changed because the plugin got another master.** A line's voice file number, the navmesh map's links and other links that Mutagen gives as a number or as bytes were compared by their digits. The digits follow the master list, so a plugin that only gained or lost a master had false changes. They are now compared by the record they name, and a changed one is shown as a link. 0.37.1 was run.
- **`diff` finds a link that was left behind.** When the masters changed and a link kept its old number, it names another master's record. In a record whose bytes are the same in both versions, `diff` said nothing about it.
- **`edit --redirect` leaves a plain number alone** that has the same bytes as the link it moves, or refuses the edit. **`edit --remove` sees more of the links to the record it would take out,** so it is refused when that record is still named.
- **`find` shows an object mod's real `MaxRank`, `LevelTierScaledOffset` and `DataName`.** It printed numbers from inside the class name (84 and 69 for a weapon mod) and an unreadable name, and `--where` and `--fields` used them. On Starfield.esm, 0.38.0 found 2,671 object mods with `--where "MaxRank = 84"`, and there are none.
- **`find --where "Flags = ..."` takes several flags in any order.** `Flags = Unique, Essential` found nothing, because `find` prints `Essential, Unique`. `Flags != Unique, Essential` is the other side of it: it listed the records that have exactly these two flags and leaves them out now.
- **The names of a scene's flags, a line's subtitle priority and a lock's flags are corrected.** From 0x8 up, the scene flags had the names of Fallout 4's bits (0x10, which is Player Dialogue, was shown as `Interruptable`). Every subtitle priority was named one too low (a stored 3, Force, was shown as `High`, and 0, Low, as `0`). A lock's `LeveledLock` stood on 0x1 where it is 0x4. The names now follow xEdit's public definitions, and for two scene flags the Creation Kit wiki's labels: 0x2 is `StopQuestWhenSceneEnds` (the old `StopOnQuestEnd` read the other way round) and 0x4 is `TopLevelTopicsOnEnd` (was `ShowAllText`). New are `PlayerDialogue`, `Greeting`, `TopLevel` and `AllowOrDisableDialogueCamera` (0x400; xEdit's name doesn't say which of the two it does). Bits without a name show as a number.
- **54 more values and fields have the right names.** sf-mod-check reads plugins with the Mutagen library, which has some names of Fallout 4 or on the wrong number. The numbers were always read, compared and written right. Only the names that the tool printed, and took in `--where` and `--fields`, were wrong. The new names follow xEdit's public definitions, and a race's slots the names that the races give them. They were checked by counting the records of Starfield.esm, except three light flags (0x10, 0x20 and 0x100), which follow from the flags around them. Where no name could be proven, the plain number shows.
  - **Sound level** (doors, weapons, projectiles, magic effects, explosions, impacts, acoustic spaces): 0 is `None`, 1 `Silent`, 2 `Quiet`, 3 `Normal`, 4 `Loud`, 5 `VeryLoud`. They were `Loud`, `Normal`, `Silent`, `VeryLoud`, `Quiet` and a number. An acoustic space's `DisableFlags` is a number now, because it isn't a sound level.
  - **A light's flags** from `OffByDefault` to `ExternallyControlled` were each one bit too high. `All` in a light's `Layer` is 15, as nearly every light has it.
  - **A race's body slots** (`BipedObjects`, `ShieldBipedObject`, `BeardBipedObject`, `BodyBipedObject`) have Starfield's names, such as `Beard` for 17 and `Chronomark` for 22, in place of Fallout 4's. Slots 1, 2, 4 to 12, 21, 28, 30 and 31 show as a number, because the game's races don't agree on a name for them or have none.
  - **First-person slots of armor:** bit 63 is `FaceLights` and bit 59 `SSMorphBeard`.
  - **Other values:** a model's flag 0x2 is `SupportModelOnlySwap` (was `HasFirstPersonModel`). A package's flag 0x20000000 is `WeaponDrawnReady`. A faction's 0x30000 shows as `IgnorePiracy, IgnoreSmuggling`. The footprint size 5 is `None`. A location alias's flag 0x800000 shows as a number (was `IsCompanion`, which is right for reference aliases only).
  - **Fields:** a cell's `Lighting` has `GravityScale` (was `DirectionalFade`). A placed light's `Lighting` has `InnerFOV` (was `NearClip`). A projectile has `UpperFlags`, a number (was `Type`, with names of types such as `Beam`). A quest has `StoryManagerConditions` (was `UnusedConditions`). A location's enable point references have `Ref` and `EnableParent` (were `Actor` and `Ref`). An object template of a weapon, armor or NPC has `ParentCombinationIndex` (was `AddonIndex`). A navmesh's geometry has `GridSquareSize` (was `GridMaxDistance`). A light's own `NearClip`, a lighting template's `DirectionalFade` and other records' `Type` and `AddonIndex` are right and stay.

### Example

Each block is part of the real output of a run. The options that say where the plugins are left out.

`asset-use MyMod.esm`, on a made-up plugin:

    MISSING meshes\mymod\lamp.nif; MyLamp [MISC:000806:MyMod.esm]
    meshes\mymod\crate_old.nif [MyMod - Main.ba2]: no record, mesh, material, data file or script of the mod names it
    RESULT: 3 named files (1 missing); 3 files of the mod with nothing found that names them

The same command on our own Astroneer Reloaded 1.3.4:

    RESULT: 112 named files (0 missing); 0 files of the mod with nothing found that names them

`spec-check MyMod.esm myspec.json`, on a made-up plugin:

    DIFFERENT: MISC MyMug [000801:MyMod.esm]
      Value:
        spec:   10
        plugin: 12
      3 other fields match
    RESULT: 4 records in the spec: 2 matching, 1 different, 1 missing; 1 other record in the plugin

`find COM_Crew_GiveItemList_Assassination --compare COM_Crew_GiveItemList_Theft --plugin AstridCrew.esm`, on our own Astrid Reloaded 1.0.0:

    only in the first list (1):
      entry 1: LVLI LL_Credits_Large_And_Change [27926B:Starfield.esm], Level 1, Count 1
    only in the second list (1):
      entry 1: LVLI LL_Credits_Small_And_Change [279269:Starfield.esm], Level 1, Count 1

`diff OldMod.esm MyMod.esm --renamed --map Old_=My_`, on two made-up builds:

    records that differ (1):
      MISC 000801:MyMod.esm My_Widget
        Value: 77 -> 79
    RESULT: DIFFERENCES (2 records compared: 0 the same, 1 with only expected renames, 1 changed; 1 only in the old build; 1 only in the new build)

`conflict --vortex-loadorder loadorder.json --vortex-modlist modlist.json --vortex-staging mods --data Data`, on a made-up set (the folder is shortened to `mods`):

    plugins: 4 listed, 0 disabled; read from: staging 2, Data 1, not found 1
    mod folders searched: 3 in mods; files two mods share: 1 differ, 0 are the same
    not found or left out (1):
      chairs.esm: it isn't in Data or in an enabled mod's folder (the export names mod Chairs-1)
    conflicts not settled (1):
      meshes\lamp.nif: Lamps-1, LampsRetexture-1 (nothing says which wins)

`find 000840:Lib.esm --versions`, on made-up plugins, with a changed snap link that has the same number in both plugins:

    2. First.esm: built on Lib.esm, 1 change
         SnapLinks[0]: changed: 000841:Lib.esm (nodes 3 to 4) -> 000841:Other.esm (nodes 3 to 4)

### Added

- **Find missing and unused files.** The new command `asset-use` lists the model files that a plugin's records name in a field of their own and the voice files of the lines it adds, with where each one is (loose, which archive, the game's, or missing). Then it lists the voice, mesh and geometry files of the mod that nothing found names. A model named inside a longer block of data, such as an effect sequence, isn't listed or looked for, and a note counts those.
- **Compare a built plugin with a spec.** Give the new command `spec-check` a file that names records, fields and the values they should have. It says which records match, which differ and how, and which are missing, and it counts the plugin's records that the spec doesn't name. A spec is JSON or a tab-separated table.
- **Compare two item lists entry by entry.** When both records are form lists, containers, leveled lists or outfits, `find <record> --compare <record>` lists the entries only one of them has, the entries both have with another count, level, chance or condition, and the entries that moved, all by name. Only the lists are compared, not the records' other fields. Give a plugin's file name instead of the second record to compare that plugin's copy of the list with the winning one. `--field Keywords` compares another list field, of records of any type.
- **Compare two builds after a rename.** `diff` with `--renamed` matches the records by FormID, whatever the plugin is called now, and lists every changed EditorID. Tell it the names you changed with `--map` (a plugin, an EditorID prefix, a script namespace or any text), and those renames are no longer differences, also inside script properties and conditions. What is left is the real change, plus any old name you missed. Records with the same content under another FormID and name are suggested as pairs, as guesses to check.
- **Read a Vortex load order before you deploy.** `--vortex-loadorder` reads a Vortex load order export in place of a Plugins.txt. With `--vortex-modlist`, the mod list of the same export, each plugin is read from its mod's staging folder, so mods you haven't deployed yet are checked too. `--vortex-staging` names that folder when it isn't found, and needs the modlist. `conflict`, `patch`, `find`, `cell`, `lines`, `scenes`, `overrides` and `ba2 find` take them.
  - When two enabled mods hold different copies of a file and nothing says which wins, no winner is named. `ba2 find` marks the file "not settled". When the file is a plugin, `conflict`, `patch`, `find`, `cell`, `lines`, `scenes` and `overrides` stop with exit 2, because that plugin could hold the winner of any record. Set a rule for the two mods in Vortex, deploy and export again, or give the folder of the copy you want with `--extra-data`.

### Changed

- **`diff` takes longer when the masters or the plugin's type changed,** because it looks up each link: 12 to 30 seconds for a big mod, measured on a busy PC. A line on stderr says when that starts (not with `--quiet`).
- **`check` reports more links that name no record.** It gives an ERROR for a condition's gameplay option, equip type or linked-reference keyword that doesn't exist, and the same for a few other links that Mutagen gives as numbers or bytes. So a plugin that was OK in 0.38.0 can now FAIL with exit code 1. `release` and `triage` run the rule too.
- **`edit` can refuse a plugin that 0.38.0 kept.** It is refused when a number below 000800 may be a link and would have to change, and when a plain number is the same as a link's and would change with it. On the other hand many numbers in quests, weathers and buildings that only look like links no longer stop it.
- **`edit` is faster on plugins whose cells have many traversals.** With `--add-master` on an official Creation of 11 MB it took about 40 seconds in place of 7 minutes or more.
- **`patch` leaves out fewer records.** It no longer leaves out a record because two mods have the same number in a field, or because the field is merged from several mods. It writes such a record with the right links. It leaves a record out only when a value it takes has a number that may be a link and it can't tell, and the report then says so behind the plugin's name.
- **The snap links of a placed object are one value for `patch`.** When two mods changed them, `patch` merged the two lists, and the run could end with an error and no patch. Now the last mod's links stay, the report lists the choice, and `--pick` takes the other mod's.
- **`conflict` stops when it read none of your mods.** When none of the load order's mods was read, and at least one isn't in the folders searched, `conflict` now ends `RESULT: CANNOT CHECK (none of the load order's 2 mods was read)` with exit 2 and writes no report. Before, it said `RESULT: OK` with 0 mods and a count of load-order problems, exit 0. This applies to every way of giving a load order.
- **`patch` and `patch check` do the same.** `patch` now ends `RESULT: CANNOT BUILD` with the same reason and exit 2. Before, it said `RESULT: OK, nothing to patch`, exit 0. `patch check` now ends `RESULT: CANNOT CHECK`, exit 2. Before, it said `RESULT: REBUILD`, exit 1, because it took every mod it didn't find for removed.
- **`patch` counts load-order problems in its RESULT line,** such as a listed mod that wasn't found, and lists them in `patch-report.md`. Before, they were only counted on stderr and named in the log.
- **`--plugins` refuses a Vortex export,** exit 2. Before, `conflict --plugins loadorder.json` read it as a load order with no active mods and said `RESULT: OK`.
- **`find --where` refuses a flag name that the field doesn't have.** After `=` and `!=`, a name that isn't one of the field's flags, a number beside a name, and a comma with nothing before or behind it now end with exit 2, with the bad item in the message and the names to choose from. Before, `=` said NOT FOUND and `!=` listed everything. One plain number, and the rest that `find` prints as `0x...`, still work.
- **Check your saved commands and scripts for old names.** An old name that isn't used any more is refused with exit 2, and the message gives the right one, for example for `StopOnQuestEnd`, `ShowAllText`, `DisableDialogueCamera` and `RepeatConditionsWhileTrue` of a scene. For the last one, sf-mod-check has no proven scene flag of that name. A program that reads the `--json` output or the reports sees the new names too, also as the names of fields. These old names are also the right name of another value, so they are still taken and now find other records:
  - Sound level `Silent`, `Quiet`, `Normal`, `Loud` and `VeryLoud`. For the records you found before, write `Quiet` for `Silent`, `Loud` for `Quiet`, `Silent` for `Normal`, `None` for `Loud`, and `Normal` for `VeryLoud`.
  - Subtitle priority `Low`, `Normal`, `High` and `Force`, the lock flag `LeveledLock`, and the scene flags `Interruptable`, `PreventPlayerExitDialogue` and `NoFollowerIdleChatter`.
  - Light flags `OffByDefault`, `DisableSpecular`, `DisableDistanceAttenuation`, `IsDirectSpotlight`, `UsePbrValue`, `FocusSpotlightBeam` and `ExternallyControlled`, and the light layer `All`.
  - Race slots `Eyes` (now 16, was 17) and `Beard` (now 17, was 18), first-person slots `FaceLights` and `SSMorphBeard`, and the footprint size `None`.
  - `AddedEnablePointReferences.Ref` and `MasterEnablePointReferences.Ref` of a location. They are the reference itself now and were its enable parent, which is `EnableParent` now.
  - `Aliases.Flags has IsCompanion`, which leaves out location aliases now.
  - A `--pick` of `patch` with one of the seven old field names isn't used, and its WARNING gives the new name.

## 0.38.0 (2026-12-26)

sf-mod-check reads a record that has a component Mutagen, the library it reads plugins with, doesn't know. Some ship records (GBFM) have such a component, the mark `BGSCustomShipForm`.

It also no longer takes a script property value in a partial quest as the value the game uses. **Build a patch again when it holds a quest that a partial form sets a script property in** (the third item under Fixes).

### Example

Part of the real output of `check` on a made-up plugin, `Ships.esm`, with one ship record that has the mark (the `--data` option is left out):

    sf-mod-check 0.38.0 check: Ships.esm (full master, 1 masters, 3 records, 0 overrides (0 ITM), 3 links, 2 with no type to test)
    NOTE [read] 1 record (GBFM 01000801 M_Ship) has the component BGSCustomShipForm, which Mutagen doesn't know. It is an empty mark, and the rest of the record was read
    RESULT: OK, 0 errors, 0 warnings (Ships.esm: 3 records, 3 links, 2 with no type to test; 1.7 s)

0.37.1 said `Mutagen can't read 1 record of this plugin (1 GBFM), so sf-mod-check left it out`, ended with 1 warning and tested 2 links instead of 3.

### Fixes

- **A record with a component Mutagen doesn't know was left out whole.** `check` and `find` left it out, so an error inside a ship was missed, `release` could fail the zip with `script-missing`, and a plugin with such a plugin as its master couldn't be checked. Now only the component is left out of the read, the rest of the record is read, and the plugin file isn't changed. The mark `BGSCustomShipForm` is a NOTE. Any other such component is a WARNING that names it and says that the component itself wasn't checked. `find` names it on the record it shows (`not read:`; `--json`: `componentsNotRead`). `conflict` says when a later mod doesn't have such a component as an earlier mod does. `text --export` names the text fields in one as not exported, and `find --stage-checks` lists one as not checked. 0.36.1, 0.37.0 and 0.37.1 were run.
- **`edit` writes such a plugin in more cases.** `--rename-editorids`, `--set-text`, `--import-text`, `--fix-lists`, `--persistent` and `--redirect` now write the file, with every component byte for byte. `--redirect` leaves a link in such a record at the old record, with a WARNING that names it, and stops when no other link would change. `copy`, `edit --restore-names` and `--drop-master` still stop with nothing written, as do `edit --renumber`, `--compact`, `--add-master` and `--sort-masters` when they would change a link in such a record, and `patch` doesn't build such a record (README, "Components Mutagen doesn't know").
- **A partial quest's script property values were shown and merged as if the game used them.** A partial copy of a quest (record flag 0x4000) can set a script property. In a game test on 2026-12-25 such a value was not used: the script's own default stayed. That was one whole-number property that no earlier copy of the quest sets. sf-mod-check now counts all script property values of a partial quest as not used, and takes the earlier full copy's value or the script's default; the README ("Partial forms" under Traps) says what was tested and what is reasoning.
  - `check` gives a WARNING `partial-quest-property` for each such quest, with the value that counts instead (it names at most ten). Set the value from a script, or ship a full copy of the quest. `release` and `triage` run the rule too.
  - `find` and `summary` show the value that counts and list the other one as `not used by the game`. `conflict` lists it in a section of its own and no longer counts it as a change that wins or is lost. It gives no advice on moving a plugin when both sides of the move hold a copy that counts for the script data of such a quest. For such a quest its advice is to use `patch`, not xEdit or the prompt for an AI coding assistant, because a plugin's whole script data can undo another plugin's change. In `--json` and conflicts.json they are in `unusedScriptProperties`.
  - `patch` leaves the value out of the full record it writes and says so in the report's Notes (up to five values for each copy). `find --refs` and `--stage-checks` go by the value that counts too. **Build a patch again when it holds a quest that a partial form sets a script property in:** up to 0.37.1 the patch could make that value live in the game.
  - What the game does with the other fields of a partial quest, and with partial cells and topics, is not proven. The tool goes on taking those from the partial copy. 0.37.1 was run.

### Known limit

- **`edit --add-master`, `--drop-master` and `--sort-masters`, `copy`, and `clean` when it drops a master can leave a link that the file stores as a plain number (such as a condition's gameplay option or linked-reference keyword) at its old number when the record it names has an ID below 000800, and still say KEPT or CLEANED.** It is fixed in the next release: then run the same command again on the original plugin with it, or look at those conditions in xEdit now. 0.37.0, 0.37.1 and 0.38.0 have this.

## 0.37.1 (2026-12-25)

A way to compare two plugins byte by byte, a `--max 0` that lifts the limits on long output, and fixes.

**Check the plugins you cleaned with 0.37.0.** It could remove an override that changed something (the first item under Fixes). Compare each cleaned plugin with its original.

### Example

Each block is part of the real output of a run on made-up plugins (the options that say where the plugins are left out).

`diff OldMod.esm MyMod.esm --raw --copies --prefix My`:

    changed  DATA  at 53 -> 55, 8 bytes, from byte 0
    RESULT: DIFFERENCES (2 copied records compared, 1 with no difference found, 1 differs; 1 with no original found)

`find CUT_Message --versions`, which `--max 0` prints whole:

    note: long values are cut short ("..."); --max 0 shows them in full

`diff old/CutMod.esm new/CutMod.esm`, which `--max 0` prints whole:

    ... and 250 more detail lines (--max 0 lists them all; --all or --json lists 190 of them)

### Added

- **Compare two plugins byte by byte.** `diff` with `--raw` names each subrecord that changed, moved, was added or was removed, and each link that names another record. Links are compared by the record they name, so a link that only follows a new master order or a new FormID isn't a difference. The new order or FormID itself is one. When a master is full beside one plugin and light beside the other, the report names it, and two identical files can then differ in the records they name. A FormID in data that Mutagen keeps as plain bytes is compared as a number. `--type` compares only one record type and not the plugin header, and `--max` sets the rows of each list. With `--copies` it compares records copied into your plugin with their originals: `--prefix` is what the copies' names have in front, `--pair` gives one original and its copy, and `--only-pairs` compares nothing else. Compression, group and record order, form versions and version control bytes are listed apart from content.
- **See all of a long record.** `find` with `--max 0` lifts the limits on list entries, lines and the length of values, also with `--full`, `--versions`, `--raw-diff`, `--navmesh` and `--where`, in the text and in `--json`. `--full --max 0` shows every value whole. The README lists what stays short in the other views, such as a list inside another value (`Conditions=(3 entries)`) and the previews of `--layout`. Before, `--max` was refused for one record. Without `--max 0`, `find` now says how much a limit left out and how to see it, and in `--json` such a record has `cutShort`. The lists of `--refs`, `--stage-checks`, `--template-chain` and `--npc-names` have their own counts instead, as before.
- **See all of a long difference.** `diff` with `--max 0` lists every row and detail line, and long values whole, in the text and in `--json`. A value with parts of its own that is more than three levels deep in another value, such as a condition of an added quest stage, still shows only as its type's name. `--all` and `--json` list every row, but still stopped at 200 detail lines of a record and cut long values. Where a limit still stops it, `diff` now says how much is left out and how to see it, and in `--json` such a record has `cut_short`.

### Docs

- **How to add new records to a finished plugin.** The README and AGENTS.md now show how `copy --as-new --into` puts records from a small plugin into one made by hand, and how `edit --redirect` and `--drop-master` finish the job when a new record links to one of that plugin's older ones. The plugin's other records stay byte for byte. 0.37.0 can do this too.

### Fixes

- **`clean` could remove an override that changed something.** Mutagen keeps some links as plain bytes, such as a placed object's XSAD, and two plugins with other master lists can store the same number there and mean two different records. `check`, `summary` and `conflict` called such an override identical to its master, and `clean` removed it. Now it counts as a change, and `find --versions` names both records. 0.37.0 was run.
- **`clean` ended in `PROOF FAILED` on a plugin that undoes a master's change** and needs that master for nothing else. It now keeps the master and says why (`master kept:`, a sentence in the reports, `mastersKept` in `--json`). 0.34.0, 0.36.0, 0.36.1 and 0.37.0 were run; they kept nothing, so no wrong plugin was written.
- **`patch` could leave the last run's `patch-report.md` beside a new patch** when the run was stopped just after it moved the patch into place. 0.37.0 was run.
- **A failed read-back no longer replaces the last patch.** `patch` now writes nothing, keeps the old patch and ends `RESULT: FAILED` with exit code 1. 0.37.0 was run with a test hook; no plugin is known to cause one.
- **`patch` lost the end of a traversal list (XTV2) with an entry that starts with 16 zero bytes,** and ended `RESULT: OK`. It now refuses the record and names it, and `check`, `clean`, `conflict` and `diff` compare such a field as stored. No plugin in the Data folder we looked at has one. 0.37.0 was run.
- **A list that moved and also gained or lost an entry didn't say that it moved.** Conditions 1, 2, 3 changed to 3, 1, 2, 4 showed only the added one. `find --versions`, `diff` and `triage` now add the line `<list>: kept entries, other order`. 0.37.0 was run.
- **`find` left things out without saying so.** `--json` listed 50 entries of a list and no more, a cut value ended only in `...`, and `--where`, `--fields` and `--tsv` dropped the entries after the 20th in a list inside another value, such as the conditions of a message's button. A `--where` on such a value could miss a record for that reason. A byte field in `--tsv` and in the `--json` of `--fields` stopped at 64 bytes, although those give every value uncut, and `--where` with `=` or `~` compared only those 64 bytes, so it could miss a record. 0.37.0 was run.
- **`find --where` and `--fields` print a text inside another value on one line.** A line break or another control character in it, such as in the name of a quest's alias, now shows as a code (`\n`), as everywhere else.
- **`diff` left things out without saying so, or without saying how to see them.** A value over 300 characters ended only in `...`, and no option showed the rest. A changed script's variables, properties and structs stopped at 10 names, also with `--all` and in `--json`, where all of them are now. 0.37.0 was run.
- **`scenes --plugin` said that a master's quest has no scenes.** `--plugin` shows only the scenes the plugin adds or changes, so for a quest or NPC of its master the answer was `This quest has no scenes.` or `No scene gives this NPC a line.` Now a remark says how many scenes are left out and names the file to give to `--plugin` instead. The table of stages, and `stages` in `--json`, was also empty without a reason when a master or an official plugin adds the quest. A remark now says why, and how to see the stages. Both are in the text and in `remarks` in `--json`. 0.37.0 was run.
- **Some numbers were shown wrongly, because Mutagen reads the field as another kind of number.** An effect's `Area` of 30 was shown as 1106247680. Now `find`, `--where`, `--fields`, `diff`, `summary`, `conflict` and `triage` show and compare what the plugin file holds, for these fields: an effect's `Area`, the `Radius` of a package's or vendor's location, `DirtinessScale` (1 was shown as 25%), the `Chance` of a leveled list's filter keywords (100 was shown as 0%) and a worldspace's `ObjectBoundsMin` and `ObjectBoundsMax` (in the file's own units; they were shown divided by 4096). A condition's run-on `MyKiller` was shown as `EventCameraRef`, and `CommandTarget` as 8; number 11, which was shown as `MyKiller`, has no name now. A `--where` filter with one of the old numbers or names has to be changed. No plugin that `patch`, `clean` or `edit` wrote is affected. 0.37.0 was run. Reported by Krawphish37.

## 0.37.0 (2026-12-24)

A new command, `copy`, that puts records into a new plugin; ten new things `edit` can do; translation tables; a check of script property values; and fixes for links that Mutagen, the library sf-mod-check writes with, misreads or doesn't list.

**Rebuild your merged patches.** A patch made with 0.36.1 or older can name the wrong record in a placed object's spline or snap link, or hold a cleared traversal flag or a changed light layer (the first three items under Fixes). `patch check` doesn't report these. Run `patch` again with 0.37.0.

**Check the plugins that lost a master.** `clean` in 0.34.0 to 0.36.1 and `edit --drop-master` in 0.31.0 to 0.36.1 could remove a master that a condition still named. Compare such a plugin with its original.

**A plugin that was OK in 0.36.1 can now FAIL.** `check`, `release` and `triage` compare the script properties that records fill with the compiled scripts, and a value of the wrong type is an ERROR when the script uses the property.

### Example

Each block is part of the real output of a run on made-up plugins (`--data Data` left out).

`copy Mod.esm --record B_Misc --record M_Sword --out Copy.esm`:

    copied MISC B_Misc [000800:Base.esm]: 3 links renumbered for the new masters
    copied MISC M_Sword [000804:Mod.esm]
    RESULT: KEPT (2 records copied; 3 proofs passed; Copy.esm; 1.5 s)

`copy Mod.esm --record M_Sword --as-new --prefix Abc_ --out AsNew.esm`:

    copied MISC M_Sword [000804:Mod.esm] as Abc_M_Sword [000800:AsNew.esm]

`edit Mod.esm --rename-editorids =Abc_ --out Out.esm`:

    renamed KYWD Mod_K0 -> Abc_Mod_K0 [000800:Mod.esm]
    RESULT: KEPT (3 proofs passed; Out.esm; 6 records renamed; 1.3 s)

`edit Mod.esm --remove M_Sword --out Out.esm`:

    MISC M_Sword [000804:Mod.esm] removed
    RESULT: KEPT (3 proofs passed; Out.esm; 1 record removed; 1 warning about the removed records; 1.3 s)

`edit Mod.esm --add-master Full2.esm --out Out.esm`:

    edit add-master: master Full2.esm added; renumbered 6 record IDs and 5 links

`edit Mod.esm --compact light --set-light --out Out.esm`:

    edit compact: 2 of the plugin's own records have new IDs, 000801 to 000803; 7 links renumbered
    edit set-light: type: full -> light
    RESULT: KEPT (3 proofs passed; Out.esm; 2 records renumbered; 1 warning about the old IDs; 1.8 s)

`edit Mod.esm --redirect Mod_K0=Mod_K2 --out Out.esm`:

    redirected MISC M_Sword [000804:Mod.esm] (KWDA, 2 links)
    RESULT: KEPT (3 proofs passed; Out.esm; 2 links in 1 record redirected; 1.5 s)

`edit Mod.esm --fix-lists --out Out.esm`:

    fixed list: FLST M_List [000804:Mod.esm]: entry 4 of 5 dropped, 0009FF:Base.esm, which doesn't exist
    RESULT: KEPT (3 proofs passed; Out.esm; 2 entries dropped from 1 list; 1.2 s)

`edit Mod.esm --restore-names --out Out.esm`:

    restored name: MESG B_Msg [000807:Base.esm]: "Titel" -> "Title" (from Base.esm)

`edit Mod.esm --persistent on M_T1 --out Out.esm`:

    edit persistent 000804:Mod.esm: REFR M_T1 [000804:Mod.esm] is persistent now, in CELL M_Both [000807:Mod.esm]

`text Mod.esm --export t.tsv`, then `edit Mod.esm --import-text t.tsv --out Out.esm` after one translation was filled in:

    RESULT: text: exported 13 texts in 5 records of Mod.esm
    edit import-text: 1 text from t.tsv; 12 rows without a translation, 0 with one that is the original

`check wrong.esm`:

    WARNING [script-property] SFM:Main on SFM_Wrong [MISC:000808:wrong.esm]: Prop is declared Keyword, but the value is 000802:TestFull.esm (GLOB), so it stays empty (nothing in the script uses it)

### What's new

- **New command `copy`: records from a plugin into a new one.** `copy <plugin> --record <record> --out <new plugin>` writes overrides, as the plugin stores them, into a new full plugin. A record that belongs to a cell, worldspace, quest or topic brings that one along, and `--with-children` takes what belongs to it. `--as-new --prefix <prefix>` makes new records with new FormIDs instead. `--into <plugin>` starts the new file from an existing plugin, with all its records. `--records-from` reads the records from a file, and `--json` prints every fact of the report. The new file is kept only when its proofs pass. A record that can't be copied whole is left out and named, and the run ends `RESULT: INCOMPLETE` with exit code 2.
- **`edit --rename-editorids <old>=<new>` or `=<prefix>`** renames the plugin's own records.
- **`edit --remove <record>`**, with `--with-children`, takes records out. Without an override, the game uses the master's record again.
- **`edit --add-master <plugin>` and `--sort-masters`** add a master and put the master list in order, and renumber the FormIDs that move.
- **`edit --compact light|medium` and `--renumber <from>`** give the plugin's own records new FormIDs, and every link in the plugin follows. `--compact` doesn't set the light flag (`--set-light` in the same run does). The refusal of `--set-light` and `clean`'s light-slot report now point to `--compact light`.
- **`edit --redirect <old>=<new>`** makes what links to one record link to another of the same type.
- **`edit --fix-lists`** takes entries whose record doesn't exist out of form lists. **`edit --restore-names`** gives overrides the names their masters have.
- **`edit --persistent on|off <reference>`** sets or clears a placed reference's persistent flag and moves it to the group and cell that go with it.
- **`text --export <table>` and `edit --import-text <table>`** write a plugin's texts to a table for translation and put the filled table into a new plugin. A localized plugin is refused.
- **`check` reads what a record puts into its script properties** (rule `script-property`) and compares it with the compiled script. A value of the wrong type is an ERROR when the script uses the property, and a WARNING when nothing does. A property the script doesn't have, and an unfilled Mandatory property, are WARNINGs.
- **Links that Mutagen doesn't list, or misreads, are now read** by `edit`, `copy`, `patch`, `clean` and their proofs: spline references, snap links, the links in conditions and topics, a line's voice file number, and the navmesh map's traversals. In a few layouts that no official plugin has, a command stops and names the record and the field.

### Fixes

- **`patch` renumbers a placed object's spline references (XNSE) and a line's voice file number** for the patch's masters. 0.36.1 left the spline references with the mod's numbers, so they could name another mod's record, with `RESULT: OK`. 0.15.0, 0.23.0, 0.31.0, 0.35.1 and 0.36.1 were run and all have it; placed objects were taken from 0.13.0 on. The plugin's place in the voice file number was left too (read in the code, not run; what the game does with it isn't known). Build every merged patch again. Reported by Krawphish37.
- **`patch` renumbers a snap link to a light or medium plugin's own record that is stored in the full form.** 0.36.1 and older kept the number, which names another plugin's record in the patch. 0.15.0, 0.23.0, 0.31.0, 0.35.1 and 0.36.1 were run and all have it. Such links were seen in a plugin that a tool had converted to medium; the game's own plugins don't have them. Build every merged patch again.
- **`patch` and `clean` see traversal flags 1 and 2 (XTV2) and the light layer (XLLD) on placed objects.** A patch made with 0.36.1 or older can hold a cleared flag or a changed light layer. `patch check` doesn't report it, and `gap` on the patch does (the light layer since 0.37.0, as a WARNING). `patch` now refuses a record when two copies it is made from differ only in such a value (`NOT KEPT`), and `clean` keeps an override that changes only one.
- **`diff`, the proofs of `edit` and `clean`, and `find --versions` compare in the plugin files what Mutagen doesn't read.** `find --versions` called a copy that changed only such a field "an identical copy" in 0.36.1 and older. `summary` and `find --versions` show a stored field over 64 bytes by its size and first differing bytes.
- **`clean` and `edit --drop-master` no longer remove a master that a condition still names.** When the only link into a master was a condition's parameter under the alias or package flag, or the keyword of a run-on Linked Reference, the master was removed with `RESULT: KEPT` or `CLEANED`, and the number then named another plugin's record. `edit --drop-master` had the fault in 0.31.0 to 0.36.1 (0.31.0, 0.31.1, 0.34.0, 0.35.1 and 0.36.1 were run) and `clean` in 0.34.0 to 0.36.1 (0.34.0 and 0.36.1 were run). Reported by Krawphish37.
- **`edit --drop-master`, and `clean` when it drops an unused master, renumber voice file numbers**, which 0.25.0 to 0.36.1 left. `clean` no longer changes a snap link's count when it restores a deleted object. `check` no longer reports a water count (XWCN) as a broken link. Reported by Krawphish37.
- **`edit --drop-master`, and `clean` when it drops an unused master, renumber the header's list of scenes and topics (TNAM)**, which older versions left as it was (read in the code, not run). What the game does with that list isn't known.
- **`clean` drops a master in the same run when the header's lists were all that still named it.** It now takes the records it removed out of the header's lists (ONAM, and since this version TNAM) before it looks at the masters. 0.36.1 kept such a master on the first run when ONAM listed a removed record, and dropped it on a second run.
- **`edit --set-text` stores the new text in Windows-1252, as the Creation Kit does.** 0.25.0 to 0.36.1 stored it as UTF-8, so a letter such as é may show wrongly in the game (not tested there). Plain English letters are the same in both. A text with a letter that Windows-1252 lacks is still stored as UTF-8, now with a WARNING.
- **`clean` can now drop masters that 0.36.1 kept,** because bytes that only look like a link no longer hold them. On a very large plugin with a master that looks unused this takes minutes (664 seconds on a 94 MB mod, where 0.36.1 took 131). `edit --drop-master` also accepts some plugins it refused before: a number in a text, or two numbers that overlap, no longer counts as a link.
- **`clean` stops on an out-of-date copy,** as `edit` does. With `SFMODCHECK_MIRROR` set, 0.36.1 and older could clean an older copy of the plugin with only a warning about the mirror. If you saw that warning, run `clean` again.
- **On Linux and macOS, `edit` finds a master whose file is spelled in other letter case than its name in the plugin's header** (`full.esm` for `Full.esm`). It refused with "isn't found" when the edit needed that master, by the code in 0.36.1 too. Tested on Linux; Windows was never affected.
- **`patch` removes the work folders that stopped runs left** (`patch-tmp-*`). `edit`'s message about an out-of-date copy now also says to close the program that has the plugin open.

## 0.36.1 (2026-12-23)

Ten new looks into a mod (what is near a spot, what skipped quest stages miss, who checks a stage, leveled list odds, name templates, many records at once, text slips, replaced game files, record flags and forbidden words), and fixes to `patch`, `check` and `release`.

**Rebuild your merged patches.** A patch made with 0.36.0 or older can hold links that point at the wrong mod's record, or lack a field that a mod sets (the first two items under Fixes). Run `patch` again with 0.36.1 for every patch you use.

**Check the plugins you cleaned.** `clean` in 0.36.0 and older could remove a record that did change something (the third item under Fixes). Compare each cleaned plugin with its original.

**Two exit codes change.** `patch` now ends with exit code 2 when it left records for you to do by hand or couldn't compare a plugin in full. And the PC game's archives no longer include Xbox or PlayStation ones, so a `check` or `release` that passed can now report a missing file.

### Example

Each new option on made-up plugins. Each block is part of the real output.

`cell --near-ref N_Trigger 5 --up 2 --down 1 --script N_VendorScript`:

    References (3):
        0.10  height +0.00  N_A_Uses [000828:Base.esm] ACHR base N_UsesTemplate [000809:Base.esm] (NPC_) at (0.10, 0.00, 10.00) temporary; script from template N_Template [000806:Base.esm]; added by Base.esm, winning copy in Base.esm
    RESULT: 3 references with script N_VendorScript within 5.00 of N_Trigger [000817:Base.esm]

`cell N_Room --at 0 0 10 2`:

    RESULT: 17 references within 2.00 of (0.00, 0.00, 10.00)

`find SQ_FragQuest --stage-effects all`:

    other quests' stages:
      SetStage(20) on SQ_Quest [000801:SqBase.esm] (property OtherQuest): stage 20

`find SQ_Quest --stage-checks 10`:

    RESULT: FOUND 1 record; 1 record checks stage 10 of SQ_Quest [000801:SqBase.esm] (1 s)

`find LO_List --odds 10`:

    100%  LO_A [000800:LoBase.esm], 1 on average

`find TC_Guard --template-chain`:

    Name: from one of 2 records, through the leveled list TC_Guards [000802:TcBase.esm]

`find --plugin TcBase.esm --npc-names`:

    TC_One [000800:TcBase.esm]: "Dock Guard"

`find --from records.txt`:

    RESULT: NOT FOUND (1 of 3 names; 2 records found for the others) (1 s)

`text Mod.esm --lint`:

    Mod.esm: BOOK M_Book [000800:Mod.esm] Text: "thier": did you mean "their"?; text: "They took thier maps to the the cove."
    RESULT: WARNINGS (2 findings in 9 strings)

`triage ExampleMod --fail-on-replaced d2.txt`:

    RESULT: NOT NAMED (1 replaced game file isn't named in d2.txt) <folder>\ExampleMod-triage-replaced.json

`flags marks.esm --record SFM_Quest`:

    record QUST 000803:marks.esm SFM_Quest: flags 0x00004000: Partial Form; form version 582

`forbidden-text NewCove-1.0.zip --words old-names.txt --allow allow.txt`:

    RESULT: FAIL (1 hit in 1 file or folder, 2 hidden by the allow list)

### What's new

- **What is near a reference or a point, inside buildings too.** `cell --near-ref <reference> <radius>` and `cell <cell> --at <x> <y> <z> <radius>` list what sits near a placed reference or a point, nearest first. Inside a building the distance is three-dimensional; in a worldspace it is flat, as with `--near`. `--up` and `--down` keep other floors out, and `--keyword` and `--script` keep only matching references.
- **What a run that skips a quest's stages misses.** `find <quest> --stage-effects <all | stages>` lists what each stage's script fragment does beyond the quest's own stages and objectives (quests and scenes started, things moved or enabled, globals, items and every other call), and joins the chosen stages into one list. Give the stages as `10`, `10-200` or `10-200,300`.
- **Which records check a quest stage.** `find <quest> --stage-checks <stage>` lists every record whose conditions check that stage: dialogue lines, scenes, packages, quests, perks, messages and the rest. Each entry names the place in the record, the condition in words, and what the stage does to it. `--stage-checks all` lists every checked stage with its counts. It reads conditions, not scripts.
- **What a leveled list can give.** `find <list> --odds <level>` shows what an item, NPC, ship or pack-in list can give at a player level: each result's chance, the chance of nothing, and which plugin added each entry. It follows nested lists. It names the entries that can never appear: the level is never reached, the chance is none, or the entry sits below one that always gives something in a list read from top to bottom. The odds take every condition as true, and the entries that have one are named.
- **Where an NPC's or a ship's name and parts come from.** `find <NPC or ship> --template-chain` follows the record's templates and prints the record that supplies each part (stats, factions, inventory, keywords and so on), with the chain to it. A template that is a leveled list counts as every record it can give. For a ship it prints the name at each level and the one the record says to use. `find --plugin <file> --npc-names` lists the name of every NPC in a plugin, and `find <list> --npc-names` does it for a form list or a leveled NPC list.
- **Look up many records in one run.** `find --from <file>` looks up every record a text file names, in one load of the load order: an EditorID, FormKey or console FormID per line, with `#` comments. `--from -` reads standard input. Each record prints as a single `find` prints it, and `--full` works too. The names that weren't found come last, with the reason, and the exit code is then 1. `--editorid-match` now goes with `--full`.
- **Typos and wording slips in the text players read.** `text <mod> --lint` looks for common misspellings, doubled words, a space before punctuation, brackets that don't match, and straight and curly quotes mixed. `--lint-only title-case` reports capitals inside quest objectives that aren't names in the plugin or its masters. `--lint-rules <file>` adds your own words and patterns to refuse, each with a message. Every finding is a warning unless you add `--lint-fail`, which ends with exit code 1. The built-in rules know English only, and they are a list of common slips, not a spelling checker.
- **Fail when a mod replaces a game file that its description doesn't name.** `triage <mod> --fail-on-replaced <text file>` lists the game files the mod replaces and ends with exit code 1 when the text file doesn't name one of them, or when something couldn't be checked. It also writes `<mod>-triage-replaced.json`. A script is named by its name, any other file by its file name.
- **New command `flags`: a plugin's header facts, and its record flags by name.** It prints each plugin's header (type, flags, form version, masters in order, record count beside the real count, next object ID, author, description, and the ONAM and INCC counts). It lists deleted records and partial forms, counts each record flag by record type, and shows one record's flags in every plugin given with `--record`. The same flag number means different things in different types, so names are per type, and a flag whose meaning isn't known is shown as its number.
- **New command `forbidden-text`: words that must not appear in a release or a project folder,** such as a mod's old name after a rename. `forbidden-text <input> --words <file>` searches file and folder names, text files, every field of every plugin record, string files, compiled scripts, and the files inside BA2s and archives. A hit ends with exit code 1, so it can gate a release. Files that hold no plain text, such as sounds, textures and menus, are searched by name only, and the RESULT line gives their number. When anything else couldn't be searched, the result says so and is never OK. `--allow <file>` hides known hits, and `--whole-word` and `--match-case` narrow the search.

### Fixes

- **`patch` no longer writes links that point at the wrong mod's record.** A plugin stores a link as a number that counts its own masters, so the number has to change when a record is copied into a patch with other masters. Mutagen, the library that writes the patch, does that for the links it knows. It keeps some fields as plain bytes, and those went into the patch with the old number: a placed object's Ship Arrival target (XSAD) and snap links (XSL1), an item's destruction data (DSDL), an enchantment's base (ENIT), a message's INAM and the keyword of a condition that runs on a linked reference are the ones run here. The link could then name a record of another mod, or of none. `patch`, `check`, `gap` and `conflict` all said `RESULT: OK`. It happens when the mod with such a field has its masters, or itself, at another place in its own list than in the patch's. `patch` now renumbers these links with BuildKit's list of them, and adds a master when only such a link needs it. When it can't tell which record a link means, it leaves the whole record out, lists it under "Not built" with the field and the plugin, starts the RESULT line with `RESULT: INCOMPLETE`, and ends with exit code 2. 0.15.0, 0.19.0, 0.25.0, 0.30.0, 0.34.0, 0.35.1 and 0.36.0 were run and have this fault; the versions between them very likely do too. **What to do:** build every merged patch again with 0.36.1. `patch check` now says `REBUILD` for a patch made with an earlier version (REVIEW `[old-version]`).
- **`patch` no longer drops a field it can't write.** Mutagen doesn't know every field: it reads past a spell's MDOB or a load screen's NNAM and never writes it. The patch then held the record without that field, so it undid the mod's value, and the run said `RESULT: OK` with no note. `patch` now counts the fields of each copy a record is made from, as Mutagen writes it and as the plugin file has it. When one is missing, or would be written empty (a reflection field, REFL, of more than 65,535 bytes), it leaves the record out with a line such as `NOT KEPT: Spell B_Spell [000801:Base.esm]: field MDOB from Late.esm can't be written`. The rest of the patch is written, the RESULT line starts with `RESULT: INCOMPLETE`, and the run ends with exit code 2. Copy such a record by hand in xEdit. 0.15.0, 0.19.0, 0.25.0, 0.30.0, 0.34.0, 0.35.1 and 0.36.0 were run and have this fault too (the empty REFL was run in 0.36.0 only). **What to do:** build every merged patch again with 0.36.1. Two values of a placed object can still change (Known limits in the README).
- **`clean` no longer removes a record whose only change is in a field Mutagen doesn't know.** It is the same fault in another place: the tool didn't see a spell's MDOB or a hazard's OPDS, took an override that changes only that field for a copy of its master (an ITM), and removed it with every proof passed. `check`, `summary` and `conflict` called the same record an ITM. All four now compare such fields as the plugin files store them, and count a link as the same when it points at the same record under another number. The same goes for a REFL of more than 65,535 bytes, which Mutagen reads as empty. `summary` lists the field among the changed fields, such as `SPEL MDOB`. 0.34.0, 0.35.1 and 0.36.0 were run and `clean` removes such a record. `check` and `conflict` call it an ITM in those and in 0.15.0, 0.19.0, 0.25.0 and 0.30.0. **What to do:** a plugin you cleaned with 0.36.0 or older may have lost such an override. Compare it with the original in xEdit, or clean the original again with 0.36.1. The same goes for ITMs you removed by hand because `check` or `conflict` named them.
- **A `patch` run that stops leaves your last patch as it was.** The new one is made in a temporary folder inside the output folder and moved into place at the end. Before, the new file was written straight over the old one. When another program has the old patch open, the run waits 2 seconds, then stops and names the file.
- **`patch` ends with exit code 2 when it left out records you have to do by hand.** It still writes the patch with the rest, and the RESULT line still starts with `RESULT: OK` (`RESULT: INCOMPLETE` for the two kinds of record above), but it now gives their number (`3 records not built, 2 to do by hand`). Before, such a run ended with exit code 0. **A script that runs `patch` now sees exit code 2 there:** read the start of the RESULT line to tell it from `RESULT: CANNOT BUILD`, which is exit code 2 as well. The navmesh info map and a change lost to a BlueprintShips file need nothing from you, so they don't count.
- **`patch` says when it couldn't compare a plugin in full.** Mutagen can't read some records, and a damaged plugin can't be opened at all. `patch` left out the conflicts such a plugin may touch, and its report didn't mention them. The run could end `RESULT: OK, nothing to patch` with exit code 0. The RESULT line now says `1 plugin not fully compared`, the report names each such plugin and what wasn't compared, and the run ends with exit code 2. A mod's own unreadable records don't count when no other plugin changes them, so they don't change the exit code. 0.35.1 and 0.36.0 have this fault; earlier versions weren't run.
- **One unreadable exterior cell no longer hides a plugin's other world records.** When Mutagen can't read an exterior cell, or a worldspace's persistent cell, it doesn't say which record it stopped at. sf-mod-check then lost every worldspace, exterior cell and object there in that plugin. It now finds the cell, leaves out only that one and names it, as it already did for an interior cell. `patch` builds the conflicts it left out before, and some load orders that stopped with `RESULT: CANNOT BUILD` now get a patch. **`check` now gives a WARNING for such a cell and checks the rest of the plugin.** Before, it ended with `RESULT: FAILED` and exit code 1. `clean` still refuses such a plugin.
- **`patch` names the plugin and the field when a field can't be read.** The row under "Not built" gave only Mutagen's error, such as `Specified argument was out of the range of valid values`. It now also says `Mutagen can't read WaterHeight in MyMod.esm's copy of it`.
- **`patch --pick` for a whole record gives the real reason when it isn't used.** On a record with a copy Mutagen can't read, the WARNING was a general one. It now names the plugin, as a pick of one field does.
- **`patch` no longer turns a weather's disabled cloud layers back on.** This happened when an earlier copy of the weather disabled all 32 cloud layers and a partial form held the other cloud data without that switch. The patch left the switch out, and the run ended `RESULT: OK` with no note. Such a weather is now listed under "Not built" with the plugin and the missing parts, and `find` has its `held in part:` line. The same goes for a package whose idle timer is 0 in the earlier copy. 0.36.0 has this fault.
- **`patch` builds a record whose partial form sets such a number to 0.** A partial form that held a package's idle animations whole, with a timer of 0, was refused as holding only part of them.
- **An Xbox or PlayStation archive no longer counts as one the PC game loads.** `check`, `release` and `ba2 find` took `MyMod - Main_xbox.ba2`, `- Textures_xbox.ba2` and the `_ps` and `_ps5` names as loaded on PC. A model, texture or script that was only in such an archive counted as there: `release` ended `RESULT: OK (0 problems, 0 to review, 0 warnings)`, `check` gave no missing-file finding, and `ba2 find` marked the Xbox archive with `<- wins`. Such a file is now missing, and the message names the archive that holds it: `only in MyMod - Main_xbox.ba2, which the PC game doesn't load`. The same goes for `conflict`, `lines`' voice files, and `release`'s voice files and the copy it gives DMMDeps. In `check`, `conflict` and `ba2 find`, an archive that an INI lists still counts as loaded.
  - **`release --stage` and `--tested` had the fault too.** With a file only in the Xbox archive, `--stage` said `stage matches the archives` and `--tested` said `script same as the tested build`. They now report it as missing, as they do when no archive holds it.
  - **Voice that only `- Main_xbox.ba2` or `- Main_ps.ba2` holds is a WARNING.** 0.36.0 took such voice as there. And a console voice archive (`- Voices_en_xbox.ba2`) is now checked with the other archives of its own platform. 0.36.0 counted the PC's archives for it.
  - **`triage` had the fault too.** With an attached script only in the Xbox archive, it had nothing to look at. It now gives the same LOOK as for a script that is nowhere, and names the archive. Its Files section no longer lists a console archive among the archives "the game loads with" a plugin.
  - **Who has the fault:** `check` in 0.6.0 to 0.36.0, `release` in 0.7.0 to 0.36.0, and `ba2 find` in 0.27.0 to 0.36.0. `release --tested` and `--stage` have it in 0.36.0; they came in 0.15.0, and earlier versions weren't run with them. `triage` has it in 0.15.0 to 0.36.0 (run: 0.15.0, 0.19.0, 0.25.0, 0.30.0, 0.33.0, 0.34.0, 0.35.0, 0.35.1 and 0.36.0); older ones weren't run. The other commands were run with a made-up mod in 0.6.0, 0.7.0, 0.10.0, 0.15.0, 0.27.0, 0.30.0, 0.35.1 and 0.36.0. **If your mod ships console archives, check it again with 0.36.1.**
  - **How this is known:** from the names the game's archives and the Creation Kit use. It is not proven by a run of the game.
- **`release --profile creations` knows a `_ps5` archive as a PlayStation one.** It took `MyMod - Textures_ps5.ba2` for a PC archive and asked for its Xbox twin, a PROBLEM.
- **`triage` reads a game archive again once it can be read.** When one of the game's archives couldn't be read (another program had it locked, or a permission was missing), the saved list of the game's files kept that answer after the cause was gone. Such a list is now built again.
- **`text` names a string it can't read.** Such a string was only in the log. It is now a `not read:` line of the plugin, and in `unread` in the JSON.
- **`check` no longer takes a snap link's number for a link.** A placed object's snap link holds a small number (up to 11 in the official masters). `check` read it as a link to one of the game's records, so a snap link with a higher number, such as 12, 14 or 20, was a false ERROR in the links check. No mod checked for this goes above 10.
- **`find --refs` no longer lists objects for a snap link's number.** It had the same fault: a search for the player's NPC record (`000007:Starfield.esm`) in `Starfield.esm` gave 709 records in 0.36.0, and 17 of them were placed objects with the number 7 in a snap link. It now gives 692.
- **`triage` finds the scripts of a plugin with ` - ` in its name.** For `MyMod - Patch.esm`, the scripts in `MyMod - Patch - Main.ba2` were reported as in neither the mod nor the game's archives. 0.36.0 has this fault; older versions weren't run.
- **`check` says when it ran out of memory.** On a large plugin the RESULT line could say `ArchiveException: BSA failed to parse for string file`, which blames a sound archive. It now says that it ran out of memory. The exit code is still 2.
- **`edit` stops when it would read an out-of-date copy of its plugin.** With `SFMODCHECK_MIRROR` set, a plugin in the Data folder is read from a copy. When that copy was older than the plugin (another program held the plugin open, or another sf-mod-check run was still updating the copies), `edit` only warned and built the new file from the older version. It now writes nothing, names the plugin and ends with exit code 2. Every other command still reads the older copy with the warning, and a plugin outside the Data folder is never copied. If you used `edit` with `SFMODCHECK_MIRROR` in 0.33.0 to 0.36.0 and saw a "mirror" warning, run it again.

## 0.36.0 (2026-12-22)

`check` finds two more kinds of mistake that the game doesn't forgive (a quest fragment's cast to a script the quest lacks, and a copied dialogue topic), every command's options are now one declared table that `commands --json` prints, and `ba2 extract` writes textures. Mutagen stays at 0.55.0; BuildKit moves to 0.9.1 and the DMMDeps pin to v0.4.5.

**A plugin that was OK in 0.35.1 can now FAIL with exit code 1**, and so can a zip that passed `release`.

### Example

A made-up mod whose quest has a fragment script made for another quest, and a topic copied from a master with the original's list of lines. 0.35.1 says `RESULT: OK, 0 errors, 1 warnings`. `sf-mod-check check MyMod.esm --data . --no-hints` in 0.36.0 (the summary line, then):

    ERROR [topic-info-list] MyMod_CopiedTopic [DIAL:000809:MyMod.esm]: its list of lines (TIFL) names 1 line that belongs to another topic: 000802:TestTalk.esm (in topic 000801:TestTalk.esm)
    ERROR [quest-fragment-cast] MyMod_RewardQuest [QUST:000808:MyMod.esm]: fragment script MyMod:QF_Reward casts the quest to MyMod:OtherQuest (stage 10), but the quest carries MyMod:RewardQuest, so the cast gives None and the calls through it fail
    WARNING [dialogue] MyMod_CopiedLine [INFO:00080A:MyMod.esm]: response 1 has Emotion 00000000 (the official masters use FFFFFFFF for none, or an emotion keyword)
    RESULT: FAILED, 2 errors, 1 warnings (MyMod.esm: 11 records, 12 links, 3 with no type to test; 4.9 s)

### What's new

- **Rule `quest-fragment-cast`.** A stage fragment that casts the quest to a script it doesn't carry (or a child of one) is an ERROR, a WARNING when the fragment tests the cast first or never calls through it, and a NOTE when a script can't be found or read. `check`, `release` and `triage` run it (`triage`: a LOOK). The two quest-stage WARNING rules (`quest-stage-unset`, `quest-stage-missing`) still run only in `check`.
- **Rules `topic-info-list` (ERROR) and `topic-group-shared` (WARNING)** for a copied dialogue topic. A topic whose list of lines names lines of another topic fails; a group header with lines of its own that still links a master's shared line is a WARNING.
- **`sf-mod-check commands [--json]`** lists the commands; `--json` prints every command, option and exit code in the PMT command list v1 format. Each command reads its options from the same table. A 0.35.1 exe answers `commands` with exit code 2.
- **`ba2 extract` writes textures from texture archives** as complete `.dds` files (exit 2 before). `ba2 list` now gives a texture's size with that 148-byte header.
- **`ba2 find` matches a bare file name in every folder.** A pattern with no folder that doesn't start with `*` is matched against the whole file name, so `meshes*` now matches only names that start with "meshes" (`meshes\*` lists the folder as before).

### Fixes

- **`check` tests the record type of links it passed over without a word.** A recipe that makes a quest, or a weapon, an object template or an object mod that names a quest as an object mod, ended `RESULT: OK` with no finding. The same went for linked references, enable parents and other links to a placed reference, a snap template's base object, and a Story Manager node's parent. Such a wrong link is now an ERROR. 0.35.1 has the fault, and so does every older release tried, back to 0.15.0. **Check every mod you checked with 0.35.1 or older again with 0.36.0.** Those versions didn't test the type of these links, so their `OK` says nothing about them. Links in fields that may hold any record (a form list's entries, a script property) still have no type to test, and the summary and RESULT lines now count them: `12 links, 3 with no type to test`.
- **`check` knows which record types belong in each field, not only in each kind of link.** A type that the official masters use in one field was accepted in every field of the same kind, so a weapon's quality mod could be an NPC, a door's teleport link could name the door's base record, and a dialogue line's shared line could be a quest, all with `RESULT: OK`. Each is now an ERROR that names the field. 0.35.1 has this fault too (older versions weren't run).
- **A wrong type that was a WARNING is now an ERROR**, so `check` ends `RESULT: FAILED` with exit code 1 where 0.35.1 said OK: a placed object whose base is a quest, a recipe whose required perk is a weapon, or a weapon's skill that is a spell. It stays a WARNING only where the field takes a group of types (an item, a placeable object), Mutagen's list for it is known to be incomplete and the type is a likely one. The line then says "This may be right", and why. Such a type can be new as a WARNING too, where 0.35.1 said nothing.
- **`patch` no longer writes a default value over a field that a partial form leaves out.** When the winning copy of an item was a partial form without a size, the patch got the size 0, 0, 0 to 0, 0, 0 and the run ended `RESULT: OK`. The same happened to every field Mutagen never gives as empty, such as a light's field of view, a description or a dialogue topic's priority. The patch now checks whether the partial form's file really holds the field. If it doesn't, the earlier copy's value stays, and a default value the file does hold (a size of zeros, a field of view of 90) is used. A plain 0, a false or an empty list that a partial form sets still counts as left out, as before (Known limits in the README). `conflict`, `find` and `summary` do the same. 0.35.1 has this fault, and so do 0.19.0, 0.28.0, 0.33.0 and 0.35.0 (the others weren't run). **If you use a merged patch built with one of them, build it again with 0.36.0.** None of the 143 partial records in the 172 plugins checked on 2026-12-22 has such a field.
- **`patch` doesn't build a record when a partial form holds only part of a field.** Some fields are made of several subrecords: a model is its mesh, light layer and material swaps, a map marker its flags, name and type. When a partial form held only an item's light layer, the patch wrote the item without its mesh and the run ended `RESULT: OK`. Such a record is now listed under "Not built" with the plugin and the missing parts, and the RESULT line says so: `1 records not built (1 because a partial form holds only part of a field)`. `find` has a `held in part:` line for it, and `find --full` marks the missing parts, which it showed as empty or 0 before. 0.35.1 has this fault (older versions weren't run). **If you use a merged patch built with 0.35.1 or older, build it again with 0.36.0.** None of the 143 partial records in the 172 plugins checked on 2026-12-22 holds part of a field.
- **`patch` doesn't put a cell, worldspace, topic or quest in the patch when Mutagen can't read the copy the game uses.** A changed object or dialogue line needs its cell, worldspace, topic or quest in the patch. When the last mod's copy of that parent was one Mutagen can't read, `patch` wrote that cell, worldspace or quest with hardly more than its EditorID. The report called it "the record as the game uses it today", the run ended `RESULT: OK`, and the patch undid the mod's copy. (For a topic the run ended `RESULT: FAILED`.) The object or line is now listed under "Not built", with the plugin whose copy can't be read. When only one field of that copy can't be read, the row gives Mutagen's error text and not the plugin, and an unreadable exterior cell gets no row at all (README, Known limits). 0.35.0 and 0.35.1 have this fault; 0.33.0 and 0.34.0 made no patch in the same tests. **If one of the two built your merged patch, and its load order has a plugin with an unreadable record of these types, build it again with 0.36.0.** None of the 172 plugins checked on 2026-12-22 has one.
- **A field `--pick` isn't used on a record with a copy Mutagen can't read.** `patch` built such a record of any other type (an item, for example) from the copies it could read, without the unreadable one. The run ended `RESULT: OK`, and the patch undid what that copy changed. The pick now gets a WARNING that names the plugin. 0.35.0 and 0.35.1 have this fault; 0.33.0 and 0.34.0 stopped with an error in the same test. **If you built a merged patch with a field `--pick` in one of the two, build it again with 0.36.0 and look for that WARNING.**
- **`release` reads a zip whose game files sit under a `Data` folder** (beside files such as a README) as it reads a flat zip, including `--stage` (whose folder may have the `Data` folder too), `--tested`, loose sound banks, DMMDeps and the Papyrus lint. Such a zip's loose sound banks now get `sound-bank-manifest-missing` and `sound-bank-name`, which never ran on them, and `root-md` looks in the `Data` folder, not beside it. It could report files as missing that the zip holds.
- **On Linux and macOS, `release --tested` reads a loose script whose folder or file name has capital letters.** It reported such a script as unreadable (a PROBLEM), in 0.35.1 too.
- **`edit --set-light` and `clean`'s light-slot verdict count a record stored past the end of the master list as the plugin's own.** `edit --set-text` finds such a record by its FormKey or console FormID, and `diff` and `release --moved-since` compare such a reference.
- **`find --where` and `summary` read a 0 or false in a partial copy's optional field as set.**
- **A record with a field Mutagen can't read is named.** `check`, `conflict`, `find --refs` and `clean` read every field of every record once, so a plugin can get a new `read` WARNING. The record stays in the read. A field Mutagen drops without an error is still not found.
- **Records Mutagen can't read are counted apart from load-order problems** ("N records not read in full"). Scripts that read `loadOrderProblems` for them must read `recordsNotRead` now.
- **A plugin that loads a master with a header list over 65,535 bytes is now checked.** 0.35.1 said the master "is damaged". (BuildKit 0.9.1.)
- **`conflict` and `ba2 find` stop with exit code 2 when an `--ini` file isn't there**, as `check` does, so a command that ran in 0.35.1 can now stop. `ba2 find --log` refuses the `--ini` file.
- `release --moved-since` gives a NOTE for a release without a plugin, not a WARNING or PROBLEM.
- `gap` and `patch check` say "(it was given an empty value)" for an empty option value, as the other commands do. `gap`'s help and messages say that Mutagen 0.55.0 loses the same fields as 0.54.4.
- `find --full` on a cell lists its `Ownership` first, so a long tree's cut doesn't hide the owner. A quest Mutagen can't read is marked a partial form, so `find` says so. When a repaired copy of a plugin can't be made, it is read as before.
- `lines --type` without a value suggests `--type Combat`; it suggested `LCTN`, which `lines` refuses. `text --out` without a value suggests a file name.
- `find --help` says where `--full` and `--stages` take a partial form's missing fields from.

### `release --dmmdeps`

- The pinned build is DMMDeps v0.4.5 (`dmmdeps-fat.exe`); older builds are refused. A shipped file on DMMDeps' warn list, or one that replaces a master mod's copy, gets one REVIEW, not two. The scene-quirk list is learned once again after the upgrade.

### Changes for builders, and speed

- The release zip is now built on Windows.
- `conflict` takes longer on a large load order: about 24 percent more wall time and 31 percent more CPU time in two alternating pairs of runs on a busy PC. The full field read adds at most about 7 percent to a `check`. `triage`'s search for what names a replaced game file adds 10 to 20 seconds.

## 0.35.1 (2026-12-18)

A fix release: Bethesda's own plugins now load in the order the game uses.

### What's new

Every command that reads a load order (`conflict`, `find`, `overrides`, `patch`, `cell`, `lines`, `scenes`, `triage`, `clean` with a load order and the others) now loads the files the game loads without Plugins.txt in the game's own order: Starfield.esm, Constellation.esm, OldMars.esm, ShatteredSpace.esm, SFBGS00D.esm, SFBGS050.esm, SFBGS003.esm, SFBGS004.esm, SFBGS006.esm, SFBGS007.esm, SFBGS008.esm, SFBGS047.esm. Bethesda's Creations (such as the Trackers Alliance ones), then the mods, then the BlueprintShips files follow, as before.

Up to 0.35.0 the order was Starfield.esm, Constellation.esm, OldMars.esm, SFBGS007, SFBGS008, SFBGS006, SFBGS003, SFBGS004 and ShatteredSpace.esm, with SFBGS00D, SFBGS047 and SFBGS050 after the Creations that Plugins.txt lists, by name. So Terran Armada (SFBGS050.esm) loaded after SFBGS003 and SFBGS008, and a record that SFBGS050 and SFBGS008 (or SFBGS003) both hold showed SFBGS050's copy winning, where the game uses SFBGS008's.

### Example

`sf-mod-check find CityCydoniaMainLevel --versions` on a real load order (the mod's name made generic). Before, the copies were listed as SFBGS008, SFBGS003, SFBGS050; now:

    versions: 5 copies, the last one wins
      1. Starfield.esm: defines it
      2. SFBGS050.esm (partial form): built on Starfield.esm, no changes
      3. SFBGS003.esm (partial form): built on Starfield.esm, no changes
      4. SFBGS008.esm: built on Starfield.esm, 2 changes
      5. MyPatch.esm (winner): built on Starfield.esm, 3 changes

### How we know

- The running game's own load-order slots (an SFSE plugin's log from 2026-11-18) give full slots 00 Starfield, 01 ShatteredSpace, 02 SFBGS00D, 03 SFBGS050; medium FD00 SFBGS003, FD01 SFBGS006; light FE000 SFBGS004, FE001 SFBGS007, FE002 SFBGS008, FE003 SFBGS047. Each size has its own slots, and these follow the one list above.
- SFSearch 2.6.3 uses the same list, read from the game's memory, and its load order matched that log slot for slot.
- Not proven: that the game picks a record's winner by this one list across full, medium and light files. The slots follow it, so it is the likely rule.

### Fixes

- **Bethesda's own plugins load in the game's order** (above). On a real 169-plugin load order, 53 records are held by two or more Bethesda files besides Starfield.esm, and 40 of them change winner among Bethesda's files (26 cells, 7 locations, 6 worldspaces and 1 navigation mesh info map, all in SFBGS003, SFBGS008 and SFBGS050; SFBGS008 or SFBGS003 now wins where SFBGS050 did, and SFBGS008 where SFBGS003 did). 20 of the 40 are also overridden by a mod, which still wins.
- **A console FormID of a record in SFBGS003, SFBGS006, SFBGS004, SFBGS007 or SFBGS008 names the record the game means.** Their medium and light slots were swapped (SFBGS006 had FD00 and SFBGS003 FD01; SFBGS007, SFBGS008 and SFBGS004 had FE000 to FE002). Real run: `find FD000CA1`, the Trackers Alliance HQ location as the game numbers it, found a placed reference in SFBGS006.esm in 0.35.0 and now finds SFBGS003TrackersAllianceHQLocation. The full slots (00 to 03) were already right.
- `find --versions` and `overrides --records` list Bethesda's copies in the new order, and "built on" can name another master: a mod with both SFBGS003 and SFBGS008 as masters is now built on SFBGS008's copy, which loads later.
- `conflict` on that load order gives the same results apart from one entry: Akila City's location record (CityAkilaCityLocation), where a mod's added enable point references match SFBGS003's copy. Terran Armada's entries there were "forwardable" (a patch could restore them) and are now "a choice", because the mod's nearest master copy is now SFBGS008's, whose list differs. The ITMs, lost-change counts and every other entry are the same.
- Only the order changes: a Plugins.txt line that turns off SFBGS00D.esm, SFBGS047.esm or SFBGS050.esm still leaves that file (and its BlueprintShips file) out, as in 0.35.0, and a line can't turn off the other files on the list, as before.

## 0.35.0 (2026-12-17)

A fix release. The tool stays on .NET 10 and Mutagen 0.55.0; the DMMDeps pin moves to v0.4.4.

### Fixes

- **`release --dmmdeps` no longer reports a false PROBLEM for a game file.** A file DMMDeps matched from its cache that the zip doesn't ship (a vanilla script, say) counts as found when the game's or a master's archives hold it. The "counted as found" NOTE no longer counts files that stay a PROBLEM.
- **`triage` counts a record whose FormID names a master index past the end of the plugin's master list as new**, as `check` and `summary` do (it said "0 new" where `summary` said 23). The WARNING for such records now adds that Starfield numbers full, medium and light masters separately.
- **`clean` undeletes a deleted placed reference whose master version comes from a light or medium master** (or any master whose FormIDs the plugin writes another way). It renumbers that version's FormIDs for the plugin's master list, changing only the values Mutagen reads as links, and the proofs check the result. A value it can't tell from a FormID still leaves the reference deleted, with the reason.
- **`check`, `conflict` and the other read commands go on past a record Mutagen can't read.** They used to stop on the plugin, or skip a whole record group. They now leave out each such record, as `clean` does, and name it in a WARNING (up to 10 named, all in the log); in the load-order commands it is also a load-order problem, and `conflict` doesn't compare that record in any plugin (it counts it as not compared). `triage` doesn't look for unused masters in such a plugin, since a record left out may hold the only link to one. Plugins that stopped reading now show their full findings: on one real load order `conflict` found 10 more ITMs (each checked byte for byte against the record it overrides) and took about 13% longer. A localized plugin read from a repaired copy no longer loses its text.
- `release --dmmdeps` follows DMMDeps v0.4.4: the pinned build is the v0.4.4 `dmmdeps-fat.exe`, and a v0.4.3 exe is refused. The refusal now says the SHA-256 it shows is the given file's.
- **`release --dmmdeps` and `triage --manalyze` start the tool when given just its file name** (`--dmmdeps dmmdeps-fat.exe` in the folder that holds it) or a relative path with forward slashes. Both used to say the tool "could not be started".

### Changes for builders

- SharpCompress 0.50.12 and K4os.Compression.LZ4 1.3.10; test packages Microsoft.NET.Test.Sdk 18.13.0, xunit 2.9.3 and xunit.runner 4.0.2.
- The CI workflow pins `actions/checkout` (v7.0.1) and `actions/setup-dotnet` (v6) by commit SHA.

### Example

`sf-mod-check check MyMod.esm` on a plugin with one armor Mutagen can't read (made-up names):

    WARNING [read] Mutagen can't read 1 record of this plugin (1 ARMO), so sf-mod-check left it out and didn't check its contents or changes: ARMO 01000800 MyModArmor (FLLD: Expected things to be read.). xEdit and the Creation Kit may read it; the game's handling is not proven

## 0.34.0 (2026-12-15)

`sf-mod-check` gains `clean`, a mod cleaner that does xEdit's Quick Auto Clean and then more. The build moves to .NET 10 and Mutagen 0.55.0.

### What's new

- **`sf-mod-check clean <plugin | mod archive | folder>` cleans a plugin into a new folder** and never changes the original. It removes ITMs (repeating until nothing changes), undeletes and disables deleted placed references the way xEdit does, drops masters nothing uses any more and sets the header's ONAM list, record count and next ID right. It works on full, medium and light plugins. A cleaned plugin is kept only when three proofs pass (diff, gap, check).
- **Opt-in fixes beyond xEdit:** `--restore-deleted` (deleted records that aren't placed references come back from the master, with what uses each), `--restore-navmesh` (the same for navmeshes, warning when the mod adds its own navmesh in that cell) and `--remove-noise` (placed references changed only by a nudge under 0.001).
- **Reports.** Every run writes `clean-report.md` and `clean-report.html` (what was fixed and why, what cleaning gives back when you give a load order, accidental edits, the light-slot chance, and a section for the mod's author), plus a `<plugin>.clean.json` receipt per kept plugin; `--json` prints the same facts and `--preview` writes only the reports. For someone else's mod the report says to send it to the author and not to upload the cleaned copy.
- **A load order as input:** `--plugins` or `--mo2` with a plugin shows what cleaning gives back; with `--all` it cleans every active plugin that isn't official and has something to fix.
- **`Clean a mod.cmd`:** drop a plugin or a mod zip on it to run `clean` without typing and open the report.
- **`find --refs` counts perk-activity links.** A perk's activity holds the records it works on as decimal FormIDs in its "Stream" fields, and `--refs` missed them. Real run on Starfield.esm: BoostpackFuel now has 48 referrers, with Skill_BoostPackTraining among them. Links held in script properties of plugins Mutagen can't read (for example drones.esm) are still missed.
- **`release --dmmdeps` follows DMMDeps v0.4.3.** The list of generated names is current, entries for names DMMDeps doesn't ship are dropped, and a gap that v0.4.3 closed is retired.

### Fixes

- `check` finds an ITM whose record is stored compressed while its master's isn't (the compressed flag was still compared).
- `edit --drop-master` refuses to drop a master when a perk activity's "Stream" text names a form of that master or of a master after it: those IDs are text, so the renumbering can't rewrite them. `clean` keeps such masters too.
- `check` no longer stops at a placed reference that Mutagen can't read (an empty BFCB component, for example): the ITM step reports it as an ERROR and the check finishes, and its summary says "ITMs not checked" instead of "0 ITM".

### Changes for builders

- The public build uses the BuildKit 0.8.0 package from nuget.org (Mutagen 0.55.0) and targets net10.0, so **building from source needs the .NET 10 SDK**. The public lock files, `global.json` and CI moved with it. The field priorities were regenerated on Mutagen 0.55.0.
- Mutagen 0.55.0 refuses a few real plugins that 0.54.4 read without error; `check` reports those as unreadable and goes on, as before.

### Example

`sf-mod-check clean MyMod.esm` on a real plugin (renamed MyMod.esm; paths shortened, long lines cut with ...):

    sf-mod-check 0.34.0 clean: MyMod.esm (plugin)
    MyMod.esm:
      deleted refs undeleted and disabled: 51 (51 REFR)
      ITMs removed: 1 (1 REFR) in 1 pass
      masters dropped: SFBGS006.esm
      header: record count 1004 -> 1003; 1 ONAM entry removed
      proof diff: passed: only the intended changes: 2 header changes, 1 record removed (each re-proved), 51 records undeleted (each re-proved), ...
      proof gap: passed: no new loss (0 error(s) and 10 warning(s), all in the input too)
      proof check: passed: no new ERROR or ids/header WARNING (0 error(s) in all, each in the input too); 0 ITM(s) left, 1 in the input
      kept MyMod-cleaned\MyMod.esm (17.4 s), receipt MyMod.esm.clean.json
    RESULT: CLEANED (1 cleaned; output folder: MyMod-cleaned)

A second run on the cleaned copy finds nothing to fix: `deleted refs undeleted and disabled: 0`, `ITMs removed: 0`, `header: unchanged`.

## 0.33.0 (2026-12-11)

`sf-mod-check` can now read plugins from a copy of your Data folder, so Vortex or another mod manager can change mods while a long run works.

### What's new

- **`SFMODCHECK_MIRROR` makes every command read plugins from a copy.** Set the environment variable to a folder (outside the Data folder) and each run first brings a copy of the Data folder's plugins (`.esm`, `.esp` and `.esl` at its top) up to date there, then reads from the copy. The Data folder is touched only for that quick copy, so a mod manager can rename, replace or delete a mod's plugin while `conflict`, `triage` or `check` is still running; until now it failed with "used by another process" (or sf-mod-check failed to open a plugin the manager was changing). Archives, loose files, INIs and text strings are still read from the Data folder, and a plugin you name by hand inside the Data folder is read from its copy. Unset, nothing changes.
- **How the copy works.** One subfolder per Data folder (a hash of its path, with a `source.txt`). A plugin is copied again when its size or modified time differs, the copy takes the plugin's modified time, and a copy whose plugin is gone is deleted. The first run copies about 3.5 GB (the base game and its DLC) and prints progress; later runs copy only what changed. One summary line on stderr (not with `--quiet`) and in the log says what was copied.
- **A plugin that can't be copied** (another program holds it open) is tried 3 times over about 5 seconds; then the run reads the older copy and warns, naming the plugin, or with no older copy warns and goes on without it. A lock file keeps two runs from copying at once: the second waits 10 seconds, then reads the copy as it is (with a warning) if every plugin has one, else waits up to 15 minutes for the first run.
- **A bad value stops the run:** a path that isn't a usable folder, a folder inside the Data folder or one that holds it, or a folder that can't be created or written, stops every command with exit 2; the first prints `RESULT: CANNOT CHECK (SFMODCHECK_MIRROR is not a usable folder path)`.
- The README and AGENTS.md describe it next to the caches.

### Example

`sf-mod-check conflict` on a Data folder of 161 plugins (3.45 GB), `SFMODCHECK_MIRROR` set, the first run (a run of 73 seconds in all; the plugins were already in the system's file cache, so a first copy from disk takes longer):

    mirror: copying 161 plugins (3.45 GB) from <Data> to <mirror>\28e32af0c87c; later runs copy only what changed
    mirror: 100% done, 3.45 GB copied in 1.2 s
    mirror <mirror>\28e32af0c87c: 161 copied, 3 removed, 0 unchanged (source <Data>)

A later run with one plugin held open by another program (that plugin was changed since the copy):

    warning: mirror: can't copy <name>.esm from <Data> (The process cannot access the file '<Data>\<name>.esm' because it is being used by another process); this run reads the older copy, modified 2026-08-24 15:49:20 UTC
    mirror <mirror>\28e32af0c87c: 0 copied, 0 removed, 160 unchanged, 1 not updated (older copy used) (source <Data>)

Renaming a loaded plugin in the Data folder 12 seconds into the same `conflict` run:

    0.32.0 (no copy):     mv MyMod.esm MyMod.esm.renamed  ->  Device or resource busy
    0.33.0 (copy on):     mv MyMod.esm MyMod.esm.renamed  ->  done; the run went on and finished, exit 0

## 0.32.0 (2026-12-11)

Three wrong answers in `find` are fixed, and `triage` gains two new sections: what a mod's replaced game files change and what names them, and the mod's menu files.

### Fixes: three wrong answers in 0.31.1

DLC and update plugins (and some mods) override records as partial forms, which hold only the fields they change; the game keeps the earlier copy's value for the rest. A new test runs every `find` option that reads record fields against a made-up partial form, and it found three options that read only the winning copy. Each now takes a field the partial copy leaves out from the newest earlier copy that holds it, as the game does.

- **`find` showed a record with no name and almost no fields when a DLC overrides it as a partial form.** You met this on any lookup of such a record, for example `find COM_Companion_SarahMorgan` with Shattered Space or Terran Armada installed: 0.31.1 printed the quest with no name and two fields, with no aliases, stages or quest type. Shattered Space and Terran Armada ship partial copies of many vanilla records, so this hit a lot of lookups. The heading, the fields block and `--json` (`name`, `editorId`, `fields`, `entries`) now show the values the game uses, and a new `partial form:` line names the plugin they came from (`--json`: `winnerPartial`, `fieldsFrom`). Every other `find` option prints the same heading, so they show the name again too.
- **`find --full` left out every field a partial winning copy leaves out.** The full tree now holds the game's values in the same way.
- **`find --navmesh` said "the record has no NVNM subrecord" for a partial navmesh with no geometry** (and "0 entries" for a partial navmesh info map with none), though the game keeps the earlier copy's. It now reads the earlier copy and says so in a `note:` line (`--json`: `partialWinner`).

`--layout` and `--raw-diff` still show the copy as the file stores it, as their help says, and the `partial form:` line tells you that copy is partial.

### What's new

- **`triage` shows what each replaced game file changes and what in the game names it.** The Replaces vanilla section used to say only that a mod file replaces one of the game's. Now it reads the game's copy from the game's archive and compares the two: for a file that reads as plain text (`.agx` graphs, `.afx`, `.xtbl`, animation lists), the lines the mod adds and removes, with line numbers (cut at 200 lines per file, with a count of the rest); for a binary file, both sizes and whether it is the same. It lists the records of the game's official masters and of the mod's own plugins that name the file (a door's animation graph, a model path, a script), the game's animation files and the mod's own files that name it, and for an animation list the graph it belongs to and the records that name that graph. What it can't trace (sounds by ID, textures through materials) is named, not guessed. Three new tables in the text, JSON and HTML reports; no new LOOKs. README "Look over a downloaded mod" says more.
- **`triage` reads a mod's menu files (`.swf` and `.gfx`).** A new section, "Menu files (SWF)", shown only when the mod ships one, loose or in its own archive. Each file is unpacked (stored plain, zlib-compressed or LZMA-compressed) with sf-mod-check's own reader and compared with the game's copy at the same path: the same bytes, the same once unpacked, or how many bytes differ (and where, when the size is the same); the frame rate and SWF version of both; and the class, symbol, imported-file and string names one copy has and the other lacks (up to 200 per side, with a count of the rest). It also lists the network names each file holds (`URLLoader`, `URLRequest`, `URLStream`, `Socket`, `XMLSocket`, `NetConnection`, `navigateToURL` and the like, web addresses, and the UseNetwork flag), each with whether the game's copy has it too. A file with no game copy is called a new menu, and its classes and symbols are listed. Three new tables; a LOOK only for network names the game's copy lacks and for a file that can't be read as a menu file (one over the 64 MB limit says so). It adds well under a second.

### Other fixes

- **`check --ini` with a file that isn't there stops with exit 2** and names it. It used to skip it with only a log line and report OK, so a mistyped INI name checked the assets without that INI's archives.
- **`find --stages` no longer stops on a FormKey reused as another record type** under a partial quest (an InvalidCastException, exit 2); the walk back for stages, objectives and script data stops at that copy, as it does for the fields.
- **A persistent flag flip plus a move to another cell is listed again** by `release --moved-since` and `diff`. 0.31.1 ignored the cell whenever the flag flipped; now only when the reference stays in the same world and one build has it under that world's persistent cell, where the flag alone puts it. A flip plus a move into an interior or another world is listed.

### Example

`find COM_Companion_SarahMorgan` with Shattered Space and Terran Armada (SFBGS050.esm) loaded:

    0.31.1:  COM_Companion_SarahMorgan [009E99:Starfield.esm] QUST
               winner: SFBGS050.esm (Terran Armada DLC)
               fields:
                 QuestSubGroupTriggerSpecs: {AllRecordTypes=(4 entries), TriggeringRecordTypes=(3 entries)}
                 VirtualMachineAdapter: {Fragments=(13 entries), ...}
    0.32.0:  COM_Companion_SarahMorgan [009E99:Starfield.esm] QUST "Companion - Sarah Morgan"
               winner: SFBGS050.esm (Terran Armada DLC)
               partial form: the winning copy in SFBGS050.esm (Terran Armada DLC) is a partial form (flag 0x4000)
                 that holds only the fields it changes; the game keeps the earlier copy's value for the rest, so
                 find shows those from Starfield.esm
               fields:
                 DialogConditions: (1 entry)
                 Aliases: (5 entries)
                 ...
                 QuestType: QuestTypeActivities [0475F8:Starfield.esm]

A mod that replaces the game's airlock door graphs, which a by-hand diff on 2026-11-26 found changes `AnimSpeed` in two shared door graphs:

    0.31.1:  NOTE  meshes\: 2 .agx files under meshes\ that replace the game's own (...): the game uses these copies instead
    0.32.0:  ...\simpleopenclose_base01.agx | removed | 294 | <prop> <type>1</type> <value>AnimSpeed</value> </prop>
             ...\simpleopenclose_base01.agx | added   | 294 | <prop> <type>1</type> <value>3</value> </prop>
             NOTE  ...\simpleopenclose_base01.agx: ... adds 2 lines and removes 2 lines (...). 3 of the game's
                   animation files name it (...\containercapacity.agx, ...\simpleopenclose01.agx, ...)

A mod that ships an edited copy of the game's mission menu (a run on 2026-12-10):

    0.31.1:  NOTE  data\...- main.ba2: holds 2 .swf files under interface\ that replace the game's own (...)
    0.32.0:  NOTE  data\...- main.ba2: interface\missionmenu.swf: a menu file (SWF version 12, stored zlib-compressed,
                   786,169 bytes unpacked, 30 frames a second). Compared unpacked with the game's copy (in Starfield -
                   Interface.ba2, ...): the same size, and 8 bytes differ, from offset 737,719 to 737,726. Its class,
                   symbol and string names are the same as the game's copy's. Network names: URLLoader, URLRequest,
                   which the game's copy has too.


## 0.31.1 (2026-12-10)

A fix release for two wrong answers found in a full review of 0.31.0.

### Fixes

- **`find --stages` no longer lists 0 stages for a quest a DLC overrides with a partial form.** Shattered Space and SFBGS050 carry partial copies of six vanilla quests (four are companion quests). 0.31.0 read only the winning copy, so it printed no stages and no objectives and said the fragments never run. Now the stages, the objectives and the script data each come from the newest copy that holds them, as the game merges a partial form, and the text and `--json` (`stagesFrom`, `objectivesFrom`, `scriptsFrom`, `winnerPartial`) name where each came from.
- **A persistent flag turned on or off is no longer a moved reference.** `release --moved-since` and `diff` listed a reference whose flag flipped at the same spot as "0.00 m; cell X -> persistent cell", which is a FAIL with `--moved-as-problem` whose advice (a new FormID) was wrong. A cell change now counts only when the flag is the same in both builds; a flip plus a real move is still listed.
- **`release --moved-since` says so when no check ran.** When no release plugin has a plugin of the same file name in the older build, it is one finding at the requested level (WARNING, or PROBLEM with `--moved-as-problem`), not only a NOTE.
- **`check` and `conflict` never write `--log` over an `--ini` file**, whatever its name (exit 2, the RESULT line names the reason).
- **`find --raw-diff` prints a record type tag safely.** A control character in the record type on the `header type` line is escaped like the other tags.

### Example

`find COM_Companion_SarahMorgan --stages` with Shattered Space and SFBGS050 loaded:

    0.31.0:  stages: 0 (from the winning copy in SFBGS050.esm, which overrides Starfield.esm, ShatteredSpace.esm)
    0.31.1:  stages: 26 (from Starfield.esm: the winning copy in SFBGS050.esm is a partial form that holds no stages; SFBGS050.esm overrides Starfield.esm, ShatteredSpace.esm)
             objectives: 1 (from Starfield.esm: the winning copy holds no objectives)


## 0.31.0 (2026-12-10)

### What's new

- **`check` and `release` take `--editorid-prefix <prefix>` and `--editorid-exceptions <file>`.** Every record the plugin adds (not an override) whose EditorID doesn't start with the prefix (letter case counts) is one ERROR `[editorid-prefix]`; records with no EditorID are only counted, and one line before RESULT gives the counts. In `release` each such record is a `plugin-check` PROBLEM in every profile, each plugin's counts are a NOTE, and an exceptions line that matches no record in any plugin of the run is a WARNING. The exceptions file is read only when you name it: one EditorID per line, a line ending in `*` covers every EditorID that starts with the rest, `#` starts a comment, UTF-8 with or without a BOM. `--editorid-exceptions` without `--editorid-prefix`, an empty prefix or one with spaces, and a missing or non-UTF-8 file stop the run with exit 2. README "What it checks" and AGENTS.md say more.
- **`release --moved-since <older build>` finds moved persistent references.** A persistent reference the plugin adds that kept its FormID but moved since the older build (a plugin, a `.zip`, `.7z` or `.rar`, or a folder), by more than 0.01 m, a rotation axis by more than 0.01 radians, or to another cell, is a WARNING `[moved-ref]` (a PROBLEM with `--moved-as-problem`). A save that has seen the reference keeps its old place, so the move does nothing for players who already have the mod: give the reference a new FormID. Each plugin's counts are a NOTE. `diff` now always lists these references under "persistent references moved" and in `--json` as `moved_references` (schema number unchanged).
- **`find --raw-diff` compares each override with the copy it overrides, subrecord by subrecord, from the bytes.** It names which subrecords were added, removed or changed (no values are printed) and works on records Mutagen can't read. With `--plugin` it covers every override in a plugin. README "Look up a record" has an Example.
- **`find --navmesh` reads NAVM and NAVI records from the bytes.** Navmeshes (vertices, triangles, info maps, and the NAVI map's entries) are counted and checked against the known layout; a subrecord that doesn't fit is named with its byte. Deleted navmeshes are counted as deleted, not as unreadable. `--json` has `navmeshSummary`.
- **`find --type <SIG> --fields "<a,b,...>"` exports chosen fields of every record of one type, and `--tsv` prints a table.** The field names and the check are those of `--where`; without `--max` every record is listed. `--tsv` writes the table to stdout and the heading and RESULT line to stderr; cells are escaped, and text that starts with `=`, `+`, `-` or `@` gets a leading `'` so a spreadsheet won't run it. An asked-for field named `FormKey`, `Type` or `Winner` gets its own column headed `<name> (field)`. `--json` gains `exportFields` and each match's `values`. README "Export chosen fields" has an Example.

### Fixes

- **`creations-audio` no longer warns "PC-format audio" on every console archive with sound.** A console archive's `.wem` headers are read: Wwise Vorbis warns, Opus passes, any other tag or an unreadable entry is a NOTE ("not checked"), and `.bnk` files are only logged. A console archive with no sound while its PC archive has some warns. A PC archive's sound warns only when it has neither an `_xbox` nor a `_ps` copy.
- **`triage` on a bare plugin looks up its attached scripts in the `Scripts` folder beside it.** They were all reported missing. They're found by name only (never opened, since a real Data folder holds any mod's scripts) and a NOTE says to give the folder or download.
- **`edit --drop-master` no longer refuses a plugin on look-alike values.** Script text, numbers and navmesh triangles that happened to hold a dropped master's FormID counted as uses. A hit that Mutagen reads as data no longer counts; values in bytes Mutagen keeps raw (REFL and PTCL data, for example) still do, so such a plugin is still refused, with the field named.
- **`release --dmmdeps` counts a material in a loaded material database as found.** DMMDeps looks for `.mat` files, but the game's materials live in `.cdb` databases, so each vanilla material was a PROBLEM "found nowhere". With a database read, one NOTE per plugin gives the count; without one every path stays a PROBLEM.
- **`--log` never writes over a load order** (a `Plugins.txt`, whatever its name, by its lines) **or over `patch check`'s manifest and `patch-sources.json`**, nor in `check` and `release` over the `--editorid-exceptions` file, nor in `release` over an `--accept-file` file. A refused `--log` names its reason on the RESULT line.
- **`patch --name` suggests a free name** when yours is another mod in the load order, and says what to do with your own patch saved again in another program.
- **`find --stages` prints an unreadable text's marker bare**, not in quotes like real text.

### Example

Made-up mod `Camp.esm` (README "Export chosen fields"):

    sf-mod-check find --type MISC --editorid-match "^Camp" --fields "Value,Weight,Keywords" --tsv --quiet > camp-items.tsv

The table, with tabs between the columns, has a row for each matching MISC record with its FormKey, EditorID, Name, Type, Winner and the three fields.

## 0.30.0 (2026-12-04)

### Changes you may notice

- **`patch --name` refuses another mod's name.** When the load order already holds a plugin with the `--name` you gave, `patch` used to leave that plugin out of the conflicts it fixes and write the patch under its name in `--out`, with only a note on stderr. Now it does that only for an older patch: a plugin whose author field is `sf-mod-check patch`, which every patch has. Any other mod of that name stops the run with exit 2 and `RESULT: CANNOT BUILD (--name <name> is another mod in the load order)`, and nothing is written. Pick another `--name`. This also applies to the default name `ConflictPatch.esm` when you give no `--name`; the RESULT line then reads `(the patch's default name ConflictPatch.esm is another mod in the load order)`. When that plugin's header can't be read (another program has it open, or the file is damaged), the run stops with exit 2 and says the file can't be read, and nothing is written.
- **`find --where "<field> != <value>"` no longer lists records that lack the field.** A record whose kind has no such field now never matches, with any operator, as the README says. In 0.29.0, `!=` listed it. This matters for OMOD's `ObjectModificationTargetName`, which only some kinds of object mod have: `--type OMOD --where "ObjectModificationTargetName != X"` used to list every armor and weapon mod too.

### What's new

- **`find --stages` lists a quest's stages, log entries and objectives.** On a quest (QUST), in a load order or with `--plugin`, it prints every stage of the winning copy with its flags and log entries (text, note and conditions), then every objective with its flags, display text and targets. For each log entry with a stage fragment, it reads the compiled script and says which stages the fragment sets and which objectives it shows, completes or fails. Each objective lists the stages that change it. Scripts are looked for as loose files first, then in the load order's archives, last-loaded first (the game's order when `StarfieldCustom.ini` sets `bInvalidateOlderFiles=1`). A call whose quest or number is only known while the game runs (a value picked on one branch of an `if`, or a number held in a property, for example) is listed as one sf-mod-check can't read, and a missing script is said plainly. Other objective calls (`CompleteAllObjectives`, `FailAllObjectives`, `SetObjectiveSkipped` and the like) are shown as written, for example `calls CompleteAllObjectives()`. With `--plugin <archive>`, the scripts the archive holds loose (`.pex`) are read too: a mod archive given to `find`, `overrides`, `summary`, `cell` or `text` now also has its loose compiled scripts unpacked. With `--json`, each match gains a `stages` key. Any other record type is refused with exit 2. README "A quest's stages and objectives" and AGENTS.md task 18 say what it reads and what it can't.
- **`find --full` points to the whole record.** When the text tree stops at 2,000 lines, the last line now says to use `--json --full` for the whole record (up to 20,000 values), or `--stages` when the record is a quest.

### Fixes

- **`find --where` accepts every field `find` prints for the type.** An OMOD's `DataName`, `MaxRank` and `LevelTierScaledOffset` were refused as unknown, though `find` prints them. A record that lacks the field doesn't match (see "Changes you may notice" for `!=`).
- **No false ONAM ERROR with light or medium masters.** `gap`, `release`'s `mutagen-gap` rule, `--gap-check` and `edit`'s gap check compared a reference's FormID with the whole master list, so a plugin with light or medium masters had its own temporary references counted as a master's, and got an ONAM ERROR that counted them. Only full masters are counted now.

### Example

Made-up plugins: `SqBase.esm` adds the quest `SQ_FragQuest`, whose stage fragments are in the made-up script `SQ:QF_FragQuest` (a loose `.pex`). `SQ:QF_Missing` isn't there:

    sf-mod-check find SQ_FragQuest --stages --quiet
    SQ_FragQuest [000802:SqBase.esm] QUST
      defined in: SqBase.esm
      winner: SqBase.esm
      stages: 3 (from the winning copy in SqBase.esm)
        stage 10
          log entry 0: "Made-up stage 10."
            fragment SQ:QF_FragQuest.Fragment_Stage_0010_Item_00: sets stage 20; shows objective 10
        stage 20
          log entry 0: "Made-up stage 20."
            fragment SQ:QF_FragQuest.Fragment_Stage_0020_Item_00: sets stage 20 of SQ_Quest [000801:SqBase.esm]; completes objective 10
              a call sf-mod-check can't read the value of: SetStage(StageProp) on self (the stage number is worked out while the game runs)
              a call sf-mod-check can't read the value of: SetStage(::temp2) on self (the stage number is worked out while the game runs)
              a call sf-mod-check can't read the value of: SetObjectiveFailed(10, True) on ::temp0 (the quest it runs on can't be told)
          fragment SQ:QF_FragQuest.Fragment_Stage_0020_Item_03 (for log entry 3, which stage 20 doesn't have): can't be read: the script SQ:QF_FragQuest has no function Fragment_Stage_0020_Item_03
        stage 30
          log entry 0: "Made-up stage 30."
            fragment SQ:QF_Missing.Fragment_Stage_0030_Item_00: can't be read: the script SQ:QF_Missing was not found
      objectives: 1
        objective 10: "Made-up fragment objective."
          changed by stage 10 (log entry 0): shows it
          changed by stage 20 (log entry 0): completes it
    RESULT: FOUND 1 record (1 s)

## 0.29.0 (2026-12-01)

### Changes you may notice

- **`patch check` exits 2 when it checked nothing.** When the patch isn't in the load order (`RESULT: NOT CHECKED`), it used to exit 0, the same as "up to date". It now exits 2, the code for "could not check". A script that relied on the old 0 will see a change: test for exit 0 (up to date) or 1 (rebuild or review) and treat 2 as "not checked". README, AGENTS.md and `--help` say so. sf-load-order 0.4.0 and earlier report a turned-off merged patch as "couldn't check" when run with this version; its next release reads exit 2 with a `patch-off` finding as "not enabled".
- **A FormID past the master list is one WARNING per plugin, not an ERROR per record.** A record whose FormID points at a master the plugin doesn't list is read as the plugin's own, as xEdit and Mutagen read it. `check` says plainly that the game's handling is not proven. `check` can therefore exit 0 on such a plugin. `summary` counts the records as new, and `summary --json` has a new `pastMasterList` key.

### What's new

- **Plugins with layouts the Creation Kit never writes are read, with a warning.** A stored-traversals component with no STRD data, and interior cells straight in the CELL group (not in a block group), made Mutagen stop, so `check`, `summary` and `triage` ended with CANNOT CHECK. They now read a repaired copy in memory and print one WARNING (or LOOK) line for each kind. Nothing on disk changes. `summary --json` has a new `readWarnings` key.
- **`edit --out` warns when the new name loses files.** A localized plugin's string tables and the `<name> - *.ba2` archives beside it are found by the plugin's name. `edit --out` with a new name gives a WARNING when either exists. `edit --json` has a new `warnings` key, and the RESULT KEPT line says "N warning(s) about the new name". The exit code is unchanged.
- **Archives with several plugins.** `find --plugin <archive>` with no record and `scenes --plugin <archive>` now cover every plugin of the archive that loaded (they used the last one only). `find --json`'s listing has a new `plugins` array. `summary <archive>` names a plugin it left out in a `left out:` line, in the RESULT line and in a new `leftOut` JSON key.
- **Condition functions 961 GetGamePlayOptionCurrentValue, 965 IsInVehicle and 966 AreVehiclesUnlocked** are known to `check` and `triage`, so a condition that uses them no longer gets the "isn't one sf-mod-check knows" warning.
- **`release` knows `_ps` archives.** `<plugin> - <part>_ps.ba2` is treated like the `_xbox` copy: the archive-name checks pass, and the creations-xbox note says "PlayStation archive present" and asks for no twin.
- **The shared PMT test sets** (`tests/shared`) are now part of the repo and run with the tests.

### Fixes

- **One `--out`, `--json` and `--log` guard everywhere.** `--log` (every command) now has the guard: before, it refused only `.esm`, `.esp`, `.esl` and `.ba2`, so a mistyped `--log` could overwrite a `.zip`, `.strings`, `.pex` or `.dll`. The guard follows links to the real file and also refuses `.exe`, `.ini`, loose assets, a second name (hard link) for another file of the run, and an existing file whose first bytes are a plugin, archive, script, program or texture. `--out` equal to `--log` is refused in `text`, `scenes` and `voice-lines`. `patch check --json` also refuses the patch's `patch-sources.json`, the `--manifest` file, Plugins.txt and the `--log` file. A refusal's RESULT line now names the reason.
- **`check` names a master loop in one ERROR** ("A.esm and B.esm list each other as masters (a master loop)").
- **Names print on one line.** Triage LOOK lines, the `check:` header and `patch check` findings clean control characters out of names. `gap`, `--gap-check` and the `release` gap step do the same for a master name, and a master name that holds a path says "is a path, not a plugin name, so it was not looked up" instead of "not found".
- **A repeated `--plugin`** says the command "takes one --plugin (one plugin or one mod archive)".
- **`triage` "Official changes undone"** lays an official partial-form copy over the mod's base copy before comparing. A mod is no longer said to undo a repeated field the partial copy left alone.
- **The asset check** counts a `.nif`'s material path only when a shader property block uses it, so old paths left in the string table are not reported missing.
- **`overrides`** help and README say the winner is "among the mods" (wording only).

### Known limits

The README's "Known limits" section lists what was found and left alone, with the reason.

### Example

A made-up patch `ConflictPatch.esm` that is in the build folder but not in `Plugins.txt`. `patch check` has nothing to check, and says so with exit 2 (it was 0 before 0.29.0):

    sf-mod-check patch check sf-mod-check-patch\ConflictPatch.esm --plugins Plugins.txt
    NOTE [patch-off] ConflictPatch.esm isn't in the load order (it isn't active in Plugins.txt), so nothing else was checked.
    RESULT: NOT CHECKED (the patch isn't in the load order; nothing was checked)
    (exit code 2)

## 0.28.1 (2026-11-28)

### Fixes

- **`check` and `release` no longer crash on a plugin that masters itself, or on two plugins that master each other.** The master walk looped without end and ended in a stack overflow with no RESULT line. Each master is now read once, and the run ends with an ERROR and a FAILED RESULT line. A plugin that lists itself gets the existing "the plugin lists itself as a master" ERROR. For two plugins that master each other, the ERROR is the read error, which names one of the two as "its own master" (there is no separate loop message yet).
- **One `--out` guard.** `scenes --out`, `voice-lines --out` and `patch check --json` now refuse a mod file's name (a plugin, archive, string file, script or DLL, also with the trailing dots or spaces Windows drops), a file stream and a folder, as `text --out` does (exit 2). Before, a typo such as `--out MyMod.esm` could overwrite the mod.
- **`check`**: finding text is cleaned of control characters before it is printed (`SafeText.OneLine`), as in the other commands.
- **A repeated `--plugin`** to a command that reads one plugin is exit 2 with a message, not a silent pick of one.
- **Console FormIDs** accept an upper-case `0X` prefix (`0X0001295A`), as `0x` always did.

### Example

A typo that points `--out` at a mod file now stops with exit 2 and leaves the file alone (a real run):

    sf-mod-check scenes MyQuest --out MyMod.esm
    --out writes a Markdown file, not a .esm file: give it a name such as scenes.md.
    RESULT: CANNOT CHECK (--out names a mod file)

## 0.28.0 (2026-11-27)

### What's new

- **`text <plugin | archive>`** lists every string a player can see that a plugin adds or changes: item, book, message and terminal text, quest names and objectives, dialogue, and every other text the game translates, each with its field path. A new record lists all its strings; an override lists only the strings it changes, each with the master's text as "was", and a string it clears or leaves out as "(no text)" (not in a partial form or a localized plugin). When the winning master version is a partial form, the fields it leaves out are read from the version under it, as the game does. List entries such as message buttons are matched by their text, so an entry an override adds or leaves out lists only that entry. A localized plugin's text is read from its string files, with a warning when they can't be found, and a warning naming each localized master whose string files are missing (its text as "was" can't be shown). `--type`, `--json` and `--out` (which refuses a mod file's name, also with the trailing dots or spaces Windows drops, and a file stream name).

### Changes

- **`edit --drop-master` renumbers only real links.** Before 0.28.0 it renumbered every 4-byte value that equaled one of the plugin's link values, in any field, so a number that only looked like a FormID (a value, a weight, a byte list) was changed too: the proof then refused the edit, or, in a field nothing reads, the number was changed silently. Now `edit` asks Mutagen which values it reads as links (a probe read of a copy in memory) and renumbers only those. A look-alike number that names no record is left as it is, and the report says "left N look-alike values alone"; one that names a real record is refused, as a FormID in a text field already was.
- **`edit --out` is proved under its own name.** The gap and check proofs now run on the new file under the name it is kept as. `edit` refuses an `--out` named like one of the new file's masters, and an `.esl` `--out` for a plugin that isn't light (the game loads every `.esl` as light, so its own FormIDs would point at the wrong records; add `--set-light` for a full plugin, or keep the extension), and an `.esm` or `.esp` `--out` for an `.esl` without the light flag (which the game loads as light by its name alone).

### Fixes

- **`lines`**: the `find` hint keeps `eid:` for an EditorID that `find` would read as a console FormID, so `lines eid:0000ABCD` now hints `sf-mod-check find eid:0000ABCD`, not a FormID lookup.
- **`scenes --hub`** takes `eid:`, `editorid:` and a quoted name as an EditorID, as `find` and `lines` do, and refuses an empty one.
- **`scenes`**: the `find` hint for a record that is neither an NPC nor a quest no longer quotes a quoted EditorID twice (`scenes '"ScHub"'` hinted `find ""ScHub""`).

### Example

A made-up mod `Camp.esm` with a message that tells the player the hall is closed:

    sf-mod-check text Camp.esm --type MESG
    sf-mod-check 0.28.0 text of Camp.esm and its 1 master

    Camp.esm (2 strings in 1 record)
      MESG (1 record, 2 strings)
        MESG CampNotice [000801:Camp.esm] new
          Name: Camp Notice
          Description: The hall is closed until spring.
    RESULT: text: 2 strings in 1 record (1 new, 0 changed) in Camp.esm

A made-up plugin `Rations.esm` whose `edit --drop-master` leaves a number that only looks like a FormID alone:

    sf-mod-check edit Rations.esm --out Rations-fixed.esm --drop-master OldMaster.esm
    edit drop-master: master OldMaster.esm removed; renumbered 2 record IDs, 0 group labels, 0 ONAM entries and 3 FormIDs in fields; left 1 look-alike value alone
    RESULT: KEPT (3 proofs passed; Rations-fixed.esm; 8.4 s)

## 0.27.0 (2026-11-27)

### What's new

- **`cell <cell>`** lists what is in a cell: every reference with its base, position, flags, enable parent and location reference types, which plugin added it and which changed it, references moved out or deleted by a later plugin, counts by base type and enable parent, and the persistent references a quest alias or a MoveTo can use. `cell --ref <reference>` lists the cell that holds a reference; `cell --near <worldspace> <x> <y> <radius>` lists the references near a point. `--max N` and `--json`.
- **`find --type <SIG> --where "<field> <op> <value>"`** lists every record of a type whose winning copy matches simple field filters (`=`, `!=`, `~`, `has`, `exists`; several `--where` must all match; dotted paths such as `Factions.Faction`). An unknown field is refused with that type's field list. `find --editorid-match <regex>` lists records by EditorID, with or without `--type`. With `--plugin`, only the records that plugin holds are listed.
- **`ba2 find <pattern>`** lists which loaded archives and loose folders hold a file name or a glob, in game order, and marks the copy that wins. `--archives <folder>` also searches archives that aren't loaded. When a name is both loose and in a loaded archive and the INIs don't set `bInvalidateOlderFiles=1` and `sResourceDataDirsFinal=` (the loose-file setup), a note says the game may use the archived copy. Each load-order problem is listed, since a plugin that didn't load has its archives left out.
- `find --where` shows a flag field's unnamed bits in hex (for example `Female, Unique, 0x2000010`), so a flag the library has no name for is not lost.
- Existing findings do not change.

### Example

A made-up mod `Camp.esm` that adds the cell `CampHall`:

    sf-mod-check cell CampHall
    Cell CampHall [000801:Camp.esm] "Camp Hall" (interior)
    ...
    Persistent anchors (1):
      CampAnchor [000806:Camp.esm] base CampMarker [000807:Camp.esm] (STAT) at (0.0, 0.0, 0.0)
    RESULT: CampHall holds 3 references, 1 persistent (2 s)

    sf-mod-check find --type NPC_ --where "Flags has Unique" --editorid-match "^Camp"
    ...
    CampLeader [000810:Camp.esm] "Reva Holt" (NPC_, winner Camp.esm)
    ...
    RESULT: FOUND 1 record (2 s)

    sf-mod-check ba2 find "textures\camp\banner_d.dds"
    textures\camp\banner_d.dds
      1. Starfield - Textures01.ba2 (...)
      2. Camp - Textures.ba2 (...)   <- wins
    RESULT: 1 file matched in 2 of 31 archives and 0 loose folders

## 0.26.0 (2026-11-27)

### What's new

- **Archive input:** `--plugin` and `--extra-data` take a `.zip`, `.7z` or `.rar`, for `find`, `conflict`, `lines`, `scenes`, `overrides` and `summary`, so a downloaded mod can be looked at without unpacking it by hand. The archive is unpacked into the run's own temp folder, which is deleted when the run ends, with the same guards as `triage` (no entry outside the folder, no name twice, no encrypted archive, a size cap). Only plugins and their strings (loose `.strings` files and the non-texture `.ba2` files, so a localized plugin's names read right) are written, except for `conflict`, `lines` and `scenes`, which also need the archive's other files (textures, sounds, voice files, scripts). A plugin in an `--extra-data` archive that Plugins.txt doesn't list is read as the last plugin, with a note. `patch` and `voice-lines` refuse an archive and ask for the installed or unpacked folder (`voice-lines`: the unpacked plugin file). A plugin of a `--plugin` archive whose master isn't found (an optional patch for a mod you don't have) is left out with a note, and the rest run.
- **`overrides`** lists the records that two or more non-official plugins hold, by record type, with the plugins in load order and the winner marked. Options: `--type DIAL,INFO`, `--min N` (default 2), `--records <file>` (who edits these FormKeys or FormIDs, official copies shown too), `--max N` and `--json`. `--plugin` may be given more than once (plugins or archives, for a set of mods that aren't installed); a later input wins a name clash, and an input whose master is missing is left out with a note (of an archive with several plugins, only that plugin, named in the `left out:` lines and in `leftOut`). Exit 0 records listed, 1 none, 2 couldn't run.
- **`summary <plugin or archive>`** says what a plugin adds and changes: its masters, records per type (new, override, deleted), ITMs, the fields its overrides change with the old and new values, the cells it touches per worldspace and in the interiors, and its placed references by base type. An archive with several plugins gets one summary per plugin. `--max N` and `--json`. Exit 0 or 2.
- The zip unpacker (also used by `triage`, `release` and `diff`) now refuses a password-protected entry by name, with a clear message.
- Existing findings do not change.

### Example

Three made-up mods as downloaded zips, each overriding records of the base game, with nothing installed:

    sf-mod-check overrides --plugin A-1.0.zip --plugin B-1.0.zip --plugin C-1.0.zip
    sf-mod-check 0.26.0 overrides: records held by 2 or more non-official plugins, in 4 plugins (3 --plugin inputs (A-1.0.zip, B-1.0.zip, C-1.0.zip) and their 1 master)
    KYWD (2 records)
      000800:A.esm A_New: A.esm (adds), B.esm (wins)
      000800:Starfield.esm S_A: A.esm, B.esm, C.esm (wins)
    MISC (1 record)
      000803:Starfield.esm S_Misc: A.esm, B.esm (wins)
    RESULT: 3 records held by 2 or more non-official plugins (KYWD 2, MISC 1)

And what one of them changes:

    sf-mod-check summary Mod.esm
    sf-mod-check 0.26.0 summary of Mod.esm and its 1 master

    Mod.esm (full plugin)
      Masters (1):
        Starfield.esm (full), in C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data
      Records: 5 records (1 new, 4 overrides, 1 of them deleted)
        KYWD: 1 new, 2 overrides (1 deleted), 1 ITM
        MISC: 0 new, 2 overrides
      ITMs (overrides identical to their master version): 1
        KYWD (1)
          000800:Starfield.esm S_A
      Changed fields: 1 field changed in 2 overrides
        MISC Value: 2 overrides
          000802:Starfield.esm S_Misc: 5 -> 50
          000803:Starfield.esm S_Part: 7 -> 70
      Cells touched: none
    RESULT: Mod.esm: 5 records (1 new, 4 overrides, 1 deleted), 1 ITM, 1 field changed in 2 overrides

## 0.25.0 (2026-11-26)

### What's new

- **`edit <plugin> --out <new plugin>`** makes a few narrow changes to a finished plugin and writes them to a **new** file; the plugin itself is never changed. Three edits, which can be combined: `--drop-master <name>` (remove a master nothing uses, renumbering the FormIDs after it, in records, group labels and field data, compressed records included), `--set-light` (set the light flag) and `--set-text <INFO or MESG> --text "<new text>" [--response N]` (replace one INFO response's text or one MESG's description). The record is an EditorID, a FormKey (`000B23:Mod.esm`) or a console FormID (8 hex digits, `00000B23`, naming an own record by its last six digits; refused when those digits also match an override the plugin carries); a bare 6-hex value is read as an EditorID. The new file has its own name: give it the original's name (keeping a copy of the original) before you test it, since the game finds the plugin's archives by file name. After `--set-light`, re-save any plugin that has this one as a master.
- **Three proofs before the file is kept:** the new file is read back, `diff` must show only the intended changes, `gap` no new loss and `check` no new ERROR. A failed proof deletes the new file and exits 1. Exit 0 kept, 2 refused or couldn't run; `--json` reports each proof.
- **Refusals** (exit 2, each with the reason and the fix): `--out` missing, equal to the input or already existing; an input inside a zip; a master still used (Mutagen's links and a raw FormID scan must both find none); a `--drop-master` that would have to renumber a value Mutagen doesn't read as a link but that names a real record (for example a FormID inside a component's raw data), or two overlapping values that both look like FormIDs; `--set-light` on a light or medium plugin or with own records outside `000800` to `000FFF`; `--set-text` on a localized plugin, a record not found or a response number out of range; a second `--drop-master` in one run; two `--set-text` on the same record in one run.
- The README and AGENTS.md now say that sf-mod-check never changes your files, and that `edit` writes a checked new copy.
- Existing findings do not change.

### Example

A made-up full plugin `Demo.esm` in `C:\Mods`, run in that folder:

    sf-mod-check edit Demo.esm --out Demo-fixed.esm --set-light --set-text DemoGreeting --text "Welcome aboard, traveler."
    sf-mod-check 0.25.0 edit: Demo.esm -> Demo-fixed.esm
    edit set-light: type: full -> light
    edit set-text 000801:Demo.esm: response 1 text (NAM1)
    proof diff: passed: only the intended changes: 1 header change, 1 changed record, 0 renumbered without a change in meaning, 11 the same
    proof gap: passed: no new loss (0 error(s) and 0 warning(s), all in the input too)
    proof check: passed: no new ERROR (0 in all, each in the input too)
    kept C:\Mods\Demo-fixed.esm
    RESULT: KEPT (3 proofs passed; Demo-fixed.esm; 14.2 s)

### Fixes

- The gap check (in `gap`, `--gap-check`, `release` and `edit`'s proof) no longer looks up a master whose name in the plugin holds a path (`..\`, a drive or a `\\host\share` network name); such a master counts as not found. Before, a plugin with a network name as a master could make Windows contact that computer.
- `release` reads each master's sound GUIDs once per run, not once for every plugin that has a missing sound event (each plugin opens its own copy of the game data, so the old per-plugin cache never hit; a release of several plugins over a large master such as Starfield.esm was slow).
- `lines`, `find` and `scenes` read a prefixed name (`eid:00005788`) as an EditorID, even when it is exactly 8 hex digits, which would otherwise be read as a console FormID. (Quotes the shell removes don't count; use `eid:`.)

## 0.24.0 (2026-11-26)

### What's new

- **`scenes <NPC or quest>`** prints an NPC's or a quest's conversations as a tree and checks them. One section per scene, with when it can start. Each part is the NPC's lines (or "one of these at random") or a table `You say | <NPC> answers | Then`. The "Then" column says where the talk goes: the conversation ends, back to these choices, back to part N, on to part N, goes to another scene (at a part), back to the talk menu, or the scene ends. Random picks, perk, faction and stage conditions and stage sets are in plain words. A Problems list and a stage table (stage, the author's note, what sets it, what needs it) follow. Options: `--plugin`, `--hub <scene>`, `--out <file.md>`, `--json`, `--max <n>` (default 50 scenes), and the load-order options of `lines`. Exit 0 found, 1 not found, 2 couldn't run.
- **The talk menu is found, not named:** in each quest it is the scene that the most other scenes jump to (a jump to any of its parts counts), when at least two do. A tie between a menu and a submenu that jump to each other goes to the one no other tied scene enters before its choices. `--hub` overrides it.
- **Five rules**, each with a hint: `scene-phase-missing` (ERROR: a line starts a scene at a part name the scene doesn't have; it suggests the part whose name matches with spaces and case ignored; also runs in `check`), `scene-no-exit` (WARNING: every choice leads back to the same choices), `stage-gate-unset` (WARNING, or NOTE when scripts can't be read: a condition needs a stage that nothing in the plugin sets), `stage-set-unchecked` (NOTE: a stage is set and nothing in the plugin checks it) and `scene-topic-unused` (WARNING: a Scene topic with spoken lines that no scene uses). The stage and topic rules cover only the plugin that adds the quest or topic, and never an official plugin. The stage table also lists a stage that something sets but the quest doesn't have, as "(no such stage)".
- **`lines` and `voice-lines` read OR conditions as a group.** A line whose condition is `GetIsID <another NPC>` OR `GetIsAliasRef <an alias the NPC fills>` now counts for the NPC in `lines` (before, the other NPC's `GetIsID` ruled it out), and `voice-lines` gives such a line the voice types of both. Only an AND group whose every alternative is another NPC's `GetIsID` rules the NPC out. This changes which lines are reported only for that rare mixed shape (2 lines in Starfield.esm, none in the two plugins checked).
- `find --layout`: a read failure part way through a file marks only the records the walk never reached (before, every listed record said it was unreadable); a record that one plugin holds twice shows its first copy with a note giving the other copy's offset, and `--json` adds `otherCopies`.
- `patch`: the NOTE about entries one plugin removed from a quest stage's log entries or an objective's targets keeps its 0.22.0 wording when the patch holds all the other plugin's entries, and gives the counts when it holds fewer. A NOTE is dropped when a later plugin's whole entry, a `--pick` or a whole-value replace replaced the entry it was about.
- Smaller: `voice-lines --help` gives the full order voice types are found in, and the no-voice-type NOTE names the templated-NPC reason; `--out` with no value suggests each command's own file name; `find --full` topic lines are cleaned of control characters; the README lists the `unreadable` key of `infos`.
- The release job takes its notes from the version's own section of this file, fails when that section is empty, and no longer overwrites a published release's files.
- Existing findings do not change.

### Example

A made-up plugin `Demo.esm` whose talk scene starts the ship scene at the part "SHIPPART" when the ship scene's part is named "SHIP PART":

    sf-mod-check scenes DemoQuest --plugin Demo.esm
    ## DemoQuest_Talk
    Scene 000810:Demo.esm (quest DemoQuest). It can start only after DemoQuest stage 10.
    Part 2 "ASKPHASE". Your choices:
    | You say | Hana answers | Then |
    | "Tell me about the ship." | "Made-up answer." [sets stage 20] | Meant to jump to "SHIPPART", a part that doesn't exist. |
    | "Never mind." | "Made-up goodbye." | The conversation ends. |
    ## Problems
    - ERROR scene-phase-missing: DemoQuest_Talk: line 000820:Demo.esm starts DemoQuest_Ship [SCEN:000830:Demo.esm] at the part "SHIPPART", which it doesn't have, so the jump doesn't go where it should. Did you mean "SHIP PART"?
    - NOTE stage-set-unchecked: ...
    RESULT: 2 scenes, 1 error, 0 warnings, 1 note (12 s)

## 0.23.0 (2026-11-26)

### What's new

- **Sound events.** A record can name a Wwise sound event that no loaded sound bank holds, and then the sound is silent in the game. `release` (rule `sound-event-missing`, WARNING), `check` and `conflict` (under the assets check) now find these. A record names an event by its Wwise GUID; the tool reads every loaded bank and its manifest (`sound\soundbanks\<id>.json`) from the game's, the masters' and the mod's own archives and loose files, and reports a GUID that no manifest has, or that a manifest has but its bank doesn't. A GUID the overridden record already names, or that a master's record names, is not reported, and an official plugin's own are counted in the log only. When a master is missing, `release` skips the check and gives one NOTE instead. At most 25 per plugin are listed, then a count.
- `release` rule `sound-bank-manifest-missing` (WARNING): a bank of the mod's own with no `.json` manifest beside it, which the game needs to play its sounds (a bank that replaces a game or master bank whose manifest still loads isn't reported). Rule `sound-bank-name` (NOTE): a bank not named by the Wwise ID of the plugin's lower-case name. Rule `music-track-silent` (NOTE): a single music track with no start event. `--accept` takes `sound-event-missing` and `sound-bank-manifest-missing`.
- `voice-format <plugin | archive | folder>...` reports how many voice files (`.wem`) have each codec, channel count and sample rate, and how many have their `.ffxanim` lip file in an archive, loose or nowhere. It is a report and never flags a format (the game ships 32, 44.1 and 48 kHz).
- `find --full` prints a sound GUID also in the form a Wwise bank manifest uses.
- Existing findings do not change.

### Example

A made-up mod `Demo.esm` whose weapon names a sound event, with no bank of its own:

    sf-mod-check release Demo-1.0.0.zip
    WARNING  [sound-event-missing] Demo.esm: sound event {0B6F2A4C-1D3E-4A5B-8C7D-9E0F1A2B3C4D} is in no loaded sound bank's manifest, so the sound won't play. If the mod has its own bank, ship sound\soundbanks\<bank id>.json beside the .bnk; if the sound comes from another mod, make that mod a master; used by DemoRifle [WEAP:000800:Demo.esm] Idle.Start. 64 archives and 1 loose folder were searched for sound banks, and banks were found in Starfield - WwiseSounds01.ba2, Starfield - WwiseSounds02.ba2, Starfield - WwiseSoundsPatch.ba2, SFBGS003 - Main.ba2 and 10 more.
    RESULT: OK (0 problems, 0 to review, 1 warnings)

    sf-mod-check voice-format "Demo - Voices.ba2"
    Demo - Voices.ba2 (archive): 12 voice files (.wem)
      wwise-vorbis     mono        32,000 Hz        10   e.g. sound\voice\demo.esm\npcfdemo\00000801.wem
      wwise-vorbis     mono        48,000 Hz         2   e.g. sound\voice\demo.esm\npcfdemo\00000810.wem
      lip files (.ffxanim): 11 in an archive, 0 loose, 1 with none (first: sound\voice\demo.esm\npcfdemo\00000810.wem; those lines play, but the lips don't move)
    RESULT: REPORT (12 voice files in 1 input, 2 formats, 1 with no lip file, 0 unreadable)

## 0.22.0 (2026-11-26)

### What's new

- `find --full` on a topic (DIAL) lists its dialogue lines after the tree: each INFO's FormKey, EditorID and winning plugin, and each response's number, text, emotion and face fields. An INFO's own tree already showed those fields. With `--json` the match gains `infos`. Without `--full` nothing changes.
- `find --layout` lists the winning copy's subrecords as the file stores them: offset, signature, size and a short preview (never more than 48 characters or 16 bytes). A damaged record lists the subrecords before the bad spot and says what is wrong. It works in a load order and with `--plugin` (also the `--plugin` listing), and with `--json` the match gains `layout`.
- `ba2 list <archive> [<pattern>]` and `ba2 extract <archive> <pattern> --out <folder>` list and extract files of a general (GNRL) BA2 archive (stored, zlib and LZ4 files). Texture (DX10) archives can be listed but not extracted. A name that would leave `--out` is refused, an existing file is kept unless `--force` is given, folder links are never followed, and `--max-size` (default 2 GB) caps what is written.
- `diff` prints the field-by-field detail under each changed record, as `triage` does: the changed values, a reordered list, and dropped or added translations. It shows 10 lines per record (`--all` shows every line); `--json` adds `detail` and `detail_not_shown`. The summary lines and counts are the same as before.
- `patch` adds a NOTE when one plugin removed entries from a quest stage's log entries or an objective's targets and the other plugin changed the same list. The merge and the patch plugin are the same as in 0.21.0; the NOTE asks you to check that quest in the game.

### Fixes

- `find --refs`: when the run already used `--plugin`, the memory-limit message no longer suggests `--plugin`. A record whose winning copy is a partial form with its own EditorID shows that EditorID.
- The release workflow (`ci.yml`) on a tag rerun no longer overwrites the `.nupkg` on the GitHub release: it uploads the package only when the release doesn't have it, so the GitHub copy can't differ from nuget.org's.
- The `voice-lines` help and README say that a `--utf8` file needs `SVC_EXPORT_ENCODING=utf-8` set on the Voice Cloner side.

### Example

A made-up mod, `Demo - Main.ba2` with two scripts:

    sf-mod-check ba2 list "Demo - Main.ba2"
             812  zlib     scripts\demo\questscript.pex
             240  stored   scripts\demo\helper.pex
    RESULT: 2 of 2 files listed (GNRL)

    sf-mod-check ba2 extract "Demo - Main.ba2" "scripts\demo\q*" --out C:\Work\out
    wrote scripts\demo\questscript.pex (812 bytes)
    RESULT: OK (wrote 1 of 1 files, 812 bytes, to C:\Work\out)

## 0.21.0 (2026-11-26)

### What's new

- `lines <NPC>` is a dialogue coverage report: it lists every line an NPC can speak, grouped by the topic's type (for example `Combat / Hit`), with a count per type. A line counts when its speaker is the NPC, a condition names the NPC (also a condition of the line's quest or dialogue group), a quest alias or scene alias the NPC fills gives it the line, or it is a shared line for the NPC's voice type (listed apart). Each line says whether its voice and lip files exist. `--compare <NPC>` counts another NPC's lines too, for example a vanilla companion, and marks the types this NPC has no line of as `missing`. Also `--type`, `--max`, `--no-files`, `--json`. It works in a load order and with `--plugin`.
- `voice-lines <plugin>` writes every voiced line a plugin adds as a tab-separated list in the Creation Kit dialogue-export columns that voice tools read: `VOICE TYPE`, `FILENAME` (8 upper-case hex digits, top byte `00`), `RESPONSE TEXT`, `FACE`, `SCRIPT NOTES`, `SEX`, `FULL PATH`, `INFO`, `RESPONSE`. One row per voice type and file number; Windows-1252 by default, `--utf8` for UTF-8.
- Existing commands print the same as in 0.20.0.

### Example

A made-up NPC, `LnNpc`, in `LnBase.esm` and `LnAddon.esm`:

    sf-mod-check lines LnNpc

This is a real run on those made-up plugins (the byline's load order left out):

    types (this NPC | shared):
      Combat / Hit        2      0
      Misc / Hello        1      0
      Misc / Idle         0      1
    RESULT: FOUND 4 lines of LnNpc (1 shared, 3 types) (1 s)

## 0.20.0 (2026-11-25)

### What's new

- `find --full` prints every nested value of a record's winning copy as an indented tree (`tree:`, in place of `fields:`). Zeros, `False` and an enum's first value print, since they are real values; empty text, empty lists, null links and padding are left out. The tree stops at 12 levels, 20,000 values and 2,000 lines, and a last line counts what was cut. With `--json` each match gains `tree`.
- `find --versions` lists every copy of the record in load order and what each copy changes, field by field, against the copy it was built on. A copy that doesn't have an earlier copy's plugin as a master gets a note that it may undo that plugin's changes. The RESULT line adds the number of copies, and with `--json` each match gains `versions`.
- `find --refs` lists the records whose winning copy points at the record, each with its type and the plugin of its winning copy; a reference placed in a cell is listed on its own, `in` its cell, and the cell isn't listed for it. It counts winning copies only, because that is what the game uses: SFSearch's `refs2` also lists copies that a later plugin overrides without the link, so it can show a few more. Links held in a script's struct members count (Mutagen's own link walk skips them; a real run on `CityNewAtlantisLocation` found 14 more quests that way). `--max <n>` limits the list (default 100; 0 lists all). With `--json` each match gains `refs`.
- All three work in a load order and with `--plugin`, combine with each other and with `--type`, and change nothing when left out. `--versions` and `--refs` need a record: with the `--plugin` listing they stop with exit 2. `--refs` in a whole load order reads every plugin and takes about two minutes; it stops with exit 2 if memory passes 16 GB.

### Fixes

- `patch`: a removal that both plugins agree on is no longer a clash. 0.19.0 kept one mod's whole stage or objective list when both mods dropped the same entry and one of them also added another, so the added entry was lost (base [A, B], one mod gives [A, C], the other gives [A]: 0.19.0 gave [A], now [A, C] with no Choice row). It is a clash only when both sides also add an entry.
- `patch`: every "Not built" row in the report now lists the changed fields. The rows for dialogue lines and topics left out because their parent can't go in had an empty field list.
- The release workflow (`ci.yml`) can be run again for the same tag: it makes the GitHub release if it is missing and otherwise uploads the files over the existing ones before it publishes the package.
- `check`: script names in the quest-stage findings pass through the same one-line cleaning as the rest of the report, so a name with a line break stays on one line.
- `check`: the hint for "the check stopped" says that any error inside the check can cause the warning (for example an unreadable script), not only an unreadable script. The advice (run with `--verbose` and report it) is unchanged.

### Example

A made-up record, `FB_Misc`, is defined in `FindBase.esm`, changed by `FindMedium.esm`, and changed again by `FindLight.esm`, which doesn't have `FindMedium.esm` as a master:

    sf-mod-check find FB_Misc --full --versions --refs

This is a real run on those made-up plugins (the byline left out):

    FB_Misc [000800:FindBase.esm] MISC "Made-up Widget"
      defined in: FindBase.esm
      winner: FindLight.esm
      also in: FindMedium.esm
      tree:
        ObjectBounds:
          First: 0, 0, 0
          Second: 0, 0, 0
        DirtinessScale: 0%
        Value: 9
        Weight: 0
        IsDeleted: False
        MajorRecordFlagsRaw: 0
      versions: 3 copies, the last one wins
        1. FindBase.esm: defines it
        2. FindMedium.esm: built on FindBase.esm, 1 change
             Value: changed: 5 -> 7
        3. FindLight.esm (winner): built on FindBase.esm, 1 change
             Value: changed: 5 -> 9
             note: FindLight.esm doesn't have FindMedium.esm as a master, so it may undo FindMedium.esm's changes (sf-mod-check conflict says which)
      referenced by: no records (winning copies)
    RESULT: FOUND 1 record, 3 copies; 0 records point at it (1 s)

sf-mod-check 0.19.0 printed only the main fields (`Value: 9`) and had no way to list the copies or the records that point at a record.

## 0.19.0 (2026-11-25)

### What's new

- `check` checks quest stages (new rules `quest-stage-unset` and `quest-stage-missing`, both WARNINGs). For each quest the plugin adds, every stage must be set by something in the plugin: the start stage flag (Run On Start), a dialogue response's, scene's or scene phase's "set parent quest stage" value, or a `SetStage` or `SetStageNoWait` call in a script the plugin attaches. One WARNING per quest lists the stages nothing sets, since what they do never happens. A script call that sets a stage its quest doesn't have is a WARNING too. Scripts are read from loose files and the plugin's and its masters' archives. A quest with a call whose stage number is worked out while the game runs gets one NOTE instead of warnings, and so does a plugin with an attached script that can't be found or read. A negative stage number (a "none" placeholder such as -1) is ignored, and a stage fragment left over from a stage the quest no longer has isn't read, since it never runs. Bethesda's own plugins aren't checked, and `--no-assets` skips the check. `--verbose` lists each quest, each setter found and each call left unresolved.
- `patch` merges quests by their parts. A quest's stages and objectives merge by Index and its aliases by alias ID, so two mods that each add or change a different stage both keep their change; a stage or objective both mods changed merges field by field, and an alias both changed keeps the winner's with a Choice row. A quest's script data merges by script and property name, and its stage fragments merge by stage when both mods use one fragment script that has every fragment's function. Condition lists stay one value each. After the build, an objective target or fragment alias that names an alias the merged quest no longer has gets a Notes line.
- `patch` builds dialogue topics and dialogue lines (DIAL and INFO), which it used to list for xEdit. Each line goes into its topic and each topic into its quest, a parent the patch holds only for them going in as the game uses it today. A topic's list of lines merges by line, and a line a mod added keeps its place after the line before it. A line's conditions, responses and script data are one value each. A line in two topics, a topic in two quests, or one whose parent can't be found isn't built, and the report says why. Scenes and dialogue branches (SCEN and DLBR) are still listed for xEdit.
- Fix: 0.18.0 merged a quest's stages, objectives and aliases as plain lists, which could write two stages with one Index or split a condition list, and it kept the winner's whole script data when two mods changed different script properties. On a real 147-plugin load order, 0.18.0 dropped one mod's change to a companion quest's script property that way; 0.19.0 keeps both mods' changes. A quest whose only changes are plain fields is patched as before.

### Example

A made-up mod, `MyQuestMod.esm`, adds the quest `MyQuest` with stages 10, 20 and 30. Stage 10 is the start stage, and the quest's script `MyMod:MyQuestScript` calls `SetStage(20)` and `SetStage(40)`:

    sf-mod-check check MyQuestMod.esm

These are the quest-stage lines and the RESULT line of a real run on that made-up mod (the hint lines left out):

    WARNING [quest-stage-unset] MyQuest [QUST:000800:MyQuestMod.esm]: nothing in the plugin sets stage 30 (1 of 3): no start stage, dialogue, scene or script SetStage call, so what those stages do never happens
    WARNING [quest-stage-missing] script MyMod:MyQuestScript sets stage 40 on MyQuest [QUST:000800:MyQuestMod.esm], which has no stage 40, so the call does nothing
    RESULT: OK, 0 errors, 2 warnings (MyQuestMod.esm: 1 records, 0 links; 2.5 s)

sf-mod-check 0.18.0 said nothing about quest stages.

## 0.18.0 (2026-11-25)

### What's new

- `release` checks the voice files of a mod's dialogue (new rule `voice-missing`, a WARNING). A voiced line plays from `sound\voice\<plugin>\<voice type>\<number>.wem`, where `<number>` is the number each response of the line carries, as 8 hex digits with the top byte set to `00` (the game uses only its low 24 bits). Each dialogue line the plugin adds needs that file for each voice type its speaker conditions name (GetIsID on an NPC, or GetIsVoiceType), or in any voice-type folder when they name none, so a line that would play silent is caught before release. Player lines, lines with no responses and lines that share another line's audio are skipped. Each `Voices_<language>.ba2` archive is checked on its own. A mod with dialogue and no voice files at all gets one NOTE instead of a warning per line, and `.wem` files with no `.ffxanim` lip file beside them get a NOTE. A line whose GetIsID speaker has no voice type of its own (for example an NPC that takes its voice from a template) isn't checked for that speaker, and one NOTE names it. A plugin whose masters aren't all installed isn't checked: it gets one NOTE saying so. `--verbose` logs every line checked.

- sf-mod-check is on nuget.org: `dotnet tool install --global sf-mod-check` installs it with no download. The release workflow pushes the tool package there with nuget.org Trusted Publishing (no stored key). The GitHub release files are unchanged.
- `patch check` says `NOT CHECKED` (not "UP TO DATE ... nothing was checked" with exit 0) for a patch that isn't in the active load order. The exit code stays 0, so a script that must tell the two apart reads the RESULT line or the JSON status. The release header counts say `1 plugin` and `1 archive` (not `1 plugins`). `find --json` for a name that isn't found carries the same reason as the text RESULT line. The CA1831 and CA1416 analyzer warnings are cleared.
- The MO2 rerun command in the `conflict` reports and AI prompt and in `patch-report.md` repeats the `--data` and `--extra-data` you gave, so it reads the same files. Before, it left them out. A folder given with a trailing backslash (`--mo2`, `--data` or `--extra-data`) is written without it, so the pasted command doesn't break.

### Example

A made-up mod, `MyVoicedMod.esm`, has two dialogue lines. `MyGreeting` is spoken by either of two voice types (a GetIsVoiceType condition on a form list of `MyGuardVoice` and `MyMerchantVoice`); `MyFarewell` names no voice type. The zip ships loose voice files for `MyGuardVoice` only, and no lip file for `MyFarewell`:

    sf-mod-check release MyVoicedMod-1.0.0.zip

These are the voice lines of a real run on that made-up mod (the other lines left out):

    WARNING  [voice-missing] MyVoicedMod.esm: dialogue line MyGreeting (000805:MyVoicedMod.esm): no voice file for voice type mymerchantvoice in its loose files and archives (expected sound\voice\myvoicedmod.esm\mymerchantvoice\00000123.wem), so the line plays silent for that speaker. Add the file, or remove that voice type from the line's conditions
    NOTE     [voice-missing] MyVoicedMod.esm: 1 voice file in its loose files and archives with no .ffxanim beside it (first: sound\voice\myvoicedmod.esm\myguardvoice\00000124.ffxanim): the line plays but the lips don't move

sf-mod-check 0.17.0 checked no voice files: its only word on them was "Voice files were not checked."

## 0.17.0 (2026-11-24)

### What's new

- `triage` gives the full difference for each field a mod changes in an official record. A new table, "Changes to official records, field by field", follows "Changes to official records" in the HTML, text and JSON reports. It has one row per changed value or list entry, with its path inside the field (for example `Stages[Index 100].LogEntries[0].Entry`), its kind, and the whole value before and after. Before, the only table cut each field's whole value at 160 characters, so a change inside a big record such as a quest couldn't be seen.
- It names two kinds of difference that are often harmless. `same entries, other order` is a list that holds the same entries in another order, such as an alias's factions. `same English text, translations dropped` is a text whose English is unchanged, but the official plugin keeps it in every language and the mod stores it once, so the game shows English in every language. The plugin's NOTE counts both, and says how many of its changed fields differ only in their translations.
- A field whose only difference is dropped (or added) translations is now listed in both tables. Before, triage didn't list it at all, because its comparison reads only the English text. `check`, `conflict` and `patch` don't change: they still compare the English text only.
- Padding (the bytes Mutagen names `Unused`, which the game doesn't read) gets no rows of its own, so a leveled list whose entries another tool resaved shows only its real changes. A field whose only difference is padding gets one row that says so.
- Limits: at most 200 rows per record (and 200 more for its rows of the two translation kinds, so those never crowd out a real change, even inside the same field) and 10,000 in the report (real changes first), and 2,000 characters per value. Each cut says how much it left out. A list of more than 2,000 entries that has no key to match its entries by, and whose length changed, gets one `changed` row that says so. JSON keys are only added: the new table is one more entry in `tables`.

### Example

A made-up mod, `MyQuestFix.esm`, overrides a quest from a localized official plugin (a made-up one here). The mod isn't localized, and it reorders one alias's factions:

    sf-mod-check triage MyQuestFix --game <Data folder>

This is the new table in `MyQuestFix-triage.txt` from a real run on these made-up plugins (the Plugin and Record columns left out):

    -- Changes to official records, field by field (2 rows) --
    Field    Path                    Kind                                     Before                                        After
    Aliases  Aliases[ID 5].Factions  same entries, other order                [000800:Starfield.esm; 000801:Starfield.esm]  [000801:Starfield.esm; 000800:Starfield.esm] (first different at entry 1 of 2)
    Name     Name                    same English text, translations dropped  "My Quest"                                    "My Quest"

sf-mod-check 0.16.2 listed only the Aliases field, with both values cut at 160 characters, and not the Name field.

## 0.16.2 (2026-11-24)

### What's new

- `check --masters-dir` now reads the checked plugin's own archives (`<plugin> - Main.ba2`) and loose files from the plugin's own folder. Before, `--masters-dir` took the plugin's folder out of the assets search, so a script packed in the mod's own archive was a false `ERROR [assets]` and the exit code was 1, while `release --masters-dir` passed the same files.
- The plugin's own archives are looked for in the plugin's own folder first, then each `--masters-dir` folder, then the Data folder. A master's archives and the archives the INIs list are looked for where the masters are: each `--masters-dir` folder, then the Data folder (with no `--masters-dir`, the plugin's own folder, then the Data folder). When two folders hold an archive of the same name, the first one in that order is used.

### Example

A made-up add-on built into `dist\`: `MyMod.esm` attaches a quest script, and the script is packed in `dist\MyMod - Main.ba2`. `empty\` is an empty folder:

    sf-mod-check check dist\MyMod.esm --masters-dir empty

What it prints on stdout (a real run):

    sf-mod-check 0.16.2 check: MyMod.esm (light master, 1 masters, 6 records, 0 overrides (0 ITM), 8 links)
    RESULT: OK, 0 errors, 0 warnings (MyMod.esm: 6 records, 8 links; 3.9 s)

The exit code is 0. sf-mod-check 0.16.1 printed `ERROR [assets] script ... is in no loose file or loaded archive` for the same files and exited 1. Without `--masters-dir`, both versions print OK.

## 0.16.1 (2026-11-24)

### What's new

- `find` now prints each entry of a list field on its own line under the field's count, at most 50 per list. Before, a list showed only its count, so a record's conditions couldn't be read.
- A condition prints as `[OR ]Function(parameters) operator value (run on ...)`, for example `GetGlobalValue(MyGlobal [000801:MyMod.esm]) == 1 (run on Subject)`. Links show as `EditorID [FormKey]`, also when the link goes to a light master's record.
- `find --plugin <plugin file>` reads only that plugin and its masters, from any folder, with no Plugins.txt. Use it for a downloaded mod or a patch that isn't installed. Each master is looked for in the plugin's own folder, then in each `--masters-dir` in the order given, then in `--data`.
- With no record given, `find --plugin` lists every record the plugin holds, new records and overrides, each with the same fields as a lookup. It prints at most `--max <n>` records (default 100; `--max 0` lists them all), counts the rest, and ends with a summary of all of them, by type. `--type` narrows the list.
- `--plugin` doesn't go with `--plugins`, `--mo2` or `--extra-data`, and `--masters-dir` and `--max` need `--plugin`: each of these stops with exit code 2 and names the right option. A master in none of the folders is exit code 2 too, and so is a console FormID with `--plugin` (give an EditorID or a FormKey, since a console FormID needs the game's whole load order) and a `--plugin` file that can't be opened.
- `--json` adds `entries` to each match (each list field's entries as text), and a whole-plugin listing adds `plugin`, `total`, `listed` and `byType`. The other keys are unchanged.
- With `--mo2`, `conflict`, `patch` and `find` also look in `Documents\My Games\Starfield\Data` when it exists, after the MO2 mods and before Data, because MO2 merges that folder into its view too. Which of that folder and Data wins a file that is in both hasn't been checked.

### Example

Three made-up plugins, none of them in a game's Data folder. `masters\` holds `BaseQ.esm` (the magic effect `BQ_Effect` and the global `BQ_Global`) and the light master `LightM.esm` (the actor value `LM_Value`). `patch\Patch.esm` overrides `BQ_Effect` with two conditions and adds three keywords. `Data\` is an empty folder, so no game is needed:

    sf-mod-check find --plugin patch\Patch.esm --masters-dir masters --data Data --type MGEF

What it prints on stdout (a real run):

    sf-mod-check 0.16.1 find: every record of type MGEF in Patch.esm (load order: Patch.esm and its 2 masters)

    BQ_Effect [000800:BaseQ.esm] MGEF
      defined in: BaseQ.esm
      winner: Patch.esm
      fields:
        Unknown2: (6 bytes)
        Conditions: (2 entries)
          - OR GetValue(LM_Value [000800:LightM.esm]) == 0 (run on Subject)
          - GetGlobalValue(BQ_Global [000801:BaseQ.esm]) == 1 (run on Subject)

    Patch.esm holds 4 records: 3 new, 1 override; by type: KYWD 3, MGEF 1
    RESULT: FOUND 1 record of type MGEF in Patch.esm (0 s)

The exit code is 0. Without `--type` it lists all four records. Without `--masters-dir` it stops with exit code 2 and says that `BaseQ.esm`, a master of `Patch.esm`, wasn't found and where to put it.

## 0.16.0 (2026-11-24)

### What's new

- A new command, `find`, looks up one record in your load order and changes nothing. Give it an exact EditorID (letter case doesn't matter), a FormKey such as `01295A:Starfield.esm`, or an 8-digit FormID as the game's console shows it, such as `0001295A`.
- For each record it finds, it prints the EditorID, FormKey, record type and name, the plugin that defines the record, the plugin that wins it in the load order, the other plugins with a copy, and the winning copy's main fields (links as `EditorID [FormKey]`, lists as a count, at most 40 lines).
- `--type <SIG>` keeps only records of one type, such as `LCTN` or `MISC`. `--json` prints one JSON object instead of the text.
- The load order comes from `--plugins` (default: the game's own Plugins.txt), `--data` and `--extra-data`, the same options `conflict` reads, or from an MO2 profile with `--mo2` (below).
- A console FormID is read the way the game numbers plugins: full plugins `00` to `FC`, medium plugins `FD` and one more byte, light plugins `FE` and three more hex digits, from each plugin's header flags (a `.esl` file is always light).
- Exit codes: 0 found, 1 not found (with a `HINT:` line that says what was searched), 2 couldn't run. `find --help` exits 0.
- `conflict`, `patch` and `find` read a Mod Organizer 2 profile with `--mo2 <MO2 folder>` and `--profile <name>` (default: the profile selected in MO2). Before, they saw only the real Data folder, so under MO2 they missed every mod. The rules follow sf-load-order 0.2.2.
- With `--mo2`, the order comes from the profile's `loadorder.txt` (else its `plugins.txt`), and the on/off marks from `plugins.txt`. Plugins, archives and loose files are looked up in `--extra-data`, then MO2's Overwrite folder, then each enabled mod from the top of `modlist.txt` down, then Data. The Data folder is `--data`, else the `Data` folder in MO2's game path, else Steam's usual one.
- An enabled mod with no folder, or a profile with no `modlist.txt`, is a load-order problem in the report. `--mo2` with `--plugins`, or `--profile` without `--mo2`, stops with exit code 2.
- With `--mo2`, the patch report says to add the patch in MO2 with Create empty mod. `--out` may not be an MO2 mod or Overwrite folder.
- Not yet: archives listed only in a profile's own INI files, and `--mo2` for `check`, `triage` and `patch check`.
- The README and AGENTS.md now say the Creations check runs on the `creations-out` folder that sf-mod-build writes, and AGENTS.md's "last run" note names this version.

### Example

A made-up `FindBase.esm` defines the misc item `FB_Misc` ("Made-up Widget", value 5), and two made-up mods, `FindMedium.esm` and `FindLight.esm`, change its value. All three are in `Plugins.txt`:

    sf-mod-check find fb_misc --data Data --plugins Plugins.txt

What it prints on stdout (a real run, with the folder shortened):

    sf-mod-check 0.16.0 find: fb_misc in 3 plugins (Plugins.txt (...\example\Plugins.txt), 3 active entries)

    FB_Misc [000800:FindBase.esm] MISC "Made-up Widget"
      defined in: FindBase.esm
      winner: FindLight.esm
      also in: FindMedium.esm
      fields:
        Value: 9
    RESULT: FOUND 1 record (1 s)

The exit code is 0. A misspelled EditorID (`FB_Misk`) prints a `HINT:` line and `RESULT: NOT FOUND (no record with EditorID FB_Misk in 3 plugins)`, with exit code 1.

## 0.15.2 (2026-11-23)

### What's new

- `release` takes `--accept <rule>:<plugin>:<detail>` to accept one known finding, for a mod that ships a plugin with a known gap in someone else's work, such as a script another author's plugin names that ships nowhere: `--accept script-missing:OtherMod.esm:OtherMod:Toggle`.
- `--accept-file <file>` reads the same entries from a text file, one per line. A `#` starts a comment, and blank lines are skipped.
- An entry names one rule (`script-missing`, `model-missing`, `mesh-missing`, `texture-missing`, `material-missing`, `sound-missing` or `face-missing`), the plugin's file name, and the script's name or the missing file's path. Case doesn't matter, and wildcards aren't allowed.
- An accepted finding still prints, as an `ACCEPTED` line that names the entry and where it came from, and it no longer counts toward FAIL or the exit code. The RESULT line adds `, n accepted` when an entry accepted a finding.
- An entry that matches nothing is a WARNING (rule `accept`), so a stale entry shows. A malformed entry, or an `--accept-file` that can't be read, stops the check (exit 2) and says what is wrong.

### Example

A made-up `MyMod-1.0.0.zip` ships `OtherMod.esm`, whose author's records attach the scripts `OtherMod:Toggle` and `OtherModDoorTest`, and neither script ships anywhere. Without entries the check fails (exit 1) with two `PROBLEM  [script-missing]` lines. `known-gaps.txt` holds:

    # OtherMod.esm by another author names two scripts that ship nowhere
    script-missing:OtherMod.esm:OtherMod:Toggle
    script-missing:OtherMod.esm:OtherModDoorTest
    script-missing:OtherMod.esm:OtherMod:OldName   # left from an older version

    sf-mod-check release MyMod-1.0.0.zip --accept-file known-gaps.txt

What it prints (a real run, with the first line left out):

    sf-mod-check 0.15.2 release (basic profile): MyMod-1.0.0.zip (1 files, 1 plugins, 0 archives)
    WARNING  [accept] accept entry matched nothing: script-missing:OtherMod.esm:OtherMod:OldName (from known-gaps.txt line 4). Check the rule, the plugin's file name and the detail against the finding, or remove the entry.
    NOTE     [dmmdeps] DMMDeps wasn't given (--dmmdeps), so only sf-mod-check's own check of the files the plugins need ran: attached scripts, models, the .mesh geometry of the mod's own models, materials, textures, NPC face data and the sounds of the mod's own sound banks. Voice files were not checked.
    NOTE     [plugin-check] OtherMod.esm: OK, 0 errors, 0 warnings (light master, 0 masters, 1 records, 0 overrides (0 ITM), 0 links)
    NOTE     [mutagen-gap] OtherMod.esm: 1 own records, 0 overrides, 0 compared with their master's copy
    ACCEPTED [script-missing] OtherMod.esm attaches script OtherMod:Toggle, but scripts\othermod\toggle.pex is in none of MyMod-1.0.0.zip's loose files or archives, a --masters-dir mod's archives or the game's archives (used by RN_Misc [MISC:000800:OtherMod.esm]). Put the compiled script in the zip or its archive, or give --masters-dir the folder of the mod it comes from. (was a PROBLEM; accepted by known-gaps.txt line 2 script-missing:OtherMod.esm:OtherMod:Toggle)
    ACCEPTED [script-missing] OtherMod.esm attaches script OtherModDoorTest, but scripts\othermoddoortest.pex is in none of MyMod-1.0.0.zip's loose files or archives, a --masters-dir mod's archives or the game's archives (used by RN_Misc [MISC:000800:OtherMod.esm]). Put the compiled script in the zip or its archive, or give --masters-dir the folder of the mod it comes from. (was a PROBLEM; accepted by known-gaps.txt line 3 script-missing:OtherMod.esm:OtherModDoorTest)
    RESULT: OK (0 problems, 0 to review, 1 warnings, 2 accepted)

The exit code is 0. The third entry matched nothing, so it is a WARNING.

### Changed

- `--version` says 0.15.2.

## 0.15.1 (2026-11-23)

### What's new

- The `release` rule `archive-name` now warns about a plugin's archive that the game doesn't load by itself. By itself the game opens only the parts `Main` and `Textures` after `<plugin> - `, each also numbered `01` to `99` (it stops at the first missing number), and the voice archive of each language, such as `Voices_en`.
- An archive such as `MyMod - Sounds.ba2` is a WARNING: the part isn't `Main`, `Textures` or a voice archive.
- A numbered archive after a gap is a WARNING: with `MyMod - Main01.ba2` and `MyMod - Main03.ba2` but no `MyMod - Main02.ba2`, the game loads `Main01` only. The numbers start at `01` even when the unnumbered archive is there, so `MyMod - Textures02.ba2` without `Textures01` is a WARNING too.
- The suggested new name is never an archive that is already there: `MyMod - Main.ba2` when it is free, else the first free `MyMod - MainNN.ba2` (for a patch's archive named after another mod, that mod's archives in the Data folder and the `--masters-dir` folders count too). An Xbox archive keeps its suffix (`MyMod - Sounds_xbox.ba2` is told `MyMod - Main_xbox.ba2`), and two archives of one zip are never told the same name.
- These are WARNINGs, not failures, because an INI archive list (for example `sResourceIndexFileList` in the `[Archive]` section) can load such an archive on purpose.
- A language's voice archive (`MyMod - Voices_en.ba2`, `MyMod - Voices_de.ba2`), named the way the official add-ons ship theirs, passes too.
- The Xbox twins (`MyMod - Main_xbox.ba2`) still pass, and the 0.14.0 PROBLEM and WARNING cases are unchanged.
- With both `Foo.esm` and `Foo - Patch.esm` in the zips, `Foo - Patch - Main.ba2` counts as the archive of `Foo - Patch.esm`.

### Example

A made-up `MyMod-0.1.0.zip` holds `MyMod.esm`, `MyMod - Main.ba2`, `MyMod - Main01.ba2`, `MyMod - Main03.ba2` and `MyMod - Sounds.ba2`:

    sf-mod-check release MyMod-0.1.0.zip

What it prints (a real run, with the first line left out):

    sf-mod-check 0.15.1 release (basic profile): MyMod-0.1.0.zip (5 files, 1 plugins, 4 archives)
    WARNING  [archive-name] MyMod-0.1.0.zip: archive MyMod - Sounds.ba2: the game loads a plugin's archives by itself only when the part after " - " is Main or Textures (optionally numbered 01 to 99) or a voice archive such as Voices_en, so it doesn't load this one by itself. An INI archive list (for example sResourceIndexFileList in the [Archive] section) can still load it on purpose; if that is the plan, ignore this warning. Otherwise rename it, for example to MyMod - Main02.ba2.
    WARNING  [archive-name] MyMod-0.1.0.zip: archive MyMod - Main03.ba2: the game loads numbered archives from 01 upward and stops at the first missing number, and there is no MyMod - Main02.ba2, so the game doesn't load this archive by itself. An INI archive list (for example sResourceIndexFileList in the [Archive] section) can still load it on purpose; if that is the plan, ignore this warning. Otherwise number the archives 01, 02 and so on without gaps.
    NOTE     [dmmdeps] DMMDeps wasn't given (--dmmdeps), so only sf-mod-check's own check of the files the plugins need ran: attached scripts, models, the .mesh geometry of the mod's own models, materials, textures, NPC face data and the sounds of the mod's own sound banks. Voice files were not checked.
    NOTE     [plugin-check] MyMod.esm: OK, 0 errors, 0 warnings (full master, 0 masters, 0 records, 0 overrides (0 ITM), 0 links)
    NOTE     [mutagen-gap] MyMod.esm: 0 own records, 0 overrides, 0 compared with their master's copy
    RESULT: OK (0 problems, 0 to review, 2 warnings)

The exit code is 0, since WARNINGs don't fail a release. 0.15.0 printed neither WARNING.

### Changed

- `--version` says 0.15.1.

## 0.15.0 (2026-11-23)

### What's new

- A new command, `sf-mod-check gap <plugin>`, runs the Mutagen gap check (the `release` command's `mutagen-gap` rule) on one plugin without a zip. It prints the same lines as before and then a RESULT line: `RESULT: OK (0 errors, n warnings)`, `RESULT: FAIL (n errors, n warnings)` or `RESULT: CANNOT CHECK (...)`. Exit codes are 0 for no errors, 1 for errors and 2 when it can't check, such as a missing master.
- Masters are looked for in the plugin's own folder, then each `--masters-dir` in order, then `--data`. The other options are `--quiet`, `--verbose` and `--log <file>`.
- `release --tested <zip|ba2>` compares the release with the build you tested in the game (rule `tested`). Compiled scripts are compared by meaning, leaving out what changes on every build (the string table's order, the order of variables, properties, functions and locals, temporary variable names, the compile time, the user and machine). Plugins are compared byte for byte. A difference is a REVIEW line; a script that can't be read is a PROBLEM, and a `--tested` zip or `.ba2` that can't be read is one PROBLEM and nothing is compared.
- `release --stage <folder>` checks the folder the release was built from against its archives (rule `stage`). A staged file in no archive and not loose in the zip is a PROBLEM, and a file in an archive that isn't staged is a REVIEW line.
- `release --psc <folder>` lints script sources that don't ship in the zip: the folder is linted instead of the zips' `Scripts\Source`, and a finding's path is shown relative to it. `release --psc-import <folder>` adds another mod's sources to the lint's imports, after the vanilla sources. Both can be given more than once and need `--papyrus` and `--ck-sources`; without them one NOTE says the folders were not used. A folder that doesn't exist stops the check with exit 2.
- `release <zip|folder|ba2|plugin>...` takes a stage folder, a `.ba2` or a plugin as well as zips, so you can check a build before you zip it. A folder is read where it is and nothing is written into it. The loose `.ba2` and plugin files of one run are checked together as one package named `loose files`. The zip-only rules (`one-plugin`, `root-md`) skip a folder or the loose files, and one NOTE (rule `not-a-zip`) says so. A folder inside the game folder is refused (exit 2), as is a run with two loose files of the same name.
- `patch` also writes `patch-sources.json` beside the patch: what the patch was built from. It holds the patch's size and SHA-256, the load order by file name (never paths), each master's position, size, date and SHA-256, and for each patched record the plugins whose copies it used, each with a 16-digit hash of that copy. A plugin saved again without changes keeps its hashes, and any changed field changes them, so a later check can tell which patched records a mod update really changed. With nothing to patch, an old `patch-sources.json` is removed with the old patch.
- A new command, `sf-mod-check patch check <patch.esm>`, tells you whether a conflict patch is still up to date. It reads the `patch-sources.json` beside the patch and the load order as it is now, and changes nothing. It reports a master that is gone or off (PROBLEM `[removed]`), a master or plugin that now loads after the patch (`[moved]`; official BlueprintShips files always load last and are never reported), a master whose update changed a patched record (`[updated]`; a NOTE when the update left those records alone), a plugin that now changes a patched record (`[new-editor]`), another spelling of the patch that is active too (`[duplicate]`), a patch file that isn't the manifest's build (`[patch-changed]`) and a patch that isn't active (NOTE `[patch-off]`). It ends with `RESULT: UP TO DATE`, `RESULT: REBUILD (n reasons)` or `RESULT: CANNOT CHECK (...)`, exits 0, 1 or 2, and writes the findings as JSON with `--json <file>`. `patch --help` names it.
- `release --profile creations --size-total` counts every input of the run as one Creation for the 2 GB rule (`creations-size`), for a Creation you build from several parts. Without it, each input is its own Creation, as before. `--size-total` without `--profile creations` is a bad argument (exit 2).
- The `conflict` report's pair tables (report.md and report.html) have a new **Lost fields** column: the fields a mod loses to an official `BlueprintShips-*.esm` file, which no load order or patch brings back. Before, those fields were counted in no column. In report.html such a pair's heading also gets an "n lost" badge. conflicts.json is unchanged, so sf-load-order reads it as before.
- The `assets` check (in `check`, `conflict` and `release`) now looks for the `.mesh` geometry files that a mod's own `.nif` files name, each a WARNING when missing, because that part of the model doesn't show in the game. The names come from the `.nif` file's shapes, and both the game's short form (`<folder>\<file>`) and a full `geometries\...\<name>.mesh` path are understood. A shape whose geometry is inside the `.nif` names no file. A `.nif` whose shapes can't be read is one WARNING (a NOTE in `release`) naming the file.
- `release` has a new rule, `mesh-missing` (WARNING). It runs with `--dmmdeps` too, since DMMDeps doesn't follow the geometry a `.nif` names. The NOTE shown when `--dmmdeps` isn't given now lists the `.mesh` geometry among what was checked.
- `conflict`: a missing mesh counts in the RESULT line and the report's summary ("1 mesh"), and its action says "parts of those models don't show". conflicts.json lists it under `missingFiles` with `kind` `mesh`; `missingAssets` keeps only scripts and models, so sf-load-order counts as before. The report's "What this report does not check" line no longer lists the mods' own `.mesh` geometry.
- `triage` reports the `release` rule `file-name` too, as LOOKs in its Files section: a file name, loose or inside one of the mod's archives, with a character outside plain ASCII, and a loose path inside Data over 200 characters. The same files are skipped as in `release` (the `fomod` folder, and files at the top of Data other than plugins, archives and INI files). Up to 5 are named, then one LOOK counts the rest; `--verbose` logs each one.
- `release` rule `face-missing` has a second NOTE: an override that changes another plugin's NPC face, while every baked face file found comes from outside the zips (the defining plugin's own), shows the old face in the game, so the NOTE says the baked face is stale and how to bake it again.

### Example

Check a made-up release against the build you tested and the folder you built it from. `MyMod-0.1.0.zip` is the build you tested in the game. `MyMod-0.1.1.zip` is the release: its `MyMod.esm` was saved again after the test, and its `MyMod - Main.ba2` holds `misc\mymod\notes.txt`. The `Stage` folder holds that file and `misc\mymod\ranks.txt`, which was left out of the archive:

    sf-mod-check release MyMod-0.1.1.zip --tested MyMod-0.1.0.zip --stage Stage

What it prints (a real run, with the first line left out):

    sf-mod-check 0.15.0 release (basic profile): MyMod-0.1.1.zip (2 files, 1 plugins, 1 archives)
    PROBLEM  [stage] staged, missing from the archives: misc\mymod\ranks.txt (the game won't see it; pack it again, or ship it loose in the zip)
    REVIEW   [tested] plugin differs from the tested build (expected only if its records changed): MyMod.esm
    NOTE     [dmmdeps] DMMDeps wasn't given (--dmmdeps), so only sf-mod-check's own check of the files the plugins need ran: attached scripts, models, the .mesh geometry of the mod's own models, materials, textures, NPC face data and the sounds of the mod's own sound banks. Voice files were not checked.
    NOTE     [plugin-check] MyMod.esm: OK, 0 errors, 0 warnings (full master, 0 masters, 0 records, 0 overrides (0 ITM), 0 links)
    NOTE     [mutagen-gap] MyMod.esm: 0 own records, 0 overrides, 0 compared with their master's copy
    RESULT: FAIL (1 problems, 1 to review, 0 warnings)

The exit code is 1. 0.14.0 had neither option, and on the release zip alone it said OK.

### Changed

- The README's opening list now names all seven commands and what `release` checks, and its `release` section has a worked example of the `archive-name` and `file-name` rules.
- `--version` says 0.15.0.

## 0.14.0 (2026-11-23)

### Added

- The `assets` check (in `check` and `conflict`) looks for materials and textures, each a WARNING when missing.
- It reads the materials a record names (a texture set's material and a few other fields) and the textures it names (a perk icon file, a lens flare sprite, a particle texture).
- It reads the material names in the plugin's own `.nif` files, and the textures and parent materials in its own `.mat` files.
- "Its own" means a loose file that a record, `.nif` or `.mat` of the plugin names, or any `.nif` or `.mat` in an archive named after the plugin. Other mods' and the game's files are looked up by name only.
- A material also counts when a material database holds it: any `.cdb` file in a loaded archive or loose under `materials\`. The game's (`materials\materialsbeta.cdb`) holds all of its own materials, and DLC and mods ship their own (`materials\creations\<plugin>\materialsbeta.cdb`).
- `--verbose` logs each database read with its count of material IDs.
- LOD meshes (`meshes\lod\`) in a plugin's own archive are read only when a record names one, since LOD isn't checked.
- If no database can be read, one WARNING says how many materials couldn't be checked, and none of them is called missing.
- A `.nif` or `.mat` that can't be read is one WARNING naming the file, never a crash.
- Texture archives (`<plugin> - Textures.ba2`) are read for their texture names. Before, only their type was read, for the archive count.
- `release` has two new rules, `material-missing` and `texture-missing` (WARNING). They are left out with `--dmmdeps`, which reports these files itself.
- The `assets` check reads each Wwise sound bank (`.bnk`) in an archive named after the plugin. Every sound the bank streams must be a `sound\soundbanks\<id>.wem` file the game can find, else a WARNING.
- Sounds held inside the bank need no file. Only bank version 140, the game's own, is read; a bank of another version, or one that can't be read, is one WARNING naming the file.
- `release` has a new rule, `sound-missing` (WARNING), which also reads the zip's loose sound banks. It runs with `--dmmdeps` too, since DMMDeps doesn't read sound banks.
- `release` has a new rule, `face-missing` (NOTE). An NPC a plugin adds with its own face, or an override that changes an NPC's face, should ship its baked face files: a `facegeom` `.nif` and four `facecustomization` textures, named after the defining plugin and the NPC's local ID.
- It is a NOTE only when none of the five files is there, because some of Bethesda's own NPCs have none or only part of them. NPCs whose template gives their Traits aren't looked at. It runs with `--dmmdeps` too, since DMMDeps can't see face files.
- `check` and `conflict` don't look for face data.
- `release` has a new rule, `archive-name` (PROBLEM). A `.ba2` that isn't named `<plugin> - <part>.ba2` beside a plugin in the zips, the Data folder or a `--masters-dir` folder never loads. The Xbox twin `<plugin> - <part>_xbox.ba2` passes.
- It is a WARNING instead in a zip that holds no plugin, or when an INI in the zip lists the archive.
- `release` has a new rule, `file-name` (WARNING): a file or a name inside an archive with a non-ASCII character, or a loose path inside Data over 200 characters (Windows' 260-character limit under Steam's usual Data folder). The zip's `fomod` folder is skipped, and so are the files at the top of Data other than plugins, archives and INI files (a README or an image there). Files in any other folder are checked. Up to 5 are named per zip, then one line counts the rest.
- `conflict`: the RESULT line and the report's summary add textures, materials and sounds to the missing-asset count when there are some. conflicts.json lists these in a new top-level key, `missingFiles` (the same item keys as `missingAssets`; `kind` is `material`, `texture` or `sound`). `missingAssets` keeps only scripts and models, so tools that read it, such as sf-load-order 0.1.3, count as before.

### Changed

- A texture link with no `.dds` or `.png` ending is a name, not a file, so it isn't looked up. Perks name their icon that way.
- `release`'s NOTE when `--dmmdeps` isn't given, and the conflict report's "What this report does not check" line, now name what the assets check covers.
- `conflict`: the summary row "Missing scripts and models" in report.md is now "Missing assets", like the HTML report's card and section.
- `conflict`: a missing-asset action names each kind and what it does in the game, for example "2 missing models and 1 missing material; those records show an empty or error mesh and those surfaces look wrong".
- The `WARNING assets` line of a check that stopped, and `conflict`'s matching "Tool limits hit" line, now name materials, textures and sounds as well as scripts and models. So do `conflict`'s progress line on stderr ("Checked scripts, models, materials, textures and sounds: ...") and the README's `--master-archive` text.
- `--version` says 0.14.0.

### Example

Check a made-up mod zip before release. `MyMod-0.1.0.zip` holds `MyMod.esm`, `MyMod - Main.ba2` with one model, `meshes\mymod\crate.nif`, whose material the mod doesn't ship, and a second archive named `MyMod_Extra.ba2`:

    sf-mod-check release MyMod-0.1.0.zip

What it prints (a real run, with the first line left out):

    sf-mod-check 0.14.0 release (basic profile): MyMod-0.1.0.zip (3 files, 1 plugins, 2 archives)
    PROBLEM  [archive-name] MyMod-0.1.0.zip: archive MyMod_Extra.ba2: its name has no " - " part, so the game never loads it. The game loads an archive only when it is named "<plugin> - <part>.ba2" (with spaces around the dash) beside a plugin of that name, or when an INI lists it; rename it, for example MyMod - Main.ba2 for MyMod.esm
    WARNING  [material-missing] MyMod.esm: the material materials\mymod\crate.mat is in none of MyMod-0.1.0.zip's loose files or archives, a --masters-dir mod's archives or the game's archives, and isn't in any of their material databases (used by meshes\mymod\crate.nif). Put the file in the zip or its archive, or fix the path in the file that names it.
    NOTE     [dmmdeps] DMMDeps wasn't given (--dmmdeps), so only sf-mod-check's own check of the files the plugins need ran: attached scripts, models, materials, textures, NPC face data and the sounds of the mod's own sound banks. Voice files and .mesh geometry were not checked.
    NOTE     [plugin-check] MyMod.esm: OK, 0 errors, 0 warnings (full master, 0 masters, 0 records, 0 overrides (0 ITM), 0 links)
    NOTE     [mutagen-gap] MyMod.esm: 0 own records, 0 overrides, 0 compared with their master's copy
    RESULT: FAIL (1 problems, 0 to review, 1 warnings)

The exit code is 1. With 0.13.0 the same zip passed with no warnings, although the game never loads `MyMod_Extra.ba2` and the crate has no material.

## 0.13.0 (2026-11-23)

### Changed

- `--help`, `-h` and `<command> --help` print the help on stdout and exit 0, with no RESULT line, for every command.
- Before, they exited 2, and `check`, `conflict` and `patch` added a `RESULT: CANNOT ...` line.
- A bad argument still exits 2 with its RESULT line, also when `--help` comes after it.
- `--version` says 0.13.0.
- `diff --json`: the README, AGENTS.md and the help now say that the RESULT line follows the JSON on stdout. For a file with only the JSON, add `--out <file>`. The output itself is unchanged.
- One rule for names from a plugin, script or zip, everywhere: control, line-break and invisible format characters print as `\n`, `\t` or `\uXXXX`.
- `conflict`, `patch`, `diff`, the reports and conflicts.json used to turn those characters into spaces; they now show the escape, as `release --profile creations` did.
- `release` escapes them in every step's findings, the header line and the RESULT line, not only in the creations step.
- The RESULT line of every command escapes them too when it quotes an error, so it stays one line.
- The `--log` and `--verbose` lines escape them too, and the later lines of one multi-line entry (a stack trace) are indented by two spaces.
- Ordinary names, accented letters and dashes print as before.
- `conflict` rates a file name stored as raw bytes (a city-map component's file) that differs only in letter case as "No effect", as it does a text field. `patch` leaves such a change alone.
- Raw bytes count as a file name only when they hold printable text of three characters or more with a dot or a path separator, and only letters in that text may differ.

### Added

- `patch` builds cells and worldspaces: the record itself, without a cell's placed objects and navmeshes or a worldspace's cells.
- An exterior cell brings its worldspace into the patch as the game uses it today, with no field changed; the report says so.
- A patched worldspace never carries RNAM, OFST or CLSZ, as Creation Kit overrides don't.
- A cell's traversals are taken whole from one plugin, never merged entry by entry.
- `patch` builds placed objects (REFR, ACHR and the other placed types), each in its cell's persistent or temporary list.
- A placed object brings its cell into the patch as the game uses it today, with no field changed and none of its other objects.
- `patch` builds navmeshes, each in its cell, with the cell brought in as the game uses it today when needed.
- A navmesh's mesh (geometry, NNAM, pre-cut entries) comes whole from one plugin, never field by field.
- When two plugins each changed a different part of one navmesh's mesh, today's mesh is kept and listed under choices.
- The `--pick` line printed for such a navmesh takes that plugin's whole mesh when you run it.
- A field `--pick` on any mesh field takes that plugin's whole mesh, with one report row saying the other plugins' mesh changes are dropped.
- A mesh `--pick` that names today's mesh and drops no change adds no row; one on a partial copy lacking part of the mesh isn't used, and says why.
- Field picks on one navmesh's mesh that name two plugins stop the run with exit 2 and an error naming both.
- A whole-record `--pick` takes a navmesh's mesh only when the mesh is one of its Choice fields and no field pick names the mesh.
- A field `--pick` (`<FormKey>:<Field>=<plugin>`) now works on any field, not only on Choice fields.
- It keeps that plugin's value where the patch would forward another mod's change; the report names the change it drops.
- A field `--pick` on a record with no lost change adds that record, as the game uses it today with the one field picked.
- Example: keep a worldspace's water empty when a mod filled it, with `--pick 0012AB:Starfield.esm:Water=Starfield.esm`.
- A pick that can't be used says why: no such field, the plugin doesn't hold the record, no mod overrides it, or the record isn't built (and why not).
- Of two field picks on one field, the later one decides, and the earlier one gets a "was not used" warning.
- In a merged component list, a component's kind counts as its identity only while no version holds two of that kind.
- With `--include-official`, cells, worldspaces, placed objects and navmeshes one official plugin loses to another are restored too.
- `--verbose` logs where each patched cell, placed object and navmesh goes, and each cell or worldspace added as a parent.
- `--verbose` also logs each placed object and navmesh left out because its cell's worldspace couldn't be read again.
- A parent cell or worldspace that can't be built leaves the patch with its objects, each listed under "Not built" with the reason; the rest is still written.
- A `--pick` on an object that leaves this way gets a "was not used" warning with that reason, and its report row goes.
- `patch --verbose` logs one line for every record it decides on: built (with the fields forwarded and the lists merged), left out as equal to today's, or not built and why.
- Dialogue and scenes are still listed under "Not built".

### Fixed

- `release` and `triage`: a bad argument (an unknown option, a missing or wrong value, an extra input or no input) now ends with a RESULT line, as the other commands do.
- That line is `RESULT: CANNOT CHECK (bad arguments; see the message above)` for `release` and `RESULT: NO REPORT (bad arguments; see the message above)` for `triage`. The exit code stays 2.
- `diff`: a condition (CTDA) whose only difference is its padding bytes is now noise, as the README said. Before, the record counted as changed (field `Conditions`) and `diff` exited 1.
- The padding left out is the 3 bytes after a condition's operator and the 2 bytes after its function index.
- A condition's parameters, the third one included, are still compared. `check` and `conflict` are unchanged.
- `release --profile creations`: Bethesda's own masters are now matched by exact name shape (`SFBGS` plus three hex digits, `sfta` plus two digits, and their `BlueprintShips-` files), as `check` does.
- Before, the `SFBGS*` and `SFTA*` patterns also let a mod such as `SFBGS003Fixes.esm` pass as official.
- The `[official]` patterns in `data\creations-masters.txt` now read `?` and `[...]` classes as Python's fnmatch does.
- Classes are read in lower case, as fnmatch on Windows does, so `[A-z]` means a to z, and `/` and `\` count as one character.
- One difference from fnmatch, on purpose: a name with a newline never matches, not even through `*`, `?` or `[!x]`.

### Example

Build a patch for a made-up load order in which two mods change different fields of one exterior cell, and a third mod changes only the cell's worldspace (the tests build these files):

    sf-mod-check patch --data Data --plugins Plugins.txt --out patch

What it prints (a real run, with the first line left out):

    Loaded 4 plugins (0 load-order problems) in 0 s
    5 records overridden by mods
    RESULT: OK, patch ...\patch\ConflictPatch.esm: 2 records, 1 fields forwarded, 0 picks used, 0 shared lists merged, 0 choices kept the winner's value, 0 records not built, 4 masters (report: ...\patch\patch-report.md; 1 s)

The report's list of records in the patch:

    - Cell B_Ext [000807:Base.esm]
      - WaterHeight from ModA.esm: changes water height from not set to 7
    - Worldspace B_World [000804:Base.esm]
      - the parent of patched cells, as the game uses it today (no field changed)

The worldspace keeps the third mod's change, and it goes in without RNAM, OFST and CLSZ. On the same files, 0.12.0 listed the cell under "Not built", so the change from `ModA.esm` stayed lost.

## 0.12.0 (2026-11-21)

### Changed

- `conflict`, `patch` and `triage` load the official `BlueprintShips-*.esm` files (Bethesda's ship blueprints) where the game does: after every plugin, oldest file first (by the file's modified time, then by name). Earlier versions loaded them with Bethesda's other files, before every mod, so a mod's change to a ship that a BlueprintShips file also changes was shown as winning when the game undoes it. A Plugins.txt line for a BlueprintShips file doesn't move it, as in the game.
- A mod that has a BlueprintShips file as a master gets a load-order problem ("the game loads BlueprintShips files after every mod, so this plugin loads before its master"). Its records are judged in the game's order; the master isn't moved forward for it. What it changes is judged against that master's version, which its author saw, so a change it makes to a base game ship the BlueprintShips file also changes is listed as lost, and a copy of the BlueprintShips file's values is an ITM. `triage` reports that line as a load-order note, not as "left out of the comparison".
- A BlueprintShips file whose master is a BlueprintShips file that loads after it keeps the BlueprintShips order (oldest first, then by name) and gets a load-order problem that says so. Problems about a plugin that still loads are added only once it has opened, so a plugin skipped for a missing master gets only the "plugin skipped" line.
- `patch`: when a copied value points at a record a BlueprintShips file defines, the patch gets that file as a master, and the report's Notes say that the game still loads it after the patch.
- `--verbose` and `--log` record where each BlueprintShips file went and why, and each one left out because its plugin is turned off.
- `conflict`: a mod's change lost to a BlueprintShips file gets its own recommendation: the file loads after every mod, so no load order or patch brings the change back, and the mod's edit to that ship doesn't reach the game (the advice names the record type when it isn't a ship). No move or patch is offered for it.
- `conflict`: a mod's edit of a record that a BlueprintShips file adds itself (the mod has that file as a master) is now listed as lost to that file, judged against the file's own version. Before, the mod's copy loaded first and was taken as the original, so the lost edit wasn't listed.
- `patch`: a record whose change is lost to a BlueprintShips file isn't built, because the patch loads before that file too. It is listed under "Not built" with the reason and counted in the RESULT line's records not built. The "Not built" heading no longer says every entry can be done in xEdit.
- `conflict`: a field lost to a BlueprintShips file is labeled **Lost** in the report tables (not Choice or Forwardable), and its summary line says there is nothing to do, instead of calling it a choice. The Forwardable and Choice counts leave such fields out.
- The navmesh info map (NAVI) keeps its own handling when a BlueprintShips file has its last copy: each plugin's copy lists only its own navmeshes, so `conflict` gives it the navmesh info map's note (not patched, don't copy it by hand) instead of the "doesn't reach the game" advice, and `patch` gives it the navmesh info map's reason.
- The RESULT line keeps its shape. Its "official" count is still the official changes undone by mods, so a mod's change lost to a BlueprintShips file is counted with the "mod vs mod" entries.
- `--version` says 0.12.0.

### Example

Check a made-up load order in which a mod changes a ship that `BlueprintShips-Starfield.esm` also changes (the tests build these files; the Plugins.txt even lists the BlueprintShips file before the mod):

    sf-mod-check conflict --data Data --plugins Plugins.txt --out report

What it prints (a real run, with the first three lines left out):

    Loaded 4 plugins (0 load-order problems) in 0 s
    1 records overridden by mods
    Checked scripts and models: 0 missing, 0 archives read
    sf-mod-check 0.12.0 conflict: 4 plugins (3 official, 1 mods), 1 records overridden by mods
    RESULT: OK, 1 lost-change entries (0 official, 1 mod vs mod), 0 benign entries shown apart, 0 ITMs, 0 load-order problems (report: ...\report\report.html; 1 s)

The report loads `BlueprintShips-Starfield.esm` last, after `ModA.esm`, and gives this recommendation:

    Medium: BlueprintShips-Starfield.esm (base game ship blueprints) loads after every mod, so no load order or patch brings this change back; the edit ModA.esm makes to this ship doesn't reach the game.

The ship's changed field is labeled **Lost** in the report's table. On the same files, 0.11.0 loaded the BlueprintShips file first and reported the opposite: `ModA.esm` winning, and the official change undone (`1 official, 0 mod vs mod`).

## 0.11.0 (2026-11-21)

### Added

- A new command, `diff <old> <new>`, compares two versions of a plugin, or of a mod (a .zip, .7z or .rar download, or a folder). Plugins in two mods are paired by file name, and a plugin in only one of them is listed as added or removed. Its options are `--data`, `--json`, `--out`, `--quiet`, `--verbose` and `--log`. It exits with 0 for no differences, 1 for differences and 2 for bad input or setup.
- `diff` compares records by their fields, not only their bytes, and names the top-level fields that changed. Own records that kept their type and EditorID under a new FormID are listed as renumbered (old and new FormID). A record whose bytes differ but whose fields are all equal (padding bytes, field order, -0 and +0) is counted as noise, which is no difference: a version that differs only by noise exits 0. Scripts and script properties are matched by name, since the game finds them by name, so scripts or properties that only changed places are noise; a changed name, flag or value, or one added or removed, is a change. Names are compared exactly (a change of letter case alone is a change, although the game ignores case), and an array property's elements keep their order.
- `diff` has detail views: placed objects and the other cell records grouped by their cell (added, removed, changed and moved to another cell), leveled-list entries added and removed (level, reference, count), and base-object swaps. EditorIDs of master records come from the masters in the mod or the Data folder (`--data`).
- `diff` is read-only: `--out` and `--log` never write onto an input, a plugin, an archive or a script, or inside an input folder (symbolic links and junctions on the way are followed for this check, also for the inputs; a path through a mounted volume or a device path is refused, and so is an NTFS stream name such as `A.esm:r.txt` or `mod::$INDEX_ALLOCATION\r.txt`; a link whose target doesn't exist yet is followed too, and a path is refused when this account can't look inside a folder on the way, so a link there can't be seen; hard links and 8.3 short names aren't detected), and they must be different files. The log is checked before it is opened, so a bad `--log` never empties an input.
- The `diff` option `--all` lists everything in the text report, including each cell's records (long lists are cut short otherwise; the JSON always lists everything).
- `diff` compares the other files of two mods: loose files by SHA-256, each archive's files (archives paired by name, each file hashed as stored), and changed scripts (.pex, loose or in an archive) by their objects, states and functions, names only. Any file difference is a difference; the RESULT line counts the files added, removed and changed. JSON keys `files`, `archives` and `scripts`.
- `diff` with `--verbose` or `--log` records what it read, how it paired plugins, archives and loose files, what it left out and why, each header change, renumbered record, changed record and changed file, and the result. Errors name the file and say what to do. The README has an Example with real output, and AGENTS.md lists every JSON key.

### Example

Compare two versions of a mod (here two folders of a small made-up mod, built by the tests):

    sf-mod-check diff MyMod-1.0 MyMod-1.1

What it prints (a real run, with the loose-file, archive and script sections left out):

    sf-mod-check 0.11.0 diff: MyMod-1.0 -> MyMod-1.1
    ...
    == MyMod.esm ==
      old: full, 0 masters, 8 records (8 own)
      new: full, 0 masters, 9 records (9 own)
      header: HEDR record count: 16 -> 17 (information only)
      header: HEDR next object ID: 822 -> 823 (information only)
      own records: 2 added, 1 removed, 3 changed; 4 the same
    ...
      leveled lists with changed entries (1):
        LVLI 000803:MyMod.esm MYM_VaultLoot: 2 added, 1 removed
          + level 1, 000802:MyMod.esm MYM_Coin, count 10
          + level 5, 000805:MyMod.esm MYM_NewToken, count 1
          - level 1, 000802:MyMod.esm MYM_Coin, count 5
      base-object swaps (1; placed objects whose base object changed):
        REFR 000821:MyMod.esm in 000810:MyMod.esm MYM_VaultCell: 000802:MyMod.esm MYM_Coin -> 000801:MyMod.esm MYM_Gem
      changed records (3; the fields that differ):
        MISC 000801:MyMod.esm MYM_Gem: Keywords
        LVLI 000803:MyMod.esm MYM_VaultLoot: Entries
        REFR 000821:MyMod.esm (no EditorID): Base
    ...
    RESULT: DIFFERENCES (1 plugin compared, 1 changed, 0 added, 0 removed; records: 2 added, 1 removed, 3 changed, 0 renumbered, 0 noise; files: 1 added, 0 removed, 3 changed)

The full output and a JSON excerpt are in the README, section "Compare two versions of a mod".

## 0.10.1 (2026-11-21)

### Changed

- `release --profile creations`: a script that names an SFSE plugin's script and calls `Game.IsPluginInstalled` only for official plugins (Starfield, the DLC, `BlueprintShips-Starfield.esm`, `SFBGS*` and `SFTA*` plugins) is a PROBLEM again, not a WARNING. A check for an official plugin doesn't guard the framework, so the framework calls still fail on consoles. The PROBLEM names the plugins the script tests. A script that tests any other plugin, or a name held in a variable, is still a WARNING.

### Fixed

- `release --profile creations`: a name that ends with a newline (`"Starfield.esm\n"`) no longer matches an official plugin's name.
- The same fix applies to the official-name checks of `check` and `conflict` (ITM and load-order rules).
- `release --profile creations`: official names now match the same way on every PC language (a Turkish Windows didn't match `BLUEPRINTSHIPS-STARFIELD.ESM`).
- `release`: the plugin-name rule (names Starfield drops from Plugins.txt), the `BlueprintShips` master rule, the private-file rule (permission records, comparison notes) and the game-script-source rule also match the same way on every PC language. On a Turkish Windows, `MyMod-CONSTELLATION.ESM` and `PERMISSION.md` slipped through.
- `release --dmmdeps`: the game's own archives (`BLUEPRINTSHIPS-STARFIELD - Main.ba2`, `CONTENTRESOURCES.ZIP`) are also recognized the same way on every PC language.
- `release --dmmdeps`: game archives are now told apart by the same official names `check` uses. Archives of `BlueprintShips-SFBGS*` plugins and of `sfta10` and later now count as the game's own, and a mod archive such as `SFBGSExtras - Main.ba2` no longer does.
- `release --dmmdeps`: a game archive must now be a `.ba2` named `<official plugin> - <part>.ba2`, the same test `triage` uses. Mod archives such as `SFBGS003.Fixes - Main.ba2` or `Starfield.Extras - Main.ba2`, and files that aren't archives, no longer count as the game's own.
- `release --dmmdeps`: on Linux and macOS, an archive DMMDeps names with a Windows folder (`Data\Starfield - Textures01.ba2`) is now recognized as the game's or a master's archive, and spaces or a line break after the name no longer hide a master's archive. Findings name such an archive by its file name, and one archive written with and without a folder is counted once.
- `triage`: script text that ends with a newline (`"MyMod.esm\n"`) is no longer reported as a plugin name, and file names match the same way on every PC language.

### Example

Check a mod's release zip against the Creations rules:

    sf-mod-check release --profile creations MyMod-0.1.0.zip

What it prints (a real run on a test mod's zip, its file names changed to MyMod here, with the NOTE lines and the second warning left out; this mod has no SFSE calls, so its findings are the same as in 0.10.0):

    sf-mod-check 0.10.1 release (creations profile): MyMod-0.1.0.zip (5 files, 1 plugins, 1 archives)
    WARNING  [creations-xbox] MyMod-0.1.0.zip:MyMod - Main.ba2: no MyMod - Main_xbox.ba2, so Xbox gets no archive (the Creation Kit warns "Creation for XBox that has no archives"); build the Xbox archive with Archive2's Xbox settings.
    RESULT: OK (0 problems, 0 to review, 2 warnings)

A mod whose script calls ConsoleAPI after checking only `Game.IsPluginInstalled("ShatteredSpace.esm")` now gets a `creations-framework` PROBLEM that says its check tests only official plugins, which doesn't guard the framework.

## 0.10.0 (2026-11-21)

### What's new

This release adds three checks to `check` (Story Manager and Planet Content Manager node overrides, ship systems, and condition aliases and functions), a `creations` profile for `release`, and an opt-in `patch` option for changes one official plugin loses to another. `conflict` now uses xEdit's field conflict priorities by default, so benign differences are shown apart instead of counted as lost changes.

- `check` has a new check, `trees`. It gives one WARNING for each override of an official Story Manager node (SMBN, SMQN, SMEN) or Planet Content Manager node (PCMT, PCBN, PCCN). Every mod that edits the same official node conflicts with the others, so the warning says the conflict-free way: add your own node to the tree rather than edit an official one. Bethesda's own plugins aren't flagged.
- `conflict` names these records as Story Manager or Planet Content Manager nodes in its impact text, with the same advice.
- `check` warns about a condition whose function number sf-mod-check doesn't know. Known means in Mutagen's list (607 functions) or used by the official masters, which use a few numbers Mutagen lacks; those come from a new data file, `data\condition-functions-seen.txt`. Before, such a condition went unreported.
- `check` lists ships. For every ship a plugin adds or overrides, the log gets its modules by system, its class (from the reactor), its three weapon slots and the required systems it lacks (cockpit, reactor, grav drive, engine, fuel tank, landing gear, docker, landing bay). The normal output gets one `SHIPS:` count line, only for plugins with ships. A new check, `ships`, gives one WARNING for each ship the plugin adds that has a cockpit but lacks a required system, and names the missing systems. A ship's record doesn't say who flies it, so the warning says a ship only NPCs fly can ignore it. Overrides, one-piece hulls (like the Starborn ships) and Bethesda's own plugins aren't flagged, and a missing shield is listed only.
- `release` has a new profile, `--profile creations`, for Bethesda Creations on PC, Xbox and PlayStation. It runs the `basic` rules plus the Creations ones. It fails on INI, DLL, EXE, ASI or SFSE files, on compiled scripts that name a script from an SFSE plugin, on masters that aren't Bethesda's and aren't known to be on Creations, on texture archives with no `_xbox.ba2` twin, and on a zip of more than 2 GB. A script that names an SFSE plugin's script and also calls `Game.IsPluginInstalled` is a WARNING instead, since it may use the plugin only when it's there; the WARNING names the plugins the script tests. It warns about other archives with no twin, `.wem` or `.bnk` sound (PC-format audio is silent on consoles), and `Debug.Notification` or `Debug.MessageBox` calls the player would see, read from the compiled scripts.
- `--creations-master <plugin>` allows another author's master that you have seen on Creations. The built-in list is a new data file, `data\creations-masters.txt` (taken 2026-11-18).
- `patch` has a new option, `--include-official`, off by default. It also brings back changes one official plugin loses to another, such as a reference one Trackers Alliance mission adds to a location and a later one drops. Without it, `patch` builds exactly what 0.9.1 built. `conflict` still doesn't list such losses.
- `check` gives a script or model path with a part that ends in a dot or a space (`meshes\armor.\helm.nif`) its own text. Windows trims such a part when it opens a loose file, and an archive doesn't. When the trimmed path is a loose file, the finding is a WARNING saying the game may load it on Windows but not once it is packed into a `.ba2`; otherwise the path is missing as before, and the finding names the trimmed path. Before, such a path was always reported missing.
- `check` now sees the conditions inside a package's target data (75 in 14 official packages, mostly the creature `CCT_*` packages), so the empty-parameter and unknown-function rules cover them. Mutagen read them all along; sf-mod-check's condition walk didn't enter a package's data inputs. `data\condition-params-seen.txt` was relearned with them.
- `check` warns about a condition in a quest, a dialogue response or a package that names an alias number its quest doesn't have (the quest itself, the response's topic quest, or the package's owner quest). The official masters have 229 such conditions, so a use an official version of the same record already has isn't flagged. Before, only scenes were checked for this.
- `--verbose` and `--log` list each record that lacks a field every official record of its type has, from a new data file, `data\required-fields-seen.txt`. It is a listing, not a finding, because many working mods lack fields the Creation Kit always writes.
- `conflict` uses xEdit's field conflict priorities, on by default. A lost field xEdit rates benign (most Editor IDs, a location's Master reference lists, a few tree links) or ignores is no longer counted as a lost change: the reports list it apart under "Benign differences (not counted as lost)", and conflicts.json has a new `benign` array. A critical field (a Game Setting's name, the fields of a record injected into another plugin's FormIDs) is marked "Critical" and its record comes first. A location's Added and Removed reference lists stay normal, unlike in xEdit, because quest aliases read them. So do the Conditions of Story Manager and Planet Content Manager nodes, because they decide when a quest starts or what a planet gets. The table is a new data file, `data\field-priorities.txt`, made from xEdit 4.1.5r's Starfield definitions (MPL-2.0), with its generator in `data\gen\`.
- `conflict --no-priorities` counts every differing field as a lost change, as 0.9.1 did. `patch` and `triage` don't use the priorities.
- `--verbose` and `--log` record each tree-node override and each unknown condition function the checks met, and each Creations rule's reading (masters, archives, scripts).

### Example

Check a load order of 158 plugins for lost changes, with field priorities on (the default):

    sf-mod-check conflict --plugins C:\temp\loadorder.txt --out C:\temp\conflict

What it prints (a real run; the paths are shortened):

    sf-mod-check 0.10.0 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    sf-mod-check 0.10.0 conflict: 158 plugins (18 official, 140 mods), 2558 records overridden by mods
    RESULT: OK, 62 lost-change entries (27 official, 35 mod vs mod), 0 benign entries shown apart, 11 ITMs, 0 load-order problems, 53 missing assets (4 scripts, 49 models) (report: C:\temp\conflict\report.html; 129 s)

In this load order every lost field is one xEdit rates normal, so the counts match `--no-priorities`. When a lost field is benign, the RESULT line counts it under "benign entries shown apart", and when one is critical, it adds "(N critical lost-change entries)".

### Fixes

- Stack traces that Mutagen prints itself (`Unexpected header type: PAQO`, for scene actions it can't fully read) no longer land on stdout. They go to stderr, each line starting `mutagen: `, and to the `--log` file, so stdout holds only sf-mod-check's own lines.
- An archive name in an INI that starts with one `/` (`/Extra - Main.ba2`) means a file under Data, as one leading `\` already did. Before, it was looked up at the root of the drive.
- On Linux and macOS, a network name in an INI (`\\server\share\x.ba2`) is no longer looked up under Data. It has no Linux or macOS path sf-mod-check can know, so it is "listed but not found", as a Windows drive path already was.
- On Linux and macOS, when a folder under Data can't be listed, the log names it and says its loose files count as missing. Before, those files were missing with no reason given.
- Tests that only mean something on one kind of system are reported as skipped on the others, not as passed.
- Triage on Linux and macOS: a plugin named on the command line that is itself a symlink is now named as a link and counted in the skipped-link note. Before, it was called "reached only through a link" and the count said 0.
- Triage on Linux and macOS: two links whose names differ only in case keep their own spellings, so each gets its own LOOK. Before, both were shown under one lower-case name.
- Triage's first line says "1 file" for one file, not "1 files".
- `check` (and triage) needs about half the memory on mods that override cells and records inside them. The ITM step looked cells up in two ways, and Mutagen kept a large index of Starfield.esm's cells for each; now it uses one. On one large mod that overrides many cells, the peak fell from 4.25 GB to 2.35 GB, with the same findings.
- The `links` hint is shorter, and the README's long `conditions` and `ships` entries are split into short bullets. The advice is the same.
- README "Build from source" names the BuildKit version the lock files really pin (0.3.1), not 0.2.0.

### Not yet

- Asset checks (textures, materials, sounds, face data and the Xbox texture rule) wait on a test on an Xbox.
- Whether the game opens only exact `<plugin> - Main.ba2` names or searches the folder is still open, so the `<plugin> - *.ba2` rule stays as it was.
- Whether a lost change to a Story Manager or Planet Content Manager node's conditions should count as a normal lost change (xEdit rates it benign) is still being decided.
- A record that lacks a field every official record of its type has is listed in the log only, not reported as a finding.

## 0.9.1 (2026-11-20)

### What's new

This release fixes the small items left open after 0.8.0, mostly in `triage`. Nothing in `check`, `conflict` or `patch` gives different findings, and no option changed.

`triage` now says plainly when it skipped a file because the file is a link (a symlink or a junction), instead of reporting it as a file that couldn't be read. It also unpacks scripts stored with LZ4 compression inside a mod's archives, so those scripts are checked like any other.

### Example

Triage a mod folder that holds a `readme.txt` and a `Textures` folder that is a junction to another folder:

    sf-mod-check triage "C:\temp\Mods\SomeMod" --out C:\temp\Mods\reports

What it prints (a real run):

    sf-mod-check 0.9.1 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    sf-mod-check 0.9.1 triage: SomeMod (1 files; triage, not a verdict)
    LOOK [Files] textures: skipped: it is a link (symlink or junction), and triage never follows links, so what it points to isn't checked. Run triage on the folder it points to if you want that checked
    RESULT: REPORT WRITTEN (1 to look at, 4 notes) C:\temp\Mods\reports\SomeMod-triage.html

Two of the four notes in the report are about the junction. The Files section says "1 linked item was skipped and not read (named in this section); anything inside it wasn't checked. Run triage on what the link points to." The Scripts section says "The files triage read hold no compiled scripts (.pex); 1 linked item was skipped, see Files."

### Fixes

- `triage` and `release` refuse an archive that holds more than 200,000 entries, before they unpack anything. A crafted archive of millions of empty files used to take a very long time to unpack and clean up. The message says what to do: if it really is one mod, unpack it yourself and run `triage` on the folder.
- `triage` never follows a link beside a plugin. On Windows, a `.ba2` next to the plugin that was a link to another file used to be read; now it is skipped, as it already was in a folder. On Windows, the plugin you name yourself is still read even when it is a link (on Linux and macOS it isn't; see "Not yet").
- Only real links (symbolic links and junctions) are skipped. Windows also marks OneDrive Files On-Demand placeholders, deduplicated files and app aliases as reparse points; `triage` reads those as normal files and folders, so a mod kept in a OneDrive folder is checked in full.
- Every link `triage` skips is listed in the Files section as a LOOK that says it is a link. A file reached only through a link used to show as a file that couldn't be read, under a made-up path. Such a file now gets that one LOOK only, not a second "couldn't be read" from the Plugins or Scripts section.
- Skipped files (links, and a file whose name differs from another's only in case) are rows in the Files section's "Every file" table, marked "link" or "same name" in place of their size. A "?" there still means a file whose hash couldn't be read.
- On Linux, two files in a mod folder whose names differ only in case (`Scripts/a.pex` and `scripts/a.pex`) are no longer read as one file twice. One of them is checked (the all-lower-case one if there is one), and the Files section names both by their own spellings: the LOOK for the skipped file says which file was checked in its place, and the "Every file" table shows both. The same file listed twice under one spelling is not reported as two.
- When `triage` skipped at least one link (any file or folder), the Files section adds one note: how many linked items were skipped, that anything inside them wasn't checked, and that you can run `triage` on what the link points to. Files reached through a link are listed but don't count as links.
- A missing-script LOOK in the Plugins section keeps its full wording, so a script that is really missing is still reported as one that doesn't run. When links were skipped, it adds how many, since one of them may hold the script.
- When the Scripts section finds no compiled scripts and links were skipped, it says that the files `triage` read hold none and how many linked items were skipped, instead of saying the mod has none.
- The Scripts section of `triage` unpacks archive entries packed with LZ4. They used to be named in the report and skipped. An entry that unpacks to more bytes than its archive says is reported as a size mismatch with both sizes, not as damaged data.
- `check`, `release` and `conflict` find a lower-case `starfield.esm` on Linux, as `triage` already did, so they no longer print "no Starfield.esm" for such a Data folder.
- On Windows, `triage` and `release` count an error as a problem of the PC (a locked file, a full disk) only when it carries a real Windows error code. An unrelated error code that happened to share the last four hex digits used to count too; it only changed the wording of the message.
- `triage` checks once whether the game is in the Data folder, and the report header and the sections use that one answer. Before, a `Starfield.esm` removed during the run could make the two disagree.

### Checked and still fine

- The zip unpacker names a file and a folder with the same name (a zip holding both `Data` and `Data/b.txt`) and says which entry to rename. This was listed as open after 0.8.0 but had already been fixed in 0.8.0's review rounds; a new test proves it both ways round.
- report.md escapes Markdown characters in plugin names in the load-order problem list and in the ITM table, not only in the tables the 0.5.0 notes named. That has been true since 0.5.1; a new test proves it.
- When the Data folder holds a lower-case `starfield.esm` (possible on Linux), every later step finds it: each one either takes the name from the folder's own listing or matches names ignoring case. A new test proves it.

### Build

- The LZ4 package that the Scripts section uses is now pinned in the project file (K4os.Compression.LZ4 1.3.8, MIT), at the version the build already used through Mutagen. No other package changed.

### Documentation

- The README and AGENTS.md say exactly which links `triage` skips: links inside a mod folder and beside a plugin. On Windows, the plugin named on the command line is read even when it is a link.

- The README's "Known gaps" now says that Mutagen 0.54.4 writes 0 for a quest's `Unknown` value (the header of the quest's dialogue and scene group), and that the `mutagen-gap` rule doesn't report it.
- The README and AGENTS.md now say plainly what happens when you run `conflict` or `patch` outside Mod Organizer 2: every MO2 mod shows as "listed but not found in Data" and is left out. Running sf-mod-check from inside MO2 should work but hasn't been tried.

### Not yet

- The ITM step still loads whole cells, so `check` and `triage` on very large mods (city-sized) still peak at about 5 GB of memory.
- On Linux, only the Files section names a case twin by its own spelling. The other sections, and a LOOK for a file whose hash couldn't be read, name the checked file by its lower-case name.
- On Linux, a real file and a link whose names differ only in case show under one lower-case name.
- On Linux, a case twin reached only through a linked parent folder is named by its lower-case name in its LOOK, not by its own spelling.
- On Linux and macOS, a plugin named on the command line that is a symlink isn't read. When a folder holds both `Foo.esm` and `foo.esm`, `triage` may read `foo.esm` even if you named `Foo.esm`. Both were already true before 0.9.1.
- The fix line for an archive with too many entries is the same for `release` and `triage`, so it speaks of "the archive" in both.

## 0.9.0 (2026-11-20)

### What's new

**New command: `sf-mod-check patch`.** It builds a local conflict patch for your load order, with no AI assistant and no xEdit. You add two new mods, `conflict` says one undoes part of the other, and `patch` writes one small light plugin that loads last and brings the lost changes back.

`conflict` now names `sf-mod-check patch` first in a forwardable conflict's recommendation, before xEdit and the AI prompt.

### Example

Patch only the conflicts that involve the two mods you just added:

    sf-mod-check patch --only NewModA.esm,NewModB.esm

What it prints (a real run on a 158-plugin load order; mod names changed):

    sf-mod-check 0.9.0 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    Loaded 158 plugins (0 load-order problems) in 0 s
    25 records overridden by mods
    RESULT: OK, patch sf-mod-check-patch\ConflictPatch.esm: 13 records, 25 fields forwarded, 0 picks used,
    18 shared lists merged, 0 choices kept the winner's value, 0 records not built, 11 masters
    (report: sf-mod-check-patch\patch-report.md; 38 s)

A line from `patch-report.md`:

    - AffinityEvent COM_Event_Action_Steal [00E39C:Starfield.esm]
      - RequiredFaction from NewModA.esm: changes required faction from CurrentFollowerFaction (faction)
        to NewModA_CommentsFaction (faction)

Check the patch before you install it, then install `ConflictPatch.esm` with your mod manager at the end of the load order:

    sf-mod-check check sf-mod-check-patch\ConflictPatch.esm
    sf-mod-check conflict --plugins sf-mod-check-patch\Plugins-with-patch.txt --extra-data sf-mod-check-patch

### How it builds each record

- It starts from the record as the game uses it today (Starfield's partial forms filled in from earlier plugins).
- It copies every **Forwardable** field forward from the plugin that lost it.
- It merges lists entry by entry: each plugin's own additions and removals count, also when both plugins changed the list. A location's base-game lists stay as the base game and its DLCs have them.
- Each other **Choice** field (both plugins changed it) keeps the winner's value. The report prints a ready-made `--pick <FormKey>:<Field>=<plugin>` line for each one, and `--pick <FormKey>=<plugin>` takes a whole record.
- A record that would equal today's winner is left out (no ITMs).
- It reads the written patch back and compares every field with its source. Exit 1 means a difference was found: don't use that patch.

### Options and output

- `--only a.esm,b.esm` limits the patch to conflicts that involve those plugins (and is faster).
- `--out` (default `sf-mod-check-patch`) gets the patch, `patch-report.md` and `Plugins-with-patch.txt` (your load order with the patch at the end). It never writes to the Data folder or Plugins.txt.
- `--name` (default `ConflictPatch.esm`) refuses names the game would drop from Plugins.txt. An older copy of the patch in the load order is left out while the new one is built.
- Text from plugins in `patch-report.md` is escaped the same way as in `conflict`'s report, so a mod's text can't become a link, an image or HTML in a Markdown viewer.

### Not built yet

- Records that live inside other records aren't built yet: cells, worldspaces, placed objects, navmeshes, dialogue and scenes. The report lists them for xEdit.
- The navmesh info map (NAVI) is never patched, because each plugin's copy lists only its own navmeshes.
- Lost changes that `conflict` already calls harmless (only a reorder, letter case or undocumented fields) are left alone.

### Fixes found before release

- A patched quest whose winning version has dialogue now reads back clean. Its `Unknown` value lives in the dialogue group's header, which the patch doesn't copy.
- The report's Choices heading counts the lists merged entry by entry, and says a `--pick` takes one plugin's whole list.

## 0.8.0 (2026-11-20)

- **Renamed: sfmodcheck is now sf-mod-check.** The exe is `sf-mod-check.exe`, the dotnet tool package and command are
  `sf-mod-check`, and the GitHub repo is taosecurity/sf-mod-check (the old address forwards). The exe zip also holds
  `sfmodcheck.cmd`, which runs `sf-mod-check.exe` under the old name; it will be dropped in a later release. The cache
  folder (`%LOCALAPPDATA%\sfmodcheck`) and the `SFMODCHECK_*` environment variables keep their names. dotnet tool
  users: `dotnet tool uninstall --global sfmodcheck`, then install `sf-mod-check`. `conflict`'s default report folder
  is now `sf-mod-check-conflict`, and the example log name is `sf-mod-check-log.txt`.
- A new command, `sf-mod-check triage <mod>`, writes a first-pass, offline report on someone else's mod (a .zip, .7z or .rar
  download, a folder, or one plugin) as HTML, text and JSON. It is triage, not a verdict: each finding is a
  NOTE or a LOOK (worth a person's look) with the file and the reason. Its sections are Files (every file with its SHA-256,
  archive contents, versions in names, archives no plugin loads), Replaces vanilla (loose files and archive entries
  that replace the game's own, from a cached index of the game's archive names), Plugins (header, records added,
  overridden and deleted, ITMs, official changes undone, changed fields, ONAM, missing scripts, `check`'s findings),
  Scripts (each `.pex` read from its bytecode: calls, logging, calls worth a look; nothing is decompiled) and Binaries
  (each DLL, EXE and ASI plugin read from its bytes: imports by group, URLs, SFSE plugin version data, PDB path, signature checked
  offline, and optionally Manalyze with offline plugins only). It never runs the mod's code and never uploads
  anything. It exits with 0 when the report is written and 2 for bad input. Reading `.7z` and `.rar` uses SharpCompress 0.50.7 (MIT).
- `check` (and `release`, `conflict`'s ITM count): when a lookup of an overridden cell's master version comes back
  empty, its placed references and navmeshes are now counted in the "couldn't be compared" WARNING. Before, they
  counted as "not identical" with no warning. This was seen only with the .NET heap capped at 1 GB (a large test mod: 1 warning
  instead of 95); a normal run is unchanged.
- `check`: Bethesda's own plugins are recognized by their exact names (as `conflict` has done since 0.5.0). Before, any
  name starting with `SFBGS` or `BlueprintShips-` counted as official, so a mod named like `SFBGS003Fixes.esm` had its
  ITMs counted but not listed.

## 0.7.0 (2026-11-19)

- A new command, `sfmodcheck release <zip>...`, gives one OK or FAIL for the zip you are about to upload. It unpacks each zip
  into a temp folder (removed at the end) and checks: plugin names the game drops from Plugins.txt; sound files
  (`.wem`, `.ffxanim`) stored compressed in an archive (the game plays them silent); archives that can't be read;
  scripts a plugin attaches (and, without DMMDeps, models it names) that are in none of the zip's files and archives,
  a `--masters-dir` mod's archives or the game's; the `check` checks on every plugin in the zips; and the data
  Mutagen 0.54.4 loses when it writes a plugin, plus a missing ONAM list. Output is PROBLEM, REVIEW, WARNING and
  NOTE lines with a `[rule]` tag, then `RESULT: OK|FAIL`; exit 0, 1 or 2.
- `--profile basic` (default) fails only on what breaks the mod in the game. `--profile house` also fails on packaging
  rules: a BlueprintShips master, more than one plugin per zip, `.psc` sources in the zip, a root `.md` without the
  mod's name, files that must never ship (permission records, private comparison notes). In `basic` these are
  WARNING lines.
- An optional `--dmmdeps <exe>` runs DMMDeps (the reviewed v0.4.1 build only, by SHA-256) on a copy of the zip's
  contents to find files a plugin needs that the zip lacks; its known gaps (its issues #175 to #177) are REVIEW lines.
  It stops after 15 minutes. Without it, one NOTE says only scripts and models were checked.
- An optional `--papyrus <exe> --ck-sources <ContentResources.zip>` runs a Papyrus lint of the `.psc` sources a zip ships,
  with WARNING lines only; it is skipped with a WARNING when papyrus-tools isn't the tested v0.16.3 build or the vanilla sources
  are missing.
- `--master-archive <ba2>` (repeatable) names the archive of a mod the plugin patches; its scripts and models count as
  present.
- The gap check (data Mutagen 0.54.4 loses when writing, missing ONAM) is built in; its lines start with the plugin
  name. A master that isn't installed is one WARNING ("gap check could not run on <plugin>: master X not found").
- DMMDeps' parent-file matches are no longer taken from stale cached copies of the mod's own archives: before, a mod
  whose archive had been cached before (an earlier build of the same mod) came out with every file "also in the
  game's archives" (2,299 REVIEW lines on one mod; now 18).
- An archive that can't be read is one PROBLEM, not two.

## 0.6.0 (2026-11-19)

- `check` has a new `assets` check: every script a record attaches (attached scripts, and the fragment and alias scripts
  of quests, scenes, perks, topic infos and packages) must have its `.pex`, an ERROR when missing (the script never
  runs); every model path a record names must have its file, a WARNING when missing. A file counts when it is loose in
  the Data folder (or a `--masters-dir` folder) or inside an archive the game loads: `<plugin> - *.ba2` for the plugin
  and its masters (other languages' voice archives left out) plus the archives `Starfield.ini` and
  `StarfieldCustom.ini` list. Archive names are read from each archive's name table; nothing is unpacked. The new options are
  `--no-assets`, `--ini <file>` and `--language <code>`. These aren't checked yet: textures and materials, `.mesh` geometry,
  files the game finds by name (voice, lip and face animation, animations, LOD, Wwise), a script's parents and
  imports, SFSE plugins, and which copy of a file wins (README).
- `conflict` has the `assets` check too: every mod plugin in the load order is checked against the archives of every
  active plugin, the INIs' archive lists and loose files (the `--extra-data` folder, then Data); Bethesda's own
  plugins aren't checked. It takes the same options as `check` (`--no-assets`, `--ini`, `--language`). The RESULT line adds
  ", N missing assets (S scripts, M models)" and ", N archives that can't be read" when there are any. report.html
  and report.md get a "Missing assets" section (by plugin, scripts before models, with the archives read, any archive
  that can't be read, and how to fix it), a Summary row, and a recommended action per plugin (Medium when a script is
  missing, Low for models only) and per unreadable archive (Medium). conflicts.json gets `assetsChecked`,
  `archivesRead`, `missingAssets` (plugin, severity, kind, path, script, users, finding) and `unreadableArchives`
  (archive, why). With `--no-assets` the section says the check was off.
- In both modes of `assets`, a missing script or model in an override isn't reported when the version it overrides names
  the same path (the masters' winning version: in `conflict`, the record in the last of the plugin's masters, in
  load order, that has it). This was found on a large load order, where four mods were blamed for scripts
  vanilla MQ305, City_NA_Well01 and two MagPerk perks attach and the game doesn't ship. `--verbose`/`--log` lists
  each use left out; conflicts.json gets `inheritedAssetUses` and the report's "Missing assets" intro says how many.
  In `conflict` these lookups obey `--max-memory`: past it they stop and every missing path is reported, with a line
  in "Tool limits hit".
- `conflict`: if the assets step (or the archive count) stops part way, the report is still written instead of
  CANNOT CHECK; the "Missing assets" section and "Tool limits hit" say why, and conflicts.json gets `assetsFailed`
  (null when it ran to the end). The `--log` has one "counted: general (GNRL)" line per counted general archive.
- Code review (0.6.0): in `check`, an assets step that can't finish (a folder it can't list) is one
  `WARNING assets` line instead of CANNOT CHECK, so the other checks' results stand. In `conflict`, an archive whose
  header can't be read is listed with `--no-assets` too (RESULT ", N archives that can't be read (not counted)",
  `unreadableArchives`), and the archive paragraph names it; the RESULT line counts the assets step's own notes as
  ", N assets-check notes", not as read problems; "Missing assets" says "None found before the check stopped." when
  the step stopped; the step-stopped warning shows with `--quiet`, like the archive-limit warning. A model or
  script path that is rooted (`C:\...`) or uses `..` never counts as found, since the game looks only under Data.
- `--language` takes the 6-letter code `zhhans`, which its own message listed but refused (both modes).
- `assets` on Linux and macOS: loose files are found without regard to case and with `/` folders (`Scripts/Foo.pex`
  counts for `scripts\foo.pex`), as the game sees them under Proton; before, no loose file was ever found there.
  Folders that differ only in case (`Scripts` and `scripts`) are both searched, a plugin's `<plugin> - *.ba2`
  archives are found whatever their case, Data folders whose names differ only in case stay apart, and an INI's
  `C:\...` archive path is reported not found. On every system, a record path with a part ending in a dot or space
  (`foo.`, `.. `) never counts as found, and an INI archive name with one leading `\` is looked up under Data.
- README "Known gaps" now says that a plugin's archives are every `<plugin> - *.ba2`, which can be a little wider than what the
  game opens.
- `conflict` counts the archives the game would load, general (GNRL) and texture (DX10) separately, and warns when
  either is over the game's 256 slots: the RESULT line adds ", WARNING N general archives (over 256)" (or texture),
  the report gets a WARNING in "Missing assets" and a High recommended action. The counts are always in the report's
  Summary and in conflicts.json (`archiveCounts` gnrl, dx10, slots; `archiveLimitWarnings`), with `--no-assets` too
  (headers only). The list matches Mutagen's `GetApplicableArchivePaths` for each plugin, less other languages'
  voice archives (test). Each archive is counted by its header type (GNRL general, DX10 texture), as the game does
  (checked in the game's code for 1.16.244), so a GNRL archive named "- Textures.ba2" counts as general; the
  report's archive paragraph says so.
- `conflict`: when a plugin's records of one type can't all be read and it sits in the middle of a record's versions
  (it doesn't win, no later version has it as a master, and every later version is a full record), the record is
  still compared, and "Tool limits hit" now says "N other ... records were compared without its version": its own
  entries (a change a later plugin overrides, an ITM, a reorder cost) can't be listed. Before, this went unsaid.
  Records where its version would win, be a later version's base, or still win fields that the partial forms after
  it leave alone (or that a later version couldn't read) are skipped and counted as not compared (the last two cases
  are new; 0.5.3 compared those without it).
  Every plugin that stops a comparison is named, not only the first. The RESULT line's "read problems" count includes
  these lines.
- `conflict`: the one-time read that tells which records a partly-read plugin overrides is now named in the "where it
  stopped" message and held to `--max-memory` during the read, like every other read.
- `conflict`: the "record type has no known signature" fallback is gone. Every Starfield record type has one (a test
  checks them all); a future Mutagen without one stops with a clear message instead of guessing.
- The text now uses "a"/"an" before record signatures spelled out letter by letter: "an FLST", "an LVLI", "an MGEF", "an FSTP" (before:
  "a FLST"). Signatures said as words keep the first-letter rule ("a MISC", "a LCTN"). Every Starfield signature that
  could take "an" is sorted into one list or the other, and a test fails on a new one.
- `--version` and the byline read the version from the build, so the program can't disagree with the package.
- `conflict`: the report-cleanup log line after a failed write names the full error; a missing report folder is no
  longer logged as a problem.
- Docs: README and AGENTS.md now say that stdout can hold stack traces Mutagen prints itself for scene actions it
  can't fully read (`Unexpected header type: PAQO`; unchanged behavior, also in 0.5.3), and that scripts should read
  only the exit code and the RESULT line.

## 0.5.3 (2026-11-18)

This release has the fixes from the 0.5.2 code reviews.

- `conflict`: a report that fails part way (a full disk, a report file another program holds open) no longer leaves new
  and old report files mixed. All three files are removed on any failure, as they already were when memory ran out;
  a file that can't be removed is named on screen and in the log, so nobody trusts it.
- `conflict`: when the record-type pass can't read a plugin (a damaged spot or file header), that plugin may hold the
  first version of a record as another type, which the game keeps. Later versions of such a record are no longer
  compared against each other (they could read as an ITM or a lost change against the wrong base); they are counted
  under "Tool limits hit" ("N other ... records were not compared, because X may hold the first version of them as
  another record type").
- `conflict`: "N other records were not compared" no longer counts records the game drops anyway (versions of a
  record whose FormID belongs to an earlier record of another type), nor records with only one version (nothing is
  compared for those). Whether a version is dropped now follows the first record's type as the record-type pass read
  it; where that pass couldn't read an earlier plugin that may hold the record, the record is counted, not
  compared. (A record type with no known signature, which Mutagen 0.54.4 never has, falls back to 0.5.2's rule and its
  skipped records with two or more versions are listed under "Tool limits hit".)
- `check`: an armor record on an armor addon's FormID (or the other way round) is now a links WARNING, not an ERROR.
  The game lets those two replace each other, and `conflict` already left that swap out; it is still usually a wrong
  FormID, so it stays on the list. Any other type change is still an ERROR.
- `check`: type names read "an ACHR", "an OTFT", "an NPC_" (were "a ACHR").
- `conflict`: the record-type pass's notes under "Tool limits hit" share one wording ("its file header could not be
  read (reason), so ..."; joined to the plugin's own line as "... also could not be read (reason), so ..."), and a file
  header that can't be read now gives its reason.
- Code: one helper now makes exception summaries, and the itm property lists are cached once, not twice.

## 0.5.2 (2026-11-17)

`conflict` reports overrides that change a record's type. A mod record with the FormID of an earlier record of another
type (for example an armor record on a DLC cell's ID, after a wrong master index) used to be skipped without a word:
the comparison reads one record type at a time, so the earlier record of the other type was never read. Now the
record types are read straight from the file headers (only each record's type and FormID, so memory stays flat) and
every such override is listed as "record type differs between plugins: <first plugin> has a CELL, <mod> an ARMO", in
report.html, report.md (a new section and a Summary row) and conflicts.json (`typeChanges`), with a Medium
recommendation per plugin; the RESULT line adds the count when there are any. The text says what the game does with
such a record: it keeps whichever record loads first and silently drops the other; for placed objects in temporary
groups, the object may vanish when its cell loads. Armor and armor addon records may replace each other in the game,
so a swap between those two isn't listed. An ordinary override of the same record that loads after the type-changing
one is now compared as well (before, it was skipped too), while the records the game drops are not compared with each
other. A plugin whose record types can't all be read says so under "Tool limits hit", on the same line as its other
read problem when it has one. `check` already reported these as a links ERROR; its links hint now carries the same
explanation.

One rule now covers errors that must stop a run. A record or field that can't be read is still skipped and listed, as before.
Running out of memory (and conflict's `--max-memory` stop, and a thread running out of stack) now always ends the run:
`check` with `RESULT: CANNOT CHECK` and exit code 2; `conflict` with `RESULT: CANNOT CHECK` and exit code 2 and no
report (`--max-memory` keeps exit code 3). In 0.5.1 some inner catches turned such an error into "unreadable" text and
carried on, so a report could look whole when it wasn't. In `check`, this covers opening the masters and the plugin,
reading each record and its links, the conditions, scenes and EditorIDs of each record, learning the official scene
list, the EditorID check, the condition walk, the itm comparison and the land-flags text. In `conflict`, it covers reading each
plugin's header and opening it, every catch in the comparison, the field hash and value text, the impact text (the
field walk, value descriptions and entry names), the land-flags text and the new record-type pass. An error wrapped in
another counts (inner exceptions are followed, and every error inside an AggregateException, not only the first).
Catches that take only named file errors (the log, the caches, zlib data) can't catch these, so they are unchanged.
The RESULT line after such an error is built once the run's memory is released, with a fixed text if that fails too.

Code: check's itm comparison and conflict's field comparison are one comparer (DeepCompare) with six options where
the two differ, so each keeps exactly its earlier answers: proved by running the 0.5.1 code beside the new one on
awkward values and on every field of real records in the tests, and by identical `check` output on all 18 official
masters and four mods and identical `conflict` findings on a 149-plugin load order. No option changed. There are 175 tests (17 new; one 0.5.1 test moved into the new ones). After a run that runs out of memory while writing its report, the report files are removed, so a half-written report never stays behind.

## 0.5.1 (2026-11-17)

`conflict` no longer stops at the first record it can't read. On a 157-plugin load order (a large overhaul with many
add-ons), one record that Mutagen 0.54.4 can't parse (a component name its enum doesn't know) ended the whole run with
`CANNOT CHECK`. Now a plugin whose records can't all be read is read group by group: only the group holding the bad
record is skipped (records read before it are kept), and the report's "Tool limits hit" lists it once, with the
record type and, where Mutagen names it, the record. Because that plugin's later records of the type are unknown, a
record it may also change (one from its own masters, where its version would win or be the base of a later one) is not
compared either: "Tool limits hit" counts those, so no conflict is reported with the wrong winner. A record whose
versions can't be compared is skipped the same way, with none of its results kept. If a run still stops, the RESULT
line names the plugin and record it was reading or comparing.

These are the other `conflict` fixes, from the 0.5.0 code review:
- report.md escapes plugin text everywhere it appears (load-order problems, recommendations, headings, the summary
  and ITM tables, impact lines, "Tool limits hit"), and also escapes backtick, `*` and `_`, so a name can't start a
  code span, emphasis, a link or HTML, or break a table. FormKeys sit in a code span that holds any backticks.
- A part of a value that can't be read while it is described (a cell grid's land flags, for example) is counted under
  "Tool limits hit" instead of silently dropping out of the text; the text then says "land flags unreadable".
- A list that was reordered and also edited is described by the entries that went and came, not as every shifted
  entry "changed". Short byte blobs show their bytes in hex ("01 00 00 00") instead of "a list of 4"; a changed long
  one gives its length and the bytes from where it first differs. "has an extra an entry" now reads "has an extra entry".
- Speed: recommendations are worked out once per conflict pair (they were worked out about 8 times), and report.html
  is no longer copied in memory to place its menu.

Code: `check` and `conflict` share one set of command-line helpers (Cli.cs); the load-order problem list is read-only
outside the code that cleans each entry. The new skip-and-carry-on catches in conflict let an out-of-memory error (and the --max-memory stop) through, so those still end the run. No option or output format changed. There are 159 tests (17 new).

## 0.5.0 (2026-11-16)

A new command, `sfmodcheck conflict`, reads a whole load order (a Plugins.txt) and reports the changes it throws away
(official changes undone by mods, one mod's changes lost to another, ITMs, load-order problems), labels each lost
field Forwardable, Choice or No effect, and recommends what to do (a safe load-order move, an update to look for, or a
local patch with a prompt for building it). It writes a report folder with `report.html`, `report.md` and `conflicts.json`.
Its options are `--plugins`, `--data`, `--extra-data`, `--out`, `--max-memory`, `--quiet`, `--verbose` and `--log`, and its exit codes are
0, 2 and 3.

It comes from an older private tool of the author's (in use since 2026-10-28), after a fix of its memory
runaway on 2026-11-16. Before that fix, a load order with city cells and navmeshes grew past 10 GB and didn't finish.
Three things held the memory: Mutagen's link cache kept every placed object, cell and navmesh of every plugin once
one was looked up (and still missed the originals of most placed objects, so they were never compared); naming record
references in the report did whole-record lookups in the same cache; and describing changes to long lists compared
every entry with every other one. Now each plugin is read once per record type, keeping only the records mods change;
names come from an EditorID-only lookup; and long lists are matched by hash, confirmed entry by entry. On the
author's 148-plugin load order it runs in about 2 minutes, peaking at 8.4 to 8.8 GB, with the same findings as the old version
wherever the old version could finish.

Safety: plugin names in Plugins.txt and in plugin headers are only matched against files that exist in the Data folder
(and `--extra-data`), so a path-like name is reported as not found and never opened. All text from plugins is
HTML-encoded in the report, and the report loads nothing from the web.

Tested in game (2026-11-16): the author's own merged patches for a 148-plugin load order, which `conflict` reports
as losing nothing, were played through a short smoke test (two cities, NPCs, companion reactions) with no crash and
no save problems.

Security (from the release's security review): the report's ready-to-paste prompt for an AI assistant copies record
names and values from plugins. A crafted mod could have hidden instructions there, on lines of their own, for an
assistant that can run commands. Now EditorIDs in the prompt keep only EditorID characters, copied values lose line
breaks, control characters, quotes and backticks and are quoted, and the prompt says they are data, not instructions.
Text from plugins also stays on one line everywhere in report.md and report.html.

These fixes come from the release's code review (`conflict`):
- A Bethesda Creation switched off in Plugins.txt (its file stays in Data) is no longer analyzed as if loaded,
  nor is its ship-blueprint file.
- Bethesda's files are recognized by their exact names (SFBGS + 3 hex digits, sfta + 2 digits, their
  BlueprintShips- files), so a mod named, say, SFBGS003Fixes.esm is checked like any other mod.
- A damaged plugin that can't be opened, or whose header is damaged, is skipped with a load-order problem, and the
  rest is still checked.
- A record version with a field that couldn't be read or compared is never reported as an ITM (cleaning it could
  delete a real change), and failed comparisons are counted under "Tool limits hit" instead of being dropped.
- Names and texts compare by their text, as in `check`, whether stored in the plugin or in .strings files.
- The suggested patch name has no spaces and never ends in an official plugin's name (the game removes such names
  from Plugins.txt): `ConflictPatch-<winner>-<loser>-Patch.esm`.
- Record type names that start with I (IdleMarker, Ingestible, ImpactDataSet) are no longer cut short in messages.
- In long lists (over 500 entries, such as a worldspace's navmesh map), entries holding the same bytes from
  different files now match, so the examples of missing entries name the ones really missing.
- Cell grids show their point and land flags without the junk bytes, and a change description only mentions the
  land flags when their real byte differs.
- Plugin text containing the page's menu placeholder no longer gets the menu pasted into it; load-order problems
  stay on one line in report.md; the text says "mods (item modification)" instead of "mod (item modification)s".
- `--max-memory` takes a number of GB from 0.000001 to 1000000 and says so for anything else (NaN, Infinity,
  values so small they would mean no limit).
- Byte data (navmeshes, undocumented blobs) compares and hashes by its bytes in one step, as in `check`.
- A cell grid described as a whole shows its point and real land flags. Counts of record types read "2 weapons" for
  the common types and "2 instance naming rules records" for the rest, instead of guessed plurals.
- report.md escapes `|`, `<`, `>`, `[`, `]` and `\` in the Load order table (plugin and master names) and in the
  record, lost-value and winning-value cells of the lost-change tables. Other report.md text (headings, the
  Impact column, the problem list, the ITM table's plugin cell) is kept on one line but not yet escaped, so a
  crafted plugin name can still show as Markdown formatting there; report.html is encoded everywhere.
- `--max-memory` is also checked while a record type is being read, not only while records are compared.
- The RESULT line counts read problems as "read problems (records not compared ...)".
- A `|` in plugin text no longer breaks the tables in report.md; plugin file names in the AI prompt are cleaned
  like the rest of the plugin text; record IDs in report.html are HTML-encoded; section links in report.html are
  unique for pairs with similar names.

Fix (both commands): an empty option value (`--data ""`, an unset variable in a script) or an empty plugin name now
says which option is empty and how to fix it, instead of stopping with "ArgumentException: The path is empty".

Fix (both commands): a cell's grid (XCLC) holds X, Y, one byte of land flags and 3 unused bytes. Mutagen reads the
flags and the unused bytes as one value, and Bethesda's files leave junk in the unused bytes. `check` could call
such a cell override different from its master when it isn't, so a cell ITM could be missed (no cell was affected in
practice, because cells that hold placed objects are skipped). `conflict` skipped the flags completely, so a real
land-flag change went unseen. Both now compare the grid point and the land-flag byte only. The findings are the same as before
on six test load orders.

## 0.4.1 (2026-11-16)

This is a security and bug-fix release, from a code review and a security review. It is built on BuildKit 0.3.1.

Security:
- A plugin whose master list holds a path instead of a file name (a network path such as `\\server\share\x.esm`,
  a drive or `..`) gets a `[header]` ERROR and that master is never looked up. Before this, checking such a
  crafted mod could make Windows contact another computer and send the user's login hash.
- Text from plugins (EditorIDs, names, master names) is printed with control characters shown as `\xNN`.
- `--log` refuses a plugin or archive name (.esm .esp .esl .ba2) and any file that starts like a plugin, so a
  mistyped option can't overwrite a mod.

Fixes:
- Links: a container's own links were sometimes dropped when a grandchild record had a link to the same record
  (for example a quest condition and a dialogue condition on the same NPC), so they went unchecked.
- The conditions and scenes rules missed condition lists that sit behind recursive data types.
- The "reuses a master's EditorID" warning missed EditorIDs with non-ASCII letters (masters were read as Latin-1,
  the plugin as UTF-8). The EditorID cache is rebuilt once.
- Every exit-2 run now ends with a `RESULT: CANNOT CHECK` line (a missing plugin, bad options, an unreadable file),
  as AGENTS.md says.
- A `--masters-dir` folder that doesn't exist is exit 2 with a message, not a silent "master not installed".
- With no `--data` and no game in Steam's usual folder, the message says to use `--data`.
- A log file that stops working (disk full, network share gone) no longer stops the check.
- `SFMODCHECK_CACHE_DIR` applies to every mode, and a bad value is a clear message.
- Faster: log text is only built when logging is on; master headers are read once.

Attribution:
- The tool says who made it: one line on stderr at the start of each check (not with `--quiet`), `--version` with
  credits, and the author and copyright in the exe's file properties.

## 0.4.0 (2026-11-09)

This is the first public release. It is built on Mutagen.Bethesda.Starfield 0.54.4 (through BuildKit 0.2.0).

- `sfmodcheck check <plugin>` runs the structure, header, ids, read, links, conditions, dialogue, scenes, navi, editorids,
  itm and records checks, with ERROR / WARNING lines, one RESULT line and exit codes 0, 1 and 2.
- HINT lines: after each check's findings, one line says how to fix them in xEdit or the Creation Kit. `--no-hints`
  turns them off.
- The official scene list is learned from your own Data folder and cached in `%LOCALAPPDATA%\sfmodcheck\`.
- A note on stderr appears before checking an official master or a plugin with more than 500,000 records (Starfield.esm
  needs over 30 GB of memory).
- Drag and drop: a plugin dropped on `sfmodcheck.exe` is checked in its own window, which stays open at the end. With
  no `--data` and no game in Steam's usual folder, a plugin inside a Data folder uses that folder.
- There are two downloads: a dotnet tool package and a stand-alone `sfmodcheck.exe` (win-x64, .NET built in).
- Troubleshooting log: `--log <file>` writes what sfmodcheck read (plugin, Data folder and why, where each master was
  found, caches used or rebuilt), the time per stage, the findings per check and any error in full; `--verbose` prints
  the same on stderr. The findings and the RESULT line don't change.
- Errors for wrong arguments name the file or option and the fix (a missing option value or a bad `--max` used to end
  in a stack trace). A `--data` folder that doesn't exist stops at once with exit code 2.
- `SFMODCHECK_CACHE_DIR` moves the caches.
- AGENTS.md gives step-by-step install and use instructions for AI assistants (also in both downloads). The README has notes for
  Game Pass, Vortex and Mod Organizer 2 installs.

Earlier versions (0.1.0 to 0.3.0, 2026-11-06 to 2026-11-08) were private, under the name StarfieldPluginCheck.
