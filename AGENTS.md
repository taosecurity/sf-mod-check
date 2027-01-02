# sf-mod-check: instructions for AI assistants

These steps are for an AI assistant (or anyone) helping a Starfield player or mod author use sf-mod-check. The
[README](README.md) has the full description.
Until 0.7.0 the tool was called **sfmodcheck**: the command is now `sf-mod-check` (the exe zip also holds a
`sfmodcheck.cmd` that runs it under the old name, for one release). Old caches and `SFMODCHECK_*` variables still work.

## 1. What it is for

sf-mod-check reads one Starfield plugin (`.esm`) and reports problems that would or could break it in the game: damaged files,
bad headers, FormIDs outside the plugin's range, links to records that don't exist, broken conditions (an empty form
parameter, a function number neither Mutagen nor the official masters know, or an alias number the quest lacks; package
target-data conditions included) and scenes, repeated EditorIDs, deleted records, "identical to
master" (ITM) records, and edits to official Story Manager and Planet Content Manager nodes (check `trees`: a
WARNING, because every mod that edits the same official node conflicts; the fix is to add the mod's own node to the
tree instead). For a ship mod it also lists each ship's modules by system, class, weapon slots and missing
required systems (a listing in the log), and warns (check `ships`) when a ship the plugin adds has a cockpit but
lacks a required system (a ship only NPCs fly can ignore it). Since 0.19.0 it warns about quest stages (checks
`quest-stage-unset` and `quest-stage-missing`): a stage of a quest the plugin adds that nothing in the plugin sets
(no start stage, dialogue or scene "set parent quest stage" value, or script `SetStage` call it can read), and a
script call that sets a stage the quest doesn't have. Since 0.43.0 a call of a global function that sets the stage on the
quest and number it was given counts too, as many of the game's default scripts do with `StageToSet`. The two rules give WARNINGs, never errors; a quest or plugin whose
scripts can't be fully read gets one `NOTE [quest-stage-unset]` line instead. Since 0.36.0 two more rules can FAIL a
plugin that was OK in 0.35.1, with exit code 1: `quest-fragment-cast` (a stage fragment casts the quest to a script it
doesn't carry: ERROR; a WARNING when the fragment tests the cast first or never calls through it; a NOTE when a script
couldn't be read), `topic-info-list` (ERROR: a dialogue topic's list of lines names another topic's lines). The same release added
`topic-group-shared`, a WARNING that leaves exit code 0 (a group header with lines of its own still links a master's
shared line). Since 0.37.0 `script-property` compares the values a record gives its scripts' properties with the compiled
scripts: a value of the wrong type is an ERROR (a WARNING when the script doesn't use the property), so a plugin that
was OK in 0.36.1 can FAIL; a value for a property the script doesn't have and an unfilled Mandatory property are
WARNINGs, and a script that couldn't be read is a NOTE. Since 0.38.0 `partial-quest-property` (a WARNING, exit code 0)
names the script property values (at most ten, then "and <n> more") that a partial copy of a quest sets and that count as
not used by the game (README, "Traps", "Partial forms": what was tested in the game and what is reasoning). It reads only the
plugin's masters, so `find` with a whole load order can name another value for the same property. Since 0.40.0 three more
rules give WARNINGs and leave the exit code as it was: `perk-tab-count` (a perk effect that the game skips, so that part
of the perk does nothing: read in the game's program, not tested in the game), `scene-stops-quest` (a scene that stops its quest when it ends, while the quest has other
scenes), and `leveled-list-loop` (a leveled list that contains itself, and what the game does then hasn't been tested).
Read the HINT line to the user. sf-mod-check can't fix these three. It is a command-line cousin of part of
xEdit's "Check for Errors".

Since 0.43.0 `line-group` (ERROR: a dialogue line whose dialogue group is another
topic's) can FAIL a plugin that was OK in 0.42.0, with exit code 1. Five new rules give WARNINGs and leave the exit
code as it was. They are `undoes-official` (your override puts back a value that an official update changed),
`listens-after-end` (a script keeps an event it no longer needs), `waits-for-alias` (a quest that starts with the
game needs an alias that may be empty), `never-completed` (a script asks whether a quest is completed, and nothing
completes it), and `scene-no-ending` (a scene has no ending for a value that a script sets). `release` and `triage`
run all six. With `--no-assets`, `check` reads no script, so `listens-after-end`, `never-completed`, and
`scene-no-ending` are left out. Read each HINT line to the user.

Since 0.44.0 `check`, `find`, `conflict`, `patch`, `edit` and `clean` know the links of a placed actor (ACHR) to its
pack-in, the fields GNAM, HNAM and JNAM. `check` gives a `links` ERROR for one that points to nothing, so a plugin that
was OK in 0.43.0 can FAIL. Only whether the record exists is checked, not its type and not whether it is deleted. `find` shows the three, and
`find --refs` lists an actor that links to a record this way. `conflict` ("Tool limits hit") and `patch` ("Not fully
compared", exit code 2) name a change of such a link that the plugin loading last doesn't have, unless that plugin has the
changing mod as a master. `patch` doesn't put that change in the patch, so tell the user to make it by hand.

Use it when someone has made or changed a mod and wants to know whether the plugin is sound before they play it or
release it, or when a mod misbehaves and you want to rule out a broken plugin.

Its second command, `sf-mod-check conflict`, reads a whole load order (a Plugins.txt) and reports the changes it throws
away: official DLC and update changes undone by mods, one mod's changes lost to another, ITMs, load-order problems and
overrides that change a record's type (the game then keeps only the record that loads first), each with a recommendation (a safe load-order move, an update to look for, or a small local patch, with a prompt for
building it). Use it when mods may be fighting over the same records, or after adding mods to a load order. Since 0.43.0, when a localized plugin's string files are missing, `conflict`, `patch`, `triage` and `find --versions` don't compare its texts (`find --versions` can still list one inside a larger value). Tell the user
about the `WARNING:` line that `conflict` prints, and where the files belong.

Its third command, `sf-mod-check release <zip>`, checks the release zip a mod author is about to upload (Nexus, Bethesda
Creations or a friend) and prints OK or FAIL: plugin names the game drops, scripts and files the mod needs that the zip
lacks, sound files packed so the game plays them silent, and the `check` checks on every plugin in the zip. Use it as
the last step before an upload. Since 0.36.0 it runs `quest-fragment-cast` too, and since 0.37.0 `script-property`, so a zip that passed before can
now FAIL; the two quest-stage WARNING rules still run only in `check`. The same goes for `triage`, where an ERROR is a LOOK.
Since 0.43.0 `release` runs the six new rules of `check`, so a zip can FAIL on `line-group`.

Its fourth command, `sf-mod-check triage <mod>`, looks over someone else's mod (a downloaded .zip, .7z or .rar, a
folder, or one plugin) before it is installed or rebuilt, and writes one report (HTML, text and JSON): every file with
its SHA-256, what the mod replaces in the game's own files, its plugins (masters, records added and overridden, ITMs,
deleted records, official changes it undoes, changed fields, ONAM, missing scripts), its compiled scripts (what each
calls, whether it logs, calls worth a look) and its DLLs and EXEs (imports, SFSE version data, signature). Each
finding is a NOTE (information) or a LOOK (worth a person's look). It is triage, not a verdict: never tell the user a
mod is safe or unsafe from it. A LOOK is where a person starts reading.

Its fifth command, `sf-mod-check clean <plugin | mod archive | folder>` (0.34.0), cleans a plugin into a NEW folder the way
xEdit's Quick Auto Clean does: ITMs removed, deleted placed references undeleted and disabled, header counts set right.
It also drops unused masters, which Quick Auto Clean doesn't (in xEdit that is the separate Clean Masters command). Since 0.37.1 it keeps a master
whose change the plugin undoes, and says why (`master kept: <master>: <why>`; `mastersKept` in `--json`). It never changes the original, and keeps a cleaned plugin only when the diff, gap and check
proofs pass. `--restore-deleted`, `--restore-navmesh` and `--remove-noise` are opt-in (use them only when the report
recommends them and the user agrees). Every run writes `clean-report.md` and `clean-report.html`; read the RESULT line and
the report to the user. `--preview` writes only the reports, so use it first when unsure. For someone else's mod, tell
the user to send the report to the author and not to upload the cleaned copy. Exit 0 = cleaned or nothing to clean,
1 = a proof failed, 2 = refused or couldn't run.

Since 0.35.0: `clean` also undeletes a deleted placed reference whose master version comes from a light or medium master
(it renumbers the version's link FormIDs; a value it can't tell from a FormID leaves the reference deleted, with the
reason; since 0.44.0 a placed actor's links to its pack-in are renumbered too). `check`, `conflict` and the other read commands go on past a record Mutagen can't read: they leave it out, name
it in a `read` WARNING (up to 10, all in the log) and, in load-order commands, as a record not read in full (0.36.0; a
load-order problem before; JSON `recordsNotRead`), so plugins that stopped reading now show their full findings.
Since 0.36.0 `check`, `conflict`, `find --refs` and `clean` also read every field once and name each record with a
field that stops Mutagen; that record stays in the read (`check`: a `read` WARNING; `find --refs`: a note on stderr;
`clean --json`: `partlyRead`). `conflict` doesn't compare a record left out of any plugin (the plugins after
it would be judged against an earlier version) and counts it on that plugin's "not compared" line. `release --dmmdeps` counts a file DMMDeps matched from its cache as found
when the game's or a master's archives hold it, so it no longer reports a false PROBLEM for a vanilla file.

        sf-mod-check clean "C:\Mods\MyMod.esm"
        sf-mod-check clean "C:\Downloads\SomeMod-1.2.zip" --preview
        sf-mod-check clean MyMod.esm --restore-deleted --out "C:\Mods\MyMod-fixed"

Its sixth command, `sf-mod-check patch` (0.9.0), builds a local conflict patch from the same analysis as `conflict`:
one light plugin, loaded last, that copies each lost Forwardable change forward and keeps the winner's value for
Choice fields unless the user picks the other. Use it when `conflict` recommends a small local patch, for example
after adding two mods that touch the same records (`--only` limits it to those mods).

`sf-mod-check find <record>` (0.16.0) looks up one record in the load order by EditorID, FormKey or console FormID
and prints its type, name, the plugin that defines it, the plugin that wins it and its main fields. Use it whenever you
need a FormKey or want to know who wins a record, instead of writing a throwaway program to read the plugins. Since
0.16.1, `find --plugin <file>` reads one plugin and its masters from any folder (a download, a patch not yet
installed), and with no record given it lists every record that plugin holds, with each list's entries (conditions
too) on their own lines.

Don't use any of them to change a load order. None changes an existing file: `patch`, `version-patch`, `clean`, `new`, `edit`, `copy`, `recipe` and `localize`
write new ones (tasks 24, 24b, 43, 44, 44b, 48, 50 and 52; only `recipe --add` and `--remove` change a file, the recipe you name). Don't use `check` on Bethesda's own masters (Starfield.esm needs over 30 GB of memory).

## 2. Prerequisites

1. Windows 10 or 11 (x64) for the stand-alone exe: nothing else needed, .NET is built in.
2. Or, for the dotnet tool on Windows or Linux: the .NET 10 SDK (`dotnet --list-sdks` shows a line starting `10.`; the repo's `global.json` pins 10.0.405, so a newer SDK alone won't build it).
3. Starfield installed, so its masters (Starfield.esm and the others in the game's `Data` folder) can be read.
   sf-mod-check only reads them.

## 3. Install

Pick one. Files come from https://github.com/taosecurity/sf-mod-check/releases (version 0.11.0 shown here).

0. **dotnet tool from nuget.org (Windows or Linux, since 0.18.0; the first choice when the .NET 10 SDK is there):**

       dotnet tool install --global sf-mod-check

   Then `sf-mod-check --version` works from any prompt. The two ways below need no nuget.org.

1. **Stand-alone exe (Windows):** download `sf-mod-check-0.11.0-win-x64.zip` and its `.sha256` file, check the
   checksum, and unzip it to a folder of your choice:

       certutil -hashfile sf-mod-check-0.11.0-win-x64.zip SHA256
       mkdir C:\Tools\sf-mod-check
       tar -xf sf-mod-check-0.11.0-win-x64.zip -C C:\Tools\sf-mod-check

   Compare the printed hash with the one in `sf-mod-check-0.11.0-win-x64.zip.sha256` (it sits next to the zip on the
   Releases page). If the user has only the zip, print the hash, tell them it couldn't be compared, and ask them to
   download the `.sha256` file too. The program is then `C:\Tools\sf-mod-check\sf-mod-check.exe`.

2. **dotnet tool (Windows or Linux):** download `sf-mod-check.0.11.0.nupkg` into a folder (here `C:\Downloads`), then
   either install it for the user:

       dotnet tool install --global sf-mod-check --add-source C:\Downloads --version 0.11.0

   or into a folder of its own (nothing global changes):

       dotnet tool install sf-mod-check --tool-path C:\Tools\sf-mod-check-tool --add-source C:\Downloads --version 0.11.0

   On Linux, `sha256sum -c sf-mod-check.0.11.0.nupkg.sha256` checks the download.

## 4. Prove the install works

    sf-mod-check --version

Its first line is `sf-mod-check 0.11.0 by Richard Bejtlich - GPL-3.0 - https://github.com/taosecurity/sf-mod-check`
(two credit lines follow), and it exits with code 0. A `check` prints the same first line on stderr, unless
`--quiet` is given; its stdout starts with the plugin's summary line and ends with the RESULT line. (Use the full
path, such as `C:\Tools\sf-mod-check\sf-mod-check.exe --version`, when the folder isn't on PATH.)

The examples below are written for PowerShell or cmd. In Git Bash, put Windows paths in single quotes so the
backslashes stay as they are. The first `check` also writes small caches (section 6, "Caches";
`SFMODCHECK_CACHE_DIR` moves them). A mod manager that changes mods during a long run can be kept out of its way
with `SFMODCHECK_MIRROR` (section 6, "Data-folder copy").

## 5. Common tasks

1. Check a plugin with a Steam install in the usual place:

       sf-mod-check check "C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data\MyMod.esm"

2. Game Pass, or a Steam library on another drive: say where the game's Data folder is.

       sf-mod-check check MyMod.esm --data "D:\XboxGames\Starfield\Content\Data"

3. An add-on built next to the main plugin it needs: look for masters in the build folder first.

       sf-mod-check check out\MyMod-Addon.esm --masters-dir out

4. Mod Organizer 2: the plugin lives in `mods\<ModName>\`. Point `--data` at the real game Data folder and
   `--masters-dir` at the folder of any mod whose plugin is a master:

       sf-mod-check check "C:\Modding\MO2\mods\MyMod\MyMod.esm" --data "C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data" --masters-dir "C:\Modding\MO2\mods\MainMod"

5. Something went wrong, or the result looks odd: write a troubleshooting log.

       sf-mod-check check MyMod.esm --log sf-mod-check-log.txt

   `--verbose` prints the same log lines on the screen (stderr) instead. A name with a control or invisible format
   character shows it escaped (`\n`, `\t`, `\u202E`), and the later lines of one multi-line log entry are indented
   by two spaces.

6. Fewer lines: `--max 20` (at most 20 lines per check), `--no-hints` (no HINT lines), `--quiet` (no summary line).
   The `assets` check (missing scripts, models, materials, textures and sounds; materials, textures and sounds since
   0.14.0, each a WARNING, found through the records, the plugin's own `.nif`, `.mat` and sound-bank `.bnk` files and
   the material databases, the game's and any a plugin ships) is
   on by default: `--no-assets` turns it off (for a plugin whose
   archive isn't built yet), `--ini <file>` adds an INI's archive lists (installs whose INIs aren't in the usual
   places; since 0.36.0 an `--ini` file that isn't there stops `check`, `conflict` and `ba2 find` with exit 2; since
   0.43.0, on Windows, a listed name that starts with two slashes isn't opened, and a `note` names it), and `--language
   de` counts German voice archives instead of English. A path with a part that ends in a dot or a space
   (`meshes\armor.\helm.nif`) gets its own text: a WARNING when Windows' trimmed path is a loose file (it breaks once
   packed into a `.ba2`), else the usual missing finding with the trimmed path named (0.10.0). The log (`--log` or
   `--verbose`) also lists records that lack a field every official record of their type has; that listing is never a
   finding.

   A mod whose records all start with one EditorID prefix (0.31.0): `--editorid-prefix Abc` makes each record the
   plugin adds (not overrides) whose EditorID doesn't start with `Abc` (letter case counts) an
   `ERROR [editorid-prefix]` line; records with no EditorID are only counted, in one `editorid-prefix:` line before
   RESULT. `--editorid-exceptions keep-names.txt` lists the EditorIDs that keep their names (one per line, `Name*` for
   a prefix, `#` for a comment; UTF-8); a line that matches no record is a WARNING (of a list: no record of any plugin). The file is read only when named.
   It checks; it never renames. A bad prefix, a missing or non-UTF-8 file, or `--editorid-exceptions` alone is exit 2.

       sf-mod-check check MyMod.esm --editorid-prefix Abc --editorid-exceptions keep-names.txt

6a. (0.44.0) Check several plugins in one run, on the command line or from a text file with one path on each line
    (`#` lines are left out):

        sf-mod-check check MyMod.esm MyModPatch.esm
        sf-mod-check check --plugins-from plugins.txt

    Each plugin gets a heading and its own output, and one RESULT line for all comes last. Read every plugin's part, and the
    lines after the last one: unused `--editorid-exceptions` lines are named there. The
    exit code is the worst of all: 2 if one couldn't be checked, else 1, else 0. `--fix-plan` takes one plugin,
    named on the command line and not with `--plugins-from`. A list can be faster (8 plugins: 41 s against 94 s, measured
    once), less so for a plugin with another mod as a master. It can need much memory: up to 19 GB was seen with a plugin
    that has nine of the game's plugins as masters.

6b. (0.41.0) Turn a check into a recipe of fixes. `check` never changes the plugin; `--fix-plan` writes a new text file
    (refused if it exists):

        sf-mod-check check MyMod.esm --fix-plan MyMod-fixes.txt
        sf-mod-check recipe MyMod-fixes.txt --out MyMod-build

    A `<fill in: ...>` blank is a decision of the user's: ask, fill it in, or delete that line. The recipe is refused
    while a blank is left. Findings with no fix are listed at the end of the plan. The stderr line starting `fix plan:`
    says what was written, or why nothing was. The exit code of `check` is unchanged.

7. Check a whole load order for conflicts (Steam, the game's own `%LOCALAPPDATA%\Starfield\Plugins.txt`), then open
   `sf-mod-check-conflict\report.html`:

       sf-mod-check conflict

   Field priorities (0.10.0) are on by default. Fields xEdit rates benign or ignores (most Editor IDs, a location's
   Master reference lists) aren't counted as lost changes: the report lists them under "Benign differences (not
   counted as lost)" and the RESULT line adds ", <n> benign entries shown apart". Critical fields (a Game Setting's
   name, fields of a record injected into another plugin's FormIDs) are marked "Critical" and listed first. To count
   every differing field as a lost change, as 0.9.1 did:

       sf-mod-check conflict --no-priorities

7b. (0.41.0) When the user has looked at a conflict and accepts it, put the report's ready-made line (under
    "Lines that accept these lost changes") in a text file and give it with `--accept-file` on every later `conflict`
    run, a check of a patch too. Never add a line on your own judgement. A file that ends in `.modgroups` is also taken.
    This is not the file of `release --accept-file` (task 13). `patch` doesn't read these files, so it can bring an
    accepted change back; to keep a record out of a patch, use a `leave-alone` line (task 15).

        sf-mod-check conflict --accept-file accepted.txt

    A line is `<record>:<losing plugin>:<winning plugin>:<field>[,<field>...]`; `#` starts a comment. The RESULT line adds
    `, <n> accepted entries shown apart`. A line or group that matches nothing gets a WARNING; an unreadable line or a
    missing file is exit 2.

8. Another load order or install: give the Plugins.txt, the Data folder and a report folder.

       sf-mod-check conflict --plugins "C:\Modding\MyProfile\plugins.txt" --data "D:\XboxGames\Starfield\Content\Data" --out conflict-report

9. Try a patch before installing it: put it in a folder of its own, add its line at the end of a copy of the
   Plugins.txt, and give the folder with `--extra-data` (its plugins win over the Data folder's).

       sf-mod-check conflict --plugins plugins-with-patch.txt --extra-data C:\MyBuild\out --out conflict-report-patched

10. A large load order on a PC with little memory: stop cleanly at a limit instead of slowing the PC.

        sf-mod-check conflict --max-memory 8 --log conflict-log.txt

    `--max-memory` takes a number of GB from 0.000001 to 1000000; anything else stops with exit code 2 and says so.

    If it stops at the limit (exit code 3, "RESULT: STOPPED (memory passed 8.0 GB ...)", no report written), the load
    order needs more memory than that: raise the number if the PC has it, or check a smaller load order. (The
    author's 148-plugin order peaks near 8.5 GB, so with 8 it sometimes finishes and sometimes stops.)
    `--quiet` leaves out the byline, progress and summary lines; `--verbose` prints the log on stderr.

11. `conflict` also runs the assets check (0.6.0) on every mod plugin in the load order, against the archives of every
    active plugin, the INIs' archive lists and loose files. The same options as `check` apply:

        sf-mod-check conflict --no-assets
        sf-mod-check conflict --ini "D:\MyGames\StarfieldCustom.ini" --language de

    The RESULT line then adds ", <n> missing assets (<s> scripts, <m> models)" when there are any (", <t> textures",
    ", <a> materials" and ", <d> sounds" are added when there are some, 0.14.0), and the report's "Missing assets"
    section lists each one with the plugin and the records or files using it. In conflicts.json, scripts and models
    are in `missingAssets` (`kind`: `script` or `model`), and materials, textures and sounds are in `missingFiles`
    (0.14.0, the same keys; `kind`: `material`, `texture` or `sound`). A mod's `.nif`, `.mat` or `.bnk` that can't be
    read, or a sound bank of an unknown Wwise version, is an assets-check note. Since 0.23.0 a sound event no loaded
    bank holds is kind `sound-event` in `missingFiles` ("1 sound event" in the counts).
    A missing file an override inherits (the version it overrides, in the last of its masters that has the record,
    names it too; often a vanilla record) isn't reported against the override; `inheritedAssetUses` counts those uses
    and `--log` lists them. If the assets step stops part way, the report is still written and conflicts.json's
    `assetsFailed` holds the reason (null when it ran to the end); `Errors` has a line for it too, which the RESULT
    line counts as an assets-check note, not a read problem. In `check`, the same failure is one `WARNING assets`
    line and the other checks still count.

12. `conflict` counts the archives the game would load, general (GNRL) and texture (DX10) separately, even with
    `--no-assets`. The game has 256 slots for each kind. Over that, `conflict` looks for BA2 Limit Fix (0.40.0) and
    reads its log. Read the RESULT line and tell the user what it says:

    - **", WARNING <n> general archives (over 256)".** The fix wasn't found, its log says it did not load, or its
      last log is from another game version. The report's recommended action is High and says which.
    - **", WARNING <n> general archives (over 256; BA2 Limit Fix not yet confirmed)".** The action is Medium. Ask the
      user to start the game once through SFSE, and then run `conflict` again.
    - **", <n> general archives (over 256, handled by BA2 Limit Fix)".** This is no warning. Don't tell the user to
      remove mods for it.

    The same three forms are used for texture archives. With the fix confirmed, more than 65535 of one kind is a
    warning again. To read the counts in a script, use conflicts.json's `archiveCounts` (`gnrl`, `dx10`, `slots`),
    `archiveLimitWarnings` (one text per registry over the limit, else empty) and `archiveLimitFix` (null unless a
    count is over 256; `state` is `notFound`, `unconfirmed`, `failed`, `otherVersion` or `confirmed`). Each archive is counted
    by its header type (GNRL general, DX10 texture), as the game does, so a GNRL archive named `- Textures.ba2`
    counts as general. An archive whose header can't be read isn't counted; `unreadableArchives` lists it (with
    `--no-assets` too).

13. Check a release zip before uploading it (0.7.0). The result is OK or FAIL; read every PROBLEM line first:

        sf-mod-check release MyMod-1.0.0.zip

    An add-on's zip goes together with its main mod's zip, so the add-on's plugin finds the main plugin and its scripts:

        sf-mod-check release MyMod-Addon-1.0.0.zip MyMod-1.0.0.zip

    The `basic` profile (default) fails only on what breaks the mod for a player. `--profile house` also fails on
    packaging rules (a root `README.md` with no mod name, more than one plugin in a zip, `.psc` sources in the zip,
    private files such as `PERMISSION.md`), which `basic` shows as WARNING lines. A patch whose master mod's scripts
    live in that mod's archive: `--master-archive "C:\Mods\MainMod - Main.ba2"`. To also find files the plugin uses
    that the zip lacks, give the reviewed DMMDeps v0.4.5 build (any other build is refused):
    `--dmmdeps C:\Tools\dmmdeps-fat.exe`. Every line has its rule in brackets; the README lists them.

    To confirm the release is the build that was tested, and that its archives hold every staged file (0.15.0):

        sf-mod-check release MyMod-1.0.1.zip --tested MyMod-1.0.0.zip --stage C:\Build\MyMod\Data

    `--tested <zip|ba2>` compares each compiled script by meaning (not by bytes) and each plugin byte for byte with the
    tested build; a difference is a REVIEW line (rule `tested`), expected only where something changed after the test.
    `--stage <folder>` is the folder the release was built from: a staged file in no archive and not loose in the zip
    is a PROBLEM (rule `stage`). For both, a file that only an Xbox or PlayStation archive holds is missing, and the line
    names that archive (0.36.1). A `--tested` file or `--stage` folder inside the game folder is refused (exit 2).

    To lint scripts whose sources don't ship in the zip, with papyrus-tools v0.16.3 and the Creation Kit's sources
    (0.15.0):

        sf-mod-check release MyMod-1.0.0.zip --papyrus C:\Tools\papyrus.exe --ck-sources "C:\Games\Starfield\Tools\ContentResources.zip" --psc C:\Build\MyMod\Scripts\Source --psc-import C:\Build\OtherMod\Scripts\Source

    `--psc <folder>` is the folder above the namespace folders; it is linted instead of the zips' `Scripts\Source`.
    `--psc-import <folder>` adds another mod's sources to the imports, after the vanilla sources. Both can be given
    more than once. Findings are WARNING lines (rule `papyrus-lint`) and never fail the release. Without `--papyrus`
    and `--ck-sources` one NOTE says the folders were not used; a folder that doesn't exist is exit 2.

    Before uploading a Bethesda Creation (PC, Xbox and PlayStation), add the Creations rules (0.10.0):

        sf-mod-check release MyMod-1.0.0.zip --profile creations

    It fails on INI, DLL, EXE, ASI or SFSE files, scripts that call SFSE plugins, masters not known to be on Creations,
    texture archives with no `_xbox.ba2` twin, and a zip over 2 GB (each zip is checked on its own). A PlayStation archive (`_ps.ba2`, 0.29.0) is a console copy like the Xbox one and needs no twin. It warns about other archives with no twin, PC-format sound, and
    `Debug.Notification` or `Debug.MessageBox` calls players would see (they show nothing on consoles). Since 0.43.0 it
    also warns (`console-log-text`) about a message (a box or a notification) that names the Papyrus log or the console
    and doesn't say PC. A script that calls an SFSE plugin and also calls `Game.IsPluginInstalled` is a WARNING, not a
    failure: confirm the guard. If that script tests only official plugins (Starfield, the DLC,
    `BlueprintShips-Starfield.esm`, `SFBGS###`, `sftaNN` and their `BlueprintShips-` files), it stays a failure
    (0.10.1). A master by another author that the user has seen on Creations for every platform: `--creations-master OtherMod.esm`. Never add
    one on your own judgement; ask the user.

    A mod built with sf-mod-build and `"xbox": true` writes the set to upload into a folder named `creations-out`
    (the plugin, the PC archive and the `_xbox.ba2` twin). Run this check on that folder, not on the PC test zip, which
    has no Xbox archive: `sf-mod-check release creations-out --profile creations`.

    To check a build before it is zipped, or a Creation built from several parts (0.15.0), give the inputs as
    `release <zip|folder|ba2|plugin>...`:

        sf-mod-check release C:\Build\MyMod\Data "C:\Build\MyMod - Textures.ba2" --profile creations --size-total

    A folder is read where it is (nothing is written into it); loose `.ba2` and plugin files are checked together as
    one package named `loose files`. The zip-only rules (`one-plugin`, `root-md`) skip them, with one NOTE (rule
    `not-a-zip`). `--size-total` counts every input of the run as one Creation for the 2 GB rule; it needs
    `--profile creations` (otherwise exit 2). A folder inside the game folder, or two loose files of the same name,
    is exit 2.

    To accept one known finding, such as a script that another author's plugin names and that ships nowhere
    (0.15.2):

        sf-mod-check release MyPatch-1.0.0.zip --accept script-missing:OtherMod.esm:OtherMod:Toggle
        sf-mod-check release MyPatch-1.0.0.zip --accept-file known-gaps.txt

    An entry is `<rule>:<plugin>:<detail>`: one of the rules `script-missing`, `model-missing`, `mesh-missing`,
    `texture-missing`, `material-missing`, `sound-missing`, `face-missing`, `sound-event-missing` and
    `sound-bank-manifest-missing`; the plugin's file name; and the script's name (for `script-missing`), the event's
    GUID in braces (`sound-event-missing`) or the missing file's path. Case doesn't matter, and wildcards aren't
    allowed. The finding still prints, as an `ACCEPTED [rule] ...` line naming the entry, and no longer counts toward
    FAIL. An entry that matches nothing is a `WARNING [accept]` line. A malformed entry, or an `--accept-file` that
    can't be read, is exit 2. The file holds one entry per line; `#` starts a comment, so an entry whose detail holds a `#` goes in
    `--accept` instead. Accept only a finding the
    user has looked at and agreed is a known gap; never add an entry on your own judgement.

    `--editorid-prefix <prefix>` and `--editorid-exceptions <file>` (0.31.0) run the same EditorID prefix check as
    `check` on every plugin in the zips: a record to rename is a `PROBLEM [plugin-check]` line in every profile, each
    plugin's counts a NOTE, and an exceptions line that no plugin of the run matched is one WARNING.

        sf-mod-check release MyMod-1.0.0.zip --editorid-prefix Abc --editorid-exceptions keep-names.txt

    `--moved-since <older build>` (0.31.0; a plugin, a .zip, .7z or .rar, or a folder) compares each plugin with the
    older build's plugin of the same file name and lists every own persistent reference that kept its FormID but
    moved (more than 0.01 m, a rotation axis by more than 0.01 radians, or to another cell, except when the persistent flag flipped, the reference stays in the same world and one build has it under that world's persistent cell) as a `WARNING [moved-ref]`
    line, because a save that has seen the reference keeps its old place. `--moved-as-problem` makes them PROBLEMs.
    Each plugin gets a NOTE with the counts; a plugin the older build lacks is a NOTE; when no release plugin pairs with the older build (0.31.1) it is one finding at the requested level (a release with no plugin at all gets a NOTE, 0.36.0). Tell the user to give a moved
    reference a new FormID, or to test on a character that never loaded the mod.

        sf-mod-check release MyMod-1.1.0.zip --moved-since MyMod-1.0.0.zip --moved-as-problem

14. Look over a downloaded mod before installing it (0.8.0). The report goes next to the download unless `--out` is
    given; open the `.html` file:

        sf-mod-check triage "C:\Downloads\SomeMod-1.2.zip"
        sf-mod-check triage "C:\Downloads\SomeMod-1.2.7z" --out C:\Reports
        sf-mod-check triage "C:\Games\MO2\mods\SomeMod"
        sf-mod-check triage SomeMod.esm --game "D:\XboxGames\Starfield\Content"

    `--game` takes the game's folder, its `Data` folder, or (Game Pass) its `Content` folder; without it Steam's usual
    folder is used, and with no game found nothing is compared with the game (the report says so). For DLLs,
    `--manalyze C:\Tools\manalyze\manalyze.exe` also runs Manalyze with offline plugins only (never VirusTotal). Read
    the LOOK lines first; summarise them for the user as "worth a look", never as faults or as proof of harm. A mod
    with no plugin (only sounds, textures or meshes, say) has nothing for `check`: the Plugins section says so, and
    the Files and Replaces vanilla sections are the ones to read. When the input and the current folder are both inside
    the game's install, triage writes nothing there and asks for `--out` (exit 2).

    Since 0.32.0 the Replaces vanilla section also says what each replaced game file changes and what names it. Read
    the tables "Replaced files compared with the game's copy" (same bytes, same text, text differs with the lines
    added and removed, differs, or not compared with the reason), "Lines the mod adds and removes" (cut at 200 lines
    per file; a `cut` row counts the rest) and "Records and files that name the replaced files" (records of the
    game's official masters and the mod's own plugins, with the field; the game's animation files and the mod's own
    files; at most 50 rows per file). In the JSON they are in `tables` under the same titles. Use them instead of
    `ba2 extract` plus a hand diff. Report what they show as reach ("12 doors use this graph"), not as harm, and pass
    on the "Not traced" sentences as they are: sounds (by ID), textures (through materials), `.mesh` files and other
    models aren't traced, so "no record names it" there doesn't mean nothing uses it. The search reads the official
    masters raw and adds 10 to 20 seconds.

    Since 0.32.0 a mod that ships `.swf` or `.gfx` menu files also gets the section "Menu files (SWF)". Read the
    tables "Menu files read" (stored how, version, frame rate, and against the game's copy at the same path: same
    bytes, same when unpacked, differs with the bytes that differ, new, or not compared), "Names only one copy has"
    (class, symbol, imported file and string names, up to 200 per file and side) and "Network names in menu files"
    (`URLLoader`, `Socket`, `navigateToURL`, web addresses, the UseNetwork flag, each with "In the game's copy"). Use
    them instead of extracting the SWFs and diffing strings by hand. A network name the game's copy has too is the
    game's own (the main and mission menus hold `URLLoader` and `URLRequest`); one it lacks is a LOOK worth reading,
    not proof of network use. The names come from the code's constant pool, not a decompile.

15. Build a conflict patch (0.9.0). The user added two mods and `conflict` says one undoes part of the other: build a
    patch for the conflicts that involve them, read the report, check the patch, then have the user install it with
    their mod manager at the end of the load order:

        sf-mod-check patch --only NewModA.esm,NewModB.esm
        sf-mod-check conflict --plugins sf-mod-check-patch\Plugins-with-patch.txt --extra-data sf-mod-check-patch
        sf-mod-check check sf-mod-check-patch\ConflictPatch.esm

    The second and third commands need the mods in Data (they work after `patch --vortex-loadorder` alone). After
    `patch --vortex-modlist` or `patch --mo2`, have the user install the patch first, then run `conflict` again with the
    same options (with Vortex, on a new export).
    Without `--only` it patches every conflict in the load order. Read `sf-mod-check-patch\patch-report.md` with the
    user. Since 0.22.0, when one plugin removed entries from a quest stage's log entries or an objective's targets and
    the other plugin changed the same list, the merge is the same as before (no Choice row) and the report adds one
    NOTE line naming the list and both plugins; the user should check that quest in the game. "Choices" are fields both mods changed. A list there says "merged entry by entry" (both mods' entries are
    kept, so usually nothing to choose; if the user wants one mod's whole list instead, add
    `--pick <FormKey>:<Field>=<plugin>` for it). For any other field the winner's value is kept unless the user wants the other one,
    then run `patch` again with the `--pick` line the report prints for it (or keep such lines in a file for
    `--choices <file>`, 0.41.0), for example
    `--pick 0012AB:Starfield.esm:Value=NewModA.esm`. Two picks that name different plugins for the same field or record
    stop the run (exit 2). Since 0.13.0 a field pick works on any field: it can also keep
    one plugin's value where the patch would forward another mod's change, or add a record with no lost change (for
    example `--pick 0012AB:Starfield.esm:Water=Starfield.esm` keeps a worldspace's water as the game ships it when a
    mod filled it). Use it only when the user asks for that value. "Not built" records (scenes and
    dialogue branches; cells, worldspaces, placed objects and navmeshes are built since 0.13.0,
    dialogue topics and lines since 0.19.0) are done by hand, in the Creation Kit; give the user the report's list. The navmesh info map (NAVI)
    is listed there too but must not be copied by hand. The `conflict` run on `Plugins-with-patch.txt` still lists
    those records, Choices that kept the winner's value, and harmless lost changes (only a reorder, letter case or
    undocumented fields; letter case includes a file name stored as raw bytes since 0.13.0), which `patch` leaves alone by design. Exit 1 means the read-back
    found a difference: since 0.37.1 no patch is written and an old one stays as it was, so tell the user that no new patch
    was made. Exit 2 with `RESULT: OK` or `RESULT: INCOMPLETE`
    (0.36.1) means the patch is good but some records are left for the user to do by hand (`<n> to do by hand`: give them the report's "Not built" list),
    or some plugins couldn't be compared in full, such as a localized plugin without its string files (`<n> plugins not fully compared`: a lost change may be missing; give
    them the report's "Not fully compared" list). Other options: `--plugins`, `--mo2`, `--profile`,
    `--data`, `--extra-data` (a folder only, no archive), `--max-memory`, `--log` as for `conflict`; `--out <folder>` (never the Data folder, the
    `--extra-data` folder or an MO2 mod or Overwrite folder; with `--mo2` the user adds the patch in MO2 with Create
    empty mod, as the patch report says); `--name
    <Patch.esm>` (default `ConflictPatch.esm`); since 0.30.0 a `--name` that is another mod in the load order (not an
    older patch: its author isn't `sf-mod-check patch`) is refused with
    exit 2 and `RESULT: CANNOT BUILD (--name <name> is another mod in the load order)` (with no `--name`: `the
    patch's default name ConflictPatch.esm is another mod ...`), so ask the user for another name (the message
    suggests a free one), or whether it is their own patch saved again in another program, which they delete or
    move; one whose header
    can't be read stops with exit 2 and `RESULT: CANNOT BUILD (the plugin <name> in the load order can't be read)`,
    so ask the user to close the program that has it open or to replace a damaged copy. Run it again after any of the patch's masters is added, removed or
    updated. `--include-official` (off by default; not with `--only`) also restores changes one official plugin loses
    to another; use it only when the user asks, since `conflict` never lists those losses and can't show them restored.

    To keep the user's choices (0.41.0), write them in a text file and give it on every run: `sf-mod-check patch
    --choices choices.txt`. A line is `<FormKey>=<plugin>`, `<FormKey>:<Field>=<plugin>` or `<FormKey>=leave-alone`
    (the record stays out of the patch); `#` starts a comment. `--pick` wins over the file. A line that matches nothing
    gets a WARNING; a line that can't be read, or two lines that decide the same thing, are exit 2 and nothing is
    written. Add a line only for what the user chose. `patch-decisions.json` in `--out` has a ready-made line for each
    value the patch didn't take. `patch check` doesn't read the file.

16. Compare two versions of a mod (0.11.0): two downloads, two folders, a download and a folder, or two plugins.
    Give the old version first:

        sf-mod-check diff "C:\Downloads\SomeMod-1.0.zip" "C:\Downloads\SomeMod-1.1.zip"
        sf-mod-check diff OldCopy\SomeMod.esm SomeMod.esm --json --out diff.json

    To read the result, use the exit code and the last stdout line: exit 0 and `RESULT: NO DIFFERENCES (...)` mean
    the two versions are the same (noise only), exit 1 and `RESULT: DIFFERENCES (...)` mean they differ, and exit 2
    and `RESULT: CANNOT DIFF (...)` mean it couldn't compare them (the message above it names the file and the fix).
    The RESULT line counts the plugins, records and files, for example
    `RESULT: DIFFERENCES (1 plugin compared, 1 changed, 0 added, 0 removed; records: 2 added, 1 removed, 3 changed, 0 renumbered, 0 noise; files: 1 added, 0 removed, 3 changed)`.
    For the details, read the JSON (`--json --out diff.json`; its shape is in section 6 under `diff`).
    Exit 0 means no differences, 1 differences, 2 bad input. Records whose bytes differ but whose fields are all
    equal are counted as noise, which is no difference (exit 0 when only noise differs). A change in a field Mutagen doesn't
    read is a difference since 0.37.0, named by its field type (`MDOB`, `REFL`, `XLLD`, `XTV2 traversal flags`); scripts and script properties
    are matched by name, so a new order alone is noise. `--data` gives the game's Data folder (default: Steam's
    usual one, for master EditorIDs), `--quiet`, `--verbose` and `--log <file>` work as for `check`. `--out` and `--log` never take a plugin, archive
    or script name, an input, or a path inside an input folder, and they must be different files. The report groups placed objects by cell and lists leveled-list
    entries added and removed and base-object swaps. For two mods it also compares the loose files (SHA-256), each
    archive's files (paired by name, hashed as stored) and changed scripts (objects, states and functions by name,
    never code); any file difference counts as a difference. Since 0.31.0 each plugin's own persistent references that
    kept their FormID but moved are listed under "persistent references moved" (a save that has seen one keeps its old
    place). Long text lists are cut short; `--all` lists every row (the JSON always does). Two limits stay with both: 200 detail
    lines of a changed record, and 300 characters of a value (2,000 in the JSON). `--max 0` (0.37.1) lifts these too, in the text and in
    `--json`. A value with parts of its own that is more than three levels deep in another value (a condition of an added quest stage)
    shows only as its type's name in every run; `find --full` shows it. Without `--max 0` the text says `... and <n> more detail lines (--max 0 lists them all)` and `... (<n> more characters)`, and
    a changed record in the JSON has `cut_short`. Another number needs `--raw` or `--renamed` (exit 2):

        sf-mod-check diff OldCopy\SomeMod.esm SomeMod.esm --all --out diff.txt

    `--raw` (0.37.1) compares two plugins byte by byte instead. It names each subrecord that differs and compares each link by the
    record it names, so a link that only follows a new master order or a new FormID is no difference. The new order or FormID itself
    is one (exit 1). Compression, order, form versions and version control bytes are listed apart and give exit 0.
    A master that is full beside one plugin and light beside the other is named (`master_types` in `--json`). Identical files can
    then differ, because the same number names another record.
    A FormID in data that Mutagen keeps as plain bytes (a ship arrival's XSAD) is compared as a number, so one that kept its number
    under another master order counts as the same. `--type <SIG>`
    compares only one record type and not the plugin header, and `--max <n>` cuts the lists (default 20,
    0 = cut nothing). `--copies` compares records copied into the new plugin under new FormIDs with their originals, paired by type and
    EditorID: `--prefix <text>` is what the copies' names have in front, `--pair <old>=<new>` gives one pair, and `--only-pairs`
    compares nothing else. Exit 2 also means that something wasn't compared (`RESULT: NOT COMPLETE (...)`):

        sf-mod-check diff OldMod.esm MyMod.esm --raw --copies --prefix My

    `--renamed` (0.38.1) compares two builds after the plugin or its records were renamed. Records are matched by FormID, and each
    `--map <old>=<new>` names an expected rename (a plugin, an EditorID prefix that ends in `_`, a script namespace that ends in `:`, or
    any other text), which is then no difference. An old name that is still there is one. The GUESSES it lists are never used to
    compare anything, so check each one. Like plain `diff`, it says nothing about bytes that differ in a record whose fields are all
    equal (`--raw` is for those). `--max` and exit 2 are as for `--raw`:

        sf-mod-check diff OldMod.esm NewMod.esm --renamed --map Old_=New_ --map "Old Mod=New Mod"

    Check a plugin a Mutagen-based tool wrote for the data Mutagen loses (found on 0.54.4; 0.55.0 loses the same fields) (0.15.0; the same check as the
    `release` command's `mutagen-gap` rule):

        sf-mod-check gap out\MyMod.esm --masters-dir out

    Masters are looked for in the plugin's own folder, each `--masters-dir` in order, then `--data`. `--quiet`
    drops the byline and, when there are errors, the WARNING lines; `--verbose` and `--log <file>` work as for `check`.

17. Tell whether a conflict patch is still up to date (0.15.0). It reads the `patch-sources.json` that `patch`
    wrote beside the patch, compares it with the load order as it is now, and changes nothing:

        sf-mod-check patch check sf-mod-check-patch\ConflictPatch.esm --plugins "%LOCALAPPDATA%\Starfield\Plugins.txt"
        sf-mod-check patch check sf-mod-check-patch\ConflictPatch.esm --plugins sf-mod-check-patch\Plugins-with-patch.txt --extra-data sf-mod-check-patch --json check.json

    Use the second form before the patch is installed, and only when the mods are in Data (not for a patch made with
    `--vortex-modlist` or `--mo2`). Read the exit code and the last stdout line: exit 0 and
    `RESULT: UP TO DATE` (`RESULT: NOT CHECKED (the patch isn't in the load order; nothing was checked)` with exit 2 when the patch isn't active; before 0.29.0 that was exit 0),
    exit 1 and `RESULT: REBUILD (n reasons)` (run the same `patch` command again, or follow the `[moved]` or
    `[duplicate]` advice), exit 2 and `RESULT: CANNOT CHECK (...)` (the message above it names the file and the fix;
    no `patch-sources.json` beside the patch means it was made before 0.15.0, so make it again). The lines before
    it are `LEVEL [rule] text`: PROBLEM `[removed]`, REVIEW `[moved]`, `[updated]`, `[new-editor]`, `[duplicate]`,
    `[old-version]` and `[patch-changed]`, NOTE `[updated]` and `[patch-off]` (section 6 says what each means).

18. Look up one record (0.16.0): its FormKey, type, the plugin that defines it, the plugin that wins it in the load
    order, and its main fields. Use it instead of writing a program to read a plugin. Read only:

        sf-mod-check find CityNewAtlantisLocation --type LCTN
        sf-mod-check find 01295A:Starfield.esm --json
        sf-mod-check find 0001295A --plugins "%LOCALAPPDATA%\Starfield\Plugins.txt"

    The record is an exact EditorID (letter case ignored, no partial match), a FormKey, or a console FormID (8 hex
    digits; it depends on the load order, so prefer the FormKey in anything you write down). `--plugins`, `--data`
    and `--extra-data` give the load order as for `conflict`. Read the exit code and the last stdout line: exit 0 and
    `RESULT: FOUND n record(s)`, exit 1 and `RESULT: NOT FOUND (...)` (the `HINT:` line before it names the load
    order searched; check the spelling, or the mod isn't in that load order), exit 2 and `RESULT: CANNOT CHECK (...)`.
    With `--json`, stdout is one JSON object (section 6) and nothing else.

    For a plugin outside Data whose masters are outside Data too (0.16.1), give the plugin and the folders that
    hold its masters, with no Plugins.txt. With no record, it lists every record in the plugin (at most `--max`,
    default 100; `--max 0` = all) and ends with a summary of all of them:

        sf-mod-check find --plugin "C:\Downloads\SomePatch\SomePatch.esm" --masters-dir "C:\Downloads\SomeMod"
        sf-mod-check find 1E3F4D:Starfield.esm --plugin "C:\Downloads\SomePatch\SomePatch.esm" --masters-dir "C:\Downloads\SomeMod"

    Three views (0.20.0) replace a throwaway program or SFSearch for most lookups; each works in a load order and
    with `--plugin`, and they combine:

        sf-mod-check find CityNewAtlantisLocation --full      # every nested value, as an indented tree
        sf-mod-check find 2B3DA2:Starfield.esm --versions     # every copy and what each changes against its base
        sf-mod-check find CityNewAtlantisLocation --refs      # records whose winning copy points at it

    `--refs` counts winning copies only (SFSearch's `refs2` also lists copies a later plugin overrides), lists at most
    `--max` records (default 100, 0 = all) and takes about two minutes in a whole load order. `--versions` and
    `--refs` need a record (exit 2 with the `--plugin` listing). With `--json` each match gains `tree`, `versions`
    or `refs`, only with its flag.

    Since 0.42.0 a block of packed data (`REFL` and the like) prints by name in `find`, and `--where` and `--fields`
    take its names (task 48b).

    Two more (0.22.0), also in a load order and with `--plugin`:

        sf-mod-check find SomeTopic --full                    # on a DIAL: a `lines:` block, one entry per INFO
        sf-mod-check find 001736:Starfield.esm --layout       # the winning copy's subrecords in file order

    `--full` on a DIAL adds its INFOs after the tree: each INFO's FormKey, EditorID and winning plugin, and each
    response's number (its place in the INFO, from 1), text and emotion and face fields (text cut to one line; at most
    200 INFOs in text, 2,000 in JSON). On an INFO the tree already shows `Emotion`, `EmotionOut` and
    `Animation.FaceArchetype`. With `--json` a DIAL match gains `infos` (`total`, `records`, `notShown`, `unreadable`).
    Each record has `formKey`, `editorId`, `winner` and `responses`, and when they apply `sharedFrom` (the INFO whose
    lines it uses), `deleted` (its winner deletes it) and `linesFrom` (the winner is a partial form with no lines, so the
    responses shown come from this earlier plugin).
    `--layout` reads the record's raw bytes: a heading (type, stored FormID, form version, flags, size, subrecord
    count), then one line per subrecord (offset, signature, size, a short preview: text of at most 48 characters or
    the first 16 bytes). A damaged record lists the subrecords before the bad spot and a `problem:` line. With `--json` each
    match gains `layout`. With the `--plugin` listing, `--type QUST --layout` surveys every quest's layout. Since 0.24.0
    a read failure part way through a file marks only the records the walk never reached, and a record one plugin holds
    twice shows its first copy with a `note:` line (the other copies' offsets; `--json` `otherCopies`).
    `--raw-diff` (0.31.0) compares a copy byte for byte with the copy it overrides (the winning copy, or with the
    `--plugin` listing the plugin's own copy; against the latest earlier copy among its plugin's masters):

        sf-mod-check find --plugin MadeMod.esm --raw-diff --type MISC   # do the overrides change only what was meant?

    Each match gets a `raw diff (<plugin> against <base>):` line (`identical byte for byte`, or the count of changes
    and their signatures), then one line per change: `changed <SIG> at <old offset> -> <new offset>, <size> bytes,
    <n> differ from byte <k>` (or `<old> -> <new> bytes`), `added <SIG> at ...`, `removed <SIG> at ...`, and
    `header flags|form version <old> -> <new>` (the Compressed flag is ignored). Repeated subrecords pair as lines in a
    text diff. No value is printed (use `--layout` or `--full`). A `note:` warns when the two plugins number their
    masters differently (FormIDs in fields can differ in bytes then). The listing adds one line before RESULT:
    `raw diff: N overrides compared, I identical, D differ (records per subrecord type: ...)`. `--json`: each match
    gains `rawDiff` (`status` is `identical`, `differs`, `adds`, `no-base` or `not-compared`; `changes` holds `kind`,
    `signature`, `oldOffset`, `newOffset`, `oldSize`, `newSize`, `firstDifference`, `bytesDiffering`); a listing
    gains `rawDiffSummary`. Refused with `--where`, `--editorid-match` and `--fields` (exit 2).
    `--navmesh` (0.31.0) reads a navmesh (NAVM) or navmesh info map (NAVI) raw (the winning copy, or with the `--plugin`
    listing the plugin's own copy; in a listing only navmesh records get a block, in a lookup any other record gets one
    `navmesh (<plugin>): not shown: ...` line, exit 0):

        sf-mod-check find --plugin MyMod.esm --navmesh --type NAVI   # how many navmesh-index entries, and whose?
        sf-mod-check find <navmesh FormKey> --navmesh               # vertices, triangles, links, parent, grid

    A navmesh prints `navmesh (<plugin>, NVNM <n> bytes): version <v>, pathing cell CRC 0x<hex>, parent cell <FormKey>`
    (or `parent world <FormKey>, grid X <x>, Y <y>`), a counts line (vertices, triangles, edge links, door links, cover,
    cover triangle maps, waypoints, grid), a `by file:` line (the files the edge and door links point into) and a
    `parts (offset, bytes):` line. A navmesh info map prints `navmesh info map (<plugin>): version <v>, <n> entries
    (NVMI)[, <k> fit the known layout][, precomputed paths ..., road markers ...]`, then entries by the file of their
    navmesh, the island, interior, exterior, traversal and link totals, a `note:` for navmeshes with more than one entry
    and a `problem:` for entries that don't fit. The layout is xEdit's Starfield definition (Mutagen agrees up to the
    grid bounds); values show only for a part that fits it to its last byte, else `doesn't fit the known layout: <why>
    (at byte <k>)`. No coordinates or raw bytes. The listing adds `navmesh: N navmeshes read (F fit the known layout;
    V vertices, T triangles); M navmesh info maps (E entries, G fit)[; U couldn't be read][; D deleted (no data)]`
    before RESULT; a copy marked deleted prints `deleted (the record is marked deleted, so it has no navmesh data)`. `--json`: each match gains
    `navmesh` (`kind` `NVNM` or `NAVI`; NAVI `entries` up to 5,000 with `navmesh`, `fits`, counts, `island`, parent);
    a deleted copy has `deleted: true`; a listing gains `navmeshSummary` (with `unread` and `deleted`). Since 0.32.0, in a
    lookup, a partial winning copy with no NVNM (or no NVMI entries) is read from the newest earlier copy that holds them,
    with a `note: the winning copy in <plugin> is a partial form with no NVNM, so the game keeps this earlier copy's` line
    (`--json`: `partialWinner`). Refused with `--where`, `--editorid-match` and `--fields` (exit 2).
    Since 0.44.0 a lookup also prints `the partial form in <plugin> sets: <fields>` for each partial copy, with `not
    known whether it sets: <fields>` when the file can't tell (`--json`: `partialForms`, each with `plugin`, `sets`,
    `unreadable` and `inDoubt`).
    `find` limits lists, lines and values, and since 0.37.1 `--max 0` lifts these limits (a listing then also
    lists every record). To get every value whole, run `--full --max 0`. Text: `... and <n> more ... (--max 0 shows them all)` where a
    list stops, `... (<n> more characters)` where a value stops, and one line
    `note: long values are cut short ("..."); --max 0 shows them in full`. `--json`: a match has `cutShort` (`values`,
    `entriesNotShown` by field, `seeAll`) when a limit cut its `fields`, `entries`, `tree`, `infos`, `layout`, `rawDiff`, `navmesh`
    or `versions`, and with `--where` it is beside `matches`. **The record lists of `--refs`, `--stage-checks`, `--template-chain` and
    `--npc-names` get no `cutShort`, although they stop at 100 without `--max`: compare their counts.** These are `total` with
    `listed` (`refs`, `stageChecks`), `levelCount` with `levels` and `sourceCount` with `sources` (`templateChain`), and `npcCount`
    with `npcs` and `notNpcCount` with `notNpcs` (`npcNames`).
    Short in every run, with no `cutShort`: bytes and a list inside another value without `--full` (`Conditions=(3 entries)`); in
    `--versions`, a value with parts of its own more than three levels deep in another value (only its type's name); a `--layout` preview
    (its `size` is the whole value's); a call inside another call in `--stage-effects` (300 characters, then `...`); the text
    of a dialogue line or message in `--stage-checks` (90, then `...`). `--from` doesn't take `--max`: look that record up alone with `--max 0`.
    In `--full` and `--where`, a location's `Radius` (a whole number in some records and a fraction in most) is shown as it is
    stored, and a worldspace's object bounds are in the file's own units.
    When `--full` text stops at 2,000 lines, its last line also names `--stages` for a quest.

    **A quest's stages and objectives (0.30.0)**, in a load order or with `--plugin`. Use it instead of reading a
    quest's stages out of the `--full` tree or decompiling its fragments:

        sf-mod-check find MyQuest --stages
        sf-mod-check find MyQuest --stages --json

    In place of `fields:` it prints `stages: n (from the winning copy in <plugin>[, which overrides <plugins>])` (0.31.1: when the winning copy is a partial form, the stages, objectives and script data come from the newest full copy, or partial copy that holds them, and the text names it; `--json` `stages` adds `winnerPartial`, `stagesFrom`, `objectivesFrom`, `scriptsFrom`),
    each stage (index, flags) with its log entries (numbered from 0 in the stage: flags, text, note, conditions),
    then `objectives: n`, each with its flags, display text, targets (alias, flags, keyword, conditions) and
    `changed by stage n (log entry n): shows it` lines in stage order. A log entry with a stage fragment gets a
    `fragment <script>.<function>: sets stage 20; shows objective 10` line, read from the compiled `.pex` (loose,
    then the load order's archives, last-loaded first; the game uses a loose script first when `StarfieldCustom.ini`
    sets `bInvalidateOlderFiles=1`). A call is read only when its quest (itself, or a quest property the record fills)
    and its number (a constant in the code; a number held in a property is never read) are known without running the game (a value picked on one branch of an `if` or in a loop is not); any other call is listed as "a call sf-mod-check can't read the value of"
    with the reason, and a missing script or function is a `can't be read:` line. A call inside an `if` is listed as
    if it always ran. Other objective calls (`CompleteAllObjectives`, `FailAllObjectives`, `SetObjectiveSkipped` and
    any other `SetObjective...`) are shown as written (`calls CompleteAllObjectives()`; JSON `otherCalls`) and not
    added to `changed by`. Never fill such a gap with a guess:
    tell the user what sf-mod-check couldn't read. A fragment for a log entry the stage lacks is shown under the stage
    (`for log entry n, which stage n doesn't have`, or `a second fragment for log entry n`); a fragment of a stage the quest lacks never runs and is left
    out. Calls in other scripts (aliases, scenes, other quests) are not followed. `--full`, `--versions`, `--refs`
    and `--layout` still add their blocks. Refused with exit 2 and `RESULT: CANNOT CHECK (...)`: a record that isn't
    a quest, `--type` other than QUST, `--plugin` with no record, `--where`, `--editorid-match` and `--fields`. With `--json` each
    match gains `stages` (section 6).

    Masters are looked for in the plugin's own folder, then each `--masters-dir` in order, then `--data` (Steam's
    Data by default); a master in none of them is exit 2. `--plugin` with `--plugins`, `--mo2` or `--extra-data`,
    and `--masters-dir` without it, are exit 2. A list field prints its count and then one `      - ` line
    per entry (at most 50); a condition reads `[OR ]Function(parameters) operator value (run on ...)`.

19. Dialogue coverage for one NPC (0.21.0): the lines an NPC can speak, by type, and the types it lacks next to
    another NPC. Read only:

        sf-mod-check lines Companion_SarahMorgan
        sf-mod-check lines MyNpc --compare Companion_SarahMorgan
        sf-mod-check lines 000801:MyMod.esm --plugin "C:\Downloads\MyMod\MyMod.esm" --type "Combat / Hit"

    The NPC is an EditorID, FormKey or console FormID as for `find`; the load-order options are the same too. Lines are
    found by speaker, by a condition naming the NPC (`GetIsID`, also on its quest or dialogue group), by a quest alias
    or scene alias it fills, and (listed apart as shared) by its voice type. `--compare <NPC>` adds that NPC's counts
    and marks the types this NPC has no line of as `missing`: those are the kinds of line still to write. Each line
    says whether its voice and lip files exist (`--no-files` skips that). `--max` (default 200, 0 = all) limits the
    list, never the counts; `--json` prints one object. Since 0.24.0 conditions joined with OR are read as a group: `GetIsID`
    of another NPC OR `GetIsAliasRef` of an alias this NPC fills still counts for this NPC. Exit 0 found, 1 NPC not found, 2 couldn't run (a `--compare`
    NPC that isn't found, a name that is another kind of record, several NPCs with one EditorID, or a `--plugin` plugin whose dialogue can't be read in full is 2). A whole load order takes about 45 seconds.

20. A plugin's voiced lines as a Creation Kit style list (0.21.0), for voice tools such as Starfield Voice Cloner:

        sf-mod-check voice-lines "C:\Downloads\MyMod\MyMod.esm" --out MyMod-lines.tsv

    Columns, in this order: `VOICE TYPE`, `FILENAME` (8 upper-case hex digits, top byte `00`, no extension),
    `RESPONSE TEXT`, `FACE`, `SCRIPT NOTES`, `SEX`, `FULL PATH`, `INFO`, `RESPONSE`; tab-separated, CRLF,
    Windows-1252 unless `--utf8` (Voice Cloner reads cp1252 by default, so a `--utf8` file needs `SVC_EXPORT_ENCODING=utf-8` set on the Voice Cloner side). One row per voice type and file number; player lines and lines that link a SharedDialog
    line are left out (a shared line gets the voice types of the lines that link it, before its dialogue group's and quest's lists); a line with no voice type gets a NOTE (give `--voice <EditorID>` to name one); a voice type name that isn't one folder name gives no rows and a WARNING (a `--voice` one is exit 2). Messages go to stderr, the list
    to `--out` or stdout. Exit 0 written, 2 couldn't run (also when the plugin's dialogue, a master's quests, form lists or placed actors, or the scenes of a master whose topics it adds lines to, can't be read in full, or `--out` is the plugin or a master).
    Voice types come from the line's own conditions, else its speaker or alias, else its dialogue group's, else its quest's.

21. List or extract files from a BA2 archive (0.22.0), for example one voice file of a mod or of the game:

        sf-mod-check ba2 list "C:\Mods\MyMod - Main.ba2" "scripts\*"
        sf-mod-check ba2 extract "C:\Mods\MyMod - Main.ba2" "scripts\mymod\*.pex" --out C:\Work\out

    `ba2 extract --force` writes over files that exist, and `ba2 extract --max-size <GB>` sets the most it may write.
    Exit codes of `ba2 extract`: 0 = every matching file was written, 1 = some were not, 2 = it could not run or no file
    matched.

    `list` prints each file's unpacked size, how it is stored (`stored`, `zlib`, `lz4`, `texture`) and its name, then
    `RESULT: n of m files listed (GNRL|DX10)`; exit 0, 1 (nothing matched) or 2. `extract` writes the files the pattern
    matches under `--out`, keeping the archive's folders; the pattern is an exact name or a glob (`*` any characters,
    folders included; `?` one; case and `/` versus `\` don't matter). A file from a texture (DX10)
    archive is written as a complete `.dds` file with a rebuilt DX10 header (0.36.0; before, exit 2), and `list` gives
    that file's size. It never leaves `--out` (names with `..`, rooted, drive or
    network paths, reserved Windows names or links are refused), never overwrites a file without `--force`, and stops
    with exit 2 before writing anything if the files add up to more than `--max-size` GB (default 2). Exit 0 all written,
    1 some refused or failed, 2 could not run. Game archives are the game's: extract only what you need for a test and
    never publish it.

22. Report the voice files' formats (0.23.0), for example before sending a mod's voice files to a tester:

        sf-mod-check voice-format "C:\Mods\MyMod\MyMod.esm"
        sf-mod-check voice-format "C:\Mods\MyMod - Voices.ba2"

    It takes plugins, `.ba2` archives or folders and prints, per input, the count of `.wem` files by codec, channels and
    sample rate (from each file's header, with an example path), and how many have their `.ffxanim` lip file in an
    archive, loose or nowhere, ending in `RESULT: REPORT (...)`. It is a report: it never prints a WARNING or ERROR and
    never judges a rate (the game ships 32, 44.1 and 48 kHz). Exit 0 report written, 2 could not run. Reading is
    bounded (4 KB per stored file, 64 MB per compressed entry) and a damaged archive or file is a line, not a crash.

23. Read and check an NPC's or a quest's conversations (0.24.0). Read only:

        sf-mod-check scenes Companion_MyNpc
        sf-mod-check scenes MyQuest --out MyQuest-scenes.md
        sf-mod-check scenes 000801:MyMod.esm --plugin "C:\Downloads\MyMod\MyMod.esm" --max 0

    The argument is an NPC (its scenes: those where a quest alias it fills speaks, plus scenes they jump to in the same
    quests) or a quest (all its scenes), as an EditorID, FormKey or console FormID; the load-order options are those of
    `lines`. The output is Markdown: one section per scene (when it can start), each part as the NPC's lines or a table
    `You say | <NPC> answers | Then`. "Then" is one of: The conversation ends. / Back to these choices. / Back to part N.
    / On to part N. / Goes to <scene> (part "<name>"). / Back to the talk menu. / The scene ends. Then come `## Problems`
    (rule lines plus one HINT per rule), `## Remarks` when there are any, and one stage table per quest
    (`Stage | Author's note | Set by | Needed by`; a stage something sets that the quest lacks says "(no such stage)").
    The talk menu is found by counting jumps (a jump to any part counts; a tie goes to the scene no other tied scene
    enters before its choices); `--hub <scene>` names it when the guess is wrong.
    Rules: `scene-phase-missing` (ERROR: a line starts a scene at a part name it doesn't have; letter case doesn't
    count, spaces do; the message suggests the part whose name matches with spaces and case ignored; it runs in `check` too),
    `scene-no-exit` (WARNING), `stage-gate-unset` (WARNING, NOTE when scripts can't be read or a SetStage number is worked
    out at run time), `stage-set-unchecked` (NOTE) and `scene-topic-unused` (WARNING). The stage and topic rules cover only
    the plugin that adds the quest or topic and never an official plugin, so a vanilla NPC shows no stage table.
    With `--plugin`, 0 scenes or an empty `stages` often means that a master has them: read `remarks` (since 0.37.1),
    which names the file to give to `--plugin` instead, or `find <quest> --stages` for an official quest.
    `--max <n>` (default 50, 0 = all) limits the scenes shown, never the problems or stage table. `--out <file.md>`
    writes the Markdown and prints only a "Wrote" line and the RESULT line; `--out` with `--json` is exit 2. `--json`
    prints one object: `tool`, `version`, `query`, `kind` (`npc` or `quest`), `formKey`, `editorId`, `hub` (a list),
    `scenes` (`formKey`, `editorId`, `quest`, `conditions`, `words`, `parts`; each part `index`, `name`, `conditions`,
    `words`, `steps` of type `says`, `choices` or `other`), `remarks`, `problems` (`severity`, `rule`, `message`, `hint`,
    `record`), `stages` (`quest`, `stage`, `note`, `setBy`, `neededBy`), `unread` and `result` (`scenes`, `shown`,
    `errors`, `warnings`, `notes`). Exit 0 found (even with problems), 1 not found, 2 couldn't run. One NPC with `--plugin`
    and Starfield.esm as a master takes about 25 seconds and 3 to 4 GB. When a user asks "why does this conversation
    dead-end or go to the wrong place", run `scenes` on the NPC and read the Problems list first.

24. Make a small safe change to a finished plugin (0.25.0): `edit` never changes the plugin. It writes a new file with
    `--out` and keeps it only after three proofs.

        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --set-light
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --drop-master OldMaster.esm
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --set-text MyMod_GreetingInfo --text "The new line." --response 2
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --compact light --set-light
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --remove MyMod_OldSword

    The options, each with the xEdit job it does (all but the first three are new in 0.37.0):

    - `--drop-master <m>` (Clean Masters), `--set-light` (the ESL flag), `--set-text` (change one line or message).
    - `--add-master <plugin>`, `--sort-masters`: add a master, put the list in order (not your load order).
    - `--compact light|medium`, `--renumber <hex>`: new FormIDs; every link follows. `--compact` sets no flag.
      Saves, other plugins and scripts using an old ID lose the record; NPC face files and icons need renaming.
    - `--change-id <record>=<new ID>[:<master>]` (0.41.0, repeatable): one record gets a new ID, of the plugin's own or in
      a master's range (only the plugin's masters are searched for the ID). Every link in the plugin follows. Refused for
      an override or an ID in use. Saves, scripts and other plugins lose the old ID.
    - `--set-medium`, `--clear-medium` (0.41.0): the medium flag. A WARNING says that plugins with this one as a master
      then name other records; tell the user. `--compact medium --set-medium` does both.
    - `--clear-light` (0.43.0): makes a light plugin full; its own FormIDs and links are rewritten, and voice files keep
      their names. The same WARNING applies. Refused with own records below `000800` or past `000FFF`, and for a link or
      voice file number it can't place.
    - `--set-esm`, `--clear-esm` (0.43.0): the master flag; the ONAM list is brought up to date. `--clear-esm` keeps the
      list when one is needed. Nobody has tested for sf-mod-check how the game loads a plugin without the flag: pass its WARNING on and ask
      for a game test. They go in one run only with `--set-light`, `--set-medium`, `--set-author`, `--set-description`,
      `--set-text` and `--rename-editorids`.
    - `--set-author "<name>"`, `--set-description "<text>"` (0.43.0): the header's texts. An empty text takes the
      old one out. A text the plugin has already and the author `sf-mod-check patch` are refused.
    - `--rebuild-onam` (0.41.0): writes the header's ONAM list again (master-flagged plugins only; refused if right).
    - `--rename-editorids Old_=New_` or `=Prefix_`: the plugin's own records. A prefix also renames records that came
      from another author's mod. Voice folders and terrain files are renamed by hand (a WARNING names each).
    - `--restore-names` (overrides get the master's names back), `--fix-lists` (drop entries whose record doesn't
      exist from form lists, leveled lists, containers and NPCs' items; later entries move up a place; in script
      properties such an entry becomes none and keeps its place; no `--preview`).
    - `--persistent on|off <ref>`: the flag and the group and cell that go with it.
    - `--redirect <old>=<new>` (change referencing records): only this plugin's records; `copy` brings a master's in
      first. To replace a record, redirect first, then `--remove` on the new file. Since 0.41.0 `<old>` can also be a
      record that doesn't exist, by FormKey (`000800` or higher), which repairs broken links to it; a field that says
      which types it takes is needed. You can't tell what was there, so ask the user for the new record.
    - `--unlink-injected <plugin>` (0.41.0, once per run): takes out links to records that another plugin injected into
      one of this plugin's masters. All or nothing: a link in a script property, condition, cell, placed object or
      dialogue (among others) refuses the run and names it. Run the `copy` command the report gives to keep the records
      in the other plugin. It goes in one run only with `--set-light`, `--set-medium`, `--set-author` or
      `--set-description`.
    - `--make-partial <record>` (0.44.0, repeatable): makes an override of an interior cell, location, quest or
      worldspace a partial form. It keeps only what the official forms of that type hold, and refuses any change they don't make. In
      one run it goes only with `--set-light`, `--set-medium`, `--set-author` and `--set-description`. With `--json` each
      edit has `type`, `editorId`, `sets` and `leftOut`. No record made this way has been tried in the game: pass the
      NOTE on and ask for a game test on a copy of a save.

    - `--remove <record>`, `--with-children`: refused while a record that stays links to a lost one.
    - `--remove-chosen` (0.43.0): removes every record `--type` and `--where` choose (all of the type without
      `--where`), with the same refusals as `--remove`. Run it with `--preview` first and show the user the list.
      `--type NAVM` works, mostly together with `--remove 000FF1:Starfield.esm` (the navmesh map). NAVI is refused.
    - `--import-text <table>`: a filled translation table (task 44).

    Many pairs can't go in one run; the refusal names the two options and the order. In `--json`, `edits` entries carry
    `edit`, `record`, `changed` and, by kind, `type`, `editorId`, `oldEditorId`, `newEditorId`, `override`, `field`,
    `links`, `oldTarget`, `newTarget`, `oldName`, `newName`, `master`, `entry`, `property`, `persistent`, `oldCell`, `newCell`,
    `newRecord`, `number`, `oldText`, `newText` (the README lists which kind has which). A localized plugin is refused
    for `--set-text`, `--import-text` and `--restore-names` (run `localize --into-plugin` first). `--set` can change its translated texts only with
    `--as-overrides` (task 48).

    `--set-text` takes an INFO's response text (NAM1) or a MESG's description (DESC), named by EditorID, FormKey
    (`000B23:MyMod.esm`) or console FormID: 8 hex digits (`00000B23`, an own record by its last six digits); a bare
    6-hex or `eid:<name>` is read as an EditorID (use `eid:`, not quotes, which the shell removes). A console FormID
    whose last six digits also match an override the plugin carries is refused: give the FormKey. `--response <n>`
    counts from 1, as `find --full` shows. The text is stored in Windows-1252, as the Creation Kit does, or as UTF-8
    with a WARNING when a letter isn't in there. One `--drop-master` per run. Refused (exit 2,
    with the reason and the fix): `--out` missing, equal to the input or already existing; input inside a zip (unpack
    it first); a master still used (also by a condition), or a number that may be a link and would change, or one in
    bytes nobody reads (look-alike numbers are left alone and counted in the report), an `--out` named like one
    of the new file's masters, an `.esl` `--out` for a plugin that isn't light or with `--set-medium`, `--clear-medium` or `--clear-light`, an `.esm` or `.esp` `--out` for an `.esl` without the light flag; `--set-light` on a
    light or medium plugin or one with own records outside `000800` to `000FFF`; `--set-text` on a localized plugin,
    on a record not found, with a response number out of range, or twice on one record in a run. Proofs, always run before the file is kept: `diff`
    (only the intended changes), `gap` (no new loss) and `check` (no new ERROR); a failed proof deletes the new file
    (exit 1). Exit 0 = kept. `--json` has `edits`, `proof` (`diff`, `gap`, `check`, each `passed` and `reason`),
    `warnings`, `kept` and `result` (`kept`, `preview`, `not kept`, `refused` or `cannot run`). Since 0.29.0 an `--out` with a
    new name gives a `WARNING:` line (and a `warnings` entry; not a refusal, the exit code is unchanged) when the plugin
    is localized (its `Strings\<name>_<language>.STRINGS` files) or has `<name> - *.ba2` archives beside it, because
    the game finds both by the plugin's name. A run takes seconds to about 20 seconds. Tell the user the
    original is unchanged and the new file is theirs to test, under the original's name (keep a copy of the original):
    the game finds the plugin's archives, and other plugins find their masters, by file name. A plugin made with
    `--as-overrides` is a patch: it keeps its own name and loads after the original. After `--set-light`, a
    plugin that has this one as a master must be re-saved against the light copy (the same goes for the medium flag), since Starfield stores links to
    light masters differently.

24b. Start a new plugin and make records from nothing (0.43.0). Make the folders `new` and `new2` first. Run `new`, then
     `edit`.

         sf-mod-check new MyMod.esm --light --author "My Name" --description "Adds one rifle."
         sf-mod-check edit MyMod.esm --out new/MyMod.esm --add-master Starfield.esm
         sf-mod-check edit new/MyMod.esm --out new2/MyMod.esm --new-record MESG=MyMod_Hello --type MESG --where "EditorID = MyMod_Hello" --set "Description=Hello."

    - **`new`** writes an empty plugin with the master flag, full unless `new --light` or `new --medium` is given. It never
      writes over a file, makes no `.esl`, and refuses an official plugin's name and a name that the game drops from
      Plugins.txt.
      Exit codes of `new`: 0 = written, 2 = refused or could not run. The last line is `RESULT: MADE`, `REFUSED` or
      `CANNOT MAKE`. It has no `--json`.
    - **`edit --new-record "<type>=<EditorID>"`** (repeatable) makes a `MESG`, `FLST`, `GLOB`, `KYWD`, `COBJ`, `MISC`,
      `LVLI` or `LMSW` under the next free FormID. For another type, use `copy --as-new`. `--type`, `--where` and `--set`
      can fill it in the same run, and `--preview` lists it.
    - **Read the NOTE lines to the user.** They name what only the user can choose: a message's text, a recipe's
      workbench and object, a misc item's model. Also pass on that nobody has yet tried a record that sf-mod-check made
      from nothing in the game.
    - **Refused:** a localized plugin, a taken EditorID, no free ID, an `LMSW` with no other `LMSW` in the plugin or its
      masters (add `Starfield.esm` in a run of its own). It goes in no run with `--add-master`, `--clear-light`,
      `--compact`, `--renumber`, `--remove` or `--as-overrides`.
    - In `--json`, a `new-record` edit has `type` and `editorId`; `record` is null for `clear-light`, `set-esm`,
      `clear-esm`, `set-author` and `set-description`.

25. Find the records that more than one mod changes (0.26.0). Read only:

        sf-mod-check overrides
        sf-mod-check overrides --type DIAL,INFO --min 2
        sf-mod-check overrides --plugin "C:\Downloads\A-1.0.zip" --plugin "C:\Downloads\B-1.0.zip"
        sf-mod-check overrides --records "C:\temp\records.txt"

    It lists the records that two or more **non-official** plugins hold (one overriding the other's, or a mod's own new
    record that another overrides), by record type, each as `<FormKey> <EditorID>: A.esm (adds), B.esm, C.esm (wins)`
    with the plugins in load order; the last wins among the mods. Official plugins are never counted, so one that loads later could still hold the record in game. The load order comes from
    `--plugins`, `--mo2` (with `--profile`), `--data` and `--extra-data`, as for `conflict`, or from `--plugin`, given
    **more than once** to compare mods that aren't installed (each a plugin or a `.zip`, `.7z` or `.rar`; no Plugins.txt;
    the later input wins when two hold a plugin of the same name, and an input whose master isn't found or that can't be
    unpacked is left out with a `left out:` line while the rest run; of an archive with several plugins, only the plugin
    whose master isn't found is left out, as `left out: Patch.esp (from Mod-1.0.zip): ...`, also with one `--plugin`;
    a path that doesn't exist stops the run).
    `--type DIAL,INFO` keeps those record types (an unknown one: exit 2 with the list), `--min <n>` changes the
    threshold (default 2), `--max <n>` caps the list (default 200; 0 = all) and `--records <file>` answers "who edits
    these": one FormKey or console FormID per line (`#` lines skipped, a bad line refused with its number), with the
    official copies shown and `--min` defaulting to 1. Exit 0 = records listed, 1 = none matched, 2 = couldn't run;
    last line `RESULT: 12 records held by 2 or more non-official plugins (INFO 9, QUST 3)` or `RESULT: no record is held
    by 2 or more non-official plugins`. `--json` has `loadOrder`, `filter`, `total`, `shown`, `byType`, `records`
    (`formKey`, `editorId`, `type`, `origin`, `holders` with `plugin`, `adds`, `official`, and `winner`), `notFound`,
    `leftOut`, `unread` and `result`. "No record shared" is a real answer, not a failure of the tool. A load order of
    about 160 plugins took about 5 seconds.

26. Say what a plugin adds and changes (0.26.0), for example before installing a downloaded mod. Read only:

        sf-mod-check summary MyMod.esm
        sf-mod-check summary "C:\Downloads\SomeMod-1.0.zip" --max 10

    The input is one plugin or one archive (an archive with several plugins gets one summary per plugin, in load
    order); masters are found as for `find --plugin` (`--masters-dir`, then `--data`). It prints the masters, the
    records per type (new, overrides, deleted overrides), the ITMs (overrides identical to the master's version), the
    top-level fields its overrides change with the master's value and the plugin's (`<FormKey> <EditorID>: 5 -> 50`), the
    script property values of its partial quests that count as not used by the game (0.38.0; `unusedScriptProperties`: `count`, `examples`),
    the cells it touches per worldspace and in the interiors, and its placed references by the record type of their
    base. `--max <n>` caps the examples per type and per field (default 5) and the cells per worldspace (default 20 in
    the text; 0 = all; `--json` lists every cell). It refuses `--plugin`, `--plugins`, `--mo2`, `--profile` and
    `--extra-data` (exit 2, with what to give instead). Exit 0 = made, 2 = couldn't run; last line
    `RESULT: Mod.esm: 5 records (1 new, 4 overrides, 1 deleted), 1 ITM, 1 field changed in 2 overrides`. It describes what
    a plugin holds; it is not a verdict. (0.35.0: `triage` counts a record whose master index is past the end of the master list as new, as `summary` does, and the WARNING adds that Starfield numbers full, medium and light masters separately.) A record whose master index is past the end of the master list counts as new
    (as xEdit and Mutagen read it) with one `WARNING:` line, `, N records past the master list` on the RESULT line and
    `pastMasterList` in `--json`; `check` gives the same text as one `WARNING [ids]` (0.29.0; it was an ERROR per record).
    A stored-traversals component with no `STRD` field, or interior cells outside a block group (layouts the Creation
    Kit never writes, which Mutagen can't read), are read anyway with one `WARNING:` line each and `readWarnings` in
    `--json`; `check` gives `WARNING [read]` and `triage` a LOOK line (0.29.0; before, all three stopped part way). A mod such as one that moves thousands of references takes about 5 to 10 seconds.
    Since 0.38.0 a record with a component Mutagen doesn't know is read without that component (before, the whole
    record was left out). `check` gives `NOTE [read]` for the empty ship mark `BGSCustomShipForm`, which needs no
    action, and `WARNING [read]` for any other such component, which wasn't checked. `find` names it on the record it
    shows: a `not read:` line, in `--json` `componentsNotRead` [{`component`, `plugins`}]. `conflict` doesn't compare
    it: "Tool limits hit" names it when a later mod doesn't have it as an earlier mod does. `text --export` names the
    text fields in it (`notExported`), and `find --stage-checks` lists it as not checked. On such a plugin `edit --restore-names` and
    `--drop-master` stop with nothing written, as do `edit --change-id`, `--clear-medium`, `--renumber`, `--compact`,
    `--add-master` and `--sort-masters` when they would have to change a number in such a record that may be a link and
    can't be placed. `copy` leaves a record out for that reason, and names it. `edit --as-overrides` stops then, and so does `copy --into`
    when the record is in the plugin copied into. `edit --redirect` changes the links whose
    place in such a record is sure. A number that may be a link to the old record stays, with a WARNING that names it (read
    the warnings before you call a redirect complete), and the run stops when nothing else would change. `diff --raw` compares such a record without
    mapping its links, and says so. `clean` keeps every master of such a plugin, and `patch` doesn't build such a
    record when an override has the component. Don't work around it by removing the component. Since 0.39.0 `edit --set`,
    `--add-to` and `--remove-from` write such a record with every component byte for byte, and since 0.40.0 `copy` and
    `edit --as-overrides` do too (before, both stopped on such a plugin).

27. Give a downloaded mod to a command without unpacking it (0.26.0). `find`, `conflict`, `lines`, `scenes`,
    `overrides` and `summary` take a `.zip`, `.7z` or `.rar` in `--plugin` and `--extra-data`:

        sf-mod-check find --plugin "C:\Downloads\SomeMod-1.0.zip"
        sf-mod-check conflict --extra-data "C:\Downloads\SomeMod-1.0.zip"

    The archive is unpacked into a temporary folder that only that run uses and is deleted afterwards (also after an
    error); nothing is written next to it. Only plugins and their strings (loose `.strings` files and the non-texture `.ba2` files) and, since 0.30.0, loose compiled scripts (`.pex`, for `find --stages`) are written, except for `conflict`, `lines` and `scenes`,
    which also write the other files (they look up textures, sounds, voice files and scripts). Every entry is checked with the guards `triage` uses: an entry outside
    the folder (`..`, a rooted path, a drive), a name given twice, more than 200,000 entries or 12 GB, and an encrypted
    entry are refused with the reason (exit 2). All the plugins must sit in one folder of the archive (the top,
    `Data\` or `<ModName>\`); no plugin, or plugins in several folders (a FOMOD installer), is refused: tell the user
    to unpack it and give the folder, or the plugin. `--extra-data <archive>` reads a plugin that Plugins.txt doesn't
    list as the last plugin of the load order (a note on stderr says so). `--plugin <archive>` with several plugins
    loads them all and treats the last in load order as "the plugin" (`find --where`, `find` with no record and `scenes` cover every plugin that loaded; `summary` names a plugin it left out in a `left out:` line and `leftOut` in `--json`); one of them whose master isn't found (an
    optional patch) is left out with a note on stderr, and the run stops only if all are. `patch` and `voice-lines`
    refuse an archive: give the folder (`voice-lines`: the unpacked plugin file).

28. See what is in a cell, or near a point (0.27.0). Read only:

        sf-mod-check cell MyModCell
        sf-mod-check cell --ref 001A2B:MyMod.esm
        sf-mod-check cell --near MyWorld -107.7 -184.2 500 --max 20
        sf-mod-check cell MyModCell --plugin "C:\Downloads\MyMod-1.0.zip"

    It lists every placed reference of the cell (its winning copy): base record and base type, position, persistent or
    temporary, initially disabled, enable parent, location reference types, the plugin that added it and the plugins
    that changed it. After the list: references a later plugin moved out of the cell or deleted, counts by base type and by
    enable parent, and the **persistent anchors** (persistent references a quest alias or a MoveTo can point at).
    `--ref` lists the cell that holds that reference (where its winning copy sits) and marks it `<- asked`. `--near
    <worldspace> <x> <y> <radius>` lists the references within the radius, nearest first, from the worldspace's persistent
    cell and every exterior cell; the distance is flat (X and Y only) and a reference exactly at the radius counts.
    `--max <n>` caps the references and the anchors listed (default 100; 0 = all; the counts cover all). The load order
    comes from `--plugins`, `--mo2`, `--data`, `--extra-data`, or from `--plugin` (a plugin or a `.zip`, `.7z` or `.rar`
    and its masters; give the cell as an EditorID or FormKey there). Exit 0 = listed, 2 = couldn't run (not found, or not a
    cell: the message says which type it is). Last line `RESULT: MyModCell holds 12 references, 2 persistent (3 s)`.
    `--json` has `tool`, `version`, `loadOrder`, `cell` (or `near`), `counts`, `references`, `movedOut`, `deleted`, `anchors`,
    `listed`, `total`, `leftOut`, `unread` and `result`; `counts` holds `references`, `persistent`, `temporary`,
    `initiallyDisabled`, `navmeshes`, `byBaseType` and `enableParents`; each reference has `formKey`, `base`, `baseType`, `position`, `persistent`,
    `initiallyDisabled`, `enableParent`, `locationRefTypes`, `addedBy` and `changedBy`. A city cell can hold thousands of references: use `--max`.

29. List every record that matches a filter (0.27.0). Read only:

        sf-mod-check find --type NPC_ --where "Flags has Unique"
        sf-mod-check find --type NPC_ --where "Factions.Faction = MyFaction" --where "Name exists" --max 20
        sf-mod-check find --type MISC --editorid-match "^MyMod_"
        sf-mod-check find --editorid-match "Ship.*Hab" --json

    `--where "<field> <op> [<value>]"` keeps the records of `--type` whose **winning copy** matches. Operators: `=`
    (equals; a link by EditorID, FormKey or console FormID), `!=` (an empty field counts as not equal), `~` (contains the
    text), `has` (a flag is set, or a list has the entry) and `exists` (not empty as `find`'s fields block shows it: 0, false and no flag set are empty; no value). On a flags field `=` and `!=` take all the flags by name in any order, or one plain number; an unknown name is refused (exit 2) with the names (0.38.1). The field is a name from
    `find`'s fields block; a dotted path goes one level down per part, and a list on the way matches when any entry does.
    Several `--where` must all match. A record whose winning copy is deleted is never listed. An unknown field is
    refused (exit 2) with that type's field list: use it to learn the names. Since 0.30.0 that list holds every
    field `find` prints for the type (0.29.0 refused an OMOD's `DataName`, `MaxRank` and `LevelTierScaledOffset`). **Flags with no name** (bits the library doesn't name) print in hex in the fields, for example
    `Female, Unique, 0x2000010` (not with `--fields` on a whole group or list, which shows one bare number). Since 0.40.0
    `has` takes such a number, in both kinds of quest alias. A misspelled spell `Type` or `LegendaryMods.Slot` after `=`
    or `!=` is refused with the values; with other named values a misspelled one finds nothing. Field, flag and value names are the Mutagen library's, except the ones it has wrong: those
    have the names of xEdit's definitions since 0.38.1. An old name is refused with the right one. A few old names now stand
    for another value; the changelog lists them. `--editorid-match <regex>` keeps records whose EditorID matches a .NET regular
    expression (letter case ignored); without `--type` it searches every type. There is no query language. With `--plugin`, only the
    records that plugin holds (new or overridden) are listed. `--max` (default 100; 0 = all). Exit 0 = found, 1 = none, 2 = couldn't run. `--json` has `tool`, `version`, `query` (null here), `type`, `where` (each filter's `field`, `op` and `value`), `editorIdMatch`, `loadOrder`, `matches` (each with `formKey`, `editorId`, `name`, `type`, `winner` and `fields`), `listed`, `total`, `unread` and `result`.

    Bulk field export (0.31.0): `--fields "<field>,<field>,..."` (needs `--type`; repeatable; the names and dotted paths
    `--where` takes, refused the same way when unknown) prints those fields of every listed record's winning copy, in one
    load. With no `--where` or `--editorid-match` it lists every record of the type. An export lists every record unless
    `--max` is given. Use it instead of one `find --full` per record:

        sf-mod-check find --type MISC --fields "Name,Value,Keywords" --json
        sf-mod-check find --type PNDT --fields "Biomes,Temperature" --tsv > planets.tsv

    `--tsv` prints a tab-separated table on stdout (header `FormKey`, `EditorID`, `Name`, `Type`, `Winner`, then each
    `--where` and `--fields` field, `EditorID` and `Name` not repeated, a field named like another fixed column
    headed `<name> (field)`, such as a keyword's `Type (field)`; list entries joined with `; `; values uncut; tab and line break escaped as `\t` and
    `\n`; text starting with `=`, `+`, `-` or `@` that isn't a number gets a leading `'`), and the heading, notes and
    RESULT line on stderr. Goes with `--where`, `--editorid-match` or `--fields`; refused with `--json` (exit 2).
    A share has up to four decimals in the table (0.43.0).
    `--export <new file>` (0.43.0) writes the table to a new file in UTF-8, with each text as it is, except that a text
    that starts with `=`, `+`, `-`, or `@` and isn't a number gets a leading `'`, which `--import-table` takes off. A
    cell with a tab, a line break or a quote mark stands in quote marks. It never writes over a file. Use it, not `>`,
    for a table to read back with `--import-table`. With `--json`, the object gains `exportFields` and each match
    `values`: a list field (or a path through a list) as an array of texts, any other field as one text or `null`; a
    link is `EditorID [FormKey]`. One `--type` per run.

30. Find which archive or loose file holds a game file (0.27.0). Read only:

        sf-mod-check ba2 find "sound\voice\mymod.esm\npcmguard\0001a2b3_1.wem"
        sf-mod-check ba2 find "meshes\mymod\*.nif" --max 20
        sf-mod-check ba2 find "textures\mymod\*" --archives "C:\Downloads\MyMod\Data"

    The pattern is a file name as the game sees it, or a glob (`*` any characters, folders included; `?` one character;
    case and `/` against `\` don't matter; quote it). Since 0.36.0 a name with no folder that doesn't start with `*`
    (`quest.pex`, `quest*.pex`) is matched against the whole file name in every folder, archived or loose. It lists the archives the load order loads (every active plugin's
    `<plugin> - *.ba2`, the INIs' lists) and the loose folders, in game order, and marks the copy the game uses with `<-
    wins`: a loose file beats every archive and a later archive beats an earlier one. `--archives <folder>` also
    searches `.ba2` files the load order doesn't load (shown as not loaded; they never win), for a mod you haven't
    installed. A texture (DX10) archive serves only `.dds`. A pattern that would leave the Data folder is refused. A
    loose file replaces an archived copy only when the INIs set `[Archive] bInvalidateOlderFiles=1` and
    `sResourceDataDirsFinal=`; without both, a name that is loose and in a loaded archive gets a `note:` line that the
    game may use the archived copy (`--ini` adds a mod manager's INI). Exit
    0 = a file matched, 1 = none, 2 = couldn't run.  `--json` has `tool`, `version`, `pattern`, `loadOrder`, `files` (each with `name` and `holders`: `kind`, `archive` or `path`, `why`, `type`, `loaded`, `served`, `winner`), `listed`, `total`, `archivesRead`, `looseFilesReplaceArchives` (whether the INIs read set both keys), `skipped` (archives left out, such as another language's voices or an Xbox or PlayStation archive, each with `archive` and `why`), `unreadable` (each with `archive` and `why`) and, with `--vortex-loadorder` (0.38.1), `notes`, and with `--vortex-modlist` too, `notSettled` (on each file: why no copy is known to win, or `null`; on the whole: how many files; such a file has no `winner` that is `true`), and `loadOrderProblems` (one text per problem; a plugin that didn't load has its archives left out, and the text output prints each as a `load-order problem:` line) and `recordsNotRead` (0.36.0; the plugins with records Mutagen can't read, which doesn't change this answer). Linked loose files and folders (symlinks, junctions) count; a link whose target is gone doesn't.

30b. (0.28.1) `--out` of `text`, `scenes` and `voice-lines`, and `--json` of `patch check`, refuse a mod file's name
    (plugin, archive, string file, script, DLL), a file stream and a folder with exit 2. A `--plugin` given twice to a command that
    reads one plugin is exit 2. `check` and `release` on a plugin that masters itself, or two that master each other, end with an
    ERROR and a FAILED RESULT, not a crash (for the pair, the ERROR is the read error naming one of them as "its own master").
30c. (0.29.0) The same refusal also covers `--log` of every command; it follows links to the real file and refuses `.exe`,
    `.ini`, loose assets (`.nif`, `.dds`, `.mat`, `.wem` and the like) and an existing file whose first bytes are a plugin,
    archive, script, program or texture. `--out` equal to `--log` is refused, and `patch check --json` refuses the patch's
    `patch-sources.json`, the `--manifest` file, the load order's `Plugins.txt` and the `--log` file, with the reason on the
    RESULT line. Since 0.31.0 `--log` also refuses an existing load order (a file whose lines are all plugin names, `*`
    marks and `#` comments, as in `Plugins.txt`) and, for `patch check`, the `--manifest` file and the patch's
    `patch-sources.json`; since 0.31.1 `check` and `conflict` (and, since 0.36.0, `ba2 find`) also refuse an `--ini` file; since 0.41.0 `conflict` also refuses an `--accept-file` file and `patch` its `--choices`
    file; every `--log` refusal names its reason on the RESULT line (`CANNOT CHECK (--log names a load
    order)`). `check` names a master loop in one ERROR: `A.esm and B.esm list each other as masters (a master loop)`,
    `master X.esm lists itself as a master` or `the masters form a loop: A.esm needs B.esm needs C.esm needs A.esm`.
31. Read the text a player will see in a mod (0.28.0), for example in an audit or evaluation, without the mod's download
    page. Read only:

        sf-mod-check text MyMod.esm
        sf-mod-check text "C:\Downloads\SomeMod-1.0.zip" --type BOOK,MESG
        sf-mod-check text MyMod.esm --json --out MyMod-text.json

    Exit codes of `text`: 0 = the strings were listed, 1 = with `--lint-fail` there is a finding, 2 = it could not run or
    something could not be checked.

    The input and masters are as for `summary` (one plugin or archive; `--masters-dir`, then `--data`; refuses
    `--plugin`, `--plugins`, `--mo2`, `--profile` and `--extra-data`). It lists every translated string of the plugin's
    records at any depth, named by field path (`Name`, `Responses[0].ResponseText`): all strings of a new record, and
    for an override only the strings it changes, each with `was:` (the master's text); a master string the override
    clears or leaves out is listed as `(no text)` (JSON `text: ""`), except in a partial form (a record of any type with
    record flag 0x4000) and in a localized plugin (a string it can't look up reads as empty too). A partial-form master
    version's left-out fields are read from the version under it for `was:`. List entries are
    matched by text, so an added or left-out entry lists only that entry. An override that changes no
    string or is deleted is left out; one with no master version is listed in full as `no master`. A localized plugin
    is read from its string files (English only); if they all read empty, a `WARNING` says its string files weren't
    found, and a second `WARNING` names each localized master whose strings all read empty (no `was:` text from it). `--type <SIG>,...` keeps those record types (unknown ones are refused). `--json` has `tool`, `version`,
    `result`, `plugins` (`name`, `localized`, `fromArchive`, `warning`, `masterWarning`, `records` with `type`, `formKey`, `editorId`,
    `kind` and `strings` with `field`, `text`, `was`), `unread`, `loadOrderProblems` and `recordsNotRead`. `--out <file>` writes the
    output to a file (replacing it; a plugin, BA2, archive, string-file, script or DLL name, also with trailing dots or spaces, a name with a colon, or a folder, is refused). Exit 0 = listed (also when
    nothing is found), 2 = couldn't run; last line `RESULT: text: 2 strings in 1 record (1 new, 0 changed) in
    Mod.esm`. It lists text, it doesn't judge it. Quote text for the user as the plugin holds it; `triage` doesn't list text.
32. List the commands and their options (0.36.0), for example to build a menu over the tool. It reads no file:

        sf-mod-check commands
        sf-mod-check commands --json

    The first prints one line for each command and `RESULT: LISTED 34 commands (...)`. `--json` prints only one JSON
    object in the PMT command list v1 format (`format` `pmt-command-list`, `formatVersion` 1, `tool`, `toolVersion`,
    `commands`, each with `name`, `summary`, `arguments`, `options`, `writes`, `returns` and `exitCodes`; the format:
    https://taosecurity.github.io/starfield-pmt-guide/appendix/command-list.html). Exit 0 listed, 2 bad arguments.
    A 0.35.1 or older exe answers `commands` with exit code 2.

33. See what is near a reference or a point, inside buildings too (0.36.1):

        sf-mod-check cell --near-ref MyTrigger 5 --up 2 --down 1 --script MyVendorScript --json
        sf-mod-check cell MyRoom --at 0 0 10 2 --json

    Nearest first. Three-dimensional in an interior cell, flat (X and Y) in a worldspace (`distanceKind` says which).
    `--keyword` and `--script` filter; `--up`/`--down` limit height. Exit codes and `RESULT:` as `cell`; no reference in
    range is still exit 0. JSON: `center`, `radius`, `references`, `total`, `filterUnknown`, `outsideHeight`,
    `movedOut`, `deleted`, `deletedNoPlace`, `packIns`, `unread`, `result`. Distances are between positions, not edges
    or walking routes; pack-in contents aren't listed; a mistyped `--script` gives an empty list with a note.
34. See what a run that skips a quest's stages misses (0.36.1):

        sf-mod-check find MyQuest --stage-effects all --json

    `all` or stages such as `10,25-99`. Each match gets `stageEffects` (`stages` with `effects`, and `combined` by
    kind). `[only if]` marks a conditional call; a condition isn't shown. A fragment it can't read is named and counted
    on the RESULT line (still exit 0). Exit 1 = no such record, 2 = refused (not a quest, no such stage).

34b. Before a mod that sets or skips the game's quest stages is released (0.43.0), list what those stages do and what
     the player misses. It writes no plugin and changes nothing.

         sf-mod-check skips MyMod.zip --like MQ401
         sf-mod-check skips MyMod.zip --answers stage-answers.txt --strict
         sf-mod-check skips MyMod.zip --objectives --partway --json

     The mod is a plugin, a folder or a release zip. `--like` compares with a quest that does such a skip itself.
     `--objectives` also lists the journal objectives of a quest that is over that only a stage that never runs would
     complete, fail or hide, but not one that the mod itself completes, fails or hides. `--partway` is for a mod that
     can start in the middle of a quest. Show the user each list. A listed line isn't a fault by itself, so the user
     decides, and you never write a reason for them. An answer is one line in the answers file: a quest, its stages and
     the reason, such as `MQ102 10-820 the player never boards the ship`. A line of `left-undone`, `never-opened`,
     `takes-player`, `talks-to-player` or `still-waited-for` needs the list's name first. Read the `not read` lines to
     the user: `--strict` doesn't fail on them, and a RESULT line can be `ALL ANSWERED, BUT n THINGS NOT READ`.
     A function counted as "set no stage themselves" can still lead to one by a timer, a story event or a script that
     can't be read. The README has the lists and the limits. `skips --masters-dir`
     names a folder to search for masters first, as for `check`.
     `skips` also takes several mods, and `skips --plugins-from <file>` names them in a text file (0.44.0). With `--json`
     the run then prints one list of the mods' objects, also when the file names only one mod. One mod on the command line
     gives one object. In a list an answer counts for every mod that it fits.
     Exit codes of `skips`: 0 = the effects were listed, 1 = with `--strict` a lasting effect has no answer, 2 = it could
     not run. The last line is `RESULT: LISTED (...)`, `RESULT: ALL ANSWERED (...)`, `RESULT: FAIL (...)` or
     `RESULT: CANNOT LIST (...)`. `--json` prints one object with `result`, `open`, `quests`, `calls`, `notReadCount`,
     `notRead`, `lines` (each with `unanswered`) and `answersWithoutMatch` (in a list, what no mod matched). In a list, an
     object with `result` `cannot run` is a mod that couldn't be read. An answer without a match can belong to it, so remove
     none before every mod could be read. `result` says only whether the effects have answers, so read `notReadCount` too.
35. See which records check a quest stage (0.36.1):

        sf-mod-check find MyQuest --stage-checks 20 --json
        sf-mod-check find MyQuest --stage-checks all --max 0

    Conditions only (`GetStageDone`, `GetStage`), not scripts. `--max` 100 by default, 0 lists all. JSON:
    `stageChecks` with `records` (`formKey`, `type`, `editorId`, `winner`, `in`, `text`, `checks`), `questUnknown`
    (the quest can't be told) and `notChecked`. Exit 0 when the scan ran, also with no record.
36. See what a leveled list can give (0.36.1):

        sf-mod-check find MyLoot --odds 10 --json

    `odds`: `how`, `nothing`, `plugins`, `entries`, `results`, `never`, `conditional`, `nested`, `assumed`,
    `notChecked`; chances from 0 to 1. Conditions are taken as true; the roll rules are assumptions, named in
    `assumed`, not tested in the game. Exit 1 also when the list is marked deleted or can't be read (RESULT says so).
37. See where an NPC's or ship's name and parts come from (0.36.1):

        sf-mod-check find MyGuard --template-chain --json
        sf-mod-check find --plugin MyMod.esm --npc-names --json

    `templateChain`: `record`, `name` (`sources`, each with its `chain`), `parts`, `levels`, `notes`, `notChecked`. The
    name follows Base Data, not Traits. `--npc-names` with `--plugin` and no record puts a list `npcNames` (one
    entry per plugin) at the top of the JSON and leaves `matches` empty; for a form list or a leveled NPC list,
    `npcNames` is one object inside its entry in `matches`. It is exit 1 for a plugin with no NPC, and doesn't go
    with `--template-chain`, `--full`, `--layout`, `--raw-diff` or `--navmesh`.
38. Look up many records in one run (0.36.1):

        sf-mod-check find --from records.txt --json

    One EditorID, FormKey or console FormID per line, `#` comments, `-` reads standard input. Exit 0 = every name
    found, 1 = a name not found, 2 = a found record couldn't be read or the run stopped. RESULT starts `FOUND` or
    `NOT FOUND`. JSON: `matches` (each with `requested`), then `names`, `shared`, `repeated`, `notFound`, `notRead`,
    `notSearched`, `recordsNotRead`, `loadOrderProblems`, `result`. `--full` works here and with `--editorid-match`.
39. Lint the text players read (0.36.1):

        sf-mod-check text MyMod.esm --lint --lint-rules words.txt --lint-fail --json

    `--lint-only <rules>` runs only those built-in rules, and `--max <n>` cuts the printed lists (0 prints all).

    RESULT `OK` (0), `WARNINGS` (0), `FAIL` (1, only with `--lint-fail`), `NOT ALL CHECKED` (0, or 2 with
    `--lint-fail`), `CANNOT CHECK` (2). JSON: `result`, `rules`, `ownRules`, `strings`, `findings` (`plugin`, `type`,
    `formKey`, `editorId`, `field`, `rule`, `found`, `message`, `at`, `text`), `inMaster`, `otherLanguage`,
    `notChecked`, `notes`. It isn't a spelling checker and knows English only.
40. Fail when a mod replaces a game file its description doesn't name (0.36.1):

        sf-mod-check triage MyMod.zip --fail-on-replaced description.txt

    The last line is `RESULT: OK` (0), `RESULT: NOT NAMED` (1) or `RESULT: NOT CHECKED` (1), with the path of
    `<mod>-triage-replaced.json` (`outcome`, `replaced_count`, `not_named_count`, `not_checked_count`, `replaced` with
    `path`, `script`, `game_archive`, `mod_files`, `named`, `line`, `line_text`, and `not_checked`). A script counts as
    named when its bare name is in the text as a word; any other file needs its file name.

    Exit codes of `triage`: 0 = the report was written, 1 = with `--fail-on-replaced` a replaced file is not named or
    could not be checked, 2 = it could not run.
41. Read a plugin's header facts and record flags (0.36.1):

        sf-mod-check flags MyMod.esm --record MyQuest --json

    `--type <type>` counts and lists only that record type, and `--max <n>` cuts the lists (0 lists all).

    Exit 0 = every plugin read, 1 = no plugin has the `--record` asked for, 2 = couldn't run or not everything read
    (RESULT then says `NOT FULLY CHECKED`). JSON: `complete`, `plugins` (`header`, `records`, `groups`,
    `mastersNotFound` (or not readable), `types`, `deleted`, `partialForms`, `partialBitElsewhere`, `copies`), `result`.
42. Look for words that must not appear, such as an old mod name (0.36.1):

        sf-mod-check forbidden-text MyMod-1.0.zip --words old-names.txt --allow allow.txt --json

    RESULT `OK` (0), `FAIL` (1), `NOT ALL SEARCHED` (2), `CANNOT CHECK` (2). Treat 2 as not passed. JSON: `result`,
    `words`, `hits` (`file`, `place`, `word`, `text`), `allowed`, `unusedAllow`, `notSearched`, `namesOnly`,
    `leftOut`, `searched`. Files that hold no plain text (sounds, meshes, textures, programs, `.swf` menus, `.cdb`
    databases) are searched by name only and listed in `namesOnly`; the result can still be `OK`.

    `--whole-word` finds only whole words, `--match-case` needs the same letter case, and `--max <n>` cuts the printed
    lists. Exit codes of `forbidden-text`: 0 = none of the words was found, 1 = a word was found, 2 = it could not run or
    something that could hold a word was not searched.

43. Copy records into a new plugin (0.37.0), as xEdit's "Copy as override" or "Copy as new record" do:

        sf-mod-check copy MyMod.esm --record MyMod_Sword --out MyPatch.esm
        sf-mod-check copy MyMod.esm --record MyMod_Sword --as-new --prefix Abc_ --out MyNew.esm
        sf-mod-check copy Donor.esm --record 000801:Donor.esm --into MyMod.esm --out MyMod-new.esm
        sf-mod-check copy Starfield.esm --record COM_Event_Action_Arrival --into MyMod.esm --overwrite --out MyPatch.esm

    Records bring their cell, quest or topic along; `--with-children` also takes what belongs to a named one. From a
    localized plugin, such as Starfield.esm, the new plugin holds the records' English texts itself (`texts` in
    `--json`). A record with a text that isn't in the English string tables is left out. A localized plugin can't be
    the `--into` plugin. `--as-new` leaves out navmeshes,
    worldspaces, exterior cells, partial forms, deleted records and game settings, and copies no scripts, models or voice
    files. A new topic lists only the lines copied with it, and a `WARNING` names a line its topic doesn't list.
    `--into` writes a new file from an existing plugin, which has to take its place under the same name. A `WARNING`
    names a copied override that lacks fields which a later master's version has. Exit 0 = every record copied, 1 = a
    proof failed, 2 = refused, could not run, or a record was left out (`RESULT: INCOMPLETE`). `--json` has `copied`,
    `stays`, `leftOut` (with `reason`), `masters`, `texts`, `proof`, `warnings`, `kept`, `result` and `exitCode`;
    `error` and `fix` come only with a refusal or failure. A master nothing uses is left out, and the new plugin is a
    full one with an empty description (`edit --set-light` makes it light).

    `--overwrite` (0.43.0, only with `--into`, never with `--as-new`): a named record that the `--into` plugin changes
    too is replaced in the new file by the donor's version, whole. Without it such a record is refused, and the message
    names the option only when it can replace it. Records under a replaced one stay; with `--with-children` those that
    both plugins hold are replaced. Left out and named (exit 2): a record the `--into` plugin holds twice, a navmesh it
    holds, a record it adds itself, and one it has in another cell, block of cells, worldspace, topic or quest. Each
    `copied` entry in `--json` has `replaces`, `changedFields` (null when nothing was replaced or the fields can't be
    compared), `staysUnderIt` and `namedByNumber` (`type`, `editorId`, `formKey`, `parts`). Read every `WARNING` to the
    user: records of the `--into` plugin that name an alias, stage, phase, action or rank that the new version lacks or
    has for another part (not looked at: numbers in scripts, ranks in `GetPerkRank` conditions and research projects,
    another quest's alias in a collection alias), fields that a later master's version has and a copy lacks, and lines a
    replaced topic doesn't list. None changes the exit code. Climates can be copied since 0.43.0.

    To add new records to a finished plugin, put them in a small donor plugin and copy them all in one run:

        sf-mod-check copy Donor.esm --record Setup --record Ready --as-new --prefix My_ --into MyMod.esm --out new/MyMod.esm

    Without `--as-new`, or when a new record links to a donor record that isn't copied, the donor becomes a master. The
    new IDs are in the report. A donor that has MyMod.esm as a master is refused: for links to MyMod.esm's own records,
    make the donor a renamed copy of it, then run `edit --redirect 000803:MyModBuild.esm=000803:MyMod.esm` for each such
    record, and then `edit --drop-master MyModBuild.esm`.

    `--records-from <file>` reads the records to copy from a text file, one FormKey or console FormID on a line.

    Since 0.43.0 a dialogue line that `--as-new` puts into a new topic gets no dialogue group when the group isn't copied
    into that topic too. A `NOTE` names up to three lines of each group, for five groups at most, and then one counts
    the rest. `--json` lists every line in `withoutGroup`. Tell the user, because the group's conditions and flags no
    longer count for the new line. The NOTE gives the `find` command that shows them, and the `--record` that keeps the
    group when the plugin holds it.

44. Translate a plugin's text (0.37.0):

        sf-mod-check text MyMod.esm --export MyMod.tsv
        sf-mod-check edit MyMod.esm --import-text MyMod.tsv --out MyMod-fr.esm

    The table has FormKey, Type, EditorID, Field, Number, Original and Translation; fill Translation only. Tell the user
    to take the columns as text in a spreadsheet and save CSV UTF-8 or Unicode Text. A row whose original no longer
    matches refuses the whole table. Texts are stored as Windows-1252, or all as UTF-8 with a WARNING. Since 0.41.0
    `--export` reads a localized plugin too, in one `--language` (`en` default, `de`, `es`, `fr`, `it`, `ja`, `pl`,
    `ptbr`, `zhhans`; the table gets a Language column); `edit --import-text` refuses it, use `localize --import-text`
    (task 44b). `--export --json` has `export`, `texts`, `records`, `notExported` and `language` (null if not localized).

44b. Move texts into string files or back (0.41.0), so a game in another language can show other texts:

         sf-mod-check localize MyMod.esm --out MyMod-localized
         sf-mod-check text MyMod-localized\MyMod.esm --export MyMod.tsv
         sf-mod-check localize MyMod-localized\MyMod.esm --import-text MyMod.tsv --language de --out MyMod-de
         sf-mod-check localize MyMod-localized\MyMod.esm --into-plugin --out MyMod-back

    Fill in the Translation column between the second and third command. The third writes only that language's three
    files in `MyMod-de\Strings`; copy them over those in `MyMod-localized\Strings`. The plugin given is never changed.
    `--out` must be new or empty and outside the game's Data folder. `--language` takes a comma-separated list without
    `--into-plugin` or `--import-text`, one code with either (needed with `--import-text`; `--into-plugin` defaults to
    `en` and drops the other languages, which the report names). `--into-plugin` and `--import-text` don't go together.
    Other options: `--data`, `--masters-dir`, `--json`, `--quiet`, `--verbose`, `--log`. The plugin keeps its name and
    needs its `Strings` folder beside it. Exit 0 = kept (two proofs, `texts` and `rest`), 1 = a proof failed (nothing
    kept), 2 = refused or could not run (`error` and `fix` in `--json`). `copy` and `edit` can't write string files; use `--into-plugin` first.

    Exit codes of `localize`: 0 = the new files were kept, 1 = a proof failed, 2 = refused or could not run.

45. Compare two item lists entry by entry (0.38.1):

        sf-mod-check find MyLootSmall --compare MyLootLarge --json
        sf-mod-check find MyLootSmall --compare MyPatch.esm --json
        sf-mod-check find MyNpc --compare MyOtherNpc --field Keywords --json

    Both records must be form lists, containers, leveled lists or outfits, in any mix. `--compare <plugin file name>` compares
    the list in that plugin's copy with the winning one; the plugin must be in the load order (one that is switched off:
    `find <record> --plugin <path> --compare <the plugin that defines the record>`). `--field` compares any list field, of
    records of any type; `--field ConditionalEntries` compares the conditions in a form list, each under the record it belongs
    to. Only the lists are compared, not the records' other fields (for those, task 45b). It doesn't go with the other views;
    `--full` goes with it only beside `--every-field`. Exit
    0 = compared (read `equal`, or RESULT), 1 = one of the two isn't found, 2 = something couldn't be compared (`complete` is
    false) or an EditorID names several records. JSON: `compare` in the entry of `matches`: `compared`, `complete`, `equal`
    (another order isn't equal) and `lists`: `problem`, `first` and `second` (`name`, `type`, `plugin`, `listFrom`, `source`,
    `field`, `entries`, `repeats`), `orderOnly`, `onlyFirst`, `onlySecond`, `changed`, `moved`, `same`, `unsure`, `skipped`,
    `gone`, `notes`, `notChecked`. RESULT: `LISTS DIFFERENT`, `LISTS IN ANOTHER ORDER`, `LISTS THE SAME`, `LISTS NOT COMPARED`
    or `LISTS NOT COMPARED IN FULL` (the last two exit 2; `LISTS DIFFERENT` does too when `complete` is false). A list
    compared with itself says so in RESULT. Every entry is printed unless `--max` is given; `--json` lists them all.

45b. Compare every field of two records of one type (0.43.0):

        sf-mod-check find MyKeyA --compare MyKeyB --every-field --json
        sf-mod-check find MyNpc --compare MyPatch.esm --every-field --full

    A plugin's file name compares that plugin's copy with the winning one. Each value that differs is one line. The EditorIDs
    of two records aren't compared, and child records (lines of a topic, references of a cell) aren't either. Exit 0 =
    compared, the same or not; 1 = one of the two isn't found; 2 = something couldn't be compared (read `notChecked`) or an
    EditorID names several records. Text cuts a value after 300 characters unless `--max 0`; `--max <n>` limits the
    differences. JSON: `compare` in the entry of `matches`: `compared`, `complete`, `equal`, and `fields` (`result`,
    `complete`, `first`, `second`, `differences` with `field`, `path`, `first`, `second`, `moved`; `same`, `leftOut`, `notes`,
    `notChecked`; `sameValues` with `--full`; `problem` when nothing was compared). Read `complete` with `equal`.

45c. Find why a plugin needs a master (0.43.0), before you try to drop it:

         sf-mod-check find --plugin MyMod.esm --needs SomeMaster.esm --json

    It lists overrides, links with their place in the file, and apart from those the numbers that may be links. It changes
    nothing. Exit 0 = `NEEDED` or `MAY BE NEEDED`, 1 = `NOT NEEDED`, 2 = it couldn't be settled, a part couldn't be checked,
    the name isn't a master, or the master can't be found. At most 100 lines of each part; `--max 0` prints all. JSON:
    `plugin` and `needs` (`master`, `needed`: `true`, `false`, or `null` when it can't be said; `overrideCount`,
    `linkCount`, `mayBeLinkCount`, `overrides`, `links`, `mayBeLinks`, `elsewhere`, `notes`, `notChecked`, `dropRefused`).
    The output's `result` is `found`, `not found` or `not settled`. `--max` (100 without it) cuts only `overrides`,
    `links` and `mayBeLinks`. `mayBeLinkCount` is `null` when those numbers weren't looked for and none is listed: small
    counts look like the numbers of the first full master's records (mostly Starfield.esm), so most are looked for only
    when nothing else uses it.
    Flag names (0.43.0): a scene actor's 0x4 is `CanBeRemoved`, 0x8 `RunOnlyScenePackages`, 0x10 `NoCommandState`; a key's
    0x1 is `AllowQuestItemCrafting`, 0x2 `NonInstancedKey`. A saved filter or spec with an old name means another bit.
    `edit` takes the two of a key and `RunOnlyScenePackages`; for `CanBeRemoved` and `NoCommandState` give the number.

46. Find missing and unused files of a mod (0.38.1), for example before a release. Read only:

        sf-mod-check asset-use MyMod\MyMod.esm
        sf-mod-check asset-use "<game's Data folder>\MyMod.esm" --mod-folder "C:\Mods\MyMod" --max 0 --json

    It lists the model and voice files the plugin names, with where each one is (loose, in an archive, the game's, or
    MISSING), then the mod's own voice, mesh and geometry files that nothing found names. Other plugins are asked for a file
    the plugin doesn't use: its masters, the plugins in the given folders, and the installed plugins that have it as a master.
    Exit 0 = every file was found and is used, 1 = a file is missing, unused or "not judged", or something couldn't be checked,
    2 = couldn't run. **Never tell the user that an unused file is safe to delete:** a script can build a path, and a plugin that
    wasn't asked can use the file. Textures, materials and other sounds aren't looked at. A model named inside a longer block
    of data isn't listed, and a note counts those. JSON: `named` (`kind`, `path`, `place`, `where`,
    `noLip`, `users`), `namedTotal`, `missing`, `unused` (`kind`, `path`, `where`, `why`), `unusedTotal`, `modFiles`, `usedByName`,
    `usedByGameRule`, `usedByOthers`, `replacesFile`, `notJudged`, `alsoAsked`, `lookedIn`, `notChecked`, `notes` and `result`.
    Last line `RESULT: 3 named files (1 missing); 3 files of the mod with nothing found that names them`.

47. Compare a built plugin with the spec it was built from (0.38.1). Read only:

        sf-mod-check spec-check MyMod\MyMod.esm myspec.json --json

    `--max <n>` cuts the lists of matching records and of records outside the spec (0 lists all).

    The spec is JSON (`{ "records": [ { "record": "MyMug", "fields": { "Value": 10 } } ] }`) or a tab-separated table whose
    first line is `record`, `field`, `expected`. A record is an EditorID or a FormKey, and a field has the name that
    `find --full` prints. `List[0].Part` or `List[Part=value].Part` picks an entry. A list in the spec is the whole list in its
    order, `{ "holds": [...] }` asks only for some entries, and `null` means empty. Flags are names in any order. Links are given by
    EditorID or FormKey, also where the plugin stores a plain number. The README has the full rules. To write a spec, copy the
    values from the report of a first run: it shows what the plugin holds. That makes the spec say what the plugin has, so check
    each value against what the user asked for. Exit 0 = every record matches, 1 = a record is different or missing, 2 = an
    error in the spec, something couldn't be read or compared (`NOT CHECKED`), or it couldn't run. It compares the plugin's own
    copy, not the winner of a load order. A partial form is compared only for a cell, topic, location, quest or worldspace.
    JSON: `records` (`record`, `status`, `note`, `formKey`, `editorId`, `type`, `fields` with `field`, `status`, `compare`,
    `expected`, `actual`, `notInPlugin`, `notInSpec`, `note`), `others`, `matching`, `different`,
    `missing`, `specErrors`, `recordsNotChecked`, `notChecked`, `notes` and `result`.
    Last line `RESULT: 4 records in the spec: 2 matching, 1 different, 1 missing; 1 other record in the plugin`.

48. Change many records at once (0.39.0). Preview first, show the user the list, then run it:

        sf-mod-check edit MyMod.esm --type MISC --where "Name ~ Salvage" --set Weight=0.5 --preview
        sf-mod-check edit MyMod.esm --type MISC --where "Name ~ Salvage" --set Weight=0.5 --as-overrides --set-light --out MyPatch.esm

    `--type` is needed, and `--where` (repeatable) takes the filters of `find --where`. `--set <field>=<value>` sets a
    number, a text, a link, and since 0.40.0 a named value, `true` or `false`, a file's path (stored as typed) or a
    whole set of flags (`Flags=0x30`). Since 0.40.0 `--add-to "Flags=Essential"` and `--remove-from` also set and clear
    one flag. A named value or a flag can be given by its number, and by its name only when that is proven. A refused name's
    message gives the number. `--add-to` and `--remove-from` refuse 0, and `--add-to` a bit that the record doesn't show as a flag (an NPC's 0x80). `--where "FormKey = 000800:MyMod.esm"` chooses one record. `--add-to <list>=<record>` and `--remove-from` change `Keywords`, `AttachParentSlots`,
    `ForcedLocations`, `Items` (form list, outfit), `AdditionalRaces` (armor addon), an NPC's `HeadParts` and `Packages`,
    and the `ActorEffect` of an NPC or race. Only records the plugin itself holds change. When one can't be changed
    safely, nothing is written. They go in one run only with each other and `--set-light`, `--set-medium`,
    `--new-record`, `--set-author` or `--set-description`. `--as-overrides` and `--preview` go with them too. Since
    0.42.0 `--set` also reaches script properties, leveled list entries, cells, worldspaces, placed objects and dialogue
    (task 48b). A translated text of a localized plugin, such as a name or a text game setting, needs
    `--as-overrides`; a text the game doesn't translate, such as a keyword's Notes, doesn't. `Name = Big cup` sets
    "Big cup". From
    Starfield.esm the new plugin holds the English texts itself; 85 spacesuits and packs are refused because the English
    tables lack a name. `--preview` needs no `--out` and writes nothing. With `--as-overrides` it doesn't copy the records,
    so a record that can't be copied is refused only by the run. Since 0.44.0 a preview with `--out` gives the run's
    warnings about a new file name. With `--as-overrides` it names the new type that `--set-light` or `--set-medium`
    gives, and with `--out` too it refuses a name that the run would refuse. Last line `RESULT: PREVIEW (...)` or
    `RESULT: KEPT (...)`, exit 0. `--json` edits have `type`, `editorId`, `field`, `oldValue`, `newValue`; the object has
    `alreadySo` and `notes` (the NOTE texts, maybe empty), and with `--as-overrides` `overrides` (`records`, `masters`, `texts`).

48c. Work values out, and change records from a table (0.43.0). Preview first, show the user the list, then run it.

        sf-mod-check edit MyMod.esm --type WEAP --where "EditorID ~ MyMod_" --set "AttackDamage*=1.2" --round nearest --max 200 --preview
        sf-mod-check find --plugin MyMod.esm --type MISC --fields "Value,Weight" --export items.tsv
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --type MISC --import-table items.tsv

    - **Arithmetic.** `--set "<field>*=<number>"`, also `/=`, `+=` and `-=`. `edit --round nearest|down|up`, `edit --min` and `edit --max`
      belong to the `--set` before them. A record without the field is left out and counted in a `NOTE`. In a share,
      `+=`, `-=`, `--min` and `--max` count in percent, and a plain `=0.3` on a share, such as `Entries[0].ChanceNone`,
      is 30%.
    - **Tables.** The user changes cells, and keeps FormKey, EditorID, Name, Type and Winner. Save as CSV UTF-8 or
      Unicode Text. Columns other than FormKey and whole rows can go. `edit --import-table` goes in no run with `--set` or
      another option that changes fields. A cell's text is taken as it stands (a backslash is one), but a `'` before
      `=`, `+`, `-` or `@` is taken off. A number with fewer digits counts as unchanged only when the record's number is
      longer than 11 characters, or when a spreadsheet wrote it with three digits, such as `1.19E-07` for 1.1920929E-07.
      So is a share with two decimals that is the record's share rounded, such as `24.61%` for 24.6094%.
    - **Refused** (each message says what to do): a result with decimals in a whole-number field without `--round`; a
      result the field can't hold; arithmetic on text, a link, a named value, `true` or `false`, a group of fields, a
      whole list, a part of a condition or packed data, or the flags of a record's header; division by 0; `--min` above
      `--max`; any wrong row of a table, an empty cell, a changed EditorID or Name, a row for a record the plugin
      doesn't hold, two rows for one record, a table of another plugin, a file that isn't UTF-8 or UTF-16, letters lost
      by another program, a changed `\n` or `\t` cell of a `--tsv` table where the record has real line breaks or tabs,
      and a table with nothing changed; a new stage, effect or menu item number that a script fragment doesn't follow; a
      new ID for a quest's alias; `--copy-field` of only the script or only the fragments when they wouldn't fit;
      `--fix-lists` with nothing broken or in a plugin that can't be read in full; and `--remove-chosen` of a record
      that a staying record links to, or of a quest or other parent with records of its own without `--with-children`.

48b. Edit any field (0.42.0). Run `find <record> --full` first, because its names are the path. Preview, show the
    user, then run.

        sf-mod-check edit MyMod.esm --type INFO --where "EditorID = MyMod_Greeting" --set "Responses[0].ResponseText=Try it." --preview
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --type SMQN --where "EditorID = MyMod_Node" --set "Conditions[0].RunOn=Reference" --set "Conditions[0].Reference=PlayerRef"
        sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --type SPEL --where "EditorID = MyMod_Spell" --set-raw "MDOB=01 08 00 00"

    - **Paths.** `Model.File`, `Conditions[2]` (rows count from 0), `Scripts[last]`, `Scripts[Name=MyScript]` (exactly
      one row must fit). Every record type but NAVM and NAVI. A field the record lacks is added, except in a partial form.
    - **Values.** As `find` prints them: a point `1.5, 2, 3`, a color `255, 128, 0` (a fourth number is alpha), a share
      `25%` or `0.25`, a time `05:30`, raw bytes in hex, a link by EditorID or FormKey (`PlayerRef` too). A value that
      the field can't hold, because it stores it in steps, takes the nearest step (a line's `Flags.ResetHours` is cut down instead), and is reported
      as stored, with a `NOTE` (in `--json`, `notes`); tell the user.
    - **Conditions.** Parts `Function`, `First`, `Second`, `Third`, `Value`, `Operator`, `RunOn`, `Reference`, `Or`.
      A new function may need its parameters after it, or `--clear "Conditions[0].First"`. A condition's text takes only
      Windows-1252 letters. In a list, `--add-to`/`--remove-from` of a flag need the row (`Aliases[0].Flags`).
    - **`edit --set-raw "<subrecord>=<hex>"`** (`DNAM[1]` = the second). The WARNING says the bytes aren't understood; pass
      it on and ask for a game test. Refused for navmeshes (also `NVNM`), `EDID`, unreadable bytes and `--as-overrides`.
    - **Packed data** (`REFL`, `Reflection`, `ReflectionDiff`, `PTCL`, `PCCC`, `XNSE`): `find` shows the values by
      name, `edit` changes them by the same path (`REFL.Entries[0].OverrideMaterialPath`; a list needs the row, or
      `[Key=a.mat]`). `--where`, `--fields`, `--tsv` take `REFL.Entries.Key`; a path behind a text, number or link is
      refused when a record holds that part. In `find --full --json` such a field is an object. In `edit --json`, `oldValueFromParent` true means that
      `oldValue` is the parent's. An empty row isn't made where rows hold a named value or several kinds (copy a row; a
      map takes no copy).
    - **Refused** (the message says what to do): a field that says how other data is stored, navmeshes, a quest alias's
      `Collection`, the topics of a package's `OnBegin`, `OnEnd` and `OnChange`, a placed object's `Traversals` and
      `LightLayerData`, an object mod's `Unknown2`, `DataName`, `MaxRank` and `LevelTierScaledOffset`, another kind of
      value (a condition's function excepted), and a change that would move a record to another cell, block or quest. The README
      part "Edit any field" has the whole list.

    - **Rows** (0.42.0): `edit --add-row "<list>"` (empty; fill with `--set "<list>[last].<part>=..."`), `edit --add-row
      "<list>=[0]"` (a copy), `edit --remove-row "<list>[1]"`, `edit --move-row "<list>[1]=0"`, `edit --clear "<field>"` (on
      a list, the same as taking out every row). Options run in order, except that all `--add-to`/`--remove-from` of one list are made
      together. Don't mix them with row options for that list; use two runs. A leveled list holds 255 rows. Some numbers
      follow a row (stages, form list conditions, perk ranks, template parents, fragment log entries), and some rows and
      lists are refused: see the two tables in the README, "Rows of a list", and pass the refusal on. A copied row keeps
      its number (alias ID, stage Index, PerkEntryID), so change it with `--set`. Removing a quest alias that packages or
      conditions name gives no warning, so look first.
    - **Record flags:** `--add-to`/`--remove-from "MajorRecordFlagsRaw=<flag>"` (name from `sf-mod-check flags`, or
      number). Not Deleted, Compressed, Partial Form (use `edit --make-partial`), or Persistent.
    - **`edit --copy-field "<field>=<record>"`:** the field as another record has it, scripts included. To check a script copy,
      run `find <record> --full` on both, not `find --compare`. Refused: packed data of another plugin (any block, and with
      `--as-overrides` from any plugin), record numbers in plain bytes that would mean other records, a `ReflectionDiff`
      or `ReflectionParent` alone when the parents would disagree (same plugin: copy both; else the Creation Kit),
      `Destructible.Data` or `.Stages` with another stage count (copy `Destructible`), one field twice, and a missing
      master (give `--masters-dir`). `--set "ReflectionParent=..."` alone is refused when the record's difference block
      names another parent (copy both from a record with that parent; with none, or with `--as-overrides`, the Creation
      Kit). `--clear "ReflectionParent"` is refused then too (clear `ReflectionDiff` with it). `--set` can't share a field with
      `--copy-field`, `--clear`, `--add-to` or `--remove-from`. Rows named or counted by number: a form list's `Items` with
      `ConditionalEntries`, `MarkerParameters` with `MarkerFiles`, and `Properties` with `Properties2` are copied together
      (one option right after the other, same record). Also refused: a list that a script fragment names (quest `Stages`,
      perk `Ranks`, `MenuItems`), scripts that name a row the record lacks, a quest's scripts when a script is on an
      alias or a setting names one of that quest's aliases, a quest's `Aliases` when its own scripts name one that way, a
      scene's `Actions` (and named `Phases`), and the lists that row options refuse whole. Do what the message says.
    - **`--set "EditorID=<new name>"`:** renames one own record. Not with `--as-overrides`. A WARNING in the change line
      (not in `--json`'s `warnings`) means other names need changing too; tell the user.

49. Check a mod before the user installs it (0.39.0). Read only:

        sf-mod-check conflict --candidate "C:\Downloads\SomeMod-1.0.zip" --out candidate-report

    Takes a mod archive or folder, adds it to the load order, and lists only the lost changes, missing masters, missing
    files, ITMs and type changes that involve it. Not with `--extra-data`. The plugin counts and overridden records still
    count the whole load order. `conflict` counts an archive such as `MyMod - Sounds.ba2` as loaded, but the game
    doesn't load it by itself, so a file only in it isn't listed as missing. `conflicts.json` gets `candidate`
    (`name`, `plugins`, `notCompared` with `plugin` and `why`). Another active mod that wasn't loaded or was read only
    in part is named under "Mods not compared with it in full", and the RESULT line has a count of them before
    the report's path (none when there are none); tell the user. A load order none of whose mods was found ends CANNOT CHECK. The exit codes are those of `conflict`.

50. Run a file of edit, copy, clean and check commands (0.39.0; `clean`, `check`, `start` and the line options since
    0.41.0), so the same plugins can be made again:

        sf-mod-check recipe my-recipe.txt --out my-build
        sf-mod-check recipe my-recipe.txt --check my-build

    Each line is one `edit`, `copy`, `clean` or `check` command without the program's name, or `start "<plugin path>"`,
    after which lines name that plugin without its folder; `#` lines are comments. An `edit` or `clean` line may reuse the name of a file an earlier line made or
    `start` named, `check` makes no file and its findings don't stop the run, and `<fill in: ...>` anywhere is a blank
    that refuses the recipe. With a `clean` line, the recipe's `--out` can't be inside the game's Data folder. A line's
    `--out` is a file name without a folder (for `clean` a folder name), and a later line can read it by that name. Other paths count from the recipe's folder.
    When a line reads an earlier line's file, masters are looked for in the new folder first, then in the line's own
    `--masters-dir` folders, then, for `copy`, in the folders of the plugins it reads, then in Data (`--masters-dir .` is
    the recipe's folder). A line that reads a new file and also an outside file with a new file's name is refused: give
    the earlier line's `--out` another name. `--json`, `--verbose` and `--log` aren't taken on a line, nor
    `clean --all`, `clean --preview`, `check --no-hints`, `check --fix-plan` and `check --plugins-from`. The folder must
    not exist; one refused or failed line deletes it. `--check` says `UP TO DATE` (exit 0) or `REBUILD` (exit 1). It
    compares whole files, and doesn't look at masters that no line names or at the new files. Exit 0 = kept or unchanged,
    1 = a proof failed or something changed, 2 = refused or could not run.

    Change the lines with these (exit 0 = done, 2 = refused; give exactly one of `--out`, `--check`, `--list`, `--add`,
    `--remove`):

        sf-mod-check recipe my-recipe.txt --add "edit MyMod.esm --out MyMod.esm --sort-masters"
        sf-mod-check recipe my-recipe.txt --list --json
        sf-mod-check recipe my-recipe.txt --remove 5 --stamp 1f2e3d4c5b6a

    `--add` saves one line (a new file if none). It refuses a line with an option its command doesn't take, without a
    needed one, or reading a file that isn't there; it does not catch every wrong value or a missing folder, master,
    field or record, which stop the run later. `--list` gives the line numbers (lines of the file), a stamp, and with
    `--json` `tool`, `version`, `recipe`, `stamp` and `lines` (`number`, `text`, `problem`, `fix`). `--json` goes only
    with `--list`, `--stamp` only with `--remove`, which needs the stamp `--list` printed and refuses a line a later line
    needs. List again after each removal. Last lines: `RESULT: LISTED|ADDED|REMOVED (...)`.

51. List what sf-mod-check keeps on the user's disk, and remove it (0.40.0):

        sf-mod-check kept-files
        sf-mod-check kept-files --remove unused

    The first only lists. The second only shows what `--yes` would remove. **This command deletes folders when `--remove`
    and `--yes` are both given.** Show the user the preview and ask before you add `--yes`. The list shows at most 20
    folders of each kind (`--max 0` shows all), and `--yes` deletes the ones it leaves out too: give the user the number in
    the `RESULT: PREVIEW` line. `--remove all` covers all the copies, caches and leftover temporary folders that
    `kept-files` finds. README, "Known limits", says which it can miss. It doesn't list patches, copies, reports or logs. A
    cache or a temporary folder is removed whole, with anything else saved in it. A copy of a Data folder goes with every
    plugin file in it, one that the user saved there too; any other file of the user's keeps the copy. Run `--remove` when no other sf-mod-check
    command is running. Removing was tested
    on made-up folders only. Exit 0 = done, 1 = something couldn't be removed, 2 = could not run.

52. Make a patch from two versions of a plugin (0.44.0), for example from a mod's old and new version, or from an
    original and the plugin that replaces it. **Nobody has tried a patch made by `version-patch` in the game yet.** Say
    so to the user, and have them try it on a copy of a save.

        sf-mod-check version-patch 1.0\MyMod.esm 1.1\MyMod.esm --out MyMod-patch.esm
        sf-mod-check version-patch 1.0\MyMod.esm 1.1\MyMod.esm --out MyMod-patch.esm --masters-dir "C:\Mods\Masters" --json

    The old version comes first. Both files have the plugin's own file name, so they are in two folders, and both are
    full, medium or light. The patch is a new full plugin that loads after the old version, which is always one of its
    masters. Its other masters are all those of the new version. It holds the changed and added records, and the cell, worldspace, quest or topic that one belongs to. A new
    record keeps its number, so `check` on the patch gives it a WARNING for an injected record; that is expected. When
    the new version has a new master, the patch also holds the overrides that are the same in both. Options: `--out`
    (required; a new file, not named like the plugin or a master), `--data`, `--masters-dir` (repeatable, searched
    first, then the new version's folder, the old version's folder and Data), `--json`, `--quiet`, `--verbose`, `--log`.

    Refused (nothing written): different file names, or two plugins that share too little for a patch (strangers, or a
    version that has none of the old records or uses most of their numbers for other records: use the new version itself); different types; a
    localized version; a record held twice, a number past the master list or a compressed record that can't be unpacked;
    versions that can't be compared in full; a used number that is another type of record now; a new navmesh; a line,
    topic, scene or branch that moved to another topic or quest, or a cell to another worldspace; a new record that a
    patch can't carry; nothing to patch; a missing master; an `--out` name or path that can't be used.

    Exit codes of `version-patch`: 0 = the old version with the patch has the new version's records, 1 = a proof failed
    (nothing kept), 2 = refused, could not run, no changed record can be copied (`RESULT: NOT KEPT`), or the patch was
    written and the old version keeps something (`RESULT: INCOMPLETE`). Read the exit code and the `RESULT:` line, because a 2 can come with a written patch. Tell the
    user every `STAYS`, `PARTLY`, `LEFT OUT` and `WARNING` line. `STAYS`: a record or change that only the old version
    has. `PARTLY`: a partial form in the new version leaves fields of the old version, and may leave entries or parts.
    A worldspace goes without its RNAM, OFST and CLSZ lists, which the Creation Kit makes.
    `LEFT OUT`: a record that can't be copied whole, such as a changed navmesh map (NAVI). The patch holds records only:
    the user also needs the new version's changed files (`diff` on both versions of the whole mod names them).
    `--json` has `records` (each with `change`: `changed`, `added`, `the same` or `brought along`), `oldVersionKeeps`
    (`kind`: `lost`, `partly` or `left out`, and `reason`), `masters`, `proof` (`copies`, `gap`, `check`, `versions`),
    `warnings`, `notes`, `kept`, `result` (`kept`, `incomplete`, `not kept`, `refused` or `cannot run`) and `exitCode`.

## 6. Inputs and outputs

These options are taken by many commands. `sf-mod-check <command> --help` says what each does for that command.

| Option | Commands that take it |
|---|---|
| `--plugins` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `patch check`, `clean` and `ba2 find` |
| `--mo2` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `clean` and `ba2 find` |
| `--profile` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `release`, `clean` and `ba2 find` |
| `--vortex-loadorder`, `--vortex-modlist`, `--vortex-staging` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch` and `ba2 find` |
| `--extra-data` | `find`, `cell`, `lines`, `scenes`, `overrides`, `conflict`, `patch`, `patch check` and `ba2 find` |
| `--plugin` | `find`, `cell`, `lines`, `scenes` and `overrides` |
| `--data` | every command but `new`, `voice-format`, `forbidden-text`, `triage`, `recipe`, `ba2 list`, `ba2 extract`, `kept-files` and `commands` |
| `--plugins-from` | `check` and `skips` |
| `--masters-dir` | `check`, `find`, `cell`, `lines`, `scenes`, `summary`, `flags`, `text`, `overrides`, `voice-lines`, `asset-use`, `spec-check`, `gap`, `release`, `clean`, `edit`, `copy`, `version-patch`, `localize` and `skips` |
| `--ini` | `check`, `asset-use`, `conflict` and `ba2 find` |
| `--language` | `check`, `text`, `asset-use`, `conflict`, `localize` and `ba2 find` |
| `--max-memory` | `conflict` and `patch` |
| `--quiet`, `--verbose`, `--log` | every command but `new`, `kept-files` and `commands` |

- **Input:** one plugin file per run, plus its masters, found in this order: `--masters-dir` folders (or the plugin's
  own folder when none is given), then the Data folder (`--data`, else Steam's usual
  `C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data`; with no `--data` and no game there, a plugin that
  sits in a folder holding Starfield.esm uses that folder). For `check`'s assets step, the plugin's own folder is
  always searched first for loose files and the plugin's own archives, with or without `--masters-dir` (a master's
  archives and the INIs' archives are looked for in the masters' order only), so the mod's own `<plugin> - Main.ba2` and loose files
  beside the plugin count (0.16.2).
- **Output (stdout):** a summary line; `ERROR [check] ...` lines (broken: fix before release); `WARNING [check] ...`
  lines (probably a mistake); `NOTE [quest-stage-unset] ...` lines (0.19.0: quest stages that weren't checked, and
  why; not counted in RESULT); `HINT [check] ...` lines (how to fix that check's findings with sf-mod-check or the Creation Kit, or what sf-mod-check can't do yet);
  a `SHIPS: <n> ships listed: ...` count line only when the plugin adds or overrides a ship (0.10.0; the per-ship
  listing of modules by system, class, weapon slots and missing systems is in the `--verbose`/`--log` log; missing
  systems on an added ship with a cockpit are a `WARNING [ships]` line); and always one last line `RESULT: OK|FAILED|CANNOT CHECK ...` (since 0.36.0 it adds `, <n> with no type to test` after the link count, for links in fields that may hold any record). Scripts should read only the exit code and the lines
  starting with `ERROR `, `WARNING ` and `RESULT: `.
- **stderr:** notes (very large plugin, no Starfield.esm found), error messages for bad arguments, and the
  `--verbose` log lines (`log: ...`).
- **`release`:** input is one or more zips, stage folders, `.ba2` files or plugins (`release <zip|folder|ba2|plugin>...`, 0.15.0). Output (stdout) is `PROBLEM`, `REVIEW`, `WARNING` and `NOTE` lines, each as
  `<LEVEL> [rule] text`, then `ACCEPTED [rule] text (was a <LEVEL>; accepted by <where> <entry>)` lines for findings
  an `--accept` entry accepted (0.15.2), then `RESULT: OK|FAIL (n problems, n to review, n warnings)`, with
  `, n accepted` before the closing parenthesis when any were accepted (or `RESULT: CANNOT CHECK (...)`).
  Exit codes: 0 OK, 1 FAIL, 2 can't check (bad arguments such as `--size-total` without `--profile creations` or a malformed `--accept` entry, a bad zip, a missing file, an input folder, `--tested` file or `--stage` folder inside the game folder, two loose inputs of the same name, or an error that stops the check). Scripts should read the exit code and the `PROBLEM ` and `RESULT: ` lines.
- **`triage`:** input is one .zip, .7z or .rar (unpacked into a temp folder that is removed at the end;
  password-protected archives are refused), a mod folder (read where it is; the game's install, its Data or Content folder, or a folder inside them is refused) or
  one plugin (with the archives beside it that share its name). Output: `<out>\<name>-triage.html`, `.txt` and
  `.json` (default `<out>` = the input's folder, or the current folder when the input is inside a game install; when both are, nothing is written and exit 2 asks for `--out`; an `--out` inside a game install is refused the same way; a folder or `--out` path that can't be checked against the game is refused too, with a message saying so).
  The JSON has `triage_not_a_verdict: true`, `input` (name, path, kind, size, sha256), `game_data`, `game_found`,
  `incomplete` (sections that stopped early), `findings` (each `level` NOTE or LOOK, `section`, `file`, `text`) and
  `tables` (`section`, `title`, `columns`, `rows`). Since 0.36.1 an attached script that only the mod's Xbox or PlayStation
  archive holds gets the LOOK for a missing script, with that archive's name. Since 0.17.0 the Plugins section has the table "Changes to
  official records, field by field" (columns Plugin, Record, Field, Path, Kind, Before, After): one row per changed
  value or list entry, with Kind `changed`, `added`, `removed`, `same entries, other order` (a list reordered),
  `kept entries, other order` (0.37.1: the kept entries moved and the list also changed; one row beside the entry rows),
  `same English text, translations dropped` or `same English text, translations added`, or `not shown` (a row that
  counts the record's rows past 200, plus 200 more for its rows of the two translation kinds). Padding members (`Unused`) get no rows; a field whose only difference is padding
  gets one `changed` row whose After ends with "(only padding differs ...)". Rows of real changes come before rows of
  translation-only fields. A list too long to match entry by entry (over 2,000 entries, no key, length changed) gets
  one `changed` row that says so. Use it, not the cut-off Before and After of "Changes to official records", to
  say what an override changed. On stdout: a summary line, one `LOOK [section] ...` line per LOOK,
  `INCOMPLETE ...` lines, and always one last line `RESULT: REPORT WRITTEN (<n> to look at, <n> notes) <html path>` or
  `RESULT: NO REPORT (...)`. Exit codes: 0 = report written (whatever it found: there is no "fail"); 2 = bad input,
  setup or an error that stops the run. With `--fail-on-replaced` (task 40) the last line and exit code are its own. Scripts should read the exit code and the JSON.
- **`gap`:** input is one plugin and its masters. Output: a summary line, `  ERROR   ...` lines (data Mutagen
  loses, found on 0.54.4 and the same on 0.55.0, and full masters' placed references missing from the ONAM list; since 0.30.0 a plugin with light or
  medium masters no longer gets a false ONAM ERROR for its own references), `  WARNING ...` lines (other fields the master has and
  the plugin lacks; at most 200, then `  ... n more warnings`), a count line, then always one last line
  `RESULT: OK (0 errors, n warnings)`, `RESULT: FAIL (n errors, n warnings)` or `RESULT: CANNOT CHECK (...)`. A
  missing master prints `master <name> not found in <folders>` before the CANNOT CHECK line. Exit codes: 0 = no
  errors, 1 = errors, 2 = can't check (missing plugin or master, not a plugin, bad argument).
- **`find`:** input is one record (an EditorID, a FormKey or a console FormID) and a load order (`--plugins`
  or `--mo2` with `--profile`, `--data`, `--extra-data`). Output: a line naming the load order, then per record a heading
  `EditorID [FormKey] TYPE "Name"`, `  defined in:`, `  winner:`, `  also in:` (when other plugins have a copy) and
  `  fields:` (at most 40 fields; `--max 0` = all), then always one last line `RESULT: FOUND n record(s) (n s)`,
  `RESULT: NOT FOUND (...)` (after a `HINT:` line) or `RESULT: CANNOT CHECK (...)`. With `--json`, stdout is one
  object instead: {`tool`, `version`, `query`, `type`, `loadOrder` {`source`, `plugins`}, `matches` [{`formKey`,
  `editorId`, `type`, `name`, `definedIn`, `winner`, `plugins`, `fields`, and since 0.16.1 `entries` {field name:
  [entry text, at most 50; `--max 0` = all]}}], `result` (`found`, `not found`, `cannot run`), and `hint` or `error`}; keys are only
  ever added. Since 0.32.0, when the winning copy is a partial form (flag 0x4000), the name, EditorID, `fields`,
  `entries` and `--full`'s tree take each value it leaves out from the newest earlier copy that holds it, a
  `partial form:` line under the heading names those plugins, and the match gains `winnerPartial: true` and
  `fieldsFrom` (the plugins). Since 0.36.0 `heldInPart` [{`field`, `plugin`, `leavesOut`, `heldBy`}] (text: `held in part:`)
  names a field a partial form holds only part of (a model's light layer without its mesh; since 0.36.1 also
  a weather's cloud layers that are all disabled, or a package's idle timer of 0, in the earlier copy); it is there only when needed,
  and `--full` says `(left out by the partial form in <plugin>; <plugin>'s copy has it)` in place of each missing part.
  Since 0.38.0 `unusedScriptProperties` [{`plugin`, `script`, `property`, `value`, `gameUses`, `gameUsesFrom`}] (text:
  `not used by the game:`) lists the script property values of a partial quest that count as not used by the game (README, "Traps");
  every other key has the value it does use. `gameUses` and `gameUsesFrom` are null when the last
  full copy doesn't set the property (the script's own default stays) or a later copy leaves the script out. With `--versions` each version has its own list, and `noChanges` is `unused` when the
  copy changes nothing else. `refs` has `onlyInUnusedScriptProperties`, the number of quests left out because only such a
  value points at the record. All three are there only when there are any. With `--plugin` and no record (0.16.1), the text lists every record (at most `--max`), then
  `... and n more records (...)` when some were left out, then `<plugin> holds n records: n new, n overrides; by
  type: ...`, then `RESULT: FOUND n record(s) in <plugin>[, n listed] (n s)`; the JSON adds `plugin`, `total`,
  `listed` and `byType`, and `query` is null. Exit codes: 0 = found, 1 = not found (or a plugin with no records of
  that `--type`), 2 = can't run (bad option, no load order, missing folder or master). `--help` exits 0.
  With `--stages` (0.30.0) on a quest, the text has `  stages:` and `  objectives:` blocks in place of `  fields:`,
  and each JSON match gains `stages` {`source`, `overrides`, `stages` [{`index`, `flags`, `logEntries` [{`number`,
  `flags`, `text`, `note`, `conditions`, `fragment`}], `otherFragments`}], `objectives` [{`index`, `flags`, `text`,
  `targets` [{`alias`, `flags`, `keyword`, `conditions`}], `setBy` [{`stage`, `logEntry`, `call`, `value`}]}]}.
  A `fragment` (null when the log entry has none) is {`script`, `function`, `logEntry`, `problem` (null or what
  couldn't be read), `setsStages` [{`quest` (null = this quest), `stage`}], `objectiveCalls` [{`call`, `quest`,
  `objective`, `value`}], `unread` [text]}.
- **`diff`:** input is two plugins, or two mods (each a .zip, .7z or .rar, unpacked into a temp folder that is
  removed at the end, or a folder read where it is); plugins in two mods are paired by file name. Output: the report
  on stdout, or in the `--out` file (text, or JSON with `--json`), then always one last line on stdout:
  `RESULT: NO DIFFERENCES (...)`, `RESULT: DIFFERENCES (...)` or `RESULT: CANNOT DIFF (...)`. Exit codes: 0 = no
  differences (noise only counts as none), 1 = differences, 2 = bad input or setup. Scripts should read the exit code
  and the JSON. With `--json` and no `--out`, the RESULT line follows the JSON on stdout, so stdout is not pure JSON:
  use `--json --out diff.json` and load the file (stdout then gets only the RESULT line). `--raw --json` (0.37.1) has a shape of its
  own: `mode` (`builds` or `copies`), `complete`, `content_differs`, `problems`, `records` (each with its `changes`), `apart` (what isn't
  content) and `exit_code`. `--renamed --json` has `mode` `renamed`, `complete`,
  `differs`, `renames` (each with the names it `matched`), `counts`, `editor_ids`, `records` (each with its `changes` and `old_names`),
  `only_old`, `only_new`, `guesses`, `problems` and `exit_code`. Without either, the JSON shape (`schema` 1; a key that doesn't apply is null, not left out):
  - Top level: `schema`, `tool`, `old` and `new` (each `path`, `kind` plugin, folder, zip, 7z or rar, `files` (a
    count), `skipped` (a count)), `plugins`, `files`, `archives`, `scripts`, `differences` (true or false),
    `exit_code`.
  - Each of `plugins`: `name`, `status` (same, changed, added or removed), `old` and `new` (its path inside each
    input, null when it is only in one). A plugin only in one version has nothing more. A paired one also has:
    - `header`: `old` and `new` (each `type` full, medium or light, `flags` as hex, `form_version`, `masters` (each
      `name`, `type`, `found`), `hedr_records`), and `changes` (each `text`, and `real`: false = information only).
    - `records`: `old` and `new` (each `records`, `own`, `overrides`, `past_end`, `duplicates`, `unpackable`), and
      the totals `own` and `overrides`, each a count object: `added`, `removed`, `changed`, `noise`, `renumbered`,
      `same`.
    - `types`: each `type` (the record type, such as REFR) with `own` and `overrides` count objects.
    - `fields_not_compared` (why Mutagen couldn't read the plugin, or null), `links_not_compared` (0.38.1: how many records hold
      a number that may be a link and was compared as a plain number, and why, or null), and `changed`: each `key`, `type`,
      `editor_id`, `override`, `fields` (the field names that differ), `not_compared`, and (0.22.0) `detail`: one
      object per changed value or list entry, as triage's field-by-field table has it: `field`, `path` (such as
      `Keywords` or `Aliases[ID 3].Factions`), `kind` (`changed`, `added`, `removed`, `same entries, other order`,
      `kept entries, other order` (0.37.1: the kept entries moved and the list also changed),
      `same English text, translations dropped` or `... added`), `before`, `after` (each at most 2,000 characters);
      `detail_not_shown` counts the lines past the limit of 200 per record. `cut_short` (0.37.1) is null when no limit cut the
      record's detail, or else has `values` (how many values were cut), `detail_lines` (how many lines are left out) and `see_all`; run again
      with `--max 0`, which lifts both limits. The text report shows up to 10 of
      these lines under each changed record (`--all` shows up to 200, `--max 0` all).
    - `renumbered`: each own record that kept its type and EditorID under a new FormID: `type`, `editor_id`,
      `old_key`, `new_key`.
    - (0.31.0) `moved_references`: each own persistent reference that kept its FormID but moved: `key`, `type`,
      `editor_id`, `old_cell`, `new_cell`, `old_position`, `new_position`, `old_rotation`, `new_rotation` (each
      `[x, y, z]`, rotation in radians), `distance`, `rotation_changed`, `cell_changed`; null when the plugin couldn't
      be read for it (`moved_not_checked` says why). `moved_not_read` counts the persistent references whose position
      couldn't be read in one version.
    - `cells`: each `cell` (key), `editor_id`, `added`, `removed`, `changed` and `moved_out` (each an object of counts
      keyed by record type, such as `{"REFR": 3}`), and `records` (each `change` added, removed, changed or moved
      out, `key`, `type`, `editor_id`, `moved_from`, `moved_to`).
    - `leveled_lists`: each `key`, `type`, `editor_id`, `override`, `added` and `removed` entries (each `level`, `ref`,
      `editor_id`, `count`), and `other_entry_changes`.
    - `base_swaps`: each `key`, `type`, `editor_id`, `cell`, and `old` and `new` (each `key`, `editor_id`).
    - `editor_ids_missing`: the masters that weren't found, so their records show as FormKeys.
    - `editor_ids_damaged`: the masters that were found but stop early (damaged or cut short) before every record
      asked for, so some of their records show as FormKeys.
  - `files` (null for two plugins): `added` and `removed` (paths), `changed` (each `path`, `old_size`, `new_size`),
    and `same` (a count).
  - `archives` (null for two plugins): each `name`, `status` (same, changed, added or removed), `old`, `new` (paths
    inside each input), `type` (GNRL or DX10), `old_files`, `new_files`, `same_bytes`, `added`, `removed` and `changed`
    (file names inside), `same` (a count), `error` (why its files couldn't be listed, or null).
  - `scripts` (null for two plugins): each changed .pex as `path`, `where` (loose, or the archive's name), `error`,
    `code_same` (true when only the bytes differ), and `objects`, each `name`, `status` (added, removed or changed), `parent_change`,
    `states_added`, `states_removed`, `functions_added`, `functions_removed`, `functions_changed`, `other` (names
    only, never code).
- **Exit codes of `check`:** 0 = no errors (warnings allowed), 1 = errors, 2 = couldn't check (bad arguments, a missing file or
  folder, a file it couldn't open, or it ran out of memory: then no result is shown for an unfinished check). With several plugins, the worst of their codes.
- **Help (every command):** `--help`, `-h` and `<command> --help` print the help on stdout and exit 0 with no RESULT line (since 0.13.0; 0.12.0 and earlier exited 2). A bad argument still exits 2 with its RESULT line.
- **Log:** only when asked: `--log <file>` writes it to that file (a relative name is in the current folder; overwritten each run; a mod file, a link to one, a file stream or a folder is refused, since 0.29.0 as for `text --out`), `--verbose` to stderr. It
  holds the version, the arguments, the plugin, the Data folder and why it was chosen, where each master was found (or
  every place looked), the caches used or rebuilt, the time per stage, a count of findings per check, and on a crash
  the full error. It names folders on your PC: read it before posting it anywhere.
- **conflict input:** the active (`*`) lines of a Plugins.txt (`--plugins`, else the game's own
  `%LOCALAPPDATA%\Starfield\Plugins.txt`; with neither it stops with exit code 2), the plugins themselves from
  `--extra-data` and then the Data folder (`--data`, else Steam's usual one). Since 0.16.0, `--mo2 <MO2 instance
  folder>` (the one with `ModOrganizer.ini`) and `--profile <name>` (default: MO2's selected profile) read a Mod
  Organizer 2 profile instead: the order from its `loadorder.txt` (else `plugins.txt`), the on/off marks from
  `plugins.txt`, and plugins, archives and loose files from `--extra-data`, then MO2's Overwrite, then the enabled
  mods from the top of `modlist.txt` down, then `Documents\My Games\Starfield\Data` when it exists (0.16.1), then Data (`--data`, else `<gamePath>\Data` from the ini, else Steam's).
  `--mo2` with `--plugins`, or `--profile` without `--mo2`, is exit 2. `loadOrderSource` then starts `MO2 profile `.
  Since 0.38.1, `--vortex-loadorder <export.json>` (Vortex's Load Order Export, or a Modlist Backup `loadorder` file)
  gives the load order instead. Alone it stands in for a Plugins.txt: the files are those in the Data folder as it is
  now, and a `note` says so. With `--vortex-modlist <export.json>` (the modlist of the same export: which mods are
  enabled, and the conflict rules) each plugin is read from its mod's staging folder, so mods not deployed yet are read
  too; ask the user for both files. `--vortex-staging <folder>` names the staging folder (default: the one the deployment
  record in Data names, else Vortex's usual one) and needs `--vortex-modlist` (exit 2 without it). With `--plugins`,
  `--mo2`, `--profile` or `--plugin`, `--vortex-loadorder` is exit 2. With the modlist, files come from `--extra-data`, then the
  staged mods, then the My Games Data folder, then Data. stderr says where the plugins were read, which weren't found
  and which files two mods hold (not with `--quiet`). When two enabled mods hold different copies of a file, a winner is
  named only when it is known: a mod with a file override for the file never wins it (Vortex doesn't deploy that copy),
  then a before or after rule decides, then the last deploy, when every such mod was in it and no copy was added or
  changed since. When the last deploy contradicts an override or a rule, or nothing decides, the file is not settled (the
  mod that the export names for a plugin decides nothing): a load-order problem counts it, `ba2 find` marks it and names no winner, and a plugin is left out. When a plugin was left out for this, every
  command but `ba2 find` stops with exit 2 (`which copy of <plugin> wins`): have the user set a rule between the two mods in Vortex, deploy and
  export again, or give the folder of the copy to use with `--extra-data`. An `--out` inside the staging folder is refused. `loadOrderSource` then starts `Vortex load order `.
  An enabled mod with no folder is a `loadOrderProblems` line. Profile-local INIs aren't read (give `--ini`). Bethesda's own files load first
  (since 0.35.1 in the game's own order: Starfield.esm, Constellation.esm, OldMars.esm, ShatteredSpace.esm, SFBGS00D.esm,
  SFBGS050.esm, SFBGS003.esm, SFBGS004.esm, SFBGS006.esm, SFBGS007.esm, SFBGS008.esm, SFBGS047.esm, then Creations),
  except the official `BlueprintShips-*.esm` files, which load after every plugin, oldest file first (since 0.12.0,
  as the game does; a Plugins.txt line for one doesn't move it). A change lost to one of them is a `lost` entry
  with that file as `Winner`; its recommendation says no load order or patch brings it back, and `patch` lists the
  record under "Not built" (counted in the RESULT line's records not built) instead of building it. The report's
  Kind column says `Lost` for such a field, and since 0.15.0 the pair tables count those fields in a `Lost fields`
  column (report.html also puts an "n lost" badge on the pair; conflicts.json has no new key). The navmesh info map (`NavigationMeshInfoMap`) is the exception: it
  keeps its own note and its own "Not built" reason, because each plugin's copy lists only its own navmeshes.
  A mod with a BlueprintShips master gets a `loadOrderProblems` line but is still loaded and compared, judged
  against that master's version; `triage` reports that line as a load-order note, not as "left out". A patch whose
  copied values point into a BlueprintShips file gets it as a master and says so in the report's Notes. Since 0.38.0
  `patch` leaves the script property values of a partial quest out, because they count as not used by the game; for each
  partial copy the Notes name up to five, then "and <n> more". Since 0.44.0 `patch` also leaves a record out when
  the file can't tell whether a partial form sets a field (`it isn't known whether a partial form sets <field>:
  <why>`), and conflicts.json has `partialForms` for a record with a lost change.
- **conflict output:** a report folder (`--out`, default `sf-mod-check-conflict`) with `report.html` (to read),
  `report.md` and `conflicts.json` (for scripts: `lost`, `itms`, `loadOrderProblems`, `recordsNotRead`, `typeChanges`, `Errors`, and
  since 0.6.0 `assetsChecked` (false with `--no-assets`), `archivesRead`, `inheritedAssetUses` (missing-path uses
  left out because the version they override names them too), `assetsFailed` (why the assets step stopped part
  way, else null), `missingAssets` (each with `plugin`,
  `severity` ERROR for a script or WARNING for a model, `kind`, `path`, `script`, `users`, `finding`; since 0.14.0
  materials, textures and sounds are in `missingFiles`, with the same keys) and
  `unreadableArchives` (`archive`, `why`), `archiveCounts` (`gnrl`, `dx10`, `slots`; null if not counted) and
  `archiveLimitWarnings`, since 0.40.0 `archiveLimitFix` (null unless a count is over 256; `state`, `why`, `log`,
  `gameVersion`, `inGame` with `gnrl`, `gnrlOverflow`, `dx10` and `dx10Overflow`, and `note`), and since 0.10.0, unless `--no-priorities` is given, a `priority` on each `lost` entry and
  field (`normal` or `critical`), `benign` (entries shaped like `lost`, each field's `priority` `benign` or `ignore`)
  and `fieldPriorities` (`source`, `criticalEntries`, `benignEntries`), and since 0.38.0, only when there are any,
  `unusedScriptProperties` (each with `Plugin`, `formKey`, `EditorID`, `script`, `property`, `value`, `gameUses`,
  `gameUsesFrom`: a value in a partial quest that counts as not used by the game, so neither lost nor winning; such a quest's script data can
  be in two `lost` entries of one loser, its property values lost to one plugin and the rest to another; the RESULT line adds
  ", <n> script property value(s) of partial quests that count(s) as not used by the game")). On
  stdout a summary line and always one last line `RESULT: OK, <n> lost-change entries (...), <n> ITMs, <n> load-order
  problems (report: <path>; <seconds> s)` (with field priorities on, ", <n> benign entries shown apart" and, when
  there are any, " (<c> critical lost-change entries)" come right after the lost-change part; with ", <n> overrides that change a record's type", ", <n> missing assets
  (<s> scripts, <m> models)", ", <n> archives that can't be read" (with `--no-assets`: ", <n> archives that can't be
  read (not counted)"), ", WARNING <n> general|texture archives (over 256)" (since 0.40.0 also "(over 256; BA2 Limit Fix not yet confirmed)", ", <n> general|texture archives (over 256, handled by BA2 Limit Fix)" or ", WARNING <n> general|texture archives (over BA2 Limit Fix's 65535)"), ", <n> read problems (records not
  compared ...)" and ", <n> assets-check notes (...)" before `(report:` when there are any), or `RESULT: CANNOT CHECK (...)` or `RESULT: STOPPED (...)`. Progress lines go to stderr. Stack traces that Mutagen
  (the plugin library) prints itself when it can't fully read a scene's actions, for example
  `System.ArgumentException: Unexpected header type: PAQO` (5 on the author's 157-mod order; `check` can meet them
  too), go to stderr with each line starting `mutagen: `, and to the `--log` file; stdout holds only sf-mod-check's own
  lines. sf-mod-check doesn't count these as findings, so scripts should read only the exit code and the `RESULT: `
  line (in `check`, also the `ERROR ` and `WARNING ` lines).
  Since 0.41.0 conflicts.json always has `recordClasses` (records per class) and `records` (each with `formKey`,
  `recordType`, `editorID`, `class`, `accepted` and `copies` of `plugin` and `class`). Record classes, the worst last:
  `only-copy` (`find` only), `same`, `harmless`, `changed`, `unclear`, `clash`, `critical-clash`. Copy classes:
  `original`, `unchanged`, `harmless`, `replaced`, `kept`, `unclear`, `undoes`, `clash-wins`, `clash-loses`. With
  `--accept-file <file>` (once per file) it also has `accepted` (shaped like `lost`, each with `acceptedBy`) and
  `acceptFiles` (`files`, `warnings`, `groups` of `name`, `source`, `leftOut`, `hidden`), and the RESULT line adds
  `, <n> accepted entry(ies) shown apart`, with `(<n> of them hidden by a group; <n> WARNING about --accept-file)` as
  far as they apply, before the benign part. `find <record> --versions --json` gives `class` and `recordClass` on each
  copy.
- **conflict exit codes:** 0 = report written (whatever it found); 2 = couldn't run (since 0.38.1 a load order whose mods aren't in the folders searched, so none was read; running out of memory included:
  no report); 3 = stopped at `--max-memory` (no report).
- **patch input:** the load order options of `conflict` (not `--candidate`, `--accept-file`, `--ini`, `--language`,
  `--no-assets`, or `--no-priorities`; `--extra-data` takes a folder, and an archive is refused), plus `--only` (plugin file names),
  `--pick` lines, since 0.41.0 `--choices <file>` (given once), and `--include-official`. **patch output:** in
  `--out` (default `sf-mod-check-patch`): the patch plugin (light, loads last; `--name`, default
  `ConflictPatch.esm`), `patch-report.md`, `Plugins-with-patch.txt` (the load order with the patch line at the end)
  and `patch-sources.json` (see below); when the load order already holds a plugin of the patch's name, also
  `Plugins-without-patch.txt` (the order it was built from). `patch-sources.json` (0.15.0) records what the patch was built from, in schema 1, with `schema`, `tool`,
  `made`, `patch` {`name`, `size`, `sha256`}, `loadOrder.plugins` (file names only, without the patch), `masters`
  [{`name`, `position`, `size`, `modified` (UTC), `sha256`}] and `records` [{`formKey`, `type`, `editorId`, `editors`
  [{`plugin`, `hash`}]}]; `hash` is 16 hex digits of the editor's copy of the record, or null when it couldn't be
  read; a plugin saved again without changes keeps its hashes; `type` is the record type's class
  name, such as `MiscItem`. A `patch-tmp-` folder in `--out` is the run's work folder; one left by a stopped run is
  removed by the next run that gets as far as writing (0.37.0).
  Since 0.41.0 it also has `patch-decisions.json` (schema 1: `tool`, `made`, `patch`, `includeOfficial`, `masters`,
  `counts`, `choicesFile`, `choicesNotUsed`, `records` with `fields` (each with `decision`: `forwarded`, `merged`,
  `winner-kept`, `picked`, `today` or `taken-along`, `why`, `patchValue` and `values` with `choicesLine`), `leftAlone`,
  `notBuilt`, `notCompared`, `loadOrderProblems`, `notes`), written whenever `patch-report.md` is. A plugin of the
  patch's name in `--out` that isn't an older patch is never replaced or deleted: `RESULT: CANNOT BUILD (the plugin
  <name> in the --out folder isn't a patch made by sf-mod-check)` or `... can't be read)`, exit 2. A record left alone
  adds `, 1 record left alone` or `, <n> records left alone` to the RESULT line and leaves the exit code as it was. With nothing to patch, no plugin is written and an
  older patch there is removed, with its `Plugins-with-patch.txt` and `patch-sources.json`. On stdout: `ERROR [patch]`
  lines for read-back differences, then always one last line `RESULT: OK, patch <path>: <n> records, <n> fields
  forwarded, <n> picks used, <n> shared lists merged, <n> choices kept the winner's value, <n> records not built, <n> masters (report: <path>;
  <s> s)` (0.36.0: `<n> records not built (<n> because a partial form holds only part of a field)` when that is why; the
  report's "Not built" row names the plugin and the missing parts, or the plugin whose copy of the record or its parent
  Mutagen can't read (0.36.1: with the fields when only some of that copy can't be read), or a link that can't be
  renumbered for the patch (`it has a link in a field that can't be renumbered: <field>, <plugin> (<reason>)`, or `it has links
  that can't be renumbered: <plugin>'s copy, written with the patch's masters, doesn't read back with the same links`; until
  0.38.0 without the parentheses, and also when two plugins had the same number there or the field was merged; a patch made
  before 0.38.1 can hold wrong links, so tell the user to build it again), or a field that can't be written
  (`field <field> from <plugin> can't be written`; 0.36.1; since 0.37.1 also `field XTV2` for a traversal list with an
  entry that starts with 16 zero bytes, which Mutagen reads only in part), or a value that differs in two of the plugins where Mutagen
  sees no difference (`XTV2 traversal flags: <plugin> and <plugin> have different values, and patch can't tell which one to
  keep`, or `XLLD light layer: ...`; 0.37.0). Those last three also get a line `NOT KEPT: <type> <EditorID>
  [<FormKey>]: <reason>` on stdout, and the RESULT line then starts with `RESULT: INCOMPLETE, patch <path>: ...` or, when
  no record is left, `RESULT: INCOMPLETE, no patch written: ...`; a `--pick` on such a record
  gets a WARNING that names the plugin instead; a run that leaves out
  records to do by hand still writes the patch with the rest and starts with `RESULT: OK`, but since 0.36.1 it says
  `<n> records not built, <n> to do by hand` (`1 record not built` for one) and ends with exit code 2; the navmesh info map and a change lost to a
  BlueprintShips file are not built either, but don't count as to do by hand; the report has each record's name; since 0.36.1 `, <n> plugins not fully compared` (or
  `1 plugin`) follows when a plugin couldn't be opened, lacks a master, or has a copy Mutagen can't read of a record
  another plugin may change too: exit code 2 as well, and the report's "Not fully compared" list has one line per
  plugin and reason), or `RESULT: OK, nothing to patch: ...`, `RESULT: FAILED, <n> read-back difference(s), no patch written; the old patch <path>
  is unchanged (<s> s)` (0.37.1; the part from `;` only when there is an old patch; no report is written), `RESULT: CANNOT BUILD (...)` or `RESULT: STOPPED (...)`. Since 0.38.1 `, <n> load-order problems` (or `1 load-order problem`) comes before
  ` (report:` when there are any, with a "Load-order problems" list in the report, and a load order whose mods aren't in the
  folders searched gives `RESULT: CANNOT BUILD (none of the load order's <n> mods was read)`. Exit codes: 0 = written (or nothing to patch); 1 =
  the read-back found a difference, so no patch was written (0.37.0 and older wrote it: don't use it); 2 = `RESULT: OK` or `RESULT: INCOMPLETE` with `<n> to do by hand` or `not fully compared` (0.36.1:
  the patch is written and can be used, or there was nothing else to patch), or `RESULT: CANNOT BUILD` (couldn't run);
  3 = stopped at `--max-memory`.
- **patch check input** (0.15.0): `sf-mod-check patch check <patch.esm>` with `--manifest <patch-sources.json>`
  (default: the one beside the patch), `--plugins`, `--data` and `--extra-data` (the load order now, as for `patch`),
  `--json <file>`, `--quiet`, `--verbose`, `--log <file>`. Read only. **patch check output:** on stdout, PROBLEM
  lines, then REVIEW, then NOTE, each `LEVEL [rule] text`:
  PROBLEM `[removed]` (a master isn't in Data, isn't active or can't be loaded);
  REVIEW `[moved]` (a master is listed after the patch, or a plugin of the build now loads after it and changes a
  patched record; BlueprintShips files excepted);
  REVIEW `[updated]` (a master's size or SHA-256 changed and its copy of a patched record hashes differently from
  `patch-sources.json`, or it now holds a patched record it didn't; NOTE `[updated]` when none of those records changed);
  REVIEW `[new-editor]` (an active plugin that isn't a master now changes a patched record);
  REVIEW `[duplicate]` (another spelling of the patch, differing in spaces or case, is active too);
  REVIEW `[old-version]` (0.36.1: the patch was made before 0.36.1, which can write links to the wrong mod's record);
  REVIEW `[patch-changed]` (the loaded patch file isn't the manifest's build);
  NOTE `[patch-off]` (the patch isn't active; nothing else is checked).
  Then `RESULT: UP TO DATE`, `RESULT: NOT CHECKED (...)` (the patch isn't active), `RESULT: REBUILD (n reasons)` (n = PROBLEM and REVIEW lines) or
  `RESULT: CANNOT CHECK (...)` (since 0.38.1 also when the patch is active but none of the load order's mods was found). Texts show up to 5 FormKeys. `--json` writes {`patch`, `state` (`up to date`,
  `rebuild`, `not active`, `cannot check`), `result`, `findings` [{`level`, `rule`, `plugin`, `text`, `records`
  (all FormKeys)}], and `why` for `cannot check`}. Exit codes: 0 = up to date; 1 = rebuild or review;
  2 = nothing checked (the patch isn't active; `state` `not active`) or can't check (no or unknown manifest, an unreadable patch or load order, a bad argument). `--help` exits 0.
- **Caches:** `%LOCALAPPDATA%\sfmodcheck\` on Windows, `~/.local/share/sfmodcheck/` on Linux (the folder kept its old
  name; the masters' EditorIDs, the learned list of official scenes, triage's index of the game's archive file
  names, and the game's script sources after `release --ck-sources`; the first three are rebuilt by themselves after a
  game update; `mirror-folders.txt` there notes the mirror folders used). The environment variable
  `SFMODCHECK_CACHE_DIR` moves them. Deleting the folder is safe.
- **Data-folder copy (0.33.0):** set the environment variable `SFMODCHECK_MIRROR` to a folder outside the Data
  folder (there is no command-line option) and every command reads plugins (`.esm`, `.esp`, `.esl` at the top of the
  Data folder) from a copy it brings up to date first, so a mod manager can rename or replace mods while the run works.
  Archives, loose files, INIs and text strings are still read from the Data folder. One subfolder per Data folder
  (a hash of its path, with `source.txt`). Example: `$env:SFMODCHECK_MIRROR = "D:\Modding\DataMirror"; sf-mod-check conflict`.
  stderr (not with `--quiet`) and the log carry one summary line: `mirror <folder>: 2 copied, 1 removed, 159 unchanged
  (source <Data>)`. The first run copies about 3.5 GB (base game and DLC) and prints progress; later runs copy only
  plugins whose size or time changed. A plugin that can't be copied (held open by another program) is tried 3 times
  over about 5 s, then the older copy is read with a warning naming the plugin (always shown, even with `--quiet`),
  or, with no older copy, left out with a warning. A lock file keeps two runs from copying at once: a second run
  waits 10 s, then reads the copy as it is (warning) if every plugin has a copy, else waits up to 15 min. A plugin
  path given inside the Data folder is read from its copy (no copy made: the run stops and says why). `edit` (since
  0.36.1; `RESULT: REFUSED`) and `clean` (since 0.37.0; `RESULT: CANNOT CLEAN`) end with exit 2 and write nothing when
  the plugin's copy is older than the plugin: close the program that has it open and run again when the mod manager has
  finished. Given a folder or a load order, `clean` refuses only those plugins and goes on with the others (still exit
  2). `copy`, `localize` and `version-patch` also end with exit 2 and write nothing,
  and so does a `recipe` line that runs one of these commands. The other commands read the older copy with the warning. A value that
  isn't a usable folder path, a folder inside the Data folder or one that holds it, or a folder that can't be created
  or written, stops every command: exit 2, `RESULT: CANNOT CHECK (SFMODCHECK_MIRROR is not a usable folder path)` for
  the first. Not mirrored: with no `--data` and no game in Steam's usual folder, a plugin's own folder that holds
  `Starfield.esm` is used as the Data folder and read live; give `--data` to use the copy. Unset or empty: nothing
  changes. Delete the folder to start over.

## 7. Limits

1. It never changes, moves or deletes a plugin, the load order or anything in the game folder. (`kept-files`, 0.40.0,
   deletes only folders that sf-mod-check made, its plugin copies among them, and only with `--remove` and `--yes`. A cache or temporary folder goes whole,
   and a plugin copy goes with a plugin that the user saved in it.
   `--remove all --yes` also deletes its list `mirror-folders.txt` when no copy is left, and then the caches folder if it is empty.) (`edit`, 0.25.0, writes a
   checked **new** copy to the `--out` path you give; it never overwrites a file and never touches its input, and
   neither do `copy` and `clean`. `localize` writes only into a new or empty folder outside the game's Data folder. `recipe` writes only into a new folder that it makes, except `recipe --add` and `--remove`, which change the recipe
   file you name. `check --fix-plan` writes one new file, and `new`, 0.43.0, and `version-patch`, 0.44.0, each write one new plugin.) It writes only its
   caches, the `--log` file, (conflict) the `--out` report folder, (patch) its `--out` folder, which may not be the
   Data folder, (triage) its three report files, and (release, triage, and since 0.26.0 find, conflict, lines, scenes, overrides and
   summary given an archive, and since 0.43.0 skips given one) a temp folder holding the unpacked archive, which it removes at the end. Other commands, such as `edit`, `copy`, `version-patch` and `find --needs`, use a temp folder too (PRIVACY.md). It never changes the zip. Installing a patch is the user's job, with their mod manager.
2. It makes no network connections and uploads nothing. With `--dmmdeps` or `--papyrus` it starts that program, and
   only the exact builds named in the README (checked by SHA-256). With `--manalyze` it starts that program with
   offline plugins only. `triage` never loads or runs a mod's DLLs, EXEs or scripts: it reads their bytes; the
   signature check asks Windows with no revocation lookup and no download.
3. `check` checks one plugin against its masters; `conflict` compares plugin records across a load order. The
   `assets` check in both looks up the names of attached scripts, models, materials, textures, the `.mesh` geometry
   files a mod's own `.nif` files name (since 0.15.0; `release` rule `mesh-missing`) and the sounds of a mod's own
   sound banks in loose files and BA2 archives. It reads only names from a mod's own `.nif`, `.mat` and `.bnk` files,
   never geometry, texture or sound data, and it doesn't check face data or voice files.
   Since 0.23.0 the assets check also looks up the Wwise sound events that a plugin's records name (rule
   `sound-event-missing` in `release`, a WARNING; also in `check` and `conflict`): a record names an event by its GUID,
   and the GUID must be in the manifest (`sound\soundbanks\<id>.json`) of a loaded sound bank whose `.bnk` holds the
   event, else the sound is silent. A GUID the overridden record or any master's record names is not reported; an
   official plugin's own are counted in the log only. `release` adds `sound-bank-manifest-missing` (WARNING: a bank
   of the mod's own with no `.json` beside it; a bank replacing a game's or master's bank whose manifest still
   loads is not reported), `sound-bank-name` (NOTE: a bank not named by the FNV-1 Wwise ID of
   the plugin's lower-case base name) and `music-track-silent` (NOTE: a single track with no start event). The
   fix for a miss is to ship the bank's `.json` beside the `.bnk`, or make the mod that owns the sound a master.
   Since 0.18.0 `release` checks voice files (rule `voice-missing`, a WARNING): each dialogue line a plugin adds, other
   than player lines, needs `sound\voice\<plugin>\<voice type>\<number>.wem` (`<number>`: the response's number in
   8 hex digits with the top byte set to `00`, since the game uses only its low 24 bits) in the plugin's own voice archives or
   loose files, for each voice type its speaker conditions name, or in any voice-type folder when they name none.
   A plugin whose masters aren't all installed isn't voice-checked (one NOTE says so). A GetIsID speaker with no
   voice type of its own (a template voice) isn't checked either; one NOTE names the lines. Voice that only an Xbox or
   PlayStation archive holds is missing on PC; the WARNING names that archive (0.36.1). A console voice archive is
   checked with the other archives of its own platform.
   `release` also looks for each new or changed NPC face's baked files (rule `face-missing`, a NOTE when none of
   the five is there, and since 0.15.0 a NOTE that the face is stale when an override changes it but every face
   file found is the master's), archives named so that the game never loads them (rule `archive-name`; since
   0.15.1 also a WARNING for a plugin's archive whose part is none of `Main`, `Textures` (each optionally numbered
   `01` to `99`) or a language's voice archive such as `Voices_en`, or whose number comes after a gap, since the game loads it only through an INI archive list), and file
   names with non-ASCII characters or loose paths over 200 characters (rule `file-name`, a WARNING; since 0.15.0
   `triage` reports the same file names as LOOKs in its Files section).
4. A patch `conflict` suggests or `patch` builds holds other authors' data: it is for the player's own game, never
   for publishing. `patch` doesn't build scenes or dialogue branches (the report lists them). Since
   0.19.0 it builds dialogue topics and lines (each inside its topic and quest, a parent brought in only for them going
   in as the game uses it today) and merges a quest's stages and objectives by Index, its aliases by alias ID and its
   script data by script and property name; condition lists, a line's responses and its script data are one value
   each. A clash the merge can't settle keeps the winner's entry with a Choice row, and an objective target or fragment
   alias left naming an alias the merged quest lacks gets a Notes line. Since 0.13.0 it builds cells and worldspaces themselves (without their other records or RNAM/OFST/CLSZ),
   and placed objects and navmeshes, each inside its cell; a cell or worldspace brought in only as a parent goes in
   as the game uses it today, with no field changed. A navmesh's mesh (geometry, NNAM, pre-cut entries) comes whole
   from one plugin; when two plugins each changed a different part of it, today's mesh is kept and the report says so.
   Mod Organizer 2 keeps mods out of the Data folder: for `conflict`, `patch` and `find`, pass `--mo2 <the MO2
   instance folder>` (and `--profile <name>` if it isn't the selected one) instead of `--plugins`. Without it, each
   MO2 mod is a load-order problem ("listed but not found in Data") and is left out. `--mo2` was tested on made-up
   MO2 folders only (0.16.0): check the report's load-order line and problems before trusting a result. `check`,
   `triage` and `patch check` don't take `--mo2`.
5. A missing master stops the link checks (the RESULT line says "links not checked"): install the master or point
   `--data` / `--masters-dir` at it, then run again.
6. `check` isn't meant for Bethesda's own masters (Starfield.esm needs over 30 GB of memory and about 4 minutes).
   `conflict` loads them but only compares the records mods change: about 2 minutes and about 9 GB at its peak for
   148 plugins.
7. Known gaps and limits are in the README ("Known gaps", "Known limits" and "Traps").
8. `triage` is a first pass, not a review: it can't see what a DLL looks up while it runs, what a script does with
   values it computes, or whether a record nothing uses is dead weight. Don't report a "bug" or "malware" to a mod's
   author from a triage report alone. Files behind a link (symlink or junction) in a mod folder or beside a plugin
   are never read; the report lists each one as skipped, with one note in Files that anything inside wasn't
   checked. A missing-script LOOK (Plugins) says how many linked items were skipped, since one may hold the script,
   and so does the Scripts note when it finds no .pex at all: check what the link points to before calling a script
   missing. On Windows, the plugin
   named on the command line is read even when it is a link; on Linux and macOS it isn't. Other reparse points
   (OneDrive placeholders) are read as normal files. An archive with more than 200,000 entries is refused (exit 2).
