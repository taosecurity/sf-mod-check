# Privacy

sfmodcheck runs on your own computer. It collects no data and sends nothing anywhere.

## What it does not do

- It makes no network connections.
- It has no telemetry, analytics, crash reporting or update checks.
- It never changes a plugin or any game file.

## What it reads

- the plugin you ask it to check;
- that plugin's masters, from the folders you pass with `--masters-dir`, the plugin's own folder and the game's Data
  folder (`--data`, or Steam's usual Data folder);
- the official masters in the Data folder (Starfield.esm and the other Bethesda plugins), to learn the official scene
  list and the masters' EditorIDs;
- since 0.43.0, when a plugin overrides a record of the game: the other official plugins in the Data folder and the
  `--masters-dir` folders, and the string files that hold their texts, to find old values that put back an update's
  change;
- for `skips`, since 0.43.0: the mod you give, with its compiled scripts and archives, the plugins and archives of the
  game and of the mod's masters, the loose scripts in the Data folder, the archive settings in `Starfield.ini` and
  `StarfieldCustom.ini`, and the answers file you give with `--answers`;
- for `conflict`: the load order file you give with `--plugins` (or the game's own
  `%LOCALAPPDATA%\Starfield\Plugins.txt`), and every plugin it lists, from `--extra-data` and the Data folder;
- for `conflict` with `--accept-file`: the files you name, and for a `.modgroups` file with checksums, the whole of the
  plugins they belong to;
- for `conflict`, the archive settings in `Starfield.ini` in the game's folder, in `StarfieldCustom.ini` in
  `Documents\My Games\Starfield`, and in the files you give with `--ini`;
- for `conflict`, the archives (`.ba2`) that the load order loads, and the loose files in the Data folder and the mod
  folders, to find missing scripts, models, materials, textures and sounds, and to read the texts of translated
  plugins (with `--no-assets`, only those texts and what kind each archive is);
- for `conflict` with `--mo2`: `ModOrganizer.ini`, the profile's `plugins.txt`, `loadorder.txt` and `modlist.txt`, the
  Overwrite folder, the folders of the enabled mods, and `Documents\My Games\Starfield\Data`;
- for `conflict` with `--vortex-loadorder`: that export. With `--vortex-modlist` also: the modlist export, Vortex's
  deployment records in the Data folder (`vortex.deployment*.json`), the folders of the enabled mods in Vortex's
  staging folder, and `Documents\My Games\Starfield\Data`;
- for `conflict`, when more than 256 archives of one kind load: whether the mod BA2 Limit Fix is there
  (`BA2LimitSF.dll` in the Data folder and the mod folders), its log `BA2LimitSF.log` in
  `Documents\My Games\Starfield\SFSE\Logs` and on the Desktop, and the version of `Starfield.exe`.

## What it writes

`patch` writes the patch and its reports in the `--out` folder. `patch-report.md` and `patch-decisions.json` hold data
from other authors' records, and both can hold folder paths of this PC, which can show your Windows account name:

- In `patch-report.md`: the file the load order came from, the commands to run next, load-order problems, and why a
  plugin or record couldn't be read or built.
- In `patch-decisions.json`: `choicesFile` (the file you gave with `--choices`), `loadOrderProblems` (such as the mods,
  profile, or staging folder of your mod manager), and the reasons in `notCompared`, `notBuilt`, `choicesNotUsed`, and
  `notes`.

`patch-sources.json` holds the names of plugins and records, sizes, dates, and hashes, and no folder paths. When you
share one of these files, you share what it holds.

`localize` writes a new plugin and its string files to the `--out` folder that you name, and `text --export` writes the
table you name. To do so they read the plugin's string files, beside it or in an archive there, and its masters.
`new` writes the one new plugin that you name, with the author and the description that you give it.
`find --export <file>` writes that one new file, which holds record data from the plugins it reads. `edit
--import-table <file>` reads the table you name.

`check --fix-plan <file>` writes that one new file. It holds the paths of the plugin and of the folders you gave, which
can include your Windows user name. A plan saved in the game's folder also holds the path of your Documents folder.
`recipe --add` and `--remove` change the recipe file you name. A recipe run writes its new files and
`recipe-sources.json` to the `--out` folder. That file holds the paths that the recipe's lines name, as the lines have
them.

`conflict` writes its report (`report.html`, `report.md`, `conflicts.json`) to the folder you name with `--out`
(`sf-mod-check-conflict` in the current folder by default). The report lists your load order and the plugin and folder
paths it used, and it quotes record data from the plugins, other authors' work included. It can also hold the path of
BA2 Limit Fix's log, which has your Windows user name in it. `conflicts.json` also holds the full path of each
`--accept-file` file. Check the report before you share it. The report page loads nothing from the web.

`clean` writes the cleaned copy, its receipt (`<plugin>.clean.json`) and its report (`clean-report.html`,
`clean-report.md`) to the output folder (`--out`, or a new `<input>-cleaned` folder beside the input, or
`Documents\sf-mod-check cleaned\` when the input is in the game's Data folder). It never changes the input. Its temporary
copies go to `%TEMP%\sf-mod-check-clean-...` and `%TEMP%\sf-mod-check-view-...` folders it removes when it ends. The report names the input, the output
folder, the reports and the load order it used, so it can include your Windows user name; it suggests sending the report
to the mod's author, so check those paths before you send it. The report page loads nothing from the web.

Without `--fix-plan` and `--log`, `check` writes only its own caches, in `%LOCALAPPDATA%\sfmodcheck\` (on Linux `~/.local/share/sfmodcheck/`; the environment variable
`SFMODCHECK_CACHE_DIR` moves them):

- `edid-cache\`: the EditorIDs of the masters it has read, one file per master, keyed by the master's name, size and
  modified time;
- `scene-quirks\`: the list of official scenes the scenes check skips, learned from your official masters.

Other commands add two more caches there. `triage` keeps `vanilla-index\`, a list of the file names in the game's
archives. `release --ck-sources` keeps `vanilla-psc\`, the game's script sources unpacked from the Creation Kit's zip.
When you set `SFMODCHECK_MIRROR`, sf-mod-check keeps copies of your Data folder's plugins in that folder, and it notes
the folder's path in `mirror-folders.txt` beside the caches.

The caches hold data from the game's files, the Creation Kit's script sources and the mods you have installed, and they
stay on your computer. Delete the folder at any time; sfmodcheck rebuilds the caches it needs. `mirror-folders.txt` goes
with the folder, and `sf-mod-check kept-files` then no longer finds a mirror folder that `SFMODCHECK_MIRROR` doesn't
name. `kept-files` lists what is kept and can remove it.

It prints its results to the console. It writes a log file only when you ask for one with `--log <file>`, to the file
you name (`--verbose` prints the same lines on the console instead). The log lists the paths of the plugin, its
masters, the Data folder and the caches, so it can include your Windows user name; read it before you share it.

`release` unpacks the zips you give it into a temp folder (`%TEMP%\sf-mod-check-release-...`) and removes that folder
when it ends, also after an error. With `--dmmdeps` it makes a second copy of the zip's files for DMMDeps in the same
temp folder.

Since 0.43.0 `skips` unpacks an archive you give it into a temp folder, and removes that folder when it ends.

Some runs write temporary files to a folder of their own in `%TEMP%`, and remove it when they end. The folder's name
starts with `sf-mod-check-` and one of the words below. Some of these folders hold copies of records or of whole plugins.

- **`input`, `flags`, `forbidden`, and `triage`.** Most commands that you give an archive unpack it there. This includes
  `skips`, since 0.43.0. `clean`, `diff`, and `release` unpack it into a folder with their own name.
- **`edit`.** Some runs of `edit` use it, such as those that change the masters or the FormIDs, copy a field, or make or
  remove a record. A run that makes a record writes a copy of the whole plugin there. `find --needs` uses it too, and
  `clean` does when it takes a master away.
- **`copy`.** `copy`, `version-patch`, and `edit --as-overrides` use it, also on a line of a recipe.
- **`diff`.** `diff` unpacks archives there and looks up links. `version-patch` and `copy --overwrite` can use it to look
  up links.
- **`patch` and `spec-check`.** These commands can use it to look up links.
- **`read` and `view`.** A command can write a copy there of a localized plugin that the program's library can't read as
  it is, or that holds a record that it can't read.

A run that is stopped before its end can leave its folder behind.

## Other programs it starts

Only on request:

- `release --dmmdeps <exe>` starts DMMDeps (`dmmdeps-fat.exe`, v0.4.5), and `release --papyrus <exe>` starts
  papyrus-tools (v0.16.3). Both run on the temp copy, and only when the file is the exact build that sf-mod-check
  knows by its SHA-256.
- `triage --manalyze <exe>` starts Manalyze on the DLL and EXE files of the mod. sf-mod-check doesn't check which build
  the file is. It asks only for Manalyze's offline plugins, never for the VirusTotal one, which sends a hash online.

These are other people's programs that run on your computer. What they do is covered by their own documents. Without
those options it starts nothing.

## Personal data

sfmodcheck handles none. Its output shows file names and folder paths you gave it, and the records inside the
plugin; if you post the output somewhere, check those paths first (they can include your Windows user name).

## Downloading it

Downloading sfmodcheck from GitHub is covered by GitHub's own
[privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement). The dotnet
tool install fetches nothing from the network when you install from the downloaded package with `--add-source`.
sfmodcheck's author receives only the public download counts GitHub shows.

## Questions

Open an issue at https://github.com/taosecurity/sfmodcheck/issues.
