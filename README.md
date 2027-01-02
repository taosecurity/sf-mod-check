# sf-mod-check

sf-mod-check finds problems in a Starfield plugin before you play it or release it. It never
changes your plugins, and it checks a typical mod in about 4 seconds.

Install it with `dotnet tool install --global sf-mod-check` (from nuget.org, since 0.18.0), or download the exe zip
from [Releases](https://github.com/taosecurity/sf-mod-check/releases) and unzip it ([Install](#install)). Its
commands:

- [`check`](#run-it) reads one plugin (`.esm`) and reports problems that would or could break it in the game: damaged files,
  bad headers, FormIDs outside the plugin's range, links to records that don't exist, broken conditions, scenes and
  navmesh links, perk effects the game skips, leveled lists that contain themselves, repeated EditorIDs, deleted
  records, ITM records and edits to official Story Manager and Planet
  Content Manager nodes. After each kind of problem it says how to fix
  it with sf-mod-check or the Creation Kit, or what sf-mod-check can't do yet. For a ship mod, it also lists each ship's modules and the systems it lacks.
  Since 0.41.0 [`check --fix-plan`](#a-recipe-of-the-fixes-check---fix-plan-since-0410) also writes the fixes it can make into a recipe.
  Since 0.43.0 it also reports dialogue groups in the wrong topic, old values that put back a game update's change, quests
  that can fail to start, and other faults of quests, scripts, and scenes.
- [`conflict`](#conflicts-between-mods-sf-mod-check-conflict) reads your whole load order and reports which changes
  it throws away (official changes undone by mods, one mod's changes lost to another) and what to do about each.
  Since 0.38.1 it can read a load order and a mod list that you exported from Vortex (`--vortex-loadorder`,
  `--vortex-modlist`), so mods you haven't deployed yet are checked too.
  Since 0.39.0 [`--candidate`](#conflicts-between-mods-sf-mod-check-conflict) reports only what involves one mod that
  you haven't installed. Since 0.41.0 it says [how bad each conflict is](#conflict-classes-since-0410), and
  [`--accept-file`](#conflicts-you-accept---accept-file-since-0410) takes conflicts you have accepted out of the count.
- [`patch`](#build-a-conflict-patch-sf-mod-check-patch) builds a local patch that brings back the changes `conflict`
  found lost, without xEdit or an AI assistant. [`patch check`](#is-the-patch-still-up-to-date-sf-mod-check-patch-check)
  then tells you when that patch is out of date because a mod was added, removed, moved or updated.
- [`release`](#check-a-release-zip-sf-mod-check-release) checks the zip (or the stage folder) you are about to
  upload: plugin names the game drops, archives it never loads, missing scripts, models, `.mesh` geometry, materials,
  textures and sounds, sounds packed so they play silent, file names archive tools can't handle, scripts or plugins
  that differ from the build you tested, staged files left out of the archives, Creations rules, and every plugin
  inside.
- [`gap`](#check-a-plugin-for-mutagen-losses-sf-mod-check-gap) checks a plugin written with the Mutagen library for
  the data Mutagen is known to lose.
- [`triage`](#look-over-a-downloaded-mod-sf-mod-check-triage) looks over someone else's mod before you install or
  rebuild it: its files, what it replaces in the game, its plugins, scripts and DLLs, in one offline report. It is
  triage, not a verdict: it shows a person where to start reading.
- [`diff`](#compare-two-versions-of-a-mod-sf-mod-check-diff) compares two versions of a mod and lists what changed.
  Since 0.38.1 [`--renamed`](#compare-two-builds-after-a-rename-diff---renamed-0381) compares two builds of a plugin after it or
  its records were renamed.
- [`version-patch`](#make-a-patch-from-two-versions-of-a-mod-sf-mod-check-version-patch-since-0440) (0.44.0) makes a
  patch that holds what the new version of a plugin changes. Nobody has tried such a patch in the game yet.
- [`skips`](#what-a-mods-quest-stages-do-sf-mod-check-skips-since-0430) (0.43.0) is for a mod that sets or skips the game's quest
  stages. It lists what those stages do and what the player misses.
- [`find`](#look-up-a-record-sf-mod-check-find) looks up one record in your load order by EditorID, FormKey or
  console FormID, and says which plugin defines it, which wins it, and what its main fields hold. With `--plugin`
  it reads one plugin and its masters from any folder, and with no record given it lists every record in that plugin.
  `--full`, `--versions`, `--refs` and `--layout` show more, and on a quest
  [`--stages`](#a-quests-stages-and-objectives-find---stages) (0.30.0) lists its stages, log entries and objectives.
  `--raw-diff` (0.31.0) compares a copy byte for byte with the copy it overrides, and `--navmesh` (0.31.0) reads
  a navmesh's geometry or a navmesh info map's entries raw.
  Since 0.36.1 it also shows what a quest's skipped stages do (`--stage-effects`), which records check a stage
  (`--stage-checks`), what a leveled list can give (`--odds`), where an NPC's or a ship's name comes from
  (`--template-chain`, `--npc-names`), and many records in one run (`--from`).
  Since 0.38.1 it also [compares two item lists](#compare-two-item-lists-find---compare-since-0381) entry by entry
  (`--compare`).
  Since 0.43.0 it also [compares every field of two records](#compare-every-field-of-two-records-find---compare---every-field-since-0430)
  (`--every-field`) and lists [what makes a plugin need a master](#what-needs-a-master-find---needs-since-0430) (`--needs`).
- [`lines`](#dialogue-lines-of-one-npc-sf-mod-check-lines) lists every dialogue line an NPC can speak, by type, and
  [`voice-lines`](#a-plugins-voiced-lines-as-a-list-sf-mod-check-voice-lines) writes a plugin's voiced lines as a list
  for voice tools.
- [`scenes`](#an-npcs-or-quests-conversations-as-a-tree-sf-mod-check-scenes) prints an NPC's or a quest's
  conversations as a tree (each part, the player's choices, where the talk goes next) and checks them: a jump to a part
  a scene doesn't have, choices with no way out, stages never set or never checked, and unused Scene topics.
- [`overrides`](#records-that-more-than-one-mod-changes-sf-mod-check-overrides) (0.26.0) lists the records that two or
  more mods hold (one overriding another's, or both overriding the game's), by type, with the plugins in load order
  and the winner marked. It also answers "who edits these records" for a list you give it.
- [`summary`](#what-one-plugin-adds-and-changes-sf-mod-check-summary) (0.26.0) says what one plugin adds and changes:
  records by type, ITMs, the fields its overrides change, and the cells and placed references it touches.
- [`text`](#the-text-a-plugin-adds-or-changes-sf-mod-check-text) (0.28.0) lists every string a player can see that a
  plugin adds or changes (item, book, message and terminal text, quest names, dialogue), each with its field path.
  Since 0.36.1 `--lint` reports typos and wording slips in it.
- [`localize`](#move-texts-into-string-files-or-back-sf-mod-check-localize-since-0410) (0.41.0) moves a plugin's texts into
  string files, one set for each language, or back into the plugin.
- [`spec-check`](#compare-a-plugin-with-a-spec-sf-mod-check-spec-check-since-0381) (0.38.1) compares a built plugin with a
  spec, a file that names records, fields and the values they should have.
- [`cell`](#whats-in-a-cell-or-near-a-point-sf-mod-check-cell) (0.27.0) lists what is in a cell or near a point: each
  placed reference with its base, position, enable parent and who added and changed it, and the persistent anchors a
  quest alias or a MoveTo can use. Since 0.36.1 `--near-ref` and `--at` list what is near a reference or a point,
  inside buildings too.
- [`find --where`](#list-records-by-field-find---where) (0.27.0) lists every record of a type that matches simple
  field filters, and `find --editorid-match` lists records by an EditorID pattern. Since 0.31.0,
  [`find --fields`](#export-chosen-fields-find---fields-since-0310) prints chosen fields of every record of a type, as
  a list, a tab-separated table (`--tsv`) or JSON, in one load of the load order.
- [`ba2 find`](#which-archive-holds-a-file-sf-mod-check-ba2-find) (0.27.0) says which loaded archives and loose files
  hold a game file, in game order, and which copy wins.
- **Archive input** (0.26.0): `find`, `conflict`, `lines`, `scenes`, `overrides` and `summary` take a downloaded
  `.zip`, `.7z` or `.rar` where they take a plugin (`--plugin`) or an extra folder (`--extra-data`), so you can look at a
  mod before you install it. See [Archives as input](#archives-as-input-since-0260).
- [`ba2`](#list-or-extract-the-files-in-a-ba2-archive-sf-mod-check-ba2) lists a BA2 archive's files and extracts
  them, textures included.
- [`voice-format`](#voice-file-formats-sf-mod-check-voice-format) reports the codec, channels and sample rate of the
  voice files in a plugin, an archive or a folder, and whether each line has its lip file.
- [`asset-use`](#find-missing-and-unused-files-sf-mod-check-asset-use-since-0381) (0.38.1) lists the model and voice files
  that a plugin names, with where each one is, and the mod's own voice, mesh and geometry files that nothing found names.
- [`edit`](#make-a-small-safe-change-to-a-plugin-sf-mod-check-edit) (0.25.0) makes narrow changes to a finished
  plugin (masters, FormIDs, names and texts, form lists, placed references, removing records, and since 0.41.0 the medium
  flag and the ONAM list) and writes a checked **new** copy. Since 0.43.0 it also takes the light flag off, sets or clears
  the master flag, sets the author and the description, and [makes simple records from nothing](#make-a-record-from-nothing---new-record-since-0430). Since 0.39.0 it also [changes many records at once](#change-many-records-at-once-since-0390), and since 0.42.0 it can
  [change nearly any field](#edit-any-field-since-0420).
- [`new`](#start-a-new-plugin-sf-mod-check-new-since-0430) (0.43.0) writes a new plugin with nothing in it.
- [`copy`](#copy-records-into-a-new-plugin-sf-mod-check-copy-since-0370) (0.37.0) copies records from one plugin into a
  new one, as overrides or as new records. Since 0.43.0 it can also replace records in a new copy of another plugin.
- [`recipe`](#run-edits-and-copies-from-a-file-sf-mod-check-recipe-since-0390) (0.39.0) runs a text file of `edit` and `copy`
  commands into a new folder, and says later whether what the files were made from has changed. Since 0.41.0 it also
  runs `clean` and `check`, and it can list, add, and remove the lines of the file.

  Apart from `kept-files`, sf-mod-check never changes your plugins: `patch`, `version-patch`, `clean`, `new`, `edit`, `copy`, `recipe` and `localize` write new files, and
  `recipe --add` and `--remove` change only the recipe file that you name. `kept-files`
  can remove the folders that sf-mod-check made, with anything saved in a cache or temporary one and any plugin saved in a copy, and the other commands only read.
- [`kept-files`](#what-sf-mod-check-keeps-on-your-disk-and-how-to-remove-it-sf-mod-check-kept-files-since-0400) (0.40.0)
  lists what sf-mod-check keeps on your disk and can remove it.
- [`flags`](#a-plugins-header-and-record-flags-sf-mod-check-flags-since-0361) (0.36.1) prints a plugin's header facts
  and its record flags by name.
- [`forbidden-text`](#words-that-must-not-appear-sf-mod-check-forbidden-text-since-0361) (0.36.1) looks for words that
  must not appear in a release or a project folder.
- [`commands`](#the-commands-as-a-list-sf-mod-check-commands-since-0360) (0.36.0) lists the commands, and `--json`
  gives every option and exit code to a program.

**First command:** drag `MyMod.esm` onto `sf-mod-check.exe`. Or, from a prompt:

    sf-mod-check check MyMod.esm

For AI assistants: step-by-step instructions are in [AGENTS.md](AGENTS.md).

## Example

Check one plugin:

    > sf-mod-check check ConflictPatch.esm
    sf-mod-check 0.9.0 check: ConflictPatch.esm (light master, 11 masters, 13 records, 13 overrides (0 ITM), 5038 links)
    RESULT: OK, 0 errors, 0 warnings (ConflictPatch.esm: 13 records, 5038 links; 4.0 s)

Check a whole load order for lost changes, then build a patch for the two mods you just added:

    > sf-mod-check conflict
    sf-mod-check 0.9.0 conflict: 159 plugins (18 official, 141 mods), 2558 records overridden by mods
    RESULT: OK, 37 lost-change entries (24 official, 13 mod vs mod), 11 ITMs, 0 load-order problems, ...

    > sf-mod-check patch --only NewModA.esm,NewModB.esm
    RESULT: OK, patch sf-mod-check-patch\ConflictPatch.esm: 13 records, 25 fields forwarded, ... 11 masters

Each command also writes a report that says what it found and what to do about it. The sections below show each
command in full.

**Renamed:** this tool was called **sfmodcheck** until 0.7.0. The command is now `sf-mod-check`; the exe zip still
holds a `sfmodcheck.cmd` that runs it under the old name for one more release. Your caches and the `SFMODCHECK_*`
environment variables keep working.

It does the same kind of job as part of xEdit's "Check for Errors", but from the command line, so it fits a build
script or a release checklist, and it gives each problem one line that says what is wrong and where. It is built on
[Mutagen](https://github.com/Mutagen-Modding/Mutagen) 0.55.0.

What each version added is in [CHANGELOG.md](CHANGELOG.md); 0.9.0 added the `patch` command. sf-mod-check has been
used on its author's own mods since 2026-11-07, and reports from other mods are welcome (see
[Issues](https://github.com/taosecurity/sf-mod-check/issues)).

## Quick start (Creation Kit and xEdit authors)

1. Download `sf-mod-check-<version>-win-x64.zip` from the [Releases](https://github.com/taosecurity/sf-mod-check/releases)
   page and unzip it anywhere. It holds one `sf-mod-check.exe` with .NET built in, so nothing else needs installing.
2. Drag your plugin (`MyMod.esm`) onto `sf-mod-check.exe`. A window opens, prints the result and stays open until you
   press Enter.
3. Read the lines that start with ERROR (the mod is broken) and WARNING (probably a mistake). After each kind of
   problem, a HINT line says how to fix it with sf-mod-check or the Creation Kit, or what sf-mod-check can't do
   yet. The last line says OK or FAILED.

sf-mod-check looks for the game's masters (Starfield.esm and the others) in Steam's usual Data folder,
`C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data`. If your game is somewhere else (Game Pass, a Steam
library on another drive), either drop a plugin that sits in the game's own Data folder (sf-mod-check then uses that
folder and says so), or run it from a command prompt with `--data`:

    sf-mod-check.exe check MyMod.esm --data "D:\XboxGames\Starfield\Content\Data"

Masters that aren't in the Data folder are also looked for in the plugin's own folder. See
[Where your game's Data folder is](#where-your-games-data-folder-is) for Game Pass, Vortex and Mod Organizer 2.

## Where your game's Data folder is

sf-mod-check needs the game's masters (Starfield.esm, the DLC and Creations masters your plugin lists). It reads them
from the game's Data folder and from the folders given with `--masters-dir`, and never changes them.

- **Steam:** `C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data` is the default, so nothing is needed. A
  Steam library on another drive: `--data "E:\SteamLibrary\steamapps\common\Starfield\Data"`.
- **Game Pass (Xbox app):** the game usually sits in `<drive>:\XboxGames\Starfield\Content`, so use
  `--data "C:\XboxGames\Starfield\Content\Data"` (change the drive letter to the drive the game is installed on).
- **Vortex:** Vortex deploys mods into the game's own Data folder, so the Steam or Game Pass line above applies. To
  check a plugin before deploying it, give its path in Vortex's staging folder and keep `--data` pointing at the
  game's Data folder.
- **Mod Organizer 2:** MO2 keeps each mod in its own folder (`mods\<ModName>\`) and leaves the game's Data folder
  alone. Give the plugin's path inside `mods\`, `--data` the game's real Data folder, and `--masters-dir` the folder of
  any mod whose plugin is one of your masters (once per folder):

      sf-mod-check check "C:\Modding\MO2\mods\MyMod\MyMod.esm" --data "C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data" --masters-dir "C:\Modding\MO2\mods\MainMod"

  (Programs started from MO2's own Run menu see the mods through its virtual Data folder, so adding sf-mod-check there
  as an executable with the arguments `check <plugin>` should also work; we haven't tried it.)

Without `--data`, when Steam's folder has no Starfield.esm, a plugin that sits in a folder holding Starfield.esm uses
that folder (the output says so). When a plugin needs Starfield.esm and none is found, a note on stderr says to use
`--data`.

## Install

Two ways. Each file on the [Releases](https://github.com/taosecurity/sf-mod-check/releases) page has a
`.sha256` file next to it with its SHA-256 checksum.

- **dotnet tool from nuget.org** (Windows or Linux, needs the [.NET SDK](https://dotnet.microsoft.com/download) 10; since 0.18.0):

      dotnet tool install --global sf-mod-check

  After that, `sf-mod-check` works from any prompt. `dotnet tool update --global sf-mod-check` installs a newer one, and
  `dotnet tool uninstall --global sf-mod-check` removes it. Without nuget.org, download `sf-mod-check.<version>.nupkg`
  from the Releases page into a folder and add `--add-source <that folder> --version <version>` to the install command.
  Since 0.40.0 the names and texts of a translated plugin are read on Linux when an archive is in the plugin's folder.
  Before, every command showed them empty or unreadable. With 0.39.0 or older, put `LocalAppData=$HOME/.local/share`
  in front of the command, for example `LocalAppData=$HOME/.local/share sf-mod-check find ...`. The capital letters
  matter. This was tried on Debian under WSL and not on a PC that runs the game on Linux with Proton.
- **Stand-alone exe** (Windows, no .NET needed): `sf-mod-check-<version>-win-x64.zip` from the Releases page. Unzip it and
  run `sf-mod-check.exe`, or drop plugins on it. To clean a mod without typing, drop one plugin or one mod zip on
  `Clean a mod.cmd` (keep it beside `sf-mod-check.exe`): it runs `sf-mod-check clean`, writes the cleaned copy and its
  report beside your file (or into Documents\sf-mod-check cleaned for a plugin in the game's Data folder) and opens
  `clean-report.html`. It never changes the original.

Coming from sfmodcheck 0.7.0 or older: the package has a new name, so remove the old one first with
`dotnet tool uninstall --global sfmodcheck`.

## Words used here

- **Plugin:** a mod's data file (`.esm`, `.esp` or `.esl`). It adds or changes records in the game.
- **Master:** a plugin that another plugin needs loaded before it. Starfield.esm is the master of nearly every mod.
- **Light plugin (light master):** a plugin flagged to use a small slot, so it doesn't count toward the limit of
  about 250 full plugins.
- **Load order:** the order the game loads plugins in. When two plugins change the same record, the one loaded later
  wins.
- **Record:** one thing in a plugin, such as a weapon, a quest, a location or a setting.
- **FormID:** a record's number, such as `0002B560`. The first two digits depend on the load order.
- **EditorID:** a record's readable name, such as `Ammo_556`, used by the Creation Kit and xEdit.
- **Override:** a later plugin's copy of a record from an earlier one, which replaces it in the game.
- **ITM ("identical to master"):** a record a plugin copies without changing anything. It can undo other mods'
  changes, so it is best removed.
- **Partial form:** a Starfield override that carries only the fields it changes. The game takes the other fields
  from earlier plugins. It doesn't use everything a partial form carries: see "Partial forms" under [Traps](#traps-wrong-answers-with-no-error).
- **Navmesh:** the invisible map of a cell's floor that tells characters where they can walk.
- **Papyrus:** Starfield's scripting language. Scripts are written as `.psc` source files and compiled into `.pex`
  files that the game runs.
- **BA2:** Bethesda's archive format. Mods pack their scripts, models and textures into `.ba2` files.
- **SFSE:** the Starfield Script Extender, which loads `.dll` plugins that add features the game lacks.
- **Creation Kit (CK):** Bethesda's official editor for making Starfield mods.
- **xEdit (SF1Edit):** a community tool for viewing and editing plugins record by record.
- **Mutagen:** a .NET library for reading and writing Bethesda plugins, which sf-mod-check is built on.

## Run it

    sf-mod-check check <plugin>... [--plugins-from <file>] [--data <Data folder>] [--masters-dir <folder>]... [--max <lines per check>]
                              [--quiet] [--no-hints] [--no-assets] [--ini <file>]... [--language <code>] [--verbose] [--log <file>]
                              [--editorid-prefix <prefix> [--editorid-exceptions <file>]] [--fix-plan <new file>]
    sf-mod-check --version

- `--data`: the game's Data folder (default: Steam's usual one, see above).
- `--masters-dir`: a folder searched for masters before the Data folder; can be given more than once. Use it so an
  add-on is checked against the main plugin you just built, not an older copy installed in Data. The plugin's own
  folder is still searched for its own archives and loose files (since 0.16.2; 0.16.1 and earlier missed them there).
- `--max`: the most lines printed per check (default 100). The counts in the RESULT line are always complete.
- `--quiet`: leave out the first summary line.
- `--no-hints`: leave out the HINT lines.
- `--no-assets`: skip the assets check (missing scripts, models, materials, textures and sounds), for example when the plugin's archive isn't
  built yet. If the assets check itself can't finish (a folder that can't be listed, a disk error), the other checks
  still count and one `WARNING assets` line says the scripts, models, materials, textures and sounds weren't checked.
- `--ini <file>`: also read this INI's `[Archive]` lists for the archives the game loads, after `Starfield.ini` in the
  game folder and `StarfieldCustom.ini` in `Documents\My Games\Starfield`; can be given more than once. On Windows, an
  archive name in any of these lists that starts with two slashes, such as a network path, isn't opened, and a `note` on
  stderr names it (0.43.0). Use it for an
  install whose INIs are elsewhere. An `--ini` file that isn't there stops `check` (since 0.32.0), `conflict` and
  `ba2 find` (since 0.36.0) with exit 2, and the RESULT line names it; the two default INIs are still skipped quietly
  when missing.
- `--language <code>`: the voice language whose archives count (`<plugin> - Voices_<code>.ba2`; default `en`;
  the game's codes are en, de, fr, es, it, ja, pl, ptbr and zhhans).
- `--fix-plan <new file>` (0.41.0): also write the fixes for what was found into this new file, as a recipe (see
  [A recipe of the fixes](#a-recipe-of-the-fixes-check---fix-plan-since-0410) below).
- `--plugins-from <file>` (0.44.0): also check the plugins that this text file names (see below).
- `--verbose`: print the troubleshooting log on stderr (lines start with `log: `). See below.
- `--log <file>`: write the troubleshooting log to that file. See below.

`sf-mod-check <plugin>` without the word `check` does the same.

A wrong argument (a missing value, `--max` with something that isn't a number, a plugin or Data folder that doesn't
exist, a log file it can't write) stops with exit code 2 and a message that names the file or option and what to do.

### Check several plugins in one run (since 0.44.0)

`check` and `skips` take more than one plugin. Name them on the command line, or put them in a text file and give it
with `--plugins-from`. The plugins on the command line come first. The game's plugins and archives are read once for
the whole list, so a list can be faster than single runs. A plugin that has another mod as a master gains less, because
the game's plugins are opened again for it.

    sf-mod-check check MyMod.esm MyModPatch.esm
    sf-mod-check check --plugins-from plugins.txt

We measured one list of 8 plugins once. `check` took 41 seconds for the list and 94 seconds for 8 single runs. A list
can also need much memory: we saw up to 19 GB with a plugin that has nine of the game's plugins as masters. We didn't
measure what that plugin needs in a run of its own.

- **The list file has one path on each line.** Blank lines and lines that start with `#` are left out, and quote marks
  around a path are taken off. A relative path counts from the folder you are in.
- **The file is UTF-8, or UTF-16 with its byte order mark.** Another encoding is refused when it can't be read as
  UTF-8.
- **Each plugin gets a heading and then what its own run prints.** The heading is like `PLUGIN 2 of 8:` with the path,
  and `skips` says `MOD`. One more `RESULT` line for all ends the run, such as
  `RESULT: FAILED, 5 plugins: 3 without errors, 2 with errors (4.1 s)`.
- **One exceptions file or answers file is for the whole list.** A line of `--editorid-exceptions`, or an answer of
  `--answers`, is unused only when no plugin of the list used it. It is named once, after the last plugin. When a plugin
  couldn't be checked or read, a `NOTE` says that it may need the entry, and nothing tells you to remove it. When none
  could, the entries aren't mentioned.
- **The exit code is the worst of all.** A plugin that can't be read doesn't stop the others.
- **`skips --json` prints one list** with the object of each mod, and no heading and no `RESULT` line. With
  `--plugins-from` it is a list also when the file names only one mod. One mod on the command line gives one object.
  In a list, `answersWithoutMatch` of each mod that could be read holds the answers that no mod matched. A
  mod that couldn't be read isn't counted there, and with `--json` no `NOTE` says so. An answer can still belong to it, so
  don't remove one before every mod of the list could be read.

These are refused with exit code 2: a list file that can't be read or names no plugin, a line in it that starts with
`--`, a second `--plugins-from`, and `--fix-plan` with more than one plugin or with `--plugins-from`.

### Options that many commands take

Each command's `--help` says what the option does for that command.

| Option | Commands that take it |
|---|---|
| `--plugins-from` | `check` and `skips` |
| `--plugins` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `patch check`, `clean` and `ba2 find` |
| `--mo2` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `clean` and `ba2 find` |
| `--profile` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `release`, `clean` and `ba2 find` |
| `--vortex-loadorder`, `--vortex-modlist`, `--vortex-staging` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch` and `ba2 find` |
| `--extra-data` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `patch check` and `ba2 find` |
| `--plugin` | `find`, `cell`, `lines`, `scenes` and `overrides` |
| `--data` | every command but `new`, `voice-format`, `forbidden-text`, `triage`, `recipe`, `ba2 list`, `ba2 extract`, `kept-files` and `commands` |
| `--masters-dir` | `check`, `find`, `cell`, `lines`, `scenes`, `summary`, `flags`, `text`, `overrides`, `voice-lines`, `asset-use`, `spec-check`, `gap`, `release`, `clean`, `edit`, `copy`, `version-patch`, `localize` and `skips` |
| `--ini` | `check`, `asset-use`, `conflict` and `ba2 find` |
| `--language` | `check`, `text`, `asset-use`, `conflict`, `localize` and `ba2 find` |
| `--max-memory` | `conflict` and `patch` |
| `--quiet`, `--verbose`, `--log` | every command but `new`, `kept-files` and `commands` |

### A recipe of the fixes: `check --fix-plan` (since 0.41.0)

`check --fix-plan` writes a new [recipe](#run-edits-and-copies-from-a-file-sf-mod-check-recipe-since-0390) with a line for
each finding that sf-mod-check has a fix for. A fix with one right answer is ready to run. A fix that needs your decision
has a blank, `<fill in: ...>`. The recipe is refused until you fill in each blank or delete its line.

    sf-mod-check check MyMod.esm --fix-plan MyMod-fixes.txt
    (open MyMod-fixes.txt and fill in the blanks)
    sf-mod-check recipe MyMod-fixes.txt --out MyMod-build

A plan looks like this, with made-up names and without its opening comment lines:

    start "C:\My Mods\MyMod.esm"

    # Step 1. Gives a record the path of a model that exists.
    #   WARNING [assets] model meshes\mymod\old.nif is in no loose file or loaded archive; used by MyMod_Kiosk [ACTI:000811:MyMod.esm]
    edit MyMod.esm --out MyMod.esm --type ACTI --where "FormKey = 000811:MyMod.esm" --set "Model.File=<fill in: the path of a model, without meshes\ in front, such as MyMod\Cup.nif>"

    # What check finds in the new file.
    check MyMod.esm

- **The plugin keeps its name** through every step, and the new one is in the new folder. The original is never changed.
  Each step is one line, and you can delete any of them.
- **Findings without a step** are listed at the end, under `# Not in this plan`. Notes are never in a plan. When records
  use a missing file that a step repairs, but the plan has no line for them, the plan names them there too.
  `find <record> --full` shows where the path is, for `edit --set`.
- **A record that is identical to its master** gets only the `clean` line, whatever else `check` says of it.
- **`check`'s findings, RESULT line, and exit code** are the same with and without a plan. One line on stderr says what
  was written, for example `fix plan: 1 step for 9 of 27 findings, 1 with a blank to fill in, in <file>`. It also says
  when no plan was written and why, such as `fix plan: check found nothing to fix, so no plan was written`.
- **No plan is written** for one of the game's own plugins, or when the check couldn't finish.
- **`--fix-plan` is refused** with exit code 2 for a file that exists, a mod file's name, a folder that isn't there, or
  the `--log` file. A plan is never written over a file.
- **A plan saved in the game's folder** runs into a new folder in your Documents folder, and its comments say so.

| Finding | Line in the plan | Blank | Tried on a real mod |
|---|---|---|---|
| Masters in the wrong order | `edit --sort-masters` | none | yes |
| Next FormID too low, or an ITM | `clean` | none | yes |
| Records written medium-style in a full plugin | `edit --set-medium` | yes or no | yes, with the mod's flag taken off for the test |
| A deleted placed object of a master | `clean` | none | no |
| A deleted navmesh of a master | `clean --restore-navmesh` | yes or no | yes |
| Another deleted record of a master | `clean --restore-deleted` | yes or no | no |
| A missing record in a form list, a leveled list, a container, the items of an NPC, or a script's property (0.43.0: all but form lists) | `edit --fix-lists` | none | yes, for leveled lists |
| A missing record in another list that `edit` changes | `edit --type --where --remove-from` | none | no |
| A missing record, or a wrong type, in a field that `edit` sets | `edit --type --where --set` | the record | yes, for a missing record only |
| A missing record in a place that the plan doesn't change with `--set`, such as a cell | `edit --redirect` | the other record | yes, on an official plugin's copy |
| A link to a deleted record | `edit --redirect` | the other record | no |
| A record in the place of a master's record of another type | `edit --remove` | yes or no | no |
| A record that the plugin put into a master's range | `edit --change-id` | the new ID | yes |
| A missing model in a field that `edit` sets | `edit --type --where --set` | the path | yes |
| An EditorID that a master uses | `edit --rename-editorids` | the new name | no |
| An EditorID without your `--editorid-prefix` | `edit --rename-editorids =<prefix>` | none, or yes or no with an exceptions file | yes |
| Changes to official Story Manager and Planet Content Manager nodes | `edit --remove` | yes or no | yes |

For one record, `edit --set "EditorID=<new name>"` is a second way to give it a new name (0.42.0).

A row marked "no" was tried only on test plugins.

### Troubleshooting log

When something goes wrong, or a result looks odd, run the same check again with a log:

    sf-mod-check check MyMod.esm --log sf-mod-check-log.txt

The log goes only where you ask: `--log <file>` writes it to that file (a new file each run, in the current folder
unless you give a full path), and `--verbose` prints the same lines on stderr instead. Nothing is logged without one
of them. The findings and the RESULT line are the same with or without the log.

`--log` never writes over a mod file (since 0.29.0, for every command): a plugin, archive, string file, script, DLL,
program, `.ini` or loose asset name, a link to one, an existing file whose first bytes are one of those, a file stream
(a colon in the name) and a folder are refused with exit 2. Since 0.31.0 it also never writes over a load order (an
existing file whose lines are all plugin names, `*` marks and `#` comments, as in `Plugins.txt`, whatever its name) or,
for `patch check`, the `--manifest` file or the patch's own `patch-sources.json`, or for `check` and `release`, the
`--editorid-exceptions` file (and, since 0.31.1, an `--ini` file of `check` or `conflict`, and since 0.36.0 of `ba2 find`), and the RESULT line names the reason
(`RESULT: CANNOT CHECK (--log names a load order)`; before, every refusal read "the log file can't be written"). Give
it a `.txt` name such as `sf-mod-check-log.txt`.

What it records, with the time of each line: the sf-mod-check, Windows (or Linux) and .NET versions; the arguments; the
plugin's path, size and date and its header (light, medium or full; its masters); which Data folder was used and why
(`--data`, Steam's usual folder, or the plugin's own folder); for each master, where it was found (or every place
looked when it wasn't); each cache read, rebuilt or not writable, with its path; how long each stage took; the number
of findings per check; and, when sf-mod-check itself fails, the full error with its stack trace.

Names taken from a plugin, a script or a zip are written on one line, here and in the findings: a control character
(a newline, a tab), a Unicode line break or an invisible format character (a right-to-left mark such as U+202E, a
zero-width space) shows as `\n`, `\t` or `\uXXXX`. Ordinary names, accented letters and dashes print as they are.
When one log entry runs over several lines (an error with its stack trace), the lines after the first are indented
by two spaces.

The log names folders on your PC (your user name may be in them). Read it before you attach it to an
[issue](https://github.com/taosecurity/sf-mod-check/issues).

The reports of `conflict` can also name the full path of BA2 Limit Fix's log, which may hold your user name. With the
fix confirmed, report.md, report.html, conflicts.json, and the screen give that path. In the other cases conflicts.json
gives it when a log was found and read. With `--accept-file`, conflicts.json also holds the full path of each file.
Read these before you share them too.

For a dropped plugin (drag and drop), open a command prompt in the exe's folder and run the command above with the
plugin's full path.

### What the output looks like

    sf-mod-check 0.44.0 check: MyMod.esm (light master, 1 masters, 18 records, 2 overrides (1 ITM), 44 links)
    ERROR [links] MyMod_Misc [MISC:000801:MyMod.esm] links to 000FF0:MyMod.esm, which doesn't exist (expects Keyword).
    HINT [links] A field points at a record that doesn't exist, ...
    WARNING [itm] SomeKeyword [KYWD:0A1B2C:Starfield.esm] is identical to the master version it overrides (ITM).
    HINT [itm] Identical to Master (ITM) records change nothing but can undo other mods' edits ...
    RESULT: FAILED, 1 error, 1 warning (MyMod.esm: 18 records, 44 links; 3.9 s)

- `ERROR [check] ...`: the plugin is broken; fix it before release.
- `WARNING [check] ...`: probably a mistake, or a risk; look at it.
- `HINT [check] ...`: how to fix that check's findings, once per check (not part of the result). A check
  with nothing but NOTEs gets none.
- `SHIPS: <n> ships listed: ...` (0.10.0): only when the plugin adds or overrides a ship. It counts the ships with
  every required system, those missing one, and one-piece hulls. The full listing is in the log (see the ships check).
- `RESULT: OK|FAILED, <n> errors, <n> warnings (...)`: always the last line. A count of one is `1 error` or `1 warning`. It adds "links not checked" when a
  master is missing, and "official scenes not checked" when the scene list couldn't be learned (see the scenes check).
  Since 0.36.0 it also counts the links "with no type to test" (see the links check).

### Exit codes

| Code | Meaning |
|---|---|
| 0 | no errors (warnings are allowed) |
| 1 | errors |
| 2 | couldn't check: bad arguments, a missing file, a file it couldn't open, or it ran out of memory (the RESULT line then says `CANNOT CHECK`); `patch check` also exits 2 when the patch isn't active, so nothing was checked (`RESULT: NOT CHECKED`, since 0.29.0) |

For every command, `--help`, `-h` and `<command> --help` print the help on stdout and exit 0 with no RESULT line (since 0.13.0; earlier versions exited 2). A bad argument still exits 2 with its RESULT line, also when `--help` comes after it.

A record Mutagen can't read is listed as a finding and the check carries on. Since 0.36.0 `check` also reads every
field of every record once and names each record with a field that stops Mutagen (a `[read]` WARNING). A field Mutagen
drops without an error isn't found that way. Running out of memory is
different: the check stops with `CANNOT CHECK (it ran out of memory ...)` and exit code 2, so a result is never shown for a check that didn't
finish.

Scripts should read the exit code and the lines that start with `ERROR `, `WARNING ` and `RESULT: `. Other lines
(the summary, HINT lines, notes on stderr) may change between versions.

## Conflicts between mods: `sf-mod-check conflict`

`check` looks at one plugin. `conflict` reads your whole load order and tells you which changes it throws away:

- **official changes undone by mods:** a mod built without a DLC or update as a master overrides a record that the
  DLC or update also changed, and wins, so the official change is lost in game;
- **one mod's changes lost to another:** two mods change the same record and the later one doesn't have the earlier
  one as a master;
- **ITMs** (overrides identical to the record they override) and **load-order problems** (missing masters, plugins
  listed before their masters, a mod with a `BlueprintShips-*.esm` master, files it can't read);
- **records not read in full** (0.36.0; counted with the load-order problems before): each mod's records that Mutagen
  can't read at all, or can't read every field of. The RESULT line counts them only when there are any;
- **overrides that change a record's type** (since 0.5.2): a mod's record has the FormID of an earlier record of
  another type, for example an armor record on a Shattered Space cell's ID. The game keeps whichever record loads
  first and silently drops the other (armor and armor addon records may replace each other, so that swap isn't listed); for placed objects in
  temporary groups, the object may vanish when its cell loads. The report lists each one as "record type differs
  between plugins: <first plugin> has a CELL, <mod> an ARMO".

Each lost field is labeled **Forwardable** (the winner didn't mean to change it, so a patch can copy the lost value
forward safely), **Choice** (both changed it, so you pick), **No effect** (they differ only in list order, letter
case or undocumented fields; since 0.13.0 letter case also covers a file name stored as raw bytes, such as a city-map
component's file) or, since 0.12.0, **Lost** (an official `BlueprintShips-*.esm` file wins, and nothing
can bring the change back, so there is nothing to choose). Each conflict gets a recommendation: load-order moves when one is safe, an update to
look for, or a small local patch. [`sf-mod-check patch`](#build-a-conflict-patch-sf-mod-check-patch) builds that
patch for you (0.9.0); the report also gives a prompt you can give to an AI coding assistant.
`conflict` only reads plugins: it never changes one, and it never changes your load order.

**Values that count as not used by the game** (0.38.0): a script property value in a partial copy of a quest (Traps,
["Partial forms"](#traps-wrong-answers-with-no-error), says what was tested) counts neither as a change that wins nor as a lost change. When a mod sets one, the report
lists it under "Script property values that count as not used by the game" with the value that counts instead, the RESULT
line adds `, 1 script property value of partial quests that counts as not used by the game`, and conflicts.json has it in
`unusedScriptProperties`.
What such a quest's copies change is told apart: a script property value is lost to the last full copy, anything else in
the script data to the last copy that holds any, so one mod can lose a part to each of two plugins. The report gives no
advice on moving one plugin after another when both hold a copy that counts for the script data of such a quest, and says so: which values the
quest's scripts would have after the move isn't certain.
For such a quest its advice is to use `patch`, not a copy by hand or with an AI coding assistant: a plugin's whole
script data can undo another plugin's change.

**The load order it uses** is the game's: `Starfield.esm` and Bethesda's other files first, then your Plugins.txt
order (each plugin after its masters), then the official `BlueprintShips-*.esm` files (Bethesda's ship blueprints)
after every plugin, oldest file first (by the file's modified time, then by name). That last rule is new in 0.12.0;
earlier versions put the BlueprintShips files with Bethesda's other files. A Plugins.txt line for a BlueprintShips
file doesn't move it, and a BlueprintShips file is left out when its plugin is turned off. A mod that has a
BlueprintShips file as a master gets a load-order problem, because the game loads that master after the mod. It is
still loaded and compared (`triage` says so too), and what it changes is judged against that master's version, which
its author saw. A BlueprintShips file whose master is a BlueprintShips file that loads after it gets a load-order
problem as well: the files keep their order (oldest first, then by name).
A mod's change that a BlueprintShips file undoes is listed among the lost changes, with that file as the winner,
and its recommendation says so plainly: the file loads after every mod, so no load order or patch brings the change
back, and the mod's edit to that ship doesn't reach the game (the advice names the record type when it isn't a
ship). This includes a mod's edit of a ship the BlueprintShips file adds itself (the mod has that file as a master),
judged against the file's own version.
The navmesh info map is the exception: the BlueprintShips files carry a copy of it too, so they have its last copy,
but each plugin's copy lists only its own navmeshes. It isn't a record one plugin wins whole, so it keeps its own
note (it isn't patched, and shouldn't be copied by hand) instead of the "doesn't reach the game" advice.
Since 0.15.0 the pair tables (one row per winner and loser in report.md and report.html) have a **Lost fields**
column next to Choice fields, and a pair's heading in report.html gets an "n lost" badge, so a pair whose changes a
BlueprintShips file takes back stands out. Before, those fields were counted in no column. conflicts.json is
unchanged. A BlueprintShips file that a runtime tool (such as an SFSE load-order dump) lists as touching a mod's own
new ship isn't a lost change: it doesn't override that ship's record, so no row counts it.

The RESULT line's "official" count is the official changes undone by mods. A mod's change lost to a BlueprintShips
file is a mod's loss, so it is counted with the "mod vs mod" entries (the line keeps its 0.11.0 shape for scripts).

**First command** (Steam, with the game's own load order):

    sf-mod-check conflict

Then open `sf-mod-check-conflict\report.html` in a browser.

    sf-mod-check conflict [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>]
                        [--vortex-loadorder <export.json> [--vortex-modlist <export.json> [--vortex-staging <folder>]]]
                        [--extra-data <folder or archive>] [--out <folder>] [--max-memory <GB>] [--no-assets] [--no-priorities]
                        [--ini <file>]... [--language <code>] [--quiet] [--verbose] [--log <file>]
                        [--candidate <mod archive or folder>] [--accept-file <file>]...

- `--plugins`: the load order to check (default: the game's own, `%LOCALAPPDATA%\Starfield\Plugins.txt`, which
  Vortex and the game's Creations menu keep up to date). Only the lines marked active (`*`) count. Bethesda's own files
  (the DLCs, updates and Creations such as the Trackers Alliance ones) are always loaded first, as the game does.
  Since 0.35.1 the files the game loads without Plugins.txt come in the game's own order: Starfield.esm,
  Constellation.esm, OldMars.esm, ShatteredSpace.esm, SFBGS00D.esm, SFBGS050.esm, SFBGS003.esm, SFBGS004.esm,
  SFBGS006.esm, SFBGS007.esm, SFBGS008.esm and SFBGS047.esm (each one that is in Data), then Bethesda's Creations.
  Without `--plugins` and without the game's file, it stops and asks for one rather than guess an order.
- `--mo2 <MO2 folder>` and `--profile <name>` (0.16.0): read the load order and the mods from a Mod Organizer 2
  profile instead (see "Mod Organizer 2" below). `--mo2` takes the MO2 instance folder, the one that holds
  `ModOrganizer.ini`, `profiles` and `mods`. `--profile` defaults to the profile selected in MO2. Give `--mo2` or
  `--plugins`, not both (exit 2), and `--profile` only with `--mo2`.
- `--vortex-loadorder <export.json>`, `--vortex-modlist <export.json>` and `--vortex-staging <folder>` (0.38.1): read a
  Vortex load order export instead and, with the modlist, the mods in Vortex's staging folder (see "Vortex, before you
  deploy" below).
- `--data`: the game's Data folder, where the plugins are read (default: Steam's usual one; with `--mo2`, the
  `Data` folder in MO2's game path first; Game Pass: `--data "C:\XboxGames\Starfield\Content\Data"`).
- `--extra-data`: a second folder of plugins, read before the Data folder (its files win), for example a patch you
  have built but not installed yet. The load order still comes from `--plugins`, so add the patch's line there too.
  With `--mo2` it wins over MO2's folders too.
- `--candidate <mod archive or folder>` (0.39.0): a mod you haven't installed. It is added to the load order, and only
  what involves it is reported (see "Check a mod before you install it" below). Don't give it with `--extra-data`.
- `--accept-file <file>` (0.41.0): lost changes you have looked at and accept, from a text file or a `.modgroups` file.
  Give it once for each file (see [Conflicts you accept](#conflicts-you-accept---accept-file-since-0410) below).
- `--out`: the report folder (default `sf-mod-check-conflict` in the current folder). It gets `report.html` (the one to
  read: summary, recommended actions, each conflict with its story, a filter box, light and dark themes), `report.md`
  (the same as Markdown) and `conflicts.json` (everything, for scripts).
- `--max-memory`: stop cleanly when memory passes this many GB (exit code 3, no report), instead of slowing the PC.
  It takes a number of GB from 0.000001 to 1000000, for example 8.
- `--no-assets`, `--ini <file>`, `--language <code>`: the assets check, as for `check` (0.6.0).
  - **Where it looks:** in `conflict` it looks up every mod plugin's scripts, models, materials, textures and sounds
    in the archives of every active plugin (`<plugin> - *.ba2`), the archives the INIs list, and loose files (the `--extra-data` folder, then
    with `--mo2` MO2's Overwrite folder and the enabled mods in MO2's order, then Data). Archives are found in the
    same folders, in the same order.
  - **What it skips:** Bethesda's own plugins aren't checked. An override isn't blamed for a missing file the version
    it overrides already names (the record in the last of the plugin's masters, in load order, that has it, as in
    `check`). That one is reported once, against the plugin that added the path, or not at all when it's Bethesda's
    (conflicts.json `inheritedAssetUses` counts the uses left out).
  - **Memory:** those lookups obey `--max-memory`. Past the limit they stop, every missing path is reported, and
    "Tool limits hit" says so.
  - **Results:** the RESULT line adds ", N missing assets (S scripts, M models)" when there are any, with ", T
    textures", ", A materials" and ", D sounds" added when there are some (0.14.0; materials, textures and sounds as
    for `check`). The report's "Missing assets" section lists them by plugin (scripts, an ERROR, then models,
    materials, textures and sounds, each a WARNING), with the number of archives read and any archive that can't be
    read. Each plugin with missing files gets a recommended action. conflicts.json has the scripts and models as
    `missingAssets` (`kind` is `script` or `model`, as before 0.14.0), the materials, textures and sounds as
    `missingFiles` (since 0.14.0, the same keys, `kind` is `material`, `texture`, `sound`, `mesh` or, since 0.23.0,
    `sound-event`), and the archives that
    can't be read as `unreadableArchives`. A mod's `.nif`, `.mat`
    or `.bnk` that can't be read, a sound bank of a version the tool doesn't know, or materials that couldn't be
    checked against the game's database, are listed in "Tool limits hit" and counted as assets-check notes. With `--no-assets` the section says the check was off.
  - **If the step stops:** if the assets step itself stops (a folder that can't be listed, a disk error), the report
    is still written. The section and "Tool limits hit" say why, and conflicts.json has the reason as `assetsFailed`
    (else null). The RESULT line counts that note (and a `--max-memory` stop in the assets lookups) as ", N
    assets-check notes", apart from the read problems, since every record was still compared. The warning on stderr
    shows with `--quiet` too.
- **The archive limit (0.6.0):** `conflict` also counts the archives the game would load for the load order.
  - **What it counts:** the same list (every active plugin's `<plugin> - *.ba2` and the INIs' lists, other
    languages' voice archives and console archives left out), separately for general archives (GNRL: scripts, meshes, materials, sounds)
    and texture archives (DX10). Each archive is counted by its header type, as the game does, not by its name: a
    GNRL archive named `- Textures.ba2` counts as general.
  - **Why it matters:** the game has 256 slots for each kind. A 257th general archive damages the game's memory, and
    a 257th texture archive wraps around to slot 0 (wrong textures or crashes).
  - **Over the limit (0.40.0):** BA2 Limit Fix is an SFSE plugin by another author that raises the limit. When
    either count is over 256, `conflict` looks for it and reads its log. What it finds decides the warning.
    - **Not found.** The RESULT line adds ", WARNING N general archives (over 256)" or ", WARNING N texture archives
      (over 256)". The report gets a WARNING and a High recommended action, listed first. It says to remove or merge
      mods that bring archives, or to use a BA2 limit fix.
    - **Installed, not yet confirmed.** The fix's DLL is there, but no log settles whether it works. The RESULT line
      adds ", WARNING N general archives (over 256; BA2 Limit Fix not yet confirmed)", or the same for texture
      archives. The recommended action is Medium. It gives the reason and says to start the game once through SFSE.
      Then run `conflict` again.
    - **Installed, but it did not load.** A log newer than the DLL says "BA2 limit extension was not installed". The
      action stays High. It says to update the fix, or to remove or merge mods that bring archives. The RESULT line
      reads as for "Not found".
    - **Installed, but its last log is from another game version.** A log newer than the DLL names a game version
      other than the installed one. The action stays High and names both versions. It says to look for an update of
      the fix that supports the installed version, or to remove or merge mods that bring archives. The RESULT line
      reads as for "Not found".
    - **Confirmed.** The log is newer than the DLL and names the installed game's version. It also says that the
      limit was extended. There is no warning at 65535 archives of one kind or fewer. An Info note shows the log's
      totals beside the counts from `conflict`. The RESULT line adds ", N general archives (over 256, handled by BA2
      Limit Fix)", or the same for texture archives. The archive paragraph of both reports then says "without BA2
      Limit Fix, more than that leads to memory damage, wrong textures or crashes". The note is printed on the screen
      too, and `--quiet` leaves it out.
  - **Where it looks for the fix:** the DLL is `SFSE\Plugins\BA2LimitSF.dll` in the Data folder. With `--mo2`, MO2's
    Overwrite folder and enabled mods are searched too, and so are Vortex staging folders when `conflict` reads them.
    A folder or archive given with `--extra-data` or `--candidate` isn't searched. The log is `BA2LimitSF.log` under
    `Documents\My Games\Starfield\SFSE\Logs` or on the Desktop, and the newer one counts.
  - **Not tried with a real run of the fix:** the detection was checked with log lines that a user reported and with
    the fix's published source, version 1.0.0. We had no log from a run of the fix in our own game.
  - **Example:** this test ran on a PC that loads 188 general archives. We added 100 copies of one small archive to
    pass the limit, and a stand-in file took the place of the fix's DLL. With no log, the warning was this:

        WARNING: 288 general (GNRL) archives load, over the game's 256 slots for them by 32: the extra ones write past the game's archive table (memory damage, crashes). BA2 Limit Fix is installed, not yet confirmed (no BA2LimitSF.log was found under Documents\My Games\Starfield\SFSE\Logs or on the Desktop): start the game once through SFSE, then run this again

    Then we wrote a log from the reported lines. The same run had this note instead of the warning:

        note: 288 general (GNRL) archives load, over the game's 256 slots, and BA2 Limit Fix raises that limit: its log (C:\Users\You\Documents\My Games\Starfield\SFSE\Logs\BA2LimitSF.log) shows it working on Starfield 1.16.244.0; on its last start the game registered GNRL=347 (91 overflow), DX10=207 (0 overflow). Counted here: general 288, texture 52

  - **Where the counts are:** always in the report's Summary and "Missing assets" section and in conflicts.json
    (`archiveCounts`: `gnrl`, `dx10`, `slots`; `archiveLimitWarnings`). conflicts.json also has `archiveLimitFix`
    (0.40.0: `state`, `why`, `log`, `gameVersion`, `inGame`, `note`), which is null unless a count is over 256.
    `--no-assets` still counts them (it reads only each archive's header).
  - **Unreadable archives:** an archive whose header can't be read isn't counted. The archive paragraph names it and
    says the true counts may be higher, and with `--no-assets` the RESULT line adds ", N archives that can't be read
    (not counted)".
- **Field priorities (0.10.0):** `conflict` rates each lost field the way xEdit does, from a table made from
  xEdit's Starfield definitions (`data\field-priorities.txt`; see "Build from source").
  - **Benign and ignored fields:** a field xEdit rates benign (most Editor IDs, the Master reference lists a location
    keeps, a few tree links) or doesn't compare (ignore) isn't counted as a lost change. The
    report lists it apart, under "Benign differences (not counted as lost)", and conflicts.json has it in `benign`.
    A record whose only lost fields are benign gets no recommended action.
  - **Critical fields:** a field xEdit rates critical (a Game Setting's name, and every field of a record injected
    into another plugin's FormIDs) is marked "Critical" and its record comes first in its section.
  - **Two departures from xEdit:** a location's Added and Removed reference lists stay normal, because quest aliases
    read them.
    The Conditions of Story Manager and Planet Content Manager nodes stay normal too, because they decide when a
    quest starts or what a planet gets.
  - **Results:** the RESULT line adds ", N benign entries shown apart" (and " (C critical lost-change entries)" when
    there are any). With `--accept-file`, the accepted part comes before the benign part. In conflicts.json each `lost` entry and field has a `priority` (`normal` or `critical`), each
    `benign` field has `benign` or `ignore`, and `fieldPriorities` has the counts.
  - **`patch` and `triage` don't use the priorities:** `patch` still restores a benign field along with the rest.
- `--no-priorities`: count every differing field as a lost change, as 0.9.1 did. The lost changes and counts are
  then the same as 0.9.1's, with no benign section and no Critical marks. conflicts.json still has `recordClasses`
  and `records` (0.41.0).
- `--quiet`: leave out the byline, the progress lines and the summary line.
- `--verbose` and `--log <file>`: the troubleshooting log, as for `check`. It records the Data folder and load order
  used and why, the plugins loaded, each load-order problem, the records not read in full, one line per record type (records, versions and memory),
  whether field priorities were on, each entry shown apart as benign and each critical entry, and the result.

**Check a mod before you install it (0.39.0):** `--candidate` takes a mod archive (`.zip`, `.7z` or `.rar`) or the
folder that holds the mod's plugin. It adds the mod to the load order the way `--extra-data` does. A plugin that
Plugins.txt doesn't list is read as the last plugin.

- **What is listed.** The report has the lost changes, the missing masters and the missing files that involve the mod.
  It also has the mod's own ITMs and record type changes.
- **What is counted as before.** The plugins loaded and the records overridden by mods count the whole load order.
  Run without `--candidate` for every entry.
- **One thing to know about archives.** `conflict` counts an archive such as `MyMod - Sounds.ba2` as loaded, but the
  game doesn't load it by itself. A file that is only in such an archive isn't listed as missing. `release` warns
  about such a name.
- **Mods that weren't compared in full.** Another active mod that wasn't loaded, or was read only in part, is named in
  the reports under "Mods not compared with it in full". The `RESULT` line then has a count before the
  report's path, such as `, 1 other active mod not compared with it in full (named in the report)`.
- **When none is found.** A load order none of whose mods was found ends `CANNOT CHECK`, with `--candidate` too.
- **In `conflicts.json`.** A `candidate` object holds the `name` of the archive or folder, its `plugins` and
  `notCompared` (each with `plugin` and `why`).

The example reads our own Clean Hit 1.2.1 against a load order with no mods (the report's folder is shortened):

    > sf-mod-check conflict --plugins Plugins-no-mods.txt --candidate CleanHit-1.2.1.zip --out candidate-example
    note: CleanHit.esm from CleanHit-1.2.1.zip isn't active in Plugins.txt, so it is read as the last plugin
    Loaded 19 plugins (0 load-order problems) in 1 s
    0 records overridden by mods
    Checked scripts, models, materials, textures and sounds: 0 missing, 92 archives read
    sf-mod-check 0.39.0 conflict: 19 plugins (18 official, 1 mods), 0 records overridden by mods
    RESULT: OK, 0 lost-change entries (0 official, 0 mod vs mod), 0 benign entries shown apart, 0 ITMs, 0 load-order problems, counting only what involves CleanHit.esm (report: candidate-example\report.html; 2 s)

**Mod Organizer 2 (0.16.0):** MO2 keeps each mod in its own folder and shows one merged Data folder to the game and
to any program MO2 starts, only while that program runs, so a plain run sees only the plugins in the real Data
folder. `--mo2` reads the profile the way MO2 builds that merged folder:

    sf-mod-check conflict --mo2 "C:\Modding\MO2" --profile Default

- **The order** comes from the profile's `loadorder.txt` when it is there, and the on/off marks from its
  `plugins.txt` (with no `loadorder.txt`, `plugins.txt` gives both). Bethesda's own files are placed as the game does.
- **The files** (plugins, archives and loose files) are looked up in `--extra-data` first, then MO2's Overwrite
  folder, then each enabled mod from the top of `modlist.txt` down (MO2's own priority, highest first), then
  `Documents\My Games\Starfield\Data` when it exists (0.16.1: MO2 merges that folder into its view too), then Data.
  Disabled mods, separators and unmanaged entries are skipped.
- **The folders** come from `ModOrganizer.ini`: the selected profile, `gamePath` (its `Data` folder is used when you
  give no `--data`), and the profiles, mods and overwrite folders, with `%BASE_DIR%` filled in. A portable instance
  and a global one work the same way: give the folder that holds `ModOrganizer.ini`.
- **Problems** go in the report's load-order problems: an enabled mod with no folder, a `modlist.txt` line that isn't
  a single folder name, or a profile with no `modlist.txt` (then only Overwrite, the My Games Data folder and Data are searched).
- **Limits:** archives listed only in a profile's own INI files (MO2's profile-specific INIs) aren't read; give them
  with `--ini`. `check`, `triage` and `patch check` don't take `--mo2` yet: give `check` the plugin's path inside
  `mods\` with `--masters-dir` (see "Where your game's Data folder is"). Which of the My Games Data folder and the
  game's Data folder wins a file that is in both hasn't been checked; this tool lets the My Games copy win.
- It reads the instance only and never writes there. It was tested on made-up MO2 folders; check the report's
  load-order line (`MO2 profile <name> (<folder>), <n> active entries`) and its problems the first time.

**Vortex, before you deploy (0.38.1):** Vortex keeps each mod in its own staging folder and puts the files in Data when
you deploy. Without these options a run reads Data, so it sees the last deploy. With an exported load order and the
modlist of the same export, each plugin is read from its mod's staging folder, so mods you haven't deployed yet are
checked too:

    sf-mod-check conflict --vortex-loadorder loadorder.json --vortex-modlist modlist.json

- **What each option does:**
  - `--vortex-loadorder` alone is a load order and nothing more: it stands in for a Plugins.txt. Plugins, archives and
    loose files are those in the Data folder as it is now, and no staged mod is read or named. A note says so.
  - `--vortex-loadorder` with `--vortex-modlist` reads the enabled mods in the staging folder, and says which of them
    wins a file. The deployment record that Vortex keeps in Data is read too, when there is one: it says where the staging
    folder is and what the last deploy used.
  - `--vortex-staging` names the staging folder. It needs `--vortex-modlist` (exit 2 without it), because only the
    modlist says which of the staged mods are enabled.
- **The load order** is Vortex's own Load Order Export, or a `loadorder` file of the Modlist Backup extension. Disabled
  plugins stay off, and Bethesda's own files are read from Data.
- **The modlist** (`--vortex-modlist`, a `modlist` file of the Modlist Backup extension) says which mods are enabled and
  holds Vortex's conflict rules. Give the one that was exported with the load order.
- **The staging folder** is `--vortex-staging`, else the one that Vortex's deployment record in Data names, else
  Vortex's usual `%APPDATA%\Vortex\starfield\mods`. With none of them, the run stops (exit 2). A network folder
  (`\\server\share`) is read only when you name it with `--vortex-staging`; when the record names one, the run stops (exit 2).
- **The files** (plugins, archives and loose files) are looked up, with the modlist, in `--extra-data` first, then
  the enabled staged mods, then `Documents\My Games\Starfield\Data` when it exists, then Data.
- **Two enabled mods with the same file** (with the modlist): when the copies differ, a winner is named only when it is
  known:
  - A **file override** in the modlist is a file that Vortex doesn't deploy from that mod (you chose another mod for
    it), so that mod's copy never wins.
  - Of the copies left, the modlist's before and after **rules** name the winner.
  - With no rule, the **last deploy** does, when every mod with another copy was in it and no copy was added or changed
    since (the deployment record's times against the staged files').

  Otherwise, and when the last deploy used another copy than an override or a rule says, the file is **not settled**.
  A load-order problem counts such files, `ba2 find` marks each one and names no winner, and a plugin is left out. Every
  command but `ba2 find` then stops with exit 2, because that plugin could hold the winner of any record. A rule between
  the two mods in Vortex settles it: deploy, then export again. Or give the folder of the copy you want with
  `--extra-data`. The mod that the export names for a plugin settles nothing: it is the first enabled mod with that file.
- `conflict`, `patch`, `find`, `cell`, `lines`, `scenes`, `overrides` and `ba2 find` take these options.
- **Limits:** Vortex's own database isn't read, only the export, the staging folder and the deployment record in Data.
  The export is as old as the day you made it: export again after a change. When another profile is deployed, its files
  in Data still count as there; with the modlist, a load-order problem says so. Nothing is written to Vortex's
  folders or to Data. With `--vortex-modlist`, an `--out` inside the staging folder is refused. With the load order alone
  it isn't, because the run doesn't look for that folder, so name another one yourself.

**Time and memory:** on the author's PC, 148 plugins (about 2,650 records changed by mods, including city cells and
navmeshes) took about 2 minutes and 8.4 to 8.8 GB at its peak; a small load order takes seconds. Large numbers of changed cells,
placed objects and navmeshes cost the most. `--max-memory` sets a hard stop.

**Exit codes:** 0 = report written (whatever it found); 2 = couldn't run (bad arguments, a missing folder or file,
since 0.38.1 a load order whose mods aren't in the folders searched, so none was read, a report it couldn't write, or it ran out of memory; the RESULT line says `CANNOT CHECK` and, when it stopped while
reading or comparing, which plugin and record it was on; no report is written); 3 = stopped at `--max-memory`
(`RESULT: STOPPED`). The last line on stdout is
always the RESULT line, for example:

    RESULT: OK, 29 lost-change entries (19 official, 10 mod vs mod), 103 ITMs, 0 load-order problems (report: ...\sf-mod-check-conflict\report.html; 122 s)

Mutagen (the plugin library) prints a stack trace itself when it can't fully read a scene's actions, such as
`System.ArgumentException: Unexpected header type: PAQO`. sf-mod-check sends those lines to stderr, each starting
`mutagen: `, and to the `--log` file, so stdout holds only sf-mod-check's own lines. It doesn't count or report them
as findings yet. A script should still read only the exit code and the RESULT line.

**Plugins and records it can't read:** a plugin that can't be opened at all is skipped and listed as a load-order
problem. Running out of memory is never skipped that way: the run stops with `CANNOT CHECK` and writes no report.

A record that Mutagen 0.55.0 can't read (a field written by a newer Creation Kit, or a damaged one) is left out, and
the rest of that plugin's records are still compared (since 0.35.0), so plugins that stopped reading now show their
full findings. Each such record is named under "Records not read in full" (0.36.0; a load-order problem before), and
so is a record Mutagen can read except for some of its fields. The RESULT line counts them apart from the load-order
problems ("N records not read in full"), and in JSON they are `recordsNotRead`, not `loadOrderProblems`. A record left
out isn't compared, in any plugin (the plugins after it would be judged against an earlier version, so a patch that
undoes its change would look like an ITM); the "Tool limits hit" section counts it on that plugin's "not compared"
line. Run `sf-mod-check check` on that plugin to see the record.

Since 0.44.0 `conflict` also names a lost change of a placed actor's links to its pack-in, the fields GNAM, HNAM, and
JNAM. It doesn't compare them as fields. When a mod changes one, and the plugin that loads last doesn't have that change
and doesn't have the mod as a master, "Tool limits hit" names the record, the fields, and the two plugins.

**What it doesn't check:** the scripts' code and assets other than attached scripts, model paths, materials,
textures, the `.mesh` geometry of the mods' own models and the sounds of the mods' own sound banks (face data, which only `release` looks for, voice files, music; see the
`assets` entry under `check`). Fields
that are bookkeeping or that the Creation Kit regenerates are skipped (the report lists them). A patch it suggests is
for your own game: it holds other authors' data, so don't publish it. To see its working for one record, set the
environment variable `SFMODCHECK_DEBUG_RECORD` to that record's FormKey (for example `064F3C:Starfield.esm`).

### Conflict classes (since 0.41.0)

`conflict` says how bad each conflict is. It lists in `conflicts.json` every record that a mod overrides and that two
or more plugins hold. Each record gets one class, and each plugin's copy of it gets one too. The Summary of
`report.md` and `report.html` has a table with the number of records of each class.

A record has the worst class that any of its fields gives it. The classes are in this order, and the worst is last.

| Record class | What it means |
|---|---|
| `only-copy` | Only one plugin has the record (`find` only) |
| `same` | Every copy holds the same values |
| `harmless` | The copies differ only in what does no harm, such as a field that field priorities rate benign or ignore |
| `changed` | A plugin changes it, and no change counts as lost |
| `unclear` | Part of a copy could not be read or compared, and the rest shows no clash |
| `clash` | A plugin's change is lost, because a later plugin has another value |
| `critical-clash` | A change is lost in a field that ranks as critical |

Each copy has a class of its own. The copy that the record starts from is always `original`.

| Copy class | What it means |
|---|---|
| `original` | The copy the record starts from |
| `unchanged` | It changes nothing |
| `harmless` | It changes only what does no harm |
| `replaced` | A later plugin that knew this copy chose another value, so nothing counts as lost |
| `kept` | Its change is in the game, and nothing disagrees with it |
| `unclear` | Part of it could not be read or compared |
| `undoes` | It holds the older value on a field it did not mean to change, and so undoes an earlier plugin's change |
| `clash-wins` | It and an earlier plugin changed the same field, and its value is in the game |
| `clash-loses` | A change it made is lost |

- A record is a `clash` or a `critical-clash` exactly when a lost change counts in it. An accepted clash is still a
  clash.
- With `--no-priorities`, nothing is `harmless` because of a field's rank and nothing is a `critical-clash`.
- `find <record> --versions --json` gives the same two classes on each copy, as `class` and `recordClass`.
- `conflicts.json` has `recordClasses`, the number of records of each class, and `records`. Each entry of `records`
  has `formKey`, `recordType`, `editorID`, `class`, `accepted` and `copies` (in load order, each with `plugin` and
  `class`).
- `patch`, `triage` and `clean` don't use the classes. Their results are the same as in 0.40.0.

**A localized plugin without its string files** (0.43.0). Its texts all read as empty, so `conflict` leaves them out
of the compare and prints one WARNING for the plugin. A copy whose texts aren't known is rated `unclear`, never as
identical to its master. The other fields are compared as before. The RESULT line counts such plugins apart from the
read problems, as in `1 plugin whose texts weren't compared`. Their records were compared.

`patch`, `triage`, and `find --versions` leave those texts out too (`find --versions` can still list one inside a larger value). `patch` counts the plugin in `not fully compared`, and `triage` has the
sentence as a NOTE. `check`'s rule `undoes-official` gives it as a WARNING when a value differs only in such a text.
When `patch` would have to copy such texts, it writes no patch and names the plugin whose texts can't be copied.

    WARNING: ModA.esm: its texts were not compared: it is localized and its string files weren't found. They belong in Strings\ModA_en.STRINGS (and .DLSTRINGS, .ILSTRINGS) next to the plugin, or in its Main BA2

### Conflicts you accept: `--accept-file` (since 0.41.0)

Some lost changes are what you want. `--accept-file` takes them out of the count, and both reports still list them,
marked as accepted. Give the option once for each file. It takes two kinds of file.

    sf-mod-check conflict --accept-file accepted.txt
    sf-mod-check conflict --accept-file "My groups.modgroups"

These files aren't the same as the ones of `release --accept-file`, which reads lines of another form.

**A text file** has one lost change on each line:

    <record>:<losing plugin>:<winning plugin>:<field>[,<field>...]
    00000A:Starfield.esm:ModA.esm:ModB.esm:Value, Weight  # why I accept it

- The reports print a ready-made line for each lost change that counts, under "Lines that accept these lost changes".
  In `report.html` a Copy button copies the lines of one pair of plugins. `report.md` prints the lines of the records it
  lists.
- `#` starts a comment, at the start of a line or after the fields. Blank lines are skipped. Letter case doesn't matter.
- A field that you don't name still counts. So when an update of a mod loses one more field, that field is counted.

**A file whose name ends in `.modgroups`** is read as groups of plugins that somebody checked together. `[Name]` starts
a group. Each line below it is one plugin, in load order: signs, the file name, and optionally `:` and one or more CRC32
checksums of 8 hex digits, with commas between them. A line that starts with `;` is a comment.

| Sign | Meaning |
|---|---|
| none | It must be in the load order. It hides copies of the plugins above it, and its own copy may be hidden |
| `@` | Its copies may be hidden, and it hides nothing |
| `#` | It hides others and is never hidden |
| `-` | It must be there, and does neither |
| `+` | It may be missing |
| `!` | It must not be in the load order (with checksums, not in one of those versions) |
| `{` | Its place among the lines beside it that also have `{` isn't checked |
| `}` | Its place isn't checked at all |

- A plugin hides an earlier plugin's copy of a record only when it holds that record itself. The copy that the record
  starts from and the copy that wins are never hidden.
- A group accepts a lost change **only when the plugin that loses and the plugin that wins are both in the group, the
  winner below the loser.** The
  screen, both reports and `conflicts.json` say how many changes each group hides.
- When a plugin that isn't in the group wins, such as a mod you installed later, the change still counts. One line says
  so and names that plugin. Look at the conflict, and then add the plugin to the group.
- **A group can hide a clash that nobody solved.** This happens with a plugin in the middle of a group that has no
  sign. Give a plugin that solves nothing the sign `@`.
- A group whose checksum no longer fits, or whose order or plugins don't fit your load order, is left out with a
  WARNING that says why.

**What you see.** With `--accept-file`, the RESULT line gets a part after the lost changes, for example:

    , 1 accepted entry shown apart
    , 4 accepted entries shown apart (4 of them hidden by a group)
    , 5 accepted entries shown apart (2 of them hidden by a group; 1 WARNING about --accept-file)

A line or group that does nothing gets a WARNING, which doesn't change the exit code, for example:

    WARNING: old.txt line 1 matched no lost change: 00000A:Starfield.esm:ModB.esm:ModA.esm:Value. Compare the record, the two plugins and the field with the report, or remove it from the line.
    WARNING: group "G" (g.modgroups line 1) hides no lost change

`conflicts.json` then also has `accepted`, entries shaped like `lost` with an `acceptedBy` on each, and `acceptFiles`
with the files' full paths, the warnings and what each group hides. The log (`--log`) names each accepted entry, group
and warning. A file that isn't there, or a line that can't be read, ends the run with exit code 2 before anything is
compared, and the message names the file and the line.

**`patch` doesn't read these files.** It brings back forwardable changes that you accepted, and it merges most lists
that both plugins changed, accepted ones too. Where the report advises a patch, it says:

> sf-mod-check patch doesn't read --accept-file: it also brings back forwardable changes you accepted, and it merges most lists that both plugins changed, accepted ones too. To keep an accepted change out of the patch, put \<FormKey\>=leave-alone in a file for patch --choices: that leaves out the whole record, while an accept line can name single fields.

[The choices file](#the-choices-file---choices-since-0410) shows such a line. When you run `conflict` to check a patch, give
the same `--accept-file` options again.

## Build a conflict patch: `sf-mod-check patch`

You added two new mods and `conflict` says one undoes part of the other. `patch` builds the fix: one small light
plugin that loads last and brings the lost changes back. You don't need xEdit or an AI assistant.

**First command** (Steam, with the game's own load order; the two mods are the ones you just added):

    sf-mod-check patch --only NewModA.esm,NewModB.esm

Then read `sf-mod-check-patch\patch-report.md`, install `sf-mod-check-patch\ConflictPatch.esm` with your mod manager
like any other mod, and put it at the end of the load order. Leave out `--only` to patch every conflict in the load
order at once.

**Example** (a real run on a 158-plugin load order; mod names changed):

    > sf-mod-check patch --only NewModA.esm,NewModB.esm
    sf-mod-check 0.9.0 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    Loaded 158 plugins (0 load-order problems) in 0 s
    25 records overridden by mods
    RESULT: OK, patch sf-mod-check-patch\ConflictPatch.esm: 13 records, 25 fields forwarded, 0 picks used,
    18 shared lists merged, 0 choices kept the winner's value, 0 records not built, 11 masters
    (report: sf-mod-check-patch\patch-report.md; 38 s)

The report lists each patched record and what came from where, for example:

    - AffinityEvent COM_Event_Action_Steal [00E39C:Starfield.esm]
      - RequiredFaction from NewModA.esm: changes required faction from CurrentFollowerFaction (faction)
        to NewModA_CommentsFaction (faction)
      - ActorReactions from NewModB.esm: merged entry by entry with NewModA.esm's list (both changed it):
        adds 1 entry (first: an entry (actor NewModB_Companion) to companion reactions)

How it builds each record:

1. It starts from the record as the game uses it today: each field from the last plugin that has it (a Starfield
   partial form only carries the fields it changes, so the others come from the plugins before it). Since 0.38.0 a
   script property value in a partial quest is left out, because it counts as not used by the game
   ([Traps](#traps-wrong-answers-with-no-error)). For each partial copy of a quest in the patch, the report's Notes name up to five
   such values with what the game has without the patch, then the number of the others.
2. It copies each **Forwardable** field forward from the plugin that lost it. The winner didn't change that field, so
   nothing the winner meant is undone.
   - **Lists** (keywords, a location's references, a companion's reactions) are merged entry by entry instead. Each
     plugin's own additions are added and its own removals removed, measured against the version that plugin was
     built on, so two mods that both add entries keep both.
   - **A list both plugins changed** is merged the same way rather than treated as a choice. Where both changed one
     entry (one companion's reaction), the later plugin's version stays. A location's base-game lists are kept as
     the base game and its DLCs have them.
3. For each other **Choice** field (both plugins changed it) it keeps the winner's value, as the game does now. The report
   prints a ready-made `--pick` line for each one. Run the command again with the lines you want, for example
   `--pick 0012AB:Starfield.esm:Value=NewModB.esm` (one field) or `--pick 0012AB:Starfield.esm=NewModB.esm` (every Choice
   field of that record).
   - **A field pick works on any field** (since 0.13.0). On a field the patch would forward from another mod, it keeps
     the named plugin's value instead, and the report names the change it drops. On a record the patch wouldn't hold
     at all (the winner already has the other mod's value), it adds the record as the game uses it today, with that
     one field from the named plugin. For example, when a mod fills a worldspace's empty water field and you want the
     game's empty value back, use `--pick 0012AB:Starfield.esm:Water=Starfield.esm`. A whole-record pick still covers
     only Choice fields.
4. A record that would end up the same as today's is left out (no "identical to master" records).
5. It writes the patch, then reads it back and compares every field with the plugin it was copied from. The links that
   Mutagen doesn't know (below) get their numbers before that, so the check covers them too.

A record isn't built either when a partial form holds only part of a field that several subrecords make up (0.36.0): a
model's light layer without its mesh, a map marker's flags without its name, a worldspace's parent without the parent
flags. Taking the field from the partial form would lose the other parts. Since 0.36.1 this includes two
parts that are off or 0 in the earlier copy: a weather's switch that disables every cloud layer, and a package's idle
timer of 0. The report lists the record under "Not built" and names the plugin and the missing parts, and the RESULT
line says `1 record not built (1 because a partial form holds only part of a field)`. Copy the field by hand in the Creation Kit.

A few fields hold links that Mutagen, the library sf-mod-check writes with, doesn't know as links, such as a placed
object's Ship Arrival target (XSAD). Since 0.36.1 `patch` renumbers those for the patch's own masters, with the list in
BuildKit; before, they could point at another mod's record, so build an older patch again. Since 0.38.1 `patch` works out
the record each link means from the plugin it comes from, so two mods may use the same number for different records. A
record is left out, and listed under "Not built" with `it has a link in a field that can't be renumbered: Items, MyMod.esm
(no active plugin has the owner of an item, so the number after it can be a faction's rank or a link)`, when a value the
patch takes has a number that may be a link and nothing says whether it is one. The number behind an item's owner is such a
case when no active plugin has that owner: behind a faction it is a rank, and behind an actor a link. The parentheses give
the reason.

Mutagen can't write some fields at all, such as a spell's MDOB or a load screen's NNAM, and it writes a reflection field
(REFL) of more than 65,535 bytes empty. A patch without that data would undo the mod's value, so since 0.36.1 `patch`
leaves such a record out and names the field and the plugin; before, it wrote the record without the data and said
nothing. Both kinds of record get a line of their own on the screen, and the RESULT line then starts with
`RESULT: INCOMPLETE`:

    NOT KEPT: Spell B_Spell [000801:Base.esm]: field MDOB from Late.esm can't be written

A mod's damaged copy, with a field that runs past the record's end, is refused the same way.
So is a traversal list (XTV2) that Mutagen reads only in part, one with an entry that starts with 16 zero bytes (since
0.37.1): `field XTV2 from <plugin> can't be written`.

Mutagen also changes two values when it writes them: it clears traversal flags 1 and 2 of a placed object or cell (XTV2),
and it turns an object's light layer (XLLD) into 1 when it is anything but 0. Since 0.37.0 the patch holds the mod's own
values. When two mods the record is made from differ only in such a value, `patch` can't tell which one to keep, so it
leaves the record out and names both:

    NOT KEPT: PlacedObject B_Ref [00080B:Base.esm]: XTV2 traversal flags: Early.esm and Late.esm have different values, and patch can't tell which one to keep

The patch still holds every other record, and you can use it. Copy the listed records by hand in the Creation Kit.

A run that leaves out other records you have to do by hand also writes the patch with the rest, and its RESULT line
starts with `RESULT: OK`, because the patch is right as far as it goes. In both cases the line gives their number
(`3 records not built, 2 to do by hand`), and since 0.36.1 the run ends with exit code 2 (it was 0). The report names
each of them. The navmesh info map and a change lost to a BlueprintShips file (below) are "not built" too, but there is
nothing to do for them, so they don't count as "to do by hand" and don't change the exit code.

A run that couldn't compare a plugin in full says so too (0.36.1). That happens when Mutagen can't read a record that
another plugin may change as well, or when a plugin can't be opened or lacks a master. Since 0.43.0 it also happens
when a localized plugin's string files are missing, because its texts aren't compared. A lost change may then be missing
from the patch. The RESULT line says `1 plugin not fully compared`, the report names each such plugin and what wasn't
compared under "Not fully compared", and the run ends with exit code 2. An unreadable record that only its own mod
holds doesn't count, and neither does a line in `Plugins.txt` for a plugin that isn't in the Data folder. A mod's
unreadable copy of another plugin's cell, worldspace, topic or quest counts even when no other mod changes it.

The same holds for a placed actor's links to its pack-in (0.44.0). When a mod changes GNAM, HNAM, or JNAM, and the plugin
that loads last doesn't have that change and doesn't have the mod as a master, `patch` doesn't put the change in the
patch. It counts the mod as not fully compared, names the record under "Not fully compared", and ends with exit code 2.

A changed object or dialogue line isn't built when Mutagen can't read the copy of its cell, worldspace, topic or quest
that the game uses (0.36.0). The patch would need that parent record too, and would undo the plugin's copy of it. The
report lists the object or line under "Not built" and names the plugin. When only some fields of a copy can't be read
(one is cut short, for example), the row names the plugin and the fields too (0.36.1), as Mutagen spells them
(with the corrected names). Copy the
change by hand in the Creation Kit. A `--pick` on any record with a copy Mutagen can't read isn't used either, and its WARNING
names the plugin (0.36.1 for a pick of the whole record).

A record whose change is lost to an official `BlueprintShips-*.esm` file isn't built (0.12.0): the game loads those
files after every plugin, the patch too, so their version would still win. The report lists it under "Not built"
with that reason, and the RESULT line counts it among the records not built. There is nothing to do by hand for it
either. The navmesh info map keeps its own reason even when a BlueprintShips file has its last copy. When a value
the patch copies points at a record a BlueprintShips file defines, the patch gets that file as a master, and the
report's Notes say so: the game still loads that master after the patch, as it does for a mod with such a master.

    sf-mod-check patch [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]] [--data <Data folder>]
                       [--extra-data <folder>] [--out <folder>]
                       [--name <Patch.esm>] [--only <a.esm>[,<b.esm>...]] [--pick <FormKey>[:<Field>]=<plugin>]...
                       [--choices <file>] [--include-official] [--max-memory <GB>] [--quiet] [--verbose] [--log <file>]

- `--plugins`, `--mo2`, `--profile`, `--data`, `--extra-data`, `--max-memory`, `--quiet`, `--verbose`, `--log`: as
  for `conflict`, but `--extra-data` takes a folder only, no archive. With `--mo2`, add the patch to MO2 as a mod of its own: Create empty mod, copy the patch into the new
  mod's folder, enable it, and put the patch at the end of the plugin list (the patch report says so too). `--out` may
  not be the Data folder, the `--extra-data` folder or an MO2 mod or Overwrite folder.
- `--out`: the folder for the patch and its report (default `sf-mod-check-patch` in the current folder). It can't be
  the Data folder or the `--extra-data` folder: install the patch with your mod manager.
- `--name`: the patch's file name (default `ConflictPatch.esm`). A name that ends in an official plugin's name (such
  as `-ShatteredSpace.esm`) or starts with `BlueprintShips-` is refused, because the game drops such names from
  Plugins.txt. If your load order already has a plugin of that name (last time's patch), it is left out while the new
  one is built, and the new one replaces it. Since 0.30.0 that happens only when the plugin is an older patch: its
  author field is `sf-mod-check patch` (every patch has it). Any other mod of that name is
  refused with exit 2 and `RESULT: CANNOT BUILD (--name <name> is another mod in the load order)` (with no `--name`:
  `the patch's default name ConflictPatch.esm is another mod ...`), and nothing is written: pick another `--name` (the
  message suggests one that the load order and the Data folder don't already hold), or, if it is your own patch saved
  again in another program (the Creation Kit can rewrite the author), delete or move that file and run again. A
  plugin of that name whose header can't be read (another program has it open, or the file is damaged) stops the run with exit 2 and
  `RESULT: CANNOT BUILD (the plugin <name> in the load order can't be read)`. Before 0.30.0 such a mod was left out of the conflicts the patch fixes, and the
  patch was written under its name in `--out`, with only a note on stderr.
  Since 0.41.0 the same holds for a plugin of the patch's name that is only in the `--out` folder. `patch` replaces or
  removes it only when it is an older patch. Otherwise the run stops with exit code 2 and leaves the file as it is, with
  `RESULT: CANNOT BUILD (the plugin <name> in the --out folder isn't a patch made by sf-mod-check)`, or
  `... can't be read)`. Give another folder with `--out` or another name with `--name`.
- `--only`: patch only the conflicts that involve these plugins (file names, separated by commas; give it more than
  once if you like). It is also faster: only the records those plugins change are compared.
- `--pick`: see step 3. A pick that matches nothing gets a WARNING. For a field pick, the WARNING says why: the
  record type has no such field, the plugin named doesn't hold the record (or its partial copy doesn't set that
  field), no mod overrides the record, the record isn't built (with the reason, such as a copy of it that Mutagen
  can't read). Two picks that name different plugins for the same field or the same record stop the run (exit 2). Field
  picks on one navmesh's mesh that name two
  plugins stop the run (exit 2): see Navmeshes below.
- `--choices <file>` (0.41.0): your choices from a text file, so that every later run uses them again (see
  [The choices file](#the-choices-file---choices-since-0410) below).
- `--include-official`: also bring back changes that one official plugin (the base game, a DLC or a Creation from
  Bethesda) loses to another, for example a reference one Trackers Alliance mission adds to a location and a later
  one drops. Off by default, because `conflict` doesn't list such losses either: the game ships that way, and they
  may be meant. It also compares the records only official plugins change, so the run takes a little longer. It
  can't be combined with `--only`. The report says when a patch was made with it.

**What it writes** (all in the `--out` folder): the patch; `patch-decisions.json` (0.41.0, see below); `patch-report.md` (each record and field it forwarded and
from which plugin, the Choice fields with their `--pick` lines, the records it didn't build, and the next steps; a
list both plugins changed is listed under Choices too, as "merged entry by entry", with no `--pick` line, though
`--pick <FormKey>:<Field>=<plugin>` still takes that plugin's whole list if you prefer it); and
`Plugins-with-patch.txt`, your load order with the patch at the end; and `patch-sources.json`, a record of what the
patch was built from (the load order by file name, each master's size, date and SHA-256, and for each patched record
the plugins whose copies it used, each with a short hash of that copy, so a later check can tell whether a mod update
really changed a patched record; saving a plugin again without changes keeps its hashes). When there is nothing to
patch, an older patch, its `Plugins-with-patch.txt` and its `patch-sources.json` are removed. While it writes, `patch`
keeps its files in a `patch-tmp-` folder there. A run that was stopped leaves that folder behind, and the next run with
the same `--out` that gets as far as writing removes it (since 0.37.0). To check the patch before installing it:

    sf-mod-check conflict --plugins sf-mod-check-patch\Plugins-with-patch.txt --extra-data sf-mod-check-patch
    sf-mod-check check sf-mod-check-patch\ConflictPatch.esm

This works when the mods are in Data, also for a patch made with `--vortex-loadorder` alone. For a patch made with
`--vortex-modlist` or `--mo2` it doesn't, because these commands don't look in your mod manager's folders: install the
patch, enable it at the end of the load order, and run `conflict` again with the same options, the `--accept-file` ones too (with Vortex, on a new
export). `patch-report.md` gives that command.

That `conflict` run still lists the records the patch didn't build, any Choice that kept the winner's value, and
lost changes that `conflict` already calls harmless ("probably has no visible effect": a change that only reorders a
list, changes letter case or touches undocumented fields), which the patch leaves alone.

### The choices file: `--choices` (since 0.41.0)

Put your choices in one text file and give it with `--choices`. Every later run uses them again, without long `--pick`
lines. A line has the form that `--pick` takes, and one more form leaves a record out of the patch.

    # my choices for this load order
    0012AB:Starfield.esm:Value=ModA.esm        # one field
    0012AC:Starfield.esm=ModB.esm              # every Choice field of the record
    0012AD:Starfield.esm=leave-alone           # not in the patch

    sf-mod-check patch --choices choices.txt

- The FormKey is six hex digits, a colon, and the name of the plugin that the record comes from. Letter case doesn't
  matter, and spaces around `=` are fine.
- Blank lines and lines that start with `#` are skipped. After a choice, a space and `#` start a comment.
- The option is given once, so put every choice in one file. A line for a field ranks above a line for its whole
  record.
- `--pick` wins over the file, also over a record's `leave-alone`. Each line that loses this way gets a note.
- A line that matches nothing gets a WARNING, and the exit code doesn't change. This includes a line that names a
  plugin that isn't active any more.
- A line for a whole record that takes nothing, because choices for its fields rank above it, gets a WARNING that names
  them, as in `decides Value, and a choice for a field ranks above one for the whole record`.
- A line of another form, two lines that decide the same thing, and `leave-alone` beside another line for its record
  stop the run with exit code 2, and nothing is written. So does a file that can't be read, and a file that is one of
  the run's own output files. The RESULT line starts with `RESULT: CANNOT BUILD`.
- `--log` can't name the choices file.
- `patch check` doesn't read the file. When it says to rebuild, run `patch` again with the same `--choices`.

A record that you leave alone is listed under "Left alone" in the report, with the changes that stay lost. The RESULT
line adds `, 1 record left alone` or `, <n> records left alone`. Such a record is never one "to do by hand", and it
doesn't change the exit code.

With nothing to patch, the report gives each reason that the run has, for example:

    Nothing to patch: no lost change could be brought back by a patch built here.
    Nothing to patch: your choices file leaves out the 2 records under Left alone, and this run brings back no other change.
    Nothing to patch: your choices keep the values the game uses today, and this run brings back no other change.

Leaving a record alone covers that record only. A placed object and its cell are two records. When a left-alone record
is needed as the parent of a patched one, it still goes into the patch unchanged, as the game uses it today.

### The decisions as data: `patch-decisions.json` (since 0.41.0)

`patch` writes `patch-decisions.json` in the `--out` folder whenever it writes `patch-report.md`. For each record and
field, it holds every plugin's value, the value the patch took, why, and a ready-made line for the choices file. A
program can show them to you.

- **The file** has `schema` (1), `tool`, `made`, `patch`, `includeOfficial`, `masters`, `counts`, `choicesFile` and
  `choicesNotUsed`. The numbers in `counts` are those of the RESULT line and the report.
- **`records`** has `formKey`, `recordType`, `editorID`, `inPatch`, `parentOnly`, `leaveAloneLine` and `fields`.
- **Each field** has `field`, `decision`, `choice`, `why`, `patchValue`, `takenFrom`, `choices` and `values`. Each value
  has `plugin`, `value`, `sameAsPatch` and `choicesLine`.
- **Other lists** are `leftAlone`, `notBuilt`, `notCompared`, `loadOrderProblems` and `notes`.

| `decision` | What it means |
|---|---|
| `forwarded` | A lost change is brought back |
| `merged` | The plugins' lists, or a quest's scripts, are merged entry by entry |
| `winner-kept` | Two plugins changed it, and the value the game uses today stays |
| `picked` | A `--pick` or a line of the choices file decided |
| `today` | This run brings back no change in this field, so the value the game uses today stays |
| `taken-along` | It isn't today's value, though no lost change was brought back in it: a rule gave it (a location's base game list), and `why` names the rule and the plugin |

`today` doesn't say that no change is lost in the field. With `--only`, for example, another plugin's lost change isn't
looked at.

`value` and `patchValue` are text to read, not data to write back. Each holds at most 600 characters, and a list shows
its first 20 entries.

**Cells and worldspaces** (since 0.13.0) are patched like other records, but only the record itself: a cell goes in
without its placed objects and navmeshes, and a worldspace without its cells. An exterior cell can only sit inside its
worldspace, so when the patch has no reason of its own to hold that worldspace, it goes in as the game uses it today,
with no field changed, and the report says so. A patched worldspace never carries its large-reference table (RNAM) or
cell offsets (OFST, CLSZ): they index the objects and cells of the plugin that holds them, Creation Kit overrides don't
carry them either, and a stray RNAM table in a winning worldspace has crashed the game on landing. A cell's traversals
are one value: the patch takes them whole from one plugin, never entry by entry.

**Placed objects** (since 0.13.0; REFR, ACHR and the other placed types) are patched like other records too. Each one
goes into the cell, and the cell's persistent or temporary list, where the last plugin holding it has it. A placed
object can only sit inside its cell, so when the patch has no reason of its own to hold that cell, the cell goes in as
the game uses it today, with no field changed and none of its other objects, and the report says so (an exterior
cell then brings its worldspace by the rule above).

**Navmeshes** (since 0.13.0) go into their cell the same way, with the cell as the game uses it today when the patch
has no reason of its own to hold it. A navmesh's mesh (its geometry, its NNAM data and its pre-cut entries) describes
one mesh as the Creation Kit finalized it, so the patch takes all three from one plugin, never field by field or entry
by entry. When one plugin changed one part and another plugin's copy differs in another part, a mix would be a mesh
nobody made: the patch keeps today's mesh and the report lists it under choices. The `--pick` rules for a mesh are
kept simple:

- A field `--pick` on any mesh field (`NavmeshGeometry`, `NNAM` or `PreCutMapEntries`) takes that plugin's whole
  mesh, and the report's one row says so: every other plugin's change to the mesh is dropped. A pick that names
  today's mesh and drops no change counts as used but adds no row. The plugin's copy must hold the whole mesh: a
  partial copy that lacks a part gets a "was not used" warning.
- Field picks on one navmesh's mesh that name two different plugins stop the run with exit 2 and an error naming
  both picks. Keep the one for the plugin whose mesh you want.
- A whole-record `--pick` takes the whole mesh only when the mesh is one of its Choice fields (the winner and another
  plugin both changed a mesh field) and no field pick names the mesh. Otherwise it leaves the mesh alone, as it
  leaves every forwarded field alone; if it takes nothing else, its warning says so and gives the field pick to use.
- A field pick on the mesh ranks above a whole-record pick, as on every other field. A whole-record pick left with
  nothing to take gets a "was not used" warning that says so.

**Quests and dialogue** (since 0.19.0) are merged more finely than other records:

- A quest's **stages and objectives** merge by their Index, and its **aliases** by alias ID. Each plugin's own new,
  changed and removed entries are kept. When two plugins both changed one stage or objective, its fields merge one
  level down (its log entries and targets merge entry by entry, but when both edited or removed the same log entry
  or target, the winner's whole list is kept and listed under Choices; since 0.22.0, when one plugin removed entries
  and the other changed the same list, the merge stays as it was and the report adds one NOTE line naming the list
  and both plugins, because an edited entry and a removed entry look the same, so check that quest in the game); when both changed one alias, added the same key, or
  made an alias of another kind, the winner's entry is kept and the report lists it under Choices. Before 0.19.0 these
  lists were merged as plain lists, which could write two stages with one Index; that is fixed.
- A quest's **condition lists**, a dialogue line's conditions, its responses and its script data are each one value:
  taken whole from one plugin, never entry by entry.
- A quest's **script data** merges by script name and property name. Its stage fragments merge by stage only when both
  plugins use one fragment script and that script (read from loose files, then the archives, last-loaded plugin
  first) has a function for every fragment kept; otherwise the winner's whole script data is kept with a Choice row
  that says why.
- **Dialogue topics and dialogue lines** (DIAL and INFO) are built. A line goes into its topic and a topic into its
  quest; when the patch has no reason of its own to hold that topic or quest, it goes in as the game uses it today,
  with no field changed and none of its other topics or lines, and the report's Notes say so. A topic's list of lines
  merges by line, and a line one plugin added goes right after the line before it in that plugin's list. A line in two
  topics, a topic in two quests, or a line or topic whose parent no plugin holds is not built, and the report says why.
- After a quest is built, an objective target or fragment alias that names an alias the merged quest no longer has
  (because another plugin removed or replaced it) gets a Notes line telling you to check it in the Creation Kit.

**What it doesn't build yet:** scenes and dialogue branches (SCEN and DLBR), so the report lists them
instead ("scenes and dialogue branches are not built by this version: sf-mod-check can't merge their fields yet, so
make that change in the Creation Kit"). The navmesh info map (NAVI) is never patched: each plugin's copy lists only its own navmeshes, so a merged copy would
hide entries.

**Rebuild it when your mods change.** The patch lists every plugin it took values from as a master. After you add,
remove or update one of them, run the same command again (the old patch is replaced). `patch check` (below) tells you
when that is needed.

### Is the patch still up to date? `sf-mod-check patch check`

Since 0.15.0, `patch check` reads the `patch-sources.json` beside a patch and compares it with your load order as it
is now. It reads files only and changes nothing.

    sf-mod-check patch check sf-mod-check-patch\ConflictPatch.esm --plugins "%LOCALAPPDATA%\Starfield\Plugins.txt"

**Example** (made-up mods: NewModA.esm was updated and changed a record the patch holds, and NewModC.esm was added):

    > sf-mod-check patch check sf-mod-check-patch\ConflictPatch.esm
    sf-mod-check 0.15.1 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    Loaded 160 plugins (0 load-order problems) in 1 s
    REVIEW [updated] master NewModA.esm changed since the build (size 48211 -> 48390) and changed 1 record ConflictPatch.esm holds (00E39C:Starfield.esm): rebuild ConflictPatch.esm.
    REVIEW [new-editor] new plugin NewModC.esm changes 2 records ConflictPatch.esm holds (00E39C:Starfield.esm, 0012AB:Starfield.esm): rebuild ConflictPatch.esm to include it.
    RESULT: REBUILD (2 reasons)

    sf-mod-check patch check <patch.esm> [--manifest <patch-sources.json>] [--plugins <Plugins.txt>] [--data <Data folder>]
                             [--extra-data <folder>] [--json <file>] [--quiet] [--verbose] [--log <file>]

- `--plugins`, `--data`, `--extra-data`: the load order to check against, as for `patch`. Before you install the
  patch, use `--plugins sf-mod-check-patch\Plugins-with-patch.txt --extra-data sf-mod-check-patch` (only when the mods
  are in Data: `patch check` doesn't read Vortex's staging folder or an MO2 profile).
- `--manifest`: the `patch-sources.json` to read (default: the one beside the patch).
- `--json <file>`: also writes the findings as JSON: `patch`, `state` (`up to date`, `rebuild`, `not active` or
  `cannot check`), `result` (the RESULT line), and `findings`, each with `level`, `rule`, `plugin`, `text` and
  `records` (every FormKey, where the text shows up to 5). Since 0.28.1 it refuses a mod file's name (such as `.esm` or `.ba2`), a file
  stream and a folder (exit 2), so a typo can't overwrite a mod. Since 0.29.0 it also refuses the patch's own
  `patch-sources.json` (or the `--manifest` file), the load order's `Plugins.txt` and the `--log` file, follows links and
  checks an existing file's first bytes; a refusal's RESULT line gives the reason.

What it reports (each line names the plugin and what to do):

- PROBLEM `[removed]`: a master of the patch isn't in the Data folder, isn't active, or can't be loaded. The patch
  won't load without it: rebuild.
- REVIEW `[moved]`: a master now loads after the patch (the game won't load a plugin before its master), or a plugin
  that loaded before the patch when it was built now loads after it and changes a record the patch holds. Move the
  patch last, or rebuild. Official `BlueprintShips-*.esm` files always load last and are never "moved".
- REVIEW `[updated]`: a master's file changed (size or SHA-256) and its copy of at least one patched record changed
  too: rebuild. NOTE `[updated]` when the file changed but none of the patched records did. The record hashes in
  `patch-sources.json` tell the two apart, with no old copy of the mod needed.
- REVIEW `[new-editor]`: an active plugin that isn't a master of the patch now changes a record the patch holds (a new
  mod, or an update to one that didn't touch it before): rebuild to include it.
- REVIEW `[duplicate]`: another spelling of the patch's name (differing only in spaces or letter case, another build of
  it) is active too: keep only one.
- REVIEW `[old-version]` (since 0.36.1): the patch was made with a version before 0.36.1, which can write links that
  point at the wrong mod's record: rebuild.
- REVIEW `[patch-changed]`: the patch file in the load order isn't the build the manifest describes, so the other
  findings judge the manifest's build: make the patch again with `patch`.
- NOTE `[patch-off]`: the patch isn't in the load order, so nothing else is checked.

The last line is `RESULT: UP TO DATE`, `RESULT: REBUILD (n reasons)` (the PROBLEM and REVIEW lines),
`RESULT: NOT CHECKED (...)` (the patch isn't in the load order, so nothing was checked) or
`RESULT: CANNOT CHECK (...)`. **Exit codes:** 0 = up to date (NOTE lines only), 1 =
something to rebuild or review, 2 = nothing was checked (the patch isn't active; before 0.29.0 this was exit 0) or couldn't check (no `patch-sources.json`, a schema this version doesn't know, a
patch or load order that can't be read, since 0.38.1 a load order whose mods aren't in the folders searched, a bad argument). `--help` prints the usage and exits 0.

**For your own game only:** the patch holds other authors' data, so don't publish it.

**Exit codes of `patch`:** 0 = patch written (or nothing to patch: the RESULT line says so and no plugin is written); 1 =
reading the new patch back found a difference, so no patch was written and an old one is unchanged (0.37.0 and older
wrote it: don't use that one): report it with a `--log` file; 2 = it
left out records you have to do by hand, or couldn't compare every plugin in full (since 0.36.1; the line starts with
`RESULT: OK`, or with `RESULT: INCOMPLETE` when a record would have lost a field or held a wrong link, and says
`<n> to do by hand` or `<n> plugins not fully compared`, and the patch, if there was anything to
patch, holds the rest), or it couldn't run (`RESULT: CANNOT BUILD`, no patch
written; since 0.38.1 also for a load order whose mods aren't in the folders searched, so none was read); 3 = stopped at `--max-memory` (`RESULT: STOPPED`). In a script, tell the two kinds of 2 apart by the start
of the RESULT line. Since 0.38.1 that line also counts the load-order problems, such as a listed mod that wasn't found,
and `patch-report.md` lists them: the patch is built without such a mod. It is always the last line on stdout, for example:

    RESULT: OK, patch C:\Mods\sf-mod-check-patch\ConflictPatch.esm: 3 records, 5 fields forwarded, 0 picks used, 1 shared lists merged, 1 choice kept the winner's value, 2 records not built, 6 masters (report: ...\patch-report.md; 9 s)

## Check a release zip: `sf-mod-check release`

Run it on the zip you are about to upload to Nexus, Bethesda Creations or a friend. It unpacks the zip into a temp
folder (always removed afterwards) and says OK or FAIL for what would break the mod for a player: a plugin name the
game drops, an archive the game never loads, a script or file the mod needs that isn't in the zip, sound files packed
so the game plays them silent, and everything `check` finds in each plugin.

    sf-mod-check release MyMod-1.0.0.zip

    sf-mod-check release <zip|folder|ba2|plugin>... [--data <Data folder>] [--masters-dir <folder>]...
                                [--master-archive <ba2>]... [--dmmdeps <exe>]
                                [--papyrus <exe> --ck-sources <ContentResources.zip>]
                                [--psc <folder>]... [--psc-import <folder>]...
                                [--profile basic|house|creations] [--creations-master <plugin>]... [--size-total]
                                [--tested <zip|ba2>]... [--stage <folder>]
                                [--accept <rule>:<plugin>:<detail>]... [--accept-file <file>]...
                                [--editorid-prefix <prefix> [--editorid-exceptions <file>]]
                                [--moved-since <older build> [--moved-as-problem]]
                                [--quiet] [--verbose] [--log <file>]

- `<zip>`: the release zip. Give an add-on's zip together with its main mod's zip, so the add-on's plugin finds
  the main plugin and its scripts.
- `<folder>`, `<ba2>`, `<plugin>` (0.15.0): to check a build before you zip it, give its stage folder (laid out like
  Data), or its `.ba2` and plugin files, instead of a zip. A folder is read where it is, and nothing is written into
  it. The loose `.ba2` and plugin files of one run are checked together as one package named `loose files`, so an
  archive and its plugin find each other wherever they sit; two loose files of the same name stop the check (exit 2).
  The zip-only rules (`one-plugin`, `root-md`) skip a folder or the loose files, and one NOTE (rule `not-a-zip`) says
  so; everything else runs as for a zip. You can mix zips, folders and loose files in one run.
- `--data`, `--masters-dir`: as for `check`. Masters and archives of mods the zip builds on go in a `--masters-dir`
  folder.
- `--master-archive <ba2>`: the archive of the mod your plugin patches. Scripts, models, materials, textures and
  sounds in it count as present
  (a patch that overrides another mod's records keeps that mod's fragment scripts there). Can be given more than once.
- `--dmmdeps <exe>`: also run DMMDeps (`dmmdeps-fat.exe`, from ZeeOgre's DevModManager) to find files the plugin uses
  that the zip lacks. sf-mod-check runs only the reviewed v0.4.5 build and refuses any other, by its SHA-256
  (`41fced21f9a22254e8a724e5444ed4c136450202a1e31f82d91b97095086681b`). DMMDeps has gaps (a face for another
  plugin's NPC, some models), so what it can't see is a REVIEW line and never "not needed". Without it,
  one NOTE says that only sf-mod-check's own check of the files the plugins need ran (scripts, models, the `.mesh`
  geometry of the mod's own models, materials, textures, NPC face data and the sounds of the mod's own sound banks;
  the voice files are checked on their own, rule `voice-missing`). DMMDeps runs on a copy in the temp folder and takes a
  minute or more on big mods (15 minutes at most).
- `--papyrus <exe>` with `--ck-sources <ContentResources.zip>`: lint the `.psc` sources a zip ships under
  `Scripts\Source`, with papyrus-tools v0.16.3 (SHA-256 `954ec6d7559713c8cdf6aaaf20bde5d9feedf52a6404a90cfca5b2107559c4fa`)
  and the vanilla sources from the Creation Kit's `Tools\ContentResources.zip`. Every finding is a WARNING. Without
  the vanilla sources the lint is skipped with a WARNING (it would only report noise).
- `--psc <folder>` (0.15.0): a script source folder to lint instead of the zips' `Scripts\Source`, so a release that
  ships no sources can still be linted. Give the folder above the namespace folders (the one that holds `MyMod\` for
  `MyMod:Quest`). A finding's path is shown relative to this folder. Can be given more than once.
- `--psc-import <folder>` (0.15.0): sources of another mod your scripts extend or call, added to the lint's imports
  after the vanilla sources, so its names are known. Can be given more than once.
- Both need `--papyrus` and `--ck-sources`; without them one NOTE says the folders were not used. A `--psc` or
  `--psc-import` folder that doesn't exist stops the check (exit 2) and names the option and the path.
- `--profile basic` (default): only what breaks the mod in the game makes it FAIL. `--profile house`: also fails on
  packaging rules (below), which `basic` only shows as WARNING lines.
- `--profile creations` (0.10.0): the `basic` rules plus Bethesda Creations' rules for PC, Xbox and PlayStation (the
  `creations-` rules below). Use it before you upload a Creation. Packaging rules stay WARNING lines, as in `basic`.
- `--creations-master <plugin>`: with `--profile creations`, a master by another author that you have seen on
  Creations for every platform your Creation targets. It is then allowed for this run. Can be given more than once.
- `--size-total` (0.15.0): with `--profile creations`, count every input of the run as one Creation for the 2 GB
  rule, for a Creation you check in parts (a stage folder and its archives, say):
  `sf-mod-check release C:\Build\MyMod\Data "C:\Build\MyMod - Textures.ba2" --profile creations --size-total`.
  Without it each input is its own Creation. Without `--profile creations` it is a bad argument (exit 2).
- The Creations check runs on `creations-out` (0.16.0 note): a mod built with sf-mod-build and `"xbox": true` writes the set you upload (the plugin, the PC archive and its `_xbox.ba2` twin) into a folder named `creations-out`. Check that folder, `sf-mod-check release creations-out --profile creations`, not the PC test zip, which has no Xbox archive.
- `--tested <zip|ba2>` (0.15.0): the zip, or one of the `.ba2` archives, of the build you tested in the game. Each
  compiled script of the release (loose or in its archives) is compared with the tested build's copy by meaning, not
  by bytes: two builds of the same source never match byte for byte, so the comparison leaves out what changes on
  every build (the string table's order, the order of variables, properties, functions and locals, the names of
  temporary variables, the compile time, and the user and machine that built it) and keeps the code itself. Each
  plugin is compared byte for byte with the tested plugin of the same file name (a `.ba2` alone has no plugin, so
  plugins are compared only when a zip is given). A difference is a REVIEW line, since it is expected only where you
  changed something after the test. Can be given more than once (a zip and its archives, or several archives).
  Since 0.36.1 the Xbox and PlayStation archives in the zips don't count, because the PC game doesn't load them: a
  script that is now only in `MyMod - Main_xbox.ba2` is `missing now`, and the line names that archive.
- `--stage <folder>` (0.15.0): the folder the release was built from, laid out like Data, or with a `Data` folder
  at its top (0.36.0). Every file in it must be in
  one of the release's archives or shipped loose in the zip; one that isn't is a PROBLEM, since the game won't see it.
  Archives, `.achlist` files, DMMDeps output (`*_deps.csv`, `*_deps.json`), plugins and `Scripts\Source` are left
  out, since they never go in an archive. A file in an archive that isn't staged is a REVIEW line (an archive left
  over from an older build?). A release with no archive gets one NOTE that this check was skipped. Since 0.36.1 a
  staged file that only an Xbox or PlayStation archive holds is a PROBLEM too, and the line names that archive.
- `--accept <rule>:<plugin>:<detail>` (0.15.2): accept one known finding, for a plugin you ship with a known gap in
  someone else's work (a script their plugin names that ships nowhere, say):
  `sf-mod-check release MyPatch-1.0.0.zip --accept script-missing:OtherMod.esm:OtherMod:Toggle`. The rule is one
  of `script-missing`, `model-missing`, `mesh-missing`, `texture-missing`, `material-missing`, `sound-missing`,
  `face-missing`, `sound-event-missing` and `sound-bank-manifest-missing`; the plugin is the plugin's file name; the detail is the script's name for `script-missing` (a
  name with a namespace keeps its colon, as above), the event's GUID in braces for `sound-event-missing` and the missing file's path for the others (as the finding
  prints it, either slash). Case doesn't matter. Wildcards (`*`, `?`) aren't allowed. The finding still prints, as
  an `ACCEPTED` line that names the entry, and no longer counts toward FAIL or the exit code. An entry that matches
  nothing is a WARNING (rule `accept`), so a stale entry shows. A malformed entry stops the check (exit 2) and says
  what is wrong with it. Can be given more than once. A finding from DMMDeps (`dmmdeps`) or any other rule can't be
  accepted.
- `--accept-file <file>` (0.15.2): the same entries from a text file, one per line. A `#` starts a comment that runs
  to the end of the line, and blank lines are skipped, so an entry whose detail holds a `#` can't go in the file:
  give that one with `--accept` (an entry cut at its `#` matches nothing and gets a `WARNING [accept]`). An
  `ACCEPTED` line names the file and the line. Can be given more than once, and mixed with `--accept`.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`. With `--verbose` the log names each script compared and,
  for a script that differs, the first line of the listing where the two builds differ.

Output is PROBLEM lines (fail), REVIEW lines (look at them), WARNING and NOTE lines, each with its rule in brackets,
then `ACCEPTED` lines (with `--accept`) and `RESULT: OK|FAIL (n problems, n to review, n warnings)` (with
`, n accepted` added when an entry accepted a finding), or `RESULT: CANNOT CHECK (...)` when it can't check
(exit 2). Exit codes: 0 OK, 1 FAIL, 2 can't check (bad arguments such as a malformed `--accept` entry or a missing
`--accept-file`, a zip, input folder, `--tested` file or `--stage`
folder that sits inside the game folder, two loose inputs of the same name, a zip that can't be unpacked, a missing file or folder such as a `--psc` folder, or an error that stops the
check). It never writes into the zip, an input folder, the game folder or the
Data folder.

**Example** (a made-up mod). `MyMod-0.1.0.zip` holds `MyMod.esm`, `MyMod - Main.ba2`, a second archive named
`MyMod_Extra.ba2` and a loose texture `textures\mymod\café.dds`:

    > sf-mod-check release MyMod-0.1.0.zip
    sf-mod-check 0.15.1 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check
    sf-mod-check 0.15.1 release (basic profile): MyMod-0.1.0.zip (4 files, 1 plugin, 2 archives)
    PROBLEM  [archive-name] MyMod-0.1.0.zip: archive MyMod_Extra.ba2: its name has no " - " part, so the game never loads it. The game loads an archive only when it is named "<plugin> - <part>.ba2" (with spaces around the dash) beside a plugin of that name, or when an INI lists it; rename it, for example MyMod - Main.ba2 for MyMod.esm
    WARNING  [file-name] MyMod-0.1.0.zip: textures\mymod\café.dds has a character outside plain ASCII (letters with accents, other scripts, symbols); archive tools and the game may not find it. Rename it with plain letters, digits and - _ .
    NOTE     [dmmdeps] DMMDeps wasn't given (--dmmdeps), so only sf-mod-check's own check of the files the plugins need ran: attached scripts, models, the .mesh geometry of the mod's own models, materials, textures, NPC face data and the sounds of the mod's own sound banks (the voice files are checked by voice-missing).
    NOTE     [plugin-check] MyMod.esm: OK, 0 errors, 0 warnings (full master, 0 masters, 0 records, 0 overrides (0 ITM), 0 links)
    NOTE     [mutagen-gap] MyMod.esm: 0 own records, 0 overrides, 0 compared with their master's copy
    RESULT: FAIL (1 problems, 0 to review, 1 warnings)

The exit code is 1: the game would never load `MyMod_Extra.ba2`. Renaming it `MyMod - Main01.ba2` fixes the PROBLEM
(beside `MyMod - Main.ba2`, the game also loads `MyMod - Main01.ba2` to `MyMod - Main99.ba2` without gaps, and
`MyMod - Textures.ba2` and `MyMod - Textures01.ba2` onward the same way, and a voice archive for each language
such as `MyMod - Voices_en.ba2`; since 0.15.1 any other part, such as `MyMod - Sounds.ba2`, or a number after a gap
is a WARNING),
and renaming the texture (and the material that names it) to plain ASCII clears the WARNING. A missing material,
texture, `.mesh` geometry or sound shows the same way, as a WARNING line that names the file and the record, `.nif`,
`.mat` or sound bank that needs it.

| Rule | Fails in | What it means |
|---|---|---|
| `plugin-name` | basic, house | A plugin named `...-ShatteredSpace.esm`, `-Constellation`, `-Starfield`, `-OldMars` or `-SFBGS...`, or `BlueprintShips-...`: Starfield drops it from Plugins.txt and it stops loading. Rename it, for example `-ShatteredSpaceAddon.esm`. |
| `voice-compressed` | basic, house | `.wem` or `.ffxanim` stored compressed in a `.ba2`: the game plays them silent. Pack with Archive2 `-compression=None`. |
| `voice-missing` | never (WARNING) | 0.18.0: a dialogue line the plugin adds has no voice file, so it plays silent. A voiced line plays from `sound\voice\<plugin>\<voice type>\<number>.wem`: `<plugin>` is the plugin's file name and `<voice type>` the EditorID of the voice type that speaks it (both in lower case), and `<number>` is the number each response of the line carries, as 8 hex digits with the top byte set to `00` (the game uses only the low 24 bits, so a response numbered `02d68230` plays `00d68230.wem`; a file named by the whole number gets a hint to rename it). When the line's conditions on the speaker (GetIsID on an NPC, or GetIsVoiceType on a voice type or a form list of them, equal to 1) name its voice types, each one needs its file; otherwise the file must be in at least one voice-type folder. Player lines (the player isn't voiced), lines with no responses, lines that share another line's audio (SharedDialog) and overrides of other plugins' lines aren't checked. The files are the plugin's own `<plugin> - Voices_<language>.ba2` archives, each language checked on its own, plus voice files loose in the zip or in its other archives, which count for every language. Voice that only an Xbox or PlayStation archive holds (such as `- Main_xbox.ba2`) is missing on PC, and the WARNING names that archive (since 0.36.1). Up to 25 lines are named per plugin and archive, then one line counts the rest; `--verbose` lists every line. A plugin with dialogue and no voice files at all gets one NOTE (silent, subtitles only), and so do `.wem` files with no `.ffxanim` lip file beside them (the line plays, the lips don't move), lines whose GetIsID speaker has no voice type of its own (for example an NPC that takes its voice from a template: that speaker isn't checked) and a clean result. A plugin whose masters aren't all installed (in Data, beside it in the zips or in a `--masters-dir` folder) isn't checked and gets one NOTE saying so. |
| `ba2-unreadable` | basic, house | An archive whose header or records don't add up. |
| `archive-name` | basic, house | 0.14.0: a `.ba2` the game never loads, because it isn't named `<plugin> - <part>.ba2` (with spaces around the dash, `MyMod - Main.ba2` for `MyMod.esm`) beside a plugin in the zips, in the Data folder or in a `--masters-dir` folder. The Xbox twin (`MyMod - Main_xbox.ba2`) and, since 0.29.0, the PlayStation twin (`MyMod - Main_ps.ba2`) carry the same name and pass. A WARNING instead when the zip holds no plugin, or when an INI in the zip lists the archive (it loads only through that INI). Since 0.15.1, a WARNING also when the part after `<plugin> - ` is none of `Main`, `Textures` (each optionally numbered `01` to `99`) or a language's voice archive (`MyMod - Voices_en.ba2`, as the official add-ons ship them, passes; `MyMod - Sounds.ba2` doesn't), or when a numbered archive comes after a gap (`MyMod - Main03.ba2` with no `MyMod - Main02.ba2`; the numbers start at `01`): the game doesn't load it by itself, though an INI archive list such as `sResourceIndexFileList` in the `[Archive]` section can load it on purpose. |
| `file-name` | never (WARNING) | 0.14.0: a file in the zip, or a name inside one of its archives, with a character outside plain ASCII (accented letters, other scripts, symbols), which archive tools and the game may not find; or a loose file whose path inside Data is over 200 characters, which passes Windows' 260-character limit under Steam's usual Data folder (a longer install path lowers the limit). Two kinds of files the game never loads are skipped: the zip's `fomod` folder, and the files at the top of Data other than plugins, archives and INI files (a README or an image there). Files in any other folder are checked. Up to 5 files are named per zip, then one line counts the rest; `--verbose` lists them all. |
| `script-missing`, `model-missing` | basic, house (models: WARNING) | A script a plugin attaches, or a model it names, is in none of the zip's files and archives, the `--masters-dir` mods' archives or the game's archives. |
| `material-missing`, `texture-missing` | basic, house (WARNING) | 0.14.0: a material or texture the plugin's records, or its own `.nif` and `.mat` files, name is in none of those places (a material may also be one of the game's own, in its material database). A `.nif` or `.mat` that can't be read is a NOTE. Left out with `--dmmdeps`, which reports these files itself. |
| `mesh-missing` | basic, house (WARNING) | 0.15.0: a geometry file (`geometries\...\<name>.mesh`) that one of the plugin's own `.nif` files names is in none of those places, so that part of the model doesn't show. Runs with `--dmmdeps` too, since DMMDeps doesn't follow the geometry a `.nif` names. |
| `sound-missing` | basic, house (WARNING) | 0.14.0: a sound that one of the mod's own sound banks (`sound\soundbanks\*.bnk`, loose in the zip or in its archives) streams, `sound\soundbanks\<id>.wem`, is in none of those places, so that sound is silent. A bank that can't be read, or of a Wwise version the tool doesn't know (it knows version 140, the game's own), is a NOTE. Runs with `--dmmdeps` too, since DMMDeps doesn't read sound banks. |
| `sound-event-missing` | basic, house (WARNING) | 0.23.0: a record the plugin adds or overrides names a Wwise sound event (a SoundReference's Start or Stop, or a WWED's) that no loaded sound bank holds, so the sound is silent. Records name an event by its Wwise GUID; every loaded bank has a manifest (`sound\soundbanks\<bank id>.json`) that ties the GUID to the bank's event, and the tool reads the game's, the masters' and the zips' banks and manifests. The finding says whether no manifest has the GUID (ship the `.json` beside the `.bnk`, or make the other mod a master) or a manifest has it but its bank doesn't. A GUID the overridden record already names, or that any master's record names, isn't reported (the game's own files have a few dangling ones). At most 25 per plugin, then a count (`--verbose` lists them all). When one of the plugin's masters is missing, its banks can't be read, so the events aren't checked and one NOTE says how many were skipped. Runs with `--dmmdeps` too. |
| `sound-bank-manifest-missing` | basic, house (WARNING) | 0.23.0: a sound bank of the mod's own (in its archive or loose in the zip) has no `.json` manifest of the same name in the zips. The game reads that manifest to tie the records' sound events to the bank, so without it the bank's sounds don't play. A bank that replaces one of the game's or a master's (same name, and that bank's manifest still loads) is a sound replacer and isn't reported, by this rule or by `sound-bank-name`. |
| `sound-bank-name` | never (NOTE) | 0.23.0: a bank of the mod's own that isn't named by the Wwise ID (FNV-1 hash) of the plugin's lower-case base name, which is how every add-on of the game names its bank. It may not load. A NOTE because the naming is known from the game's files, not its code. |
| `music-track-silent` | never (NOTE) | 0.23.0: a single music track the plugin adds (or makes silent by an override) has no start event and no event mapping, so it plays nothing. |
| `face-missing` | basic, house (NOTE) | 0.14.0: an NPC a plugin adds with its own face (head parts, tints, face morphs or morph blends), or an override that changes another plugin's NPC face, has none of its five baked face files: `meshes\actors\character\facegendata\facegeom\<plugin>\<id>.nif` and the `_ao`, `_color`, `_normal` and `_rough` `.dds` under `textures\actors\character\facecustomization\<plugin>\`. `<plugin>` is the file name of the plugin that defines the NPC and `<id>` its local ID in 8 hex digits. An NPC whose template gives its Traits isn't looked at. It is a NOTE, not a WARNING, because some of Bethesda's own NPCs have no baked face data either, and others only part of it, so one file is enough to count. Runs with `--dmmdeps` too, since DMMDeps doesn't report a missing face file. Since 0.15.0, an override that changes an NPC's face, where every face file found is outside the zips (the defining plugin's own), gets a NOTE that the baked face is stale: the game shows the master's old face. |
| `dmmdeps` | basic, house | With `--dmmdeps`: a file the plugin needs isn't in the zip (PROBLEM), a file is referenced but found nowhere (PROBLEM; a material that a loaded material database, `.cdb`, holds counts as found, with one NOTE per plugin, because the game ships its own materials compiled there and not as `.mat` files), a file in the zip is not used (REVIEW), or also in the game's archives (REVIEW). |
| `plugin-check` | basic, house | An ERROR from the same checks as `check`, run on every plugin in the zips, or a plugin that can't be checked. Since 0.36.0 this includes `quest-fragment-cast`, read from the zips' scripts, then the masters' and the game's archives, so a zip that passed `release` in 0.35.1 can now FAIL, and since 0.37.0 `script-property`, read the same way; the two quest-stage WARNING rules (`quest-stage-unset`, `quest-stage-missing`) still run only in `check`. Since 0.43.0 it includes `line-group`, so a zip that passed `release` in 0.42.0 can now FAIL. The other new rules of 0.43.0 give WARNING lines here too. Since 0.31.0, `--editorid-prefix <prefix>` (and `--editorid-exceptions <file>`) run the `editorid-prefix` check on each plugin: a new record without the prefix is a PROBLEM, each plugin's counts are a NOTE, and an exceptions line that matches no record in any plugin of the run is a WARNING. |
| `mutagen-gap` | basic, house | Data the Mutagen library loses when it writes a plugin (0.55.0 still loses the same fields as 0.54.4), and a missing ONAM list (the game ignores edits to the master's placed references). |
| `master`, `one-plugin`, `script-source`, `root-md`, `private-file` | house only | A `BlueprintShips` master; more than one plugin in a zip; `.psc` sources in the zip; a root `.md` such as `README.md` with no mod name in it (it overwrites another mod's copy in Data; use `README-<ModName>.md`; in a zip with a `Data` folder at the top, only the files in that folder count); a file such as `PERMISSION.md` that should never ship. |
| `not-a-zip` | never (NOTE) | 0.15.0: an input that is a folder or the run's loose files, not a zip, so the zip-only rules `one-plugin` and `root-md` were skipped. Run `release` on the zip you upload to check them. |
| `tested` | basic, house | 0.15.0, with `--tested`: a compiled script that can't be read for the comparison (PROBLEM), or a `--tested` zip or `.ba2` that can't be read (one PROBLEM, and nothing is compared). A script that differs from the tested build, is missing now or is new since the test, a plugin that differs, and a plugin with no namesake in the tested zip are REVIEW lines; a script the same as the tested build and a byte-identical plugin are NOTE lines. |
| `moved-ref` | with `--moved-as-problem` (else WARNING) | 0.31.0, with `--moved-since <older build>` (a plugin, a `.zip`, `.7z` or `.rar`, or a folder): a persistent reference the plugin adds kept its FormID but moved since the older build's plugin of the same file name (by more than 0.01 m, a rotation axis by more than 0.01 radians, or to another cell, except when the persistent flag flipped, the reference stays in the same world and one build has it under that world's persistent cell, where the flag alone puts an exterior reference). A save that has seen the reference keeps its old place, so the move does nothing for players who already have the mod: give the reference a new FormID, or test on a character that never loaded the mod. Each plugin's counts are a NOTE; a plugin the older build lacks is a NOTE; when no release plugin has a plugin of the same name in the older build (0.31.1), that is one finding at the same level, since no check ran (a release with no plugin at all gets a NOTE, 0.36.0); an older build that can't be read is one finding at the same level. Example: `sf-mod-check release MyMod-1.1.0.zip --moved-since MyMod-1.0.0.zip`. |
| `stage` | basic, house | 0.15.0, with `--stage`: a staged file in none of the release's archives and not loose in the zip (PROBLEM; the game won't see it). A file in an archive that isn't staged is a REVIEW line; a stage that matches is one NOTE. |
| `accept` | never (WARNING) | 0.15.2: an `--accept` or `--accept-file` entry that matched no finding. Check the rule, the plugin's file name and the detail against the finding, or remove the entry. |
| `papyrus-lint` | never | Lint findings (WARNING only). A NOTE when a zip or `--psc` folder holds no sources, and when `--psc` or `--psc-import` is given without `--papyrus` and `--ck-sources`. |
| `creations-ini`, `creations-sfse` | creations | An INI file, or a DLL, EXE, ASI or file in an `SFSE` folder: Creations take none of them on any platform. A mod that needs SFSE stays a PC (Nexus) mod. |
| `creations-framework` | creations | A compiled script that names a script from an SFSE plugin (ConsoleAPI, PapyrusUtil and others in `data\creations-masters.txt`). Consoles can't run SFSE, so those calls fail. A WARNING instead when the same script calls `Game.IsPluginInstalled`, so it may use the plugin only when it's there; the WARNING names the plugins the script tests, and a guard in another script isn't seen. Since 0.10.1 it stays a PROBLEM when every name the script tests is an official plugin's (Starfield, the DLC, `BlueprintShips-Starfield.esm`, `SFBGS###` and `sftaNN` plugins and their `BlueprintShips-` files: the `[official]` list in `data\creations-masters.txt`), since such a check doesn't guard the framework; a name held in a variable still counts as a guard. |
| `creations-master` | creations | A master that isn't Bethesda's (Starfield, the DLC, `BlueprintShips-Starfield.esm`, `SFBGS###` and `sftaNN` plugins and their `BlueprintShips-` files, by exact name, so `SFBGS003Fixes.esm` isn't one) and isn't known to be on Creations. Make it optional in code (`Game.IsPluginInstalled`), or allow it with `--creations-master` once you have seen it there. |
| `creations-xbox` | creations | A PC archive with textures and no `<name>_xbox.ba2` twin (the Creation Kit's Xbox pack refuses PC textures). Any other archive with no twin is a WARNING (Xbox gets no archive). A PlayStation archive (`<name>_ps.ba2`, 0.29.0) is a console copy like the Xbox one, so it needs no twin of its own. |
| `creations-size` | creations | A zip whose plugins and archives come to over 2 GB, the most a Creation may hold. Each zip (or folder) is checked on its own, since each one becomes its own Creation; with `--size-total` (0.15.0) all the inputs of the run are added up as one Creation. |
| `creations-audio` | never | PC-format sound where a console reads it (WARNING): loose `.wem` or `.bnk` files, a PC archive with sound and no `_xbox` or `_ps` copy, or `.wem` files in an Xbox or PlayStation archive whose format is Wwise Vorbis (format tag 0xFFFF, the PC format). PC-format audio is silent on Xbox and PlayStation until the Creation Kit makes their versions (WEM Opus, format tag 0x3041) from WAV sources. A console archive with no sound while its PC archive has some also warns. A console `.wem` of another format, or one that can't be read, is a NOTE: it wasn't checked. |
| `creations-debug` | never | `Debug.Notification` or `Debug.MessageBox` that the player would see (WARNING), read from the compiled scripts. The Debug script does nothing on Xbox and PlayStation; show a Message record with `Show()` instead. A call counts as debug-only, and isn't reported, when its function's name mentions debug, trace or verbose, or when it sits inside an `If` that tests a debug switch (something so named) without negating it. |
| `console-log-text` | never | 0.43.0: a message (`MESG` record, a box or a notification) that names the Papyrus log or the game's console and doesn't say PC (WARNING). Xbox and PlayStation have neither. The rule looks for "Papyrus log", "console command", "open the console", "open and close the console", and "console (~)". The word `console` alone doesn't count. |

## Check a plugin for Mutagen losses: `sf-mod-check gap`

Run it on a plugin you wrote with a tool built on the Mutagen library (0.54.4 or 0.55.0, which lose the same fields), before you test or ship it. It
compares every record the plugin overrides with its master's copy, field by field, and says what Mutagen is known to
lose when it writes a plugin. It is the same check as the `release` command's `mutagen-gap` rule, on one plugin
without a zip (0.15.0).

    sf-mod-check gap out\MyMod.esm --masters-dir out

    sf-mod-check gap <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--quiet] [--verbose] [--log <file>]

- `<plugin>`: one `.esm`, `.esp` or `.esl` file.
- `--data`: the game's Data folder (default: Steam's usual one). `--masters-dir <folder>`: another folder to look for
  masters in; can be given more than once. Masters are looked for in the plugin's own folder, then each
  `--masters-dir` in order, then the Data folder.
- `--quiet`: no byline on stderr, and no WARNING lines when there are errors. `--verbose`, `--log <file>`: as for `check`.

Output is a summary line (own records, overrides, how many were compared), then `ERROR` lines for what Mutagen
is known to lose (found on 0.54.4; 0.55.0 still loses the same fields: a hazard's OPDS, material swap entries, a dialogue response's TROI, traversal flags, SFTR
fields the master leaves out, and overridden placed references of full masters missing from the ONAM list, whose
edits the game ignores; since 0.30.0 a plugin with light or medium masters no longer gets a false ONAM ERROR for its
own references) and `WARNING` lines for any other field the master's copy has and the plugin's lacks (it may
be on purpose; at most 200 are shown). Since 0.37.0 a placed object's light layer (XLLD) that is 1 where the master has a
higher value is a `WARNING` too, because Mutagen writes any value but 0 as 1. A count line follows, then `RESULT: OK (0 errors, n warnings)`,
`RESULT: FAIL (n errors, n warnings)` or `RESULT: CANNOT CHECK (...)`. Exit codes: 0 no errors (warnings allowed),
1 errors, 2 can't check (a missing plugin, a master in none of the folders searched, a file that isn't a plugin, or
a bad argument). It only reads the plugin and its masters.

## Look up a record: `sf-mod-check find`

Use it when you need one record's FormKey, its type, or who wins it: for example, the location your quest should
point at, or the resource a recipe needs (0.16.0). It reads your load order and changes nothing.

    sf-mod-check find CityNewAtlantisLocation
    sf-mod-check find 01295A:Starfield.esm --type LCTN
    sf-mod-check find 0001295A --plugins "%LOCALAPPDATA%\Starfield\Plugins.txt" --json
    sf-mod-check find --plugin "C:\Downloads\SomePatch\SomePatch.esm" --masters-dir "C:\Downloads\SomeMod"
    sf-mod-check find CityNewAtlantisLocation --full --versions --refs

Since 0.44.0 a placed actor (ACHR) also shows its links to its pack-in, as `GNAM`, `HNAM`, and `JNAM` after the other
fields. `HNAM` shows the FormKey only. `--full` and `--json` have the three too, and `--refs` lists an actor that links
to a record this way.

    sf-mod-check find <EditorID | FormKey | FormID> [--type <SIG>] [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]]
                      [--data <Data folder>] [--extra-data <folder or archive>] [--full] [--versions] [--refs [--max <n>]]
                      [--layout] [--raw-diff] [--navmesh] [--stages]
                      [--compare <record | plugin> [--field <list field> | --every-field [--full]] [--max <n>]]
                      [--json] [--quiet] [--verbose] [--log <file>]
    sf-mod-check find [<record>] --plugin <plugin file or archive> [--masters-dir <folder>]... [--max <n>] [--type <SIG>]
                      [--data <Data folder>] [--full] [--versions] [--refs] [--layout] [--raw-diff] [--navmesh]
                      [--stages] [--compare <record | plugin> [--field <list field> | --every-field [--full]]]
                      [--json] [--quiet] [--verbose] [--log <file>]
    sf-mod-check find --plugin <plugin file or archive> --needs <master> [--masters-dir <folder>]... [--data <Data folder>]
                      [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]

- The record: an exact **EditorID** (letter case doesn't matter; there is no partial or fuzzy search), a **FormKey**
  (`01295A:Starfield.esm`, the form `conflict` and `patch` print), or a **FormID** of 8 hex digits as the console
  shows it (`0001295A`, with or without `0x`; since 0.28.1 `0X` works too). A console FormID depends on the load order: its first digits pick the
  plugin by its place in the load order (full plugins `00` to `FC`, medium plugins `FD` and one more byte, light
  plugins `FE` and three more hex digits), so the same record can have another FormID in another load order.
- `--type <SIG>`: keep only records of one four-letter type, such as `LCTN` (location), `MISC` (misc item), `NPC_`
  or `QUST`. An unknown type stops with exit 2.
- `--plugins`, `--mo2`, `--profile`, `--data`, `--extra-data`: the load order, as for `conflict` (default: the game's
  own Plugins.txt and Steam's usual Data folder). A plugin in the `--extra-data` folder wins over Data's copy. With
  Mod Organizer 2, give `--mo2 <MO2 folder>` so the mods in MO2's own folders are searched too.
- `--plugin <plugin file>` (0.16.1; a `.zip`, `.7z` or `.rar` since 0.26.0, see [Archives as input](#archives-as-input-since-0260)): read only this plugin and its masters, from any folder, with no Plugins.txt.
  Use it for a downloaded mod or a patch that isn't installed. The load order is the plugin's masters (each master's
  own masters first) and then the plugin. Each master is looked for in the plugin's own folder, then in each
  `--masters-dir` in the order given, then in `--data` (default: Steam's usual Data folder). A master in none of them
  stops with exit 2 and says where to put it. Light and medium masters are read from their own headers, so a link to
  a light master's record shows that master's FormKey and EditorID. With `--plugin`, give the record as an EditorID
  or a FormKey: a console FormID stops with exit 2, because its first digits need the game's whole load order. If
  the plugin itself can't be opened, `find` stops with exit 2 and prints the load-order problem, rather than answer
  from a master's copy.
- **With no record given, `find --plugin` lists every record the plugin holds** (new records and overrides, group by group), each with the same fields as a
  lookup. It prints at most `--max <n>` records (default 100; `--max 0` lists them all), then a line that counts the
  rest, and always a summary of all of them: `<plugin> holds n records: n new, n overrides; by type: QUST 2, ...`.
  `--type` narrows the list. With a record given, it is looked up in that small load order. `--plugin` doesn't go
  with `--plugins`, `--mo2` or `--extra-data` (exit 2: use `--masters-dir`), and `--masters-dir` needs
  `--plugin`.
- `--max 0` (0.37.1): lift the limits. `find` shows at most 50 entries of a list, 40 fields, 300 characters of an entry, 2,000 lines of
  `--full`, 200 changes of each copy with `--versions`, and so on, and it says so wherever such a limit stops it. `--max 0` lifts these,
  for one record, for a plugin's listing and for `--where`, `--fields` and `--editorid-match`. In a listing it also lists every
  record. To see every value whole, use `--full --max 0`. Since 0.40.0 a result too large for JSON, such as every record
  of a very large plugin, ends with exit code 2 and says so. Run it again without `--json`, or ask for less with `--max`
  or `--type`. This message is `find`'s alone. Some things are short in every run, without a note:
  - without `--full`, bytes and a list inside another value show only their number, such as `Conditions=(3 entries)`;
  - in `--versions`, a value with parts of its own that is more than three levels deep in another value (a condition of an added
    quest stage) shows only as its type's name;
  - in `--layout`, values are short previews;
  - in `--stage-effects`, a call inside another call ends in `...` after 300 characters;
  - in `--stage-checks`, the text of a dialogue line or message ends in `...` after 90.

  A number above 0 limits only what the option it goes with lists. `--from` doesn't take `--max`: look the record up alone.
  From a made-up message with a long text, `find CUT_Message --versions` ends a long value like this, and the same run
  with `--max 0` prints it whole:

          note: long values are cut short ("..."); --max 0 shows them in full
- `--full` (0.20.0): print every nested value of the winning copy as an indented `tree:` in place of `fields:`.
  Zeros, `False` and an enum's first value print (they are real values); empty text, empty lists, null links and
  padding the game doesn't read are left out. A list entry that is empty prints `(empty)` so the numbers stay true.
  A block of packed data prints by name too ([Packed data](#packed-data), 0.42.0), and in `--json` it is an object, no
  longer a text.
  Since 0.43.0 an entry of a list with keys, such as a package's data or a race's body slots, shows its `Key` and its
  `Value`, and for package data its `Type`. A text that the plugin's string files don't have shows as
  `(a text that isn't in the plugin's string files)`, no longer as empty.
  The tree stops at 12 levels, 20,000 values and 2,000 lines, a text at 2,000 characters and a byte field at 64 bytes; a
  last line counts the lines that were cut, and a note says when a value was. Since 0.37.1 `--max 0` shows the whole tree.
  In `--full` and `--where`, a location's `Radius` (a whole number in some records and a fraction in most) is shown as it
  is stored, and a worldspace's object bounds are in the file's own units. For a
  quest the last line also names `--stages`. It works in a load order and with `--plugin`, also in the
  `--plugin` listing.
- `--versions` (0.20.0; since 0.41.0 each copy in `--json` also has `class` and `recordClass`, the
  [conflict classes](#conflict-classes-since-0410); since 0.37.0 also a change in a field Mutagen doesn't read, such as a spell's MDOB or a REFL of more than 65,535 bytes,
  named by its field type): after the fields, list every copy of the record in load order and what each copy changes,
  field by field, against the copy it was built on (the latest earlier copy among the plugin's masters that has the
  field; a change against another plugin says `(against <plugin>)`). A copy that doesn't have an earlier copy's
  plugin as a master gets a note that it may undo that plugin's changes. The RESULT line adds `, n copies`. It needs
  a record: with the `--plugin` listing it stops with exit 2.
- `--refs` (0.20.0): list the records whose **winning copy** points at this record, each with its type and the
  plugin of its winning copy (a reference placed in a cell shows `in <the cell>`; the cell itself isn't listed for it). **Only winning
  copies count**, because that is what the game uses: a copy that a later plugin overrides without the link isn't
  listed, so SFSearch's `refs2`, which also lists those copies, can show a few more. Links held in a script's struct
  members count. The small number in a placed object's snap link isn't a link and doesn't count (since 0.36.1). At most `--max <n>` records are listed (default 100; `--max 0` lists them all) and the RESULT line
  says how many there are. Records whose links can't be read are counted on one note line. In a whole load order
  this reads every plugin and takes about two minutes for a popular location; `--plugin` reads only the plugin and
  its masters. It stops with exit 2 if memory passes 16 GB. It needs a record, as `--versions` does. `--max` works
  only with the `--plugin` listing or with `--refs`.
  **A sound GUID (0.23.0):** a SoundReference's or WWED's GUID prints as the .NET form followed by the form a Wwise bank
  manifest uses, `(manifest form {XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX})`, so you can search a bank's `.json` for it.
  The `--json` tree keeps the plain .NET form.
  **On a topic (DIAL), `--full` also lists its dialogue lines (0.22.0):** after the tree, a `lines:` block with one
  entry per INFO (a spoken line of the topic): the INFO's FormKey, EditorID and the plugin that wins it, then
  each response's number (its place in the INFO, from 1), its text on one line and its emotion and face fields
  (`Emotion`, `EmotionOut`, and `Animation.FaceArchetype`, `.BodyArchetype`, `.Flavor`, `.NpcAnimation` when set). The
  text shows at most 200 INFOs (JSON 2,000) and says how many were left out. On an INFO itself the tree already shows
  those fields under Mutagen's names. Without `--full` the output is the same as before.
- `--layout` (0.22.0): list the winning copy's subrecords as the file stores them, in order: the record's heading
  (type, stored FormID, form version, flags, size, number of subrecords), then each subrecord's offset, four-letter
  signature, size and a short preview (zero-ended text of at most 48 characters, a 1 or 2 byte number, 4 bytes as
  hex, or the first 16 bytes). Use it to survey how a record type is laid out without a throwaway reader. It reads the
  raw bytes, so a damaged record lists the subrecords before the bad spot and a `problem:` line instead of failing.
  It prints at most 500 subrecords per record (JSON 5,000); `--max 0` lists them all, and the previews stay short. With the `--plugin` listing, `--type QUST --layout`
  shows every quest's layout. It works in a load order and with `--plugin`. Since 0.24.0, a file that can't be read
  part way marks only the records the walk never reached ("the record wasn't reached: ..."), not every record, and a
  record that one plugin holds twice shows its first copy with a `note:` line giving the other copy's offset (up to 10
  offsets, then a count); with `--json` the layout has `otherCopies` (the other copies' file offsets).
- `--raw-diff` (0.31.0): compare a copy of the record byte for byte with the copy it overrides, read from the raw
  files. The copy is the winning one, or with the `--plugin` listing the plugin's own copy of each record; the copy it
  overrides is the latest earlier copy whose plugin is one of this plugin's masters (the "built on" copy of
  `--versions`). It lists each subrecord that changed (its offset in each copy, its size, the first byte that differs
  and, when the size is the same, how many bytes differ), each one added or removed, and a header change (flags other
  than Compressed, form version). Repeated subrecords pair as lines do in a text diff, so a condition inserted among
  others is one `added` CTDA, not every later CTDA `changed`. It never prints a value: look at one with `--layout` or
  `--full`. When the two plugins number their masters differently, a `note:` says a FormID inside a subrecord can
  differ in bytes and still name the same record. The `--plugin` listing ends with one count line (overrides compared,
  identical, changed, and how many records changed each subrecord type), so you can check that a plugin's overrides
  change only what you meant them to. Use it with `--type` to narrow the list and `--max 0` to compare every record.
  With `--json` each match has `rawDiff` (`plugin`, `against`, `status`: `identical`, `differs`, `adds`, `no-base` or
  `not-compared`; for a compared copy `subrecords`, `baseSubrecords`, `header` and `changes`, each with `kind`,
  `signature`, `oldOffset`, `newOffset`, `oldSize`, `newSize`, `firstDifference` and `bytesDiffering`), and a listing
  has `rawDiffSummary`. Example, from made-up plugins (MadeMod.esm sets a misc item's value from 5 to 9 and keeps
  another unchanged):

      sf-mod-check find --plugin MadeMod.esm --raw-diff

      MB_Gadget [000800:MadeBase.esm] MISC "Made-up Gadget"
        ...
        raw diff (MadeMod.esm against MadeBase.esm): 1 subrecord change (5 subrecords -> 5): DATA
          changed  DATA  at 75 -> 75, 8 bytes, 1 differ from byte 0

      MB_Same [000801:MadeBase.esm] MISC
        ...
        raw diff (MadeMod.esm against MadeBase.esm): identical byte for byte (4 subrecords)

      MadeMod.esm holds 3 records: 1 new, 2 overrides; by type: MISC 2, KYWD 1
      raw diff: 2 overrides compared, 1 identical, 1 differ (records per subrecord type: DATA 1); 1 new record
      RESULT: FOUND 3 records in MadeMod.esm (1 s)
- `--navmesh` (0.31.0): read a navmesh (NAVM) or a navmesh info map (NAVI) from the raw file, the winning copy, or
  with the `--plugin` listing the plugin's own copy (only navmesh records get a block there; in a lookup any other
  record gets one "not shown" line). For a navmesh it reads the geometry (NVNM): version, pathing cell CRC, the
  parent cell, or the parent world and grid X and Y, and how many vertices, triangles, edge links, door links, cover
  entries, cover triangle maps and waypoints it holds and its grid size, then the files its edge links and door links
  point into, and each part's offset and size. For a navmesh info map it reads the version (NVER), the precomputed
  paths and road markers (NVPP), and the entries (NVMI): counted by the file their navmesh belongs to, with island
  data, interior (parent cell) or exterior (parent world), their traversals, edge links, preferred edge links and
  door links, any navmesh with more than one entry, and the entries that don't fit. The layout is the one xEdit's
  Starfield definitions give (Mutagen agrees up to the grid bounds). A part's values are shown only when it fits that
  layout to its last byte; otherwise it says "doesn't fit the known layout", the reason and the byte where it
  stopped, so a changed layout shows up as that line, not as wrong numbers. FormIDs show as FormKeys read through the
  plugin's own master list. It never prints coordinates, triangle or grid contents, or raw bytes (`--layout` shows a
  preview). A navmesh copy marked deleted (how a plugin removes a master's navmesh) says "deleted" instead. Since
  0.32.0, in a lookup, a winning copy that is a partial form with no NVNM (or, for a navmesh info map, no NVMI
  entries) is read from the newest earlier copy that holds them, which the game keeps, with a `note:` line naming the
  partial copy (`--json`: `partialWinner`). The
  `--plugin` listing ends with one count line, which counts deleted navmeshes on their own. With `--json` each match has `navmesh` (`kind` `NVNM`:
  `size`, `fits`, `version`, `cellCrc`, `parentWorld` or `parentCell` (each `formKey` and `stored`), `gridX`,
  `gridY`, `counts`, `edgeLinksByFile`, `doorLinksByFile`, `parts`, or `problem` and `stopsAt`; `kind` `NAVI`:
  `version`, `entryCount`, `entriesFit`, `pathingFits`, `precomputedPaths`, `precomputedPathNavmeshes`,
  `roadMarkers`, `entriesByFile`, `duplicateNavmeshes`, `entries` (up to 5,000, each with `index`, `offset`, `size`,
  `fits`, `navmesh`, and when it fits `flags`, `edgeLinks`, `preferredEdgeLinks`, `doorLinks`, `traversals`,
  `island` (`triangles`, `vertices`), `parentWorld`, `parentCell`, `gridX`, `gridY`, else `problem`),
  `otherSubrecords`; a deleted copy has `deleted` true), and a listing has `navmeshSummary` (`navmeshes`,
  `navmeshesFit`, `vertices`, `triangles`, `infoMaps`, `entries`, `entriesFit`, `unread`, `deleted`). Example, from a made-up plugin (NvBase.esm: one navmesh,
  and a navmesh info map whose third entry was damaged on purpose):

      sf-mod-check find --plugin NvBase.esm --navmesh

      NV_Navi [000803:NvBase.esm] NAVI
        ...
        navmesh info map (NvBase.esm): version 17, 3 entries (NVMI), 2 fit the known layout, precomputed paths 1 (1 navmesh ID), road markers 1
          entries by the file of their navmesh: NvBase.esm 3
          entries with island data 1, interior (parent cell) 1, exterior (parent world) 1; traversals 1 in 1 entry; edge links 0, preferred edge links 0, door links 0 (entries that fit)
          note: 1 navmesh has more than one entry: 000801:NvBase.esm
          problem: 1 entry doesn't fit the known layout; the first is entry 2 (subrecord at 292, 138 bytes): the island byte is 2, not 0 or 1 (at byte 40 of 138)
          other subrecords: EDID 1

      NV_Navm [000801:NvBase.esm] NAVM
        ...
        navmesh (NvBase.esm, NVNM 180 bytes): version 17, pathing cell CRC 0xA5E9A03C, parent cell 000800:NvBase.esm
          vertices 3, triangles 1, edge links 1, door links 1, cover 0, cover triangle maps 0, waypoints 0, grid 1 x 1 (1 triangle slot)
          by file: edge links to navmeshes in NvBase.esm 1; door links to doors in NvBase.esm 1
          parts (offset, bytes): head 0 16, vertices 16 52, triangles 68 25, edge links 93 15, door links 108 14, cover 122 4, cover triangle maps 126 4, waypoints 130 4, grid 134 42, end 176 4

      NvBase.esm holds 4 records: 4 new, 0 overrides; by type: CELL 1, MISC 1, NAVI 1, NAVM 1
      navmesh: 1 navmesh read (1 fit the known layout; 3 vertices, 1 triangle); 1 navmesh info map (3 entries, 2 fit)
      RESULT: FOUND 4 records in NvBase.esm (1 s)
- `--stages` (0.30.0): on a quest (QUST), list its stages, log entries and objectives in place of `fields:`, and
  what each stage's script fragment does. See [A quest's stages and objectives](#a-quests-stages-and-objectives-find---stages)
  below. Any other record type is refused (exit 2).
- `--json`: print one JSON object on stdout instead of the text: `tool`, `version`, `query`, `type`, `loadOrder`
  (`source`, `plugins`), `matches` (each with `formKey`, `editorId`, `type`, `name`, `definedIn`, `winner`,
  `plugins` in load order, `fields` and, 0.16.1, `entries`: each list field's entries as text), `result` (`found`,
  `not found` or `cannot run`), and `hint` or `error` when there is one. A whole-plugin listing adds `plugin`,
  `total` (the records that match `--type`), `listed` and `byType` (every record in the plugin, counted by type), and
  its `query` is null. Since 0.20.0 each match also has `tree` (with `--full`; `treeNotShown` when a limit cut it),
  `versions` (with `--versions`) and `refs` (with `--refs`), and only with those flags. Since 0.22.0, `infos` (a
  topic with `--full`: `total`, `records`, `notShown`, `unreadable`) and `layout` (with `--layout`; since 0.24.0 it can
  also have `otherCopies`, the file offsets of the other copies of a record that one plugin holds twice). Since
  0.30.0, `stages` (with `--stages`; see below). Since 0.31.0, `rawDiff` (with `--raw-diff`) and, on a listing,
  `rawDiffSummary`, and `navmesh` (with `--navmesh`) and, on a listing, `navmeshSummary`. Since 0.37.1, a match has `cutShort`
  when a limit that `--max 0` lifts cut its `fields`, `entries`, `tree`, `infos`, `layout`, `rawDiff`, `navmesh` or `versions`:
  `values` (how many values were cut short), `entriesNotShown` (for each list field in `entries`, how
  many entries are left out) and `seeAll` (how to lift the limits). With `--where`, `cutShort` is beside `matches`. The lists of records
  that `--refs`, `--stage-checks`, `--template-chain` and `--npc-names` make have counts of their own instead, such as `total` and
  `listed` in `refs`: they stop at 100 without `--max`.
- `--quiet`: no byline or progress on stderr. `--verbose`, `--log <file>`: as for `check`.

Since 0.43.0 the heading and `"name"` in `--json` also have the name of a planet, a star, a material type, a movement
type, a collision layer, and a reference group.

For each record it prints the heading `EditorID [FormKey] TYPE "Name"`, then `defined in:` (the plugin the record
comes from), `winner:` (the last plugin in the load order with a copy: the one the game uses), `also in:` (the other
plugins with a copy, when there are any) and `fields:`, the winning copy's main values. Links show as
`EditorID [FormKey]`, and empty values are left out; at most 40 fields are shown. A list shows its count
(`(3 entries)`) and then, since 0.16.1, each entry on its own line, at most 50 per list (`--max 0` shows them all). A condition shows as
`[OR ]Function(parameters) operator value (run on ...)`, for example:

    Conditions: (2 entries)
      - OR GetValue(LM_Value [000800:LightM.esm]) == 0 (run on Subject)
      - GetGlobalValue(BQ_Global [000801:BaseQ.esm]) == 1 (run on Subject)

A number parameter of 0 is left out, since the plugin stores an unused parameter as 0, except where 0 is a real
value: an alias function's alias number (`GetIsAliasRef(0)`) and GetStageDone's stage. A named choice such as
`GetIsSex(Male)` or `GetPos(X)` always prints.
A link to a record type that isn't fixed (a condition's "run on" reference, for example) shows its FormKey only.
Fields nested deeper than a list's entries show one level down, cut at 200 characters, with how many more
there are (`--max 0` shows all of them). Bytes, and a list inside such a value, show only their number (`--full` shows
what is in them). A cell's references and a
quest's dialogue are records of their own and aren't listed under their parent (a whole-plugin listing lists them as
records). The last line is `RESULT: FOUND n record(s)` or, after a `HINT:` line that says what was searched,
`RESULT: NOT FOUND (...)`. Two records can share an EditorID; then both are printed.

Since 0.32.0, when the winning copy is a [partial form](#words-used-here) (it holds only the fields it changes;
DLC and update plugins ship many), each field it leaves out comes from the newest earlier copy that holds it, as the
game merges them, and so do the name and EditorID in the heading and `--full`'s tree. A `partial form:` line under
the heading names the plugins those values came from (`--json`: `winnerPartial` and `fieldsFrom`, only on such a match).
Since 0.36.0 a `held in part:` line names a field that a partial form holds only part of, such as a model's light layer
without its mesh, and `--full` marks the missing parts: `File: (left out by the partial form in MyPatch.esm; MyMod.esm's
copy has it)` (`--json`: `heldInPart`, only when there is one).
Since 0.38.0 a `not used by the game:` line names each script property value in a partial quest that sf-mod-check counts
as not used, when it differs from the one that counts instead (Traps, ["Partial forms"](#traps-wrong-answers-with-no-error)), and the fields and `--full` have the one that counts. `--versions` puts the
line under the copy that holds the value (`no changes the game uses` when the copy changes nothing else). `--refs` leaves
out a quest that points at the record only in such a value, and says how many it left out. In `--json` they are
`unusedScriptProperties` and, in `refs`, `onlyInUnusedScriptProperties`, only when there are any.

Exit codes (for [`--needs`](#what-needs-a-master-find---needs-since-0430) see its own section): 0 found, 1 not found (with `--plugin` and no record: the plugin holds no records, or none of that
`--type`), 2 couldn't run (a bad option, no load order, a missing folder or master). An EditorID search reads every
plugin in the load order: about 20 seconds for the game's own 18 plugins. A `--plugin` run reads only the plugin and
its masters, but a master as big as Starfield.esm still takes about 10 seconds.

### A quest's stages and objectives: `find --stages`

Use it when you need to know how a quest moves on: which stages it has, what each stage writes in the quest log,
which objectives it shows or completes, and which stage sets which (0.30.0). It reads the records and the compiled
scripts and changes nothing.

    sf-mod-check find MyQuest --stages
    sf-mod-check find MyQuest --stages --json
    sf-mod-check find MyQuest --stages --plugin "C:\Downloads\MyMod\MyMod.esm"

It takes one quest, given as for `find` (an EditorID, a FormKey or a console FormID), in a load order or with
`--plugin`. In place of `fields:` it prints:

- `stages: n (from the winning copy in <plugin>[, which overrides <plugins>])`: every stage of the copy the game
  uses, with its index and flags by name (`RunOnStart`, for example). Since 0.31.1, when the winning copy is a
  partial form (a DLC copy that holds only some fields) the stages, the objectives and the script data each come from
  the newest full copy, or partial copy that holds them, and the text names it: `stages: 26 (from Starfield.esm: the winning copy in
  SFBGS050.esm is a partial form that holds no stages; ...)`.
- Under each stage, its log entries, numbered from 0 in the order the stage holds them: the flags, the text (or
  `(no text)`), the note, and each condition in `find`'s usual form. A stage with none says `(no log entries)`.
- Under a log entry with a script fragment (the code the stage runs), a `fragment <script>.<function>:` line with what
  it does to quests: the stages it sets (on this quest, or on another quest it names) and the objectives it shows,
  hides, completes or fails. sf-mod-check reads these from the compiled script (`.pex`), looked for as a loose file
  first, then in the load order's archives, last-loaded first, so another mod's archive that replaces the script
  wins. The game uses a loose script first only when `StarfieldCustom.ini` sets `bInvalidateOlderFiles=1`, as modded
  setups usually do; without it, a loose copy left beside an archived one may not be the one the game runs.
- `objectives: n`, then each objective with its index, flags and display text, each target (its alias, flags,
  keyword and conditions), and `changed by stage n (log entry n): shows it` lines that list the fragments that
  change it, in stage order.

**What it can't read, said plainly.** A fragment call is read only when the quest it runs on and its number are
known without running the game: the quest is the quest itself (or a quest property the record fills), and the number
is a constant in the code. A number held in a property isn't read, because any fragment of the script can change
it before this one runs. Any other such call is listed on its own line as "a call
sf-mod-check can't read the value of", with the reason, for example "the stage number is worked out while the game
runs". A value picked on one branch of an `if` or in a loop counts as worked out while the game runs. A call is
listed whether or not it sits inside an `if`: a fragment that completes an objective on one branch and fails it on
the other shows both. Every other objective call (`CompleteAllObjectives`, `FailAllObjectives`, `SetObjectiveSkipped`
and any other `SetObjective...` call) is shown as written, for example `calls CompleteAllObjectives()`, and is not
added to the objectives' `changed by` lines. A script that isn't found, or that has no such function, is a
`can't be read:` line.

A fragment that names a
log entry the stage doesn't have is shown under the stage as `fragment ... (for log entry n, which stage n doesn't
have)`, and a second fragment for one log entry as `fragment ... (a second fragment for log entry n)`. A fragment of a stage the quest doesn't have never runs and is left out. A script variable's starting value
is not used, and of the properties the quest record fills, only quest properties are used. Calls in other scripts (an alias's script, a scene, another
quest) are not followed. A call of a global function of another script gets no line, even when that function sets a
stage.

`--stages` replaces only the fields block: `--full`, `--versions`, `--refs` and `--layout` still add theirs. It is
refused with exit 2 (the reason on stderr, then `RESULT: CANNOT CHECK (...)`) when the record isn't a quest, with
`--type` of another type, with `--plugin` and no record, and with `--where`, `--editorid-match` or `--fields`. When an EditorID
names a quest and a record of another type, only the quest is shown.

With `--json`, each match keeps its usual keys and adds `stages`: `source` (the plugin of the winning copy),
`winnerPartial`, `stagesFrom`, `objectivesFrom` and `scriptsFrom` (0.31.1: the plugin each part was read from),
`overrides` (the plugins it overrides), `stages` (each `index`, `flags`, `logEntries` and `otherFragments`), and
`objectives` (each `index`, `flags`, `text`, `targets` and `setBy`). A log entry has `number`, `flags`, `text`,
`note`, `conditions` and `fragment` (null when it has none). A fragment has `script`, `function`, `logEntry`,
`problem` (null, or what couldn't be read), `setsStages` (each `quest` and `stage`; `quest` is null for this
quest), `objectiveCalls` (each `call`, `quest`, `objective` and `value`), `unread` (the calls it couldn't read) and
`otherCalls` (the other objective calls, as written). A
target has `alias`, `flags`, `keyword` and `conditions`; a `setBy` entry has `stage`, `logEntry`, `call` and
`value`.

**Example** (made-up plugins: `SqBase.esm` adds both quests, and `SqMod.esm` changes `SQ_Quest`'s first log entry
and adds stage 30; `--quiet` leaves out the line that names the load order):

    sf-mod-check find SQ_Quest --stages --quiet
    SQ_Quest [000801:SqBase.esm] QUST "Made-up quest"
      defined in: SqBase.esm
      winner: SqMod.esm
      stages: 3 (from the winning copy in SqMod.esm, which overrides SqBase.esm)
        stage 10 [RunOnStart]
          log entry 0: "Made-up start, changed."
            note: "Made-up note."
          log entry 1 [CompleteQuest]: "Made-up end."
            condition: GetStageDone(SQ_Quest [000801:SqBase.esm], 10) == 1 (run on Subject)
        stage 20
          (no log entries)
        stage 30
          (no log entries)
      objectives: 2
        objective 10: "Made-up objective."
          target: alias 0 [Hostile]
            condition: GetStageDone(SQ_Quest [000801:SqBase.esm], 10) == 0 (run on Subject)
        objective 20 [OrWithPrevious]: "Made-up second objective."
    RESULT: FOUND 1 record (1 s)

A quest with stage fragments (the script `SQ:QF_FragQuest` is a made-up loose `.pex`; `SQ:QF_Missing` isn't there):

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

Exit codes are `find`'s: 0 found, 1 not found, 2 refused or couldn't run.

### What a run that skips stages misses: `find --stage-effects` (since 0.36.1)

`--stage-effects <all | stages>` lists what each stage's script fragment does besides setting this quest's own
objectives: quests, scenes, other quests' stages, things moved, enabled or disabled, globals, actor values, items, and
every other call that isn't a plain read. `[only if]` marks a call inside an `if`, after an early return, or in a log
entry with conditions. The last part joins the chosen stages into one list, so you can see what a run that skips them
misses.

    sf-mod-check find MyQuest --stage-effects 10-100

From a made-up mod with `--stage-effects all` (the lines before `stage effects:` are left out):

      stage effects: 3 of 3 stage(s) read, stages from SqBase.esm, fragments from SqBase.esm
        stage 10
          sets this quest's stage 20
          not listed: 1 call(s) on this quest's own objectives
        stage 20
          SetStage(20) on SQ_Quest [000801:SqBase.esm] (property OtherQuest)
          SetObjectiveFailed(10, True) on (worked out while the game runs)
          SetStage(StageProp) (a stage of this quest, worked out while the game runs)
          SetStage(self.GetCurrentStageID()) (a stage of this quest, worked out while the game runs)
          NOT READ: SQ:QF_FragQuest.Fragment_Stage_0020_Item_03: the script SQ:QF_FragQuest has no function Fragment_Stage_0020_Item_03
          not listed: 1 call(s) on this quest's own objectives
        stage 30
          NOT READ: SQ:QF_Missing.Fragment_Stage_0030_Item_00: the script SQ:QF_Missing was not found
      a run that skips every stage misses 4 effect(s), and what 2 fragment(s) that couldn't be read do
        other quests' stages:
          SetStage(20) on SQ_Quest [000801:SqBase.esm] (property OtherQuest): stage 20
        ...
      not covered: what the quest's other scripts do when a stage is set (OnStageSet), and scenes, dialogue and packages that set or test a stage
    RESULT: FOUND 1 record, 2 fragments not read (1 s)

What it can't do:

- It says that there is an `if`, not what its condition is.
- It follows a function of the quest's own scripts one level. A second level, a `Parent.` call and another script's
  function are listed as "not followed".
- A target that the code works out (a function's result, an array's element) is shown as written.
- A property's record is what the record fills in. When the script also changes the property, the line says so.
- It reads fragments only: not `OnStageSet` events, and not scenes, dialogue or packages that set or test a stage.
- A record has a name only when the property's script type points at one record type; otherwise its FormKey shows.

To start from a mod and not from a quest, use [`skips`](#what-a-mods-quest-stages-do-sf-mod-check-skips-since-0430).

### Which records check a quest stage: `find --stage-checks` (since 0.36.1)

`--stage-checks <stage>` lists every record whose conditions check that stage of the quest (`GetStageDone`,
`GetStage`): dialogue lines, scenes, packages, quests, perks, messages and the rest. Each entry names the place in the
record, the condition in words and what the stage does to it. `--stage-checks all` lists every tested stage with its
counts. `--max` limits the records listed (default 100; 0 lists them all).

    sf-mod-check find MyQuest --stage-checks 10

From a made-up mod:

      stage checks: SQ_Quest [000801:SqBase.esm], stage 10
        QUST: 1 record
          SQ_Quest [000801:SqBase.esm], winner SqMod.esm
            Stages[0] (stage 10) LogEntries[1].Conditions: after SQ_Quest [000801:SqBase.esm] stage 10: true once stage 10 is done
            Objectives[0] (objective 10) Targets[0] (alias 0) Conditions: before SQ_Quest [000801:SqBase.esm] stage 10: true until stage 10 is done
    RESULT: FOUND 1 record; 1 record checks stage 10 of SQ_Quest [000801:SqBase.esm] (1 s)

With `all`:

      stage checks: SQ_Quest [000801:SqBase.esm], tested stages
        stage 10: 2 GetStageDone checks, in 1 record

What it can't do:

- It reads conditions, not scripts: a script that calls `GetStageDone` isn't listed.
- `GetQuestCompleted` and `GetQuestRunning` aren't listed, though a stage can change them.
- Condition forms are followed one level.
- A true or false is about the one check, not the whole record.
- A check whose quest is an alias, package data or empty is listed apart as "quest can't be told".
- A value that is a global is named, not worked out.

### What a leveled list can give: `find --odds` (since 0.36.1)

`--odds <level>` takes a leveled list (LVLI, LVLN, LVLB or LVLP) and a player level. It shows each result's chance, the
chance of nothing, and which plugin added each entry. It follows nested lists. It names the entries that can never
appear: the level is never reached, the chance is none, or the entry sits below one that always gives something in a
list that is read from top to bottom. The odds take every condition as true, and the entries that have one are named.
`--max` limits each part (default 20; 0 prints them all). A list that is marked deleted or can't be read is named in
the RESULT line and ends with exit code 1.

    sf-mod-check find MyLoot --odds 10

From a made-up mod:

      odds: LO_List [000805:LoBase.esm] LVLI at level 10, winner LoMod.esm (copies: LoBase.esm, LoMod.esm)
        the list gives one entry picked at random
        chance of nothing: 0%
        plugins (1):
          LoBase.esm: 2 entries of 2, 100% of what the list gives
        entries (2):
          1. 100%  LO_A [000800:LoBase.esm], level 1, count 1, from LoBase.esm
          2. 0%  LO_B [000801:LoBase.esm], level 20, count 1, from LoBase.esm; not now: its level 20 is above 10
        results (1):
          100%  LO_A [000800:LoBase.esm], 1 on average
    RESULT: FOUND 1 record; 1 result at level 10, 0% chance of nothing, 0 that can never appear, 0 with a condition (1 s)

What it can't do:

- It doesn't work out conditions. A global has its value from the plugins, not from a save.
- How the game rolls is assumed (equal chances in a pick-one list, a separate roll for each entry in a "Use All" list,
  and what happens when an entry gives nothing), and the output names each assumption it used. None was tested in the
  game.
- A max count above 1 that the entries can pass isn't worked out, and neither are filter keyword chances, a chance
  taken from a biome, "Allow Shift Up" or "Do All Before Repeating". The output says so when a list has them.
- It says what a list gives, not where the game uses the list.

### Where a name and parts come from: `find --template-chain` and `--npc-names` (since 0.36.1)

`--template-chain` takes an NPC or a ship (GBFM). It follows the record's templates and prints the record that really
supplies each part (stats, factions, inventory, keywords and so on), with the chain to it. A template that is a leveled
list lists every record it can give. For a ship it prints the name at each level and the one the record says to use.
`--npc-names` lists the name of every NPC in a plugin (`--plugin` with no record), a form list or a leveled NPC list.
It doesn't go with `--template-chain`, `--full`, `--layout`, `--raw-diff` or `--navmesh`.

    sf-mod-check find --plugin MyMod.esm --npc-names
    sf-mod-check find MyGuard --template-chain

From a made-up mod:

    NPC names in TcBase.esm
      TC_Guard [000803:TcBase.esm]: "Dock Guard" or "Dock Sergeant", from one of 2 records through the leveled list TC_Guards [000802:TcBase.esm]
      TC_One [000800:TcBase.esm]: "Dock Guard"
      TC_Two [000801:TcBase.esm]: "Dock Sergeant"
      Note: a script or a quest alias can give a placed character another name

      template chain: NPC TC_Guard [000803:TcBase.esm], winner TcBase.esm
        Name: from one of 2 records, through the leveled list TC_Guards [000802:TcBase.esm]
          "Dock Guard", TC_One [000800:TcBase.esm]
          "Dock Sergeant", TC_Two [000801:TcBase.esm]
        Its own: Traits, Stats, Factions, Spell List, AI Data, AI Packages, Model/Animation, Inventory, Script, Def Package List, Attack Data, Keywords, Reaction Radius, Combat Style
        Base Data: from one of 2 records
          TC_Guard [000803:TcBase.esm] -> TC_Guards [000802:TcBase.esm] (leveled list) -> TC_One [000800:TcBase.esm]
          TC_Guard [000803:TcBase.esm] -> TC_Guards [000802:TcBase.esm] (leveled list) -> TC_Two [000801:TcBase.esm]
        Note: a script or a quest alias can give a placed character another name
    RESULT: FOUND 1 record; 1 of 15 parts from a template (1 s)

What it can't do:

- The name follows Base Data, not Traits.
- Which name the game shows for a placed ship isn't proven in every case. A script or a quest alias can rename a placed
  character, and whether a leveled list's override name shows isn't proven.
- A biome marker template ends the chain: the planet's biome picks the creature.
- A partial copy of a ship isn't counted, and is named.
- List entries' levels, chances and conditions aren't weighed (that is `--odds`).

### Compare two item lists: `find --compare` (since 0.38.1)

`find <record> --compare <record>` compares two item lists entry by entry. Both records must be form lists, containers,
leveled lists or outfits, in any mix. It lists the entries only one of them has, and the entries both have with another
count, level, chance or condition, all by name. It says which entries moved, or that only the order differs. Give each
record as an EditorID, FormKey or console FormID. Only the lists are compared, not the records' other fields.

    sf-mod-check find MyLootSmall --compare MyLootLarge

From a made-up plugin:

    MyLootSmall [000804:MyBase.esm] LVLI
      defined in: MyBase.esm
      winner: MyBase.esm
      compare lists (first -> second):
        first:  LVLI MyLootSmall [000804:MyBase.esm], Entries in MyBase.esm: 3 entries
        second: LVLI MyLootLarge [000805:MyBase.esm], Entries in MyBase.esm: 3 entries
        only in the first list (1):
          entry 3: MISC MyMug [000802:MyBase.esm] "Mug", Level 1, Count 1
        only in the second list (1):
          entry 3: MISC MyKey [000803:MyBase.esm] "Old Key", Level 20, Count 1
        in both with other values, first -> second (1):
          entry 1: MISC MyCoin [000800:MyBase.esm] "Coin": Count 5 -> 50
        the same in both: 1 entry (--json lists them)
        notes (1):
          only the lists are compared, not the records' other fields
    RESULT: FOUND 1 record; LISTS DIFFERENT: 1 only in the first list, 1 only in the second, 1 in both with other values, 1 the same (2 s)

You can try it on our own [Astrid Reloaded](https://github.com/taosecurity/AstridReloaded/releases) 1.0.0. One of its lists has
large credit rewards where the game's own list for another mission type has small ones. These are the lines that differ:

    sf-mod-check find COM_Crew_GiveItemList_Assassination --compare COM_Crew_GiveItemList_Theft --plugin AstridCrew.esm

        only in the first list (1):
          entry 1: LVLI LL_Credits_Large_And_Change [27926B:Starfield.esm], Level 1, Count 1
        only in the second list (1):
          entry 1: LVLI LL_Credits_Small_And_Change [279269:Starfield.esm], Level 1, Count 1

- `--compare <plugin>`: give a plugin's file name, such as `MyPatch.esm`, to compare the list in that plugin's copy of the
  record with the winning one. The plugin must be in the load order. To compare one that is switched off, read it with its
  masters: `find <record> --plugin <path to MyPatch.esm> --compare MyBase.esm` shows MyBase.esm's list first and the
  patch's second. If the plugin you name has the winning copy itself, the report says that the list was compared with itself.
- `--field <list field>`: compare another list field, such as `Keywords`, entry by entry. The two records can then be of any
  type, and it goes with a plugin's name too.
- `--type` picks the record when an EditorID names several. The second record can still be of another type.
- Every entry is printed. With `--max` each part stops after that many and says how many more there are.
- `--json`: the lists are under `lists` in `compare`, the entries that are the same included.

Without `--every-field`, `--compare` looks only at lists. The RESULT line says `LISTS DIFFERENT`, `LISTS IN ANOTHER ORDER`, `LISTS THE SAME`, `LISTS NOT COMPARED` (a record is no
such list and `--field` names none, the plugin has no copy, isn't in the load order or couldn't be read in full, or the
record has no such list field; the line says which) or `LISTS NOT COMPARED IN FULL`. The exit code is 0 when the two
were compared, the same or not; 1 when one of them isn't found; and 2 when something couldn't be compared, or an
EditorID names several records. `--compare` doesn't go with the other views of a record. `--full` goes with it only
beside `--every-field`.

What it can't do:

- A list inside a list isn't opened: the entry is compared as that one record. Another form list can add its entries to a
  form list in the game (Add To List), and a script can add entries too. The report names such form lists, but doesn't count
  their entries. Scripts aren't read for this.
- A form list's conditional entries (the conditions on some of its entries) are a field of their own. A note names them, and
  `--field ConditionalEntries` compares them. Each is shown under the record it belongs to, with that record's number in the
  form list, and only its conditions are compared: an entry that only moved counts as the same.
- List entries that name no record (conditions, texts) are matched by their whole value, so a changed one shows once on each
  side. A link counts as the record it names, whatever masters its plugin has, also where the plugin stores it as a plain
  number or in a text: a gameplay option of a condition, a line's voice file, the forms in a perk activity's text.
- Two lists that repeat the same records too often (more than a million pairs to look at) are refused.
- A text that isn't in a localized plugin's string files can't be compared. The report names such entries under "not checked",
  and the exit code is 2.
- A plugin that can't be read in full may change a list without the tool seeing it. The report names it under "not checked",
  and the exit code is 2.
- `--field Components` names a component that Mutagen doesn't know as not compared, and the exit code is 2. The one
  exception is the ship builder's empty mark (`BGSCustomShipForm`) when both copies have it.
- Other data that Mutagen gives as plain bytes (some of an item's Components, for example), and a number of a condition
  function that the tool doesn't know, are compared as they are. If a FormID is in them, an unchanged entry can show as
  different in a plugin with other masters, and two entries that name different records can show as the same. A note names
  the cause in both cases.
- A line's voice file number (`WEMFile`) doesn't always say which light or medium plugin's file it is. Two such numbers count
  as the same when they can mean the same file, and a note names the entries where they can also mean two files.

### Compare every field of two records: `find --compare --every-field` (since 0.43.0)

`find <record> --compare <record> --every-field` compares every field of two records of one type. The EditorIDs of two
records aren't compared. Each value that differs is one line, with both values. The fields that are the same are named,
and with `--full` they are shown with their values. A plugin's file name after `--compare` compares every field of that
plugin's copy with the winning one.

Two keys of the game:

    sf-mod-check find LC044JailKey --compare LC044AccessBadgeFloor05 --every-field --plugin Starfield.esm

    LC044JailKey [22E16E:Starfield.esm] KEYM "Holding Cell Key"
      defined in: Starfield.esm (base game)
      winner: Starfield.esm (base game)
      compare fields (first -> second):
        first:  KEYM LC044JailKey [22E16E:Starfield.esm] "Holding Cell Key", the copy in Starfield.esm
        second: KEYM LC044AccessBadgeFloor05 [22F212:Starfield.esm] "Access Badge", the copy in Starfield.esm
          Name: "Holding Cell Key" -> "Access Badge"
          ObjectBounds.First: -0.075683594, -0.040893555, -0.0012512207 -> -0.08850098, -0.06518555, -0.00024938583
          ObjectBounds.Second: 0.06817627, 0.043518066, 0.009765625 -> 0.0881958, 0.06518555, 0.021102905
        the same in both (10): DirtinessScale, Transforms, XALG, Model, Keywords, Value, Weight, Flags, IsDeleted, MajorRecordFlagsRaw
    RESULT: FOUND 1 record; FIELDS DIFFERENT: 3 differences in 2 fields, 10 fields the same (27 s)

How to read a line:

- `Name: "A" -> "B"`: both records have the value, and it differs.
- `Keywords[0]: only in the first: ...`: the second record doesn't have it. `only in the second` is the other way round.
- `Keywords: moved from [0] to [2]: ...`: the same entry, in another place of the list.
- `Name: "Rock" (localized) -> "Rock" (one text for every language)`: the English texts are equal, but only one of the
  two plugins is localized, so players of other languages see another text.
- `Data: 1 (a whole number) -> 1 (a decimal number)`: the two fields hold different kinds of value, here in two game
  settings. Such fields are never called the same.
- `OffensiveMult: 24.6094% -> 24.7344%`: a share has as many decimals as it takes to tell the two apart.
- Entries of two lists are matched first where they are equal, then by what names them, such as an ID, an index, a name,
  or a record they link to. Entries that nothing names, and two lists of plain numbers of the same length, are matched by
  their place. A value for male and a value for female are compared by their place.

A line cuts a long value after 300 characters. `--max 0` prints it whole, and `--json` always has it whole. `--max <n>`
prints at most n differences. Without it, all are printed.

What couldn't be read is listed as `not checked:`, never as the same, and the exit code is then 2. A `note:` line says
when two values are written in two ways that the game takes for one, such as 0 and -0. Another says when a field holds
data that is known only as bytes or as a number, where a link can name another record in the other plugin. The lines of a
topic, the topics, branches, and scenes of a quest, the references and navmeshes of a cell, and the cells of a worldspace
are records of their own. They aren't compared, and a `note:` says so.

Two more notes are about data that has little meaning:

- `left out: LargeReferences, OffsetData, CellSizeData`: the Creation Kit makes these three fields of a worldspace anew
  when it saves, so they are never compared. The RESULT line then ends with, for example, `3 fields left out`.
- `Ranks: also differs in 42 places only in padding`: bytes that the game doesn't read, which Mutagen names Unused. They
  get a line of their own only when nothing else in the field differs.

Exit codes: 0 compared, whether the records differ or not; 1 one of the two isn't found; 2 something couldn't be
compared, or an EditorID names several records. The two records must be of one type. `--every-field` needs `--compare`
and doesn't go with `--field`.

With `--json` each match has `compare`: `compared`, `complete`, `equal`, and `fields`. `fields` holds `result`,
`complete`, `first`, `second`, `differences` (each with `field`, `path`, `first`, `second`, and `moved` for an entry that
only moved), `same`, `leftOut`, `notes`, and `notChecked`. With `--full` it also has `sameValues`. When nothing was
compared, it holds only `result`, `complete`, and `problem`, which says why.

### What needs a master: `find --needs` (since 0.43.0)

`find --plugin <plugin> --needs <master>` says why a plugin needs that master. It changes nothing. It lists:

1. the records of the master that the plugin overrides;
2. each field that links to a record of the master, with the field's place in the file where it is known, such as
   `VMAD, byte 166`, or `ATAV 2, byte 572` for a link in the text of a perk's activity;
3. apart from those, the numbers that may be links, for which `edit --drop-master` keeps the master too (for the first
   full master, mostly only when nothing else uses it, see below);
4. other places: a record that only the header's list of changed records or a group of the plugin names;
5. notes, such as another master that needs this one.

When it finds nothing to list, it tries `edit --drop-master` in memory, and says so if that refuses.

An example with our own DLC Start Control: Trackers Alliance 1.0.1:

    sf-mod-check find --plugin DLCStartControl-TrackersAlliance.esm --needs sfbgs003.esm

    sf-mod-check 0.43.0 find: what DLCStartControl-TrackersAlliance.esm needs from sfbgs003.esm
    links to records of sfbgs003.esm (3):
      QUST BejDLCSC_TRK_Quest [000800:DLCStartControl-TrackersAlliance.esm]: VMAD, byte 166 (ScriptObjectProperty.Object) -> QUST SFTA00 [00492D:sfbgs003.esm]
      QUST BejDLCSC_TRK_Quest [000800:DLCStartControl-TrackersAlliance.esm]: VMAD, byte 236 (ScriptObjectProperty.Object) -> QUST SFBGS003_MiscPointer [000CF2:sfbgs003.esm]
      QUST BejDLCSC_TRK_Quest [000800:DLCStartControl-TrackersAlliance.esm]: VMAD, byte 263 (ScriptObjectProperty.Object) -> QUST SFBGS003_MiscPointer [000CF2:sfbgs003.esm]
    RESULT: NEEDED: DLCStartControl-TrackersAlliance.esm uses sfbgs003.esm (0 overrides, 3 links, 0 numbers that may be links) (3 s)

| Exit code | RESULT | `needed` in `--json` |
|---|---|---|
| 0 | `NEEDED` (the plugin uses the master) or `MAY BE NEEDED` (only numbers that may be links) | `true`, or `null` for `MAY BE NEEDED` |
| 1 | `NOT NEEDED`: nothing uses the master, and `edit --drop-master` would drop it | `false` |
| 2 | `NOT SETTLED`, or a part of the plugin couldn't be checked | `true` when a use was found all the same, else `null` |

The numbers of the first full master's records, mostly Starfield.esm, have no digits in front, so every small count looks
like one. When something else uses that master, most of them aren't looked for. The RESULT line then says `numbers that
may be links not looked for, because small counts look like numbers of Starfield.esm's records`, or `more such numbers not
looked for` when some are listed.

At most 100 lines of each part are printed. `--max <n>` changes that, and `--max 0` prints all of them. `--needs` goes with
`--plugin` and no record. A name that isn't a master of the plugin, a master that can't be found, and an archive that
holds several plugins end with exit code 2, and the message says what to do.

With `--json` there are `plugin` and `needs`: `master`, `needed`, `overrideCount`, `linkCount`, `mayBeLinkCount`,
`overrides`, `links`, `mayBeLinks`, `elsewhere`, `notes`, `notChecked`, and `dropRefused`. Without
`--max`, `overrides`, `links`, and `mayBeLinks` hold at most 100 entries, and the other lists are whole. The counts are
always whole. `mayBeLinkCount` is `null` when those numbers weren't looked for and none is listed.
The output's own `result` is `found`, `not found`, or `not settled`. Each entry of `links` and `mayBeLinks` has
`record`, `subrecord`, `number`, `offset`, `field`, and `target`.

`clean` names `--needs` in its report when every master is still used, and `edit --drop-master` when it refuses because of
something that `--needs` lists.

### Look up many records in one run: `find --from` (since 0.36.1)

`--from <file>` looks up every record a text file names, in one load of the load order: an EditorID, FormKey or console
FormID on each line, with `#` comments. `--from -` reads standard input. Each record prints as a single `find` prints
it, and `--full` works too (it now goes with `--editorid-match` as well). The names that weren't found come last with
the reason, and the exit code is then 1. A name given twice prints once, and an EditorID that several records share
prints them all.

    sf-mod-check find --from records.txt

From a made-up mod, where `records.txt` holds a comment line, then `FF_Misc`, `FF_Keyword` and `FF_Gone` (the output
is shortened):

    FF_Misc [000801:FfBase.esm] MISC "Made-up Widget"
      defined in: FfBase.esm
      winner: FfBase.esm
      ...
    Not found:
      line 4: FF_Gone: no record has this EditorID
    RESULT: NOT FOUND (1 of 3 names; 2 records found for the others) (1 s)

`--from` doesn't go with a record, `--where`, `--fields`, `--tsv`, `--max`, `--versions`, `--refs`, `--layout`,
`--raw-diff`, `--navmesh`, `--stages` or the other one-record options. A console FormID is right only for the load
order it came from. With `--json` the `result` comes after the records, so a run that is stopped from outside leaves the
object open.

## Dialogue lines of one NPC: `sf-mod-check lines`

Use it to see which kinds of dialogue line an NPC speaks, and which kinds it still lacks next to a vanilla companion
(0.21.0). It reads your load order and changes nothing.

    sf-mod-check lines Companion_SarahMorgan
    sf-mod-check lines MyNpc --compare Companion_SarahMorgan
    sf-mod-check lines 000801:MyMod.esm --plugin "C:\Downloads\MyMod\MyMod.esm" --type "Combat / Hit"

    sf-mod-check lines <EditorID | FormKey | FormID> [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]]
                        [--data <Data folder>] [--extra-data <folder or archive>] [--compare <NPC>] [--type <name>] [--max <n>]
                        [--no-files] [--json] [--quiet] [--verbose] [--log <file>]
    sf-mod-check lines <EditorID | FormKey> --plugin <plugin file or archive> [--masters-dir <folder>]... [...]

- The NPC is given as for `find`: an EditorID, a FormKey or a console FormID (with `--plugin`, an EditorID or a
  FormKey). `--plugins`, `--mo2`, `--profile`, `--data`, `--extra-data`, `--plugin` and `--masters-dir` work as for `find`.
- **Which lines count.** A line is the NPC's when (in this order of "found by"): its **speaker** is the NPC; a
  **condition** names the NPC (`GetIsID`; a condition of the line's quest or dialogue group counts too); a **quest
  alias** the NPC fills is named by a condition (`GetIsAliasRef`); or a **scene alias** the NPC fills is given the
  line. A line whose own speaker or `GetIsID` names another NPC isn't this NPC's through a quest or scene alias. Conditions joined with OR are read as one group (0.24.0): `GetIsID <other NPC>` OR `GetIsAliasRef <an alias this NPC fills>` still counts for the NPC, because the alias may be the speaker; only an AND group whose every alternative is another NPC's `GetIsID` rules the NPC out.
  Lines for the NPC's **voice type** (`GetIsVoiceType`) are listed apart as **shared lines**, because any NPC
  with that voice type may say them (not a line whose own speaker or `GetIsID` names another NPC). A negated condition doesn't make a line the NPC's. A line with no speaker, no
  speaker condition and no scene alias is **generic**: any NPC may say it, so it is counted and not listed. The
  player's own choices in the NPC's scenes are counted apart and not listed.
- **Types.** Lines are grouped by their topic's Category and Subtype, such as `Combat / Hit` or `Misc / Idle`, with a
  count per type. `--type Combat` keeps one category; `--type "Combat / Hit"` keeps one type (letter case ignored).
  It filters the table and the RESULT line too.
- **Each line** shows its FormKey, topic EditorID, response number, text (cut at 200 characters), whether its voice
  file (`wem`) and lip file (`lip`, an `.ffxanim`) exist, its face (emotion) and how it was found. The files are looked
  for under `sound\voice\<plugin>\<voice type>\` in the plugin's own archives (`<plugin> - *.ba2`) and as loose files;
  `?` means unknown (the NPC has no voice type of its own). `--no-files` skips the look-up and is faster. When only an
  Xbox or PlayStation archive holds the files, they show `no` and a `note:` line names that archive (since 0.36.1).
- `--compare <NPC>`: count another NPC's own lines per type too, for example a vanilla companion, in a second column.
  A type the other NPC has and this NPC has no line of at all (own or shared) is marked `missing`. This is the
  coverage report: the `missing` types are the kinds of line still to write. A `--compare` NPC that can't be found is
  exit 2.
- `--max <n>`: list at most n lines (default 200; `--max 0` lists all). The counts are always complete.
- `--json`: one JSON object on stdout: `tool`, `version`, `query`, `npc`, `source`, `lines` (each with `info`,
  `topic`, `topicEditorId`, `category`, `subtype`, `response`, `text`, `emotion`, `foundBy`, `shared`, `wem`, `lip`,
  `quest` and `scene`), `counts` per type (`category`, `subtype`, `count`, `shared`, and with `--compare`
  `reference` and `missing`), `reference` (with `--compare`), `playerLines`, `genericLines` and `result`.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`. Memory is limited to 16 GB (exit 2 past it).

A real run on made-up plugins:

    > sf-mod-check lines LnNpc
    sf-mod-check 0.21.0 lines: LnNpc [000802:LnBase.esm] in 2 plugins
      voice type: LnVoice [000800:LnBase.esm] (female)

    its lines:
     Combat / Hit (2 lines)
      000800:LnAddon.esm LnHit r1 "Made-up addon ouch." wem yes, lip yes, (none), condition
      00080C:LnBase.esm LnHit r1 "Made-up ouch, overridden." wem yes, lip no, (none), condition
     Misc / Hello (1 line)
      00080A:LnBase.esm LnHello r1 "Made-up hello." wem yes, lip yes, Happy, speaker

    shared lines (voice type LnVoice: any NPC with this voice type may say them):
     Misc / Idle (1 line)
      000811:LnBase.esm LnIdle r1 "Made-up shared line." wem no, lip no, (none), voice type

    types (this NPC | shared):
      Combat / Hit        2      0
      Misc / Hello        1      0
      Misc / Idle         0      1
    RESULT: FOUND 4 lines of LnNpc (1 shared, 3 types) (1 s)

Exit codes: 0 the NPC was found (even with no lines), 1 not found, 2 couldn't run (a bad option, no load order, a
missing master or `--compare` NPC, a name that is another kind of record, one EditorID shared by several NPCs, or a
`--plugin` plugin whose dialogue can't be read in full). A run on a vanilla companion in a whole load order of 158 plugins takes about
45 seconds and under 1 GB of memory; one plugin with its masters takes a few seconds.

## An NPC's or quest's conversations as a tree: `sf-mod-check scenes`

Use it to read a conversation the way a player meets it, and to check it, without clicking through the Creation Kit's
scene windows (0.24.0). It reads your load order and changes nothing.

    sf-mod-check scenes Companion_MyNpc
    sf-mod-check scenes MyQuest --out MyQuest-scenes.md
    sf-mod-check scenes 000801:MyMod.esm --plugin "C:\Downloads\MyMod\MyMod.esm" --max 0

    sf-mod-check scenes <EditorID | FormKey | FormID> [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]]
                        [--data <Data folder>] [--extra-data <folder or archive>] [--hub <scene>] [--out <file.md>] [--json]
                        [--max <n>] [--quiet] [--verbose] [--log <file>]
    sf-mod-check scenes <EditorID | FormKey> --plugin <plugin file or archive> [--masters-dir <folder>]... [...]

- **What you give it.** An NPC (the scenes where a quest alias the NPC fills speaks, plus every scene those scenes jump
  to in the same quests) or a quest (all its scenes). It is an EditorID (letter case ignored), a FormKey or a console
  FormID; the load-order options work as for `find` and `lines`. Anything that is neither an NPC nor a quest is exit 2.
- **The tree.** One section per scene, with when it can start (its own conditions, in words). Each part is either what
  the NPC says (one line, or "one of these at random") or a table of the player's choices:
  `| You say | <NPC> answers | Then |`. Conditions on a line or choice are in words ("only after MyQuest stage 100",
  "only with the perk Charm", "30% of the time"); the stage's own note is in the stage table at the end.
- **The "Then" column** says where the talk goes after that line: "The conversation ends." (the line's End Running Scene
  flag), "Back to these choices.", "Back to part N.", "On to part N.", "Goes to <scene> (part "<name>").",
  "Back to the talk menu." or "The scene ends.". A line that names a part its scene doesn't have reads "Meant to jump
  to "<name>", a part that doesn't exist." (the `scene-phase-missing` error below). A choice with no spoken answer reads "(no spoken answer)" when
  the player line itself jumps, or "(the topic's own scene answers)" when the answer is a scene of its own.
- **The talk menu** is the scene that conversations keep coming back to. It is found, not named: in each quest it is the
  scene that the most other scenes jump to (a jump to any of its parts counts, because real talks return to the menu's
  choice part, not its first part), when at least two do. When two scenes tie (a menu and a submenu that jump to each
  other), the one that no other tied scene enters before its choices wins; if that leaves none or several, no menu is
  marked. `--hub <scene>` (an EditorID or FormKey) names it yourself when the guess is wrong.
- **Problems.** After the tree, five checks run on the scenes shown (a hint per rule follows, as in `check`):

  | Rule | Level | Finds |
  | --- | --- | --- |
  | `scene-phase-missing` | ERROR | A line starts a scene at a part name that scene doesn't have. Letter case doesn't count, but spaces do, and a wrong name sends the jump to the wrong place. It suggests the part whose name matches with spaces and case ignored. It also runs in `check`. |
  | `scene-no-exit` | WARNING | A choice part where every choice leads back to the same choices, so the player can't leave the conversation. |
  | `stage-gate-unset` | WARNING | A condition needs a quest stage done that nothing in the plugin sets (an INFO's or scene's set-stage value, a quest fragment, a script `SetStage` call). It becomes a NOTE when the plugin has `SetStage` calls with a number worked out at run time, or scripts that couldn't be read. Only quests the plugin itself adds. |
  | `stage-set-unchecked` | NOTE | A stage is set but no condition in the plugin reads it (scripts aren't searched, and the message says so). |
  | `scene-topic-unused` | WARNING | A Scene-category topic of the plugin, with at least one spoken line, that no scene action, player choice or NPC answer uses. |

  The stage and topic rules cover the plugin that adds the quest or topic, and only when it is in scope: official
  plugins are never covered, and with `--plugin` only that plugin is. The two scene rules cover every scene shown. A
  line whose Start Scene Phase is set but whose Start Scene is empty isn't a finding (the game ignores the name); the
  tree says so in a remark.
- **The stage table.** One table per quest the shown scenes touch: `| Stage | Author's note | Set by | Needed by |`.
  The note is the stage's log entry text ("(none)" if empty). "Set by" lists the lines, scene actions, fragments and
  scripts that set it ("nothing found" if none). "Needed by" lists "after: <scene>, part N" or "before: <scene>, part N"
  from the conditions ("nothing" if none). A stage that something sets but the quest doesn't have is listed with the
  note "(no such stage)". An official plugin's quest gets no table, and with `--plugin` neither does a master's quest.
  Since 0.37.1 a remark says so when such a quest has stages and its scenes are shown, and how to see them.
- `--plugin <file>`: read only that plugin and its masters, and show only the scenes it adds or overrides. For a quest
  or NPC of a master, that can be no scene at all. Since 0.37.1 a remark says how many scenes are left out and names the
  file to give to `--plugin` instead; for an NPC in scenes whose quest the plugin or another of its masters changes, it
  names the quest to look up in that file (with `--out`, stderr has these remarks too):

      > sf-mod-check scenes ScQuest --plugin AddScene.esm
      ...
      ## Remarks

      - 4 of the 5 scenes of ScQuest are left out: --plugin shows only scenes added or changed by AddScene.esm. To see them, give --plugin the file that adds them: ScBase.esm (4).
      - No stage table for ScQuest: ScBase.esm adds the quest, and --plugin covers only quests added by AddScene.esm. For its stages, give --plugin the file ScBase.esm.

- `--max <n>`: show at most n scenes (default 50; `--max 0` shows all). The problems and the stage table always cover
  every scene picked, not only the ones shown.
- `--out <file.md>`: write the tree to a Markdown file and print only a "Wrote ..." line with the counts, then the RESULT line. It can't be
  combined with `--json` (exit 2). Since 0.28.1 it refuses a mod file's name (such as `.esm` or `.ba2`), a file stream and a folder (exit 2).
  Since 0.29.0 it also follows links to the real file, refuses a program (`.exe`), an `.ini`, a loose asset (such as
  `.nif`, `.dds`, `.mat` or `.wem`) and an existing file whose first bytes are a plugin, archive, script, program or
  texture whatever its name, and refuses the file `--log` names (exit 2).
- `--json`: one object on stdout: `tool`, `version`, `query`, `kind` (`npc` or `quest`), `formKey`, `editorId`, `hub`
  (a list: one talk menu per quest, as found), `scenes` (each with `formKey`, `editorId`, `quest`, `conditions`, `words`
  and `parts`; each part has `index`, `name`, `conditions`, `words` and `steps`; each step has `type` (`says`,
  `choices` or `other`), `alias`, `speaker`, `random`, `lines` (each with `formKey`, `text`, `conditions`, `words`,
  `then`, `setsStage`, `goodbye`, `random`, `startScene`, `startPart`), `choices` (`player`, `answers`, `then`) and
  `text`), `remarks`, `problems` (`severity`, `rule`, `message`, `hint`, `record`), `stages` (`quest`, `stage`, `note`,
  `setBy`, `neededBy`), `unread` and `result` (`scenes`, `shown`, `errors`, `warnings`, `notes`). `--max` caps `scenes`
  (and `result.shown`), never `problems` or `stages`.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`. `--verbose` logs each scene picked and why, the talk menu
  chosen and its jump count, each rule's count and the timings.

A run on a made-up plugin (shortened):

    > sf-mod-check scenes MyQuest --plugin MyMod.esm
    # Conversations of MyQuest

    ## MyQuest_Talk

    Scene 000810:MyMod.esm (quest MyQuest). It can start only after MyQuest stage 10.

    Part 1 "OPENER".

    Hana says:

    - "Made-up greeting."

    Part 2 "ASKPHASE".

    Your choices:

    | You say | Hana answers | Then |
    | --- | --- | --- |
    | "Tell me about the ship." | "Made-up answer." [sets stage 20] | Meant to jump to "SHIPPART", a part that doesn't exist. |
    | "Never mind." | "Made-up goodbye." | The conversation ends. |

    ## Problems

    - ERROR scene-phase-missing: MyQuest_Talk: line 000820:MyMod.esm starts MyQuest_Ship [SCEN:000830:MyMod.esm] at the part "SHIPPART", which it doesn't have, so the jump doesn't go where it should. Did you mean "SHIP PART"?
    - HINT (scene-phase-missing): ...

    ## Stages of MyQuest

    | Stage | Author's note | Set by | Needed by |
    | --- | --- | --- | --- |
    | 10 | Talk to Hana. | the start stage flag | after: MyQuest_Talk |
    | 20 | Ship tour done. | 000821:MyMod.esm (on end) | nothing |
    RESULT: 2 scenes, 1 error, 0 warnings, 1 note (12 s)

Exit codes: 0 the NPC or quest was found (even with problems or no scenes), 1 not found, 2 couldn't run (a bad option,
no load order, a missing master, a name that is another kind of record, one EditorID shared by several records, or a
`--plugin` plugin whose dialogue or scenes can't be read in full). A run on one NPC with `--plugin` and Starfield.esm as
a master took about 25 seconds and 3 to 4 GB of memory (about 10 seconds of that is loading Starfield.esm).

## What a mod's quest stages do: `sf-mod-check skips` (since 0.43.0)

`skips` is for a mod that sets or skips the quest stages of the game. It lists what the stages do that the mod sets.
It also lists what the player misses of the stages that never run. It writes no plugin and changes nothing in the mod or
the game.

    sf-mod-check skips <mod>... [--plugins-from <file>] [--like <quest>] [--answers <file>] [--strict] [--objectives] [--partway]
                             [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

The mod is a plugin, a folder that holds the mod, or a release zip (`.zip`, `.7z`, or `.rar`). For a plugin in the
game's Data folder, only its own archives and the scripts on records are read as the mod's. A zip or a folder that holds
only the mod avoids that. Several mods are read one after the other, each by itself
([Check several plugins in one run](#check-several-plugins-in-one-run-since-0440)).

| Option | What it does |
|---|---|
| `--plugins-from <file>` | Also reads the mods that this text file names, one path on each line. |
| `--like <quest>` | Also lists what another quest does and the mod doesn't. Give its EditorID or FormKey, such as `MQ401`, which skips the start of the main quest itself. |
| `--answers <file>` | Reads your answer to each lasting effect from a file. With several mods, an answer counts for every mod that it fits. |
| `--strict` | Ends with exit code 1 when a lasting effect has no answer. |
| `--objectives` | Also lists, in `left-undone`, the objectives of a quest that is over that only a stage that never runs would complete, fail, or hide. One that the mod itself completes, fails, or hides isn't listed. |
| `--partway` | For a mod that can start in the middle of a quest: `left-undone` also looks at what stages that never run do, as if the player had played them. A quest that the mod only completes then counts as started, so its start stages run, and a quest that is stopped runs its stop stages even when nothing starts it. |

`--data`, `--masters-dir`, `--json`, `--quiet`, `--verbose`, and `--log` work as in the other commands.

**What it reads.** It finds each `SetStage`, `SetStageNoWait`, `Start`, `Stop`, and `CompleteQuest` in the mod's compiled
scripts that works on a quest that the mod doesn't add. Stages that the mod's own dialogue and scenes set on such a
quest count too. A stage that runs can set more stages, in the same quest or in another one, and those are followed. The
quest's record names the stages that run when it starts and stops. A block that a stage runs only after another stage is
done is left out when that other stage never runs.

A quest that the mod completes counts as over. When neither the mod nor a stage that runs starts it, its line says
`nothing here starts it`. The player may have started it, and the tool can't tell.

**The lists.** Each line names the quest, its stages, and the call. Some lines also say why they are there. Scenes,
moves, music, tutorials, and objectives are counted and not listed. A change of an array or struct counts as a tutorial
when its field, or what holds it, has "Tutorial" in its name.

| List | What is in it | How it is answered |
|---|---|---|
| `left-undone` | A door locked, a thing blocked, hidden, or shown, a faction joined or left, or an item, keyword, or perk given, that only a stage that never runs puts right, and a lock that no stage of the quest opens. It looks only at quests that are over. | By a line that starts with its name |
| `never-opened` | What only a stage that never runs unlocks, unblocks, or opens, and the factions and perks that it gives the player | By a line that starts with its name |
| `takes-player` | A stage that runs and moves the player or fades the screen, itself or in a scene that it starts | By a line that starts with its name |
| `talks-to-player` | A stage that runs and starts a scene where the player chooses lines, or a scene that isn't there | By a line that starts with its name |
| `still-waited-for` | A stage that never runs, and that dialogue, scenes, or packages of other quests ask for | By a line that starts with its name |
| `also-done` | Everything lasting that the stages that run do, with calls of a parent script's function and changes of arrays and structs | By a line with or without its name |
| `like-does` | What the quest of `--like` does and the mod doesn't | By a line with or without its name |
| `done-twice` | What adds up when it is done twice, such as items given and functions of scripts, done by the mod and a stage, or by two stages | By a line with or without its name |
| `skipped` | For a quest that is over: everything lasting that its stages that never run would do, except what the mod or a running stage does too, or another skipped stage undoes | By a line with or without its name |
| `pays-reward` | What the stages that run pay, for the mod's page | It needs no answer |

**The answers file.** It has one answer a line, which is a quest, its stages, and your reason. `#` starts a comment.
Stages are written as `10`, `10-200`, or `10-200,300`. A line of the first five lists needs an answer that starts with the
list's name, so a broad answer can't hide it.

    MQ102 10-820 the player never boards the ship
    left-undone RI01 500 the door stays locked on purpose

A line of the report is answered when your answers cover all its stages. An answer for some of them counts too: the line
stays open and says which stages have none yet, such as `(stage 30 still has no answer)`. An answer that matches nothing
gets a `WARNING` with its line number. With several mods, this is an answer that no mod matches. On our own mod Fresh Start 0.9.6 with `--like MQ401`, 72 answers cover all 1,112 effects.

**An example.** The command below reads our own mod Faction Quest Completion - Trackers Alliance - Starjacker 1.2.0. The output is shortened, and `...` marks what was left out.

    sf-mod-check skips FactionQuestCompletion-TrackersAlliance-Starjacker-1.2.0.zip

    skips: FactionQuestCompletion-TrackersAlliance-Starjacker-1.2.0.zip: 3 scripts read, 4 calls on quests
      ...
      SFTA00 [00492D:SFBGS003.esm]: the mod starts it, sets stages 200, 1901, 1902, 2000; then stages 100, 10000 run too; 78 of 87 never run
      not read: SFTA00 [00492D:SFBGS003.esm]: what its script defaultquestdistancecheckscript does when a stage is set (OnStageSet)
    ...
    never-opened: what only a stage that never runs unlocks, unblocks or opens, and the factions and perks it gives the player: 1
      WARNING SFTA00 [00492D:SFBGS003.esm] stage 1375: SetOpen(True) on alias 78 LivingQuartersDoors: no stage that runs does it
    ...
    pays-reward: what the stages that run pay, for the mod's page: 1
      NOTE SFTA00 [00492D:SFBGS003.esm] stage 2000: pays 300 experience (XPRewardMiscQuestLarge [0DF3E2:starfield.esm]), ...
    ...
    RESULT: LISTED (84 lasting effects, 0 with an answer, 84 without; 3 quests, 5 things not read)

A listed line isn't a fault by itself. Many are harmless, and you decide.

**Exit codes and the last line.** Exit code 0 means that the effects were listed. The RESULT line says `LISTED`, or
`ALL ANSWERED` when no effect is without an answer. When something couldn't be read, it says so there too, as in
`ALL ANSWERED, BUT 10 THINGS NOT READ`. With `--strict`, an effect without an answer gives `FAIL` and exit code 1. Exit
code 2 means that it could not run, and the RESULT line says `CANNOT LIST`. That happens, for example, with a mod that
can't be read, a bad answers file, an unknown `--like` quest, one of the game's own plugins, or no mod.

**`--json`** prints one object for each mod, with `tool`, `version`, `mod`, `result`, `open`, `like`, `quests`, `calls`, `notRead`,
`notReadCount`, `lines`, and `answersWithoutMatch`. `result` is `listed`, `all answered`, or `fail`, and it says only
whether the effects have answers. So look at both `open` and `notReadCount`. Each entry of `lines` has `list`, `quest`,
`formKey`, `stages`, `effect`, `why`, `counted`, `answers`, and `unanswered` (the stages with no answer yet). A run that can't start gives `tool`, `version`,
`result` (`cannot run`), and `error`.

### What `skips` can't tell

The command reads records and compiled scripts, and it doesn't run the game. These are its limits.

- **Some scripts of a quest aren't read.** What a quest's scripts do when a stage is set (`OnStageSet`) isn't known. Each
  such script is named as `not read`. Some quests do all their work there.
- **`--strict` doesn't fail on what couldn't be read.** Read the `not read` lines yourself.
- **Scenes and dialogue are mostly not read.** What they do isn't listed, unless a stage that runs starts the scene. A
  stage that a scene or a line of dialogue of the game sets isn't counted as run.
- **A stage's call into another script is followed one function deep.** What that function calls in turn isn't.
- **Scripts that the mod doesn't ship aren't followed.** Each function of one that the mod calls and that can set a
  stage is named as `not read`. Others are counted in one line, as functions that `set no stage themselves`. Such a
  function can still lead to a stage: through a timer that it starts, a story event that it sends, or a script that
  can't be read. Functions that only read aren't counted.
- **A call through a base script that the mod ships loses its values.** When the function gets a quest or stage that way,
  it is listed as `not read`, with the words `given by the caller`. This is so even when the number stands in the call,
  and the line names neither that number nor the script that calls.
- **Two sides of an `If` that call through such a base script aren't told apart,** and no line says so. What only one
  side leaves undone isn't listed then.
- **In the Data folder, a loose base script of the mod counts as one that the mod doesn't ship.** The same goes for a
  loose script that is on no record. Give the mod's own folder or zip.
- **`CallFunction` with a name that isn't written there isn't followed.** The line names the functions when the script
  gives their names.
- **The order of things isn't known.** A scene may move the player and the mod may move the player back. `takes-player`
  still lists the stage, and it says where the mod moves the player too.
- **Tests in scripts aren't judged.** Both sides of an `If` count. A thing can be listed as done twice although a test
  prevents it. When the two sides set different stages of one quest, `left-undone` and `never-opened` also look at each
  side alone.
- **Only one quest's later stages are named.** "Only stage N would undo it" speaks of the stages of that quest. The tool
  also looks at what the mod does and at the stages that run in other quests.
- **`--objectives` doesn't look at the order inside a stage.** An objective that a stage shows after it ends all
  objectives counts as ended. One that the mod itself completes, fails, or hides isn't listed, also when a later run of
  the quest shows it again.
- **`still-waited-for` leaves small cases out of its lines.** It lists a stage when a scene that the player can't leave
  can still start, or when ten records or more can never be used and at most a fifth as many ask that the stage not be
  done. The others are only counted.

## Archives as input (since 0.26.0)

`find`, `conflict`, `lines`, `scenes`, `overrides` and `summary` take a mod archive (`.zip`, `.7z` or `.rar`, any letter
case) anywhere they take a plugin file with `--plugin`, or an extra folder with `--extra-data`. Nothing has to be
installed or unpacked by hand. Since 0.43.0 `skips` also takes one as its mod:

    sf-mod-check find --plugin "C:\Downloads\SomeMod-1.0.zip"
    sf-mod-check conflict --extra-data "C:\Downloads\SomeMod-1.0.zip"
    sf-mod-check summary "C:\Downloads\SomeMod-1.0.7z"

- **How it is read:** the archive is unpacked into a temporary folder that only this run uses, and the folder is deleted
  when the run ends (also after an error). Nothing is written next to the archive. `find`, `overrides` and `summary` write
  only the plugins (`.esm`, `.esp`, `.esl`) and their strings (loose `.strings` files and the `.ba2` files other
  than texture archives, so a localized plugin's names and texts are read) and, since 0.30.0, loose compiled scripts
  (`.pex`, which `find --stages` reads); `conflict`, `lines` and `scenes` also write the other files, because they
  look up textures, sounds, voice and lip files and scripts in the archive's `.ba2` files and loose files. `patch` and `voice-lines` don't take an archive (exit 2, with what to give
  instead: the folder; for `voice-lines`, the unpacked plugin file).
- **The same guards as `triage`, `release` and `diff`:** every entry is checked, even one that isn't written. An
  entry that would land outside the temporary folder (`..`, a rooted path, a drive letter), a name given twice, a name
  Windows would change, an archive with more than 200,000 entries or more than 12 GB unpacked, an entry that unpacks
  past its declared size, and a password-protected archive are all refused (exit 2, with the reason). Links are never
  followed. A password-protected entry in a zip is refused by name (since 0.26.0; before, it failed with the decoder's
  message).
- **Where the plugins sit:** the plugins must all be in one folder inside the archive: the top, `Data\` or
  `<ModName>\`. An archive with no plugin is refused. An archive whose plugins sit in more than one folder (an installer
  with options, such as a FOMOD) is refused too, with the advice to unpack it and give the folder you would install, or
  the plugin itself.
- **`--plugin <archive>`:** the archive's plugins and their masters are the load order. Masters are looked for in the
  archive's folder, then in each `--masters-dir`, then in `--data`. An archive with several plugins loads them all, a
  plugin that is another's master first, and the one that comes last is treated as "the plugin" (the one a FormKey is read from; `find` with no record
  and `scenes` cover every plugin of the archive that loaded, as `find --where` does); a note on stderr says so. A plugin of such an
  archive whose master isn't found (an optional patch for a mod you don't have) is left out with a note on stderr, and
  the rest run; if every plugin is left out, the run stops (exit 2).
- **`--extra-data <archive>`:** the archive's files win over the Data folder's, as a folder's do. A plugin in the
  archive that Plugins.txt doesn't list (a downloaded mod isn't installed yet) is read as the last plugin of the load
  order, with a note on stderr naming it. A plugin that is already active keeps its place. A folder given to
  `--extra-data` works as before.
- `--verbose` or `--log <file>` records the temporary folder, each archive's entries and plugins, and its removal.

A `.7z` or `.rar` is read by a separate unpacker from a zip, with the same guards. The tests have no real `.rar` (no free
tool writes one); they use a zip named `.rar`, which takes the same unpacker path.

## Records that more than one mod changes: `sf-mod-check overrides`

Use it to see where mods collide: it lists the records that two or more **non-official** plugins hold, by record type.
A record counts when a mod overrides it, or when a mod's own new record is overridden by another mod. The official
plugins (`Starfield.esm`, the DLCs, the Creations by Bethesda) are never counted: a record only the game and one mod
hold is not a collision. It reads your load order (or the plugins and archives you name) and changes nothing.

    sf-mod-check overrides
    sf-mod-check overrides --type DIAL,INFO
    sf-mod-check overrides --plugin "C:\Downloads\A-1.0.zip" --plugin "C:\Downloads\B-1.0.zip"
    sf-mod-check overrides --records "C:\temp\records.txt"

    sf-mod-check overrides [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] | --plugin <plugin or archive> ...]
                           [--data <Data folder>] [--extra-data <folder or archive>] [--masters-dir <folder>]...
                           [--type <SIG>[,<SIG>...]] [--min <n>] [--records <file>] [--max <n>]
                           [--json] [--quiet] [--verbose] [--log <file>]

- **The load order:** as for `conflict` and `find`: `--plugins`, `--mo2`, `--profile`, `--data` and `--extra-data`, by
  default the game's own Plugins.txt and Steam's usual Data folder.
- `--plugin <plugin or archive>` can be given **more than once** (only here): compare mods that aren't installed, such
  as a folder of downloaded zips, with no Plugins.txt. The order is each input's masters, then the input, in the order
  given. Masters are looked for in the input's own folder, then in the other inputs' folders, then each `--masters-dir`,
  then `--data`. When two inputs hold a plugin of the same name (two versions of one mod), **the later one is used** and
  the earlier is left out. An input that can't be used (a master not found, a header that can't be read, an archive that
  is refused or holds no plugin) is left out too. Of an archive with several plugins, one whose master isn't found (an
  optional patch for a mod you don't have) is left out alone, named as `Patch.esp (from Mod-1.0.zip)`, and the
  archive's other plugins are used. Each left-out input or plugin is named, with the reason, on stderr, on stdout
  (`left out:`) and in `--json` (`leftOut`), and the rest run. A path that doesn't exist, or is a folder, still stops the
  run (exit 2), so a typo is loud. With one `--plugin`, a missing master stops the run, as in `find`, unless it is one
  plugin of an archive with several: that plugin is left out and named the same way.
- `--type <SIG>[,<SIG>...]`: keep only these record types, four-letter signatures such as `DIAL,INFO`. An unknown one
  stops with exit 2 and the list of known ones.
- `--min <n>`: list a record when at least this many non-official plugins hold it (default 2).
- `--records <file>` ("who edits these"): a text file with one FormKey (`064F3C:Starfield.esm`) or console FormID
  (`0001295A`) per line; blank lines and lines starting with `#` are skipped, and a line that is neither is refused with
  its number. Each record is looked up in the plugins that can hold it, so a short list is fast. The official copies
  are listed too (marked `(official)`), so you see the whole chain, but only non-official plugins count for `--min`,
  which is 1 by default here. A record nobody holds is listed under `not found:`. A console FormID with `--plugin`
  is refused, as in `find`.
- `--max <n>`: list at most this many records (default 200; 0 lists them all), then a line that counts the rest.
- `--json`: one object; the keys are `tool`, `version`, `loadOrder` (`source`, `plugins`), `filter` (`types`, `min`,
  `records`), `total`, `shown`, `byType`, `records` (each: `formKey`, `editorId`, `type`, `origin`, `holders` with
  `plugin`, `adds`, `official`, and `winner`), `notFound`, `leftOut` (`input`, `why`), `unread` (unreadable groups,
  load-order problems and records not read in full) and `result` (`found`, `none` or `cannot run`, with `error`).

A made-up run on three downloaded zips, each overriding records of the base game:

    sf-mod-check overrides --plugin A-1.0.zip --plugin B-1.0.zip --plugin C-1.0.zip
    sf-mod-check 0.26.0 overrides: records held by 2 or more non-official plugins, in 4 plugins (3 --plugin inputs (A-1.0.zip, B-1.0.zip, C-1.0.zip) and their 1 master)
    KYWD (2 records)
      000800:A.esm A_New: A.esm (adds), B.esm (wins)
      000800:Starfield.esm S_A: A.esm, B.esm, C.esm (wins)
    MISC (1 record)
      000803:Starfield.esm S_Misc: A.esm, B.esm (wins)
    RESULT: 3 records held by 2 or more non-official plugins (KYWD 2, MISC 1)

Each line is one record: its FormKey and EditorID, then the plugins that hold it in load order. `(adds)` marks the plugin
that created the record, and `(wins)` the last holder among the mods, the copy the game uses unless an official plugin that loads later also holds the record (official plugins are not counted). A record is found by its FormKey, so a mod
that gives a record a new FormKey isn't a collision. Exit codes: 0 records listed, 1 none matched, 2 couldn't run.

## What one plugin adds and changes: `sf-mod-check summary`

Use it to see what a mod does before you install it, or to describe it. It reads one plugin (or the plugins of an
archive) and its masters and changes nothing.

    sf-mod-check summary MyMod.esm
    sf-mod-check summary "C:\Downloads\SomeMod-1.0.zip" --max 10
    sf-mod-check summary MyMod.esm --masters-dir "C:\Downloads\SomeOtherMod" --json

    sf-mod-check summary <plugin or archive> [--data <Data folder>] [--masters-dir <folder>]... [--max <n>]
                         [--json] [--quiet] [--verbose] [--log <file>]

- **The input** is one plugin (`.esm`, `.esp`, `.esl`) or one archive (`.zip`, `.7z`, `.rar`). Masters are looked for in
  the plugin's own folder, then in each `--masters-dir`, then in `--data` (default: Steam's usual Data folder); a missing
  master stops the run. An archive with several plugins gets one summary per plugin, in load order; one of them whose
  master isn't found is left out with a note on stderr and named in a `left out:` line, the RESULT line and `--json`'s `leftOut`, as for `--plugin <archive>` above. `--plugin`,
  `--plugins`, `--mo2`, `--profile` and `--extra-data` are refused with what to give instead.
- **What it says** for each plugin:
  - its name and style (full, medium or light) and its masters in the order the header lists them, each with its style and
    where it was found;
  - the records it holds, per record type: new, overrides, and how many of the overrides are deleted, largest first;
  - the **ITMs**: overrides identical to the master's version, per type, with examples. Overrides whose master version
    has no record of the same type, or can't be compared, are counted separately;
  - the **changed fields**: for the overrides that differ from the master's version, each top-level field and how many
    overrides change it, with examples written as `<FormKey> <EditorID>: <master value> -> <plugin value>` (a value is cut
    to 120 characters). Since 0.40.0 two values that have more than their first 40 characters in common are shown from just
    before their first difference, with `...` at the start. A field that a partial form leaves out isn't counted. Since 0.40.0 a field that a master's partial form
    leaves out is compared with the copy before it, which is the value the game has. `find --versions` can still list a
    `Name` that `summary` doesn't, when only the translations differ and the English text is the same. Since 0.38.0 the script property values of partial
    quests aren't either, because sf-mod-check counts them as not used by the game (Traps, ["Partial forms"](#traps-wrong-answers-with-no-error)): they are listed under
    `Not used by the game` (`--json`: `unusedScriptProperties`, only when there are any). A field Mutagen doesn't know, such as a spell's
    MDOB, is listed by its four letters with its bytes as hex (since 0.37.0 the size and the first bytes that differ when it is longer than 64 bytes), and only when nothing else in the record changed (0.36.1);
  - the **cells touched**: each worldspace, and the interiors, with the cells the plugin has a record in or a record
    under, and how many records are in each; and the **placed references** there (new, overrides, deleted overrides), counted
    by the record type of their base (`STAT 700, NPC_ 20`). A base that is found in no plugin counts as `(base not
    found)`.
- `--max <n>`: the examples listed per type and per field (default 5) and the cells listed per worldspace (default 20 in
  the text); 0 lists them all. `--json` always lists every cell.
- `--json`: one object with `tool`, `version`, `plugins` (each: `name`, `style`, `fromArchive`, `masters`, `records`, `types`,
  `itms`, `changedOverrides`, `fields`, `worldspaces`, `interiors`, `unread`, `pastMasterList`, `readWarnings`),
  `loadOrderProblems`, `recordsNotRead` (0.36.0; texts), `leftOut` (0.29.0; each: `input`, `why`; empty unless a plugin of an archive was left out) and
  `result` (`done` or `cannot run`, with `error`). `pastMasterList` (0.29.0) has `count` and
  `examples` (`formId` as stored, `type`, `editorId`) for records whose master index is past the end of the master list.
  `readWarnings` (0.29.0) lists the WARNING texts for a layout Mutagen can't read that was read anyway (see **read**
  under the checks); it is empty for almost every plugin.
- A record whose master index is past the end of the master list (for example index 03 in a plugin with two masters)
  is counted as new, as xEdit (which calls it a HITME) and Mutagen read it, and a `WARNING:` line after the record
  types says so and that how the game reads it is not proven; the RESULT line adds `1 record past the master list`.
  The WARNING also says that Starfield numbers full, medium and light masters separately (since 0.35.0), and `triage`
  counts such a record as new, as `summary` does.
- A plugin with a stored-traversals component that has no `STRD` field, or with interior cells outside a block group,
  is read anyway, with a `WARNING:` line for each (0.29.0; see **read** under the checks). Before 0.29.0 the summary
  stopped part way and listed those record groups under `not read`.

A made-up run on a small plugin:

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

Exit codes: 0 the summary was made, 2 couldn't run (a missing file or master, an unreadable plugin, a refused archive).
The `summary` is what a plugin holds, not a verdict: a deleted record or a changed value can be intended.

## The text a plugin adds or changes: `sf-mod-check text`

Use it to read what a player will see in a mod (book pages, message and terminal text, item and quest names,
dialogue) without the mod's download page. It reads one plugin (or the plugins of an archive) and its masters and
changes nothing (0.28.0).

    sf-mod-check text MyMod.esm
    sf-mod-check text "C:\Downloads\SomeMod-1.0.zip" --type BOOK,MESG
    sf-mod-check text MyMod.esm --json --out MyMod-text.json

    sf-mod-check text <plugin | archive> [--data <Data folder>] [--masters-dir <folder>]... [--type <SIG>,...]
                      [--export <new table> [--language <code>]] [--json] [--out <file>] [--quiet] [--verbose] [--log <file>]

- **The input, masters and refusals** are the same as for `summary` above: one plugin or archive, masters found in the
  plugin's folder, each `--masters-dir`, then `--data`; `--plugin`, `--plugins`, `--mo2`, `--profile` and `--extra-data`
  are refused. An archive with several plugins gets one section per plugin, in load order.
- **Which strings:** every value the game translates, at any depth of a record, each named by its field path
  (`Name`, `Responses[0].ResponseText`). A **new** record lists all its strings. An **override** lists only the strings
  it changes, each with the master's text as `was:`; a string the master has and the override clears or leaves out
  shows as `(no text)` (in `--json`, an empty `text`), except in a partial form (a record flagged so),
  whose left-out fields sf-mod-check takes from the master, and in a localized plugin, where a string whose string file
  is missing reads as empty too. When the winning master version is itself a partial form, `was:` takes each field it
  leaves out from the version under it, as the game does. List entries (message buttons, quest stages) are matched by their text, so an entry
  an override adds or leaves out lists only that entry. An override that changes no string is left out, and so is a
  deleted one. An override whose master has no record of that type is listed in full and marked `no master`.
- **Localized plugins** are read from their string files (`Strings\<plugin>_en.STRINGS`, `.DLSTRINGS`, `.ILSTRINGS`,
  loose or in the plugin's own BA2), in English when listed. Since 0.41.0 `--export` can read another `--language`. If a localized plugin's strings all read empty, a `WARNING` says its
  string files weren't found; if the strings of a localized master's versions all read empty, a second `WARNING` names
  each such master: its string files weren't found, so no `was:` text could be shown from it.
- `--type <SIG>,<SIG>`: only these record types (an unknown signature is refused). `--json`: one object with `tool`,
  `version`, `result`, `plugins` (each: `name`, `localized`, `fromArchive`, `warning`, `masterWarning`, `records` with `type`, `formKey`,
  `editorId`, `kind` (`new`, `changed` or `no master`) and `strings` with `field`, `text` and, for a changed
  record, `was`), `unread`, `loadOrderProblems` and `recordsNotRead` (0.36.0). `--out <file>` writes the text (or the JSON) to a file, replacing it,
  and prints only the counts; it refuses a plugin, BA2, archive, string-file, script or DLL extension (`.esm`, `.esp`,
  `.esl`, `.ba2`, `.zip`, `.7z`, `.rar`, `.strings`, `.dlstrings`, `.ilstrings`, `.pex`, `.psc`, `.dll`), also with the trailing dots or
  spaces Windows drops from a name (`MyMod.esm.`), a name with a colon (a file stream) and an existing folder, so a typo can't
  overwrite a mod (exit 2). Since 0.29.0 it also follows links to the real file, refuses a program (`.exe`), an
  `.ini`, a loose asset (such as `.nif`, `.dds`, `.mat` or `.wem`) and an existing file whose first bytes are a
  plugin, archive, script, program or texture whatever its name, and refuses the file `--log` names. Control
  characters in a string are shown as visible escapes.
- `triage` doesn't list text: it reads plugins without their masters, so it can't tell new text from unchanged text.
  Run `text` for that.

A made-up run:

    sf-mod-check text Camp.esm --type MESG
    sf-mod-check 0.28.0 text of Camp.esm and its 1 master

    Camp.esm (2 strings in 1 record)
      MESG (1 record, 2 strings)
        MESG CampNotice [000801:Camp.esm] new
          Name: Camp Notice
          Description: The hall is closed until spring.
    RESULT: text: 2 strings in 1 record (1 new, 0 changed) in Camp.esm

Exit codes: 0 listed (also when nothing is found), 2 couldn't run.

### Translation tables: `text --export` (since 0.37.0)

`text <plugin> --export <new table>` writes every text of a plugin to a table for translation, also those an override
keeps from its master. Fill in the Translation column, then `edit <plugin> --import-text <table> --out <new plugin>`
puts the texts into a new plugin. Since 0.41.0 `--export` also reads a localized plugin, in one `--language` (`en`, the
default, `de`, `es`, `fr`, `it`, `ja`, `pl`, `ptbr`, or `zhhans`). `edit --import-text` refuses a localized plugin, and
[`localize --import-text`](#move-texts-into-string-files-or-back-sf-mod-check-localize-since-0410) takes its table.

    sf-mod-check text MyMod.esm --export MyMod.tsv
    sf-mod-check edit MyMod.esm --import-text MyMod.tsv --out MyMod-fr.esm

- **The columns** are FormKey, Type, EditorID, Field, Number, Original and Translation. The table of a localized plugin
  has one more, Language, the language of the originals. A table without it counts as English. The file is tab-separated
  UTF-8 with a BOM. An existing file is never replaced, because it can hold a translation.
- **In a spreadsheet,** take the columns as text, because it can take a text that starts with `=`, `+` or `-` for a
  formula. Save it as CSV UTF-8 or Unicode Text; both come back.
- **Not exported:** a text whose field isn't sure (or a script field Mutagen can't read) gets a `WARNING` and can't be
  imported.
- **Import** looks only at rows with a translation. One wrong row (a record or field the plugin doesn't have, an
  original that isn't the plugin's text, a text given twice) refuses the whole table and names the line. Line break
  kinds aren't compared, and a translation gets the original's.
- **How texts are stored:** as Windows-1252, as the Creation Kit writes them. One letter that Windows-1252 lacks makes
  all new texts UTF-8, with a `WARNING`, because how the game reads those isn't proven.
- **One run:** only with `--set-light`, `--set-medium`, `--set-author`, `--set-description`, and `--rename-editorids`.

`--json` of the export has `tool`, `version`, `result`, `plugin`, `export`, `texts`, `records`, `notExported`,
`loadOrderProblems` and `recordsNotRead`. Since 0.41.0 it also has `language`, which is null for a plugin that isn't
localized.

### Typos and wording slips: `text --lint` (since 0.36.1)

`text <plugin> --lint` looks for slips in the text players read: common misspellings, doubled words, a space before
punctuation, brackets that don't match, and straight and curly quotes mixed. `--lint-only <rule>,...` picks rules;
`title-case` (capitals inside quest objectives that aren't names in the plugin or its masters) runs only when named
there. `--lint-rules <file>` adds your own words and patterns, one rule per line (`#` starts a comment):

    word: On/Off | say Enable or Disable
    pattern: \([^)]*\) | no parentheses in game text
    allow: Galdor

Every finding is a warning (exit 0). With `--lint-fail` a finding is exit 1, and exit 2 means there was no finding but
something couldn't be checked. `--max` limits the rows of each list (default 100; 0 lists them all).

    sf-mod-check text MyMod.esm --lint --lint-rules words.txt

From a made-up mod, with the rules `word: maps | say charts` and two more:

    rules-file (1):
      Mod.esm: BOOK M_Book [000800:Mod.esm] Text: "maps": say charts; text: "They took thier maps to the the cove."
    misspelling (1):
      Mod.esm: BOOK M_Book [000800:Mod.esm] Text: "thier": did you mean "their"?; text: "They took thier maps to the the cove."
    doubled-word (1):
      Mod.esm: BOOK M_Book [000800:Mod.esm] Text: "the the": the word is there twice; text: "They took thier maps to the the cove."
    Rules: misspelling, doubled-word, space-before-punctuation, brackets, mixed-quotes, and 2 rules from the rules file.
    RESULT: WARNINGS (3 findings in 9 strings)

A string that can't be read is a `not read:` line, in plain `text` too.

What it can't do:

- It isn't a spelling checker: it knows about 190 common slips, not every word, and no grammar.
- The built-in rules know English only. Text that looks like another language is counted, not judged.
- An override is judged on the strings it changes.
- `title-case` doesn't know the names of the whole load order or of interior cells. Use `allow:` for the rest.
- Text made to look garbled, such as an encrypted slate, sets off the brackets rule.
- A pattern that takes over 2 seconds on one text is dropped for the rest of the run and listed as not checked.

## Move texts into string files, or back: `sf-mod-check localize` (since 0.41.0)

A game in another language can show other texts when a plugin keeps its texts in string files. `localize` moves them
there, one set for each language, or back into the plugin. It can also write the string files of one language with your
translations.

    sf-mod-check localize <plugin> --out <new folder> [--language <code>,...]
    sf-mod-check localize <plugin> --into-plugin --out <new folder> [--language <code>]
    sf-mod-check localize <plugin> --import-text <table> --language <code> --out <new folder>
                          [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

- `--out`: the new folder. It must not exist yet, or be empty, and it can't be in the game's Data folder.
- `--into-plugin`: put the texts of a localized plugin into the plugin itself, in one language, which is `--language` or
  English. The report names the languages that are left out.
- `--import-text <table>`: write the string files of one `--language` with the translations of a table that
  [`text --export`](#translation-tables-text---export-since-0370) wrote from this plugin. A row without a translation
  keeps the text that language has, or the original when it has none. It is refused when a row's original isn't the
  plugin's text any more.
- `--language`: `en`, `de`, `es`, `fr`, `it`, `ja`, `pl`, `ptbr`, or `zhhans`. Without it, all of them are written.
- `--data` and `--masters-dir`: where the masters are, as for `edit`.

Translate a mod like this, with made-up names.

    sf-mod-check localize MyMod.esm --out MyMod-localized
    sf-mod-check text MyMod-localized\MyMod.esm --export MyMod.tsv
    (fill in the Translation column, in German)
    sf-mod-check localize MyMod-localized\MyMod.esm --import-text MyMod.tsv --language de --out MyMod-de
    (copy the three files of MyMod-de\Strings over those in MyMod-localized\Strings)

**The new files** are `<out>\<plugin>` and `<out>\Strings\<plugin>_<language>.strings`, `.dlstrings`, and `.ilstrings`.
All three are written for each language, also when one has no text.
Bytes that are valid UTF-8 are read as UTF-8, and any others as Windows-1252, if it has a letter for each of them. A
text is read only when it has to be written in another encoding, so every other text keeps its bytes. An import writes only the three files of its
language. Install the plugin with its `Strings` folder beside it, and keep the plugin's name, because the game finds the
string files by it. Dialogue lines go into `.ilstrings`, descriptions, book texts, and quest log entries into
`.dlstrings`, and every other text into `.strings`. The English files are Windows-1252, and the others are UTF-8.

**Two proofs** have to pass before the files are kept. `texts` says that every text is there in each language written.
`rest` says that nothing else in the plugin changed. The plugin that you gave is never changed.

The plugin `VanguardSimulatorPass.esm` of our own Vanguard Simulator Pass 1.0.0 gives this.

    > sf-mod-check localize VanguardSimulatorPass.esm --out step1
    107 texts in 28 records of VanguardSimulatorPass.esm go into string files for 9 languages: en, de, es, fr, it, ja, pl, ptbr, zhhans. Each language has the same texts until you translate them.
    proof texts: passed: the plugin's 107 texts are in the new string files, in 9 languages, and Mutagen reads the same
    proof rest: passed: nothing else changed in 31 records: only 111 text fields and the localized flag
    kept VanguardSimulatorPass.esm and 27 string files in Strings, in step1
    The plugin needs its string files now: install both, the Strings folder beside the plugin.
    RESULT: KEPT (107 texts in string files for 9 languages; 2 proofs passed; 2.0 s)

`--into-plugin` on that new plugin gave a file that is the same as the released one.

**It refuses, with exit code 2,** among others:

- a plugin that is localized already (use `--into-plugin` or `--import-text`), and one that isn't, for those two options;
- a plugin with no text;
- a localized plugin whose string files of a language `aren't in a Strings folder beside the plugin or in an archive named
  after it`, and string files that lack some texts. When another archive has them, extract them into a `Strings` folder
  beside the plugin;
- a text that is neither UTF-8 nor Windows-1252, when it has to be written in another encoding;
- an `--out` that isn't new or empty, or is in the game's Data folder;
- a plugin with a field that it isn't sure holds a text, because that text would be left behind;
- a table with a row it can't use, or with no row that changes a text.

**WARNINGs** name a text that Mutagen doesn't read in a field where the game's own plugins hold one, texts that are UTF-8
in the English string files, and, with `--into-plugin`, texts that Windows-1252 can't hold. Look at such a text in the game. `--json` prints `tool`, `version`, `input`, `out`, `work`,
`languages`, `texts`, `records`, `files`, `languagesLeftOut`, `import` (after an import), `proof`, `warnings`,
`kept`, `result`, and `exitCode`, or `error` and `fix` when it refuses.

Exit codes: 0 the new files were kept, 1 a proof failed (nothing kept), 2 refused or couldn't run.

## What's in a cell, or near a point: `sf-mod-check cell`

Use it to see what a cell holds and who put it there: for example, to find a persistent reference a quest alias can
use, to see which mod moved a reference, or to list what stands near a spot in a worldspace (0.27.0). It reads your
load order and changes nothing.

    sf-mod-check cell MyModCell
    sf-mod-check cell --ref 001A2B:MyMod.esm
    sf-mod-check cell --near MyWorld -107.7 -184.2 500 --max 20
    sf-mod-check cell MyModCell --plugin "C:\Downloads\MyMod-1.0.zip"

- `<cell>`: an EditorID (letter case ignored), FormKey or console FormID of a CELL. A record of another type is
  refused and the message says which type it is.
- `--ref <reference>`: list the cell that holds this placed reference, where its **winning copy** sits (a later plugin
  may have moved it). The reference is marked `<- asked`.
- `--near <worldspace> <x> <y> <radius>`: list the references within the radius, nearest first, from the worldspace's
  persistent cell and every exterior cell. The distance is flat (X and Y; height is ignored) in the game's units, and
  a reference exactly at the radius counts.
- Load order: `--plugins`, `--mo2`, `--profile`, `--data` and `--extra-data` as for `find`, or `--plugin <plugin or
  .zip, .7z, .rar>` (with `--masters-dir`) to read one plugin and its masters. With `--plugin`, give the cell as an
  EditorID or FormKey.
- `--max <n>`: list at most this many references and anchors (default 100; 0 lists them all). The counts always
  cover every reference. `--json`, `--quiet`, `--verbose` and `--log <file>` work as elsewhere.

Each reference shows its winning copy: the base record and its type, the position, `persistent` or `temporary`,
`disabled` (initially disabled), the enable parent, the location reference types, the plugin that added it and the
plugins that changed it. After the list come the references a later plugin moved out of the cell or deleted, counts by
base type and by enable parent (the largest 20 in the text; `--json` lists all), and the **persistent anchors**:
the persistent references a quest alias or a MoveTo can point at. Exit 0 = listed, 2 = couldn't run. A city cell can
hold thousands of references, so use `--max`.

**Example** (made-up mod `Camp.esm` that adds the cell `CampHall`):

    sf-mod-check cell CampHall
    sf-mod-check 0.27.0 cell: CampHall in 14 plugins (Plugins.txt)
    Cell CampHall [000801:Camp.esm] "Camp Hall" (interior)
      added by Camp.esm
      references: 3 (persistent 1, temporary 2; initially disabled 1), navmeshes 1
      by base type: STAT 2, MISC 1
      enable parents: CampAnchor [000806:Camp.esm] 1 child
    References (3):
      [000803:Camp.esm] REFR base CampDoorFrame [000802:Camp.esm] (STAT) at (10.0, 20.0, 0.0) temporary; added by Camp.esm
      [000804:Camp.esm] REFR base CampLamp [000805:Camp.esm] (MISC) at (40.0, 22.0, 96.0) temporary, disabled, parent CampAnchor [000806:Camp.esm]; added by Camp.esm; changed by CampFix.esm
      CampAnchor [000806:Camp.esm] REFR base CampMarker [000807:Camp.esm] (STAT) at (0.0, 0.0, 0.0) persistent; added by Camp.esm
    Moved out (0).
    Deleted (0).
    Persistent anchors (1):
      CampAnchor [000806:Camp.esm] base CampMarker [000807:Camp.esm] (STAT) at (0.0, 0.0, 0.0)
    RESULT: CampHall holds 3 references, 1 persistent (2 s)

(The lines are shortened here; the real ones show a little more.)

### Near a reference or a point, inside buildings too: `--near-ref` and `--at` (since 0.36.1)

`cell --near-ref <reference> <radius>` and `cell <cell> --at <x> <y> <z> <radius>` list what sits near a placed
reference or a point, nearest first. In an interior cell the distance is three-dimensional. In a worldspace it is flat
(X and Y), as with `--near`, and the report says which one was used. `--up <n>` and `--down <n>` keep other floors out.
`--keyword <keyword>` and `--script <name>` keep only matching references. An actor counts as having a keyword or script
when its base has it or takes it from a template. A trigger shows its size, and a marker its bounds.

    sf-mod-check cell --near-ref MyTrigger 5 --up 2 --down 1 --script MyVendorScript
    sf-mod-check cell MyRoom --at 0 0 10 2

From a made-up mod (the first command; shortened):

    Near N_Trigger [000817:Base.esm] in N_Room [000814:Base.esm], radius 5.00, at most 2.00 above, at most 1.00 below
      distance: three-dimensional (an interior cell)
      ...
      filter: only references with script N_VendorScript
    References (3):
        0.10  height +0.00  N_A_Uses [000828:Base.esm] ACHR base N_UsesTemplate [000809:Base.esm] (NPC_) at (0.10, 0.00, 10.00) temporary; script from template N_Template [000806:Base.esm]; added by Base.esm, winning copy in Base.esm
        ...
    Outside the height limit: 2 more within the radius
    ...
    RESULT: 3 references with script N_VendorScript within 5.00 of N_Trigger [000817:Base.esm]

What it can't do:

- It counts the pack-ins in range and doesn't list what one holds.
- Distance is between the references' own positions, not their edges, and it isn't a walking route.
- What a leveled list spawns isn't known. Those references are listed apart as "the filter can't tell".
- A script's name isn't looked up, so a typo gives an empty list with a note. An unknown keyword is an error. A script
  that extends the named one doesn't match.
- An enable parent in another cell leaves the start state unknown, except the player.

## List records by field: `find --where`

Use it when you want every record of one type that has a given value, for example every NPC with the Unique flag or
every misc item whose EditorID starts with your mod's prefix (0.27.0). It is a small filter, not a query language.

    sf-mod-check find --type NPC_ --where "Flags has Unique"
    sf-mod-check find --type NPC_ --where "Factions.Faction = MyFaction" --where "Name exists" --max 20
    sf-mod-check find --type MISC --editorid-match "^MyMod_"
    sf-mod-check find --editorid-match "Ship.*Hab" --json

- `--where "<field> <op> [<value>]"` (needs `--type`): keep the records whose **winning copy** matches. The field is a
  name from `find`'s fields block (letter case ignored); a dotted path such as `Factions.Faction` goes one level down
  per part, and a list on the way matches when any entry does. Give no record to look up. Several `--where` must all
  match. A record whose winning copy is deleted is never listed, here or with `--editorid-match`.
- Operators: `=` (equal; a link by EditorID, FormKey or console FormID; a number as a number), `!=` (not equal; an empty
  field counts as not equal), `~` (contains the text), `has` (a flag is set, or a list has the entry) and `exists`
  (the field isn't empty; no value after it). Empty is what `find`'s fields block leaves out, so 0, false and a flags
  field with no flag set count as empty.
- **Packed data (0.42.0):** `--where`, `--fields`, and `--tsv` take the names in a block behind a dot, such as
  `REFL.Entries.OverrideMaterialPath` ([Packed data](#packed-data)).
- **One record (0.40.0):** `--where "FormKey = 000800:MyMod.esm"` chooses one record. Only `=` and `!=` work with
  `FormKey`. `--where "EditorID = MyMod_Cup"` chooses a record by its EditorID.
- **A flag by its number (0.40.0):** `has` also takes a flag's number, so `--where "Flags has 0x40000000"` finds a flag
  that has no name. The number finds the flag in both kinds of quest alias, also where a location alias has no name for
  it. A spell's `Type` and a legendary item's `LegendaryMods.Slot` are lists of values and not sets of flags, so `has`
  is refused there. Use `=`.
- **A misspelled spell type or legendary slot is refused (0.40.0).** After `=` or `!=`, `find` and `edit` name the
  values that exist, for example `Type has no value "Illness". Its values: Spell, Disease, Power, LesserPower, Ability, Poison, Addiction, Voice`.
  Only these two sets are checked this way. With other named values, a misspelled one finds nothing, as in 0.39.0.
- **All the flags at once:** after `=` and `!=`, the value of a flags field is all its flags, by name, in any order
  (`Flags = Unique, Essential`), with the bits without a name as `find` prints them (`0x2000010`), or one plain number. Since 0.40.0 that number can
  be a 0x number such as `Flags = 0x30`.
  Since 0.38.1 a name that isn't one of the field's flags is refused (exit 2) with the list of names, as with `has`.
- **Names:** field, flag and value names are the Mutagen library's, except the ones it has wrong: those have the names of
  xEdit's definitions since 0.38.1. An old name is refused with the right one. A few old names now stand for another value;
  the [changelog](CHANGELOG.md) lists them.
- **An unknown field is refused** (exit 2) with that record type's field list. Since 0.30.0 the list holds every field
  `find` prints for the type: 0.29.0 refused a few that only some kinds of the type have, such as an OMOD's
  `DataName`, `MaxRank` and `LevelTierScaledOffset`. A record that lacks the field doesn't match, with any operator
  (0.29.0 listed it for `!=`).
- **Flags with no name:** a flag field shows the named flags that are set, and any bit the library has no name for in
  hex, for example `Female, Unique, 0x2000010`. A number stored in a flags field is therefore not the count of named
  flags: use `has` with the name or the number. Since 0.40.0 plain `find`, `--full`, and `--json` show flags this way.
  `--fields` does too when the field is named by itself, such as `--fields Aliases.Flags`. On a whole group or list,
  such as `--fields Aliases`, it still shows one bare number. The highest bit shows as `0x80000000`.
- `--editorid-match <regex>`: keep the records whose EditorID matches a .NET regular expression (letter case ignored).
  Without `--type` it searches every record type. A pattern that takes over 2 seconds on one EditorID is refused.
- `--max <n>` (default 100; 0 lists them all). The load order options are the same as for `find`, or `--plugin`.
  With `--plugin`, only the records that plugin holds (its new records and its overrides) are listed, each tested on
  its winning copy in the plugin and its masters. With `--plugin <archive>`, the records any of the archive's plugins
  holds are listed. Exit 0 = found, 1 = none, 2 = couldn't run. With `--plugin Starfield.esm` a type search took about 4 seconds and 0.5 GB;
  a whole load order reads every plugin and takes longer.

**Example** (made-up mod `Camp.esm`):

    sf-mod-check find --type NPC_ --where "Flags has Unique" --editorid-match "^Camp"
    sf-mod-check 0.27.0 find: every NPC_ where Flags has Unique, with an EditorID matching ^Camp in 14 plugins (Plugins.txt)
    CampLeader [000810:Camp.esm] "Reva Holt" (NPC_, winner Camp.esm)
      Flags: Female, Unique
    1 record matches
    RESULT: FOUND 1 record (2 s)

## Export chosen fields: `find --fields` (since 0.31.0)

Use it when you want the same few fields of many records at once, for example the name, value and keywords of every
misc item, or the biomes and temperature of every planet, for a spreadsheet or a script. `find --full` on each record would load the
load order once per record; `--fields` reads every record of the type in one load.

    sf-mod-check find --type MISC --fields "Name,Value,Weight,Keywords"
    sf-mod-check find --type PNDT --fields "Biomes,Temperature" --tsv > planets.tsv
    sf-mod-check find --type NPC_ --where "Flags has Unique" --fields "Race,Factions.Faction" --json
    sf-mod-check find --plugin MyMod.esm --type LCTN --fields "Name,Keywords" --tsv > mymod-locations.tsv

- `--fields "<field>,<field>,..."` (needs `--type`; can be given more than once): print these fields of each record's
  **winning copy**. The names and dotted paths are the ones `--where` takes, and an unknown one is refused the same
  way, with the type's field list (exit 2). With no `--where` or `--editorid-match`, every record of the type is
  listed; with them, only the records that match. A partial form's missing field comes from the earlier copy, as with
  `--where`. A field the record has no value for prints as `(empty)`, an empty cell, or in JSON `null` (an empty
  list: `[]`).
- An export lists **every record** unless `--max <n>` says otherwise (the plain `--where` list stops at 100).
- The text list prints each field under its record as `--where` does (at most 10 values per field, long text cut).
  `--tsv` and `--json` print every value, uncut.
- `--tsv`: a tab-separated table on standard output, with a header row: `FormKey`, `EditorID`, `Name`, `Type`,
  `Winner`, then each `--where` and `--fields` field (one that is already a fixed column, `EditorID` or `Name`, isn't
  repeated; a record's own field named like another fixed column, such as a keyword's `Type`, is headed `Type
  (field)`). A list's entries are joined with `; `. The heading, notes and RESULT line go to standard error, so `>
  file.tsv` keeps only the table. A tab or line break inside a value is written as `\t` or `\n`, and text that starts
  with `=`, `+`, `-` or `@` and isn't a number gets a leading `'`, so a spreadsheet shows it instead of running it.
  Goes with `--where`, `--editorid-match` or `--fields`; not with `--json`. Since 0.43.0 a share has up to four decimals
  in the table, such as `24.6094%`.
- `--export <new file>` (0.43.0): writes the table to a new file in UTF-8, with the same values as `--tsv` and each text
  as it is, except that a text that starts with `=`, `+`, `-`, or `@` and isn't a number gets a leading `'`, which
  `--import-table` takes off. A cell with a tab, a line break, or a quote mark stands in quote marks. It never writes
  over a file. Use it for a table that `edit --import-table` reads back, because a table that goes through a console can
  lose letters.
- `--json` adds `exportFields` (the field names) and, to each match, `values`: a list field (or a path through a list,
  such as `Factions.Faction`) as an array of texts, any other field as one text, and `null` when the record's kind has
  no such field or no value. Values are text as `find` prints them: a link is `EditorID [FormKey]`, flags by name, numbers as written.
- One `--type` per run. Exit 0 = found, 1 = none, 2 = couldn't run.

**Example** (made-up mod `Camp.esm`; the table is what `camp-items.tsv` holds, with tabs between the columns):

    sf-mod-check find --type MISC --editorid-match "^Camp" --fields "Value,Weight,Keywords" --tsv --quiet > camp-items.tsv
    2 records match
    RESULT: FOUND 2 records (0 s)

    FormKey	EditorID	Name	Type	Winner	Value	Weight	Keywords
    000802:Camp.esm	CampLantern	Camp Lantern	MISC	Camp.esm	40	1.5	CampLightKeyword [000800:Camp.esm]; CampGearKeyword [000801:Camp.esm]
    000803:Camp.esm	CampMap	Camp Map	MISC	Camp.esm	5	0.1	

## Which archive holds a file: `sf-mod-check ba2 find`

Use it to see which loaded archives and loose files hold a game file, and which copy the game uses (0.27.0). It reads
the load order and the INI archive lists and changes nothing.

    sf-mod-check ba2 find "sound\voice\mymod.esm\npcmguard\0001a2b3_1.wem"
    sf-mod-check ba2 find "meshes\mymod\*.nif" --max 20
    sf-mod-check ba2 find "textures\mymod\*" --archives "C:\Downloads\MyMod\Data"

- `<pattern>`: a file name as the game sees it, or a glob: `*` matches any characters (folders included) and `?` one
  character. Letter case doesn't matter and `/` is the same as `\`. Quote it so the shell doesn't expand it. A pattern
  that would leave the Data folder is refused.
- A name with no folder that doesn't start with `*`, such as `quest.pex` or `quest*.pex`, is matched against the whole
  file name in every folder, in archives and loose folders (since 0.36.0): `quest.pex` finds `scripts\mymod\quest.pex`
  but not `scripts\mymod\myquest.pex`.
- It lists, per file name, every archive that holds it (every active plugin's `<plugin> - *.ba2` and the archives the
  INIs list, but no Xbox or PlayStation archive) and every loose folder, in game order, and marks the copy the game uses with `<- wins`: **a loose file
  beats every archive, and a later archive beats an earlier one.** A texture (DX10) archive serves only `.dds` files.
- A matching file that only an Xbox or PlayStation archive holds gets a `note:` line with that archive's name. It
  doesn't count as found (since 0.36.1).
- A loose file replaces an archived copy only when an INI sets `bInvalidateOlderFiles=1` and `sResourceDataDirsFinal=`
  under `[Archive]` (the usual StarfieldCustom.ini setup for loose-file mods). When a name is both loose and in a
  loaded archive and the INIs read don't set both, a `note:` line says the game may use the archived copy instead.
  Point `--ini` at your mod manager's INI if it keeps its own.
- A plugin that didn't load (missing, unreadable or missing a master) has its archives left out, so each load-order
  problem gets a `load-order problem:` line and the RESULT line counts them and the plugins that didn't load.
  Records Mutagen can't read are listed and counted apart (0.36.0); they don't change this answer. Linked
  loose files and folders (symlinks, junctions) count; a link whose target is gone doesn't.
- With `--vortex-loadorder` and `--vortex-modlist` (0.38.1), a file whose winner isn't known has no `<- wins`: a `not settled:` line under it
  says why, and the RESULT line counts these files. See "Vortex, before you deploy" under `conflict`.
- `--archives <folder>`: also search the `.ba2` files in a folder that the load order doesn't load (shown as not
  loaded; they never win), for example a downloaded mod's archives before you install it.
- `--plugins`, `--mo2`, `--profile`, `--data`, `--extra-data`, `--ini` and `--language` choose the load order and the
  archives as for `check`. `--max <n>` lists at most this many file names (default 100; 0 lists them all; the counts
  stay complete). `--json` prints the result as one JSON object. Exit 0 = a file matched, 1 = none, 2 = couldn't run.

**Example** (made-up mod `Camp.esm`, which overrides one texture of the base game):

    sf-mod-check ba2 find "textures\camp\banner_d.dds"
    sf-mod-check 0.27.0 ba2 find: textures\camp\banner_d.dds in 14 plugins (Plugins.txt)
    textures\camp\banner_d.dds
      1. Starfield - Textures01.ba2 (named after Starfield.esm, texture archive)
      2. Camp - Textures.ba2 (named after Camp.esm, texture archive)   <- wins
    RESULT: 1 file matched in 2 of 31 archives and 0 loose folders

## A plugin's voiced lines as a list: `sf-mod-check voice-lines`

Use it to get every voiced line a plugin adds as a tab-separated file in the Creation Kit's dialogue-export columns,
the list that voice tools such as Starfield Voice Cloner read (0.21.0). It reads the plugin and its masters and
changes nothing.

    sf-mod-check voice-lines "C:\Downloads\MyMod\MyMod.esm" --out MyMod-lines.tsv

    sf-mod-check voice-lines <plugin> [--out <file>] [--voice <voice type EditorID>]... [--utf8]
                                      [--data <Data folder>] [--masters-dir <folder>]... [--quiet] [--verbose] [--log <file>]

- Masters are found in the plugin's own folder, then each `--masters-dir`, then `--data` (Steam's Data by default); a
  missing master is exit 2.
- **The columns** (the header line exactly as below, tab-separated, lines end with CRLF, no byte order mark):
  `VOICE TYPE`, `FILENAME`, `RESPONSE TEXT`, `FACE`, `SCRIPT NOTES`, `SEX`, `FULL PATH`, `INFO`, `RESPONSE`.
  - `VOICE TYPE`: the voice type's EditorID, in lower case (`npcfmyvoice`).
  - `FILENAME`: the response's voice file number as **8 upper-case hex digits** with the top byte `00`, no extension
    (`0001A2B3` for `0001a2b3.wem`). It is the low 24 bits of the response's file number.
  - `RESPONSE TEXT`: the line; a field with a quote is quoted CSV-style, and tabs and other control characters
    become spaces.
  - `FACE`: the emotion keyword's EditorID without `AnimFaceArchetype` (for example `Happy`); a keyword with
    another name gives its whole EditorID; empty when the line has no emotion. `SCRIPT NOTES`: the response's script
    notes, empty when there are none.
  - `SEX`: `female` or `male` from the voice type's flag; empty when the voice type isn't known.
  - `FULL PATH`: `Data\Sound\Voice\<plugin file name>\<VOICE TYPE>\<FILENAME>.wem`
    (`Data\Sound\Voice\MyMod.esm\npcfmyvoice\0001A2B3.wem`); Voice Cloner takes the plugin from it.
    `INFO`: the line's FormKey. `RESPONSE`: the response number inside the line, from 1.
- **Encoding:** Windows-1252 by default (what the Creation Kit writes and Voice Cloner reads); a character it can't
  hold becomes `?` and a NOTE counts them. `--utf8` writes UTF-8 instead. Voice Cloner reads Windows-1252 by
  default, so a `--utf8` file needs `SVC_EXPORT_ENCODING=utf-8` set on the Voice Cloner side.
- **Rows:** one row per voice type and file number, ordered by voice type and then file number. A line that several
  voice types may speak gets one row per voice type. Two lines that share one file number with different texts give
  one row (the lower INFO) and a WARNING.
- **Which voice types** (0.24.0: a condition group joined with OR that names an NPC or a voice type also takes the NPCs of
  its `GetIsAliasRef` alternatives, so a `GetIsID` OR `GetIsAliasRef` line gets both voice types; `--help` and the
  no-voice-type NOTE now give the full order and the templated-NPC reason): the first of these that names an NPC or a voice type is used: the line's own conditions
  (`GetIsID` and `GetIsVoiceType`); its speaker (the line's speaker, or the NPC that fills its quest alias or scene
  alias; the masters' scenes count for a master's topic the plugin adds lines to); its dialogue group's conditions;
  its quest's. A `GetIsVoiceType` form list is read through the lists it holds. An NPC named this way with no voice
  type of its own (one that takes its voice from a template) gives the line no row and a NOTE. A line that other lines share (they link it as their SharedDialog) and that names no voice
  type in its own conditions or speaker gets the voice types of the lines that share it, before its dialogue group's
  and quest's lists (those count only when no sharing line names a voice type or an NPC with none). A line with none gets no row and a NOTE; `--voice <EditorID>` (may be repeated) gives those lines that voice type.
  An unknown `--voice` name still names the folder, with `SEX` empty and a NOTE. A voice type name is a folder in
  `FULL PATH`, so one that isn't a single folder name (it holds `\ / : * ? " < > |` or is `.` or `..`) gives no rows
  and a WARNING, and such a `--voice` name stops with exit 2.
- **Left out:** player lines (scene choices), lines that link a SharedDialog line (the shared line has the row), and
  responses with no voice file number.
- `--out <file>`: write the list there (default: the screen, stdout). Messages and the RESULT line go to stderr.
  An `--out` path that is the plugin or one of its masters stops with exit 2 and leaves the file alone. Since 0.28.1 it also
  refuses a mod file's name (`.esm`, `.esp`, `.esl`, `.ba2`, an archive, a string file, a script or a DLL), a file stream and a folder, as `text --out`,
  `scenes --out` and `patch check --json` do. Since 0.29.0 it also follows links to the real file, refuses a program
  (`.exe`), an `.ini`, a loose asset (such as `.nif`, `.dds`, `.mat` or `.wem`) and an existing file whose first bytes
  are a plugin, archive, script, program or texture whatever its name, and refuses the file `--log` names (exit 2).

Exit codes: 0 written (even with no rows), 2 couldn't run (this includes a plugin whose dialogue can't be read in
full, a master whose quests, form lists or placed actors can't be read in full, or a master whose scenes can't be
read in full when the plugin adds lines to that master's topics, so the list never misses lines or rows without
saying so). `--plugin`, `--plugins`, `--mo2`, `--profile` and
`--extra-data` aren't options of this command (the plugin is the argument) and stop with exit 2.

## Find missing and unused files: `sf-mod-check asset-use` (since 0.38.1)

Use it before a release, to see which files your plugin names and doesn't have, and which files you ship that nothing
uses any more. It only reads.

    sf-mod-check asset-use MyMod\MyMod.esm

    sf-mod-check asset-use <plugin> [--data <Data folder>] [--masters-dir <folder>]... [--mod-folder <folder>]...
                           [--ini <file>]... [--language <xx>] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]

It lists the model files that the plugin's records name in a field of their own and the voice files of the lines it adds,
with where each one is: loose, in a mod's archive, in the game's, or missing. Then it lists the mod's own voice, mesh and
geometry files that nothing found names.

**Example** (from a run on a made-up plugin; the "Looked in" line is shortened):

    sf-mod-check 0.38.1 asset-use of MyMod.esm

    Files the plugin names (3: 0 loose, 2 archive, 0 game, 1 missing)
      MISSING meshes\mymod\lamp.nif; MyLamp [MISC:000806:MyMod.esm]
      archive meshes\mymod\crate.nif [MyMod - Main.ba2]; MyCrate [MISC:000805:MyMod.esm]
      archive sound\voice\mymod.esm\npcfguard\0000abcd.wem [MyMod - Main.ba2]; MyLine (000804:MyMod.esm)

    Files of the mod with nothing found that names them (3 of 7 voice, mesh and geometry files; 2 named, 2 found by a game rule, 0 used by another plugin, 0 replace a file of the game or of another mod, 0 not judged)
      meshes\mymod\crate_old.nif [MyMod - Main.ba2]: no record, mesh, material, data file or script of the mod names it
      sound\voice\mymod.esm\npcfguard\00001234.wem [MyMod - Main.ba2]: no line of the plugin has this file number
      geometries\mymod\crate_old.mesh [MyMod - Main.ba2]: only meshes\mymod\crate_old.nif names it, and nothing found names that mesh
    Looked in: MyMod - Main.ba2, MyMod
    note: "nothing found that names it" doesn't mean a file is safe to delete: a script can build a path, and a plugin or mod that wasn't asked can use it. No other plugin was asked. The game's own plugins aren't asked
    RESULT: 3 named files (1 missing); 3 files of the mod with nothing found that names them

A mod with nothing to clean up ends like our own [Astroneer Reloaded](https://github.com/taosecurity/Astroneer-Reloaded/releases)
1.3.4, unpacked into a folder on a PC with the game (`asset-use AstroneerReloaded.esm`, exit code 0):

    Files the plugin names (112: 0 loose, 98 archive, 14 game, 0 missing)
    Files of the mod with nothing found that names them (0 of 196 voice, mesh and geometry files; 0 named, 196 found by a game rule, 0 used by another plugin, 0 replace a file of the game or of another mod, 0 not judged)
    RESULT: 112 named files (0 missing); 0 files of the mod with nothing found that names them

**Which files are the mod's:**

- They are those in its `MyMod - *.ba2` archives and in its own folder. In the game's Data folder only the voice and face
  folders named for the plugin count. Give the mod's own folder with `--mod-folder` to look at the rest.
- An archive belongs to the plugin with the longest name that fits, so `MyMod - Addon - Main.ba2` is `MyMod - Addon.esm`'s
  when that plugin is there. When it isn't, the archive is looked at as `MyMod`'s, a note says so, and files that nothing
  found names are not judged.
- `MyMod.esm` and `MyMod.esp` both have the `MyMod - *.ba2` archives. A run on either looks at them, asks the other, and
  says so in a note.
- The plugin's masters, with their archives and loose files, are found in the plugin's folder, then each `--masters-dir`,
  then the Data folder.

**Which other plugins are asked:** for a file that the plugin doesn't use, other plugins are asked by the same rules as the
plugin itself.

- Asked are its masters, the plugins in its folder and in the `--mod-folder` and `--masters-dir` folders, and the installed
  plugins that have it as a master or have its name with another extension (in Data, only these). The first one that uses
  the file is named, and an "Also asked" line says which were asked.
- The game's own plugins aren't asked: a file that replaces one in a game archive, or in an archive that an INI lists, is
  counted as such. A mod that has nothing to do with the plugin isn't asked either.
- Loose files in Data don't say whose they are. So a file that only such a script, material or data file names, or a
  geometry file that only such a mesh names, is not judged, unless a plugin that was asked uses that mesh or it replaces one
  of the game's.

**Reading the report:**

- A `*` in a missing voice file stands for the voice type's folder, when the line's conditions don't name the speaker.
  `(no .ffxanim)` after a voice file means that its lip file wasn't found.
- "Found by a game rule" are files the game finds without a name in a record: voice files by their number, faces by the NPC's
  FormID, `meshes\lod\` and `meshes\terrain\`, and `hat_facebones.nif` when `hat.nif` is used, or is the game's or a
  master's.
- A file of the mod is listed as "not judged", with the reason, when something that could name it couldn't be read or isn't
  known, for example a voice folder named for a plugin that wasn't found.
- When a file is both loose and in an archive, and no INI lets loose files win, a note says that the game may use the
  archived copy. When a named file is loose only beside an installed copy of the plugin and not in the mod's own files, a
  note says that it may be missing from this copy of the mod.

**Options:**

- `--ini <file>`: another INI whose `[Archive]` lists count, after `Starfield.ini` and `StarfieldCustom.ini`.
- `--language <xx>`: the voice language whose archives load (default `en`). Other languages' voice archives are skipped when
  a named file is looked for.
- `--max <n>`: rows shown in each list (default 100; 0 shows them all). The counts stay complete.

**Exit codes:** 0 = every file listed was found and every file of the mod is used; 1 = a file is missing, unused or not
judged, or something couldn't be checked; 2 = it couldn't run. A plugin with silent lines on purpose ends with 1 when those
lines have file numbers.

What it can't do:

- It never says that a file is safe to delete. A script can build a path, and a plugin or mod that wasn't asked can use the
  file, such as a patch in a folder that isn't given.
- Only voice, mesh and geometry files are judged. Textures, materials and other sounds aren't looked at.
- A model named inside a longer block of data (an effect sequence, distance models, a furniture's markers, a script property)
  isn't listed or looked for, so a missing one isn't reported. Such a name still counts as a use. A note counts those and
  names up to five.
- Voice files are listed only for the voiced lines that the plugin adds: not for a changed line of a master, a player line, or
  a line that shares another's.
- Unused files are searched for in the plugin's own archives beside it, not in a `--mod-folder`'s archives. Those are listed
  as "not checked", unless the same archive is beside the plugin.
- Scripts are read only when they are among the mod's files or a record attaches them.
- When the condition's voice type list holds another list, files for the inner list's voices count as used, but a missing one
  isn't listed: whether the game looks inside the inner list isn't known.

## List or extract the files in a BA2 archive: `sf-mod-check ba2`

Use it to see what an archive holds, or to pull one file or a set of files out of it (0.22.0): for example one voice
file to compare with your own, or a script from a mod's archive. It never changes the archive.

    sf-mod-check ba2 list "C:\Mods\MyMod - Main.ba2" "scripts\*"
    sf-mod-check ba2 extract "C:\Mods\MyMod - Main.ba2" "scripts\mymod\*.pex" --out C:\Work\out

    sf-mod-check ba2 list <archive> [<pattern>] [--quiet] [--verbose] [--log <file>]
    sf-mod-check ba2 extract <archive> <pattern> --out <folder> [--force] [--max-size <GB>] [--quiet] [--verbose] [--log <file>]

- `<pattern>`: a file name as stored in the archive, or a glob: `*` matches any characters (folders too), `?` one
  character. Letter case doesn't matter and `/` is the same as `\`. Quote it so your shell doesn't expand it. `list`
  with no pattern lists every file.
- **`list`** prints each file: its unpacked size, how it is stored (`stored`, `zlib`, `lz4` or `texture`) and its name,
  then `RESULT: n of m files listed (GNRL)`. It reads general (GNRL) and texture (DX10) archives. A texture's size is
  that of the `.dds` file `extract` writes.
- **`extract`** writes each matched file under `--out` (made if needed), keeping the archive's folders. Stored,
  zlib and LZ4 files are unpacked. A texture (DX10) archive keeps its textures without a file header, so `extract`
  rebuilds it and writes each one as a complete `.dds` file. The header is always the newer DX10 kind, which some old
  image viewers can't open.
- **Safety:** a name inside an archive is untrusted. A name that would leave `--out` (`..`, a root, drive or network
  path, a stream, a reserved Windows name such as `CON` or `NUL`) is refused with an `ERROR:` line, and the other files
  are still written (exit 1). A folder link (junction or symbolic link) inside `--out` is never followed. An existing
  file is never overwritten unless you give `--force`. `--max-size <GB>` (default 2) caps the total: if the matched
  files add up to more, nothing is written (exit 2). A damaged entry is not written.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`. `--verbose` also logs the archive header and each file.

Exit codes: `list` 0 listed, 1 nothing matched, 2 couldn't run. `extract` 0 all written, 1 some refused or failed,
2 couldn't run (no archive, a damaged archive, nothing matched, over `--max-size`, an unusable
`--out`).

Example, on a made-up archive `Demo - Main.ba2` with two scripts:

    sf-mod-check ba2 list "Demo - Main.ba2"
             812  zlib     scripts\demo\questscript.pex
             240  stored   scripts\demo\helper.pex
    RESULT: 2 of 2 files listed (GNRL)

    sf-mod-check ba2 extract "Demo - Main.ba2" "scripts\demo\q*" --out C:\Work\out
    wrote scripts\demo\questscript.pex (812 bytes)
    RESULT: OK (wrote 1 of 1 files, 812 bytes, to C:\Work\out)

## Voice file formats: `sf-mod-check voice-format`

Use it to see what voice files (`.wem`) a mod ships, or the game ships, and whether every line has its lip file
(0.23.0). It is a report, never a check: no format is called wrong, because the game itself ships voice lines at
32, 44.1 and 48 kHz.

    sf-mod-check voice-format "C:\Mods\MyMod\MyMod.esm"
    sf-mod-check voice-format "C:\Mods\MyMod - Main.ba2"

    sf-mod-check voice-format <plugin | archive.ba2 | folder>... [--quiet] [--verbose] [--log <file>]

- A **plugin** reads its own archives (`<plugin name> - *.ba2` in its folder) and its loose `sound\voice\<plugin>\`.
  An **archive** reads its own `sound\voice\*.wem` and looks for lip files in it, in the other archives of its plugin
  and loose beside it. A **folder** reads the loose files under its `sound\voice\` (or the folder itself).
- For each input it prints how many files there are of each codec, channel count and sample rate (read from the
  `fmt ` chunk of each file's header, with one example path), how many have their `.ffxanim` lip file in an archive,
  loose or nowhere, and how many files couldn't be read. It never prints a WARNING or ERROR.
- **Safety:** only the first 4 KB of a stored file is read; a compressed entry is unpacked only up to 64 MB. A damaged
  archive or file is a "not read" line, never a crash. Folder links are not followed.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`.

Exit codes: 0 report written, 2 couldn't run (no input, a missing input, or no input could be read).

Example, on a made-up archive `Demo - Voices.ba2`:

    sf-mod-check voice-format "Demo - Voices.ba2"
    Demo - Voices.ba2 (archive): 12 voice files (.wem)
      wwise-vorbis     mono        32,000 Hz        10   e.g. sound\voice\demo.esm\npcfdemo\00000801.wem
      wwise-vorbis     mono        48,000 Hz         2   e.g. sound\voice\demo.esm\npcfdemo\00000810.wem
      lip files (.ffxanim): 11 in an archive, 0 loose, 1 with none (first: sound\voice\demo.esm\npcfdemo\00000810.wem; those lines play, but the lips don't move)
    RESULT: REPORT (12 voice files in 1 input, 2 formats, 1 with no lip file, 0 unreadable)

## Clean a plugin: `sf-mod-check clean` (since 0.34.0)

Use it to clean ITMs and deleted references out of a plugin without opening xEdit. It does what xEdit's Quick Auto
Clean does, on full, medium and light plugins alike. It also drops unused masters, which Quick Auto Clean doesn't
(in xEdit that is the separate Clean Masters command). It goes further when you ask. It writes the cleaned plugin
into a **new** folder and never changes your plugin, the archive it came from, or anything in the game's Data folder.

    sf-mod-check clean <plugin | mod archive | folder> [--out <folder>] [--preview] [--restore-deleted]
                       [--restore-navmesh] [--remove-noise] [--data <Data folder>] [--masters-dir <folder>]...
                       [--json] [--quiet] [--verbose] [--log <file>]
    sf-mod-check clean --plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>] --all [...]

The input is a plugin (`.esm`, `.esp` or `.esl`, or a bare name found in the Data folder), a mod archive (`.zip`,
`.7z` or `.rar`: the output has the same layout with the cleaned plugins in place, ready to install in place of the
original) or a folder (every plugin in it). Plugins keep their names, so their strings and archives still match. The
official plugins are refused.

**Safe fixes, always on.** None of them changes the mod's own content (what changes in game is only another mod's
change that the plugin was undoing; the report lists it under "What cleaning gives back"):

- **ITMs removed.** An override identical to its master changes nothing, but it can undo another mod's change. The
  pass repeats until nothing changes, so a cell or topic left empty and identical goes too.
- **Deleted placed references undeleted and disabled**, the way xEdit does: the Deleted flag is cleared, the
  reference is set initially disabled, and its fields are rebuilt from the master. A temporary reference the mod kept in
  another exterior cell goes back into the master's cell, when the plugin holds that cell. A reference that can't be
  rebuilt is left alone and listed. Since 0.35.0 this works when the master version comes from a light or medium
  master (or any master whose FormIDs the plugin writes another way): the version's FormIDs are renumbered for the
  plugin's master list, and only links change. Since 0.44.0 those include a placed actor's links to its pack-in.
- **Masters nothing uses any more are dropped**, with the same proofs as `edit --drop-master`. Since 0.37.1 a master is
  kept when the plugin would hold an ITM without it (the plugin undoes a change of that master, or of one of its own
  masters, and needs it for nothing else): a line `master kept: <master>: <why>`, a sentence in the reports, and `mastersKept` (`master`, `why`) in `--json`.
- **Header bookkeeping:** the ONAM and TNAM lists lose records the plugin no longer holds, the record count is set
  right, and the next free ID is raised above the plugin's highest own FormID.

**Opt-in fixes, beyond xEdit.** Each is off until you ask, and the report recommends it when it is safe in your load
order:

- `--restore-deleted` brings back the master's version of records the mod deleted that aren't placed references
  (dialogue, quests, scenes, recipes and more), and lists what uses each one. Some mods delete records on purpose, and
  restoring those undoes what the mod is for, so look at the list first.
- `--restore-navmesh` does the same for deleted navmeshes, and warns when the mod adds its own navmesh in that cell.
- `--remove-noise` removes placed references whose only change from the master is a nudge in position or rotation
  under 0.001 (too small to see; a slip in the Creation Kit's render window is the usual cause), listing each one with
  its largest difference.

**Reported, not changed:** what cleaning gives back (with `--plugins` or `--mo2`, each ITM that was undoing another
mod's change is named), accidental edits (placed references moved or turned by 0.001 or more) and the light-slot
chance ("this plugin could be light", or that its IDs need compacting first).

Each cleaned plugin is **kept only when its proofs pass**: a diff against the input (only the intended changes),
`gap` (no new loss) and `check` (no new ERROR). A plugin that fails a proof isn't written (exit 1), and the output
folder says why. Since 0.44.0 one kind of ERROR passes. A deleted actor that `clean` brings back can have a broken link
to its pack-in in its master's version. `clean` keeps that link, and the proof counts it as `1 about a broken link
that a deleted actor got back from its master`.

**Since 0.37.0** `clean` can drop masters that 0.36.1 kept, because a number that only looks like a link no longer
holds them. On a very large plugin with a master that looks unused this takes minutes (664 seconds on a 94 MB mod,
where 0.36.1 took 131).

**The reports.** Every run writes `clean-report.md` and `clean-report.html` into the output folder, explaining each
fix in plain words with counts and examples, and a `<plugin>.clean.json` receipt for each kept plugin. `--json` prints
the same facts as one JSON object. `--preview` runs everything, proofs included, and writes only the reports. A second
run on a cleaned plugin says there is nothing to clean.

**The output folder** must be new or empty and outside the game's folder. The default is beside the input
(`<name>-cleaned`), or `Documents\sf-mod-check cleaned\<name>-<date>` for an input in the Data folder; a default that
exists gets `-2`, `-3` and so on. Nothing is overwritten.

**A mod by someone else.** Send the report to the mod's author and don't upload the cleaned copy yourself: the author
can fix the plugin once, and every player gets the fix. The report has a "For the mod's author" section to paste.
Cleaned copies are for your own game unless the author agrees.

`--plugins` or `--mo2` with `--all` cleans every active plugin that isn't official and has something to fix. Exit
codes: 0 = cleaned and kept (or nothing to clean), 1 = a proof failed for at least one plugin, 2 = refused or couldn't
run. To clean without typing, drop a plugin or a mod zip on `Clean a mod.cmd` (see Install).

An example (a plugin renamed to MyMod.esm; the paths are shortened):

    sf-mod-check 0.34.0 clean: MyMod.esm (plugin)
    MyMod.esm:
      deleted refs undeleted and disabled: 51 (51 REFR)
      ITMs removed: 1 (1 REFR) in 1 pass
      masters dropped: SFBGS006.esm
      header: record count 1004 -> 1003; 1 ONAM entry removed
      what cleaning gives back: no other mod's change was being undone
      accidental edits? 3 placed refs only moved or turned from the master, by 0.001 or more (left as they are; ...):
        1627B9:Starfield.esm: position Z off by 0.00568
      proof diff: passed: only the intended changes: 2 header changes, 1 record removed (each re-proved), 51 records undeleted (each re-proved), ...
      proof gap: passed: no new loss (0 error(s) and 10 warning(s), all in the input too)
      proof check: passed: no new ERROR or ids/header WARNING (0 error(s) in all, each in the input too); 0 ITM(s) left, 1 in the input
      kept MyMod-cleaned\MyMod.esm (17.4 s), receipt MyMod.esm.clean.json
    report: MyMod-cleaned\clean-report.html (and clean-report.md beside it)
    RESULT: CLEANED (1 cleaned; output folder: MyMod-cleaned)

## Start a new plugin: `sf-mod-check new` (since 0.43.0)

`new` writes a new plugin with nothing in it: no records and no masters. It never writes over a file.

    sf-mod-check new <plugin> [--light | --medium] [--author "<name>"] [--description "<text>"]

- Without `--light` or `--medium`, the plugin is a full one. A light plugin holds up to 2,048 records of its own, and a
  medium one up to 63,488. The two options don't go in one run.
- `--author` and `--description` are the texts in the plugin's header. Without `--author`, the author is `DEFAULT`, as the
  Creation Kit writes.
- The plugin has the master flag, form version 582, header version 0.96, and `000800` as its next free ID.
- The name must end in `.esm` or `.esp`, and its folder must exist. `new` makes no `.esl` file.

An example, run in `C:\Mods`:

    sf-mod-check new MyMod.esm --light --author "My Name" --description "Adds one rifle."
    new plugin: C:\Mods\MyMod.esm, a light plugin with the master flag, no records and no masters
    RESULT: MADE (MyMod.esm)

Then add a master with `edit --add-master Starfield.esm`, and records with
[`edit --new-record`](#make-a-record-from-nothing---new-record-since-0430). Or use
[`copy --into`](#copy-records-into-a-new-plugin-sf-mod-check-copy-since-0370), which adds the masters that it needs.

**Refused:** a file that is there already, a name that doesn't end in `.esm` or `.esp`, a folder that isn't there, a
character that a file's name can't have, the name of one of the game's own plugins, an empty text, and a
name that ends in an official plugin's name or starts with `BlueprintShips-`, because Starfield removes such names from
Plugins.txt. `--author` can't be `sf-mod-check patch`, because [`patch`](#build-a-conflict-patch-sf-mod-check-patch)
replaces a plugin with that author. Give `--author` and `--description` once each. A text with a letter that
Windows-1252 doesn't have is stored as UTF-8, with a `WARNING`. `new` doesn't take a text that starts with two dashes:
set it with `edit` afterwards.

Exit codes: 0 the plugin was written, 2 refused or couldn't run. The last line is `RESULT: MADE`, `RESULT: REFUSED`, or
`RESULT: CANNOT MAKE`.

## Make a small safe change to a plugin: `sf-mod-check edit`

Use it for a fix to a finished plugin when you don't want to reopen the Creation Kit (0.25.0). It never changes
your plugin: it writes a **new** file, and keeps it only after proving that nothing else changed.

    sf-mod-check edit <plugin> --out <new plugin> [--drop-master <master>]
                     [--set-light | --set-medium | --clear-light | --clear-medium] [--set-esm | --clear-esm]
                     [--set-author "<name>"] [--set-description "<text>"] [--new-record "<type>=<EditorID>"]...
                     [--add-master <master>]... [--sort-masters] [--compact light|medium] [--renumber <from>]
                     [--change-id <record>=<new ID>]... [--rebuild-onam]
                     [--set-text <INFO or MESG> --text "<new text>" [--response <n>]]... [--import-text <table>]
                     [--rename-editorids <old>=<new>] [--restore-names] [--fix-lists]
                     [--persistent on|off <reference>]... [--make-partial <record>]... [--redirect <old>=<new>]...
                     [--unlink-injected <plugin>]
                     [--remove <record>]... [--with-children]
                     [--type <type> [--where "<filter>"]... [--set "<field>=<value>"]... [--set-raw "<subrecord>=<hex>"]...
                      [--set "<field>*=<number>" [--round nearest|down|up] [--min <number>] [--max <number>]]...
                      [--import-table <table>] [--remove-chosen]
                      [--clear "<field>"]... [--add-row "<list>" | --add-row "<list>=<row>"]...
                      [--remove-row "<list>[<row>]"]... [--move-row "<list>[<row>]=<place>"]...
                      [--copy-field "<field>=<record>"]... [--add-to "<list>=<record>"]... [--remove-from "<list>=<record>"]... [--add-to "<field>=<flag>"]...
                      [--remove-from "<field>=<flag>"]... [--as-overrides] [--preview]]
                     [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

Give at least one edit. A record is named by its EditorID, its FormKey (`000B23:MyMod.esm`) or a console FormID.

### Which xEdit job each option does (0.37.0)

| You would do this in xEdit | Here |
|---|---|
| Clean Masters | `--drop-master` |
| Add Master, Sort Masters | `--add-master`, `--sort-masters` |
| Add or remove the light (ESL) flag | `--set-light`, `--clear-light` |
| Set or clear the ESM flag | `--set-esm`, `--clear-esm` |
| Change the author or the description | `--set-author`, `--set-description` |
| Make a new plugin | [`new`](#start-a-new-plugin-sf-mod-check-new-since-0430) |
| Add a new record of a few simple types | `--new-record` |
| Compact FormIDs for ESL or Medium | `--compact light` or `--compact medium` |
| Renumber FormIDs from a start ID | `--renumber` |
| Change one record's FormID | `--change-id <record>=<new ID>` |
| Put a record into a master's range | `--change-id <record>=<new ID>:<master>` |
| Set or clear the medium flag | `--set-medium`, `--clear-medium` |
| Write the ONAM list again | `--rebuild-onam` |
| Change one line or message | `--set-text` |
| Export and import text for a translation | `text --export`, `--import-text` |
| Move texts into string files, or back (localize, delocalize) | [`localize`](#move-texts-into-string-files-or-back-sf-mod-check-localize-since-0410) |
| Rename EditorIDs, add a prefix | `--rename-editorids` |
| Give overrides the master's names back | `--restore-names` |
| Remove broken entries from form lists and other lists | `--fix-lists` |
| Set or clear a reference's persistent flag | `--persistent` |
| Change Referencing Records (replace one record with another) | `--redirect` |
| Repair broken links to a record that doesn't exist | `--redirect <FormKey of the missing record>=<new>` |
| Cleanup references to injected records | `--unlink-injected`, then `copy --into` |
| Remove records | `--remove` |
| Change one field in many records (a script, or Apply Filter and edit) | `--type`, `--where`, `--set` |
| Add a keyword or another list entry to many records | `--type`, `--where`, `--add-to` |
| Take a list entry out of many records | `--type`, `--where`, `--remove-from` |
| Set or clear one flag in many records | `--type`, `--where`, `--add-to` or `--remove-from` |
| Make such changes as overrides in a patch | the same with `--as-overrides` |
| Copy as override or as new record | [`copy`](#copy-records-into-a-new-plugin-sf-mod-check-copy-since-0370) |
| Check the script properties records fill | `check`, rule `script-property` |

### Masters

- `--drop-master <name>` removes a master the plugin doesn't use, and renumbers the FormIDs after it. One per run; run
  `edit` again on the new file for another.
  - It is refused when anything uses the master, also in a condition, and when a number that may be a link would
    change. It is refused too when a number that may name a record sits in bytes that nobody reads. The message names
    the record and the field.
  - A placed actor's links to its pack-in get the new numbers too (0.44.0), also a link that is broken already.
  - One use isn't seen: a condition's link that the file stores as a plain number, such as a gameplay option, to a record
    that the master doesn't have. The run then ends with `RESULT: NOT KEPT`. When the plugin has a record of its own with
    that ID, the new file is kept, and the condition names that record.
  - A number that only looks like a FormID (a value, a weight, a text) is left alone, and the report counts it
    (`--verbose` logs each one).
  - [`find --needs`](#what-needs-a-master-find---needs-since-0430) lists what uses a master (0.43.0).
- `--add-master <plugin>` puts another plugin at the end of the master list. Repeat it for more. It is refused when the
  plugin isn't found, is a master already, or needs this plugin itself. The new master's own masters aren't added.
- `--sort-masters` puts the list in order: the files the game always loads first, then the others as they are, each
  one after its own masters. This is the order `check` asks for. It isn't your load order, which the game goes by.
  `gap` run by hand compares with the new last master.

Both renumber the plugin's own FormIDs when they move. A link that would change in a place `edit` can't work out
refuses the edit.

### FormIDs

- `--compact light|medium` gives the plugin's own records outside that type's range (`000800` to `000FFF`, or to
  `00FFFF`) the lowest free IDs in it. The others keep theirs. It doesn't set the flag: `--compact light --set-light`
  in one run makes a light plugin, and `--compact medium --set-medium` makes a medium one (0.41.0).
- `--renumber <from>` gives all the plugin's own records new IDs from this one on (hex, `000800` or more), in their
  order.
- `--set-light` sets the light flag. It is refused when the plugin is already light or medium, or when one of its own
  records is outside `000800` to `000FFF`. A plugin that has this one as a master must then be re-saved against the
  light copy.

- `--change-id <record>=<new ID>` (0.41.0) gives one record a new ID. `MyMod_Sword=000900` gives it another ID of the
  plugin's own, and `MyMod_Sword=0ABCDE:Starfield.esm` puts it into a master's range. The same option brings it back.
  Repeat it for more records.
  - The record is an EditorID, a FormKey, or a console FormID, and every link to it in the plugin follows. The master's
    file is only read.
  - It is refused when the plugin or a master has a record with that ID, and for an override, which keeps the ID of the
    record it changes. It is refused too when the new ID is below `000800` or outside the plugin's type range.
  - For a record that goes into a master's range, only the plugin's masters are searched for the ID. A WARNING says that
    another plugin with the same ID clashes, and the last to load wins.
  - `check` gives such a record its WARNING for an injected record. That is expected.
- `--set-medium` (0.41.0) sets the medium flag. It is refused when the plugin is already light or medium, or when one of
  its own records is outside `000800` to `00FFFF`.
- `--clear-medium` (0.41.0) makes a medium plugin a full one. FormIDs that are written in the medium form get the full one,
  in links too. It is refused when a link would change where `edit` can't place it, when the plugin has own records below
  `000800` or past `00FFFF`, and for some voice file numbers. The message names the record.
- `--clear-light` (0.43.0) takes the light flag off. See
  [The plugin's header](#the-plugins-header-light-flag-master-flag-author-and-description-since-0430).
- With `--set-medium`, `--clear-medium`, and `--clear-light`, a WARNING says that the game counts full, medium, and light masters apart. A
  plugin that has this one as a master then names other records, so make the change before other plugins use it, or save
  each of them again in the Creation Kit.

The plugin `AstroneerReloaded.esm` of our own Astroneer Reloaded 1.3.4 gives this.

    > sf-mod-check edit AstroneerReloaded.esm --out new\AstroneerReloaded.esm --change-id AriaCollins=000809
    edit change-id: 1 of the plugin's own records has a new ID; 169 links renumbered
    edit new ID: NPC_ AriaCollins 000835 -> 000809

The way back, with `--change-id AriaCollins=000835` on the new file, gave a file with the same bytes as the original.

`--compact`, `--renumber`, and `--change-id` follow every link in the plugin. **What breaks:** a save, another plugin or a script that
uses an old ID loses the record. NPC face files and inventory icons are named by the ID, so rename them. Voice files
and fragment scripts stay right. Refused: own IDs below `000800`, a plugin whose type flag doesn't fit its IDs, and a
link whose stored form can't hold the new ID.

### Names and texts

- `--set-text <record> --text "<new text>"` replaces one INFO response's text (NAM1) or one MESG's description (DESC).
  `--response <n>` picks an INFO's other responses (from 1, as `find --full` shows them). Repeat it for more records,
  one line per record in a run. A console FormID is 8 hex digits; a bare 6-hex such as `000B23` is read as an
  EditorID, and `eid:<name>` is always one. A localized plugin is refused: run `localize --into-plugin` first. Since 0.37.0 the text is stored in
  Windows-1252, as the Creation Kit does. A text with a letter that isn't in there is stored as UTF-8, with a WARNING.
- `--import-text <table>` puts a translated table from
  [`text --export`](#translation-tables-text---export-since-0370) into the plugin.
- `--rename-editorids <old>=<new>` replaces `<old>` with `<new>` wherever an own record's EditorID has it, and
  `=<prefix>` puts the prefix in front of every one. Capitals count.
  - Overrides and game settings keep their names, and so does a name that has the new text already.
  - A prefix also renames records that came from another author's mod. Use `<old>=<new>` to rename only yours.
  - A renamed voice type needs its voice folder renamed, and a renamed worldspace its terrain file. A `WARNING` names
    each.
  - Scripts, console commands, batch files and other tools' settings that use an old name as text aren't looked at.
- `--restore-names` gives every record the plugin overrides the name (FULL) its master has.
  - It also changes a name you changed on purpose, so read the report.
  - A localized master, such as Starfield.esm, gives its English names. A localized plugin is refused.
  - A `WARNING` names each override that has a name where the master has none, or the other way round.

### Form lists, references and records

- `--fix-lists` takes out of the plugin's form lists, leveled lists, containers, and NPCs' items each entry whose record
  doesn't exist, which `check` reports as an ERROR. An entry's conditions go with it. The entries after it move up one
  place, so a script that reads a list by place gets another entry. In a script's properties, such an entry becomes
  none and keeps its place (0.43.0). Other broken links stay in that run. `--redirect` can repair one.
- `--persistent on|off <reference>` sets or clears a placed reference's persistent flag and moves it to the group and
  cell that go with it. Repeat it for more.
  - Outside, a persistent reference goes under the world's persistent cell (copied from the master when the plugin
    lacks it), and a temporary one under the cell at its position, which the plugin must have.
  - A reference that is persistent in a master can't be made temporary.
  - A `WARNING` names what may need a persistent reference, such as a quest alias, a door or a script.
  - The game wasn't started with a reference moved this way.
- `--redirect <old>=<new>` makes what links to one record link to another of the same type. Either can be a master's
  record. Repeat it for more.
  - Since 0.41.0 the old record can be one that doesn't exist, named by its FormKey with an ID of `000800` or higher.
    This repairs the broken links to it. Neither the plugin nor a master holds such a record. The new record must be of a
    type that each field with such a link takes, and at least one of those fields must say which types it takes.
  - Only this plugin's records change. `copy` brings a master's record into the plugin first.
  - Both records stay, and so do the links in the old one and in what belongs to it.
  - A `WARNING` names each place that keeps the old record: one that may or may not be a link, a perk's text, a link
    by name, and data that says where things are placed. A navmesh or a dialogue line can't be the old record.
  - A script property or condition that names a quest's alias or stage keeps that number.
  - To replace a record, run `--redirect` first, then `--remove` on the new file.
- `--unlink-injected <plugin>` (0.41.0) takes out the links to records that another plugin put into the range of one of
  this plugin's masters (injected records). Without that other plugin they are broken links. Give it once per run.
  - The other plugin is looked for in `--masters-dir`, then in the Data folder.
  - It takes out entries of the lists that `--remove-from` can change, and optional links that have a field of their own.
    A form list's `AddToList` link is set to `0` and stays, as in a list that has none.
  - **All or nothing.** A link in any other place refuses the whole run, and the message names it. Such places are script
    properties, conditions, cells, worldspaces, placed objects, navmeshes, and dialogue, among others. A whole field that
    would go is refused too, when every official record of its type has it or a master's copy has it.
  - The report names the `copy` command that keeps the records as they were in the other plugin. That plugin then has this
    one as a master and loads after it. For a localized plugin, the report says that `copy` can't do it.
  - No installed plugin was found with such a link, so `--unlink-injected` was proven only on a test file made for it.
- `--remove <record>` takes a record out of the plugin. Repeat it for more.
  - Without an override, the game uses the master's record again.
  - Refused while a record that stays links to one that would be lost, and for a line that other lines follow or a
    navmesh that the navmesh map names.
  - `--with-children` also takes what belongs to a cell, worldspace, quest or topic.
  - `--remove-chosen` (0.43.0) takes out every record that `--type` and `--where` choose, and every record of the type
    without `--where`. It is refused for the same reasons as `--remove`. Records marked as deleted stay, and a `NOTE`
    counts them. `--preview`, `--with-children`, `--json`, and `--remove` go with it.
  - `--remove-chosen` can take out navmeshes (`--type NAVM`). In most mods the navmesh map links to them, so the map has
    to go in the same run: `--remove 000FF1:Starfield.esm`. That is refused while a navmesh stays, also one that is
    marked as deleted. `--remove-chosen` doesn't take out the navmesh map (NAVI) itself.
  - A save or another plugin that uses a removed record of the plugin's own loses it, and the report warns.
  - Voice files, terrain files and scripts that find a record by its number or name aren't looked at.

Links that Mutagen doesn't list (spline references, snap links, links in conditions and topics) follow these edits
too.

`--redirect` from a record that doesn't exist was run on the official `SFBGS050.esm`, a 100 MB file. The two new records
were picked to prove the option, not because those ship parts belong there.

    > sf-mod-check edit SFBGS050.esm --out new\SFBGS050.esm --redirect 0034B7:SFBGS050.esm=0AB29A:SFBGS050.esm --redirect 0034DD:SFBGS050.esm=0AB29B:SFBGS050.esm
    edit redirect 0034B7:SFBGS050.esm: the missing record [0034B7:SFBGS050.esm] -> REFR [0AB29A:SFBGS050.esm]: 5 links in 1 record changed
    redirected CELL SFTERAssaultShip001DestroyedCreatedExterior [0AB27A:SFBGS050.esm] (XBPS, 5 links)
    proof check: passed: no new ERROR (475 in all, each in the input too)
    RESULT: KEPT (3 proofs passed; SFBGS050.esm; 6 links in 1 record redirected; 79.6 s)

### The plugin's header: light flag, master flag, author, and description (since 0.43.0)

**`--clear-light`** makes a light plugin a full one. Its own FormIDs are written in the full form then, in the records, in
links, and in the voice file numbers of dialogue lines. It works as `--clear-medium` does for a medium plugin.

    > sf-mod-check edit VanguardSimulatorPass.esm --out new\VanguardSimulatorPass.esm --clear-light
    edit clear-light: type: light -> full; 31 record IDs and 57 links are written as a full plugin's now
    WARNING: the game counts full, medium and light masters apart, so in a plugin that has VanguardSimulatorPass.esm as a master, FormIDs name other records once VanguardSimulatorPass.esm is a full plugin and not a light one. Make the change before other plugins use it, or save each of them again in the Creation Kit with the new file.
    RESULT: KEPT (3 proofs passed; VanguardSimulatorPass.esm; 1 warning about the new type; 11.3 s)

The plugin there is our Vanguard Simulator Pass 1.0.0. Some light plugins store their own FormIDs in the full form
already. Then the line says so, and only the flag changes.

**Voice files don't have to be renamed, as long as the plugin keeps its file name.** They are in a folder with the
plugin's name, and the name of each file holds the last six digits of its line's number, which don't change.

It refuses:

- a plugin that isn't light, or that has the medium flag too;
- a plugin with records of its own below `000800`, because a number that small can also be a count or an index;
- a plugin with a record of its own past `000FFF`;
- a link in a field that `edit` can't renumber;
- a dialogue line whose voice file number says only that the file is a light plugin's, when the plugin has a light master
  too.

**`--set-esm` and `--clear-esm`** set and clear the master flag, and bring the header's [ONAM list](#the-onam-list-since-0410)
up to date.

    > sf-mod-check edit MyMod.esm --out new\MyMod.esm --set-esm
    edit set-esm: the master flag is set; the header's ONAM list isn't needed

**`--clear-esm` keeps the ONAM list**, when the plugin needs one, and a `WARNING` says why. Nobody has tested for
sf-mod-check how the game loads a plugin without the master flag, be it an `.esm` or an `.esp` file. If it still treats the file as a master, it ignores changes to a master's
temporary references that aren't in that list. So look at the mod in the game before you share it. An example, on the
plugin of our Clean Hit 1.2.1:

    > sf-mod-check edit CleanHit.esm --out new\CleanHit.esm --clear-esm
    edit clear-esm: the master flag is cleared; the header's ONAM list isn't needed
    WARNING: all of the game's own plugins have the master flag, and nobody has tested for sf-mod-check how the game loads a plugin without it, be it an .esm or an .esp file, or a plugin that has such a file as a master. Look at the mod in the game before you share it.
    RESULT: KEPT (3 proofs passed; CleanHit.esm; 1 warning about the header; 9.3 s)

**`--set-author` and `--set-description`** change the two texts in the plugin's header. The report shows the old and the
new text.

    > sf-mod-check edit MyMod.esm --out new\MyMod.esm --clear-light --set-author "Other"
    edit clear-light: type: light -> full; 1 record ID and 0 links are written as a full plugin's now
    edit set-author: author: "My Name" -> "Other"

The texts are stored in Windows-1252, as the Creation Kit does, or as UTF-8 with a `WARNING` when a letter isn't in
there. An empty text (`--set-description ""`) takes the old one out. A text can start with dashes, but it can't be
exactly the name of an option of `edit`. A text that the plugin has already is refused. When the same text is stored in
another encoding, it is written again, and the report says so. With `--as-overrides`, the new plugin gets the texts, and
`--preview` shows them too. The author `sf-mod-check patch` is refused.
When you change that author in a patch that `patch` made, a `WARNING` says that `patch` no longer replaces the plugin with
a newer one.

Give each of these options once. A flag that is as you ask already is refused.

### Make a record from nothing: `--new-record` (since 0.43.0)

`--new-record "<type>=<EditorID>"` makes a record under the plugin's next free FormID. Repeat it for more records.

| Type | What it is |
|---|---|
| `MESG` | a message |
| `FLST` | a form list |
| `GLOB` | a global |
| `KYWD` | a keyword |
| `COBJ` | a recipe |
| `MISC` | a misc item |
| `LVLI` | a leveled item list |
| `LMSW` | a material swap |

The record has the fields that all official records of its type have, with the value that nearly every official record
with nothing to say there has. A `MISC` gets no model. `--type`, `--where`, and `--set` can choose the new record and fill
it in the same run. `--preview` lists the new records and writes nothing.

An example, in a new light plugin that has Starfield.esm as its master. The command is shortened, and `...` marks more
`--set` options.

    > sf-mod-check edit step2\BejNewTest.esm --out step3\BejNewTest.esm --new-record MESG=BejNewTest_Message --new-record MISC=BejNewTest_Result --new-record COBJ=BejNewTest_co_Result --type MISC --where "EditorID = BejNewTest_Result" --set "Name=Test Recipe From Nothing" ...
    edit new-record 000800:BejNewTest.esm: MESG BejNewTest_Message
    edit new-record 000801:BejNewTest.esm: MISC BejNewTest_Result
    edit new-record 000802:BejNewTest.esm: COBJ BejNewTest_co_Result
    changed MISC BejNewTest_Result [000801:BejNewTest.esm]: Name: none -> "Test Recipe From Nothing"
    ...
    NOTE: COBJ BejNewTest_co_Result has no workbench and no object that it makes, which only you can choose: --set WorkbenchKeyword=... and --set CreatedObject=... with --type COBJ --where "EditorID = BejNewTest_co_Result".
    NOTE: Nobody has yet tried a record that sf-mod-check made from nothing in the game: look at it in the game before you share the mod.
    RESULT: KEPT (3 proofs passed; BejNewTest.esm; 3 records made; 1 record changed; 14.7 s)

Nobody has yet tried a record that sf-mod-check made from nothing in the game: look at it in the game before you share the mod.

**Fill a record in** as any other, in the same run or the next one:

- A recipe: `--set WorkbenchKeyword=WorkbenchIndustrialKeyword --set CreatedObject=<your item> --add-row
  ConstructableComponents --set "ConstructableComponents[last].Component=ResInorgCommonIron" --set
  "ConstructableComponents[last].RequiredCount=1"`.
- A form list: `--add-to Items=<record>`. When neither the plugin nor a master has a form list with an entry, run
  `--add-master Starfield.esm` first.
- A leveled item list: `--add-row Entries --set "Entries[last].Reference=<record>"`.
- A material swap: `--add-row REFL.Keywords --set "REFL.Keywords[last]=<record>"`.
- A global: `--set Data=2.5`.

It refuses:

- another type, and names the `copy --as-new` command instead;
- an EditorID that the plugin or a master has already, or one with other characters than the letters A to Z, digits, `_`,
  and `-`;
- a localized plugin, because its texts are in string files;
- a plugin with no free ID left for the new record;
- a new `LMSW` when neither the plugin nor a master has one to take the layout from. Add `--add-master Starfield.esm`
  in a run of its own first.

### The ONAM list (since 0.41.0)

In a plugin with the master flag, the game ignores changes to a master's temporary references that aren't in the header's
ONAM list. `--rebuild-onam` writes that list again from the plugin's records. Changed navmeshes, topics, lines, scenes,
and dialogue branches of a full or medium master go in it too. It is refused when the list is right already, and for a
plugin without the master flag. `gap` tells you when a plugin needs this.

    sf-mod-check edit MyMod.esm --out new\MyMod.esm --rebuild-onam

### Make an override a partial form: `--make-partial` (since 0.44.0)

A partial form sets only some fields of a record, and the game takes the others from the plugins that load before
yours. `--make-partial <record>` makes your override such a form. Name the record by its EditorID or FormKey, and repeat
the option for more records. **Nobody has tried a record made this way in the game yet.** Try it on a copy of a save
first. The Creation Kit's documents say nothing about partial forms.

This example uses made-up changes to four vanilla records. Not every line is shown.

    > sf-mod-check edit PSfCase.esm --out PSfPart.esm --make-partial CityNeonLocation --make-partial DR010World --make-partial CityNeonCore --make-partial COM_Companion_SarahMorgan
    edit make-partial 015FFE:Starfield.esm: LCTN CityNeonLocation [015FFE:Starfield.esm] is a partial form now: it changes Properties, AddedSpecialReferences; 15 of 18 subrecords left to its master (it holds EDID, PRPS, ACSR)
    edit make-partial 009E99:Starfield.esm: QUST COM_Companion_SarahMorgan [009E99:Starfield.esm] is a partial form now: it changes no field of its master's; 179 of 181 subrecords left to its master (it holds EDID, VMAD)
    RESULT: KEPT (3 proofs passed; PSfPart.esm; 4 overrides made partial forms; 32.8 s)

It takes interior cells, locations, quests, and worldspaces, because the official plugins have partial forms of those
only. An exterior cell, or a cell with a place in a worldspace's grid, stays a full override.
The new form keeps what an official form of its type holds, and your override may change only what theirs change.

| Type | What the new form holds | What your override may change |
|---|---|---|
| Interior cell | The EditorID | Nothing |
| Location | The EditorID, and the lists of added entries that changed. When the properties changed, the first property list and every list of added entries | Those lists |
| Quest | The EditorID and the script data | Nothing |
| Worldspace | The EditorID, the components, the outer bounds, and `OFST` and `CLSZ` when present | The outer bounds, `OFST`, and `CLSZ` |

**These are refused**, with exit code 2 and no new file.

- **A record that can't take the form.** Examples are another record type, an exterior cell, your plugin's own record, a
  partial form, a deleted record, and a record without an EditorID.
- **A change that no official form of the type makes.** The message names the field.
- **A field that the master has and your override lacks.** The master's value would come back. Two kinds of data may be
  missing: the lists that only a location's own plugin holds, and what the Creation Kit makes anew for a worldspace
  (`RNAM`, `OFST`, and `CLSZ`).
- **A quest with another script property value.** sf-mod-check counts such a value in a partial quest as not used by
  the game ([Traps](#traps-wrong-answers-with-no-error)). Another order of the quest's script data is no change.
- **A location that changes its properties and has no list of added entries.** Two lists of properties have the same
  name in the file.
- **A translated text that differs from the master's.** This holds for every language of a localized plugin.
- **A record that the program can't compare in full.** An example is a copy or a text that can't be read.

A plugin that isn't localized holds one text, which is compared with the master's English text only. With the partial
form, the game shows the master's translations again in other languages.

In one run `--make-partial` goes only with `--set-light`, `--set-medium`, `--set-author`, and `--set-description`. The
proof lays the new form over the masters' copies and compares every field with your full override. With `--json`, each
such edit has `type`, `editorId`, `sets`, and `leftOut`.

### Change many records at once (since 0.39.0)

`--type` names the record type, and `--where` narrows it down with the filters of
[`find --where`](#list-records-by-field-find---where). Then say what to change.

- **Set a value.** `--set "Weight=2.5"` gives a field a new value. It can be a number, a text, or a link to a record
  (`--set "Race=MyMod_Race"`). A dot names a part of a field (`Weight.Thin`). You can put one
  space on each side of the `=`: `Name = Big cup` sets "Big cup". Any other space after the `=` becomes part of a text.
- **Set a named value (0.40.0).** `--set "Type=Disease"` takes the name in any letter case. The value's number works
  too, also as a 0x number.
- **Set true or false (0.40.0).** `--set "VendorValues.BuysStolenItems=true"` or `=false`. Nothing else is taken, so
  `1` and `0` are refused. It works for the `Data` of a true/false game setting too.
- **Set a file's path (0.40.0).** `--set "Model.File=MyMod\Cup.nif"` stores the path as you type it. No file is read,
  copied, or looked for.
- **Set or clear one flag (0.40.0).** `--add-to "Flags=Essential"` sets a flag, and `--remove-from "Flags=Essential"`
  takes it out. The other flags stay. Give the option once for each flag.
- **Set all flags at once (0.40.0).** `--set "Flags=0x30"`, `--set "Flags=48"`, or `--set "Flags=Unique, Female"`.
  `--set "Flags=0"` takes out every flag that `find` shows in the field.
- **Change a list.** `--add-to "Keywords=MyMod_Keyword"` puts a record at the end of a list, and `--remove-from` takes
  one out. The lists are `Keywords`, `AttachParentSlots`, `ForcedLocations`, the `Items` of a form list or an outfit,
  an armor addon's `AdditionalRaces`, an NPC's `HeadParts` and `Packages`, and the `ActorEffect` of an NPC or race.
- **Look first.** `--preview` lists each record with its old and new value and writes nothing. `--out` isn't needed then.
- **Write a patch.** `--as-overrides` writes a new plugin that holds only the changed records, as overrides. It has your
  plugin as a master.

Only records that the plugin itself holds are changed, its overrides included. A record that has the value already stays
as it is and is counted. When one record can't be changed safely, nothing is written, and the message names it. These
options go in one run with each other and with `--set-light`, `--set-medium`, `--new-record`, `--set-author`, or
`--set-description` only. `--as-overrides` and `--preview` go with them too.

**Which names are taken (0.40.0).** You can give a named value or a flag by its number, whether its name is proven or
not. `--add-to` and `--remove-from` refuse 0, which is no flag, and `--add-to` refuses a bit that the record doesn't
show as a flag, such as an NPC's 0x80 ([Known limits](#known-limits)). A name works only when it is
proven for Starfield. That means a comparison with another program's names agreed on its value, or sf-mod-check
corrects the name (0.38.1) and you give the corrected one. Any other name is refused, and the refusal gives the number
to use. For example, only numbers work for an NPC's `Confidence` and for a voice type's `Flags`. This preview asks for
a name that isn't proven, on a game record:

    > sf-mod-check edit Starfield.esm --type NPC_ --where "EditorID = Crew_Elite_AdoringFan" --set "Confidence=Brave" --as-overrides --preview
    edit refused: NPC_'s Confidence shows 3 as Brave, but that name isn't proven for Starfield, so --set doesn't take it.
    Give the number if it is the value you want: --set "Confidence=3".

**Two sets of flag names are corrected (0.43.0).** A scene actor's flags and a key's flags were one bit off. The names
now follow the Creation Kit's boxes:

| Field | Bit | Name up to 0.42.0 | Name since 0.43.0 |
|---|---|---|---|
| a scene actor's flags | 0x4 | RunOnlyScenePackages | CanBeRemoved |
| | 0x8 | NoCommandState | RunOnlyScenePackages (the Creation Kit: "Scene Packages Only") |
| | 0x10 | no name | NoCommandState |
| a key's flags | 0x1 | NonInstancedKey | AllowQuestItemCrafting |
| | 0x2 | no name | NonInstancedKey (it clears "Instanced Key") |

A saved `find --where` filter or a spec that uses one of these names now means another bit. A number means the same as
before. Up to 0.42.0 `edit` refused all these names and asked for the number. Since 0.43.0 it takes the two names of a key
and a scene actor's `RunOnlyScenePackages`. `CanBeRemoved` and `NoCommandState` aren't proven, so it still asks for their
numbers, 0x4 and 0x10.

**What else it changes (0.42.0).** `--set` also reaches the rows and parts of fields, script properties, leveled list
entries, cells, worldspaces, placed objects, and dialogue ([Edit any field](#edit-any-field-since-0420)). It also adds a
field that a record doesn't store. What it refuses is listed under
[What stays refused](#what-stays-refused-known-limits). `sf-mod-check flags` shows a record's header flags.
`edit --persistent` changes the persistent flag, and `edit --remove` removes a record.

**The new kinds, run on game records (0.40.0).** These ran on a copy of Starfield.esm with its string archive beside it.
The first sets two flags of a leveled list, the game's ammo list `LL_Ammo_Kore`:

    > sf-mod-check edit Starfield.esm --out FlagsAgain.esm --type LVLI --where "EditorID = LL_Ammo_Kore" --add-to "Flags=CalculateFromAllLevelsLessThanOrEqualPlayer" --add-to "Flags=CalculateForEachItemInCount" --as-overrides
    changed LVLI LL_Ammo_Kore [0ED7D4:Starfield.esm]: Flags: CalculateFromAllLevelsLessThanOrEqualPlayer added, now CalculateFromAllLevelsLessThanOrEqualPlayer, CalculateForEachItemInCount
    ...
    RESULT: KEPT (3 proofs passed; FlagsAgain.esm; 1 record changed; 23.5 s)

The next two change a named value and a file's path:

    > sf-mod-check edit Starfield.esm --out NamedAgain.esm --type SPEL --where "EditorID = ENV_SuppressSoak_ExtremeEnvironment_Toxic_Ability" --set "Type=Disease" --as-overrides
    changed SPEL ENV_SuppressSoak_ExtremeEnvironment_Toxic_Ability [066271:Starfield.esm]: Type: Ability -> Disease
    ...

    > sf-mod-check edit Starfield.esm --out PathAgain.esm --type PROJ --where "EditorID = ImpactGrenadeProjectile" --set "Model.File=Weapons\impact_shrepnelgrenade\GrenadeImpact_Projectile.nif" --as-overrides
    changed PROJ ImpactGrenadeProjectile [05516E:Starfield.esm]: Model.File: "Weapons\FragGrenade\GrenadeFrag_Projectile.nif" -> "Weapons\impact_shrepnelgrenade\GrenadeImpact_Projectile.nif"
    ...

None of our mods changes a true/false value in a game record, so this last one is only a test on a game faction:

    > sf-mod-check edit Starfield.esm --out BoolTrue.esm --type FACT --where "EditorID = Vendor_ShipServices_RedMileFaction" --set "VendorValues.BuysStolenItems=true" --as-overrides
    changed FACT Vendor_ShipServices_RedMileFaction [003BB6:Starfield.esm]: VendorValues.BuysStolenItems: false -> true
    ...

**Localized plugins.** A translated text of a localized plugin, such as a name or a text game setting, can be set only
with `--as-overrides`. A text that the game doesn't translate, such as a keyword's Notes, can be set without it.

**From Starfield.esm.** `--as-overrides` takes records from a localized plugin too, such as Starfield.esm and most
official plugins. The new plugin has no string files. It holds the records' English texts itself, so a game in another
language shows those records in English. The report counts the texts. A record with a text that isn't in the English
string tables is refused by name, and then nothing is written. 85 spacesuits and packs of Starfield.esm are such
records.

The first example previews a change to our own Astroneer Reloaded 1.3.4:

    > sf-mod-check edit AstroneerReloaded.esm --type MISC --where "Name ~ Salvage" --set Weight=0.5 --preview
    sf-mod-check 0.39.0 edit: AstroneerReloaded.esm, preview
    would change MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Weight: 2 -> 0.5
    would change MISC ResourceSalvageHauler [0008BB:AstroneerReloaded.esm]: Weight: 2 -> 0.5
    ...
    RESULT: PREVIEW (5 records would change; nothing was written; 5.1 s)

The same change can go into a light plugin of overrides:

    > sf-mod-check edit AstroneerReloaded.esm --type MISC --where "Name ~ Salvage" --set Weight=0.5 --as-overrides --set-light --out LighterSalvage.esm
    sf-mod-check 0.39.0 edit: AstroneerReloaded.esm -> LighterSalvage.esm
    edit set-light: type: full -> light
    changed MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Weight: 2 -> 0.5
    ...
    overrides: 5 records in a new plugin with the masters Starfield.esm, AstroneerReloaded.esm
    proof diff: passed: only the intended changes: 1 header change, 5 records with the new values (each re-proved), 5 changed records, 0 renumbered without a change in meaning, 0 the same
    ...
    RESULT: KEPT (3 proofs passed; LighterSalvage.esm; 5 records changed; 9.9 s)

The third example swaps a keyword. It takes one out and adds another in the same run:

    > sf-mod-check edit AstroneerReloaded.esm --type MISC --where "Name ~ Salvage" --remove-from Keywords=ResourceRarity00Common --add-to Keywords=ResourceRarity01Uncommon --out AstroneerReloaded-uncommon.esm
    sf-mod-check 0.39.0 edit: AstroneerReloaded.esm -> AstroneerReloaded-uncommon.esm
    changed MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Keywords: ResourceRarity00Common [06FDB4:Starfield.esm] taken out, 1 left
    changed MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Keywords: ResourceRarity01Uncommon [06FDB5:Starfield.esm] added, 2 in all
    ...
    RESULT: KEPT (3 proofs passed; AstroneerReloaded-uncommon.esm; 5 records changed; 14.7 s)

The fourth example was run on a copy of Starfield.esm with its string archive beside it:

    > sf-mod-check edit Starfield.esm --type MISC --where "Keywords exists" --where "Name exists" --set Weight=0.25 --as-overrides --out VanillaMisc.esm
    sf-mod-check 0.39.0 edit: Starfield.esm -> VanillaMisc.esm
    changed Weight in 1118 MISC (--set Weight): Digipick, Credits, AK_Plushy_01 and 1115 more
      (--json or --log names every one)
    already so: 79 of the records chosen, left as they are
    overrides: 1118 records in a new plugin with the masters Starfield.esm
    texts: 1167 English texts of Starfield.esm are in the new plugin itself, which has no string files. A game in another language shows them in English too.
    ...
    RESULT: KEPT (3 proofs passed; VanillaMisc.esm; 1118 records changed; 23.7 s)

### Work a value out from the old one (since 0.43.0)

`--set` with a sign before its `=` works out each new value from the old one: `"Value*=1.25"`, `"Value/=2"`,
`"Weight+=0.5"`, or `"Weight-=0.5"`. It needs `--type`, and it takes `--where`, `--preview`, and `--as-overrides` like any
`--set`. `--round nearest`, `--round down`, or `--round up` after it makes the result a whole number. A result with decimals
is refused in a whole-number field without `--round`. `--min` and `--max` after it limit the result. A record that doesn't
have the field is left as it is, and a `NOTE` counts them. A share is counted in percent, so 25% with `+=5` is 30%.
`--min` and `--max` count in percent there too. Without a sign, a share takes a part of 1 as before:
`"Entries[0].ChanceNone=0.3"` means 30%.

- `--round`, `--min`, and `--max` belong to the `--set` before them, so each `--set` can have its own.
- The result is rounded before the limits are applied. `nearest` takes a half away from zero, so 2.5 is 3.
- The result is worked out with the digits that `find` shows, so 0.1 times 3 is 0.3.
- Some fields are stored in steps. A `NOTE` says so, and the report shows what the record really holds.
- One part of a row works too, as in `--set "Entries[0].Count*=2"`.
- Arithmetic on the flags in a record's header is refused. Use `--add-to` and `--remove-from`.

This run raises the value of the game's ship items by a quarter, up to 1000.

    sf-mod-check edit Starfield.esm --out FoodWeight.esm --as-overrides --type ALCH --where "EditorID ~ Ship" --set "Value*=1.25" --round nearest --max 1000
    changed ALCH ShipRepairKit [03FB19:Starfield.esm]: Value: 1250 -> 1000
    changed ALCH Drink_Alc_DrinkPack_Crafted_DisastrousShipwreck [29B042:Starfield.esm]: Value: 350 -> 438
    changed ALCH Food_CentauriMills_ShipsOLine [2C7239:Starfield.esm]: Value: 90 -> 113
    ...
    RESULT: KEPT (3 proofs passed; FoodWeight.esm; 3 records changed; 40.8 s)

### Change records in a spreadsheet: `--import-table` (since 0.43.0)

Write a table of records with `find --export`, change cells in a spreadsheet, and save it as CSV UTF-8 or Unicode Text.
`edit --import-table` then gives the records their new values. Only changed cells change anything, and the report lists each
one with its old and new value.

    sf-mod-check find --plugin Starfield.esm --type ALCH --where "EditorID ~ Ship" --fields Value,Weight --export ships.tsv
    RESULT: FOUND 3 records (1 s)

After one weight was changed in the file, the second run reads it back.

    sf-mod-check edit Starfield.esm --out ShipItems.esm --as-overrides --type ALCH --import-table ships.tsv
    changed ALCH ShipRepairKit [03FB19:Starfield.esm]: Weight: 10 -> 2.5
    already so: 2 of the records chosen, left as they are
    ...
    RESULT: KEPT (3 proofs passed; ShipItems.esm; 1 record changed; 51.8 s)

- **The FormKey column says which record a row is for.** Keep it. Leave `EditorID`, `Name`, `Type`, and `Winner` as they
  are, because they show that a row still belongs to its record. You can take out other columns and whole rows, and the
  order of the rows doesn't matter.
- **One wrong row stops the run.** Every row is checked first, and the message names the line. Nothing is written.
- **A link takes an EditorID, a FormKey, or both as `find` writes them.**
- **A cell's text goes into the plugin as it stands.** A backslash is a backslash, so `textures\new\tiles.dds` stays
  that path. A line break or a tab in a text is a real one in the cell. A `'` before `=`, `+`, `-`, or `@` is taken off.
- **A spreadsheet's way to write a value is no change**, such as `TRUE` for true, `12.50%` for 12.5%, or `5.0` for 5.
  A number that the spreadsheet cut short is no change, and a `NOTE` counts such numbers. That is a number with fewer
  digits when the record's number is longer than the 11 characters that a spreadsheet shows, a very small or very large
  one with three digits, such as `1.19E-07` for 1.1920929E-07, or a share with two decimals that is the record's share
  rounded, such as `24.61%` for 24.6094%. Any other number that differs is a change.
- **A number too large for its field is refused,** and the message names the line.
- **A column of packed data works** when `--set` takes that path, such as `REFL.PreviewModelPath`.
- **A table that `--tsv` wrote is read too.** A changed cell with `\n` or `\t` is refused when the record's text has real
  line breaks or tabs. Write that table with `--export`.
- **`--where` leaves rows out,** and a `NOTE` counts them. `--preview`, `--as-overrides`, and `--json` go with
  `--import-table`.
- **`--import-table` goes in no run with `--set` or the other options that change fields.** Use two runs.

### Edit any field (since 0.42.0)

`--set` can change nearly every field that `find <record> --full` prints. That includes a part of a field, a row of a
list, a condition, and packed data. It works in every record type except navmeshes (NAVM) and the navmesh map (NAVI), so
cells, worldspaces, placed objects, topics, lines, scenes, and dialogue branches are included. A field that the record
doesn't store yet is added. What stays refused is listed under [What stays refused](#what-stays-refused-known-limits).

The options of this part need `--type`. They take `--where`, `--as-overrides`, and `--preview`, and they write only
`--out`. Changes are made in the order of the command line, with one exception for `--add-to` and `--remove-from`
([Rows of a list](#rows-of-a-list)).

#### The path language

A path names one place in a record. The names are the ones that `find <record> --full` prints, and rows count from 0.

| Path | Means |
|---|---|
| `Model.File` | A part of a field |
| `Conditions[2]` | Row 2 of a list |
| `Scripts[last]` | The last row. With several records, each record has its own last row |
| `Scripts[Name=MyScript]` | The row whose part has this value. It must fit exactly one row, or the run is refused |

The `=` that splits an option is the first one outside brackets. So `Scripts[Name=A].Properties[Name=B].Data=5` sets the
`Data` of a property.

#### Values

A value is written as `find` prints it. It can be a number, a text, `true` or `false`, a named value, a link, or a set
of flags. A link takes an EditorID or a FormKey. The records that the game makes itself can be named too, such as
`PlayerRef` or `000014:Starfield.esm`. The other kinds are these.

| Kind | Written as |
|---|---|
| A point | `1.5, 2, 3` |
| A color | `255, 128, 0`. A fourth number is the alpha value. It is refused where the field stores none |
| A share | `25%` or `0.25` |
| A time | `05:30` |
| A GUID, or a code of four letters | As `find` prints it |
| Raw bytes | Hex, such as `01 08` |

`--set "Flags=0"` takes out every flag, and `--set "Flags=PlayerDialogue,"` with nothing after the comma is refused.
`--add-to` and `--remove-from` set and clear one flag at any path, such as `Aliases[0].Flags`.

`--add-to` and `--remove-from` also take a list's row, and the row must be named. `Aliases.Flags` is refused, and the
message says so. `--remove-from` leaves a record that doesn't store the flags as it is. Each flag option has its own line in
the report, also in `--json`.

Some fields store a value in steps, such as a climate's times and the chance in a leveled list's rows. A value that the field can
hold is stored as typed. Any other one becomes the nearest value that the field can hold. A dialogue line's `Flags.ResetHours` is cut down to a step instead, as the game's own
lines are, so 1 is stored as 0.9997711. The report shows the stored value, and only for a value that the
field couldn't hold, a `NOTE` names the value that you typed.
`--json` has the same lines in `notes`. A record that has the stored value already is "so already". A flag that the field
has no room for is refused. The report shows a share with its decimals, such as `12.5%`.

This changes one line of dialogue in our own Astroneer Reloaded 1.3.4.

    > sf-mod-check edit AstroneerReloaded.esm --out new\AstroneerReloaded.esm --type INFO --where "EditorID = MAIN_PlayerModifyShips01" --set "Responses[0].ResponseText=Try it."
    changed INFO MAIN_PlayerModifyShips01 [00090C:AstroneerReloaded.esm]: Responses[0].ResponseText: "I'd like to modify my ships." -> "Try it."
    proof diff: passed: only the intended changes: 0 header changes, 1 record with the new values (each re-proved), 1 changed record, 0 renumbered without a change in meaning, 718 the same
    ...
    RESULT: KEPT (3 proofs passed; AstroneerReloaded.esm; 1 record changed; 18.4 s)

#### Rows of a list

Four options change the rows of a list and take fields out. Rows count from 0, as `find <record> --full` prints them.
Options run in the order given, and each sees the rows as the ones before it left them. The exception is that all
`--add-to` and `--remove-from` options for one list are made together, where the first of them stands. A list inside a row
works too, such as `VirtualMachineAdapter.Scripts[0].Properties`.

| Option | Does |
|---|---|
| `--add-row "<list>"` | Adds an empty row at the end. A later `--set "<list>[last].<part>=<value>"` fills it |
| `--add-row "<list>=<row>"` | Adds a copy of a row at the end. The row is `[0]`, `[last]`, or a value that only that row has, such as `[Component=ResOrgCommonFiber]` |
| `--remove-row "<list>[<row>]"` | Takes one row out |
| `--move-row "<list>[<row>]=<place>"` | Moves a row to a place, which is a number or `last` |
| `--clear "<field>"` | Takes a field out |

- **A link that must stay.** `--clear` sets a link that the record always stores to none.
- **A list that must stay.** A list that every record of the game's own files has, such as a quest's Aliases, stays with no
  rows.
- **A cleared list.** `--clear` on a list goes the same way as taking out every row, so it is refused where that is.
- **The old value.** `--clear` reports it as `find` shows it. In a localized plugin a text comes from the plugin's English
  string tables. When they don't have it, the report says `a text that isn't in the plugin's string files`, and `oldValue` is
  null in `--json`.
- **A material swap.** It can be taken out of an override, also with `--as-overrides`.
- **A broken link.** A row can be picked by a record that is missing, so a row with a broken link can be taken out.
- **A condition.** `--add-row Conditions` adds one, and `--set "Conditions[last].Function=..."` and the other parts fill it.
- **A copied number.** A copy of a row that has a number of its own, such as an alias's ID, a quest stage's Index, or a perk
  effect's PerkEntryID, is named in the report. Give it another one with `--set`.

Some rows are named or counted by number elsewhere. These numbers follow the row.

| List | What follows |
|---|---|
| The stages of a destructible object | Each stage's Index, and the number of stages |
| The entries of a form list | The conditions of each entry |
| The ranks of a perk | The rank that each effect names |
| The object templates of a record | The parent that other templates name |
| The log entries of a quest stage | The log entry that a script fragment names |

This adds a component to a recipe of the game, as an override in a new plugin.

    > sf-mod-check edit Starfield.esm --out Bandage1.esm --as-overrides --type COBJ --where "EditorID = co_Chem_affl_Bandage_01" --add-row ConstructableComponents --set "ConstructableComponents[last].Component=077821:Starfield.esm" --set "ConstructableComponents[last].RequiredCount=2"
    changed COBJ co_Chem_affl_Bandage_01 [0C18ED:Starfield.esm]: ConstructableComponents: row 2 added, empty: ConstructibleObjectComponent{Component=Null, RequiredCount=0, CurveTable=Null}
    changed COBJ co_Chem_affl_Bandage_01 [0C18ED:Starfield.esm]: ConstructableComponents[last].Component: none -> ResOrgCommonFiber [077821:Starfield.esm]
    changed COBJ co_Chem_affl_Bandage_01 [0C18ED:Starfield.esm]: ConstructableComponents[last].RequiredCount: 0 -> 2
    RESULT: KEPT (3 proofs passed; Bandage1.esm; 1 record changed; 44.6 s)

This line takes a line's shared dialogue out. It uses made-up names.

    sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --type INFO --where "FormKey = 000801:MyMod.esm" --clear SharedDialog

The refusals say what to do. These are the ones about rows.

- **A full list.** A leveled list and the stages of a destructible object hold 255 rows. Put the new entry in a second
  leveled list, and name that list in a row of the first.
- **A list with fixed rows.** An example is a weather's `Clouds`. No row can be added, taken out, or moved.
- **A row of an unknown kind.** An empty row can't be added to `Components`, `Aliases`, or a perk's `Effects`. Copy a row
  that is like the new one, then change it with `--set`. A message's `MenuButtons` also take a copy, because an empty row
  stores nothing.
- **A place or a value that fits no single row.** A place that isn't there, or a value that two rows have, is refused.
- **A list that is made together.** A row option or `--clear` with `--add-to` or `--remove-from` for the same list in one
  command is refused. So is a `--set` on a numbered row, or a `--copy-field` of that list, that stands between two of them.
  Use two runs, the second one on the new file of the first.
- **A field that `--clear` can't take out.** It is a value that the record always stores, an EditorID, the only stored
  field of a row, or a field that says where the record stands, such as a scene's Quest or a cell's Grid. The number of
  stages of a destructible object goes only with the stages. A cell's `Flags` stay when clearing them would take the
  interior flag off. A field that isn't a list takes no row option.

These rows and lists are refused because other data goes by them.

| Refused | When |
|---|---|
| An object template that another one names as its parent | It is taken out. Give the other one another parent first |
| A quest stage or log entry, a perk rank or effect, or a terminal menu item | It is taken out, and a script fragment names it. Take the fragment out first |
| A scene's phase | Something names it or a later one. Change the phases in the Creation Kit |
| A ship module's parts, and the two lists of a display case | Always |
| The two water height lists of a worldspace, a faction's ranks, and a snap template's nodes | Always |
| `XCLAs` of a cell, `HNAM` and `LnamEntries` of an LGDI record, and `Scenes` and `XNAMs` of an SCCO record | Always |
| `CounterEffects` of a magic effect, `Items` of a WKMF record, and `ComponentDisplayIndices` of an ALCH or KEYM record | Always |
| A package's `ProcedureTree`, a location's two enable point lists, and a race's `Subgraphs` | Always |
| `Resources` of an ALCH or KEYM record | The record has `ComponentDisplayIndices` |
| Marker files and marker parameters of furniture, a location's two property lists, and a destructible object's stages and resistances | The other list of the pair has rows |

#### Conditions

`find --full` prints a condition as one line, and `--set` reaches its parts by these names: `Function`, `First`,
`Second`, `Third`, `Value`, `Operator`, `RunOn`, `Reference`, and `Or`.

- **A parameter.** `First` takes a record, and also `alias 3` or `package data 3`, as `find` prints them.
- **A new function.** A parameter of the same kind stays. A number starts at 0, and the report says so. A parameter of
  another kind must be given after the function in the same run, or be emptied with `--clear "Conditions[0].First"`.
- **Run on.** `RunOn` takes the name or the number. `RunOn=Reference` needs `Reference` after it. `QuestAlias`,
  `PackageData`, and `EventData` need `Third` after it.
- **Other letters.** A text in a condition, such as the variable name of `GetVMQuestVariable`, can only have letters that
  Windows-1252 has. Another one is refused.

These run on the plugin `DLCStartControl-ShatteredSpaceAddon.esm` of our own DLC Start Control - Shattered Space 1.0.2.
They were only run to prove the options, so don't change the mod this way.

    > sf-mod-check edit DLCStartControl-ShatteredSpaceAddon.esm --out new\DLCStartControl-ShatteredSpaceAddon.esm --type SMQN --where "EditorID = SFBGS001_MQ01_QuestNode" --set "Conditions[5].Function=GetQuestCompleted"
    changed SMQN SFBGS001_MQ01_QuestNode [026980:ShatteredSpace.esm]: Conditions[5].Function: GetQuestRunning([0121DB:ShatteredSpace.esm]) == 0 (run on Subject) -> GetQuestCompleted([0121DB:ShatteredSpace.esm]) == 0 (run on Subject)
    ...

    > sf-mod-check edit DLCStartControl-ShatteredSpaceAddon.esm --out new\DLCStartControl-ShatteredSpaceAddon.esm --type SMQN --where "EditorID = SFBGS001_MQ01_QuestNode" --set "Conditions[0].RunOn=Reference" --set "Conditions[0].Reference=PlayerRef"
    changed SMQN SFBGS001_MQ01_QuestNode [026980:ShatteredSpace.esm]: Conditions[0].RunOn: Subject -> Reference
    changed SMQN SFBGS001_MQ01_QuestNode [026980:ShatteredSpace.esm]: Conditions[0].Reference: none -> PlayerRef [000014:Starfield.esm]
    ...

#### Raw bytes: `--set-raw`

`--set-raw "<subrecord>=<hex>"` gives one stored subrecord new bytes, whole. `DNAM[1]` is the second `DNAM` of the
record. Use it when `--set` refuses a field and you know the bytes. This line uses made-up names.

    sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --type SPEL --where "EditorID = MyMod_Spell" --set-raw "MDOB=01 08 00 00"

The run prints a warning, because sf-mod-check can't tell what the bytes mean. For a global's `FLTV` it reads:

    WARNING: sf-mod-check can't tell what the bytes that --set-raw put into FLTV mean. Look at the record with `sf-mod-check find <record> --full` and test the plugin in the game.

`--set-raw` is refused for navmeshes, also the one that another record holds in `NVNM`. It is refused for `EDID`, for
bytes that leave the record unreadable, and together with `--as-overrides`. A record's number in the bytes could name another record in the new plugin. To do
this as an override, run `sf-mod-check copy` as a second step.

#### Record flags, copied fields, and one EditorID

- **A flag of the record itself.** `--add-to "MajorRecordFlagsRaw=<flag>"` adds one flag of the record's header, and
  `--remove-from` takes one out. The other flags stay. The flag goes by the name that `sf-mod-check flags` shows for the
  record type, in capitals or not, or by its number, such as `0x800` or `2048`. A flag whose name isn't proven for Starfield
  goes by its number.
- **A field from another record.** `--copy-field "<field>=<record>"` gives the chosen records the field as the named record
  has it. The field can be a single value, a group such as `Model`, a part of a group, a whole list such as `Keywords`, or
  the scripts with their settings, `VirtualMachineAdapter`. The record can belong to a master. The plugin's own copy is read
  when it holds the record, and otherwise the copy of the last master that holds it. When that copy is a partial form
  without the field, the copy before it is read. The record can be of another type when both types have the field in the
  same form. The field is read as it was before the run.
- **One record's name.** `--set "EditorID=<new name>"` with a `--where` that picks one record renames it. The name must be
  free in the plugin and its masters. A name with letters outside Windows-1252, such as Cyrillic, is stored as UTF-8, as
  `--rename-editorids` stores it. When that type of record is found by its name, the line of the change ends with a
  WARNING. That WARNING isn't in the `warnings` list of `--json`. It renames only the plugin's own records, so it is refused
  with `--as-overrides`.

The flags and the copied fields work with `--as-overrides`. A copied
field that holds record numbers in plain bytes gives the plugin of overrides every master of the input plugin. These run on our own Astroneer Reloaded 1.3.4.

    > sf-mod-check edit AstroneerReloaded.esm --out new\AstroneerReloaded.esm --type GLOB --where "EditorID = MB_MissionsCompletedShipContract" --add-to "MajorRecordFlagsRaw=Constant"
    changed GLOB MB_MissionsCompletedShipContract [000802:AstroneerReloaded.esm]: MajorRecordFlagsRaw: Constant added, now Constant
    RESULT: KEPT (3 proofs passed; AstroneerReloaded.esm; 1 record changed; 21.1 s)

    > sf-mod-check edit AstroneerReloaded.esm --out new\AstroneerReloaded.esm --type MISC --where "EditorID = ResourceSalvageFighter" --copy-field "Model=Digipick"
    changed MISC ResourceSalvageFighter [0008AE:AstroneerReloaded.esm]: Model: now as MISC Digipick [00000A:Starfield.esm] has it
    RESULT: KEPT (3 proofs passed; AstroneerReloaded.esm; 1 record changed; 34.8 s)

    > sf-mod-check edit AstroneerReloaded.esm --out new\AstroneerReloaded.esm --type KYWD --where "EditorID = MissionBoardTypeShipContract" --set "EditorID=MissionBoardTypeShipOrder"
    changed KYWD MissionBoardTypeShipContract [000801:AstroneerReloaded.esm]: EditorID: "MissionBoardTypeShipContract" -> "MissionBoardTypeShipOrder"
    RESULT: KEPT (3 proofs passed; AstroneerReloaded.esm; 1 record changed; 19.7 s)

These are refused, and each message says what to do.

- **Four header flags.** `Deleted`, `Compressed`, `Partial Form`, and `Persistent` aren't changed as flags. Use
  `--remove`, `clean`, `--make-partial`, or `--persistent`.
- **`--set` on the flags.** `--set "MajorRecordFlagsRaw=..."` is refused. Change one flag at a time.
- **A copy that can't be whole.** `--copy-field` can't copy a package's `Data` or a race's `BipedObjects`. It can't take a
  text from a localized plugin, so it takes no Name or Description from Starfield.esm. It can't copy an EditorID, the
  record's flags, or one row of a list.
- **A record that doesn't fit.** The other record must have the field, and the game's own records such as `PlayerRef` can't
  be copied from. A link to a plugin that isn't a master is refused, and the message names `--add-master`.
- **Packed data from another plugin.** Every block of packed data is refused from another plugin, a `ReflectionDiff` block
  too. With `--as-overrides` it is refused from any plugin. Inside one plugin, a `ReflectionDiff` block and its
  `ReflectionParent` come only together.
- **Record numbers in plain bytes.** Examples are a legendary item's costs, a placed object's spline references, a line's
  topic link, and an enchantment's link. Such a field comes from another plugin only when every number in it means the same
  record in the new file.
- **A block without its parent.** A `ReflectionDiff` block or a `ReflectionParent` alone is refused when the block's parent
  and the record's parent would then disagree. From a record of the same plugin, copy both in one command. From another
  plugin, or with `--as-overrides`, copy it in the Creation Kit.
- **A parent set alone.** `--set "ReflectionParent=..."` is refused when the record holds a `ReflectionDiff` block that
  names another parent. Copy both from a record that has that parent. When the plugin has no such record, or with
  `--as-overrides`, copy it in the Creation Kit.
- **A parent can't be cleared alone.** `--clear "ReflectionParent"` is refused when the record holds a `ReflectionDiff`
  block that names the parent. Take both out with `--clear "ReflectionDiff" --clear "ReflectionParent"`.
- **Stages and their count.** `Destructible.Data` or `Destructible.Stages` alone is refused when the two records have a
  different number of stages. Copy `Destructible` whole.
- **One field twice.** Two `--copy-field` options can't name the same field.
- **A missing master of the other plugin.** The message names it. Give its folder with `--masters-dir`.
- **A part the library doesn't read.** An alias list with a collection, the topics of a package's `OnBegin`, `OnEnd`, and
  `OnChange`, and an unknown component are refused.
- **A new EditorID that can't be given.** A name with a space, a game setting, and a name that is taken are refused.

Some rows are named or counted by number. `--copy-field` refuses a copy when it can't keep such a number right. A list that
is the same already is no change, so it isn't refused. `Destructible` as a whole and `ObjectTemplates` are copied as before.

- **Two fields that go together are copied together.** They are a form list's `Items` and `ConditionalEntries`, a piece of
  furniture's `MarkerParameters` and `MarkerFiles`, and a location's `Properties` and `Properties2`. Copy both from the same
  record, one option right after the other.
- **One of the two alone is refused when either record has rows in the other one.** When only the chosen record has
  conditions, take them out first with `--clear "ConditionalEntries" --copy-field "Items=<record>"`.
- **A list that a script fragment names is refused.** These are a quest's `Stages`, a perk's `Ranks`, and a terminal menu's
  `MenuItems`. Take the fragment out first.
- **Scripts that name a row that the record doesn't have are refused.** For a quest, a perk, or a terminal menu, take the
  record's own scripts out, and copy the list and then `VirtualMachineAdapter` in the same run. The message gives the
  command. It points to the Creation Kit for a scene, when the other record's own fragment names a row that isn't there, and
  when the next line refuses the scripts.
- **A quest's scripts that name an alias of that quest are refused.** A script on an alias does that, and a script's setting
  can. In the copy they would still name the other quest's alias. Copy them in the Creation Kit.
- **A quest's `Aliases` are refused when its own scripts name one of its aliases.** A script on an alias does that, and a
  script's setting can. Copy them in the Creation Kit. An alias number anywhere else, such as in a condition, an
  objective or a scene, isn't looked at.
- **A scene's `Actions` are refused.** Its `Phases` are refused too when an action, a fragment, or a start of the scene names
  one. Change them in the Creation Kit.
- **A list that the row options refuse whole is refused for a copy too.** Examples are a faction's `Ranks` and a
  worldspace's `WaterHeights` ([Rows of a list](#rows-of-a-list)). Change it in the Creation Kit.

#### Packed data

Starfield keeps material swaps, atmospheres, weather, effect sequences, and some component data in one block of bytes
that carries its own field names. `find` shows the values in such a block by name, and `edit` changes them by the same
names. The fields are `REFL`, `Reflection`, `ReflectionDiff`, `PTCL`, `PCCC`, and `XNSE`, at any depth, components
included. No class definitions come with sf-mod-check. Each block brings its own, and what a block doesn't have comes
from your own files.

**Reading.** `find --full` prints a block as a tree. This is a material swap of the game.

    > sf-mod-check find 05F18B:Starfield.esm --full
    plasticwornscratched01_To_metalgold01_Swap [05F18B:Starfield.esm] LMSW
      defined in: Starfield.esm (base game)
      winner: Starfield.esm (base game)
      tree:
        REFL:
          Keywords: (1 entry)
            [0]: PlasticWornScratched01_Swap_Keyword [2FFC44:Starfield.esm]
          Entries: (1 entry)
            [0]:
              Key: "Common\Plastic\PlasticWornScratched01.mat"
              KeyMaterialPathForm: (empty)
              OverrideMaterialPath: "Common\Metal\MetalGold01.mat"
              Properties:
                Entries: (empty)
          SwapsCollection: (empty)
        IsDeleted: False
        MajorRecordFlagsRaw: 0
    RESULT: FOUND 1 record (26 s)

- **Trees.** A link prints with its EditorID, and an empty part prints as `(empty)`. A row that can be one of several
  kinds starts with `Class:`, and the rows of a map have `Key` and `Value`.
- **Filters.** `--where`, `--fields`, and `--tsv` take the names behind a dot, such as
  `--where "REFL.Entries.OverrideMaterialPath ~ MetalGold01"`. Any row counts. A name that isn't there is refused with
  the names that are. A path that goes on behind a text, a number, or a link is refused with exit code 2, when a record holds that part.
- **Versions.** `find --versions` shows which value changed, not the bytes. A `ReflectionDiff` block shows only the
  values that its record changes, and the rest is its parent's. `find` doesn't fetch the parent, which is the record in
  `pParent`.
- **Unreadable blocks.** A block that can't be read to its last byte, or that has a name of more than 512 letters, still prints as bytes. None of the 45,875 blocks in
  Starfield.esm and 163 other plugins is one.

**Changing.** The path goes on into the block by the names that `find --full` shows. A list needs the row, such as
`REFL.Entries[0].Key`, `[last]`, or `[Key=a.mat]`.

- **Values.** `--set` changes numbers, true/false values, texts, named values, and links. A text is plain letters,
  digits, and signs, up to 65,534 of them. A named value takes only a name that this type of record already has in the
  plugin or its masters.
- **Clearing.** `--clear` empties a text, a link, or a list. In a `ReflectionDiff` block it takes the part out, and the
  record has its parent's value again. In a row of a list it works as in a whole block. `--set` puts a part in that such a block doesn't hold, and the report shows the
  parent's value as the old one.
- **Rows.** `--remove-row`, `--move-row`, and `--add-row` work on the lists in a block. `--add-row` adds an empty row or a
  copy of one, such as `REFL.Entries=[0]`.

This swaps the material of an official outfit swap, as an override in a new plugin.

    > sf-mod-check edit sfta01.esm --out MyMod.esm --type LMSW --where "EditorID = SFTA01_LMS_Outfit_Ranger_TrackersAlliance" --as-overrides --set "REFL.Entries[0].OverrideMaterialPath=Clothes\MyMod\Ranger_LowerBody_Blue.mat"
    changed LMSW SFTA01_LMS_Outfit_Ranger_TrackersAlliance [0039A2:sfta01.esm]: REFL.Entries[0].OverrideMaterialPath: "Clothes\SFTA01\Outfit_Ranger_01_TrackersAlliance\Outfit_Ranger_LowerBody_M_01_TrackersAlliance.mat" -> "Clothes\MyMod\Ranger_LowerBody_Blue.mat"
    overrides: 1 record in a new plugin with the masters starfield.esm, sfta01.esm
    ...
    RESULT: KEPT (3 proofs passed; MyMod.esm; 1 record changed; 13.0 s)

This preview adds a row as a copy of the first one and gives it another key.

    > sf-mod-check edit sfta01.esm --type LMSW --where "EditorID = SFTA01_LMS_Outfit_Ranger_TrackersAlliance" --preview --add-row "REFL.Entries=[0]" --set "REFL.Entries[last].Key=Clothes\MyMod\Hat.mat"
    would change LMSW SFTA01_LMS_Outfit_Ranger_TrackersAlliance [0039A2:sfta01.esm]: REFL.Entries: row 8: {Key="Clothes\Outfit_Ranger_01\Outfit_Ranger_LowerBody_M_01.mat", KeyMaterialPathForm=none, OverrideMaterialPath="Clothes\SFTA01\Outfit_Ranger_01_TrackersAlliance\Outfit_Ranger_LowerBody_M_01_TrackersAlliance.mat", Properties={Entries=[]}} added
    would change LMSW SFTA01_LMS_Outfit_Ranger_TrackersAlliance [0039A2:sfta01.esm]: REFL.Entries[last].Key: "Clothes\Outfit_Ranger_01\Outfit_Ranger_LowerBody_M_01.mat" -> "Clothes\MyMod\Hat.mat"
    RESULT: PREVIEW (1 record would change; nothing was written; 3.9 s)

In `--json`, `oldValue` and `newValue` are the text or the FormKey itself. They are null for none and for a row that isn't
there. When the record held no value of its own, `oldValue` is its parent's and `oldValueFromParent` is true. It is false
for every other change in packed data. `newValue` is null when `--clear` leaves a part to the parent.

The reader of the packed data is by Krawphish37, from his fork of Mutagen, under GPL-3.0. See [NOTICE](NOTICE).

#### What stays refused (Known limits)

sf-mod-check says what it takes and refuses the rest. Each refusal names the record, the field, and what to do.
`--set-raw` is a way around the first three lines below and around a block of packed data that can't be read.

- **A change that can't be carried into the record's bytes is refused.** This includes a script object setting that
  Mutagen can't write.
- **A field that Mutagen misreads is refused.** This includes `XTV2` and `XLLD`.
- **A field that says how other data is stored is refused.** Examples are `VersioningBreaks`, the `...DataType` fields,
  `DESTCount`, a package's `Radius`, and the version numbers of a `VirtualMachineAdapter`.
- **Navmeshes and the navmesh map stay with the Creation Kit.**
- **A few fields stay out.** They are a quest alias's `Collection`, the `Topics` of a package's `OnBegin`, `OnEnd`, and
  `OnChange`, a placed object's `Traversals` and `LightLayerData`, and an object mod's `Unknown2`, `DataName`, `MaxRank`,
  and `LevelTierScaledOffset`.
- **A field can't become another kind.** A condition's function is the exception. A script property can't turn from one
  record into a list of them, and a condition's value can't turn from a number into a global.
- **A group of fields that can be of several kinds can't be made from nothing.** An example is a bone modifier's `Data`.
- **A condition's parameters that `GetEventData` uses can't be set.**
- **A new field isn't added to a partial form.** A partial form leaves such a field to its master.
- **A translated text of a localized plugin needs `--as-overrides`.** The refusal names `localize`.
- **A change that would move a record to another cell, block, or quest is refused.** This covers a placed object's
  `Position` in another outdoor cell, a cell's `Grid` in another block or sub-block, a change of whether a cell is indoors,
  and another `Quest` for a scene, topic, or dialogue branch. A new `Position` in the same cell, indoors, or of a persistent
  object works. A cell's `Grid` can change within its sub-block, and the objects in the cell stay where they are. Make the
  refused changes in the Creation Kit, which moves the record too.
- **A text in a condition can only have letters that Windows-1252 has.**
- **A value of -0 and a value of 0 count as the same in a point.** Setting 0 where the file has -0 changes nothing.
- **A field that sf-mod-check shows only as bytes can be set with `--as-overrides`.** The bytes can hold a record's
  number, and a plugin of overrides can number records another way. No real case is known.
- **A record that two options change and then change back fails the run.** Nothing is written. It was seen only with a
  made-up command.
- **A list or a curve that a `ReflectionDiff` block doesn't hold can't be put into it.** Its rows can't be changed either.
- **A row of packed data can't become another kind of row.** Add a copy of a row of the other kind instead.
- **An empty row can't be added where a row of packed data holds a named value or a value of several kinds.** Add a copy of
  a row instead. An empty list has no row to copy, so its first row can't be made there. Change a record that has a row
  there. Where each row has its own Key, neither way works, so change a row that is there.
- **A map of packed data takes no copy of a row.** Each row needs its own Key. Add an empty row and set its parts, when an
  empty row can be made.
- **A `find --where` path can find nothing instead of being refused.** When it goes on behind a part that no record's
  difference block holds, the run says `0 records match` with exit code 1.
- **Some parts of packed data stay as they are.** They are `pParent`, a sound's
  `pConditionForm` and `pEventForm`, and the `Class` of a row.
- **A block can't turn from a full one into a difference block, or back.** A whole block can't be set with `--set` either.
- **A block over 65,535 bytes that a record holds twice, both the same, is refused.** It was seen only in a made-up plugin.
- **The record's Deleted, Compressed, Partial Form, and Persistent flags aren't changed with `--add-to` and
  `--remove-from`.**
- **`--copy-field` refuses packed data of another plugin even when its numbers would mean the same records.**
- **A copy from another plugin than Starfield.esm can take several seconds more.**
- **A copy of only one of a record's `VirtualMachineAdapter.Fragments` and `VirtualMachineAdapter.Script` is refused
  when the fragments would then name another script (0.43.0).** This applies to quests, perks, terminal menus, and
  scenes. The refusal gives the options that copy both. When the script is refused because one of its settings names
  an alias, copy them in the Creation Kit.
- **A new number for a quest's stage, a perk's effect, or a terminal menu's item is refused when a script fragment names
  the old one (0.43.0).** Give the fragment the new number in the same run. An alias that a quest has keeps its ID, also
  when two aliases would swap theirs.
- **When a master of a master is missing, `--copy-field` says only that the links can't be read.** Give the folder with
  `--masters-dir`.
- **A compressed record is packed again when it changes.** A change there and back gives the same record, not the same
  bytes of the file.
- **A copied or moved row can turn -0 into 0.** This was seen in a ragdoll's data and a few points.
- **In a light plugin, a link written in an unusual form gets the usual one.** It names the same record.
- **An alias that other parts of the record name is taken out without a word.**
- **Some perk ranks can't be moved.** In the game's own perks, 287 of 745 moves are refused, because the plugin stores a
  rank in another way than Mutagen writes it. Taking out and copying ranks works there.
- **Numbers in other records that name a row aren't followed.** Examples are a perk's rank that a recipe names and a
  scene's phase that another plugin names.
- **A copied row in a localized plugin shows the text of the row that it was copied from.**
- **A row of a localized plugin can't be picked by its text, such as a message button's `[Text=...]`.** Its number works.
- **`find --fields` can print a path or text garbled, and `find --where` can miss it.** This happens with a letter that
  Windows-1252 doesn't have. `edit --set` and `edit --clear` report such a letter rightly. `check` can print such a file path
  garbled too.
- **`--copy-field` and the row options can show a text with letters outside Windows-1252 garbled in the report.** The bytes
  written are right.
- **A console whose output isn't UTF-8 shows such a letter as a plain one.** Windows does this in the text output. `--json`
  isn't affected.
- **sf-mod-check can't add a ship module.** The rows of a module's parts are refused.

### What can't go in one run

Run the edits that can't be combined one after another, each on the new file of the one before.

`--set-author` and `--set-description` go in one run with every option, so the table leaves them out of its second column.

| Option | Goes in one run with |
|---|---|
| `--set-light` | every option but `--set-medium`, `--clear-medium`, and `--clear-light` (it needs the plugin's own IDs to fit) |
| `--unlink-injected` | `--set-light`, `--set-medium` |
| `--set-medium` | every option but `--set-light`, `--clear-medium`, and `--clear-light` (it needs the plugin's own IDs to fit) |
| `--clear-medium`, `--clear-light` | `--set-text`, `--rename-editorids`; not each other |
| `--set-esm`, `--clear-esm` | `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids`; not each other |
| `--new-record` | itself, `--set-light`, `--set-medium`, `--import-table`, and the options of a bulk change (not `--as-overrides`) |
| `--change-id` | itself, `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--rebuild-onam` | `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--set-text` | everything but `--import-text`, `--unlink-injected`, `--new-record`, and the options of a bulk change (next rows) |
| `--rename-editorids` | every option but `--unlink-injected`, `--new-record`, and the options of a bulk change |
| `--set`, `--set-raw`, `--clear`, `--add-row`, `--remove-row`, `--move-row`, `--add-to`, `--remove-from` (options of a bulk change) | each other, `--new-record`, `--set-light`, `--set-medium` |
| `--copy-field` (also an option of a bulk change) | the options of the row above, `--new-record`, `--set-light`, `--set-medium`; not with `--set` of the same field |
| `--import-text` | `--set-light`, `--set-medium`, `--rename-editorids` |
| `--restore-names`, `--fix-lists` | each other, `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--import-table` | `--new-record`, `--set-light`, `--set-medium` |
| `--persistent`, `--redirect` | `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--make-partial` | itself, `--set-light`, `--set-medium` |
| `--drop-master` | `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--add-master`, `--sort-masters` | each other, `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--compact`, `--renumber` | not each other; `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |
| `--remove`, `--remove-chosen` | each other, `--set-light`, `--set-medium`, `--set-text`, `--rename-editorids` |

`--preview` goes only with the options that its help names. With `--rename-editorids`, `--set-text`, and the other
options that change the whole plugin, it is refused, because it doesn't show what they do.

The program refuses a pair it can't do and names both options. `--set` also can't name the same field as `--add-to`,
`--remove-from`, `--clear`, or `--copy-field`. Use one of the two.

### Refusals, proofs and output

**Always refused** (exit 2, with the reason and what to do): no `--out` (but `--preview` needs none), `--out` equal to the plugin or already
existing (it never overwrites), an `--out` named like one of the new file's masters (a plugin can't be its own
master), an `.esl` `--out` for a plugin that isn't light (the game loads every `.esl` as light, so add `--set-light`
or keep the extension; a medium plugin can't take `--set-light`), an `.esm` or `.esp` `--out` for an `.esl` without
the light flag (it would no longer load as light; add `--set-light` for a full plugin, or keep `.esl`), an `.esl`
`--out` with `--set-medium`, `--clear-medium`, or `--clear-light`, a plugin
inside a zip (unpack it first), a folder or wildcard as input, and bad arguments.

**What `--preview` says about the new file (0.44.0).** With `--out`, a preview now gives the `WARNING` lines of the run
for a new name, about texts and archives that go by the plugin's name. With `--as-overrides` and `--set-light` or
`--set-medium`, it names the new type of the plugin. With `--as-overrides` and `--out`, it also refuses a name that the
run would refuse, such as the name of one of the masters. A preview with `--as-overrides` doesn't copy the records, so
a record that can't be copied is refused only by the run.

**The three proofs.** The new file is read back and must pass all three before it is kept; otherwise it is deleted and
the proof that failed says why:

1. `diff` against the plugin shows only the intended changes;
2. `gap` finds no new Mutagen loss;
3. `check` finds no new ERROR (an ERROR the plugin already had doesn't count).

The edit works on the raw bytes, so records it doesn't touch stay byte for byte as they were.

The new file has its own name. The game finds a plugin's archives (`MyMod - Main.ba2`) and other plugins find their
masters by the plugin's file name, so before you test or ship the new file, keep a copy of the original and give the
new file the original's name. A plugin made with `--as-overrides` is a patch: keep its own name, and load it after the
original. Since 0.29.0 a `WARNING:` line says so when the plugin is localized or has
`MyMod - *.ba2` archives beside it. It doesn't change the exit code.

Exit codes: 0 the new file was kept (or a preview was made), 1 a proof failed (nothing kept), 2 refused or couldn't
run. The last line of the text report is `RESULT: KEPT`, `RESULT: PREVIEW`, `RESULT: NOT KEPT`, `RESULT: REFUSED` or
`RESULT: CANNOT EDIT`. The proofs load the
masters, so a run takes seconds to about 20 seconds on a small plugin. An edit that moves numbers takes minutes on a
very large one (6.5 minutes for `--compact medium` on a 55 MB mod), and so does `--drop-master` when it has to ask about
numbers in doubt.

`--json` prints one object: `tool`, `version`, `input`, `out`, `edits`, `proof` (`diff`, `gap` and `check`, each with
`passed` and `reason`), `warnings`, `kept`, `result` (`kept`, `preview`, `not kept`, `refused` or `cannot run`) and,
when a run fails, `error` and, for a refusal, `fix`. With an option of a bulk change it also has
`alreadySo` and `notes`, a list that holds the report's `NOTE` texts and can be empty, and with `--as-overrides` it has `overrides`: `records`, `masters` and `texts` (`language` and `count`;
null when the plugin isn't localized). Each entry of `edits` has `edit`, `record` and `changed`, and these keys:

| Edit | More keys |
|---|---|
| `new-record` | `type`, `editorId` |
| `rename-editorids` | `type`, `oldEditorId`, `newEditorId` |
| `remove` | `type`, `editorId`, `override` |
| `redirect` (one per changed record and field; the first entry of each redirect is a summary) | `type`, `editorId`, `field`, `links`, `oldTarget`, `newTarget` |
| `unlink-injected` (the first entry, with the `copy` command, has no `record`) | `type`, `editorId`, `field`, `oldValue` (the FormKey of the record that was linked), `newValue` (null) |
| `restore-names` | `type`, `editorId`, `oldName`, `newName`, `master` |
| `fix-lists` | `type`, `editorId`, `entry` (from 1), `oldTarget` |
| `persistent` (an added cell has its text only) | `type`, `editorId`, `persistent`, `oldCell`, `newCell` |
| `compact`, `renumber`, `change-id` (`record` is the old ID) | `type`, `editorId`, `newRecord` |
| `import-text` | `type`, `editorId`, `field`, `number`, `oldText`, `newText` |
| `set`, `set-raw`, `clear`, `add-row`, `remove-row`, `move-row`, `copy-field`, `add-to`, `remove-from` | `type`, `editorId`, `field`, `oldValue`, `newValue` (for a list, `oldValue` is the entry taken out and `newValue` the entry added) |

The edits `set-medium`, `clear-medium`, and `rebuild-onam` are entries too. So are `clear-light`, `set-esm`,
`clear-esm`, `set-author`, and `set-description`, whose `record` is null.

Example, on a made-up plugin `Demo.esm` in `C:\Mods` (a full plugin whose own records are all in `000800` to `000FFF`), run in that folder:

    sf-mod-check edit Demo.esm --out Demo-fixed.esm --set-light --set-text DemoGreeting --text "Welcome aboard, traveler."
    sf-mod-check 0.25.0 edit: Demo.esm -> Demo-fixed.esm
    edit set-light: type: full -> light
    edit set-text 000801:Demo.esm: response 1 text (NAM1)
    proof diff: passed: only the intended changes: 1 header change, 1 changed record, 0 renumbered without a change in meaning, 11 the same
    proof gap: passed: no new loss (0 error(s) and 0 warning(s), all in the input too)
    proof check: passed: no new ERROR (0 in all, each in the input too)
    kept C:\Mods\Demo-fixed.esm
    RESULT: KEPT (3 proofs passed; Demo-fixed.esm; 14.2 s)

## Copy records into a new plugin: `sf-mod-check copy` (since 0.37.0)

Use it to copy records from one plugin into a new one, as xEdit's "Copy as override" and "Copy as new record" do. It
never changes the plugin it reads. Since 0.39.0 it also takes records from a localized plugin, such as Starfield.esm.
Since 0.43.0 it takes climates too.

    sf-mod-check copy <plugin> --record <record>... --out <new plugin> [--records-from <file>]
                     [--with-children] [--as-new --prefix <prefix>] [--into <plugin> [--overwrite]]
                     [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

- `--record`: an EditorID, a FormKey or a console FormID; repeat it for more. `--records-from <file>` reads one FormKey
  or console FormID per line (blank lines and `#` lines are left out).
- **Without `--as-new`** the copies are overrides, as the plugin stores them. Its masters are added where a copy needs
  them, and so is the plugin itself. A master that nothing in the copies uses is left out.
- **Parents come along.** A record that belongs to a cell, worldspace, quest or topic brings that one as the plugin has
  it. `--with-children` also copies what belongs to a named one.
- `--as-new --prefix Abc_` makes new records with new FormIDs, their EditorIDs starting with the prefix.
- `--into <plugin>` starts the new file from an existing plugin, with all its records, and adds the copies. A `WARNING`
  names a copied override that lacks fields which a later master's version has.
- `--overwrite` (0.43.0), with `--into`: a record that you name and that plugin changes too is replaced in the new file.
  See [Replace records in another plugin](#replace-records-in-another-plugin---overwrite-since-0430).
- `--masters-dir`: searched before the plugin's own folder and `--data`. A folder that holds another version of the
  plugin you copy from is refused; if that is the game's Data folder, give it with `--data`.
- **The new file** is a full plugin with an empty description (`edit --set-light` makes it light). A name ending in
  `.esl` is refused.

The new file is kept only when its proofs pass: each copy equals the original and nothing else is in the file, `gap`
finds no new loss and `check` no new ERROR. With `--into`, a fourth proof (`diff`) shows that nothing else changed. A
record that can't be copied whole is left out and named, with what sits under it; the rest is written, the last line
starts with `RESULT: INCOMPLETE` and the exit code is 2. Since 0.40.0 the game's navmesh map (NAVI,
`[000FF1:Starfield.esm]`) is always left out this way, because only the Creation Kit can make it. Before, `copy` refused
the whole plugin. A record that Mutagen can't read is left out and named too.

Exit codes: 0 every record was copied, 1 a proof failed (nothing kept), 2 refused, could not run or a record was left
out. A list in the report names up to 20 records. Above that it counts them by type, and `--json` and `--log` name all.

Example, on made-up plugins (`--data` left out):

    sf-mod-check copy Mod.esm --record B_Misc --record M_Sword --out Copy.esm
    copied MISC B_Misc [000800:Base.esm]: 3 links renumbered for the new masters
    copied MISC M_Sword [000804:Mod.esm]
    RESULT: KEPT (2 records copied; 3 proofs passed; Copy.esm; 1.5 s)

`--json` prints one object: `tool`, `version`, `input`, `into`, `out`, `asNew`, `copied` (each with `type`, `editorId`,
`formKey`, `newEditorId`, `newFormKey`, `broughtAlong`, `linksRenumbered`, `linksToCopies`), `withoutGroup` (since 0.43.0;
each with `type`, `editorId`, `formKey`, `newFormKey`, `group`), `stays`, `leftOut` (with
`reason`), `masters` (each with `name` and `reason`), `texts` (from a localized plugin: `language` and `count`;
otherwise null), `proof`, `warnings`, `kept`, `result` (`kept`, `incomplete`,
`not kept`, `refused` or `cannot run`) and `exitCode`. `error` and `fix` come only with a refusal or a failure.

### Replace records in another plugin: `--overwrite` (since 0.43.0)

Use it when your plugin and the plugin you copy from change the same record, and you want the other one's version in
yours. Without `--overwrite`, `copy --into` refuses a record that the `--into` plugin holds already, and the message
names the option only when it can replace that record. With it, each such record that you name is replaced in the new
file by the version of the plugin you copy from, whole. Both plugins stay as they are. One run does what `edit --remove`
and then `copy --into` did in two.

- The report lists the replaced records first, each with the fields that differ, and the copied ones after them. Above
  20 records, each of the two lists counts them by type and names the first three of each type. `--json` and `--log`
  name all.
- What belongs to the record in the `--into` plugin, such as the objects of a cell or the lines of a topic, stays, and
  the report counts it. With `--with-children` the records under it come along: those that both plugins hold are replaced,
  and the others of the `--into` plugin stay. A parent that is only brought along stays as the `--into` plugin has it.
- An object that is persistent in one plugin and temporary in the other goes to its cell's other group, and the header's
  ONAM list follows.
- A replaced worldspace keeps the three lists that the Creation Kit makes itself (RNAM, OFST and CLSZ), because they are
  about the `--into` plugin's own objects and cells. A compressed worldspace stays compressed.
- The four proofs run as for `--into`. The `diff` proof lets the replaced records change and nothing else, and the
  `copies` proof compares each of them with the version that it came from.

Example, with a mod that changes one of the game's records, here called `MyMod.esm` (`--data` left out, and not every
line shown):

    sf-mod-check copy Starfield.esm --record COM_Event_Action_Arrival --into MyMod.esm --overwrite --out MyPatch.esm
    replaced AFFE COM_Event_Action_Arrival [00E382:Starfield.esm]: field that changed: ActorReactions
    from MyMod.esm: 1053 other records
    RESULT: KEPT (1 record copied, 1 of them in place of MyMod.esm's; 4 proofs passed; MyPatch.esm; 34.3 s)

A cell that `MyMod.esm` has two records under:

    replaced CELL [244CA3:Starfield.esm]: its fields are the same as MyMod.esm's; 2 records of MyMod.esm under it stay
    from MyMod.esm: 1053 other records, 2 of them under the replaced one

With `--with-children`, what is under a record comes along. This run takes another cell, and not every line is shown:

    sf-mod-check copy Starfield.esm --record 071D5A:Starfield.esm --with-children --into MyMod.esm --overwrite --out MyPatch.esm
    replaced CELL CityNeonCore [071D5A:Starfield.esm]: field that changed: Components; 1 record of MyMod.esm under it stays
    copied 13342 REFR: REFR [12B2B9:Starfield.esm], REFR [12C0F6:Starfield.esm], REFR [11E444:Starfield.esm] and 13339 more
    ...
    from MyMod.esm: 728 other records, 1 of them under the replaced one
    RESULT: KEPT (13466 records copied, 1 of them in place of MyMod.esm's; 4 proofs passed; MyPatch.esm; 50.1 s)

A `WARNING` doesn't change the exit code. Read these:

- **A number that names a part.** Other records of the `--into` plugin can name a quest alias, a quest stage, a scene
  phase, a scene action or a perk rank of the replaced record by its number. When the new version has no such part, or
  has another one under that number, the record is replaced all the same and the warning names each of those records. Give
  them another number, or copy again without that record.
- **An older version.** This one comes for every override that `copy` puts into an `--into` plugin, with or without
  `--overwrite`. When a later master has fields that the new version lacks, the warning names them, such as `is
  starfield.esm's version now, which lacks fields that the version of sfbgs00d.esm has: PKID, SNAM x2, SOFT, VMAD`. If
  that isn't on purpose, copy the record from that master.
- **A topic's list.** A replaced topic's list may not name lines of the `--into` plugin that stay under it. The warning
  gives the `edit` command that adds them.

`--overwrite` is refused (exit code 2, nothing written) without `--into`, and together with `--as-new`, because a new
record replaces none. Some records are left out and named, while the others are copied (`RESULT: INCOMPLETE`, exit
code 2):

- a navmesh that the `--into` plugin holds too: replace it in the Creation Kit
- a record that the `--into` plugin holds more than once: run `check` on it, and leave only one of them in it
- a record that the `--into` plugin adds itself, because `--overwrite` replaces only a record that it changes
- a record that the `--into` plugin has in another cell, block of cells, worldspace, topic or quest: `copy` doesn't move
  a record
- the game's navmesh map, as always

When every record you name is left out, no file is written.

In `--json`, each entry of `copied` has four more fields: `replaces` (true or false), `changedFields` (a list of names;
null when nothing was replaced or the fields can't be compared), `staysUnderIt` (a number) and `namedByNumber` (a list of
the records that name a lost part, each with `type`, `editorId`, `formKey` and `parts`).

What to know:

- The first warning doesn't look at a number that only a script holds, such as the stage in `SetStage(20)`, at the rank
  in a `GetPerkRank` condition or in a research project, or at another quest's alias in a collection alias.
- The first warning is about records that stay. A replaced record's own numbers aren't checked: a replaced line can name
  a stage that the `--into` plugin's version of the quest doesn't have.
- Copying a mod's own version back makes that mod a master of the new file when the record links to one of the mod's own
  records.
- When the `--into` plugin's version of a replaced record can't be read at all, the two can't be compared, so the `diff`
  proof fails and the run isn't kept.
- A localized `--into` plugin is refused.
- The `check` proof can take many minutes when you copy from Starfield.esm and the new file has an ERROR that the
  `--into` plugin doesn't have, because then Starfield.esm is checked too.

**Add new records to a finished plugin.** A plugin made by hand can get new records without a rebuild. Make them in a
small plugin of their own, here a quest whose script names a message, and leave the start of their names to `--prefix`:

    sf-mod-check copy Donor.esm --record Setup --record Ready --as-new --prefix My_ --into MyMod.esm --out new\MyMod.esm
    copied QUST Setup [000801:Donor.esm] as My_Setup [000804:MyMod.esm]: 1 link to other copies
    copied MESG Ready [000800:Donor.esm] as My_Ready [000805:MyMod.esm]
    RESULT: KEPT (2 records copied, 2 of them as new; 4 proofs passed; MyMod.esm; 1.7 s)

`diff MyMod.esm new\MyMod.esm` then says `2 added, 0 removed, 0 changed`. Name every new record that another one links to:
one that isn't copied makes the donor a master, and so does leaving out `--as-new`. If a script looks a record up by its
ID, read the new ID in the report.

New records that link to the plugin's own older ones can't come from a plugin that has it as a master. Make them in a copy
of it under another name, and send those links home after the copy, with one `--redirect` for each older record:

    sf-mod-check copy MyModBuild.esm --record Setup --as-new --prefix My_ --into MyMod.esm --out step1\MyMod.esm
    sf-mod-check edit step1\MyMod.esm --redirect 000803:MyModBuild.esm=000803:MyMod.esm --out step2\MyMod.esm
    sf-mod-check edit step2\MyMod.esm --drop-master MyModBuild.esm --out new\MyMod.esm

`--drop-master` refuses while a link to the copy is left. If the copy isn't in the Data folder, give its folder to all three
with `--masters-dir`.

**What copy can't do:**

- **From Starfield.esm, and most official plugins, the copies are in English.** Those plugins are localized (their text
  is in `.STRINGS` files). The new plugin holds the English texts itself, so a game in another language shows the copies
  in English. A record with a text that isn't in the English string tables is left out and named. A localized plugin
  can't be the `--into` plugin. `copy` and `edit` can't write string files, so run `localize --into-plugin` first, then
  `localize` again after your edits.
- `--as-new` leaves out navmeshes, worldspaces and exterior cells, partial forms, deleted records and game settings. A
  copied cell with navmeshes therefore ends as INCOMPLETE. A door in a copied cell still links to the original cell's
  navmesh and to the original door on the other side. Scripts, models and voice files aren't copied, so a new line has
  no voice file.
- **A line can lose its dialogue group** (0.43.0). A dialogue group is a line of the topic with no words, and it holds
  conditions and flags for all lines of the group. A line copied as new into a new topic gets no group when the group
  isn't copied into that topic too. A NOTE for each group names up to three of its lines, counts the rest, and gives the
  `find` command that shows the group's conditions. When the plugin you copy from holds the group, the NOTE also gives
  the `--record` that keeps it. After five groups, one NOTE counts the rest, and `withoutGroup` in `--json` names each
  line. The exit code stays as it was. The conditions aren't copied to the line. `--with-children` takes only what the
  plugin itself holds, so a master's group stays behind. A line copied as new under the topic it is in keeps its group.
- **A new dialogue topic lists only the lines copied with it.** Name the topic with `--with-children` to take its lines
  too. A line copied under a topic that stays as it is may be missing from that topic's list, and a `WARNING` says so:
  add it to the topic's list of lines with `edit --type DIAL --where "FormKey = <topic>" --add-row TopicInfoList --set
  "TopicInfoList[last]=<line>"` (0.42.0).
- `--into` doesn't change the plugin it starts from. The new file has to take its place under the same name, for other
  plugins and archives to go on working, and the report warns when the name differs. A record that plugin holds is
  replaced only with `--overwrite`. A record with a link that can't be placed stops the run when a new master moves the plugin's own
  numbers. Then leave out `--into` and copy into a new plugin.

## Run edits and copies from a file: `sf-mod-check recipe` (since 0.39.0)

Use it when you make the same plugins again and again, for example a patch of your own. A recipe is a text file of
`edit`, `copy`, `clean`, and `check` commands. `recipe` runs them into one new folder, and later says whether what the
files were made from has changed. Since 0.41.0 it can also list, add, and remove the lines of the file.

    sf-mod-check recipe <recipe file> --out <new folder> [--quiet] [--verbose] [--log <file>]
    sf-mod-check recipe <recipe file> --check <folder> [--quiet] [--verbose] [--log <file>]
    sf-mod-check recipe <recipe file> --list [--json]
    sf-mod-check recipe <recipe file> --add "<line>"
    sf-mod-check recipe <recipe file> --remove <line number> --stamp <stamp>

Give exactly one of `--out`, `--check`, `--list`, `--add`, and `--remove`.

Write each line as you would type the command, without the program's name. The rules are these.

- **Lines.** A line is one `edit`, `copy`, `clean`, or `check` command, or a `start` line. Lines that start with `#` and
  blank lines are left out. Nothing goes to a shell, so a variable such as `%APPDATA%` isn't filled in.
- **`start "C:\My Mods\MyMod.esm"`** (0.41.0) lets the lines after it name that plugin without its folder. Masters are
  looked for in its folder too.
- **`clean MyMod.esm --out cleaned`** (0.41.0) takes one plugin. Its `--out` is a folder name inside the new folder, for
  clean's receipt and reports. The cleaned plugin is also put beside the other new files, and a plugin that is clean
  already goes there as it is.
- **`check MyMod.esm`** (0.41.0) lists what `check` finds in a new file. It makes no file, and findings don't stop the
  recipe. The last RESULT line then ends with the counts, such as `; check of MyMod.esm: 0 errors, 18 warnings`.
- **The same name.** An `edit` or `clean` line can give its new file the name of the file it reads, when an earlier line
  made that file or `start` named it. An example is `edit MyMod.esm --out MyMod.esm --sort-masters`.
- **Blanks.** `<fill in: ...>` anywhere on a line is a blank. The recipe is refused before anything runs until each blank
  is filled in or its line is deleted.
- **New files.** A line's `--out` is a file name without a folder, and for `clean` a folder name. Every new file goes into the recipe's `--out` folder,
  and a later line can read it by the same name. Every other path counts from the folder the recipe is in.
- **All or nothing.** The folder must not exist yet. When a line is refused, fails or leaves a record out, the recipe
  stops, the folder is deleted, and the `RESULT` line names the line. With a `clean` line in the recipe, `--out` can't be
  inside the game's Data folder, because `clean` writes nothing there. That is refused before anything runs.
- **Masters.** When a line reads an earlier line's file, masters are looked for in the new folder first, then in the
  line's own `--masters-dir` folders, then, for `copy`, in the folders of the plugins it reads, then in the Data
  folder. `--masters-dir .` is the recipe's folder.
- **One name, one plugin.** A line can't read a new file together with a file from outside that has a new file's
  name. Such a line is refused before anything is made: give the earlier line's `--out` another name.
- **Options not taken on a line.** `--json`, `--verbose`, and `--log` aren't taken, and neither are `clean`'s `--all` and
  `--preview` or `check`'s `--no-hints`, `--fix-plan`, and `--plugins-from`. A `check` line takes one plugin.
  `--verbose` and `--log` go after the recipe file's name.

This recipe was run on our own Astroneer Reloaded 1.3.4 and Terrormorph Detector Demo 1.3.4. It is `my-recipe.txt`:

    # Three salvage items of Astroneer Reloaded 1.3.4 as new records, then the same plugin as a light one
    copy AstroneerReloaded.esm --records-from salvage.txt --as-new --prefix My_ --out MySalvage.esm
    edit MySalvage.esm --masters-dir . --set-light --rename-editorids My_Resource=MySalvage_ --out MySalvage-light.esm

    # Another alert text for Terrormorph Detector Demo 1.3.4
    edit TerrormorphDetectorDemo.esm --set-text TMD_Msg_Alert --text "The detector picked up \"something\" large." --out TerrormorphDetectorDemo.esm

`salvage.txt` holds three FormKeys, one per line. The run (folders are shortened):

    > sf-mod-check recipe my-recipe.txt --out my-build --log recipe-log.txt
    sf-mod-check 0.39.0 recipe: my-recipe.txt -> my-build
    line 2: copy AstroneerReloaded.esm --records-from salvage.txt --as-new --prefix My_ --out MySalvage.esm
    ...
      RESULT: KEPT (3 records copied, 3 of them as new; 3 proofs passed; MySalvage.esm; 8.5 s)
    line 3: edit MySalvage.esm --masters-dir . --set-light --rename-editorids My_Resource=MySalvage_ --out MySalvage-light.esm
    ...
      RESULT: KEPT (3 proofs passed; MySalvage-light.esm; 3 records renamed; 2.3 s)
    line 6: edit TerrormorphDetectorDemo.esm --set-text TMD_Msg_Alert --text "The detector picked up \"something\" large." --out TerrormorphDetectorDemo.esm
    ...
      RESULT: KEPT (3 proofs passed; TerrormorphDetectorDemo.esm; 2.1 s)
    RESULT: KEPT (3 new files in my-build, made from 3 input files; 13.0 s)

When a line is refused, nothing is kept. Here the old name on line 2 of another recipe matched no record:

    RESULT: NOT KEPT (line 2, edit to MySalvage-light.esm: REFUSED (None of MySalvage.esm's own records has an EditorID with NoSuch_ to rename.); nothing was kept)

**Has anything changed?** Beside the new files, `recipe-sources.json` holds a SHA-256 of the recipe and of each file its
lines name. `--check` compares those files with the ones that are there now and writes nothing.

    > sf-mod-check recipe my-recipe.txt --check my-build
    ...
    unchanged: the recipe my-recipe.txt
    unchanged: AstroneerReloaded.esm
    unchanged: salvage.txt
    unchanged: TerrormorphDetectorDemo.esm
    RESULT: UP TO DATE (the recipe and its 3 input files are unchanged)

After `salvage.txt` was changed, the same command ended like this:

    changed: salvage.txt
    unchanged: TerrormorphDetectorDemo.esm
    RESULT: REBUILD (salvage.txt has changed)

`--check` compares whole files, not records. It doesn't look at masters that no line names, or at the new files
themselves.

**Change the lines (0.41.0).** A program or a person can change a recipe without opening it.

    sf-mod-check recipe my-recipe.txt --add "edit MyMod.esm --out MyMod.esm --sort-masters"
    sf-mod-check recipe my-recipe.txt --list
    sf-mod-check recipe my-recipe.txt --remove 5 --stamp 1f2e3d4c5b6a

- **`--list`** shows the lines with their numbers, why `--add` wouldn't save a line, and the file's stamp. The numbers are
  the lines of the file, so comments and blank lines count. With `--json` it prints `tool`, `version`, `recipe`, `stamp`,
  and `lines`, each with `number`, `text`, `problem`, and `fix`.
- **`--add`** puts one line at the end of the file. A line isn't saved when it has an option that its command doesn't
  take, lacks one that it needs, or reads a file that isn't there. Without a file of that name, a new recipe is made. A
  file that has lines, none of which is a command, is refused.
- **A run can still stop at a saved line,** for example for a wrong value, or for a folder, master, field, or record that
  doesn't exist. `--type`, `--where`, and `edit --preview` aren't checked either. The lines before it have run by then,
  and nothing is kept.
- **`--remove`** takes out the line with that number. `--stamp` is the stamp that `--list` printed, so nothing is taken
  out when the file has changed since. A line that a later line needs can't be removed. Comments, blank lines, and the
  other lines stay as they are. After a removal the numbers change, so list again for the next one.

The RESULT lines are like these, and each of these runs ends with exit code 0.

    RESULT: LISTED (3 lines; stamp 73081338b3b0)
    RESULT: LISTED (2 lines, 1 can't run yet; stamp 1f2e3d4c5b6a)
    RESULT: ADDED (line 5 of r.txt; stamp 1f2e3d4c5b6a)
    RESULT: REMOVED (line 1 of r.txt; stamp 73081338b3b0)

Exit codes: 0 every new file was kept, nothing has changed, or the lines were listed or changed. 1 a proof failed, or
something has changed. 2 refused or couldn't run.

## Look over a downloaded mod: `sf-mod-check triage`

Run it on a mod you downloaded, before you install it or build on it. It writes one report that lists what the mod
holds and what is worth a person's look, offline, without running anything from the mod.

    sf-mod-check triage SomeMod-1.2.zip

    sf-mod-check triage <mod.zip | mod.7z | mod.rar | mod folder | plugin> [--game <folder>] [--out <folder>]
                        [--manalyze <manalyze.exe>] [--quiet] [--verbose] [--log <file>]

**It is triage, not a verdict.** Every finding is a NOTE (information) or a LOOK (worth a person's look), and each
names the file and says why. A LOOK is where to start reading, not a fault: a mod that replaces a game script on
purpose gets one, and so does a DLL that talks to the network. The report never says a mod is safe, unsafe or
harmful; you decide that after reading. `triage` doesn't list the mod's player-facing text; [`text`](#the-text-a-plugin-adds-or-changes-sf-mod-check-text) does.

- `<mod>`: a `.zip`, `.7z` or `.rar` download (unpacked into a temp folder that is always removed; password-protected
  archives are refused), a mod folder (for example `MO2\mods\SomeMod`, read where it is; never the game's own folders, and never a folder whose path can't be checked against them), or one plugin (with the
  `<Plugin> - *.ba2` archives beside it). For one plugin, scripts loose in the `Scripts` folder beside it are looked up by
  name only (since 0.31.0): an attached script found there is named in a NOTE, not called missing, but triage doesn't read
  those scripts; give it the mod's folder or download to check them too.
- `--game <folder>`: the game's folder, its `Data` folder, or for Game Pass its `Content` folder. Without it, Steam's
  usual folder is used. With no game found, nothing is compared with the game and the report says so.
- `--out <folder>`: where the report goes (default: next to the input, or the current folder when the input is
  inside a game install; when both are, triage writes nothing and asks for `--out`, and an `--out` inside a game install, or one whose path can't be checked, is refused too).
- `--manalyze <exe>`: also run [Manalyze](https://github.com/JusticeRage/Manalyze) on each DLL and EXE, with its
  offline plugins only (never VirusTotal, never anything that fetches from the network), for at most 2 minutes each.
  Where Manalyze's own text calls a file "malware", the report says "binary" and marks the line as reworded.
- `--quiet`, `--verbose`, `--log <file>`: as for `check`.

It writes `<name>-triage.html` (to read), `<name>-triage.txt` and `<name>-triage.json` (for scripts). On stdout it
prints the LOOK lines and `RESULT: REPORT WRITTEN (<n> to look at, <n> notes) <path>`, or `RESULT: NO REPORT (...)`
on bad arguments, bad setup or an error that stops the run (exit 2). Exit codes: 0 report written, 2 bad input,
setup or an error that stops the run. The only "fail" exit is 1, with
[`--fail-on-replaced`](#fail-when-a-replaced-game-file-isnt-named-triage---fail-on-replaced-since-0361) (0.36.1), which
then ends with its own RESULT line.

| Section | What it lists | LOOK when |
|---|---|---|
| Files | every file with its size and SHA-256 (a skipped file is listed with "link" or "same name" in place of its size, and a file whose hash couldn't be read with "?"); each `.ba2`'s contents; version numbers in names; which archives load with which plugin; archives inside the mod (not opened); FOMOD installers; files outside the usual Data layout | an archive no plugin loads; an archive that can't be read; a file name (loose, or inside one of the mod's archives) with a character outside plain ASCII, or a loose path inside Data over 200 characters (the `release` rule `file-name`, since 0.15.0; up to 5 named, then one LOOK counts the rest) |
| Replaces vanilla | loose files and archive entries whose path is also in the game's own archives; since 0.32.0, for each one, how it differs from the game's copy (the lines added and removed in a text file) and the records and files that name it | the mod replaces a game script (every quest and mod that uses it gets the mod's copy); a plugin or archive with the game's own name |
| Menu files (SWF) | since 0.32.0, only when the mod ships a `.swf` or `.gfx` (loose or in its own archive): each one unpacked, its version and frame rate, and, against the game's copy at the same path, whether it is the same, how many bytes differ, and the class, symbol and string names one copy has and the other lacks; the network names it holds | network names (such as `URLLoader`, `Socket`, `navigateToURL`, a web address) the game's copy doesn't have, or any in a new menu; a file that can't be read as a menu file |
| Plugins | masters (missing, unused), light/medium/full flag, FormID range, text that isn't valid UTF-8; records added, overridden and deleted by type and origin; changed fields in official records; ONAM; attached scripts; `check`'s own findings | a missing master; ITMs; deleted official records; official changes the mod undoes (it overrides a record a later official master changed, without that master); temporary references missing from ONAM; scripts that aren't there (since 0.36.1 also one that only the mod's Xbox or PlayStation archive holds; the line names that archive); `check` ERRORs (0.36.0: `quest-fragment-cast` included, and since 0.37.0 `script-property`, both read from the mod's and the game's scripts; the two quest-stage WARNING rules run only in `check`) |
| Scripts | each `.pex` (loose or in an archive) read from its bytecode: name, parent, every function it calls, whether it logs with `Debug.Trace` | console commands; INI changes; calls to scripts in neither the mod nor the game; timers that restart themselves or start from frequent events; `GetFormFromFile` or text naming another mod's plugin; file paths that run or point outside Data |
| Binaries | each `.dll`, `.exe` and `.asi` read from its bytes: machine, build time, PDB path, ASLR/DEP/CFG, imports grouped by what they allow, exports, SFSE plugin data (game versions, Address Library or signature scanning), signature | network, process-creation and memory-injection imports; URLs and IP addresses in its strings; an SFSE DLL without `SFSEPlugin_Version`; a DLL named like a Windows DLL the game would load instead |

Since 0.39.0 a script is said to run console commands only for a call to a function with one of these names:
`ExecuteConsole`, `ExecuteCommand`, `ExecuteCommands` or `RunCommand`, or a name that holds `ExecuteConsole`,
`RunConsole` or `ConsoleCommand`. A `ConsoleCommand` name that begins with `Get`, `Is`, `Has` or `Does` only asks and
doesn't count. The name alone decides, so a mod's own function with such a name is reported too. Before, any function
with "Console" in its name counted.

**Changed fields in official records (since 0.17.0).** The table "Changes to official records" lists each field the
mod changed, with its value before and after cut at 160 characters. The table below it, "Changes to official records,
field by field", gives the full difference: one row per changed value or list entry inside the field, with its path
(for example `Stages[Index 100].LogEntries[0].Entry`), its kind, and the value before and after. List entries are
matched by a member each entry has (an ID or an index); a list with no such member is matched by position when its
length is unchanged, and otherwise by equal entries, so an added or removed row's number is its place in its own list.
The kinds are:

- `changed`, `added`, `removed`: a value changed, or a list entry was added or removed.
- `same entries, other order`: a list holds the same entries in another order (one row for the whole list). The
  game usually doesn't care about the order of such lists (an alias's factions, for example).
- `kept entries, other order` (since 0.37.1): the entries a list kept are in another order, and it also gained or lost
  an entry, or its entries are matched by an ID or index. It is one row for the list, beside the rows of the entries
  added, removed or changed. An order of conditions can matter; one of keywords, scripts or script properties doesn't.
- `same English text, translations dropped`: the text is the same in English, but the official plugin keeps it in
  every language and the mod stores it once, so the game shows the English text in every language. The reverse is
  `same English text, translations added`. Triage tells them apart by the plugins' Localized header flag. It compares
  the English text only (an official plugin's comes from its English strings files) and doesn't read the other
  languages' files.

Padding (the bytes Mutagen names `Unused`, which the game doesn't read) gets no rows of its own. A field whose only
difference is padding, such as a leveled list resaved by another tool, gets one `changed` row whose After ends with
"(only padding differs ...)".

The plugin's NOTE line counts these last two kinds, since they are often harmless, and says how many of its changed
fields differ only in their translations. Limits: at most 200 rows per record (and 200 more for the record's rows
of the two translation kinds, so those rows never crowd out a real change, even inside the same field) and 10,000 in the report (real changes first), and each value up to 2,000 characters; each cut says how much it left out. A list of more than 2,000 entries with no key to match them by, whose length changed, gets one `changed` row that says so. Records
in cells and worldspaces (placed objects, navmeshes) are compared raw, so they are named only by field type, in the
first table.

**What replaced game files change and reach (since 0.32.0).** For each file the mod replaces, the Replaces vanilla
section reads the game's own copy from the game's archive and compares the two. Three tables hold the evidence:

- "Replaced files compared with the game's copy": both sizes and the outcome: `same bytes`; `same text` (only line
  endings or a byte-order mark differ); `text differs`, with the number of lines added and removed; `differs` (a
  binary file); or `not compared` with the reason (the game's copy is in a texture archive, which triage doesn't
  unpack; a file over 512 MB; more than 2,000 replaced files).
- "Lines the mod adds and removes": for a file that reads as plain text (valid UTF-8 with no control characters
  other than tabs and line breaks, up to 16 MB, whatever its extension, so `.agx` graphs, `.afx`, `.xtbl` and the
  animation lists are diffed, and a binary `.txt` isn't), each added or removed line with its line number (in the
  mod's copy for an added line, in the game's for a removed one). Each file is cut at 200 lines, and one more row
  counts the rest. When the two copies differ in more than 2,000 lines, the lines are compared as sets, and the
  Compared column says so.
- "Records and files that name the replaced files": every record of the game's official masters (Starfield.esm, the
  DLC and Creations masters in Data, not the `BlueprintShips-*.esm` blueprint files) and of the mod's own plugins
  whose fields name the file's path (as records store it, without its first folder: a door's `ANAM` graph
  `AnimTextData\Tables\Graphs\...agx`, a model path), or a script by its script name. It also lists the game's
  animation files (`meshes\animtextdata\`) and the mod's own files that name it, and for an `.agx` graph the other
  graphs that embed it by name. An animation list (`animationfiledata\<number>.txt`), which the game finds by the
  number in its name, is traced through the graph it names. At most 50 rows per file.

One NOTE per text file that differs says what changed and what names it; the other files get one NOTE per folder and
type. What triage can't trace is named, not guessed: sounds (played by ID through the sound banks), textures (named
by materials), materials and `.mesh` files (named by models), interface files, and models placed through other
models. The search reads about 2.5 GB of plugins, so it adds 10 to 20 seconds when the mod replaces any game file.
It is evidence to read: no new LOOKs. Example (a mod that replaces the game's airlock door graphs, a run on
2026-12-10):

    NOTE  ...\specialhybridopenclose01.agx: compared with the game's copy (in Starfield - Animations.ba2), the mod's
          copy adds 2 lines and removes 2 lines (...). Named by 12 records (8 DOOR in Starfield.esm; 2 DOOR in
          SFBGS00D.esm; 2 FURN in SFBGS050.esm), for example GenAirlock_Main_DoorA01_Inv [DOOR:00017629], ...

**Menu files (since 0.32.0).** The section "Menu files (SWF)" appears only when the mod ships a `.swf` or `.gfx`
file (Scaleform's name for the same format), loose or in one of its own archives. sf-mod-check reads each one with
its own reader: stored plain (`FWS`, `GFX`), zlib-compressed (`CWS`, `CFX`) or LZMA-compressed (`ZWS`), up to 64 MB
unpacked and 200 files. It reads the header (version, frame rate) and the tags that name things: the class names and
the constant-pool strings of the ActionScript 3 code (`DoABC`), the `SymbolClass` and `ExportAssets` names, the files
and names `ImportAssets` brings in, and the `FileAttributes` UseNetwork flag. ActionScript 2 code (`DoAction`) is
named but not read.

The game's copy is the one at the same path in the game's archives. Three tables hold the evidence:

- "Menu files read": how each file is stored, its version, unpacked size and frame rate, the game's archive, unpacked
  size and frame rate, and the outcome: `same bytes`; `same when unpacked` (only the way it is stored differs);
  `differs`, with the bytes that differ (their count and the first and last offset when the size is the same; both
  sizes otherwise); `new` (no game file has the path); or `not compared` with the reason. It also counts the names
  each copy has that the other lacks, and lists the network names.
- "Names only one copy has": each class, symbol, imported file and string one copy has and the other lacks, up to 200
  per file and side (names that look like identifiers first), and one more row counting the rest. For a new menu,
  its classes, symbols and imported files.
- "Network names in menu files": `URLLoader`, `URLRequest`, `URLStream`, `sendToURL`, `navigateToURL`, `Socket`,
  `SecureSocket`, `XMLSocket`, `DatagramSocket`, `ServerSocket`, `NetConnection`, `NetStream`, `LocalConnection`,
  `FileReference`, `FileReferenceList` and `loadPolicyFile` (a whole string of the code, or its last part after `.`
  or `:`, so `flash.net.URLLoader` counts); web addresses (`http://`, `https://`, `ftp://`, `rtmp://`, `rtmps://`,
  `ws://`, `wss://`), but not the namespace names every ActionScript 3 file holds; and the UseNetwork flag. Each row
  says whether the game's copy has it too. The game's own main and mission menus hold `URLLoader` and `URLRequest`
  themselves.

A LOOK means the mod's copy names network calls the game's copy doesn't (or a new menu names any) or that a file can't
be read as a menu file (one over the 64 MB limit says so); the rest are NOTEs. Names are evidence, not
a decompile: a name in the code doesn't prove the code runs. The section takes well under a second. Example (a mod
shipping the game's mission menu with a small edit, a run on 2026-12-10):

    NOTE  data\...- main.ba2: interface\missionmenu.swf: a menu file (SWF version 12, stored zlib-compressed, 786,169
          bytes unpacked, 30 frames a second). Compared unpacked with the game's copy (...): the same size, and 8
          bytes differ, from offset 737,719 to 737,726. Its class, symbol and string names are the same as the
          game's copy's. Network names: URLLoader, URLRequest, which the game's copy has too.

What it can't see: names a DLL looks up while it runs, what a script does with values it computes, records nothing
uses, and files behind a link (symlink or junction) inside a mod folder or beside a plugin: triage never follows one,
and the report lists each as skipped, with one note in the Files section that anything inside wasn't checked.

A missing-script LOOK in the Plugins section says how many linked items were skipped, because a skipped link may
hold the script, and so does the Scripts section's note when it finds no compiled scripts at all. On Windows, a
plugin you name yourself is read even when it is a link, because you chose it; on Linux and macOS it isn't read.

Only real links count: a OneDrive placeholder or another kind of reparse point is read as a normal file or folder.
An archive with more than 200,000 entries is refused. It reads compiled scripts as bytecode only:
nothing is decompiled. On a large mod it uses memory like `check` does (city-sized mods: about 5 GB).

### Fail when a replaced game file isn't named: `triage --fail-on-replaced` (since 0.36.1)

`triage <mod> --fail-on-replaced <text file>` lists the game files the mod replaces and checks that the text file, such
as the mod's description, names each one: a script by its name, any other file by its file name. It ends with
`RESULT: OK` (exit 0), `RESULT: NOT NAMED` (exit 1) or `RESULT: NOT CHECKED` (exit 1: something couldn't be compared),
followed by the path of `<mod>-triage-replaced.json`. The usual triage report is still written.

    sf-mod-check triage ExampleMod-1.0.zip --fail-on-replaced description.txt

From a made-up mod (the lines above the RESULT line that list the files, then the RESULT line):

    Game files ExampleMod replaces: 2 found, 2 named in description.txt
    Compared with 2 game archives on this PC. Files of a DLC or Creation that isn't installed here aren't compared.
    ...
    NAMED        scripts\doorscript.pex (script doorscript), in the game's Starfield - Misc.ba2, replaced by examplemod - main.ba2; line 1: It replaces the game's DoorScript.
    NAMED        scripts\fragments\quests\qf_made_01.pex (script fragments:quests:qf_made_01), in the game's Starfield - Misc.ba2, replaced by examplemod - main.ba2; line 2: And QF_Made_01.

With a text that names only the first script:

    RESULT: NOT NAMED (1 replaced game file isn't named in d2.txt) <folder>\ExampleMod-triage-replaced.json

What it can't do:

- A script counts as named when its bare name is in the text as a whole word, so a script called `game` is "named" by
  ordinary prose. The NAMED row shows the words around the match.
- A sentence such as "replaces faces" isn't enough for other files. Name the files.
- Files of a DLC or Creation that isn't installed on this PC aren't compared.
- The game's loose videos (`Data\Video`) are known from a list made from game version 1.16.244.0, so a replaced video
  that a later game update added isn't listed.
- It doesn't say whether the mod's copy differs from the game's.

## Compare two versions of a mod: `sf-mod-check diff`

Run it when a mod you use or build on has a new version, to see what changed between the two.
To make a patch that brings the new version's records to the old one, see
[`version-patch`](#make-a-patch-from-two-versions-of-a-mod-sf-mod-check-version-patch-since-0440).

    sf-mod-check diff MyMod-1.0.zip MyMod-1.1.zip

    sf-mod-check diff <old> <new> [--data <Data folder>] [--json] [--out <file>] [--all | --max 0] [--quiet] [--verbose] [--log <file>]
    sf-mod-check diff <old plugin> <new plugin> --raw [--type <SIG>] [--max <n>]
                      [--copies [--prefix <text>] [--pair <old>=<new>]... [--only-pairs]]
    sf-mod-check diff <old plugin> <new plugin> --renamed [--map <old>=<new>]... [--max <n>]

- `<old>` and `<new>`: two plugins (`.esm`, `.esp` or `.esl`), or two mods, each a `.zip`, `.7z` or `.rar` download
  or a mod folder (a zip and a folder can be compared). An archive is unpacked into a temp folder that is always
  removed. Plugins in two mods are paired by file name, and a plugin in only one of them is listed as added or
  removed. Two plugins you name directly are compared whatever their names.
- `--data <folder>`: the game's Data folder, for the EditorIDs of records in the masters (default: Steam's usual
  folder).
- `--json`: the report as JSON instead of text. The JSON lists every row, but a changed record gets at most 200 detail lines
  and a value 2,000 characters unless you add `--max 0` (`cut_short` says what is left out). On stdout the RESULT line still
  comes last, after the JSON, as for every command. For a file that holds only the JSON (to load in a script), add
  `--out diff.json`: the file gets the JSON and stdout gets only the RESULT line.
- `--out <file>`: write the report to this file; stdout then gets only the RESULT line. It never writes over a
  plugin, an archive or a script, and never inside an input folder.
- `--all`: list everything in the text report. Without it, long lists stop after a set number of lines (40 cells,
  25 leveled lists, 20 entries per list, 50 base-object swaps, 100 changed records) and say how many were left out.
  With it, each cell's records are listed too.
- `--max 0` (0.37.1): lift every limit. It lists everything, as `--all` does, and also lifts the limits that `--all` and `--json`
  keep: 200 detail lines of a changed record, and 300 characters of a value (2,000 in the JSON). A big plugin can give a very
  long report, so use `--out`. Any other number goes only with `--raw` or `--renamed`. A value with parts of its own that is more than three
  levels deep in another value, such as a condition of an added quest stage, shows only as its type's name in every run:
  `find --full` shows it.
  From two made-up versions of a plugin, `diff old\CutMod.esm new\CutMod.esm` leaves lines out and says so; with
  `--max 0` they are all there:

          ... and 250 more detail lines (--max 0 lists them all; --all or --json lists 190 of them)
        note: long values are cut short ("..."); --max 0 shows them in full
- `--quiet`, `--verbose`, `--log <file>`: as for `check`. Like `--out`, the log never goes onto an input, a plugin,
  an archive or a script, or inside an input folder, and `--out` and `--log` must be different files.
- `--raw` and the options that go with it: see "Compare two plugins byte by byte" below.
- `--renamed` and `--map`: see "Compare two builds after a rename" below.

For each plugin the report counts the records added, removed, changed and renumbered per record type, split into the
plugin's own records and its overrides of master records, lists the changed records with the fields that differ, and
lists the renumbered records (same type and EditorID, new FormID) with their old and new FormIDs. Since 0.31.0 it
also lists, under "persistent references moved", each persistent reference the plugin adds that kept its FormID but
moved (more than 0.01 m, a rotation by more than 0.01 radians, or to another cell, except when the persistent flag flipped, the reference stays in the same world and one version has it under that world's persistent cell): a save that has seen it keeps
its old place, so give it a new FormID (`release --moved-since` runs the same check before a release).
Example, made-up mod `MvMod.esm` in two versions, where `diff` lists a reference moved 5 m and `release` fails on it:

    sf-mod-check release MvMod-1.1.0.zip --moved-since MvMod-1.0.0.zip --moved-as-problem
    PROBLEM  [moved-ref] MvMod.esm: persistent reference 000822 MV_Moved (REFR) moved since MvMod.esm: (0.00, 0.00, 0.00) -> (5.00, 0.00, 0.00), 5.00 m. A save ...

A record whose bytes differ but whose fields are all equal (padding bytes, a condition's among them, field order, -0
and +0, as a resave in the Creation Kit or xEdit leaves them) is counted as noise. Noise is no difference: it is shown, but it never makes the
result DIFFERENCES. Since 0.37.0 a change in something Mutagen doesn't read is a difference too, compared in the plugin files and
named by its field type: a field it doesn't know (a spell's MDOB), a REFL of more than 65,535 bytes, a placed object's traversal
flags 1 and 2 (XTV2) and its light layer bits (XLLD). Version 0.36.1 and older count such a change as noise. The values are shown as hex; of a field of more than
64 bytes the report gives the size and the first 16 bytes from the first one that differs (`--max 0` gives them all).

Links are compared by the record they name (0.38.1), also those that Mutagen gives as a plain number, as bytes or in a text: a line's
voice file number, the navmesh map's links, snap links, a ship arrival's target, the numbers in a perk's activity and the other places
that `edit` renumbers. When the masters or the plugin's type changed, a link that follows is no difference, and one that kept its
number and now names another plugin's record is one, also in a record whose bytes are the same. For that, those records' links are
looked up, which takes longer: 12 to 30 seconds for a big mod, measured on a busy PC. A line on stderr says when that starts
(not with `--quiet`). When a number may be a link and nobody can tell, or a master isn't there, a `note:` says how many records were
compared by plain number. A voice file number can say only "a light plugin" or "a medium plugin". When the master list has several of
that type, a line that moved from one's file to another's with the same number isn't seen.

**Field detail (0.22.0).** Under each changed record the text report names what changed field by field, as `triage`
does and in the format of `find --versions`: `Path: kind: before -> after` (a value longer than
300 characters ends in `... (N more characters)`; `--max 0` shows it all). A list that
holds the same entries in another order is named once as a reordered list (since 0.37.1 a list that moved and also
gained or lost an entry gets the line `kept entries, other order`), and when one version stores the text in
the translation files and the other doesn't, the translations that were dropped or added are named. Each record shows
up to 10 detail lines and then `... and N more detail lines`; `--all` shows up to 200, and `--max 0` all. In `--json` each `changed`
entry gains `detail` and `detail_not_shown`, and since 0.37.1 `cut_short`: null, or how many values were cut (`values`), how
many lines are left out (`detail_lines`) and how to see everything (`see_all`). The summary lines, the counts and the field list are the same as before.
A record whose only difference is dropped translations is still noise, since the field compare reads the English text.

Scripts attached to a record, and each script's properties, are matched by name, because the game
finds them by name: scripts or properties that only moved to another place in the list are noise, while a changed
name, flag or value, or a script or property added or removed, is a change. Names are compared exactly, so a name
whose letter case alone changed counts as a change, although the game ignores case. The elements of an array
property keep their order: a reordered array is a change.

Three views follow the counts:

- **By cell**: placed objects, navmeshes and the other records that sit in a cell, grouped by their cell, with the
  cell's EditorID and a summary such as `+REFR 197, -REFR 87, ~REFR 8` (`+` added, `-` removed, `~` changed or moved
  in, `>` moved out to another cell). The cells with the most changes come first.
- **Leveled lists with changed entries**: for each leveled list (items, NPCs, base forms, pack-ins and the others) whose
  entries changed, the entries added and removed, each with its level, the record it gives and its count.
- **Base-object swaps**: placed objects whose base object changed, with the old and the new base.

EditorIDs of records in the masters come from the master files: first a master in the mod itself, then the game's
Data folder (`--data`). When a master isn't found, its records are shown by FormKey only, and the report says so. A damaged master gives the names it can, and the report says which master is damaged.

For two mods, three more sections follow the plugins:

- **Loose files**: every file that isn't a plugin or an archive, paired by its path inside the mod and compared by
  size, then SHA-256: added, removed and changed, with a summary per folder first.
- **Archives**: each .ba2 is paired by file name, as plugins are. Archives with the same bytes are "same". For the
  others, the files inside are listed and each is compared by a hash of its stored bytes (nothing is unpacked), with
  the files added, removed and changed and a summary per folder. A file stored with other compression counts as
  changed.
- **Scripts**: each changed .pex, loose or inside an archive, is read and compared object by object: the states and
  functions added, removed or changed (a function changed means its code, parameters, locals, return type or flags
  differ), and whether its parent, variables, properties or structs differ. Only names and counts are shown, never
  the code. A script whose bytes differ but whose objects are all the same (compiled again, other debug info) says so.

Any file difference makes the result DIFFERENCES, and the RESULT line adds the files added, removed and changed (loose
files plus the files inside archives).

It is read-only: it never writes next to its inputs. The last line on stdout is `RESULT: NO DIFFERENCES (...)`,
`RESULT: DIFFERENCES (...)` or `RESULT: CANNOT DIFF (...)`. Exit codes: 0 no differences (noise counts as none), 1
differences, 2 bad input or setup.

### Compare two plugins byte by byte: `diff --raw` (0.37.1)

It names each subrecord that changed, moved, was added or was removed, and each link that names another record. Links are
compared by the record they name, so a link that only follows a new master order or a new FormID isn't a difference. The new
order or FormID itself is a difference and gives exit code 1. Compression, group and record order, form versions and version
control bytes are listed apart, and they alone give exit code 0. It takes two plugins, not two mods.

A master can be full beside one plugin and light beside the other. That changes the numbers of the records, so the report
names such a master and still compares by record. Two identical files can then differ: the same number names another record.

- `--type <SIG>`: compare only this record type, and not the plugin header. Nothing then says that the master list changed. The
  line about group order is still about the whole files, and the one about record order only about this type.
- `--max <n>`: rows of each list (default 20). 0 lists them all. `--json` always lists them all.
- `--copies`: the new plugin holds records copied from the old one under new FormIDs. Each copy is compared with its
  original, the record of the same type and EditorID.
- `--prefix <text>`: with `--copies`, what the copies' EditorIDs have before the original's name.
- `--pair <old>=<new>`: with `--copies`, one original and its copy, by EditorID or FormID (`000801:MyMod.esm`). It can be
  given more than once.
- `--only-pairs`: with `--copies`, compare only the `--pair` records.

When a record, a pair or a master couldn't be read, the result is `RESULT: NOT COMPLETE (...)` with exit code 2.

From made-up plugins, where `MyWidget` is a copy of `Widget` with another value (`diff OldMod.esm MyMod.esm --raw
--copies --prefix My`):

    copies in MyMod.esm against their originals in OldMod.esm
      NO ORIGINAL  KYWD 000800:MyMod.esm MyOwnKeyword
      DIFFERS  MISC 000802:OldMod.esm Widget -> 000803:MyMod.esm MyWidget
        changed  DATA  at 53 -> 55, 8 bytes, from byte 0
      1 link in records with no difference stored as another number, naming the same record or its copy
    RESULT: DIFFERENCES (2 copied records compared, 1 with no difference found, 1 differs; 1 with no original found)

What it can't do:

- It maps only links in fields Mutagen knows as links. A FormID inside data Mutagen keeps as plain bytes, such as part of a
  navmesh or a ship arrival's target (XSAD), is compared as a number. So a voice file number that only follows a new master order is a difference there. Plain
  `diff` and `diff --renamed` compare these by the record they name. If it kept its number while the masters changed places,
  it counts as the same, although it names another record now. When a number that differs would be a renumbered
  FormID, the row says so. A subrecord whose links couldn't be placed is listed as "compared without mapping links".
- Two builds pair by FormID first. When a rebuild shifted the FormIDs, use `--copies` without `--prefix`, which pairs by type
  and EditorID.
- A copy's own EditorID is never a difference. Nor is another form version, although the game may read the same bytes in
  another way.
- It never prints a field's value. `diff` without `--raw` names the fields.

### Compare two builds after a rename: `diff --renamed` (0.38.1)

Records are matched by FormID, whatever the plugin is called now, and every changed EditorID is listed. Tell it the names you
changed with `--map`, and those renames are no longer differences, also inside script properties and conditions. What is left
is the real change, plus any old name you missed. Records with the same content under another FormID and name are suggested
as pairs. Those are guesses, so check each one. It takes two plugins, not two mods.

From two made-up builds (`diff old\OldMod.esm new\MyMod.esm --renamed --map Old_=My_`, the lines about the map and
the header left out):

    EditorIDs (2):
      KYWD 000800:MyMod.esm Old_Keyword -> My_Keyword
      MISC 000801:MyMod.esm Old_Widget -> My_Widget
    records that differ (1):
      MISC 000801:MyMod.esm My_Widget
        Value: 77 -> 79
    only in OldMod.esm (1):
      MISC 000802:OldMod.esm Spare
    only in MyMod.esm (1):
      MISC 000805:MyMod.esm My_Extra
    GUESSES: the same content under another FormID and name (1). Check each one:
      MISC 000802:OldMod.esm Spare -> MISC 000805:MyMod.esm My_Extra  (1 set value agrees)
    RESULT: DIFFERENCES (2 records compared: 0 the same, 1 with only expected renames, 1 changed; 1 only in the old build; 1 only in the new build)

- `--map <old>=<new>`: an expected rename: a plugin (`Old.esm=New.esm`), an EditorID prefix (`Old_=New_`), a script
  namespace (`Old:=New:`) or any other text. It can be given more than once. The two file names are mapped without it.
  When a master was renamed, one of its two files is enough, beside either plugin or in the Data folder; the report then says
  which file the master's type was read from.
- `--max <n>`: rows of each list (default 20). 0 lifts every limit. `--json` always lists them all.

Expected renames, and a new description or author, give exit code 0. When a record couldn't be read, the result is
`RESULT: NOT COMPLETE (...)` with exit code 2.

What it can't do:

- It says nothing about what plain `diff` counts as noise: bytes that differ in a record whose fields are all equal.
  `diff --raw` is for those. Texts are compared in the default language only.
- Links are followed in the same places as in plain `diff`, which has the limit on voice files too.
- Fields that Mutagen doesn't read are compared as they are stored, with links followed to the renamed plugin and to records
  with a new FormID. A name inside such a field isn't mapped, so there a rename shows as a change. When a number there may be a
  link and nobody can tell, or a master isn't there, the report names the record and the result is NOT COMPLETE.
- A record without an EditorID is matched by its FormID only. When such records got new FormIDs (placed objects, for
  example), they show as changed, or as only in one build.
- A prefix can be swapped but not added to names that had none (`=New_` is refused). Such records still pair by FormID, and
  their EditorIDs are listed as not expected.
- Prefixes and script namespaces apply where a name starts and after an underscore (`Old_` also in `LL_Old_Sword`), but not
  after a letter or digit. They match upper and lower case exactly and are left alone in texts a player reads. A `--map` of
  plain text applies everywhere.
- A guess needs content that is exactly equal apart from the EditorID. A record that was also edited isn't suggested, and a
  guess is never used to compare anything.
- Without `--map`, a FormID now used by another record of the same type looks like a rename, unless the old content is found
  elsewhere.
- The order in which a topic's dialogue lines are stored isn't compared, as in plain `diff`. The topic's own list of its lines
  is, and so is the topic a line sits under.
- It reads the plugins only, not the scripts, voice files or archives.

### Example

Two versions of a small made-up mod, MyMod 1.0 and 1.1, each a folder with `MyMod.esm`, a readme, a loose script and
`MyMod - Main.ba2`. In 1.1 a misc item gained a keyword, one item was
replaced by another, the vault's leveled list changed, a placed object got another base object, one more object was
placed, the script gained a function, and the archive gained a mesh. Run from the folder that holds both:

    sf-mod-check diff MyMod-1.0 MyMod-1.1

The real output (exit code 1):

    sf-mod-check 0.11.0 diff: MyMod-1.0 -> MyMod-1.1
    old: M:\MyMod-1.0 (folder)
    new: M:\MyMod-1.1 (folder)

    == Plugins ==
      changed  MyMod.esm

    == MyMod.esm ==
      old: full, 0 masters, 8 records (8 own)
      new: full, 0 masters, 9 records (9 own)
      header: HEDR record count: 16 -> 17 (information only)
      header: HEDR next object ID: 822 -> 823 (information only)
      own records: 2 added, 1 removed, 3 changed; 4 the same
      overrides:   -; 0 the same
      by record type (changed = fields differ; noise = the bytes differ but every field is equal, which is no difference):
        LVLI  own: 1 changed  |  overrides: -
        MISC  own: 1 added, 1 removed, 1 changed  |  overrides: -
        REFR  own: 1 added, 1 changed  |  overrides: -
      by cell (1 cell, 2 records; + added, - removed, ~ changed, > moved out):
        000810:MyMod.esm MYM_VaultCell: +REFR 1, ~REFR 1
        (--all lists each cell's records)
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

    == Loose files (not plugins or archives; compared by size, then SHA-256) ==
      0 added, 0 removed, 2 changed; 0 the same
    ...
      changed (2):
        MyMod-Readme.txt (11 -> 23 bytes)
        Scripts\MyMod\VaultScript.pex (249 -> 285 bytes)

    == Archives (.ba2; each file compared by a hash of its stored bytes) ==
      changed  MyMod - Main.ba2 (GNRL, 2 -> 3 files): 1 added, 0 removed, 1 changed; 1 the same
    ...
        added (1):
          meshes\mymod\gem.nif
        changed (1):
          meshes\mymod\coin.nif

    == Scripts (changed .pex files: objects, states and functions by name; no code is shown) ==
      Scripts\MyMod\VaultScript.pex (loose):
        object MyMod:VaultScript: changed
          functions changed (1): OnActivate
          functions added (1): OnLoad
    RESULT: DIFFERENCES (1 plugin compared, 1 changed, 0 added, 0 removed; records: 2 added, 1 removed, 3 changed, 0 renumbered, 0 noise; files: 1 added, 0 removed, 3 changed)

The same run with `--json --out diff.json` writes the whole report as JSON (its full shape is in
[AGENTS.md](AGENTS.md), section 6). An excerpt:

    {
      "schema": 1,
      "tool": "sf-mod-check 0.11.0",
    ...
      "plugins": [
        {
          "name": "MyMod.esm",
          "status": "changed",
    ...
          "changed": [
            {
              "key": "000801:MyMod.esm",
              "type": "MISC",
              "editor_id": "MYM_Gem",
              "override": false,
              "fields": [
                "Keywords"
              ],
              "not_compared": null
            },
    ...
          "base_swaps": [
            {
              "key": "000821:MyMod.esm",
              "type": "REFR",
              "editor_id": null,
              "cell": "000810:MyMod.esm",
              "old": {
                "key": "000802:MyMod.esm",
                "editor_id": "MYM_Coin"
              },
              "new": {
                "key": "000801:MyMod.esm",
                "editor_id": "MYM_Gem"
              }
            }
          ]
    ...
      "differences": true,
      "exit_code": 1
    }

## Make a patch from two versions of a mod: `sf-mod-check version-patch` (since 0.44.0)

Use it when you have two versions of one plugin and want a patch for the old one. `version-patch` writes a new plugin
that holds what the new version changes. With that patch loaded after the old version, the game is meant to use the new
version's records, but for those that the report names. It also makes a patch from a plugin that replaces another one. Give the original as the old version. Neither
version is changed.

**Nobody has tried a patch made by `version-patch` in the game yet.** Try it on a copy of a save first.

    sf-mod-check version-patch <old plugin> <new plugin> --out <new plugin file> [--data <Data folder>]
                              [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

Both versions have the plugin's own file name, so they are in two folders. Both are full plugins, both are light, or
both are medium. The command takes plugin files, so unpack an archive first.

These are the options.

- **`--out` names the patch.** It is required. The file must not exist yet, and its folder must exist. It can't have the
  name of the plugin or of one of its masters. The patch is a full plugin.
- **`--data` names the game's Data folder for the masters.** The default is Steam's usual folder.
- **`--masters-dir` adds a folder to look for masters in.** You can give it more than once. These folders come first.
  The folder of the new version, the folder of the old version, and the Data folder follow.
- **`--json` prints one object with the same facts as the report.**
- **`--quiet`, `--verbose`, and `--log <file>` work as they do in `copy`.**

### What the patch holds

The patch holds records and nothing else.

- **Changed and added records are stored as the new version stores them,** but for the numbers of their links. A cell, worldspace, quest, or topic that one
  of them belongs to comes along, and the report says `brought along`. A record that differs only in how it is stored
  doesn't count as changed.
- **A new record keeps its number, which is in the old plugin's range.** Every link to it stays right. `check` gives
  each such record a WARNING for an injected record, and that is expected.
- **The patch has every master of the new version, in the same order but with `Starfield.esm` first, and then the old
  plugin.** The game therefore loads the patch after all of them, and you need them all, as for the new version itself.
- **A new master can make the patch bigger.** This is a master that the new version has and the old one doesn't. The patch
  then also holds the overrides that are the same in both versions, and the report calls them `the same`. Without them,
  the new master could win over the old version.
- **A record that moved to another cell is in the new cell in the patch.** A WARNING names it. Nobody has checked in the
  game that it moves.

### What is refused

Nothing is written in these cases, and the exit code is 2.

- **The two files have different names, or share too little for a patch.** A new version can be refused too, when
  it has none of the old one's records or uses most of their numbers for other records. Use the new version itself then.
  Changed records and many new ones are no reason to refuse. Two files
  pass when more than half of the numbers that both use for their own records have the same EditorID, or none in both.
  They also pass when more than half of the old one's records are in the new one with the same EditorID or content.
  An override that the new version no longer has isn't counted there; the report names it.
- **The two versions are of different types.** An example is a full old version and a light new one.
- **A version is localized.** Its texts are in string files, so a changed text isn't in its records.
- **A version can't be compared safely.** It holds a record twice, a number past the end of its master list, or a
  compressed record that can't be unpacked. The run also stops when the two can't be compared in full.
- **A used number is another type of record in the new version.** The message gives the `edit --change-id` command.
- **The new version adds a navmesh.** Only the Creation Kit can make the entry that it needs in the navmesh map.
- **A line, topic, scene, or dialogue branch moved to another topic or quest, or a cell to another worldspace.** With a
  patch it would be in both places.
- **The new version adds a record that a patch can't carry.** Other records can link to it.
- **There is nothing to patch.** The two versions hold the same records, or they differ only in what a patch can't hold.
- **A master isn't found, or the `--out` name or path can't be used.**

### What a patch can't do

The report names what the old version keeps. The patch is still written, the last line starts with
`RESULT: INCOMPLETE`, and the exit code is 2. Each line that names such a record starts with one of these words. When none
of the changed records can be copied, no patch is written: the last line starts with `RESULT: NOT KEPT`, and the exit
code is 2.

- **`STAYS` marks a record that only the old version has.** It also marks a change to a master's record that the new
  version no longer makes. A patch can't take either one out.
- **`PARTLY` marks a partial form in the new version that can keep something of the old one.** A partial form holds only
  the fields that it changes. Fields, stages, objectives, and aliases that only the old version has stay. The game may also keep an entry of a list, or a part of a stage, objective, or alias,
  that the new version doesn't have. Whether it does isn't known.
- **`LEFT OUT` marks a record that can't be copied whole.** A changed navmesh map (NAVI) is always one. Open the patch in
  the Creation Kit and save it if a navmesh changed.

These are the other limits.

- **The plugin's header and its other files aren't part of the patch.** This covers the author, the description, the
  flags, scripts, models, sounds, and voice files. `diff` on both versions of the whole mod names the files that changed.
- **A worldspace goes without its RNAM, OFST, and CLSZ lists, as in `copy`.** The Creation Kit makes those itself.
- **A partial form that changes the only entry of a list isn't marked `PARTLY` for it.** With one entry in both versions,
  the list looks like a single value that changed.
- **A record that was renamed, or reused under its old number with the same type, counts as changed.**
- **Another plugin with the same file name can be taken for a version.** This happens when no number that both use has
  another type of record, and enough records match, as under "What is refused". Records without an EditorID in both
  count as a match there.

### Proofs and output

The patch is kept only when four proofs pass on it. `copies`, `gap`, and `check` are the ones that `copy` runs. The
fourth, `versions`, reads the patch again. The old version with the patch must have the new version's records, but for
those that the report names. A patch that fails a proof is deleted.

Exit codes of `version-patch`: 0 = the old version with the patch has the new version's records, 1 = a proof failed,
2 = refused, could not run, no changed record can be copied, or the old version keeps something. Without `--json`, the
last line starts with `RESULT: KEPT`, `RESULT: INCOMPLETE`, `RESULT: NOT KEPT`, `RESULT: REFUSED`, or
`RESULT: CANNOT WRITE`. A list in the report names up to 20 records of a kind. Above that it counts them by type, and
`--json` and `--log` name all.

`--json` prints `tool`, `version`, `old`, `new`, `out`, `records` (each with `type`, `editorId`, `formKey`, `change`),
`oldVersionKeeps` (each with `type`, `editorId`, `formKey`, `kind`, `reason`), `masters` (each with `name` and
`reason`), `proof`, `warnings`, `notes`, `kept`, `result`, and `exitCode`. A run that failed or was refused has `error`,
and a refusal can have `fix`. `change` is `changed`, `added`, `the same`, or `brought along`. `kind` is `lost`,
`left out`, or `partly`.

Example, on our own Astroneer Reloaded 1.3.1 and 1.3.2. Not every line is shown, and `--data` is left out.

    > sf-mod-check version-patch 1.3.1\AstroneerReloaded.esm 1.3.2\AstroneerReloaded.esm --out AstroneerReloaded-patch.esm
    changed: QUST ParentQuest [00080D:AstroneerReloaded.esm]
    STAYS: FLST ShipPartsTrident [0008D8:AstroneerReloaded.esm]: the new version doesn't have it, and a patch can't take a record out
    STAYS: RSPJ SupplyChainResearchTrident [0008DE:AstroneerReloaded.esm]: the new version doesn't have it, and a patch can't take a record out
    proof versions: passed: read again, the old version with the patch has the new version's 687 records: 1 from the patch and the others from the old version, but for the 2 named above
    NOTE: a patch that version-patch makes hasn't been tried in the game yet, so try it on a copy of a save first.
    RESULT: INCOMPLETE (1 record: 1 changed; the old version keeps 2 things named above; 4 proofs passed; AstroneerReloaded-patch.esm; 9.3 s)

## Compare a plugin with a spec: `sf-mod-check spec-check` (since 0.38.1)

Use it when a script or a person builds a plugin from a list of what should be in it. Give it a spec, a file that names
records, fields and the values they should have. It says which records match, which differ and how, and which are missing,
and it counts the plugin's records that the spec doesn't name. It only reads.

    sf-mod-check spec-check MyMod\MyMod.esm myspec.json

    sf-mod-check spec-check <plugin> <spec file> [--max <n>] [--data <Data folder>] [--masters-dir <folder>]...
                            [--json] [--quiet] [--verbose] [--log <file>]

A spec is JSON:

    { "records": [
      { "record": "MyMug", "fields": { "Name": "Tin Mug", "Value": 10, "Weight": 0.1, "Keywords": { "holds": ["MyKeyword"] } } },
      { "record": "MyMenu", "fields": { "MenuButtons.Text": ["Confirm", "Back"] } },
      { "record": "MyQuest", "fields": { "VirtualMachineAdapter.Scripts[Name=MyScript].Properties[Name=Cooldown].Data": 1.5 } },
      { "record": "MyLamp", "type": "MISC" }
    ] }

**Example** (that spec against a made-up plugin, exit code 1):

    MyMod.esm against myspec.json
    MISSING: MyLamp: the plugin has no record with this EditorID
    DIFFERENT: MISC MyMug [000801:MyMod.esm]
      Value:
        spec:   10
        plugin: 12
      3 other fields match
    matching (2):
      MESG MyMenu [000802:MyMod.esm]: 1 field
      QUST MyQuest [000803:MyMod.esm]: 1 field
    in the plugin, not in the spec, KYWD 1 (1):
      KYWD MyKeyword [000800:MyMod.esm]
    RESULT: 4 records in the spec: 2 matching, 1 different, 1 missing; 1 other record in the plugin

**How to write a spec:**

- **Records:** a record is an EditorID or a FormKey. `type` is needed only when several records share the EditorID. A record
  that the plugin marks deleted is DIFFERENT, with that reason.
- **Fields** have the names that `find --full` prints. `[...]` picks entries of a list: `MenuButtons[0].Text`, or
  `VirtualMachineAdapter.Scripts[Name=MyScript].Properties[Name=Cooldown].Data`. When a name leads to several lists
  (`Scripts.Properties` of a quest with two scripts), pick the entry that is meant: `Scripts[0].Properties`.
- **Lists:** a list must be the same, in the same order. `{ "holds": [...] }` asks only that these entries are there. `null`
  means that nothing is there, `[]` a list with no entries. One value and a list with one entry are different things: `"B"`
  doesn't match a list that holds only B, and `["B"]`, `holds` and `[0]` don't match a field with the one value B. A script
  property built as a text where the spec has a list is found this way.
- **Flags** are names, in any order. They may be given as one text or as a list.
- **Numbers:** a number or a word in a field that takes one name (such as a function type) must be that one value. A
  percentage is a part of 1 (`0.3`) or `30%`. `find` rounds it to whole percents, and some fields store it in steps (0.25 as
  0.24804688), so take the exact part from the report.
- **Text** must be equal letter by letter. `{ "is": "...", "ignore": "whitespace" }` treats every run of white space as one
  space; `"linebreaks"` does that for line breaks only. `"ignore"` beside `"records"` holds for the whole spec.
- **Links:** a link is an EditorID, a FormKey, or both as `find` prints them (then both must be right). Links go by the
  record they name, whatever the order of the masters. That includes the links that are stored as a number or inside a text,
  such as a projectile's `UnknownPROD1` or a perk activity's `Configuration`: give the record there too, not the number.
  `find` prints the bare number for some of these, and for a line's voice file (`WEMFile`). A spec with that number is
  DIFFERENT, and the report shows what to write instead (`ABCDEF:MyMod.esm` for a voice file). A link to a record without an
  EditorID, and one to a record that the engine makes at run time, needs the FormKey.
- **Conditions:** a condition is one text, as `find` prints it; a record in it may stand with or without its EditorID. What
  `find` leaves out (subject and target swapped, the alias or the linked keyword it runs on) stands behind it in `{ }`, and
  the spec must have it too. The report shows the whole text to copy.
- **A table** works too, separated by tabs: a first line with `record`, `field`, `expected` (and optionally `type`,
  `compare`, `ignore`), then one value per line. Several lines for one field are the entries of its list; one line stands for
  one value or for a list with one entry. A line break is written as the plugin stores it, `\n` or `\r\n` (the report shows
  which), or give the line `ignore` `linebreaks`. It is UTF-8, or UTF-16 with its byte mark, as Excel saves "Unicode Text".
  Quotes that Excel puts around a cell count as text.

`--max <n>` sets how many matching records, and how many records outside the spec, are listed (default 20; 0 lists them
all). Every record that doesn't match is always listed.

**Exit codes:** 0 = every record of the spec matches; 1 = a record is different or missing; 2 = the spec has an error (a
field or a FormKey that can't be), something couldn't be read or compared, or it couldn't run.

What it can't do:

- **It compares the plugin's own copy,** not the winner of a load order.
- **A partial form** (an override with the flag 0x4000, which holds only the fields it changes) is compared only if it is a
  cell, a topic, a location, a quest or a worldspace: what it leaves out comes from the nearest earlier copy that has it. One
  of any other type is NOT CHECKED (exit 2), with one reason for the record. A full record of any type is compared.
- **NOT CHECKED parts of a partial form:** a topic's `TopicInfoList` when the form has its count and no entries, a
  worldspace's `Parent` when the form has the parent's flags without its worldspace, and a location's `Properties`,
  `Properties2`, `RemovedUniqueBaseForms` and `RemovedUniqueNpcs` when the form has only one of two fields that the plugin
  stores under the same name.
- **A partial copy of a quest, a cell or a topic** gets a note when a compared value comes from it, because it isn't proven that
  the game reads such a copy ([Traps](#traps-wrong-answers-with-no-error)). The answer and the exit code stay: they say what
  the plugin stores.
- **A value that may hold a link** and that `spec-check` can't place isn't compared. The report says `not compared as a link`
  with the reason, and the exit code is 2. Leave such a field out of the spec, and look at it with `find --full`.
- **A voice file number** doesn't always say which light or medium plugin's file it is. Then every plugin it can be is right,
  and the report names them all.
- **An entry that is a group of fields** (a faction with its rank) isn't compared as one value: name its parts, or pick the
  entry (`Factions[Faction=X].Rank`). There is no "same entries, any order"; the report says when only the order differs.
- **A cell's references and a quest's topics** are records of their own, not fields.
- **Other data that Mutagen gives as plain bytes** is compared byte by byte, as hex.
- **Two records can share an EditorID.** A link given by that name matches either; give the FormKey to be sure.

## A plugin's header and record flags: `sf-mod-check flags` (since 0.36.1)

`flags` prints each plugin's header (type, flags, form version, masters in order, record count beside the real count,
next object ID, author, description, and the ONAM and INCC facts). It lists deleted records and partial forms, and
counts each record flag by record type. The same flag number means different things in different types, so names are
per type, and a flag whose meaning isn't known is shown as its number.

    sf-mod-check flags <plugin or archive>... [--record <EditorID or FormKey>] [--type <SIG>] [--max <n>]
                       [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]

Only the masters' headers are read, and a master that isn't found or can't be read is named. Exit 0 = every plugin was read, 1 = no
plugin has the record asked for, 2 = it couldn't run, or not everything could be read.

    sf-mod-check flags MyMod.esm --record MyQuest

From a made-up plugin (shortened):

    marks.esm
      type: light
      header flags: 0x00000101: Master, Light
      form version: 582; header version: 0.96
      masters: 3
        ...
      record count in the header: 15; in the file: 8 records and 7 groups (15 together)
      ...
      record QUST 000803:marks.esm SFM_Quest: flags 0x00004000: Partial Form; form version 582
      deleted records: 1 (KYWD 1)
        DELETED  KYWD 000800:marks.esm SFM_Keyword
      partial forms: 1 (QUST 1)
        PARTIAL FORM  QUST 000803:marks.esm SFM_Quest
      ...
      flags by record type:
        KYWD  1 record, 1 with a flag
          0x00000020          1  Deleted
        MISC  1 record, 1 with a flag
          0x00004000          1  (meaning not known)
        ...
    RESULT: 1 plugin, 8 records, 3 with a flag, 1 deleted, 1 partial form, 1 copy of the record

What it can't do:

- It names a flag only when Mutagen and xEdit agree on it, or a survey of the official plugins backs it. Otherwise it
  shows the number.
- A placed object's (REFR) flags other than Persistent and Initially Disabled depend on its base object, so they are
  shown as numbers.
- It counts flags and lists records only for deleted records, partial forms and the record asked for. It doesn't say
  what a flag does in the game.

## Words that must not appear: `sf-mod-check forbidden-text` (since 0.36.1)

`forbidden-text` looks for words that must not appear in a release or a project folder, such as a mod's old name after
a rename. It searches file and folder names, text files, every field of every plugin record, string files, compiled
scripts, and the files inside BA2s and archives. A hit fails the check, so it can gate a release.

    sf-mod-check forbidden-text <zip | 7z | rar | folder | plugin | ba2 | file> --words <file> [--allow <file>]
                                [--whole-word] [--match-case] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]

`--words` holds one word or phrase per line (`#` starts a comment). `--allow` holds hits to keep quiet: a phrase, or
`<file pattern> | <phrase>`. `--log` can't be inside the folder being searched.

| RESULT | Exit | Meaning |
|---|---|---|
| `OK` | 0 | none of the words was found |
| `FAIL` | 1 | a word was found |
| `NOT ALL SEARCHED` | 2 | no word was found, but something couldn't be searched (a damaged file, a PDF or a link, for example) |
| `CANNOT CHECK` | 2 | it couldn't run |

    sf-mod-check forbidden-text NewCove-1.0.zip --words old-names.txt --allow allow.txt

From a made-up zip:

    1 hit:
      New.esm: MISC 01000800, FULL (name): "OldCove" in "OldCove Key"
    Searched for 1 word in 3 file and folder names, 1 text file, 1 plugin, 0 compiled scripts, 0 string files and 1 archive.
    RESULT: FAIL (1 hit in 1 file or folder, 2 hidden by the allow list)

What it can't do:

- A file that holds no plain text and is none of the kinds above is searched by name only: sounds, meshes, textures and
  programs, and also a menu (`.swf`) or a material database (`.cdb`), which can hold words. The result can still be `OK`,
  and the RESULT line then gives their number.
- The name of the folder you give isn't searched, only what is in it. A zip's own name is.
- PDFs, office documents, and archives or plugins under another name aren't opened. They make the result "not all
  searched", and the allow list can't quiet that.
- A very short word can match random bytes in a plugin's binary fields. Use a longer word, or `--whole-word`.
- FormIDs are shown as the plugin stores them.
- A plugin given alone brings its `<name> - *.ba2` files and string files beside it, not loose scripts.
- Links and `.git` folders aren't searched. A link, or a `.git` folder inside an archive, makes the result "not all
  searched"; one in a folder on disk is listed under "Left out on purpose". An empty folder's name in a
  7z or rar isn't searched.
- An accented letter stored as a letter plus a combining accent doesn't match the one-character form.
- Text files over 64 MB are listed as not searched.

## The commands as a list: `sf-mod-check commands` (since 0.36.0)

    sf-mod-check commands [--json]

It reads no game file and changes nothing. Without `--json` it prints one line for each command, then
`RESULT: LISTED 34 commands (...)`. With `--json` it prints one JSON object and nothing else: every command with its
arguments, options and exit codes, in the PMT command list v1 format
([what each field means](https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.html)), for a program
that builds menus and forms. The same list is what each command reads its options from, so the list and the tool
can't drift apart. Exit 0 = listed, 2 = bad arguments (`RESULT: CANNOT LIST`).

## What it checks

Each finding names its check in brackets.

- **structure**: the raw file layout: groups where the official masters put them, sizes that add up, and compressed
  records that really are zlib data of the stored size.
- **header**: the file header (TES4). HEDR is there and 12 bytes; not both the Light and the Medium flag; an .esm
  without the Master flag (WARNING); masters missing, listed twice, or the plugin listing itself (ERROR); masters that form a loop (two plugins
  that list each other, a master that lists itself, or a longer ring), named in one ERROR (since 0.29.0); a master
  listed before its own master (WARNING); a Next Object ID lower than the IDs in use (WARNING; the Creation Kit's
  800/0 placeholder is fine).
- **ids**: FormIDs. The plugin's own IDs past the light (FFF) or medium (FFFF) range, and duplicate records (ERROR).
  A record whose master index is past the end of the master list is one WARNING for the plugin: sf-mod-check reads
  such a record as the plugin's own, as xEdit (which calls it a HITME) and Mutagen do, and says that how the game
  reads it is not proven. `summary` counts such records as new and gives the same WARNING (`pastMasterList` in its
  JSON).
- **read**: records Mutagen can't read. Two layouts the Creation Kit never writes are read anyway (0.29.0), with one
  WARNING each that names the records and says the game's handling is not proven: a `BGSStoredTraversals_Component`
  with no `STRD` field after it (read as an empty list, which the Creation Kit writes as an 8-byte `STRD`), and
  interior cells placed straight in the CELL group instead of in a block group (read as if they were in one). The
  file itself is not changed. `summary` gives the same WARNING lines and `triage` a LOOK line. Since 0.35.0 any other
  record Mutagen can't read (a field out of place in an armor, an empty component name, a scene field) is left out of
  the read as well, and one `read` WARNING names up to 10 of them (the log lists all), so `check` finishes and checks
  the rest of the plugin. A localized plugin read from a repaired copy keeps its text. Since 0.36.0 `check` also reads
  every field once, and one more `read` WARNING names up to 10 records with a field that stops Mutagen. Those records
  are checked like any other, apart from the named fields.
  - **Components Mutagen doesn't know** (0.38.0). A record whose component has a name Mutagen has no class for is read
    without that component; before, the whole record was left out. The plugin file isn't changed. The mark
    `BGSCustomShipForm`, which some ship records (GBFM) have, holds no fields and is a `read` NOTE. Any other such
    component is a `read` WARNING that names it, and the component itself isn't checked. Load-order commands count
    a record with such another component as not read in full, `text --lint` then says that not all was checked,
    `text --export` names the text fields in it as not exported, `find --stage-checks` lists it as not checked, and
    `triage` doesn't look for unused masters in that plugin. `find` names each unknown component, the mark too, on the
    record it shows (`not read:`; `--json`: `componentsNotRead`). `conflict` doesn't compare these components: when a
    later mod doesn't have one as an earlier mod does, it says so under "Tool limits hit".
    On a plugin with such a record, `check`, `release`, `triage`, `find`, `cell`, `lines`, `scenes`, `text`,
    `voice-lines`, `diff`, `gap`, `flags`, `summary`, `overrides`, `forbidden-text` and `conflict` run. `diff --raw`
    compares such a record without mapping its links, and says so. `edit --rename-editorids`, `--set-text`,
    `--import-text`, `--fix-lists`, `--set-light`, `--set-medium`, `--rebuild-onam`, `--persistent`, `--remove`, `--set`,
    `--add-to` and `--remove-from` write it with every component byte for byte. Since 0.40.0 `copy` and `edit
    --as-overrides` do too; before, they stopped on such a plugin. `edit --redirect` changes the links whose place in such a
    record is sure. A number there that may be a link to the old record stays, with a WARNING that names it, and the run
    stops when nothing else would change. `clean` cleans the rest, leaves such a record that is an ITM, keeps
    every master, and says so. When the master's version of a placed reference that the mod deleted has such a
    component, the diff proof fails and `clean` writes nothing for that plugin.
    These still stop with nothing written: `edit --restore-names` and `--drop-master`, and `edit --change-id`,
    `--clear-medium`, `--clear-light`, `--renumber`, `--compact`,
    `--add-master` and `--sort-masters` when they would have to change a number in such a record that may be a link and
    can't be placed. `copy` leaves a record out for that reason, and names it. `edit --as-overrides` stops then, and so
    does `copy --into` when the record is in the plugin copied into. `patch` doesn't build such a record when an override has the component
    (`fields BFCB, BFCE from <plugin> can't be written`).
- **links**: every link points to a record that exists in the plugin or its masters, of a type that field can hold.
  The types a field can hold are the ones Mutagen lists for that kind of link, and the ones the official masters use in
  that same field (`data\link-types-seen.txt`). Any other type is an ERROR that names the field: a recipe that makes a
  quest, or a recipe whose required perk is a weapon. It is a WARNING ("This may be right") only where the field takes a
  group of types (an item, a placeable object), Mutagen's list for it is known to be incomplete, and the type is a
  likely one: the official masters never count ammo with the condition `GetItemCount`, but a mod may. Some odd types
  pass (Known limits).
  0.35.1 accepted a type that the official masters use in one field in every field of the same kind of link.
  Some fields may hold any record (as far as Mutagen says), such as a form
  list's entries, a script property or a condition's reference. Their links have no type to test, so the summary and
  RESULT lines count them (`12 links, 3 with no type to test`) and the log says how many.
  Up to 0.35.1 a link that may go to an object mod or to a placed trap wasn't tested either, and nothing said so.
  Since 0.44.0 this includes the three links of a placed actor (ACHR) to its pack-in, GNAM, HNAM, and JNAM. Until
  0.43.0 `check` didn't look at them, so a plugin that was OK can now FAIL. Only whether the record exists is checked
  for these three, not its type and not whether it is deleted.
  A link to a deleted record is a WARNING; an override of a record no master has is a WARNING ("injected"); an
  override that changes the record's type is an ERROR (the game keeps whichever record loads first and silently drops
  the other), except an armor record on an armor addon's FormID or the other way round, a WARNING (the game lets
  those two replace each other, but it is usually a wrong FormID). Records the game's engine creates itself (such as PlayerRef) count as existing.
  The FormIDs that a perk activity's text holds aren't read by this rule (`find --refs` reads them).
- **conditions**: a condition whose form parameter is empty where the official masters always fill it for that
  function (WARNING: the condition tests nothing), and a condition whose function number sf-mod-check doesn't know
  (WARNING).
  - Known functions: those in Mutagen's list (607 functions) or used by the official masters (they use one number
    Mutagen lacks, 966, so the list is learned from them too). Since 0.29.0 also 961 (GetGamePlayOptionCurrentValue),
    965 (IsInVehicle) and 966 (AreVehiclesUnlocked), named by xEdit's public Starfield definitions, which mods use and
    Mutagen lacks. A function added by a game update newer than this tool would also be flagged.
  - Aliases (0.10.0): a condition in a quest, a dialogue response or a package that names an alias number its quest
    doesn't have (WARNING: the condition is never true). The quest is the quest itself, the response's topic quest or
    the package's owner quest. Both alias uses are read: a condition that runs on an alias, and a function such as
    GetIsAliasRef whose parameter is an alias.
  - The official masters have 229 such alias conditions (mostly in radiant dialogue), so a use an official version
    of the same record already has isn't flagged.
  - Since 0.10.0 the conditions inside a package's target data (the creature `CCT_*` packages) are checked too.
- **trees** (0.10.0): an override of an official Story Manager node (SMBN, SMQN, SMEN) or Planet Content Manager node
  (PCMT, PCBN, PCCN), one WARNING each. These trees decide which quests and events start and what content each planet
  gets. Every mod that edits the same official node conflicts with the others, so the conflict-free way is to add your
  own node to the tree rather than edit an official one. Bethesda's own plugins aren't flagged (the DLCs extend the
  base game's trees on purpose). `conflict` names these records the same way and gives the same advice.
- **ships** (0.10.0): a listing, plus one WARNING per added ship that lacks a required system.
  - The listing: for every ship base form the plugin adds or overrides, the log (`--verbose` or `--log`) gets one
    line with its modules by system (cockpit, reactor, grav drive, engine, fuel tank, landing gear, docker, landing
    bay, shield, weapons), its class (from the reactor's class keyword), its three weapon slots resolved to modules,
    and the required systems it lacks. The normal output gets one `SHIPS:` count line.
  - Required means what every standard official player ship has: cockpit, reactor, grav drive, engine, fuel tank,
    landing gear, docker and landing bay. A module's systems are read from its own data (its actor values, its
    weapon link, and the docking and landing markers in its exterior packin), never from its EditorID.
  - A ship with one module that covers three or more systems (like the Starborn ships) is listed as a one-piece hull
    and not checked.
  - The WARNING: each ship the plugin adds (not an override) that has a cockpit but lacks a required system gets one
    WARNING naming the missing systems. A ship's record doesn't say whether players fly it, and many official NPC
    ships lack landing gear or a landing bay on purpose, so the warning says a ship only NPCs fly can ignore it.
    Bethesda's own plugins aren't flagged.
  - A missing shield and the weapon slots are listed only, because many official player ships have a weapon slot
    that points at a non-weapon part.
- **quest stages** (0.19.0, rules `quest-stage-unset` and `quest-stage-missing`, WARNINGs): for each quest the plugin
  adds (not an override), every stage must be set by something in the plugin: the quest's start stage (Run On Start),
  a dialogue response's, scene's or scene phase's "set parent quest stage" value, or a `SetStage` or `SetStageNoWait`
  call in a script the plugin attaches. A stage nothing sets gets one WARNING per quest that lists those stages, since
  what they do never happens. A script call that sets a stage the quest doesn't have is a WARNING too (the call does
  nothing).
  - Scripts are read from the same places as the assets check: loose files, then the plugin's own archives, then its
    masters' archives (where the game's own scripts are). A call counts when its quest is the script's own quest
    (`self` in a quest script, or `GetOwningQuest()` in a dialogue, scene, package or alias script) or a quest
    property the record sets, and its stage number is a constant, an int property the record sets, the property's
    default, or a helper function's parameter that every call in the script passes as a constant.
  - Since 0.43.0 a call also counts when a script calls a global function of a script that sets the stage on a quest
    and number it was given. Many of the game's default scripts set the stage of their `StageToSet` property this way.
    At most 16 global functions are followed, each called by the one before. Past that, a NOTE says that the stages that
    nothing sets weren't checked.
  - To keep false alarms down: a quest with a call whose stage number is worked out while the game runs gets one NOTE
    instead; a stage whose number a call with an unknown quest uses counts as set; and when an attached script can't
    be found or read, the unset rule becomes one NOTE for the plugin. A property's default value never raises
    `quest-stage-missing`, since defaults are often placeholders such as 0, and a negative stage number (a "none"
    placeholder such as -1) is ignored. In a quest's stage fragment script, only the fragments of stages the quest
    has are read: a fragment left over from a deleted stage never runs.
  - Stages that another mod's scripts or the game's engine set can't be seen, so read each WARNING as "check this".
    Bethesda's own plugins aren't checked, and `--no-assets` skips this check too. `--verbose` lists each quest, each
    setter found and each call left unresolved.
- **quest stage fragments** (0.36.0, rule `quest-fragment-cast`): a quest's stage fragments reach the quest's script
  by casting the quest to it. When the quest doesn't carry that script (or a child of it), the cast gives None and the
  calls through it fail: an ERROR, or a WARNING when the fragment tests the cast first (or the quest, with `is`) or
  never calls through it (it may still pass the cast to a function), and a NOTE naming the quests whose scripts
  couldn't be found or read. It reads the compiled scripts from the same places as the assets check, so `--no-assets`
  skips it. `release` and `triage` run it too.
- **partial quests** (0.38.0, rule `partial-quest-property`): a WARNING for each partial copy of a quest that sets a
  script property to another value than the one that counts. It names the script, the property, the value and what the
  game has instead, for at most ten values, then the number of the others. `check` reads only the plugin and its masters,
  so with a whole load order `find` can name another value: that of a full copy in a plugin that isn't a master. What was tested in the game, and what wasn't, is under [Traps](#traps-wrong-answers-with-no-error). A partial quest that
  changes no script property gets none. For Bethesda's own plugins they go to the log only. `release` and `triage` run
  it too.
- **script properties** (0.37.0, rule `script-property`): the values a record gives its scripts' properties, compared
  with the compiled scripts and their parents. It covers attached scripts, fragment scripts and a quest's alias scripts.
  - ERROR: a value that doesn't fit the property's type, such as a global in a Keyword property, a quest alias the quest
    doesn't have, or a quest that doesn't carry the script the property asks for. The game writes "cannot be bound
    because ... is not the right type" to its Papyrus log and leaves the property empty. It is a WARNING when nothing in
    the script or its parents uses the property.
  - WARNING: a value for a property the script doesn't have ("the script no longer contains that property" in the game's
    log), and a `Mandatory` property with no value (only the Creation Kit warns about that one).
  - NOTE: the records whose scripts, or a parent of them, couldn't be found or read.
  - What the master's copy of an overridden record has too isn't reported. `--no-assets` skips the check, and `release`
    and `triage` run it. A plugin that was OK in 0.36.1 can now FAIL with exit code 1.
- **copied dialogue topics** (0.36.0): `topic-info-list` (ERROR) for a topic whose list of lines names lines that sit
  under another topic, and `topic-group-shared` (WARNING) for a group header that has lines of its own but still links
  a master's shared line. Both usually come from copying a topic and keeping the original's lists.
  These three rules mean that a plugin that was OK in 0.35.1 can now FAIL with exit code 1.
- **dialogue**: a response with Emotion 0, where the official masters use "none" or an emotion keyword (WARNING).
- **scenes**: the quest aliases a scene uses must exist in its quest. Actors, actions and dialogue targets that name a
  missing alias are ERRORs; alias conditions that do are WARNINGs; a scene with no quest is a WARNING because it can't
  run. A few dozen official scenes break this rule on purpose. sf-mod-check learns which ones from the official masters
  in your Data folder the first time it meets an official scene (about 3 seconds, once), and skips them.
- **perk effects the game skips** (0.40.0, rule `perk-tab-count`, WARNING): a perk effect of the kind "entry point"
  stores a number of condition tabs. The game has its own number for each entry point. It skips an effect whose number
  differs, so that part of the perk does nothing. We read this in Starfield.exe 1.16.244 and didn't test it in the
  game. `check` learns the numbers from the official plugins among your plugin's masters on each run.
  Example, on our own Astroneer Reloaded 1.3.3, which gets 20 of these warnings. Version 1.3.4 fixed the effects and
  gets none.

      sf-mod-check check AstroneerReloaded.esm
      WARNING [perk-tab-count] ResearchCargoBuff [PERK:0008CF:AstroneerReloaded.esm]: rank 1, effect 1 (entry point 170, ModShipCargoMax) stores a condition tab count of 0, where the game has 2 for this entry point (12 official effects), so the game skips the effect.

- **scenes that stop their quest** (0.40.0, rule `scene-stops-quest`, WARNING): a scene has the flag "Stop quest on
  end" (FNAM 0x2) and its quest has more than one scene. The quest stops when that scene ends. A case that your
  plugin's masters already have isn't reported.
  None of our released mods has the flag, so this example is a small test plugin, called MyMod here. It has one quest and two
  plain scenes. Built with BuildKit 0.12.0 it gets 2 warnings, and built with BuildKit 0.12.1 it gets none.

      sf-mod-check check MyMod.esm
      WARNING [scene-stops-quest] MyMod_Scene1 [SCEN:000801:MyMod.esm] has the flag "Stop quest on end" (FNAM 0x2), and its quest MyMod_Quest [QUST:000800:MyMod.esm] has 2 scenes: the quest stops when this scene ends.

- **leveled lists that contain themselves** (0.40.0, rule `leveled-list-loop`, WARNING): a leveled list has itself
  among its entries, straight away or through other lists. All five kinds are checked: items (LVLI), NPCs (LVLN), base
  forms (LVLB), pack-ins (LVLP), and space cells (LVSC). The game may go round such a list again, without
  end when the list gives all its entries or has no other entry. What the game really does hasn't been tested.
  One released mod has such a list, whose second entry is the list itself. We also searched the 9,157 leveled lists of
  the 176 plugins in one Data folder, which held the game's own files and mods, and none contains itself. So the
  example below is a copy of AstridCrew.esm from our Astrid Reloaded 1.0.0 with one entry changed to point at its own
  list. The released mod has no such entry.

      sf-mod-check check AstridCrew.esm
      WARNING [leveled-list-loop] COM_Crew_GiveItemList_Assassination [LVLI:000CF9:AstridCrew.esm] contains itself: entry 1 is the list itself.

- **official plugins:** for Bethesda's own plugins, what these three rules find goes to the `--log` file only.
- **dialogue groups** (0.43.0, rule `line-group`, ERROR): a dialogue line can name a dialogue group, which is another
  line. This rule reports a line whose group is in another topic. In the game's own plugins a line and its group always
  have the same topic. What the game does with such a line hasn't been tested. A group that doesn't exist is a `links`
  ERROR instead.
  Example, on our own Astrid Reloaded 1.0.0, which gets 5 of these errors. This is the first one.

      sf-mod-check check AstridCrew.esm
      ERROR [line-group] (no EditorID) [INFO:000B9D:AstridCrew.esm] in topic (no EditorID) [DIAL:0008AB:AstridCrew.esm]: its dialogue group 000BAD:AstridCrew.esm belongs to another topic (0008AA:AstridCrew.esm). In the game's own plugins a line and its group always have the same topic.

- **values that undo an official update** (0.43.0, rule `undoes-official`, WARNING): your plugin overrides a record of
  the game, and a later official plugin changed a field of that record. Your copy still has the value from before, so
  the update's change is gone while your mod is active. The warning names the field and the update. For
  components it shows their names and not their values. Official plugins
  that aren't your masters are compared too when they are in the Data folder, and a NOTE names the ones that aren't
  there. The rule leaves out a cell's traversal data, a location's own lists, the layer of a placed object, EditorIDs,
  and other fields that `conflict` calls harmless. An example, for a light of the game:

      WARNING [undoes-official] LGT_Interior_Omni_NS_Neutral_50k [LIGH:1603B0:Starfield.esm] puts back a value that a later plugin of the game changed: FlickerEffect is Pulse here, and None in SFBGS00D.esm (Free Lanes update).

- **events a script keeps** (0.43.0, rule `listens-after-end`, WARNING): a script registers for another object's
  event, and its handler does nothing once a variable of the script is empty. Another function empties that variable,
  and nothing in the script or its parents takes the registration back. The game then keeps calling a script whose work
  is over. A script that only never unregisters isn't reported, because that is often right. A script isn't reported
  either when a function that doesn't register the event fills the variable too. That is a pause and not an end.
- **quests that wait for an empty alias** (0.43.0, rule `waits-for-alias`, WARNING): a quest that starts with the game
  has a required alias that is filled from an alias of another quest. That other alias is optional. When it is empty
  at the start of a game, the quest doesn't start. An alias that waits like this in a master's copy of the quest already
  is left out.
  Example, on our own Astroneer Reloaded 1.3.4.

      sf-mod-check check AstroneerReloaded.esm
      WARNING [waits-for-alias] Astroneer_TrafficManager [QUST:0008E2:AstroneerReloaded.esm] starts with the game, and its alias 0 (PlayerShip) has to be filled from alias 0 (PlayerShip) of SQ_PlayerShip [QUST:0174A2:Starfield.esm], which is optional: when that one is empty at the start of a game, the quest doesn't start, and nothing tries again.

- **quests that nothing completes** (0.43.0, rule `never-completed`, WARNING): a script asks whether a quest is
  completed, but no stage of that quest has the "Complete Quest" flag. No script that was read calls CompleteQuest on
  it either, so the answer is always no. A function that also asks for the quest's stage is left out. So is a question
  that the same script asks in a master's copy of the record.
  Example, on our own Companion Quest Completion Constellation 0.7.0.

      sf-mod-check check CompanionQuestCompletion-ConstellationAddon.esm
      WARNING [never-completed] script CQCN:RunQuestScript (CompanionPasses) asks whether MQ401 [QUST:1DC45E:Starfield.esm] is completed, but nothing completes that quest: none of its 19 stages has the flag "Complete Quest", and no script read calls CompleteQuest on it. So the answer is always no.

- **scenes without an ending** (0.43.0, rule `scene-no-ending`, WARNING): a script of your plugin sets a global to a
  value. A scene's last phases each ask for a value of that global, and none asks for this one. The scene then ends
  without telling its quest.

  With `--no-assets`, `check` reads no script, so it leaves out `listens-after-end`, `never-completed`, and
  `scene-no-ending`. `release` still runs them. For Bethesda's own plugins, what these six rules find goes to the
  `--log` file only.
- **navi**: the navmesh traversal entries in the navmesh info map (NAVI) point to navmeshes that exist and aren't
  deleted.
- **editorids**: an EditorID used by two or more new records, or a new record whose EditorID a master already uses
  (WARNINGs). Scripts, the console and tools find records by EditorID, so they find only one of them.
- **editorid-prefix**: 0.31.0, only with `--editorid-prefix <prefix>`: a record the plugin adds (not an override)
  whose EditorID doesn't start with the prefix (letter case counts), one ERROR each, so the Creation Kit's Object
  Window filter finds all of a mod's records. Records with no EditorID (placed references, dialogue lines) aren't in
  that window and are only counted. `--editorid-exceptions <file>` lists the EditorIDs that keep their names (records
  copied from another author's mod): one per line, a line ending in `*` covers every EditorID that starts with the
  rest, `#` starts a comment anywhere on a line, UTF-8 with or without a BOM. A line that matches no record the plugin
  adds is a WARNING. With several plugins, that is a line that no plugin used. The file is read only when you name it. A line before RESULT gives the counts. It is a check
  only: nothing is renamed.
  Example, made-up mod `Camp.esm` whose records should all start with `Cp_`, and `keep.txt` holding the line `Old_*`:

      sf-mod-check check Camp.esm --editorid-prefix Cp_ --editorid-exceptions keep.txt
      ERROR [editorid-prefix] Lantern_Misc [MISC:000803:Camp.esm]: new record whose EditorID doesn't start with Cp_: rename it, or list it in the exceptions file (keep.txt) if another author made it.
      editorid-prefix: 1 of 3 new records start with Cp_; 1 excepted (keep.txt), 1 to rename, 0 without an EditorID

- **itm**: an override identical to the master version it overrides ("identical to master", ITM), one WARNING each,
  and the count in the summary line. Fields are compared by value, so field order and unread padding don't count. A
  field Mutagen doesn't know, such as a spell's MDOB, or reads as empty (a REFL of more than 65,535 bytes) is compared
  as the plugin files store it (0.36.1), and so are traversal flags 1 and 2 (XTV2) and the light layer (XLLD), which
  Mutagen reads in part (0.37.0). A
  parent kept only because it holds the plugin's child records (a cell with placed references, a quest with dialogue)
  isn't reported, the same as xEdit's "Remove ITM". Bethesda's own plugins get the count only.
- **records**: deleted records, one WARNING per record type with the count and a few IDs. Bethesda's masters delete
  records too, so it's a WARNING, not an ERROR; the risk is another mod or the game still using a deleted record.
- **assets** (0.6.0): every script a record attaches (its scripts, and the fragment and alias scripts of quests,
  scenes, perks, topic infos and packages) must have its `.pex` under `scripts\` (ERROR: the script never runs), and
  every model path a record names must have its file under `meshes\` (WARNING).
  - **Materials and textures** (0.14.0, WARNING): the materials and textures a record names (a texture set's
    material, a perk icon file, a lens flare sprite and a few others), the materials each of the plugin's own `.nif`
    files names (since 0.29.0 only the material paths a shader property block uses, so an old path left in the
    `.nif`'s string table after a material was renamed isn't reported), and the textures and parent materials each of its own `.mat` files names. "Its own" means a loose
    file a record, `.nif` or `.mat` of the plugin names, or any `.nif` or `.mat` inside an archive named after the
    plugin. Other mods' and the game's files are looked up by name only, never opened. A material also counts when
    a material database holds it: any `.cdb` file in a loaded archive or loose under `materials\`. The game's
    (`materials\materialsbeta.cdb` in `Starfield - Materials.ba2`) holds all of the game's own materials, and DLC
    and mods can ship their own (`materials\creations\<plugin>\materialsbeta.cdb`). If no database can be read, one
    WARNING says how many materials couldn't be checked, and none of them is called missing. A `.nif` or `.mat` that can't be read is one WARNING
    naming the file. Textures are found in texture archives (`<plugin> - Textures.ba2`) as well.
  - **Sounds** (0.14.0, WARNING): each Wwise sound bank (`sound\soundbanks\*.bnk`) inside an archive named after the
    plugin is read, and every sound it streams rather than holds itself must be a `sound\soundbanks\<id>.wem` file
    in the places below. Sounds held inside the bank need no file. Loose banks in the Data folder aren't read by
    `check` or `conflict`, since every mod shares that folder (`release` reads the zip's loose banks). A bank that
    can't be read, or whose Wwise version isn't 140 (the version of every bank the game ships), is one WARNING
    naming the file. Voice files aren't checked here.
  - **Sound events** (0.23.0, WARNING, `check` and `conflict`): a record the plugin adds or overrides names a Wwise
    event by its GUID (a SoundReference's Start or Stop, or a WWED's Start or End, wherever it sits in the record).
    The GUID must be in the manifest of a loaded sound bank (`sound\soundbanks\<id>.json`, read from the INIs'
    archives, the plugins' archives and loose files, a later copy replacing an earlier one) and that bank must hold
    the event, else the sound is silent. A GUID the overridden record already names, or that any master's record
    names, is not reported. `check` lists at most 25 per plugin, then a count; an official plugin's own are counted
    in the log only. In `conflict` they join the missing-asset counts as `sound event`, and conflicts.json lists
    every one.
  - **Geometry** (0.15.0, WARNING): each of the plugin's own `.nif` files (as above) names the `.mesh` files that hold
    its shapes' geometry, and each must be a `geometries\...\<name>.mesh` file in the places below, else that part of
    the model doesn't show in the game. The game's own models give the name without the folder and extension
    (`<folder>\<file>`), and some mods give the whole path; both mean the same file. A shape whose geometry is stored
    inside the `.nif` names no file. A `.nif` whose shapes can't be read is one WARNING naming the file (its materials
    are still checked). Geometry that only other mods' or the game's `.nif` files name isn't checked.
  - **Face data** isn't checked here: `release` looks for it (rule `face-missing`, a NOTE), since some of the game's
    own NPCs have no baked face files either.
  - **Where a file can be:** a file counts when it is loose in the plugin's own folder, a `--masters-dir` folder or
    the Data folder, or inside an archive the game loads: `<plugin> - *.ba2` for the plugin and each of its masters (other languages' voice
    archives and Xbox and PlayStation archives left out), plus the archives `Starfield.ini` and `StarfieldCustom.ini` list. The plugin's own archives
    are looked for in its own folder first; a master's archives and the INIs' archives where the masters are
    (`--masters-dir`, then Data; with no `--masters-dir`, the plugin's own folder, then Data). When only an Xbox or
    PlayStation archive holds a missing file, the finding names that archive (since 0.36.1).
  - **How it reports:** each missing file is listed once, with up to 3 records that use it. An override isn't blamed
    for a missing file the master's version of the record already names (some vanilla records attach scripts the
    game doesn't ship; `--verbose` lists each one left out).
  - **A part ending in a dot or a space** (0.10.0, such as `meshes\armor.\helm.nif`): Windows trims such a part when
    it opens a loose file. The last part loses all its trailing dots and spaces; any other part loses one trailing
    dot, unless a dot comes before it. An archive looks the name up exactly. So when the trimmed path is a loose
    file, the finding is a WARNING that says the game may load it on Windows but not once the file is packed into a
    `.ba2` (a script too, not an ERROR). Otherwise the path is missing as usual, and the finding names the trimmed
    path.
  - **Not checked yet:** `.mesh` geometry that only another mod's or the game's `.nif` names, files the game finds by name (voice
  and lip files, which only `release` checks, rule `voice-missing`; face animation, `.af`/`.hkx` animations, LOD, Wwise sounds), a script's parent and imports, whether an SFSE
  plugin a native script needs is installed, and which copy of a file wins. Tested on Steam installs only.

## For Creation Kit and xEdit authors

You don't need a build script: drop a plugin on `sf-mod-check.exe` (see [Quick start](#quick-start-creation-kit-and-xedit-authors)),
or run `sf-mod-check check MyMod.esm --data <your Data folder>` from a prompt for Game Pass and other installs.

What each check's findings mean and how to fix them. These are the same lines sf-mod-check prints as HINT lines:

- **structure**: The file itself is damaged (or a tool wrote it wrongly). sf-mod-check can't repair a damaged file yet. Rebuild it from your Creation Kit project, a backup or your builder.
- **header**: A missing master: install it (sf-mod-check can't remove a master that isn't installed). A master that is installed and not used: `sf-mod-check edit <plugin> --out <new file> --drop-master <master>` removes it, and `sf-mod-check clean <plugin>` drops every unused one. Master order: `sf-mod-check edit <plugin> --out <new file> --sort-masters`. A next FormID that is too low: `sf-mod-check clean <plugin>` raises it. `edit --set-light` and `--set-medium` set the Light or Medium flag of a full plugin, `--clear-light` and `--clear-medium` take it off again, and `--set-esm` and `--clear-esm` set and clear the ESM flag. sf-mod-check can't take the Light or the Medium flag off a plugin that has both yet: in the Creation Kit, File > Convert Active File to... makes a small, medium or full master. It can't repair the other header faults yet.
- **ids**: Own FormIDs must fit the plugin type (light 000-FFF, medium 0000-FFFF). Records written medium-style in a full plugin: `sf-mod-check edit <plugin> --out <new file> --set-medium` sets the flag that goes with them, if it is meant to be a medium plugin. sf-mod-check can't fix an ID outside the range yet: edit --compact, --renumber, --change-id, --clear-light and --clear-medium refuse a plugin that has records outside its type's range already. In the Creation Kit, File > Compact Active File Form IDs for... fits a plugin into a small or medium master. It also can't give a record with a duplicate FormID another one yet, or a record whose master index is past the master list, which is read as the plugin's own.
- **read**: Mutagen (the library sf-mod-check reads plugins with) can't read this record or a part of it, so the game may not either. sf-mod-check can't repair it yet: make the record again in the Creation Kit, or ask the plugin's author. A component Mutagen doesn't know isn't a fault by itself: leave it in.
- **links**: A field points at a record that doesn't exist (often a missing master), is the wrong type or is deleted. `sf-mod-check edit <plugin> --out <new file> --fix-lists` takes each entry whose record doesn't exist out of form lists, leveled lists, containers and the items of NPCs, and makes it none in the properties of scripts. An entry in a list of keywords, a form list and a few more (see edit --help): `--type <type> --remove-from "<list>=<record>"`. A row of another list: `--type <type> --where "EditorID = <name>" --remove-row "<list>[<row>]"`, with the rows counted from 0. Any other link: `--type <type> --where "EditorID = <name>" --set "<field>=<record>"` names another record, and `--clear "<field>"` takes the link out (neither in a navmesh). For a link to a deleted record, or to one that doesn't exist (give its FormKey): `--redirect <old>=<new>` points the links to it at another record of the same type and reports the ones it leaves; it refuses a deleted navmesh or dialogue line, and a missing record when none of the links to it says which type it takes. sf-mod-check can't repair every broken link yet. 'Injected record': the plugin adds a record in a master's FormID range, fine only if you meant it. `--change-id <record>=<new ID>` gives it an ID of the plugin's own. Links to a record that another plugin added that way are broken without that plugin: `--unlink-injected <plugin>` takes out the ones in lists and optional fields. 'Overrides ..., which is a <type>': the record has a master record's FormID but another type. The game keeps whichever record loads first and silently drops the other (armor and armor addon may replace each other). sf-mod-check can't give it a FormID of its own yet; `sf-mod-check edit <plugin> --out <new file> --remove <record>` takes it out.
- **navi**: The navmesh info map (NAVI) points at a navmesh that doesn't exist, isn't a navmesh or is deleted. If the plugin deletes a navmesh that a master has, `sf-mod-check clean <plugin> --restore-navmesh` brings it back (don't, if the mod replaced it with its own navmesh: both would be in the cell). sf-mod-check can't repair the map or other navmesh data yet: in the Creation Kit, load the cell, finalize its navmeshes (NavMesh > Finalize Navmeshes > Loaded Area) and save.
- **conditions**: A condition leaves its form parameter empty, where the game's own uses of that function always fill it, uses a function number the game doesn't have, or names an alias its quest doesn't have. `sf-mod-check find <record> --full` shows the conditions, counted from 0. `sf-mod-check edit <plugin> --out <new file> --type <type> --where "EditorID = <name>" --set "Conditions[0].First=<record>"` fills parameter 1 (Second is parameter 2; where a parameter is an alias, give the alias's number), `--set "Conditions[0].Third=<alias>"` names the alias that the condition runs on, `--set "Conditions[0].Function=<function>"` gives another function, and `--remove-row "Conditions[0]"` takes the condition out. CK: open the record's condition list, edit the condition and pick the form, a real function or one of the quest's aliases (or remove the condition).
- **dialogue**: A dialogue response has an empty Emotion. `sf-mod-check edit <plugin> --out <new file> --type INFO --where "FormKey = <line>" --set "Responses[0].Emotion=AnimFaceArchetypeNeutral"` sets it. The finding counts the responses from 1 and edit counts them from 0, so response 1 is Responses[0]. CK: open the topic info, edit the response and set its Emotion Type (Neutral is fine).
- **scenes**: A scene uses a quest alias its quest doesn't have, or has no quest. `sf-mod-check find <record> --full` shows the alias numbers of the scene and of its quest, and the rows of its lists, counted from 0. `sf-mod-check edit <plugin> --out <new file> --type SCEN --where "EditorID = <scene>" --set "Actions[Index=<the finding's number>].AliasID=<number>"` changes the alias of an action, because the finding names an action by its Index and not by its row. `--set "Actors[0].ID=<number>"` changes the alias of an actor. sf-mod-check can't give a scene a quest yet. CK: open the scene's quest, check the Quest Aliases tab, then fix each scene actor, action and condition that names the alias (or set the scene's quest).
- **perk-tab-count**: Starfield compares the number of condition tabs a perk effect stores with its own number for that entry point, and skips the effect when they differ (read in Starfield.exe 1.16.244), so that part of the perk does nothing. If a program or script built the plugin, make it store the number the message names (PerkConditionTabCount in Mutagen). The count goes with the entry point: when the entry point is changed, set the count to the new one's. `sf-mod-check edit <plugin> --out <new file> --type PERK --where "EditorID = <perk>" --set "Ranks[0].Effects[0].PerkConditionTabCount=<number>"` sets it. The finding counts ranks and effects from 1 and edit counts them from 0, so this is rank 1, effect 1.
- **scene-stops-quest**: The scene stops its whole quest when it ends, and the quest has other scenes. That is right only when no other scene or stage of the quest is needed after this one, for example when the quest plays just one of its scenes. `sf-mod-check edit <plugin> --out <new file> --type SCEN --where "EditorID = <scene>" --remove-from "Flags=StopQuestWhenSceneEnds"` takes the flag out. CK: open the quest's Scenes tab, select the scene and clear 'Stop quest on end'. BuildKit 0.6.0 to 0.12.0 set this flag on every plain scene: build the plugin again with 0.12.1 or later.
- **leveled-list-loop**: A leveled list has itself among its entries, straight away or through the other lists the message names, so the game may go round the list again, without end when the list gives all its entries or has no other entry. What the game really does hasn't been tested. Take one of the entries the message names out of its list, or point it at the record you meant. `sf-mod-check edit <plugin> --out <new file> --type LVLI --where "EditorID = <list>" --remove-row "Entries[1]"` takes entry 2 out, and `--set "Entries[1].Reference=<record>"` points it at another record: the finding counts the entries from 1, and edit counts them from 0.
- **line-group**: A line's dialogue group is a line of the same topic in every plugin of the game. `sf-mod-check find <topic> --plugin <plugin> --full` lists the topic's lines (TopicInfoList); the finding names the topic. `sf-mod-check edit <plugin> --out <new file> --type INFO --where "FormKey = <line>" --set "DialogGroup=<group>"` gives the line the group that the topic's other lines have.
- **undoes-official**: If a finding says that a record puts a value back, the plugin's copy of that record still has an older value, so the update's change is gone while the mod is active. That is right only if you meant it. `sf-mod-check find <record> --plugin <the update> --versions` shows what the update changed. For a number, a choice or flags, `sf-mod-check edit <plugin> --out <new file> --type <type> --where "EditorID = <name>" --set "<field>=<the update's value>"` sets it. For anything else, make your change again on the newest copy of the record. If a finding says that texts were not compared, it isn't known whether one of them is an older one: put the string files where it says and run check again.
- **listens-after-end**: A registration stays until it is taken back, so the script is still called for each of these events when its work is over. Call the matching function, such as UnregisterForRemoteEvent or UnregisterForCustomEvent, in the function that empties the variable. sf-mod-check can't change a script.
- **waits-for-alias**: Make the alias optional: `sf-mod-check edit <plugin> --out <new file> --type QUST --where "EditorID = <quest>" --add-to "Aliases[ID=<the finding's alias number>].Flags=0x2"` (0x2 is Optional). The quest then starts with the alias empty, so its scripts have to test it for None and fill it later.
- **never-completed**: Ask for the stage that ends the quest instead, with GetStageDone. If the quest is your own, give its last stage the flag "Complete Quest" in the Creation Kit, or call CompleteQuest in its script.
- **scene-no-ending**: Set the global to a value that one of the scene's last phases asks for, or let the script do itself what the fragments of those phases do. `sf-mod-check find <scene> --plugin <plugin> --full` shows the phases and their conditions. sf-mod-check can't change a script.
- **quest-stage-unset**: A stage of a quest the plugin adds is never set: no start stage, dialogue response, scene or script SetStage call sets it, so its log entry and fragment never run. CK: open the quest's Quest Stages tab, then set the stage from a topic info's or scene's 'Set Parent Quest Stage' field or a script (SetStage), or tick the stage's Start Up Stage box. If another mod's script or the game's engine sets it, ignore this. A NOTE means a script's stage number or the script itself couldn't be read, so the stages weren't checked. A WARNING that says the check stopped is not about a stage: any error inside the check can cause it (for example a script that couldn't be read); run again with --verbose and report it.
- **quest-stage-missing**: A script sets a quest stage the quest doesn't have, so the call does nothing. CK: add the stage on the quest's Quest Stages tab, or fix the number in the script (or in the script property the record sets) and compile it again.
- **quest-fragment-cast**: A quest's stage fragment casts the quest to a script the quest doesn't have, so the cast gives None and the calls through it fail. This happens when a fragment script made for one quest is used on another. CK: open the quest's Scripts tab and add the script the fragment expects, or give the quest its own fragments that use the script it has, and compile them. A WARNING means the fragment tests the cast first or never calls through it. A NOTE names quests that weren't checked because a script couldn't be found or read.
- **script-property**: A record gives its script a value the script can't use, or leaves out one it needs. The compiled script (.pex) decides, so first make sure it is the current one. `sf-mod-check find <record> --full` shows the values. `sf-mod-check edit <plugin> --out <new file> --type <type> --where "EditorID = <name>" --set "VirtualMachineAdapter.Scripts[Name=<script>].Properties[Name=<property>].Object=<record>"` names another record, and `.Data=` in place of `.Object=` gives a number, a text, true or false. It can't make another kind of property from one. For a property that the finding calls "with no value" and `find` doesn't show, use these options in place of that `--set`: `--add-row "VirtualMachineAdapter.Scripts[Name=<script>].Properties=[<row>]" --set "VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Name=<property>" --set "VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Object=<record>"`. They copy the script's row <row>, counted from 0, so choose one that has the same kind of value (a record, an alias, a number, a text, or true or false). For an alias, <record> is its quest, and `--set "VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Alias=<alias number>"` goes with them, because the new property has the alias of the copied row until then. If there is no such row, use the CK. CK: open the record's script properties and fill the property again with the right kind of form (an alias must exist in the quest). An ERROR means the script uses a property that stays empty. A Mandatory property with no value is empty (None, 0 or False) in the game. A NOTE names records that weren't fully checked because a script couldn't be found or read.
- **partial-quest-property**: A partial copy of a quest (record flag 0x4000) sets a script property, and sf-mod-check counts that value as not used by the game: the script gets the value of the earlier full copy, or its own default. README (Traps, "Partial forms") says what of this was tested in the game. Set the value from a script, or ship a full copy of the quest (every field, without the partial form flag). A full copy also replaces what plugins loaded before it change in the quest.
- **topic-info-list**: A topic's list of lines names lines that sit under another topic. This happens when a tool or script copies a topic and keeps the original's list. Every topic in Starfield.esm lists only its own lines. If a tool wrote the plugin, make it write each topic's own list. `sf-mod-check edit <plugin> --out <new file> --type DIAL --where "FormKey = <topic>" --remove-row "TopicInfoList[0]"` takes a line out of the list, and `--add-row TopicInfoList --set "TopicInfoList[last]=<line>"` puts one in. `sf-mod-check find <topic> --full` shows the rows, counted from 0.
- **topic-group-shared**: The header of a dialogue group has lines of its own but still links a master's shared line, usually because it was copied from a header that plays another character's lines. The game may play those lines instead (not proven). `sf-mod-check edit <plugin> --out <new file> --type INFO --where "FormKey = <line>" --clear SharedDialog` takes that link out. Ignore this if you meant the group to use the shared line.
- **scene-phase-missing**: A dialogue line starts a scene at a part (phase) name the scene doesn't have (letter case aside), so the jump goes to the wrong place. `sf-mod-check edit <plugin> --out <new file> --type INFO --where "FormKey = <line>" --set "StartScenePhase=<phase>"` names another phase. CK: open the topic info and pick the scene's real phase in its Start Scene phase field, or rename the scene's phase to match.
- **scene-no-exit**: Every choice in this part of the scene leads back to the same choices, so the player can't leave the conversation. CK: give at least one choice's response a way out: the End Running Scene flag, a jump to another scene or a later phase, or no jump so the scene moves on.
- **stage-gate-unset**: A line or scene needs a quest stage done that nothing in the plugin sets, so it never plays. CK: set the stage from a topic info's or scene's 'Set Parent Quest Stage' field or a script (SetStage), or fix the condition's stage number. If another mod or the game sets it, ignore this. A NOTE means a script or a stage number couldn't be read, so it wasn't checked.
- **stage-set-unchecked**: The plugin sets a quest stage that no condition in the plugin checks. That is fine when a script, the stage's own fragment or its log entry is the point; otherwise add the GetStageDone condition you meant to the line or scene, or drop the stage set.
- **scene-topic-unused**: A topic of the Scene category has spoken lines, but no scene action or player choice uses it, so they never play. `sf-mod-check edit <plugin> --out <new file> --remove <topic> --with-children` deletes a topic the plugin adds, with its lines. CK: add the topic to a scene's Dialogue or Player Dialogue action. `edit --add-row "Actions=[0]"` copies an action of a scene, but a scene made that way hasn't been tried in the game.
- **editorids**: Give each new record its own Editor ID that no master uses either. `sf-mod-check edit <plugin> --out <new file> --type <type> --where "FormKey = <record>" --set "EditorID=<new name>"` renames one record, also one of two that share a name. `--rename-editorids <old>=<new>` renames many of the plugin's own records: every own Editor ID that holds the old text changes. CK: open the form and change its ID. This usually comes from duplicating a record or Copy as New Record.
- **editorid-prefix**: Start every new record's Editor ID with the prefix (so the Object Window filter finds them all). `sf-mod-check edit <plugin> --out <new file> --rename-editorids =<prefix>` puts it in front of every own record's Editor ID that doesn't have it (scripts that use an old name need the new one). CK: open the form and change its ID. A record copied from another author's mod keeps its name: list it in the --editorid-exceptions file instead (Name* covers a whole prefix).
- **itm**: Identical to Master (ITM) records change nothing but can undo other mods' edits to the same record. `sf-mod-check clean <plugin>` removes them in a new copy (add --preview to see what it would do first). In the CK they come from opening a form and pressing OK without changes.
- **trees**: The plugin edits an official Story Manager or Planet Content Manager node. Every mod that edits the same node conflicts, and the last one loaded wins. CK: make your own node under the official branch. Once your own node does the job, `sf-mod-check edit <plugin> --out <new file> --remove <record>` takes the override out. Keep the edit only if you mean to.
- **ships**: A ship the plugin adds has a cockpit but lacks a system every official player ship has (cockpit, reactor, grav drive, engine, fuel tank, landing gear, docker, landing bay). sf-mod-check can't add a ship module yet. CK: open the ship in the Spaceship Editor, add a module for each missing system and run its flight check. A ship only NPCs fly (an enemy or a quest ship) can ignore this.
- **assets**: A missing script means the record's script never runs; a missing model shows as an empty or error mesh. Pack the file into the mod's own archive (<plugin name> - Main.ba2), install it as a loose file under Data, or fix the path in the record: `sf-mod-check edit <plugin> --out <new file> --type <type> --where "EditorID = <name>" --set "<field>=<path>"` sets the path, such as Model.File. `sf-mod-check find <record> --full` shows the names of the fields. In a list, name the row too, counted from 0: `VirtualMachineAdapter.Scripts[0].Name=<script>` names another script. sf-mod-check can't change a path in a .nif or .mat file yet. If the file comes from another mod, make that mod a master or a requirement. A folder or file name in the path that ends in a dot or a space works only as a loose file on Windows: remove the dot or space in the record. A missing material or texture makes a surface look wrong in the game: pack the .mat or .dds file with the mod (textures go in <plugin name> - Textures.ba2) or fix the path in the .nif or .mat that names it. A missing mesh means that part of the model doesn't show: pack the .mesh file (under geometries) with the mod, or export the model again with its geometry. A missing sound is silent in the game: pack the .wem file the sound bank streams (sound\soundbanks\<id>.wem) with the mod, or generate the bank again in Wwise. Run with --verbose to see which archives were read.
- **records**: Deleted records can crash the game when the game or another mod still uses them. `sf-mod-check clean <plugin>` undeletes and disables the placed references that the plugin deletes from a master, in a new copy; add --restore-deleted for a master's other deleted records and --restore-navmesh for its deleted navmeshes (not for one the mod replaced with its own navmesh, which is meant to stay deleted). `sf-mod-check edit <plugin> --out <new file> --remove <record>` takes one deleting override out. In the Creation Kit, tick Initially Disabled on a vanilla reference instead of deleting it.

Each finding names the record by its EditorID (where it has one) and `[TYPE:FormID:Plugin]`, where FormID is the
record's ID within the plugin that defines it, so you can find it with xEdit's FormID search or the Creation Kit's
filter.

## Memory, time and caches

- A typical mod takes about 4 seconds and under 1 GB of memory: memory follows the size of the plugin being checked,
  not of its masters.
- Checking Bethesda's own masters is possible but heavy: Starfield.esm itself (3.8 million records) takes about 4
  minutes and over 30 GB of memory. sf-mod-check prints a note on stderr before it starts on an official master or any
  plugin with more than 500,000 records.
- Caches live in `%LOCALAPPDATA%\sfmodcheck\` (on Linux `~/.local/share/sfmodcheck/`; the folder kept its name from
  before the rename, so caches built by older versions are used): `edid-cache\` (the masters'
  EditorIDs, about 7 MB for Starfield.esm), `scene-quirks\` (the learned official scene list, a few KB),
  `vanilla-index\` (triage's list of the file names in the game's own archives, about 13 MB), and `vanilla-psc\` (the
  game's script sources, only after `release --ck-sources`). The first two are
  keyed by the masters' names, sizes and modified times, and `vanilla-index\` by those of the game's archives, so a game
  update rebuilds them on the next run that needs them. Delete the
  folder to clear them, or see [`kept-files`](#what-sf-mod-check-keeps-on-your-disk-and-how-to-remove-it-sf-mod-check-kept-files-since-0400). Set the environment variable `SFMODCHECK_CACHE_DIR` to keep them somewhere else (for example
  next to the exe for a portable copy).

## Read plugins from a copy: `SFMODCHECK_MIRROR`

A mod manager such as Vortex can change mods while a long sf-mod-check run reads the Data folder: it may fail to rename a mod's plugin, or sf-mod-check may fail to open one. Since 0.33.0 you can avoid this. Set the environment variable `SFMODCHECK_MIRROR` to a folder, and sf-mod-check keeps a copy of the Data folder's plugins there, brings it up to date at the start of each run, and reads plugins from the copy. The Data folder is touched only for the quick copy at the start.

    setx SFMODCHECK_MIRROR "D:\Modding\DataMirror"

`setx` takes effect in new windows. To try it for one run in PowerShell:

    $env:SFMODCHECK_MIRROR = "D:\Modding\DataMirror"
    sf-mod-check conflict --data "C:\Games\Starfield\Data"

What the run prints on stderr (unless `--quiet`), and writes to the log:

    mirror D:\Modding\DataMirror\37586acd9e74: 2 copied, 1 removed, 159 unchanged (source C:\Games\Starfield\Data)

- **What is copied:** the plugins at the top of the Data folder (`.esm`, `.esp` and `.esl`). A plugin is copied again when its size or modified time differs, and a copy whose plugin is gone is deleted. Each Data folder gets its own subfolder of the mirror folder, named from a hash of its path, with a `source.txt` that says which folder it copies.
- **What stays live:** archives (`.ba2`), loose files, INIs and the text strings of localized plugins are still read from the Data folder, so a mod manager can change those while a run works.
- **The first run:** the base game and its DLC come to about 3.5 GB (161 plugins in one install), so the first run takes longer and prints progress when more than 200 MB is to be copied. Later runs copy only what changed.
- **The lock:** the copy has a lock file, so two runs don't copy at once. A second run waits up to 10 seconds, then reads the copy as it is, with a warning, if every plugin has a copy. If a plugin has none yet, it waits (a line every 30 seconds) for the first run, up to 15 minutes.
- **A plugin that can't be copied** (another program holds it open): sf-mod-check tries 3 times over about 5 seconds, then reads the older copy and warns, naming the plugin and the copy's date (`edit`, `clean`, `copy`, `localize`, and `version-patch` stop instead, see below). With no older copy, it warns and goes on without that plugin. `--quiet` hides progress and the summary, not these warnings.
- **The folder:** it must not be inside the Data folder, and must not hold it (`D:\Modding\DataMirror` is fine for a Data folder on C:, `C:\Games` is not for `C:\Games\Starfield\Data`). A folder that overlaps it, or one sf-mod-check can't create or write, stops the run with exit 2. A value that isn't a usable folder path stops the run with exit 2 and `RESULT: CANNOT CHECK (SFMODCHECK_MIRROR is not a usable folder path)`.
- **A plugin you name by hand** inside the Data folder, such as `sf-mod-check check C:\Games\Starfield\Data\MyMod.esm`, is read from its copy. If the copy couldn't be made (see the warning), the run stops and says so.
- **`edit` and `clean` need an up-to-date copy** (`edit` since 0.36.1, `clean` since 0.37.0): when the copy of the plugin is older than the plugin, they name the plugin, write nothing and end with exit 2: `RESULT: REFUSED` from `edit`, `RESULT: CANNOT CLEAN` from `clean`. When `clean` is given a folder or a load order, it refuses only the plugins with an older copy, lists them in its reports and goes on with the others. Close the program that has the plugin open and run the command again when the mod manager has finished. `copy`, `localize`, and `version-patch` also end with exit 2 and write nothing. A `recipe` line that runs `edit`, `copy`, or `clean` is refused the same way. The other commands read the older copy with the warning. A plugin outside the Data folder, such as one in your build folder, is never copied, so this doesn't affect it.
- **Not mirrored:** when you give no `--data` and Steam's usual folder has no game, sf-mod-check uses the plugin's own folder as the Data folder if it holds `Starfield.esm` (a Game Pass install, for example). That folder is read live. Give `--data` with the game's Data folder to read from the copy.
- **Turn it off:** `setx SFMODCHECK_MIRROR ""` in a new window (or clear the variable in the system settings), and `$env:SFMODCHECK_MIRROR = $null` for one PowerShell window. You can delete the mirror folder at any time; the next run copies again.

## What sf-mod-check keeps on your disk and how to remove it: `sf-mod-check kept-files` (since 0.40.0)

sf-mod-check keeps some folders between runs. `kept-files` lists them with their sizes and can remove them.

    sf-mod-check kept-files [--remove unused|all [--yes]] [--max <n>]

It looks for these folders:

- **Copies of Data folders' plugins.** You have them only when you set `SFMODCHECK_MIRROR`. They are in the folder it names
  and in the mirror folders of earlier runs.
- **Four caches.** They are `edid-cache`, `scene-quirks`, `vanilla-index`, and `vanilla-psc` in
  `%LOCALAPPDATA%\sfmodcheck\` (on Linux `~/.local/share/sfmodcheck/`). `SFMODCHECK_CACHE_DIR` moves them.
- **Temporary folders that stopped runs left.** A run removes its own when it ends. They count
  when the folder's own date is more than a day old. A change in a folder inside it doesn't renew that date.

sf-mod-check also writes `mirror-folders.txt` in the caches folder. It holds the paths of the mirror folders used so far,
so `kept-files` finds a copy after the variable was changed or cleared. It doesn't list the files you asked for, such
as a patch, a copy, a report, or a log. Don't save files of your own in the folders it lists. `--yes` removes a cache or
a temporary folder whole, with anything else in it, and a copy with every plugin file in it, one that you saved there too.

- **`sf-mod-check kept-files`** lists the folders, at most 20 of each kind, and counts all of them. It changes nothing.
- **`--remove unused`** shows the copies whose Data folder is gone and the leftover temporary folders. On Windows, a copy
  whose Data folder is on a drive that isn't connected doesn't count as gone. On Linux it does, and a later run makes the
  copy again.
- **`--remove all`** takes every folder it finds, to clear sf-mod-check off the PC. A later run makes again what it needs.
- **`--yes`** removes all that `--remove` counts, shown or not. Without `--yes` nothing is removed.
- **`--max <n>`** sets the most folders shown of each kind. The default is 20, and 0 shows all. The counts are always
  complete.

**`--yes` also deletes the folders that `--max` leaves out of the list.** You may see 20 folders and delete a thousand. The
preview's last line says how many folders would go, and `--max 0` shows them all. Read both before you add `--yes`.

With `--yes` it deletes each cache folder and temporary folder with everything in it. It deletes a copy of a Data
folder only when the copy holds nothing but plugins and sf-mod-check's own files. Run `kept-files --remove` when no other
sf-mod-check command is running. On Windows, a copy stays whole while another run updates it or has one of its files
open. With `--remove all --yes` it also deletes `mirror-folders.txt` when no copy is
left, and then the caches folder if it is empty. The mirror folder itself stays. Removing with `--yes` was tested on
made-up folders only.

Exit codes are 0 when done, 1 when something couldn't be removed, and 2 when it could not run. There is no `--json`.

**Example.** This list is from a PC that builds and tests the tool all day, so it has far more than a player's PC would.
Each `...` stands for the lines that name the folders:

    sf-mod-check kept-files
    Copies of Data folders' plugins (SFMODCHECK_MIRROR): 1131 folders, 10.42 GB
      ...
    Caches: 4 folders, 36.9 MB
      ...
    Temporary folders that stopped runs left: 78 folders, 1.30 GB
      ...
    105 folders, 1.30 GB of no use any more: sf-mod-check kept-files --remove unused
    RESULT: LISTED 1213 folders, 11.75 GB, 105 of no use any more (nothing was changed)

The preview of `sf-mod-check kept-files --remove unused` on that PC ends with these lines:

    To remove them: sf-mod-check kept-files --remove unused --yes
    RESULT: PREVIEW (105 folders, 1.30 GB would be removed; nothing was removed)

## Traps (wrong answers with no error)

- **A master changed kind** (full, medium or light) after the plugin was built: its FormIDs then point at other
  records. sf-mod-check sees this only when an ID lands past a master list or past the plugin's own range.
- **Partial forms** (record flag 0x4000) hold only some fields on purpose; the scenes check uses the last full version
  of a quest for that reason.
  - **A partial quest's script property values count as not used by the game** (0.38.0). sf-mod-check takes the properties
    of a script attached to the quest itself from the newest earlier copy that isn't partial. When that copy doesn't set
    a property, the script's own default stays. Everything else in the quest's script data, such as a script it adds,
    comes from the partial copy, as before. Up to 0.37.1 the partial copy's values counted too. Only what compares or
    shows one copy as it is stored still reads them: `diff`, `find --layout` and `--raw-diff`, and `check`'s
    `script-property` rule.
  - **What was tested in the game**, on 2026-12-25, with two builds of one mod that differed in one quest record only: both
    set one whole-number property of the quest's script to 2. No earlier copy of the quest sets that property, and the
    script's own default is 10. With a partial copy of the quest the script read 10, and with a full copy it read 2. So
    the partial copy's value was not used, and the script's default stayed. That is one quest, one property and one
    version of the game, at the start of a new game.
  - **What is reasoning from that test, not tested:** that the same goes for properties of other types, and that a
    property which an earlier full copy sets has that copy's value.
  - **Not tested:** a property that a partial copy leaves out (it counts as keeping the earlier value); the rest of a
    partial quest (stages, objectives, aliases, name, flags, which scripts it adds, and the properties of its fragment
    script and its aliases' scripts); partial cells and topics, and every other partial form. There the partial copy's
    value counts, as before.
  - **A 0 in a partial form counts** (since 0.44.0). `conflict`, `patch`, `find`, and `summary` take a 0, a false, an empty
    text, or an empty list that the form holds as a value that it sets, as `spec-check` already did. This is our
    assumption that the game reads each part of a partial form whole. Nobody has tried it in the game. The 109 official
    partial forms don't show it either. Apart from the scripts of quests, only two of them have zeros where the earlier
    copy has other values. Both are worldspaces, and the zeros are in the `OFST` and `CLSZ` lists that the Creation Kit
    makes. One part can hold several fields, such as an item's weight and value. A tool that writes a 0 that you didn't
    mean therefore gets that 0 into the patch.
  - **Which fields a partial form sets** (since 0.44.0). `find` prints a line for each partial copy, such as
    `the partial form in SFBGS003.esm (Trackers Alliance update) sets: Properties, ...`. With `--json` the list is
    `partialForms`. For a record with a lost change, `conflict` names them too, in the section "Partial forms of these
    records" of its reports and in `partialForms` in conflicts.json. The record's header flags are named too, as
    `MajorRecordFlagsRaw`, when one is set besides the flags for a partial form and for compressed data.
  - **Sometimes the file can't tell whether a partial form sets a field** (since 0.44.0). An example is a location's form
    with one of its two lists of properties. `find` then says `not known whether it sets`, `conflict` gives the
    copy the class `unclear` in conflicts.json, and `patch` leaves the record out and says why. Look at the record in the
    Creation Kit.
  - **Partial cells and topics:** `conflict`, `patch`, `find`, `summary` and `spec-check` merge a partial cell or topic like any
    other partial form. Whether the game reads such a copy isn't proven. If it doesn't, the game uses the earlier copy's
    values. A merged patch writes the record in full, so it could then switch a change on that the game was ignoring.
- **Mutagen's link-type lists are incomplete** for Starfield (0.54.4 and 0.55.0), so "wrong
  type" also accepts any type the official masters themselves use in the same field (`data\link-types-seen.txt`), their
  own odd values included: two official recipes make a placed reference, so a mod's recipe may too. A part that several
  record types share, such as a condition function's parameter, counts as one field wherever it sits. After a game
  update that list can be out of date until a new sf-mod-check release relearns it.
- **BlueprintShips files load last** (0.12.0): the game loads the official `BlueprintShips-*.esm` files after every
  plugin, whatever Plugins.txt says, oldest file first. A mod's edit of a ship that such a file also holds never
  reaches the game, and no patch can fix that. sf-mod-check 0.11.0 and earlier put those files before every mod and
  showed such a mod as the winner; `conflict` now lists the change as lost and `patch` leaves it out.
- **An add-on's masters:** without `--masters-dir`, an add-on is checked against the main plugin installed in Data,
  which may be an older build than the one you just made.

## Known gaps

- A form parameter flagged "use aliases" isn't checked as an alias number: in the official masters many of them hold
  values such as -2 that can't be alias numbers, so Mutagen's reading of that flag (tried on 0.54.4, not rechecked on
  0.55.0) isn't reliable enough for a rule. Conditions on other record types (perks, spells, condition forms) that name an alias aren't checked either,
  because those records have no quest of their own.
- In NAVI, only the traversal entries are read directly; edge, preferred and door links come through Mutagen and are
  checked as links.
- "Missing required field" is a listing, not a finding (0.10.0). The log (`--verbose` or `--log`) lists each record
  that lacks a field every official record of its type has (learned from the official masters into
  `data\required-fields-seen.txt`). It isn't a WARNING because many mods that work in the game lack fields the
  Creation Kit always writes (such as a dialogue topic's info count), so "every official record has it" doesn't show
  the game needs it.
- Face data is looked for only by `release` (rule `face-missing`, a NOTE), and only whether any of an NPC's five
  baked files is there, not whether it matches the face in the plugin. For an override that changes another plugin's
  NPC face, a NOTE says the baked face is stale when every face file found comes from outside the zips (the master's),
  but a face file the zip ships is taken as the new face without being compared. The file names follow
  the installed mods: a light plugin's files use the 12-bit local ID, and a medium plugin's textures the 16-bit one.
- `archive-name` runs only in `release`; `triage` has its own archive LOOKs (Files section). `file-name` runs in
  both (in `triage` as LOOKs, since 0.15.0). `archive-name` doesn't read INI settings
  outside the zip, so an archive that the user's own `StarfieldCustom.ini` lists still counts as not loading.
  The 200-character limit assumes Steam's usual install folder; a deeper one lowers it.
- Voice files matched to dialogue lines are checked only by `release` (since 0.18.0, rule `voice-missing`): not
  for lines another plugin adds or that an override changes, and a line whose speaker conditions name no voice type
  passes when any voice-type folder has its file. Player lines in other plugins' scenes aren't recognized as
  player lines. Not checked: whether a Wwise event's sound files exist beyond the bank's own streamed ones, music playlists,
  and what is inside loose files or BA2 archives beyond the material, texture and `.mesh` names in a mod's own `.nif` and
  `.mat` files and the streamed sounds in its own sound banks (the `assets` check looks up names; it doesn't read
  geometry, texture or sound data). The `.mesh` names are read from the `.nif` layout of the game's current
  version (Bethesda stream 172 and up); a shape of another layout is reported as unreadable, not as missing.
- LOD isn't checked: a `.nif` under `meshes\lod\` in a plugin's own archive is read for its materials only when a
  record names it. Generated LOD meshes name composite materials that no file or database holds.
- Sound banks are read only for Wwise bank version 140, the version of every bank in the game's own archives and of
  the mod banks tried. The tool reads each Sound object's source type, stream type and source ID; on the game's own
  banks every one of the 110,276 streamed sources had its `.wem` file (2026-11-23). A bank of another version gets a
  note instead of a guess.
- Materials are matched to the material databases by the 12-byte resource ID the game uses (a CRC32 of the
  folder and of the file name). The database is scanned for those IDs rather than parsed. On the game's own file
  this matched 935 of the 936 material paths it names in plain text and none of 3 made-up paths (2026-11-23).
- `check` checks one plugin against its masters (`undoes-official` also reads the other official plugins). Conflicts
  between mods are `sf-mod-check conflict`'s job.
- The `mutagen-gap` rule compares fields only. A quest's `Unknown` value in Mutagen isn't a field: it is the last 4
  bytes of the header of the quest's child group (its dialogue and scenes). Mutagen 0.54.4 wrote 0 there (not rechecked
  on 0.55.0) whatever the value was, so a Mutagen-built plugin that overrides a quest with dialogue has 0 there, and the rule doesn't
  report it. No effect in the game has been seen. `patch` writes no child group for a quest, so it doesn't carry the
  value either.
- An Xbox or PlayStation archive (a name that ends in `_xbox`, `_ps` or `_ps5`, such as `- Main_xbox.ba2`) doesn't count as
  loaded (since 0.36.1). This comes from the names the game's archives and the Creation Kit use; it is not proven by a
  run of the game. When an INI lists such an archive, `check`, `conflict` and `ba2 find` count it as loaded. `lines`, `triage`
  and `release`'s checks of the zip's own archives don't count it even then.
- `voice-format` counts a lip file in any of the plugin's archives, an Xbox or PlayStation archive included.
- Apart from those, a plugin's archives are every `<plugin> - *.ba2` (Mutagen's rule). That also takes archives with any
  suffix (`- Sounds.ba2`, which `release` warns about) and a longer plugin's archives (`Foo - Patch - Main.ba2` counts for `Foo.esm`
  when `Foo - Patch.esm` isn't active), so the archive count and the archives searched for assets can be a little
  wider than what the game opens.

## Known limits

Things found and left alone, because they need an unusual file or setup and no wrong answer has been seen in normal use.

- **`version-patch`: a quest that becomes a partial form.** sf-mod-check counts a partial quest's own script property values as not used by the game ([Traps](#traps-wrong-answers-with-no-error)). The old version's values then stay in the game, and the report doesn't name them.
- **`version-patch`: an old version without the master flag**, such as an `.esp` made for a test in the Creation Kit. Nobody has checked how the game loads the patch then.
- **`version-patch`: a light or medium plugin can store its own records in the full form**, such as `01000800`. Their numbers are others in the patch. A changed record that holds such a number in a field that can't be read for links is `LEFT OUT`.
- **`version-patch`: a new version with one more or one fewer master of its own type** (full, medium, or light). That changes the plugin's own numbers. If a record holds such a number in a field that can't be read for links, the run is refused.
- **An accept line goes by names, not by values.** When a mod's update loses the same field with another value, the
  line still accepts it. A group with checksums doesn't have this limit.
- **The advice about `patch` and accepted changes can warn too much.** It can stand when the only accepted change is one
  value that both plugins changed, where `patch` keeps the winner's value without a `--pick`. It can also stand for a
  record that `patch` leaves out whole, because it loses another field to a BlueprintShips file.
- **The conflict classes go by whole fields.** A list counts as one field, so two mods that each add an entry to the same
  leveled list clash.
- **The classes speak only of the fields that sf-mod-check compares.** `conflict` lists only records that a mod
  overrides. For a record that only Bethesda's plugins override, use `find --versions --json`.
- **`find --versions` and `conflict` can give one copy different classes.** This happens when the copy differs only in a
  part of the record that sf-mod-check can see in the file but can't read. It also happens with a component that
  sf-mod-check can't read, which only `conflict` compares. Compare the two outputs when a class matters.
- **A record with only one readable copy of two isn't listed in `records`.** The report still counts the other copy
  among the records it didn't compare.
- **A group line with `{` can still depend on its order.** When the winner stands above the loser in the group, the
  change counts and no line says why. Put the lines in load order.
- **No real mod's `.modgroups` file has been tried.** None was found among the installed mods. The files tried came from
  example plugins and from two older games.
- **Checksums in a group are strict for a `+` plugin too.** When such a plugin is there in another version, the whole
  group is left out.
- **A plugin whose name holds `=` can't be named in a choices file.**
- **The values in `patch-decisions.json` are text to read.** A quest's script properties are shown by their type only, so
  two values that differ only in a script property look the same there. `sameAsPatch` still tells them apart.
- **A list with the same entries in another order counts as another value.** `sameAsPatch` is then false.
- **A fix plan covers one plugin.** It names the plugin and the folders given to `check` by their full paths, unless they
  are in the plan's own folder. So does `recipe-sources.json`. A path inside your user folder shows your Windows account name, so
  look at both before you share them.
- **A plan with many lines runs for a long time.** Each line reads, writes, and proves the whole plugin. A model that
  many records share gets one line for each record.
- **On a big plugin with many broken links, `check --fix-plan` itself can take minutes.** It asks `edit` about each link.
- **A record that names a missing record both in a field and in a condition gets only the `--set` line at first.** The
  plan's last `check` still reports the link in the condition. A second plan, made from the new file, offers `--redirect`.
- **A full plugin whose own records are written light-style gets no step.** If it is meant to be a light plugin,
  `edit --set-light` sets the flag. `edit` refuses that when one of its own IDs is outside `000800` to `000FFF`.
- **A record that names a missing model twice can look fully fixed.** This happens when it names the model in a list too,
  and the plan doesn't name it as partly covered. Run the recipe and read what its `check` line finds.
- **An armor addon's model has no line in a plan.** `edit --set` takes it by its row, such as `WorldModel[0].File`, so
  you can change it yourself.
- **A step that `edit` refuses for another reason, such as a record that others still use, stops the recipe** with
  `edit`'s own message. Delete that line and run again.
- **`--remove` takes one line at a time.** The numbers after it change, so list again for the next one.
- **A plan saved in the game's folder holds the path of your Documents folder,** with your Windows account name.
- **A text that holds `<fill in` can't be put in a recipe,** because that is how a blank is found.
- **`--change-id`, `--clear-medium`, and `--clear-light` don't take a plugin's own IDs below `000800`.** The official medium
  plugins have such IDs, so `--clear-medium` refuses them. Some light plugins have them too.
- **`--change-id` doesn't repair a duplicate FormID or a number past the end of the master list.** It refuses both.
- **`--change-id` looks for an ID in use only in the plugin and its masters.** Other plugins of the load order aren't
  searched.
- **A record at the number of a master's record of another type can't get a new ID.** `edit --remove` takes it out.
- **`--change-id` doesn't look for broken links to the new ID.** A link to a record that doesn't exist then leads to your
  record, and `check` no longer reports it. Run `check` before the edit and repair what it names under `[links]`. After
  the edit, `find <new ID> --plugin <new file> --refs` lists everything that points at the record.
- **A record moved between IDs in a master's range can keep its old number in a field that sf-mod-check can't read as a
  link.** Nothing says so. `find <record> --plugin <new file> --layout` lists every field, so the old number shows
  there. For a record in the plugin's own range, such a number stops the edit.
- **A change of type changes what other plugins read.** A plugin that has the changed one as a master reads other records,
  as the `WARNING` of `--clear-light` says.
- **Nobody has tried a plugin without the master flag in the game.** This is why `--clear-esm` keeps the ONAM list.
- **Nobody has tried a record from nothing in the game.**
- **A new `MISC` has no model until you set one** (`--set Model.File=...`). All official ones have a model, so there is no
  empty value to copy. A `NOTE` says so.
- **The first button of a new message can't be added with `--add-row MenuButtons`.** To get a message with buttons, copy
  one that has them with `copy --as-new`.
- **The record flags of a new record are 0.** `--add-to "MajorRecordFlagsRaw=<flag>"` sets one, as on any record.
- **`--new-record` doesn't go in one run with `--clear-light`, `--add-master`, `--compact`, `--renumber`, or `--remove`.**
  Use two runs. The message gives the order.
- **`flags` shows a letter such as an e with two dots wrongly** in an author or a description that is stored in
  Windows-1252.
- **`--set-medium` leaves the plugin's own FormIDs in the full form.** The medium plugins that the Creation Kit made write
  them in the medium form, apart from one official plugin, so both forms are in use.
- **`--clear-medium` doesn't take a plugin that has medium masters and lines whose voice file number is in the medium
  form.** `--clear-light` does the same with light masters and the light form.
- **None of the edits added in 0.41.0 was tried in the game.** Their proofs are on the files.
- **The limits of `--set`, `--set-raw`, and packed data (0.42.0) are listed with them.** See [What stays refused](#what-stays-refused-known-limits).
- **`localize` makes loose string files.** It doesn't put them into an archive.
- **A compressed record comes back packed anew after a round trip.** Its contents are the same, but the plugin isn't the
  same file byte for byte.
- **A text that the string files hold but no field uses isn't kept** when a language's files are written again.
- **An empty text of a language stays empty.** An import doesn't put the original there, `--into-plugin` writes an empty
  text, and the report doesn't count them.
- **A few texts can be read two ways.** A German sharp s before a no-break space, stored in Windows-1252, is also one
  valid UTF-8 letter. Such a text goes into a plugin and into English files unchanged. `text` lists it with the other
  letter, and the files of other languages that `localize` writes from such a plugin get the other letter too. The
  official German files have 10 such texts, so this can happen after `--into-plugin --language de`.
- **`copy` and `edit` can't write string files.** Run `localize --into-plugin` first, then edit, then run `localize`
  again.
- **`text` without `--export` lists a localized plugin's texts in English only.**
- **A confirmed BA2 Limit Fix holds only for a start through SFSE.** The log shows the last such start. A later start without SFSE leaves the fix unloaded and the log in place.
- **BA2 Limit Fix can seem to need an update just after a game update.** Until the game is started through SFSE, the fix's last log names the older version. `conflict` then keeps the warning High and asks for an update, even when the installed fix already supports the new version. One start through SFSE corrects this.
- **BA2 Limit Fix can't be confirmed without the game's version.** `conflict` reads it from Starfield.exe beside the Data folder. Where it can't, as on Linux, the fix is never confirmed. For Linux this comes from reading the code and wasn't run.
- **Some folders are counted but not searched for BA2 Limit Fix.** Folders given with `--extra-data` or `--candidate` can add archives to the count. A DLL of the fix inside them isn't found.
- **A fault that BA2 Limit Fix reports about itself can be missed.** Apart from "BA2 limit extension was not installed", a log that reports a fault isn't told apart from a good one.
- **The log of BA2 Limit Fix is looked for under one account.** It is the account that runs sf-mod-check.
- **The DLL of BA2 Limit Fix is found by its name.** Its version isn't read.
- **Some perk effects aren't judged.** `perk-tab-count` skips an entry point that no official plugin among the masters uses, or that they use with more than one count. A plugin without an official master has none of its perks judged.
- **`scene-stops-quest` reports only the plugin's own scenes.** A master's scene may already stop a quest. When your plugin adds another scene to that quest, nothing is said.
- **A quest may stop with each of its scenes on purpose.** One quest of Terran Armada (SFBGS050.esm) has the flag on all three of its scenes. A mod that does the same gets the warning and can ignore it.
- **What the game does with a leveled list that contains itself is unknown.** It hasn't been tested.
- **A loop of leveled lists can go unreported at first.** This happens when another loop goes through the same lists. Fix the reported one and run `check` again to find it.
- **sf-mod-check doesn't choose the repair for what these three rules find.** Since 0.42.0, `edit --set` can change a perk's tab count, a scene, and the parts of a leveled list's entries. You choose the new value.
- On Linux, a localized master that has a component Mutagen doesn't know, and whose file or Strings folder is spelled in other letter case, is read without its text.
- **By design:** `ba2 find` marks the loose file as the winner, with a note when the INI files it read don't set `bInvalidateOlderFiles=1` and `sResourceDataDirsFinal=`. It will let the INI pick the winner only if an in-game test with those settings unset shows the archived copy winning.
- A sound-bank manifest that lists two banks makes events of the second bank read as misses. Wwise writes one manifest per bank, so only a hand-made manifest does this.
- A mod-archive input folder that is fully left out stays in the internal override and asset folder lists. No wrong output has been seen.
- In `ba2 find`, a link loop inside a linked folder can list a name twice, and a glob with about ten `*` can hit the 2-second regex limit and end with CANNOT CHECK. A junction folder might be dropped by a glob on a PC without the tool's redirection guard; this is unproven.
- `ba2 extract --force` over an existing file deletes that file when the new entry fails to unpack, and two entry names that differ only in case go to one file. Archives written by the Creation Kit or Archive2 don't hold such pairs.
- `ba2 extract` was checked on textures from PC archives. A console archive's textures (`_xbox.ba2`, `_ps.ba2`) may be stored in the console's own layout, which `extract` doesn't convert, so such a `.dds` can look scrambled.
- A partial form with no header flags counts as keeping the earlier copy's flags. All 109 official partial forms have the earlier copy's flags, so they don't show what the game does.
- A part of a partial form that the program's library doesn't know isn't named among the fields that the form sets. `patch` names it and doesn't build the record.
- No record made by `edit --make-partial` has been tried in the game.
- When a partial form holds only part of a field (a model's light layer without its mesh), `conflict`, `find --versions`, `find --where`, `find --fields` and `summary` read the missing parts as empty or 0. `patch` doesn't build such a record, and `find` names the parts. When the partial form holds a later part without the one that opens the field (a worldspace's parent flags without the parent), Mutagen doesn't read it. `patch` doesn't build such a record and says why. For a worldspace's parent, `spec-check` says NOT CHECKED, and since 0.44.0 `find` says `not known whether it sets: Parent` and `conflict` gives the copy the class `unclear`. `summary`, `find --where` and `find --fields` take the field as left out, and nothing says so. For the parts of a quest's stages, objectives and aliases, only `patch` says something. A partial form that holds a list is read as holding the whole list, and each entry whole (a destruction stage without its model, for example). None of the 143 partial records in 172 plugins checked on 2026-12-22 holds part of a field.
- When Mutagen can't read an exterior cell, or a worldspace's persistent cell, sf-mod-check leaves that cell out and names it, as it does an interior one (0.36.1). `check` then gives a WARNING and checks the rest of the plugin; until 0.36.0 it ended with `RESULT: FAILED`. `patch` compares everything else and ends with exit code 2 (0.35.1 and 0.36.0 left out the worldspace, cell and placed-object conflicts that plugin may touch and said nothing, or stopped with `RESULT: CANNOT BUILD`). The cell can't be left out when its FormID is stored twice in the plugin: the plugin's worldspaces, cells and placed objects are then not compared, and `patch` lists that under "Not fully compared". `clean` still refuses a plugin with such a cell. None of 172 plugins checked on 2026-12-22 has one.
- `patch` refuses a record when a field would be missing from the patch, such as a spell's MDOB or a load screen's NNAM, or would be empty there (a REFL of more than 65,535 bytes), and names the field (0.36.1). Mutagen doesn't read such a field either. When it is the only thing a mod changes in a record, `patch` and `conflict` don't see that change, so they don't list it when a later mod undoes it. Since 0.36.1 the record no longer counts as an ITM, and `clean` keeps it. All of this was seen with made-up plugins. `patch` finds the links Mutagen doesn't know as links with BuildKit's list, which comes from xEdit's definitions; a link that neither has keeps its old number.
- Traversal flags 1 and 2 (XTV2) and the light layer bits (XLLD) of a placed object or cell are read by Mutagen as 0 and as 1. When one of them is the only thing a mod changes in a record, `patch` and `conflict` don't see that change, so they don't list it when a later mod undoes it. Since 0.37.0 `patch` writes both as the mod has them, such an override no longer counts as an ITM, and `clean` keeps it. `gap` calls a changed light layer a WARNING and not an ERROR, because the author may have meant it. All of this was seen with made-up plugins.
- `conflict` and `patch` still compare some links as stored numbers: an NPC's ONA2, a dialogue line's TROI, an enchantment's ENIT, the first two links of a placed object's volume data (XVL2), the reflection data of a record (REFL, RDIF) and of a particle system, a message's INAM, a topic info's TPIC and a weather's CLDC. When a mod changes such a link to another plugin's record and the number stays the same, they don't see the change, so they don't list it when a later mod undoes it. Their output doesn't say that a place was compared by number. `find --versions` shows it, and `clean` keeps the record. Seen with ONA2, TROI, ENIT, REFL, INAM, TPIC and CLDC on made-up plugins; the others are read in the code.
- `check` passes some links of an odd type. In a field that takes a group of types, every type in Mutagen's list for the group passes: a static as a recipe's component, or a static, an activator or a container as a container's item. A type the official masters themselves use in a field passes there: a resource as a recipe's required perk, a placed reference as what a recipe makes, an NPC as the actor value of a property, or a static, door, misc item or NPC as a legendary filter's object mod. `data\link-types-seen.txt` lists these types for every field.
- `check` does not test the type of these links, because Mutagen reads them back as links to any record: the faction, NPC and global of an owner, and the damage type of a magic effect that changes or blocks damage of one type. They count as links "with no type to test".
- `release` and `triage` read a quest's scripts from the first of a plugin's own archives that holds them. It matters only when two archives of one plugin hold different copies of a script.
- `quest-fragment-cast` doesn't follow the order of a function's code or who calls it. A fragment that calls through the cast and tests it only later gets the WARNING, and a helper function in a fragment script is checked even when no fragment calls it. Neither came up in the 38 installed mods checked on 2026-12-22. It also counts a script that the quest lists with the Removed flag as carried.
- `script-property` can't tell every value's type. A property that asks for a script is judged only when the value's record can be read, so a placed object in a master is left out, and so is an actor that may get scripts from its template. `--verbose` lists each one. A property that only another script reads counts as not used.
- `edit --drop-master` refuses a plugin when a number that may name a record sits in a field that nobody reads, such as a spell's MDOB, and would change with the master list. It also refuses when such a number names a record of the master, in reflection (REFL) data too. The refusal names the record and the field. Any other number in reflection data that isn't marked as a link stays as it is, and the report counts it.
- `copy` and `edit --as-overrides` take only the English texts of a localized plugin, such as Starfield.esm. What `copy --as-new` and `--into`, and `edit --compact`, `--renumber`, and `--change-id`, leave out or refuse is in their sections above.
- `edit --as-overrides` refuses 85 spacesuits and packs of Starfield.esm, because the English string tables don't have the name of their object template. Choose the other records with `--where`, for example `--where "EditorID ~ Clothes"`.
- `edit --as-overrides --preview` checks the name that you give with `--out`, but it doesn't copy the records. A record that can't be copied, for example one whose English text is missing, is refused only by the run.
- `conflict` and `patch` don't merge a placed actor's links to its pack-in (GNAM, HNAM, and JNAM). They name a lost change, and they don't count it among the lost changes. The LNAM field beside the three isn't looked at.
- Nobody has tried a patch made by `version-patch` in the game yet. Its other limits are in [its section](#make-a-patch-from-two-versions-of-a-mod-sf-mod-check-version-patch-since-0440).
- **A partial form of a placed actor or reference, in two places.** `find` shows the links to a pack-in from the winning copy only, so a
  partial form without them hides the earlier copy's. `cell --near-ref` takes the earlier copy's position when a partial form sets
  position and rotation all to 0. The official plugins have no partial form of these types.
- **`edit --make-partial` takes no exterior cell.** Every official partial cell is an interior without a place in a grid.
- **`check` and a placed actor's links to its pack-in.** It reports a `GNAM`, `HNAM`, or `JNAM` link whose record doesn't exist. It doesn't say when such a link names a deleted record or a record of another type.
- **`clean` and a broken link in the master's version of a deleted reference.** An example is a link to a base object that doesn't exist. `clean` would bring the reference back with that link, so its `check` proof fails. The plugin is `NOT KEPT`, and the message names the link. 0.43.0 does the same. Only a placed actor's link to its pack-in passes (since 0.44.0).
- **`copy` and `edit` need to see the folders above their input.** Where the account can't read one of them, the run is refused with that folder's name. A copy of the plugin in a folder of your own works. For Starfield.esm, keep `Starfield - Localization.ba2` beside the copy.
- **Some flags aren't changed as flags.** An NPC's flag 0x80 shows in `Level` and not in `Flags`. So `--add-to "Flags=0x80"` is refused. `--remove-from "Flags=0x80"` says that the record is so already, and `--set "Flags=0"` leaves this flag. A misc item's `FLAG` field is plain bytes, so it takes `--set` with the bytes in hex, but not `--add-to` or `has`. A furniture's marker list and a first-person body slot take `--set` with a number, but not `--add-to` or `has`.
- **`summary`, `diff`, and `conflict` can show flags as one number.** This happens when a set of flags has a bit without a name.
- **The `RESULT` line of `edit` counts the UTF-8 warning for a file path as one about texts.** It says `1 warning about how
  the texts are stored`. The `WARNING` line itself names the file path.
- **`kept-files` finds caches only where `SFMODCHECK_CACHE_DIR` points now.** Caches in a folder that the variable named earlier stay. The list of mirror folders is in the same folder, so earlier mirror folders aren't found either, except the one that `SFMODCHECK_MIRROR` names.
- **`kept-files` can miss an old mirror folder.** A mirror folder that only 0.39.0 or older used is found while `SFMODCHECK_MIRROR` names it.
- **A stopped run can leave a temporary folder beside your `--out`.** Its name has `.tmp-` and 12 letters and digits at the end, or starts with `patch-tmp-`, and `kept-files` doesn't look there.
- **`kept-files --remove all --yes` can forget a mirror folder on a drive that isn't connected.** The copies in it stay. A later `kept-files` finds them while `SFMODCHECK_MIRROR` names that folder.
- **On Linux, `kept-files` can miss a leftover temporary folder.** A folder whose random name has only small letters isn't recognized, so it isn't listed or removed. That happens to about 1 folder in 185.
- **On Windows, a cache or temporary folder that holds a read-only file can't be removed.** The folder and that file stay, and its other files can be gone. The message names the file.
- **On Windows, a cache or temporary folder that holds a junction stays.** `--yes` empties it, shows an "Access ... denied" line, and ends with exit code 1. What the junction leads to is safe.
- **`summary` can hide what was added to a long list.** This happens when the two lists differ only in letter case at their start.
- **`--redirect` can leave some links where they are.** It refuses a navmesh or a dialogue line as the old record. Links that say where the old record is, such as navmesh data and location lists, stay. A refusal or a `WARNING` says so.
- **`--redirect` from a missing record needs a field that says a type.** Links that stand only in form lists or script
  properties are refused. `--redirect` can't tell what the missing record was, so you pick the new one.
- **`--unlink-injected` takes no link out of scripts, conditions, cells, placed objects, or dialogue.** It refuses the
  whole run then. It was proven only on a test file, and no edit of this kind was tried in the game.
- **An override of a form list can lose its master's `AddToList` link.** An `AddToList` that names an injected record
  becomes `0`, also when the master's version names a list there.
- **`--unlink-injected` can't make an override's list shorter than the master's.** This holds for a form list, and for
  another list with one field for each entry, such as head parts, packages, spells, and additional races. The run ends
  with `NOT KEPT`, the gap proof names the missing entries, and nothing changes. Take those entries out with
  `--type <type> --remove-from "<list>=<record>"`, or change the list in the Creation Kit.
- **`--unlink-injected` refuses a record that names one injected record in two fields of their own,** such as an NPC's
  `DefaultOutfit` and `SpaceOutfit`. Redirect the links, or change them in the Creation Kit.
- No `--where` filter says that a list lacks an entry. `--add-to` leaves a record that has the entry as it is, and a new entry always goes to the end of the list.
- A plain number that is only by chance the same as a link of its record, one that Mutagen knows as a link, stops the edits that renumber: the run is refused, and the message names the record and the field. Up to 0.38.0 both were renumbered, and the proofs didn't see it. Seen with made-up plugins. A link that Mutagen doesn't list, to a record that doesn't exist, isn't found when it is the only number in doubt in its record.
- `patch` doesn't renumber the forms a perk's activity text names. Of the installed plugins that could be read only Starfield.esm has such text.
- `patch` can leave a record out by name when a link in it loses its place in the copy that `patch` writes. The report lists it under "Not built" with the reason. Read in the code, not seen on a real plugin.
- `patch` is slow where a plugin's numbers move: 23 records from SFBGS050.esm took 138 seconds, and a very large load order can take over half an hour.
- The `edit` proofs compare messages as a set, so a faulty edit that duplicates an existing message would pass. No case is known.
- A partial-form DIAL copy would replace the full topic in `lines`, `scenes` and `voice-lines`. None exists in the 152 real plugins checked on 2026-11-27.
- The localized-master warning in `text` counts a string under its origin plugin, so the warning can be missed when one localized master's strings can't be read and another's can. The listed changes stay right.
- Name lookups on a mod archive also unpack its voice and mesh archives, which costs time and temp space but doesn't change the answers. The vanilla index, scene-quirk and EditorID caches each keep one game install, so switching installs rebuilds them.
- The output guard of `--out`, `--json` and `--log` compares paths without letter case on every system, so on Linux it can refuse an output named like an input in other case. It is too careful, never unsafe. Two folders whose names differ only in letter case exist only on a case-sensitive file system, where the game doesn't run; the guard doesn't look for them.
- A FormID past the master list is read as the plugin's own record, as xEdit and Mutagen read it. How the game handles it is not proven, so `check` gives a WARNING. `diff`'s record comparison, `edit`'s proof, NAVI traversals, `conflict`, `find` and `cell` don't treat such a record specially. Since 0.36.0 `diff`'s list of moved persistent references and `release --moved-since` do read it as the plugin's own.
- How the game merges the repeated fields of a partial form (flag 0x4000) is not proven. `triage` lays the n-th field of a type in the partial copy over the n-th of that type in the mod's base copy.
- `patch --pick` on a quest's script data (`VirtualMachineAdapter`) takes the picked plugin's whole script data, as it does for any field. When a partial copy that loads after the picked plugin attaches a script to the quest, the patched quest doesn't have that script, and the report doesn't say so (0.37.1 and 0.38.0 write the same patch). To keep that script, leave the pick out. Seen with made-up plugins only.
- When `patch` doesn't build a quest whose partial copies set script property values, its report still says to do the quest by hand, in the Creation Kit. Then don't copy a plugin's whole script data: it can undo another plugin's change, or make a value that counts as not used by the game a used one. Not seen on a real plugin.
- Which fields of a partial form the game uses is hardly tested: Traps, ["Partial forms"](#traps-wrong-answers-with-no-error), says which one case was, and what sf-mod-check takes from it. For every other field it takes the partial copy's value, and that is not proven. The same goes for a partial cell or topic as a whole: if the game doesn't read such a copy, a merged patch that writes the record in full could switch a change on that the game was ignoring.
- The `.rar` test uses a zip with a `.rar` name; no real `.rar` file is tested.
- `release --profile creations` reads the format of `.wem` files in a console archive only. `.bnk` sound banks there are logged, not checked, because which bank formats a console can't play isn't proven.
- `edit --drop-master` tests a field's unread values together. When one of them sits in bytes Mutagen reads as a number, a second one in the same field that sits in bytes Mutagen skips isn't counted. No real plugin with such a field is known.
- `diff` pairs loose files without their `Data` folder only when every file of that version is in it. When one version has a `Data` folder with a README beside it and the other has no `Data` folder, each loose file is listed as removed and as added.
- `diff` reads each pair of plugins a second time to list moved references, and keeps every placed reference's position while it does. A diff of two builds of a large master uses noticeably more time and memory than in 0.30.0.
- For a bare plugin, `triage` lists the `Scripts` folder beside it and follows linked folders inside it, unlike the rest of `triage`. A link loop there ends that listing with a logged error.
- In `--editorid-exceptions`, a line that is only `*` excepts every EditorID, and text before a `*` keeps any spaces in it.
- The `--editorid-exceptions` WARNING "matches no record the plugin adds; remove the line" ("the plugins add" for a list) also fires for a line that names a record already starting with the prefix, or a `Name*` line whose records an exact-name line already covers. The line isn't needed in either case, so removing it is still right.
- `clean` renumbers a master version's FormIDs only where Mutagen reads a value as a link. A data value in the same record that equals one of its link values is renumbered too; the proofs then fail and the plugin isn't kept (the original is untouched).
- A record that holds children (a cell, world, dialogue or quest) and can't be read keeps only its EditorID in the read, so its children still read. `conflict`, `check`, `summary` and `text` don't compare it (they count it as not compared), but `find` may show that plugin's version with no fields. A quest kept that way is marked a partial form in the read, so `find` says it is one and it and `check` take its fields from an earlier copy; a new quest has none, so its alias names aren't checked. No real case has been seen.
- `find --fields` (text or `--tsv`) prints its "couldn't be read" notes before it looks up the EditorIDs of linked records. A plugin that fails only during that lookup leaves those cells without an EditorID and no note on stderr; `--json` lists it under `unread`.
- **`undoes-official` needs the official plugin to compare.** A NOTE names one that isn't in the Data folder. When a
  plugin's string files are missing, a difference in a part that nobody has documented can hide a finding.
- **Three new rules read only the scripts they can find.** They are `listens-after-end`, `never-completed`, and
  `scene-no-ending`. `never-completed` looks at scripts on records and not at conditions.
- **One missing script can silence `never-completed`.** The rule says nothing for the whole plugin when a script on one
  of its records can't be read. The same happens when any script on its records calls `CompleteQuest` on a quest that
  can't be told. It also says nothing about a quest when a script that might complete it can't be read.
- **`scene-no-ending` judges one kind of scene.** The scene's last phase must tell the quest and test the global.
  Nothing is said when the script also calls a function that the scene's closing fragments call. Nothing is said either
  when a master's copy of the record has the script too.
- **Look at the script before you change it for `scene-no-ending`.** The rule takes every fixed number that a function
  gives the variable as a value of the global. A number that is always overwritten before the call counts too. The value
  that the global starts with is left out.
- **`find --stages` doesn't say that a fragment calls a global function of another script.** A stage that such a function
  sets isn't listed. `find --stage-effects` names the call as not followed.
- **`console-log-text` reads messages only.** It doesn't read books, terminals, or settings.
- **`check` can take a few seconds longer.** This happens when your plugin overrides a cell or a worldspace that two
  official plugins hold. It took about 4 seconds more on our Astrid Reloaded 1.0.0, and 1.3 seconds or less on the
  other mods of ours that we timed.
- **`find --needs` and the first full master.** The numbers of that master's records have no digits in front, so every
  small count looks like one. Its "may be" numbers are looked for only when nothing else uses it, and the RESULT line
  says so. Only those in a record where a number can't be told from a link, such as a number in a quest's script, are
  listed all the same.
- **`find --needs` can list many "may be" numbers,** several hundred in a large mod, many of them in script data and
  packed data. The sure links come first, and with one of those the master is needed whatever the others are.
- **`find --needs` on a plugin that Mutagen can't read to its end** lists what it read, says `not checked:`, and ends
  with exit code 2.
- **Bytes named Unused.** `find --compare --every-field` shows them when nothing else in the field differs, as
  `--versions` does, and else counts them in a note. `--full` leaves them out.
- **Three fields of a worldspace are never compared:** its large references, offset data, and cell sizes. `--every-field`
  names them.
- **`find --versions` can name a field that didn't change.** It looks for a link at every byte, and four bytes across
  two values of a package's `PKDT` field can look like one. `--every-field` calls such a field the same.
- **A quest stage that a script works out,** such as the number it was given plus one, still counts as unknown.
- **A scene actor's flags 0x4 and 0x10** were named by the order of the Creation Kit's boxes. Only 0x8 was proven by
  ticking its box. `find` shows all three names, and `edit` takes the other two only as numbers.
- **A text inside a larger value can still print as empty.** With missing string files, a difference in the other parts
  of that value can show the text as `""`, and `find --versions` counts it as a change.
- **`--import-table` hasn't been tried with a table that Excel saved.** A spreadsheet that writes decimals with a comma
  gives `1,5`, which is refused with its line. Set the decimal sign to a point there.
- **Excel holds 32,767 characters in a cell,** by its published limits. A longer list of values is cut there, and the
  table is refused. Take that column out.
- **A cell in which the only change is that all its curly quotes and long dashes are plain ones is taken for a lost
  letter** and refused. This happens with a table of `--export` too. Use `--set` for that change.
- **`--where` doesn't take a share with the decimals that a table shows.** `--where "OffensiveMult = 24.6094%"` finds
  nothing. Give the share as `find` prints it on the screen, such as `25%`.
- **A `--tsv` table with one tab too many in a line can be refused** when a text in that line starts with a quote mark.
  Take the tab out, or use `--export`.
- **A table changes no row of a list.** A text of a localized plugin changes only with `--as-overrides`. `text` and
  `--import-text` are for translations.
- **A table is for one plugin by its file name.** A table made from `MyMod.esm` is refused for `MyMod-fixed.esm`.
- **A table with many different links is slow on a large master.** It took about 0.9 seconds for each different record of
  Starfield.esm. Numbers and texts are fast.
- **Arithmetic doesn't work on a part of a condition or of packed data.** Give the new value itself.
- **When `--set` changes a number such as a stage's, `edit` doesn't change the conditions or scripts of other records
  that name it.**
- **`--fix-lists` has no `--preview`.** It writes a new file, so the old one stays.
- **Script data that can't be read isn't repaired by `--fix-lists`.**
- **Some plugins can't be compared, and then `edit` keeps no new file.** Of 13 installed mods with a real broken entry that
  `--fix-lists` looks at, 4 are so.

## Build from source

Needs the [.NET SDK](https://dotnet.microsoft.com/download) 10 (since 0.34.0; the build and the tool target .NET 10, and the tool needs the .NET 10 runtime).

    dotnet build src -c Release
    dotnet test tests/SfModCheck.Tests -c Release

The whole suite takes long in one process, up to half an hour. With Python 3, this runs it in several at once and checks that
every test ran:

    python -I tests/fast-tests/fast_tests.py

Package versions are fixed by the lock files (`packages.public.lock.json`): Mutagen comes through
[BuildKit](https://github.com/taosecurity/BuildKit) 0.10.2 from nuget.org (Mutagen 0.55.0). The tool package and the stand-alone exe:

    dotnet pack src -c Release -p:SfModCheckPack=true -o out
    dotnet publish src -c Release -r win-x64 -p:SfModCheckStandalone=true -o out/exe

The tests make every master and plugin they check in a temp folder, so they need no game files. A test also checks
that every option in `src/Program.cs` is named in this README and in AGENTS.md. Another 24 tests
need the real Starfield.esm (for example, for its engine-made records, scenes, and names) and are skipped when it isn't found; set
`SFMODCHECK_TEST_DATA` to your Data folder to run them. The tests never touch your real caches.

### Data files built into the exe

- `data\engine-forms.txt`: records the game's engine creates, which plugins may link to without any master having
  them. From xEdit's hardcoded list; see [NOTICE](NOTICE).
- `data\link-types-seen.txt`: for each Mutagen link type and field, the record types the official masters link to, and
  how often.
- `data\condition-params-seen.txt`: for each condition function and parameter, how often the official masters use it
  and how often they leave it empty.
- `data\condition-functions-seen.txt` (0.10.0): the condition function numbers the official masters use that
  Mutagen's list lacks, with how often, so the `conditions` check doesn't flag them.
- `data\required-fields-seen.txt` (0.10.0): for each record type with at least 20 official records, the fields
  every one of them has (record types, field signatures and counts only), for the fields listing in the log.
- `data\creations-masters.txt` (0.10.0): for `release --profile creations`, the masters a Creation may require
  (Bethesda's plugins by name pattern, taken 2026-11-18) and the script names that come from SFSE plugins.

The link-type, the two condition and the required-fields files hold counts, numbers, field signatures and record
type names only. They are relearned from the official masters after a game update with the hidden commands
`--learn-link-types <out> [Data]`, `--learn-conditions <out> [Data]`, `--learn-condition-functions <out> [Data]` and
`--learn-required-fields <out> [Data]`, then built in again.

- `data\field-priorities.txt` (0.10.0): xEdit's conflict priority (ignore, benign, normal or critical) for each
  field of each Starfield record type, under Mutagen's field names, used by `conflict` (see "Field priorities"). It holds priorities as data only, no xEdit code
  and no game data, and stays under the Mozilla Public License 2.0; see [NOTICE](NOTICE).

The field-priority table is made from source code, not from the game. To make it again (Python 3.10 or later, git):

    python -I data/gen/gen_field_priorities.py --xedit-core <TES5Edit clone>/Core --mutagen-repo <Mutagen clone>

The xEdit clone should be at commit b0e67b16 (release 4.1.5r); the Mutagen clone needs commit 3a19f92b (the
Mutagen.Bethesda.Starfield 0.55.0 package), which is read with `git archive`, so its checkout can be anywhere.
`--json <file>` also writes the full view (every xEdit member and the values inside it), `--log <file>` or
`--verbose` records what was read and decided, and `python -I data/gen/test_gen_field_priorities.py` is the
generator's self-test. Exit codes: 0 written, 1 an input is missing (the message names it), 2 a source isn't given.

## Credits and license

sf-mod-check is © 2026 Richard Bejtlich, under the GNU General Public License version 3 ([LICENSE](LICENSE)).
`data\engine-forms.txt` is derived from xEdit's hardcoded Starfield list (TES5Edit, by ElminsterAU and the xEdit team)
and stays under the Mozilla Public License 2.0; see [NOTICE](NOTICE). Field conflict priorities derived from xEdit
(https://github.com/TES5Edit/TES5Edit), MPL-2.0: `data\field-priorities.txt` keeps that license. Mutagen is by Noggog and the Mutagen
contributors (GPL-3.0). The reader of Starfield's packed data is by Krawphish37, from his fork of Mutagen (GPL-3.0); see
[NOTICE](NOTICE). See [PRIVACY.md](PRIVACY.md) for what the tool reads and writes (it makes no network
connections), and [CHANGELOG.md](CHANGELOG.md) for changes.
