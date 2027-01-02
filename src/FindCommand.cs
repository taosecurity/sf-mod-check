// sf-mod-check find (0.16.0): looks up one record in a load order, read only. It prints the plugin that defines the
// record, the plugin that wins it, the other plugins with a copy, its type and name, and the winning copy's main fields.
//   sf-mod-check find <EditorID | FormKey | FormID> [--type <SIG>] [--plugins <Plugins.txt>] [--data <Data folder>]
//                     [--extra-data <folder>] [--json] [--quiet] [--verbose] [--log <file>]
// 0.16.1: a list field's entries print one per line (conditions as "Function(params) op value"), and --plugin <file>
// reads just that plugin and its masters (found in its folder, each --masters-dir, then Data); with no record given,
// it lists every record the plugin holds (at most --max, default 100).
// 0.20.0: --full prints every nested value of the winning copy as a tree (FindTree.cs) instead of the fields block.
// 0.20.0: --versions lists every copy and what each changes against the copy it was built on (FindVersions.cs).
// 0.20.0: --refs lists the records whose winning copy points at the record (FindRefs.cs).
// 0.22.0: --layout lists the winning copy's raw subrecords in file order (FindLayout.cs).
// 0.30.0: --stages lists a quest's stages, log entries and objectives (FindStages.cs).
// 0.36.1: --stage-effects lists what a quest's stage fragments do (StageEffects.cs); --stage-checks lists the records
// whose conditions check its stages (StageUsers.cs); --odds says what a leveled list can give (ListOdds.cs);
// --template-chain and --npc-names follow the templates of an NPC or a ship (TemplateChain.cs); --from looks up every
// record a text file names in one run, and --editorid-match goes with --full (FindBatch.cs).
// 0.31.0: --raw-diff compares a copy byte for byte with the copy it overrides (FindRawDiff.cs); --navmesh reads a
// navmesh's NVNM or a navmesh info map's NVMI entries raw (FindNavmesh.cs).
// 0.38.1: --compare compares two item lists, two --field lists or a plugin's copy of a list entry by entry (ListCompare.cs).
// Exit 0 = found, 1 = not found, 2 = could not run. The text output ends with one RESULT line; --json prints one object.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using SfModCheck.Conflict;

namespace SfModCheck;

public static class FindCommand
{
    public const string Usage =
        "usage: sf-mod-check find <EditorID | FormKey | FormID> [--type <SIG>] [--plugins <Plugins.txt> | --mo2 <MO2 folder> [--profile <name>]]\n" +
        "                         [--data <Data folder>] [--extra-data <folder or archive>] [--full] [--versions] [--refs [--max <n>]]\n" +
        "                         [--layout] [--raw-diff] [--navmesh] [--stages] [--stage-effects <all | stages>]\n" +
        "                         [--stage-checks <stage | all> [--max <n>]] [--odds <level> [--max <n>]] [--template-chain [--max <n>]]\n" +
        "                         [--npc-names [--max <n>]] [--compare <record | plugin> [--field <list field> | --every-field [--full]] [--max <n>]]\n" +
        "                         [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check find [<record>] --plugin <plugin file or archive> [--masters-dir <folder>]... [--max <n>] [--type <SIG>]\n" +
        "                         [--data <Data folder>] [--full] [--versions] [--refs] [--layout] [--raw-diff] [--navmesh]\n" +
        "                         [--stages] [--stage-effects <all | stages>] [--stage-checks <stage | all>] [--odds <level>]\n" +
        "                         [--template-chain] [--npc-names] [--compare <record | plugin> [--field <list field> | --every-field [--full]]]\n" +
        "                         [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check find --plugin <plugin file or archive> --needs <master> [--masters-dir <folder>]... [--data <Data folder>]\n" +
        "                         [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]\n" +
        LoadOrderInput.VortexUsage +
        "  EditorID  exact, letter case ignored: CityNewAtlantisLocation\n" +
        "  FormKey   <6 hex digits>:<plugin>: 01295A:Starfield.esm\n" +
        "  FormID    8 hex digits as the console shows them: 0001295A (the first digits pick the plugin by load order)\n" +
        "            (an EditorID that is exactly 8 hex digits: put eid: before it, as eid:0001295A)\n" +
        "  --type    keep only records of this four-letter type, for example LCTN, MISC, NPC_\n" +
        "  --plugin  read only this plugin (or the plugins of a .zip, .7z or .rar) and their masters, with no Plugins.txt; with no record given, list every record\n" +
        "            the plugin holds. Masters are looked for in the plugin's own folder, then each --masters-dir, then --data.\n" +
        "            Give the record as an EditorID or FormKey: a console FormID needs the whole load order.\n" +
        "  --masters-dir  another folder that holds the plugin's masters (can be given more than once)\n" +
        "  --max     with --plugin and no record: list at most this many records (default 100; 0 lists them all);\n" +
        "            with --refs, --stage-checks, --template-chain or --npc-names: list at most this many records\n" +
        "            (default 100; 0 lists them all);\n" +
        "            with --odds: print at most this many lines of each part (default 20; 0 prints them all);\n" +
        "            with --compare: print at most this many entries of each part, or with --every-field this many\n" +
        "            differences (without it, all of them);\n" +
        "            with one record, --max 0 also lifts the limits on list entries, lines and the length of values in the\n" +
        "            fields, --full, --versions, --raw-diff and --navmesh, and in a listing those of every record. Some things\n" +
        "            stay short: without --full, bytes and a list inside another value show only their number, such as\n" +
        "            (3 entries); --versions shows a value with parts of its own, such as a condition, only as its type's\n" +
        "            name when it is more than three levels deep in another value;\n" +
        "            --layout lists every subrecord, but its values stay short previews (--full shows values whole);\n" +
        "            --stage-effects always cuts a call inside another call at 300 characters, and --stage-checks the\n" +
        "            text of a dialogue line or message at 90 (each ends in \"...\")\n" +
        "  --full    print every nested value of the winning copy as an indented tree (zeros included) instead of the\n" +
        "            main fields; a field that a partial form leaves out comes from the newest earlier copy that holds\n" +
        "            it, and a partial quest's script property values, which count as not used by the game (README,\n" +
        "            Traps, \"Partial forms\"), are named above it. Packed data (REFL, Reflection, ReflectionDiff, PTCL,\n" +
        "            PCCC, XNSE) prints as the values in it, by name, the empty ones too.\n" +
        "            --json adds it as \"tree\". On a dialogue topic (DIAL) it also lists the topic's lines\n" +
        "            (INFOs): each one's winner and each response's number, text, emotion and face fields (\"infos\").\n" +
        "            A sound GUID (SoundReference, WWED) also prints in the form a Wwise bank manifest uses\n" +
        "            ({XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}), so you can look it up in a sound bank's .json file\n" +
        "  --versions  list every copy of the record in load order and what each copy changes against the copy it was\n" +
        "            built on; --json adds it as \"versions\" (needs a record: not with the --plugin listing)\n" +
        "  --compare <record>  compare the record's list with this one's (EditorID, FormKey or FormID) entry by entry: what\n" +
        "            only one has, what both have with another count, level or chance, and what moved. Both must be form lists,\n" +
        "            containers, leveled lists or outfits, in any mix; for other records name a list with --field. Only the\n" +
        "            lists are compared; --every-field compares the other fields. It replaces the fields block; --json adds \"compare\".\n" +
        "            Exit 2 when something couldn't be compared\n" +
        "  --compare <plugin>  compare the list as it is in this plugin's copy (a file name, such as MyPatch.esm) with the\n" +
        "            winning one, entry by entry; the plugin must be in the load order, or a master of the --plugin one\n" +
        "  --field <list field>  with --compare: compare this list field, such as Keywords, of the two records (of any type)\n" +
        "  --every-field  with --compare: compare every field but the EditorID of the two records, which must be of one type, or\n" +
        "            with a plugin's name every field of its copy and the winning one. Each value that differs is one line, with\n" +
        "            both values; the fields that are the same are named, and with --full shown with their values. What\n" +
        "            couldn't be read is listed as not checked (exit 2), never as the same. A note names the data of a worldspace that\n" +
        "            the Creation Kit makes anew, which isn't compared\n" +
        "  --needs <master>  with --plugin and no record: why the plugin needs this master, given by its file name. It lists the\n" +
        "            records of the master that the plugin overrides and each field that links to one, with its place in the\n" +
        "            file, and apart from those the numbers that may be links (of the first full master only when nothing else\n" +
        "            uses it: small counts look like its records' numbers). With nothing to list, it also tries\n" +
        "            edit --drop-master in memory and says so if that refuses. At most 100 lines of each part (--max changes\n" +
        "            it, 0 lists them all); --json adds \"needs\". Exit 1 when nothing needs the master, 2 when that can't be settled\n" +
        "            or a part of the plugin couldn't be checked\n" +
        "  --refs    list the records whose winning copy points at the record (a reference counts, not its cell);\n" +
        "            --json adds it as \"refs\" (needs a record: not with the --plugin listing). In a whole load order\n" +
        "            this reads every plugin and takes a while; --plugin reads only the plugin and its masters.\n" +
        "  --layout  list the winning copy's subrecords as the file stores them, in order: offset, signature, size and a\n" +
        "            short preview of the value (text, a number, or the first 16 bytes in hex); --json adds it as\n" +
        "            \"layout\". A damaged record lists the subrecords before the bad spot and says what is wrong.\n" +
        "  --raw-diff  compare the winning copy (with the --plugin listing: the plugin's own copy of each record) byte for\n" +
        "            byte with the copy it overrides, the latest earlier copy among its plugin's masters: each subrecord\n" +
        "            that changed (offsets, sizes, the first byte that differs and how many differ), was added or was\n" +
        "            removed, and header flags or form version that differ. Repeated subrecords pair as lines in a text\n" +
        "            diff. Values are never printed; look at them with --layout or --full. The listing ends with a count\n" +
        "            of identical and changed overrides; --json adds \"rawDiff\" (and \"rawDiffSummary\" to a listing).\n" +
        "  --navmesh  read a navmesh (NAVM) or navmesh info map (NAVI) raw, with the winning copy (with the --plugin listing:\n" +
        "            the plugin's own copy): a navmesh's geometry (NVNM) gives its version, parent cell or world and grid, and\n" +
        "            how many vertices, triangles, edge links, door links, cover entries and waypoints it holds; a navmesh info\n" +
        "            map gives its entries (NVMI) counted by the file of their navmesh, with island data, interior or exterior,\n" +
        "            and their traversals and links. Values show only when a subrecord fits the known layout to its last\n" +
        "            byte; otherwise it says where it stops. No coordinates or raw bytes are printed. --json adds \"navmesh\"\n" +
        "            (each NVMI entry, up to 5,000; --max 0 gives them all), and \"navmeshSummary\" to a listing.\n" +
        "  --stages  for a quest (QUST): its stages from the winning copy (when that copy is a partial form,\n" +
        "            each part it lacks from the newest full copy, or partial copy that holds it), each with its flags\n" +
        "            and log entries (text, note and conditions), then its objectives (display text, flags, targets);\n" +
        "            --json adds it as \"stages\". It replaces the fields block. A log entry's stage fragment is read\n" +
        "            from its compiled script (loose files, then the archives): the stages it sets and the objectives it\n" +
        "            shows, completes or fails, when the numbers are constants in the code; any other such call (a number\n" +
        "            from a property included) is listed as one sf-mod-check can't read, and a script that isn't found is\n" +
        "            said plainly. Other objective calls (CompleteAllObjectives and the like) are shown as written. Each\n" +
        "            objective lists the stages that show, complete or fail it. Any other record type is refused (exit\n" +
        "            2).\n" +
        "  --stage-effects <all | stages>  for a quest: what each stage's script fragment does beyond the quest's own\n" +
        "            stages and objectives (quests, scenes, things moved or enabled, globals, items and other calls),\n" +
        "            and one combined list of what a run that skips those stages misses. Give the stages as 10, 10-200\n" +
        "            or 10-200,300. It replaces the fields block; --json adds \"stageEffects\"\n" +
        "  --stage-checks <stage | all>  for a quest: the records whose conditions check that stage (GetStageDone, GetStage),\n" +
        "            each with the place in the record, the condition in words and what the stage does to it. all lists\n" +
        "            every checked stage with its counts. It reads conditions, not scripts, and follows a condition form\n" +
        "            one level. In a whole load order this takes a while. It replaces the fields block; --json adds\n" +
        "            \"stageChecks\"\n" +
        "  --odds <level>  for a leveled list (LVLI, LVLN, LVLB or LVLP): what it can give at this player level, with each\n" +
        "            result's chance, the chance of nothing, the plugin that added each entry, and the entries that can never\n" +
        "            appear. Nested lists are followed. Conditions are taken as true, and the entries that have one are named.\n" +
        "            It replaces the fields block; --json adds \"odds\", with chances from 0 to 1\n" +
        "  --template-chain  for an NPC (NPC_) or a ship (GBFM): the record that supplies each part it takes from a template,\n" +
        "            with the chain to it, and its name. A leveled list on the way counts as every record it can give. For a\n" +
        "            ship it prints the name at each level and the one the record says to use. It replaces the fields\n" +
        "            block; --json adds \"templateChain\"\n" +
        "  --npc-names  the name of every NPC, with the template it comes from: in a plugin (--plugin with no record), or in a\n" +
        "            form list or leveled NPC list (FLST or LVLN, given as the record). It replaces the listing or the\n" +
        "            fields block; --json adds \"npcNames\"\n" +
        "       sf-mod-check find --type <SIG> --where \"<field> <op> [<value>]\" [--where ...] [--editorid-match <regex>]\n" +
        "                         [load-order options as above, or --plugin] [--max <n>] [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "       sf-mod-check find --editorid-match <regex> [--type <SIG>] [load-order options as above, or --plugin] [--max <n>] [...]\n" +
        "       sf-mod-check find --from <file or -> [--type <SIG>] [load-order options as above, or --plugin] [--full] [--json] [...]\n" +
        "  --from    look up every record a text file names (- reads standard input), in one load of the load order: an\n" +
        "            EditorID, FormKey or console FormID per line; a blank line and a # comment are skipped. Each record prints\n" +
        "            as a single find prints it, in the list's order; one named twice prints once. The names that weren't\n" +
        "            found come last, and the exit code is then 1.\n" +
        "  --where   list every record of the --type whose winning copy matches (give no record to look up). <op> is\n" +
        "            =  the value equals (a link: its EditorID, FormKey or console FormID; a number as a number)\n" +
        "            != it doesn't (an empty field counts as not equal)   ~  the value contains the text\n" +
        "            has  the flag is set (Flags has Unique), or a list has the entry (Keywords has MyKeyword)\n" +
        "                 a flag can be given by its number, as find prints one without a name (Flags has 0x40000000)\n" +
        "            exists  the field isn't empty (no value after it; 0, false and no flag set count as empty)\n" +
        "            The field is a name from find's fields block; a dotted path goes one level down per part\n" +
        "            (Factions.Faction = MyFaction), and a list on the way matches when any entry does. Letter case is\n" +
        "            ignored. Several --where are all required. An unknown field is refused with the type's field list.\n" +
        "            A path can go on into packed data by the names --full shows (REFL.Entries.Key ~ glass).\n" +
        "            \"FormKey = 000800:MyMod.esm\" chooses one record by its FormKey; only = and != work with it.\n" +
        "  --editorid-match  keep only records whose EditorID matches this .NET regular expression (letter case ignored);\n" +
        "            without --type it searches every record type. --max limits the list (default 100; 0 lists them all).\n" +
        "            With --full (and no --where, --fields or --tsv) each record prints its whole tree.\n" +
        "            With --plugin, only the records that plugin holds (new or overridden) are listed.\n" +
        "       sf-mod-check find --type <SIG> --fields \"<field>,<field>,...\" [--where ...] [--editorid-match <regex>]\n" +
        "                         [load-order options as above, or --plugin] [--max <n>]\n" +
        "                         [--tsv | --export <new table> | --json] [--quiet] [...]\n" +
        "  --fields  print these fields of the winning copy for every listed record (names and dotted paths as --where\n" +
        "            takes them; can be given more than once). With no --where it lists every record of the --type, in\n" +
        "            one load of the load order. It lists them all unless --max says otherwise. --json adds \"values\":\n" +
        "            a list field as an array of texts, any other field as one text, null when the record has no value.\n" +
        "  --tsv     print the list as a tab-separated table on standard output (FormKey, EditorID, Name, Type, Winner,\n" +
        "            then each --where and --fields field; list entries joined with \"; \"; every value uncut), and the\n" +
        "            heading, notes and RESULT line on standard error, so \"> file.tsv\" keeps only the table. Tabs and\n" +
        "            line breaks in a value are written as \\t and \\n; text starting with = + - or @ that isn't a number\n" +
        "            gets a leading ' so a spreadsheet doesn't run it. Goes with --where, --editorid-match or --fields.\n" +
        "            For a table that `edit` is to read back, use --export: a console can lose letters.\n" +
        "  --export  write that table to this new file instead, in UTF-8 as a spreadsheet reads it, with each text as it is (one that\n" +
        "            starts with = + - or @ and isn't a number gets a leading ', as with --tsv): a cell with\n" +
        "            a tab, a line break or a quote mark stands in quote marks. Use it for a table that `edit` is to read\n" +
        "            back. It never writes over a file.\n" +
        "Exit 0 = found, 1 = not found (with --from: a name wasn't found; with --needs: nothing uses the master), 2 = could not run, a listed record couldn't be read,\n" +
        "or something couldn't be compared or settled.";

    /// <summary>What a list of records (--where, --editorid-match, --fields) doesn't go with: the options that look at one
    /// record or at one plugin's whole listing.</summary>
    static string[] NotWithAList => ["record", "--from", "--full", "--versions", "--refs", "--layout", "--raw-diff", "--navmesh", "--stages", "--stage-effects", "--stage-checks", "--odds", "--template-chain", "--npc-names", "--compare", "--field", "--every-field"];

    /// <summary>What --compare doesn't go with: every other view of one record. (--full goes with it only beside --every-field.)</summary>
    static string[] NotWithCompare => NotWithAList.Except(["record", "--from", "--compare", "--field", "--full"]).ToArray();

    /// <summary>What --npc-names doesn't go with: the other views of a plugin's listing, and the view of one NPC.</summary>
    static string[] NotWithNpcNames => ["--template-chain", "--full", "--layout", "--raw-diff", "--navmesh"];

    /// <summary>What --needs doesn't go with: a record, and every other list and view.</summary>
    static string[] NotWithNeeds => [.. NotWithAList, "--where", "--editorid-match", "--fields", "--tsv", "--type"];

    public static readonly CommandSpec Spec = new("find", "Look up a record, or list the records that match.")
    {
        Help = "Shows which plugin adds a record, which plugins change it, and the winning copy's fields. Give a record to look up, or " +
               "a plugin alone to list every record it holds, or --where, --editorid-match or --fields to list the records that match. It changes nothing.",
        Arguments = [new("record", "The record to look up. A console FormID needs the whole load order, so it doesn't go with --plugin.", Accepts.Record)],
        Options =
        [
            new("--type", "Keep only records of this type.", Accepts.RecordType) { What = "a four-letter record type", Example = "LCTN" },
            new("--from", "Look up every record a text file names, one per line, in one run. - reads standard input.", Accepts.File)
                { What = "a text file with one record per line, or - for standard input", Example = "records.txt",
                  Excludes = ["record", "--where", "--editorid-match", "--fields", "--max", .. NotWithAList.Except(["record", "--from", "--full"])] },
            new("--where", "List every record whose winning copy matches this filter, such as \"Flags has Unique\" or \"Value = 100\". Every filter given must match.", Accepts.Text)
                { What = "a filter such as \"Flags has Unique\"", Repeatable = true, ValueName = "filter", Needs = ["--type"], Excludes = NotWithAList },
            new("--editorid-match", "List every record whose EditorID matches this .NET regular expression. Letter case is ignored.", Accepts.Text)
                { What = "a regular expression", ValueName = "regular expression", Excludes = NotWithAList.Where(o => o != "--full").ToArray() },
            new("--fields", "Print these fields of every listed record. Without a filter it lists every record of the type.", Accepts.Text)
                { What = "field names separated by commas, such as \"Name,Keywords\"", Repeatable = true, Separator = ',', ValueName = "field names", Needs = ["--type"], Excludes = NotWithAList },
            new("--full", "Print every value of the winning copy as a tree. A field that a partial form leaves out comes from the earlier copy. Packed data prints as the values in it. For a dialogue topic it also lists the lines.", Accepts.Switch) { Needs = ["record", "--plugin", "--from", "--editorid-match"] },
            new("--versions", "List every copy of the record and what each one changes.", Accepts.Switch) { Needs = ["record"] },
            new("--compare", "Compare the record's list with this record's, entry by entry. Both must be form lists, containers, leveled lists or outfits, in any mix; for other records name a list with --field. Give the file name of a plugin in the load order instead to compare the list in that plugin's copy with the winning one.", Accepts.Record, Accepts.Text)
                { What = "a record, or a plugin's file name", Example = "MyMod_LootList", Needs = ["record"], Excludes = NotWithCompare },
            new("--field", "With --compare: compare this list field, such as Keywords, entry by entry. The two records can be of any type.", Accepts.Text)
                { What = "a list field", Example = "Keywords", ValueName = "list field", Needs = ["--compare"] },
            new("--every-field", "With --compare: compare every field of the two records, which must be of one type, and print one line for each value that differs. With --full it also prints the values that are the same.", Accepts.Switch)
                { Needs = ["--compare"], Excludes = ["--field"] },
            new("--refs", "List the records that point at this record. Over a whole load order this takes a while.", Accepts.Switch) { Needs = ["record"] },
            new("--layout", "List the winning copy's subrecords as the file stores them.", Accepts.Switch) { Needs = ["record", "--plugin"] },
            new("--raw-diff", "Compare the copy byte for byte with the copy it overrides.", Accepts.Switch) { Needs = ["record", "--plugin"] },
            new("--navmesh", "Read a navmesh or a navmesh info map raw.", Accepts.Switch) { Needs = ["record", "--plugin"] },
            new("--stages", "List a quest's stages, log entries and objectives. Any other record type is refused.", Accepts.Switch) { Needs = ["record"] },
            new("--stage-effects", "For a quest: list what each stage's script fragment does beyond the quest's own stages and objectives, and what a run that skips those stages misses. Give all, or stages such as 10, 10-200 or 10-200,300.", Accepts.Text)
                { What = "all, or the stages", Example = "10-200", Separator = ',', ValueName = "stages", Needs = ["record"] },
            new("--stage-checks", "For a quest: list the records whose conditions check this stage, or give all for every checked stage with its counts. Over a whole load order this takes a while.", Accepts.Text)
                { What = "a stage number, or all", Example = "20", ValueName = "stage", Needs = ["record"] },
            new("--odds", "For a leveled list: what it can give at this player level, with each result's chance, and the entries that can never appear.", Accepts.Integer)
                { What = "a player level", Example = "40", ValueName = "level", Minimum = 1, Needs = ["record"] },
            new("--template-chain", "For an NPC or a ship: show the record that supplies each part it takes from a template, the chain to it, and its name.", Accepts.Switch) { Needs = ["record"] },
            new("--npc-names", "List the name of every NPC in a plugin, or in a form list or leveled NPC list given as the record, with the template it comes from.", Accepts.Switch)
                { Needs = ["record", "--plugin"], Excludes = NotWithNpcNames },
            new("--needs", "With --plugin and no record: list what makes the plugin need this master: the records it overrides, each field that links to one of them, and, apart from those, the numbers that may be links.", Accepts.Text)
                { What = "the master's file name", Example = "Starfield.esm", ValueName = "master's file name", Needs = ["--plugin"], Excludes = NotWithNeeds },
            new("--max", "List at most this many records. 0 lists them all. Without it the limit is 100, and there is none with --fields or --tsv. With --odds it limits the lines of each part, and without it that limit is 20. With --compare it limits the entries of each part, or with --every-field the differences, and without it all are shown. 0 also lifts the limits on list entries, lines and the length of values, for one record too, where no other number goes without one of those options. The help text says what stays short.", Accepts.Integer)
                { What = "a number of records (0 = all)", Example = "20", Minimum = 0, Needs = ["record", "--plugin", "--refs", "--stage-checks", "--odds", "--template-chain", "--npc-names", "--compare", "--needs", "--where", "--editorid-match", "--fields"] },
            ..LoadOrderInput.Options(allowPlugin: true, ArchiveInput.Use.PluginsOnly),
            new("--tsv", "Print the list as a tab-separated table, and everything else on standard error.", Accepts.Switch)
                { Needs = ["--where", "--editorid-match", "--fields"], Excludes = ["--json", "--full", Export] },
            new(Export, "Write the list as a tab-separated table to this new file, which a spreadsheet and edit --import-table read. It never writes over a file.", Accepts.File)
                { What = "a new file", Example = "weapons.tsv", ValueName = "new table", Output = true, Needs = ["--where", "--editorid-match", "--fields"], Excludes = ["--tsv", "--json", "--full"] },
            new("--json", "Print one JSON object.", Accepts.Switch),
            CommonOptions.QuietHeading,
            CommonOptions.Verbose,
            CommonOptions.Log,
        ],
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Json, "stdout") { With = ["--json"], Records = "matches" },
            new(OutputKind.Tsv, "stdout") { With = ["--tsv"] },
            new(OutputKind.Tsv, Export) { With = [Export] },
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "At least one record was found, or with --needs something that uses the master or may use it."),
            new(1, ExitResult.Attention, "No record was found (with --compare: one of the two; with --needs: nothing that uses the master), a name in the --from list wasn't, or with --odds, --template-chain or --npc-names the record is marked deleted, can't be read or isn't one the option can follow."),
            new(2, ExitResult.Failed, "It could not run, a listed record couldn't be read, with --compare something couldn't be compared, or with --needs it couldn't be settled or a part couldn't be checked."),
        ],
    };

    /// <summary>The field lines printed per record at most (the rest are counted on one line).</summary>
    public const int MaxFieldLines = 40;
    /// <summary>The entries printed per list field at most (0.16.1).</summary>
    public const int MaxEntries = 50;
    /// <summary>The characters shown of an entry, and of a nested value's parts.</summary>
    const int MaxEntryText = 300, MaxNestedText = 200;
    /// <summary>The records the whole-plugin listing prints by default (0.16.1; --max changes it).</summary>
    public const int DefaultMax = 100;

    const string Export = "--export";

    enum Kind { EditorId, FormKey, FormId }

    public static int Run(string[] a, string version, string byline)
    {
        bool json = a.Contains("--json");
        string query = "";
        try
        {
            var code = RunLogged(a, version, byline, ref query, out var resultPrinted, out var cantWhy);
            if (code == 2 && !resultPrinted) CannotRun(json, version, query, cantWhy);
            return code;
        }
        catch (Exception e)
        {
            Console.WriteLine(Fatal.ResultLine(e, () => json
                ? CannotRunJson(version, query, e is JsonTooLargeException ? e.Message : $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}")
                : $"RESULT: CANNOT CHECK ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])})"));
            Fatal.AfterResult(() =>
            {
                Console.Error.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log sf-mod-check-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static void CannotRun(bool json, string version, string query, string why) =>
        Console.WriteLine(json ? CannotRunJson(version, query, why) : $"RESULT: CANNOT CHECK ({why})");

    static string CannotRunJson(string version, string query, string why) => new JsonObject
    {
        ["tool"] = "sf-mod-check find", ["version"] = version, ["query"] = query, ["result"] = "cannot run", ["error"] = why,
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    internal static readonly Regex ConsoleId = new(@"^(0[xX])?[0-9A-Fa-f]{8}\z", RegexOptions.CultureInvariant);
    /// <summary>0.25.0: a quoted ("00005788") or prefixed (eid:00005788) name is always an EditorID, even when it is exactly
    /// 8 hex digits, which would otherwise read as a console FormID. Returns the EditorID, or null for any other form.</summary>
    internal static string? ForcedEditorId(string q)
    {
        q = q.Trim();
        string? e = null;
        if (q.Length >= 2 && (q[0] == '"' && q[^1] == '"' || q[0] == '\'' && q[^1] == '\'')) e = q[1..^1];
        else if (q.StartsWith("eid:", StringComparison.OrdinalIgnoreCase)) e = q[4..];
        else if (q.StartsWith("editorid:", StringComparison.OrdinalIgnoreCase)) e = q[9..];
        e = e?.Trim();
        return string.IsNullOrEmpty(e) ? null : e;
    }

    /// <summary>The EditorID form (quotes, eid: or editorid:) with nothing inside it (code review 0.25.0 round 4).</summary>
    internal static bool EmptyForcedEditorId(string q)
    {
        q = q.Trim();
        return ForcedEditorId(q) == null && (q.StartsWith("eid:", StringComparison.OrdinalIgnoreCase) || q.StartsWith("editorid:", StringComparison.OrdinalIgnoreCase)
               || q.Length >= 2 && (q[0] == '"' && q[^1] == '"' || q[0] == '\'' && q[^1] == '\''));
    }

    internal const string EmptyEditorIdText = "names no EditorID: the EditorID after it is empty. Give the EditorID (for example eid:MyMod_Guard), a FormKey or a console FormID.";

    internal static readonly Regex Signature = new(@"^[A-Z0-9_]{4}\z", RegexOptions.CultureInvariant);

    /// <summary>Every four-letter record type Mutagen knows for Starfield (for checking --type).</summary>
    internal static readonly Lazy<HashSet<string>> KnownSigs = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in typeof(IStarfieldModGetter).Assembly.GetTypes())
            if (t.IsInterface && typeof(IMajorRecordGetter).IsAssignableFrom(t) && Checker.SigsOf(t) is { } s) set.UnionWith(s);
        return set;
    });

    static int RunLogged(string[] a, string version, string byline, ref string query, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "bad arguments; see the message above";
        string? q = null, type = null, logFile = null;
        bool everyField = false;   // 0.43.0: --every-field, every field of the two records --compare names (FindPair.cs)
        bool quiet = false, verbose = false, json = false, full = false, versions = false, refs = false, layout = false, stages = false, rawDiff = false, navmesh = false;
        int? max = null;
        var wheres = new List<string>();   // 0.27.0: --where, --editorid-match (FindWhere.cs)
        string? eidMatch = null;
        var fieldArgs = new List<string>();   // 0.31.0: --fields, --tsv (FindWhere.cs)
        bool tsv = false;
        string? exportFile = null;   // 0.43.0
        string? from = null;   // 0.36.1: --from (FindBatch.cs)
        bool effects = false;   // 0.36.1: --stage-effects (StageEffects.cs); no ranges is all
        List<(int From, int To)>? effectRanges = null;
        bool checks = false;   // 0.36.1: --stage-checks (StageUsers.cs); no stage is all
        int? checkStage = null;
        int? odds = null;   // 0.36.1: --odds, the player level (ListOdds.cs)
        bool chain = false, npcNames = false;   // 0.36.1: --template-chain, --npc-names (TemplateChain.cs)
        string? compare = null;   // 0.38.1: --compare, a record or a plugin's file name (ListCompare.cs)
        string? needs = null;   // 0.43.0: --needs, one of the plugin's masters (MasterNeeds.cs)
        string? field = null;   // 0.38.1: --field, the list --compare compares
        using var input = new LoadOrderInput(allowPlugin: true, ArchiveInput.Use.PluginsOnly, "find");
        var reader = new OptionReader(Spec);
        input.Register(reader);
        reader.Value("--max", v =>
        {
            if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return new($"--max needs a whole number of records, 0 or more (0 lists them all), not \"{SafeText.OneLine(v)}\".", "--max needs a whole number");
            max = n;
            return null;
        });
        reader.Value("--type", v => { type = v.ToUpperInvariant(); });
        reader.Value("--from", v => { from = v; return null; }, () => from == null ? null : new("--from can be given once: put every record in one list.", "--from given twice"));
        reader.Value("--where", wheres.Add);
        reader.Value("--editorid-match", v => { eidMatch = v; });
        reader.Value("--fields", fieldArgs.Add);
        reader.Switch("--tsv", () => tsv = true);
        reader.Value(Export, v => { exportFile = v; });
        reader.Switch("--full", () => full = true);
        reader.Switch("--versions", () => versions = true);
        reader.Value("--compare", v => { compare = v; });
        reader.Value("--field", v => { field = v.Trim(); });
        reader.Switch("--every-field", () => everyField = true);
        reader.Value("--needs", v => { needs = v.Trim(); });
        reader.Switch("--refs", () => refs = true);
        reader.Switch("--layout", () => layout = true);
        reader.Switch("--raw-diff", () => rawDiff = true);
        reader.Switch("--navmesh", () => navmesh = true);
        reader.Switch("--stages", () => stages = true);
        reader.Switch("--template-chain", () => chain = true);
        reader.Switch("--npc-names", () => npcNames = true);
        reader.Value("--stage-effects", v =>
        {
            effects = true;
            effectRanges = null;
            if (v.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return null;
            effectRanges = StageEffects.ParseStages(v, out var why);
            return why == null ? null : new($"--stage-effects: {why}, or all.", "--stage-effects needs all, or stages");
        });
        reader.Value("--stage-checks", v =>
        {
            checks = true;
            checkStage = null;
            if (v.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return null;
            if (!ushort.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return new($"--stage-checks needs one stage number, such as 20, or all, not \"{SafeText.OneLine(v)}\".", "--stage-checks needs a stage number, or all");
            checkStage = n;
            return null;
        });
        reader.Value("--odds", v =>
        {
            if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
                return new($"--odds needs a player level, a whole number of 1 or more, not \"{SafeText.OneLine(v)}\".", "--odds needs a player level");
            odds = n;
            return null;
        });
        reader.Value("--log", v => { logFile = v; });
        reader.Switch("--json", () => json = true);
        reader.Switch("--verbose", () => verbose = true);
        reader.Switch("--quiet", () => quiet = true);
        reader.Argument(v =>
        {
            if (q != null) return new($"find looks up one record per run: got {q} and {v}. Run it once for each record.");
            q = v.Trim();
            return null;
        });
        if (reader.Read(a, out var help) is { } problem)
        {
            problem.Print(Usage);
            cantWhy = problem.Why ?? cantWhy;
            return 2;
        }
        if (help) { Console.WriteLine(Usage); return 0; }
        var questOption = stages ? "--stages" : effects ? "--stage-effects" : checks ? "--stage-checks" : null;
        // the options that read one kind of record, with the kind's name and types
        var kinds = new List<(string Option, string What, string[] Sigs, string Give)>();
        if (questOption != null) kinds.Add((questOption, "quest", ["QUST"], "QUST"));
        if (odds != null) kinds.Add(("--odds", "leveled list", ["LVLI", "LVLN", "LVLB", "LVLP"], "LVLI, LVLN, LVLB or LVLP"));
        if (chain) kinds.Add(("--template-chain", "character or ship", ["NPC_", "GBFM"], "NPC_ or GBFM"));
        // the first option given that looks at one record (0.36.1: named once, for the lists' refusals)
        var oneRecord = versions ? "--versions" : refs ? "--refs" : layout ? "--layout" : rawDiff ? "--raw-diff" : navmesh ? "--navmesh" : questOption ?? (odds != null ? "--odds" : chain ? "--template-chain" : npcNames ? "--npc-names" : compare != null ? "--compare" : null);
        if (needs != null)
        {
            var with = !string.IsNullOrEmpty(q) ? $"a record ({SafeText.OneLine(q)})" : a.FirstOrDefault(NotWithNeeds.Contains);
            if (with != null || input.Plugin == null)
            {
                Console.Error.WriteLine("--needs lists why one plugin needs one of its masters, so it goes with --plugin \"<plugin file>\"" + (with != null ? $" and not with {with}." : "."));
                cantWhy = with != null ? $"--needs with {(string.IsNullOrEmpty(q) ? with : "a record")}" : "--needs without --plugin";
                return 2;
            }
        }
        if (field != null && compare == null)
        {
            Console.Error.WriteLine("--field names the list that --compare compares: add --compare, or leave --field out. To print fields of many records, use --fields.");
            cantWhy = "--field without --compare";
            return 2;
        }
        if (everyField && (compare == null || field != null))
        {
            Console.Error.WriteLine(compare == null ? "--every-field compares every field of two records: name the second one with --compare. To see every field of one record, use --full."
                : "--every-field compares every field and --field one list: give one of them.");
            cantWhy = compare == null ? "--every-field without --compare" : "--every-field with --field";
            return 2;
        }
        if (compare != null && (full && !everyField || oneRecord != "--compare"))
        {
            var with = full && !everyField ? "--full" : oneRecord;
            Console.Error.WriteLine($"--compare shows two lists side by side, so it doesn't go with {with}: run find once with each."
                + (with == "--full" ? " To compare every field of the two records, add --every-field." : ""));
            cantWhy = $"--compare with {with}";
            return 2;
        }
        if (from != null)
        {
            var with = !string.IsNullOrEmpty(q) ? $"a record ({SafeText.OneLine(q)})" : wheres.Count > 0 ? "--where" : eidMatch != null ? "--editorid-match" : fieldArgs.Count > 0 ? "--fields"
                : max != null ? "--max" : oneRecord;
            if (with != null)
            {
                Console.Error.WriteLine($"--from looks up every record in its list, so it doesn't go with {with}: leave one of them out.");
                cantWhy = $"--from with {(string.IsNullOrEmpty(q) ? with : "a record")}";
                return 2;
            }
            query = $"--from {FindBatch.ListName(from)}";
            input.WholeArchive = true;
        }
        // 0.27.0: --where and --editorid-match list every matching record (FindWhere.cs); all refusals come before any plugin is read
        bool search = wheres.Count > 0 || eidMatch != null || fieldArgs.Count > 0;
        FindWhere.Query? where = null;
        if (exportFile != null)
        {
            if (!search)
            {
                Console.Error.WriteLine($"{Export} writes the records --where, --editorid-match or --fields list, so it goes with one of those: for example --type MISC --fields \"Name,Value\" {Export} misc.tsv.");
                cantWhy = $"{Export} without --where, --editorid-match or --fields";
                return 2;
            }
            if (tsv || json)
            {
                var way = tsv ? "--tsv" : "--json";
                Console.Error.WriteLine($"{Export} and {way} are two ways to give the same list: use one of them.");
                cantWhy = $"{Export} with {way}";
                return 2;
            }
            if ((OutGuard.Problem(exportFile, Export, "a table of records", "weapons.tsv") ?? (logFile != null ? OutGuard.Same(exportFile, Export, logFile, "the --log file", "weapons.tsv") : null)
                ?? (File.Exists(exportFile) ? ($"{Export} {SafeText.OneLine(exportFile)} exists already, and it can hold your changes: give a new file name, or move the old file away first.", $"the {Export} file exists already") : null)) is { } bad)
            {
                Console.Error.WriteLine(bad.Item1);
                cantWhy = bad.Item2;
                return 2;
            }
            tsv = true;
        }
        else if (tsv && json)
        {
            Console.Error.WriteLine("--tsv and --json are two ways to print the same list: give one of them.");
            cantWhy = "--tsv with --json";
            return 2;
        }
        if (tsv && !search)
        {
            Console.Error.WriteLine("--tsv prints the records --where, --editorid-match or --fields list as a table, so it goes with one of those: " +
                                    "for example --type MISC --fields \"Name,Value\" --tsv.");
            cantWhy = "--tsv without --where, --editorid-match or --fields";
            return 2;
        }
        if (search)
        {
            var opt = wheres.Count > 0 ? "--where" : eidMatch != null ? "--editorid-match" : "--fields";
            query = string.Join(" ", wheres.Select(w => $"--where \"{SafeText.OneLine(w)}\"")
                .Concat(eidMatch != null ? [$"--editorid-match {SafeText.OneLine(eidMatch)}"] : [])
                .Concat(fieldArgs.Select(f => $"--fields \"{SafeText.OneLine(f)}\"")));
            if (!string.IsNullOrEmpty(q))
            {
                Console.Error.WriteLine($"{opt} lists every record that matches; leave out the record ({SafeText.OneLine(q)}), or leave out {opt}.");
                cantWhy = $"a record and {opt} together";
                return 2;
            }
            bool fullList = full && wheres.Count == 0 && fieldArgs.Count == 0 && !tsv;   // --editorid-match --full (FindBatch.cs)
            if (full && !fullList) opt = wheres.Count > 0 ? "--where" : fieldArgs.Count > 0 ? "--fields" : exportFile != null ? Export : "--tsv";
            var other = full && !fullList ? "--full" : oneRecord;
            if (other != null)
            {
                Console.Error.WriteLine($"{other} doesn't go with {opt} in this version: list the records first, then look one up with find <EditorID> {other}.");
                cantWhy = $"{other} with {opt}";
                return 2;
            }
            if (wheres.Count > 0 && type == null)
            {
                Console.Error.WriteLine("--where needs --type <SIG>, because the fields depend on the record type: for example --type NPC_ --where \"Flags has Unique\".");
                cantWhy = "--where without --type";
                return 2;
            }
            if (fieldArgs.Count > 0 && type == null)
            {
                Console.Error.WriteLine("--fields needs --type <SIG>, because the fields depend on the record type: for example --type MISC --fields \"Name,Value\".");
                cantWhy = "--fields without --type";
                return 2;
            }
            if (type != null && (!Signature.IsMatch(type) || !KnownSigs.Value.Contains(type)))
            {
                Console.Error.WriteLine($"--type needs a Starfield record type of four letters, digits or underscores, such as LCTN, MISC, NPC_ or QUST, not \"{type}\".");
                cantWhy = $"unknown record type {type}";
                return 2;
            }
            var filters = new List<FindWhere.Filter>();
            foreach (var w in wheres)
            {
                if (FindWhere.Parse(w, out var pwhy) is not { } f)
                {
                    Console.Error.WriteLine($"{pwhy}; got \"{SafeText.OneLine(w)}\".");
                    cantWhy = "a --where filter can't be read";
                    return 2;
                }
                filters.Add(f);
            }
            if (filters.Count > 0 && FindWhere.Check(type!, filters) is { } cwhy)
            {
                Console.Error.WriteLine(cwhy);
                cantWhy = $"a --where filter doesn't fit the {type} fields";
                return 2;
            }
            var exportFields = new List<FindWhere.Filter>();
            if (fieldArgs.Count > 0)
            {
                if (FindWhere.ParseFields(fieldArgs, out var fwhy) is not { } fs)
                {
                    Console.Error.WriteLine($"{fwhy}.");
                    cantWhy = "a --fields name can't be read";
                    return 2;
                }
                if (FindWhere.Check(type!, fs, "--fields") is { } fcwhy)
                {
                    Console.Error.WriteLine(fcwhy);
                    cantWhy = $"a --fields name doesn't fit the {type} fields";
                    return 2;
                }
                exportFields = fs;
            }
            Regex? re = null;
            if (eidMatch != null)
            {
                try { re = new Regex(eidMatch, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
                catch (ArgumentException e)
                {
                    Console.Error.WriteLine($"--editorid-match needs a .NET regular expression: {SafeText.OneLine(e.Message.Split('\n')[0])}");
                    cantWhy = "--editorid-match isn't a regular expression";
                    return 2;
                }
            }
            // an export (--fields or --tsv) lists every record unless --max says otherwise
            where = new FindWhere.Query(type, filters, re, eidMatch, max ?? (exportFields.Count > 0 || tsv ? 0 : DefaultMax), json, quiet, input.Plugin != null)
                { Fields = exportFields, Tsv = tsv, Cut = new(max == 0) };
            input.WholeArchive = true;   // --where with an archive lists what any of its plugins holds, not only the last
        }
        bool listing = !search && from == null && string.IsNullOrEmpty(q) && input.Plugin != null;
        if (listing) input.WholeArchive = true;   // 0.29.0: the listing covers every plugin of an archive too
        if (string.IsNullOrEmpty(q) && !listing && !search && from == null)
        {
            Console.Error.WriteLine("find needs the record to look up: an EditorID, a FormKey (01295A:Starfield.esm) or a console FormID (0001295A). " +
                                    "To list every record in one plugin, give --plugin \"<plugin file>\" instead.");
            Console.Error.WriteLine(Usage);
            cantWhy = "no record given";
            return 2;
        }
        if (versions && listing)
        {
            // 0.20.0: --versions looks at one record; the listing would need it per listed record
            Console.Error.WriteLine("--versions looks at one record: give its EditorID or FormKey with --plugin \"<plugin file>\", or leave out --plugin.");
            cantWhy = "--versions needs a record to look up";
            return 2;
        }
        if (refs && listing)
        {
            // 0.20.0: --refs scans for one record; per listed record it would be one scan each
            Console.Error.WriteLine("--refs looks at one record: give its EditorID or FormKey with --plugin \"<plugin file>\", or leave out --plugin.");
            cantWhy = "--refs needs a record to look up";
            return 2;
        }
        if (compare != null && listing)
        {
            Console.Error.WriteLine("--compare looks at one record: give its EditorID or FormKey with --plugin \"<plugin file>\", or leave out --plugin.");
            cantWhy = "--compare needs a record to look up";
            return 2;
        }
        if (npcNames)
        {
            var with = chain ? "--template-chain" : full ? "--full" : layout ? "--layout" : rawDiff ? "--raw-diff" : navmesh ? "--navmesh" : null;
            if (with != null)
            {
                Console.Error.WriteLine($"--npc-names lists names only, so it doesn't go with {with}: run find once with each.");
                cantWhy = $"--npc-names with {with}";
                return 2;
            }
            kinds.Add(listing ? ("--npc-names", "plugin's NPCs", ["NPC_"], "NPC_") : ("--npc-names", "form list or leveled NPC list", ["FLST", "LVLN"], "FLST or LVLN"));
        }
        foreach (var (option, what, sigs, give) in kinds)
        {
            if (listing && option != "--npc-names")
            {
                // 0.30.0: --stages looks at one quest, and so do --stage-effects and --stage-checks; --odds looks at one list
                Console.Error.WriteLine($"{option} looks at one {what}: give its EditorID or FormKey with --plugin \"<plugin file>\", or leave out --plugin.");
                cantWhy = $"{option} needs a {what} to look up";
                return 2;
            }
            if (type != null && !sigs.Contains(type))
            {
                Console.Error.WriteLine($"{option} reads a {what} ({give}), so it doesn't go with --type {SafeText.OneLine(type)}: leave out --type, or give --type {give}.");
                cantWhy = $"{option} with --type {SafeText.OneLine(type)}";
                return 2;
            }
        }
        if (max is > 0 && !listing && !refs && !checks && odds == null && !chain && !npcNames && compare == null && !search)
        {
            Console.Error.WriteLine("--max limits the whole-plugin listing (--plugin \"<plugin file>\" and no record to look up) " +
                                    "or the referring records --refs lists, or the records --stage-checks lists, or the lines --odds prints, or the records --template-chain and --npc-names print, or the entries --compare prints, so it goes with one of those. For one record, --max 0 lifts the limits on its lists and values.");
            cantWhy = "--max above 0 without a plugin listing, --refs, --stage-checks, --odds, --template-chain, --npc-names or --compare";
            return 2;
        }
        q ??= "";
        if (!listing && EmptyForcedEditorId(q))
        {
            Console.Error.WriteLine($"{SafeText.OneLine(q)} {EmptyEditorIdText}");
            cantWhy = "an empty EditorID";
            return 2;
        }
        var asked = q;
        q = ForcedEditorId(q) ?? q;
        if (!search && from == null) query = listing ? $"--plugin {Path.GetFileName(input.Plugin)}" : q;
        if (type != null && (!Signature.IsMatch(type) || !KnownSigs.Value.Contains(type)))
        {
            Console.Error.WriteLine($"--type needs a Starfield record type of four letters, digits or underscores, such as LCTN, MISC, NPC_ or QUST, not \"{type}\".");
            cantWhy = $"unknown record type {type}";
            return 2;
        }
        if (!quiet && !json) Console.Error.WriteLine(byline);
        if (verbose) Log.ToStderr();
        if (logFile != null && Log.ToFile(logFile, from is null or "-" ? [] : [(from, "the --from list")]) is { } logError) { Console.Error.WriteLine(logError); cantWhy = Log.FailWhy; return 2; }
        Log.Write($"sf-mod-check {version} find on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        RecordName? name = null, otherName = null;   // the record to look up, and the one --compare names
        if (q.Length > 0 && (name = ReadName(asked, input.Plugin != null, out cantWhy)) == null) return 2;
        // --compare takes a plugin's file name too: its copy of the list against the winning one
        var isPlugin = compare != null && Path.GetExtension(compare.Trim()).ToLowerInvariant() is ".esm" or ".esp" or ".esl";
        if (isPlugin && compare!.IndexOfAny(['/', '\\']) >= 0)
        {
            var file = SafeText.OneLine(compare.Trim()[(compare.Trim().LastIndexOfAny(['/', '\\']) + 1)..]);
            Console.Error.WriteLine($"--compare takes the file name of a plugin in the load order, not a path: give --compare {file}. For a plugin that isn't in the load order, add --plugin with its path.");
            cantWhy = "a path after --compare";
            return 2;
        }
        var copyIn = isPlugin && !compare!.Contains(':') ? compare.Trim() : null;
        if ((copyIn == null ? compare : null) is { } second && (otherName = ReadName(second, input.Plugin != null, out cantWhy)) == null) return 2;
        List<BatchEntry>? entries = null;
        if (from != null && (entries = FindBatch.Load(from, Console.OpenStandardInput, input.Plugin != null, out var listProblem, out var listWhy)) == null)
        {
            Console.Error.WriteLine(listProblem);
            cantWhy = listWhy;
            return 2;
        }
        if (!input.Resolve(out var why)) { cantWhy = why; return 2; }
        if (input.PluginNotSettled(out var open)) { cantWhy = open; return 2; }

        var sw = Stopwatch.StartNew();
        LoadOrderSetup lo;
        try { lo = input.Build(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            cantWhy = $"the load order can't be read: {e.GetType().Name}";
            Console.Error.WriteLine($"can't read the load order: {e.Message} Check that this account can read that file or folder, close any program that has a plugin open (such as the Creation Kit), and try again.");
            Log.Write($"stopped: reading the load order: {e}");
            return 2;
        }
        try
        {
            Log.Write($"loaded {lo.Plugins.Count} plugins, {lo.ProblemCounts}");
            lo.LogProblems();
            if (!quiet && !json) Console.Error.WriteLine($"Loaded {lo.Plugins.Count} plugins ({lo.ProblemCounts}) in {sw.Elapsed.TotalSeconds:F0} s");
            if (input.Plugin != null && Unloaded(lo, input.Plugin) is { } unloadedWhy) { cantWhy = unloadedWhy; return 2; }
            var pluginFile = input.Plugin != null ? Path.GetFileName(input.Plugin) : null;
            if (entries != null)
                return RunBatch(new(lo, type) { Entries = entries, ListName = FindBatch.ListName(from!) }, full, new(false, CutShort.AloneShows), pluginFile, json, quiet, version, sw, out resultPrinted);
            if (where != null)
            {
                // --plugin <archive>: every one of its plugins that loaded (code review 0.27.0 round 4), else the one plugin
                var held = input.Plugin == null ? null
                    : input.ArchivePlugins.Count > 0
                        ? lo.Plugins.Select(p => p.FileName).Where(n => input.ArchivePlugins.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList()
                        : [Path.GetFileName(input.Plugin)];
                if (full)
                    return RunBatch(new(lo, type) { Pattern = where.EditorId, PatternText = where.EditorIdText, Max = where.Max, HeldBy = held }, full, new(max == 0), pluginFile, json, quiet, version, sw, out resultPrinted);
                return FindWhere.Run(lo, where with { PluginNames = held ?? where.PluginNames, Export = exportFile }, version, sw, out resultPrinted, out cantWhy);
            }
            if (listing)
            {
                var listTargets = input.ArchivePlugins.Count > 0
                    ? lo.Plugins.Where(p => input.ArchivePlugins.Contains(p.FileName, StringComparer.OrdinalIgnoreCase)).ToList()
                    : lo.Plugins.Where(p => p.FileName.Equals(Path.GetFileName(input.Plugin!), StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
                if (needs != null) return ListNeeds(lo, listTargets, needs, max ?? DefaultMax, json, quiet, version, sw, out resultPrinted, out cantWhy);
                if (npcNames) return ListNpcNames(lo, listTargets, type, max ?? DefaultMax, json, quiet, version, sw, out resultPrinted, out cantWhy);
                return ListPlugin(lo, listTargets, type, max ?? DefaultMax, json, quiet, full, layout, rawDiff, navmesh, version, sw, out resultPrinted, out cantWhy);
            }

            var unread = new List<string>();
            var matches = Lookup(name!, type, lo, unread, out var notFoundWhy);
            foreach (var u in unread) Console.Error.WriteLine($"note: {u}");

            var source = lo.OrderSource;
            if (matches.Count == 0)
            {
                resultPrinted = true;
                return NotFound(name!, "", notFoundWhy);
            }
            Match? with = null;
            var otherUnread = new List<string>();   // in the lookup of the record --compare names
            if (compare != null && SeveralRecords(matches, q) is { } several) { cantWhy = several; return 2; }
            if (otherName != null)
            {
                // the record --compare names
                var found = Lookup(otherName, type, lo, otherUnread, out var gone);
                // the two can be lists of two kinds, so --type picks one of several records and doesn't rule out the other kinds
                if (found.Count == 0 && type != null) { otherUnread.Clear(); found = Lookup(otherName, null, lo, otherUnread, out gone); }
                foreach (var u in otherUnread.Except(unread)) Console.Error.WriteLine($"note: {u}");
                if (found.Count == 0)
                {
                    resultPrinted = true;
                    return NotFound(otherName, "--compare: ", gone);
                }
                if (SeveralRecords(found, otherName.Text) is { } others) { cantWhy = others; return 2; }
                with = found[0];
            }

            // option: which option named it, for a second record; else ""
            int NotFound(RecordName n, string option, string? gone)
            {
                var (what, hint) = NotFoundText(n, option != "" ? null : type, gone, lo, input);
                what = option + what;
                if (json) Console.WriteLine(Json(version, q, type, lo.OrderSource, lo.Plugins.Count, [], "not found",
                    option != "" ? $"{what}. {hint}" : gone != null ? $"{char.ToUpperInvariant(gone[0])}{gone[1..]}. {hint}" : hint));
                else
                {
                    Console.WriteLine($"HINT: {hint}");
                    Console.WriteLine($"RESULT: NOT FOUND ({what})");
                }
                Log.Write($"result: not found{(option != "" ? $" ({what})" : "")}, exit code 1, {sw.Elapsed.TotalSeconds:F1} s");
                return 1;
            }

            foreach (var (option, what, sigs, give) in kinds)
            {
                // 0.30.0: --stages, --stage-effects and --stage-checks read quests only, and --odds leveled lists only; a record of another type
                // sharing the EditorID is left out, and a lookup that found none of the kind is refused (exit 2), not answered with an empty view
                var ofKind = matches.Where(m => sigs.Contains(m.Type)).ToList();
                if (ofKind.Count == 0)
                {
                    var types = string.Join(", ", matches.Select(m => m.Type).Distinct());
                    Console.Error.WriteLine($"{SafeText.OneLine(q)} is a {types} record, and {option} reads only a {what} ({give}). " +
                                            $"Leave out {option} (or use --full) to see this record.");
                    cantWhy = $"{option} needs a {what}, and {SafeText.OneLine(q)} is a {types} record";
                    Log.Write($"stopped: {option} on a {types} record");
                    return 2;
                }
                if (ofKind.Count < matches.Count) Log.Write($"{option}: {matches.Count - ofKind.Count} record(s) that aren't a {what} left out");
                matches = ofKind;
            }
            var cut = new CutShort(max == 0);
            FillFields(matches, lo, full && !everyField, input.Plugin != null ? Path.GetFileName(input.Plugin) : null, cut, stages, effects, effectRanges, stages || effects ? FragmentScripts(lo, input) : null);
            if (effectRanges != null && matches.All(m => m.StageEffects!.Stages.Count == 0))
            {
                var none = string.Join(", ", matches[0].StageEffects!.NoSuchStage);
                Console.Error.WriteLine($"{SafeText.OneLine(q)} has no stage {none}, so nothing was read. To see its stages, use --stages.");
                cantWhy = $"{SafeText.OneLine(q)} has no stage {none}";
                return 2;
            }
            if (layout) FillLayout(matches, lo);
            if (everyField) FillPair(matches[0], with, copyIn, input.Plugin != null, lo, unread.Union(otherUnread).ToList());
            else if (compare != null) FillCompare(matches[0], with, copyIn, field, input.Plugin != null, lo, unread.Union(otherUnread).ToList());
            if (rawDiff) FillRawDiff(matches, lo, m => m.Copies.Count - 1);
            if (navmesh) FillNavmesh(matches, lo, m => m.Copies.Count - 1, lookup: true);
            if (versions) FillVersions(matches, lo);
            if (refs)
            {
                // --refs (0.20.0): one scan for every match; past the memory guard the run stops with exit 2
                var refsUnread = new List<string>();
                // 0.36.0: name the records Mutagen can't read in full, since a link in the unread part isn't found
                lo.ReadInFull();
                foreach (var l in lo.NotRead) Console.Error.WriteLine($"note: records not read in full: {l}");
                try
                {
                    var found = RecordRefs.Scan(matches.Select(m => m.Key).ToList(), lo.Plugins, refsUnread,
                        quiet || json ? null : Console.Error.WriteLine);
                    foreach (var m in matches) m.Refs = found[m.Key];
                }
                catch (MemoryLimitException e)
                {
                    foreach (var u in refsUnread) Console.Error.WriteLine($"note: {u}");
                    Log.Write($"stopped: {e.Message}");
                    cantWhy = MemoryStop(input.Plugin != null ? Path.GetFileName(input.Plugin) : null);
                    return 2;
                }
                foreach (var u in refsUnread) Console.Error.WriteLine($"note: {u}");
            }
            if (checks)
            {
                // --stage-checks (0.36.1): one scan for each quest, with the memory guard of --refs
                var ids = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
                try
                {
                    foreach (var m in matches)
                        m.StageChecks = StageUsers.Run(new(m.Key, checkStage, lo.Plugins, l => LinkText(l, ids), quiet || json ? null : Console.Error.WriteLine));
                }
                catch (MemoryLimitException e)
                {
                    Log.Write($"stopped: {e.Message}");
                    cantWhy = MemoryStop(input.Plugin != null ? Path.GetFileName(input.Plugin) : null, stageChecks: true);
                    return 2;
                }
            }
            if (odds is { } level)
            {
                var ids = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
                foreach (var m in matches) m.Odds = ListOdds.Run(new(m.Key, level, lo.Plugins, ids));
            }
            if (chain || npcNames)
            {
                // --template-chain and --npc-names (0.36.1)
                var settings = new TemplateChainSettings(lo.Plugins, quiet || json ? null : Console.Error.WriteLine);
                foreach (var m in matches)
                    if (chain) m.TemplateChain = TemplateChain.Run(settings, m.Key);
                    else m.NpcNames = TemplateChain.NamesOfList(settings, m.Key);
            }
            var view = new View(input.Plugin != null ? Path.GetFileName(input.Plugin) : null,
                lo.Plugins.Select(p => p.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase), max ?? DefaultMax, max ?? ListOdds.DefaultMax, max ?? 0, everyField && full);
            resultPrinted = true;
            // --odds on a list that is deleted or can't be read, and the same for --template-chain and --npc-names
            var code = matches.Any(m => (m.Odds?.Problem ?? m.TemplateChain?.Problem ?? m.NpcNames?.Problem) != null) ? 1 : 0;
            if (matches.Any(m => m.Lists is { Complete: false } || m.Pair is { Complete: false })) code = 2;   // 0.38.1: not compared in full
            if (json) Console.WriteLine(Json(version, q, type, source, lo.Plugins.Count, matches, "found", null, view: view));
            else
            {
                if (!quiet) Console.WriteLine($"sf-mod-check {version} find: {SafeText.OneLine(q)} in {lo.Plugins.Count} plugins ({source})");
                foreach (var m in matches) Print(m, view);
                var copies = matches.Sum(m => m.Copies.Count);
                var pointing = matches.SelectMany(m => m.Refs?.Records ?? []).Select(r => r.FormKey).Distinct().Count();   // a record pointing at two matches is one record
                Console.WriteLine($"RESULT: FOUND {matches.Count} record{(matches.Count == 1 ? "" : "s")}" +
                                  (versions ? $", {copies} cop{(copies == 1 ? "y" : "ies")}" : "") +
                                  string.Concat(matches.Where(m => m.Lists != null).Select(m => $"; {ListCompare.ResultText(m.Lists!)}")) +
                                  string.Concat(matches.Where(m => m.Pair != null).Select(m => $"; {m.Pair!.ResultText}")) +
                                  (refs ? $"; {pointing} record{(pointing == 1 ? "" : "s")} point{(pointing == 1 ? "s" : "")} at {(matches.Count == 1 ? "it" : "them")}" : "") +
                                  (matches.Sum(m => m.StageEffects?.NotRead ?? 0) is > 0 and var notRead ? $", {notRead} fragment{(notRead == 1 ? "" : "s")} not read" : "") +
                                  string.Concat(matches.Where(m => m.StageChecks != null).Select(m => $"; {StageUsers.Summary(m.StageChecks!)}")) +
                                  string.Concat(matches.Where(m => m.Odds != null).Select(m => $"; {SafeText.OneLine(ListOdds.Summary(m.Odds!))}")) +
                                  string.Concat(matches.Where(m => m.TemplateChain != null).Select(m => $"; {TemplateChain.Summary(m.TemplateChain!)}")) +
                                  string.Concat(matches.Where(m => m.NpcNames != null).Select(m => $"; {TemplateChain.Summary(m.NpcNames!)}")) +
                                  $" ({sw.Elapsed.TotalSeconds:F0} s)");
            }
            Log.Write($"result: found {matches.Count}, exit code {code}, {sw.Elapsed.TotalSeconds:F1} s");
            return code;
        }
        finally { foreach (var p in lo.Plugins) p.Mod.Dispose(); }
    }

    /// <summary>--from, and --editorid-match with --full (0.36.1, FindBatch.cs): many records, each filled and printed as a
    /// single find's, one at a time.</summary>
    static int RunBatch(FindBatchSettings s, bool full, CutShort cut, string? pluginMode, bool json, bool quiet, string version, Stopwatch sw, out bool resultPrinted)
    {
        resultPrinted = false;
        var r = FindBatch.Find(s);
        var fill = Filler(s.Lo, full, pluginMode, cut);
        resultPrinted = true;
        if (json) FindBatch.WriteJson(r, Console.Out, version, fill, m => MatchJson(m, null));
        else
        {
            var what = s.ListName != null ? $"the records in {s.ListName}" : $"every {s.Type ?? "record"} with an EditorID matching {SafeText.OneLine(s.PatternText)}";
            if (!quiet) Console.WriteLine($"sf-mod-check {version} find: {what}, in {s.Lo.Plugins.Count} plugins ({SafeText.OneLine(s.Lo.OrderSource)})");
            FindBatch.WriteText(r, Console.Out, fill, m => Print(m), sw);
        }
        Log.Write($"result: {FindBatch.ResultLine(r)}, exit code {r.ExitCode}, {sw.Elapsed.TotalSeconds:F1} s");
        return r.ExitCode;
    }

    /// <summary>Why --refs (or --stage-checks) stopped past its memory limit (0.22.0, D: with --plugin the run already read
    /// only the plugin and its masters, so suggesting --plugin would be no help).</summary>
    internal static string MemoryStop(string? pluginMode, bool stageChecks = false)
    {
        var passed = $"memory passed {RecordRefs.MemoryLimit / 1e9:F1} GB while reading {(stageChecks ? "conditions" : "links")}";
        return pluginMode == null
            ? $"{passed}; --plugin reads only one plugin and its masters"
            : $"{passed} in {SafeText.OneLine(pluginMode)} and its masters, which is already the smallest set {(stageChecks ? "--stage-checks" : "--refs")} reads; " +
              $"close other programs and try again{(stageChecks ? "" : ", or look the links up with sf-mod-check conflict on the plugin")}";
    }

    /// <summary>--stages (0.30.0): finds a quest's fragment scripts: loose files first (as `ba2 find` marks them; the
    /// game does so only when an INI sets bInvalidateOlderFiles=1, the usual loose-file setup), then every general
    /// archive of the load order, last-loaded first (code review 0.30.0: another mod's archive that replaces the script
    /// wins, as in the game, even when it is no master of the quest's plugin). The script index is built only when a
    /// quest has fragments, once per run; if it can't be built, each fragment says why.</summary>
    static Func<string, (PexFile? Pex, string? Problem)> FragmentScripts(LoadOrderSetup lo, LoadOrderInput input)
    {
        AssetIndex? assets = null;
        string? failed = null;
        QuestStages.ScriptSource? src = null;
        return script =>
        {
            if (assets == null && failed == null)
            {
                try
                {
                    assets = AssetIndex.Build(lo.Plugins.Select(x => x.FileName), input.AssetDirs, AssetIndex.DefaultInis(input.DataDir, []), "en");
                    Log.Write($"stages: script index built ({assets.Loaded.Count} archives)");
                }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    failed = $"the script index couldn't be built ({e.GetType().Name})";
                    Log.Write($"stages: {failed}: {SafeText.OneLine(e.Message)}");
                }
            }
            if (assets == null) return (null, failed);
            src ??= new QuestStages.ScriptSource(assets, assets.GeneralArchivesInLoadOrder().Reverse().ToList(), input.CopyDoubt);
            return src.Get(script);
        };
    }

    /// <summary>The winning copies' fields and list entries, links named from the load order. --full also builds the
    /// tree, and for a dialogue topic its lines (0.22.0); pluginMode is the --plugin file or null.</summary>
    static void FillFields(List<Match> matches, LoadOrderSetup lo, bool full, string? pluginMode, CutShort cut, bool stages = false, bool effects = false,
        List<(int From, int To)>? effectRanges = null, Func<string, (PexFile? Pex, string? Problem)>? stageScripts = null)
    {
        var fill = Filler(lo, full, pluginMode, cut, stages, effects, effectRanges, stageScripts);
        foreach (var m in matches) fill(m);
    }

    /// <summary>What FillFields does to one match, with the link names read once for all of them (0.36.1). cut: what may be
    /// cut short; each match counts its own (0.37.1).</summary>
    static Action<Match> Filler(LoadOrderSetup lo, bool full, string? pluginMode, CutShort cut, bool stages = false, bool effects = false,
        List<(int From, int To)>? effectRanges = null, Func<string, (PexFile? Pex, string? Problem)>? stageScripts = null)
    {
        var idCache = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        var packed = new PackedNames(lo.Plugins);
        string Link(IFormLinkGetter link) => link is PackedLink ? packed.Text(link.FormKey) : LinkText(link, idCache);
        var unknown = UnknownComponents(lo.Plugins);
        return m =>
        {
            // 0.38.0: a component Mutagen doesn't know isn't in the fields or the tree, so it is named
            m.NotRead = m.Copies.SelectMany(c => (unknown.GetValueOrDefault(c.Plugin.FileName)?[m.Key] ?? []).Select(u => u.Name).Distinct().Select(n => (Name: n, c.Plugin.FileName)))
                .GroupBy(x => x.Name, x => x.FileName, StringComparer.Ordinal).Select(g => (g.Key, g.ToList())).ToList();
            // 0.32.0 (partial-winner guard): a partial winning copy's left-out fields come from the earlier copies
            var from = new HashSet<int>();
            (m.FieldCut, m.TreeCut) = (cut.Fresh(), cut.Fresh());
            (m.Fields, m.Entries) = FieldsOf(m.Winner.Rec, p => GameValue(m.Copies, p, from), Link, m.FieldCut);
            // 0.44.0: Mutagen has no member for an actor's links to its pack-in, so they have the names of their fields in the file
            List<(string Name, string Text)> packIns = [.. HiddenMembers.PackIns(m.Winner.Rec).Select(l => (l.Field, Link(l.Link)))];
            m.Fields.AddRange(packIns);
            m.FieldsFrom = from.Where(i => i != m.Copies.Count - 1).Order().Select(i => m.Copies[i].Plugin.FileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (FieldCompare.IsPartial(m.Winner.Rec))
                Log.Write($"fields: {m.Key}: the winning copy in {m.Winner.Plugin.FileName} is a partial form; fields it leaves out from " +
                          (m.FieldsFrom.Count > 0 ? string.Join(", ", m.FieldsFrom) : "no earlier copy"));
            if (stages && m.Winner.Rec is IQuestGetter)
            {
                // 0.30.0: --stages (FindStages.cs)
                Analyzer.Where = $"reading the stages of {m.Key} from {m.Winner.Plugin.FileName}";
                m.Stages = FindStages.Build(m.Copies, Link, stageScripts);
                Log.Write($"stages: {m.Key}: {m.Stages.Stages.Count} stage(s), {m.Stages.Stages.Sum(s => s.LogEntries.Count)} log entries, " +
                          $"{m.Stages.Objectives.Count} objective(s), from {m.Stages.StagesFrom}");
            }
            if (effects)
            {
                Analyzer.Where = $"reading what the stages of {m.Key} do from {m.Winner.Plugin.FileName}";
                m.StageEffects = StageEffects.Build(new(m.Copies, Link, stageScripts, effectRanges));
            }
            // 0.36.0: a field that the copy it comes from, a partial one, holds only part of
            var recs = m.Copies.Select(c => c.Rec).ToList();
            m.Unused = PartialQuest.Of(m.Copies, PartialQuest.Say)?.InTheWinner().ToList() ?? [];   // 0.38.0
            var lastFull = recs.FindLastIndex(r => !FieldCompare.IsPartial(r));
            foreach (var p in FieldCompare.Fields(m.Winner.Rec.GetType()))
                try { if (FieldCompare.HeldInPart(recs, p, lastFull) is { } h) m.InPart.Add(h); }
                catch (Exception e) when (Fatal.Recoverable(e)) { }   // an unreadable field: its own line says so
            if (!full) return;
            // 0.20.0: --full, every nested value as a tree (FindTree.cs)
            var sw = Stopwatch.StartNew();
            Analyzer.Where = $"building the --full tree of {m.Key} from {m.Winner.Plugin.FileName}";
            (m.Tree, m.TreeNotShown) = FindTree.Build(m.Winner.Rec, Link, p => PackedValue(m.Copies, p), m.TreeCut);
            m.Tree.AddRange(packIns.Select(l => new TreeNode { Name = l.Name, Text = l.Text }));
            foreach (var h in m.InPart)
                foreach (var path in h.LeftOut)
                    FindTree.MarkLeftOut(m.Tree, path, $"(left out by the partial form in {SafeText.OneLine(m.Copies[h.At].Plugin.FileName)}; {SafeText.OneLine(m.Copies[h.From].Plugin.FileName)}'s copy has it)");
            Log.Write($"full: {m.Key}: {Count(m.Tree)} nodes, {m.TreeNotShown} not shown, {sw.Elapsed.TotalSeconds:F1} s");
            // 0.22.0: a topic's lines (its INFO children are records of their own, so they aren't in the tree)
            if (m.Winner.Rec is IDialogTopicGetter)
            {
                Analyzer.Where = $"listing the lines of {m.Key}";
                m.Lines = TopicInfos.Collect(m.Copies, Link, pluginMode, m.TreeCut);
            }
        };
        static int Count(List<TreeNode> ns) => ns.Sum(n => 1 + (n.Children != null ? Count(n.Children) : 0));
    }

    /// <summary>0.38.0: by plugin, the components Mutagen doesn't know (ReadRepair leaves them out of the read), by record.</summary>
    internal static Dictionary<string, ILookup<FormKey, ReadRepair.UnknownComponent>> UnknownComponents(IReadOnlyList<PluginInfo> of)
    {
        var result = new Dictionary<string, ILookup<FormKey, ReadRepair.UnknownComponent>>(StringComparer.OrdinalIgnoreCase);
        var plugins = of.Select(p => (Plugin: p, Plan: ReadRepair.UnknownIn(p.Mod))).Where(x => x.Plan != null).ToList();
        if (plugins.Count == 0) return result;
        var (files, masters) = PatchSources.Styles(of);
        foreach (var (p, plan) in plugins)
        {
            if (!files.TryGetValue(p.FileName, out var self)) continue;
            var ids = new IdMap(p.FileName, self.Style, masters[p.FileName].Select(m => (m, files.TryGetValue(m, out var x) ? x.Style : Style.Full)));
            result[p.FileName] = plan!.Unknown.ToLookup(u =>
            {
                var (file, local, _, _) = ids.DecodeAsRead(u.FormId);
                var (key, style) = files.GetValueOrDefault(file, self);
                return new FormKey(key, IdMap.Mask(local, style));
            });
        }
        return result;
    }

    /// <summary>--compare (0.38.1, ListCompare.cs): two item lists, a list field named with --field, or a plugin's copy of a
    /// list (copyIn) and the winning one, entry by entry.</summary>
    static void FillCompare(Match first, Match? second, string? copyIn, string? field, bool pluginMode, LoadOrderSetup lo, List<string> unread)
    {
        var sw = Stopwatch.StartNew();
        var (a, b, other) = Sides(first, second, copyIn, lo, unread);
        first.Lists = ListCompare.Run(new(a, b, field));
        if (NotHere(first, copyIn, field != null ? $" --field {field}" : "", pluginMode, lo) is { } why) first.Lists.Problem += why;
        if (copyIn != null && first.Lists.OneCopy != null) first.Lists.Notes.Add(WithItself(first, "list"));
        if (field == null && first.Lists.Problem == null) first.Lists.Notes.Add("only the lists are compared, not the records' other fields");
        Log.Write($"compare: {first.Key} and {other}: {ListCompare.ResultText(first.Lists)}, {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>--compare with --every-field (0.43.0, FindPair.cs): every field of two records, or of a plugin's copy of one (copyIn) and the winning one.</summary>
    static void FillPair(Match first, Match? second, string? copyIn, bool pluginMode, LoadOrderSetup lo, List<string> unread)
    {
        var sw = Stopwatch.StartNew();
        var (a, b, other) = Sides(first, second, copyIn, lo, unread);
        first.Pair = FindPair.Run(a, b, lo, Filler(lo, true, null, new(true) { Exact = true }));
        if (NotHere(first, copyIn, " --every-field", pluginMode, lo) is { } why) first.Pair.Problem += why;
        if (first.Winner.Plugin.FileName.Equals(copyIn, StringComparison.OrdinalIgnoreCase)) first.Pair.Notes.Add(WithItself(first, "record"));
        Log.Write($"compare: {first.Key} and {other}: {first.Pair.ResultText}, {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>The two records that --compare names, and the second one's name: a plugin's copy of a record (copyIn) goes first, and the winning one second.</summary>
    static (ListSide A, ListSide B, string Other) Sides(Match first, Match? second, string? copyIn, LoadOrderSetup lo, List<string> unread)
    {
        var other = copyIn ?? second!.Key.ToString();
        Analyzer.Where = $"comparing {first.Key} with {other}";
        var ids = lo.Plugins.Select(p => (IStarfieldModGetter)p.Mod).ToImmutableLinkCache<IStarfieldMod, IStarfieldModGetter>(LinkCachePreferences.OnlyIdentifiers());
        ListSide Side(Match m) => new(m.Key, m.Copies, lo.Plugins, ids) { Unread = unread };
        return second == null ? (Side(first) with { Plugin = copyIn }, Side(first), other) : (Side(first), Side(second), other);
    }

    /// <summary>What to do when the plugin after --compare isn't one of those read; null when it is.</summary>
    static string? NotHere(Match first, string? copyIn, string more, bool pluginMode, LoadOrderSetup lo) =>
        copyIn == null || lo.Plugins.Any(p => p.FileName.Equals(copyIn, StringComparison.OrdinalIgnoreCase)) ? null
        : lo.Problems.FirstOrDefault(p => p.StartsWith(copyIn + ":", StringComparison.OrdinalIgnoreCase)) is { } why ? $" ({why})"
        : pluginMode ? " (--plugin reads only that plugin and its masters)"
        : $" (check the name and that the plugin is switched on; to compare one that is off, give its file: find {LinesCommand.Quoted(first.Key.ToString())} --plugin <file> --compare {LinesCommand.Quoted(first.Key.ModKey.FileName.String)}{more})";

    static string WithItself(Match first, string what) =>
        $"{first.Winner.Plugin.FileName} has the winning copy, so the {what} was compared with itself; give the name of an earlier plugin that has the record to see what changed: "
        + (first.Copies.Count > 1 ? string.Join(", ", first.Copies.SkipLast(1).Select(c => c.Plugin.FileName)) : "no other plugin has it");

    /// <summary>--layout (0.22.0): the winning copy's raw subrecords (FindLayout.cs), read from its plugin file.</summary>
    static void FillLayout(List<Match> matches, LoadOrderSetup lo)
    {
        if (matches.Count == 0) return;
        var (files, masterLists) = PatchSources.Styles(lo);
        // One pass over each winning plugin's record headers, however many of the matches it wins.
        foreach (var group in matches.GroupBy(m => m.Winner.Plugin.Path, StringComparer.OrdinalIgnoreCase))
        {
            var sw = Stopwatch.StartNew();
            var plugin = group.First().Winner.Plugin;
            Analyzer.Where = $"reading the raw layout of {group.Count()} record(s) in {plugin.FileName}";
            var lays = RecordLayouts.ReadMany(plugin, group.Select(m => m.Key).ToList(), files,
                                              masterLists.GetValueOrDefault(plugin.FileName) ?? [], group.Any(m => m.FieldCut.All) ? int.MaxValue : RecordLayouts.MaxJson);
            Log.Write($"layout: {plugin.FileName}: {group.Count()} record(s) read in one pass, {sw.Elapsed.TotalSeconds:F1} s");
            foreach (var m in group)
            {
                m.Layout = lays[m.Key];
                Log.Write($"layout: {m.Key} in {plugin.FileName}: " +
                          (m.Layout.FileOffset < 0 ? "not read" : $"record at 0x{m.Layout.FileOffset:X}, {m.Layout.Total} subrecords") +
                          (m.Layout.Problem != null ? $", problem: {m.Layout.Problem}" : ""));
            }
        }
    }

    /// <summary>--raw-diff (0.31.0, FindRawDiff.cs): the copy at thisCopy(m) against the copy it overrides, the latest
    /// earlier copy whose plugin is one of its masters. Each plugin's file is walked once for all the copies read from it.</summary>
    static void FillRawDiff(List<Match> matches, LoadOrderSetup lo, Func<Match, int> thisCopy)
    {
        if (matches.Count == 0) return;
        var (files, masterLists) = PatchSources.Styles(lo);
        var pairs = new List<(Match M, PluginInfo Mine, PluginInfo? Base)>();
        var want = new Dictionary<int, (PluginInfo P, HashSet<FormKey> Keys)>();
        void Want(PluginInfo p, FormKey k)
        {
            if (!want.TryGetValue(p.Index, out var w)) want[p.Index] = w = (p, new());
            w.Keys.Add(k);
        }
        foreach (var m in matches)
        {
            int i = thisCopy(m);
            var mine = m.Copies[i].Plugin;
            m.RawDiff = new RawDiff { Plugin = mine.FileName };
            if (m.Key.ModKey == mine.Mod.ModKey) { m.RawDiff.Status = "adds"; pairs.Add((m, mine, null)); continue; }
            PluginInfo? b = null;
            for (int j = i - 1; j >= 0 && b == null; j--)
                if (mine.Masters.Contains(m.Copies[j].Plugin.FileName, StringComparer.OrdinalIgnoreCase)) b = m.Copies[j].Plugin;
            if (b == null) { m.RawDiff.Status = "no-base"; pairs.Add((m, mine, null)); continue; }
            m.RawDiff.Against = b.FileName;
            Want(mine, m.Key);
            Want(b, m.Key);
            pairs.Add((m, mine, b));
        }
        var read = new Dictionary<int, Dictionary<FormKey, RecordLayout>>();
        foreach (var (idx, (p, keys)) in want)
        {
            var sw = Stopwatch.StartNew();
            Analyzer.Where = $"reading the raw data of {keys.Count} record(s) in {p.FileName}";
            read[idx] = RecordLayouts.ReadMany(p, keys.ToList(), files, masterLists.GetValueOrDefault(p.FileName) ?? [], 0, keepBody: true);
            Log.Write($"raw-diff: {p.FileName}: {keys.Count} record(s) read in one pass, {sw.Elapsed.TotalSeconds:F1} s");
        }
        foreach (var (m, mine, b) in pairs)
        {
            var d = m.RawDiff!;
            if (b != null)
            {
                var newL = read[mine.Index][m.Key];
                var oldL = read[b.Index][m.Key];
                if (newL.Body == null || oldL.Body == null)
                {
                    d.Status = "not-compared";
                    d.Problem = newL.Body == null ? $"{SafeText.OneLine(mine.FileName)}'s copy: {newL.Problem ?? "not read"}"
                                                  : $"{SafeText.OneLine(b.FileName)}'s copy: {oldL.Problem ?? "not read"}";
                }
                else if (!RawDiffs.Compare(d, oldL.Body, newL.Body)) d.Status = "not-compared";
                else
                {
                    RawDiffs.CompareHeader(d, oldL, newL);
                    d.Status = d.Changes.Count == 0 && d.Header.Count == 0 ? "identical" : "differs";
                    if (d.Status == "differs") d.Note = RawDiffs.NumberingNote(b.FileName, mine.FileName, files, masterLists);
                }
                newL.Body = oldL.Body = null;   // only the result is kept
            }
            Log.Write($"raw-diff: {m.Key} in {mine.FileName}{(b != null ? $" against {b.FileName}" : "")}: {d.Status}" +
                      (d.Status == "differs" ? $", {d.Changes.Count} subrecord change(s), {d.Header.Count} header change(s)" : "") +
                      (d.Problem != null ? $", {d.Problem}" : ""));
        }
    }

    /// <summary>--navmesh (0.31.0, FindNavmesh.cs): the copy at thisCopy(m) of each navmesh (NAVM) or navmesh info map
    /// (NAVI) read raw; other records get a one-line "not a navmesh". Each plugin's file is walked once.</summary>
    static void FillNavmesh(List<Match> matches, LoadOrderSetup lo, Func<Match, int> thisCopy, bool lookup)
    {
        if (matches.Count == 0) return;
        var (files, masterLists) = PatchSources.Styles(lo);
        var want = new Dictionary<int, (PluginInfo P, List<Match> Ms)>();
        foreach (var m in matches)
        {
            var mine = m.Copies[thisCopy(m)].Plugin;
            if (m.Type is not ("NAVM" or "NAVI"))
            {
                m.Navmesh = new NavmeshView { Plugin = mine.FileName, Sig = m.Type, NotNavmesh = Navmeshes.NotNavmeshText(m.Type) };
                continue;
            }
            if (!want.TryGetValue(mine.Index, out var w)) want[mine.Index] = w = (mine, new());
            w.Ms.Add(m);
        }
        foreach (var (p, ms) in want.Values)
        {
            var sw = Stopwatch.StartNew();
            Analyzer.Where = $"reading the navmesh data of {ms.Count} record(s) in {p.FileName}";
            var masters = masterLists.GetValueOrDefault(p.FileName) ?? [];
            var lays = RecordLayouts.ReadMany(p, ms.Select(m => m.Key).ToList(), files, masters, 0, keepBody: true);
            var self = files.TryGetValue(p.FileName, out var me) ? me.Style : Style.Full;
            var ids = new Navmeshes.Ids(new IdMap(p.FileName, self, masters.Select(x => (x, files.TryGetValue(x, out var y) ? y.Style : Style.Full))), files);
            foreach (var m in ms)
            {
                var lay = lays[m.Key];
                try { m.Navmesh = Navmeshes.View(lay, ids); }
                catch (Exception e) when (Fatal.Recoverable(e))
                {
                    m.Navmesh = new NavmeshView { Plugin = p.FileName, Sig = m.Type, Problem = $"can't be read ({e.GetType().Name})" };
                    Log.Write($"navmesh: {m.Key} in {p.FileName}: {e.GetType().Name}: {SafeText.OneLine(e.Message)}");
                }
                lay.Body = null;   // only the result is kept
                var v = m.Navmesh;
                Log.Write($"navmesh: {m.Key} in {p.FileName}: " +
                          (v.Nvnm is { } n ? $"NVNM {n.Size} bytes, {(n.Fits ? "fits" : $"doesn't fit ({n.Problem})")}"
                           : v.Navi is { } a ? $"NAVI {a.Entries.Count} entries, {a.Entries.Count(e => e.Fits)} fit" : v.Problem ?? v.NotNavmesh ?? ""));
            }
            Log.Write($"navmesh: {p.FileName}: {ms.Count} record(s) read in one pass, {sw.Elapsed.TotalSeconds:F1} s");
        }
        if (!lookup) return;
        // 0.32.0 (partial-winner guard): a partial winning copy (flag 0x4000) with no NVNM (or no NVMI entries) keeps the
        // earlier copy's in game, so the newest earlier copy that is not a partial form or holds them is read instead. A
        // --plugin listing shows the listed plugin's own copy, as it says, so it isn't changed.
        foreach (var m in matches)
        {
            int i = thisCopy(m);
            if (m.Navmesh is not { } v || !FieldCompare.IsPartial(m.Copies[i].Rec) || !Navmeshes.LacksData(v)) continue;
            for (int j = i - 1; j >= 0; j--)
            {
                var (p, rec) = m.Copies[j];
                if (rec.GetType() != m.Copies[i].Rec.GetType()) break;
                var masters = masterLists.GetValueOrDefault(p.FileName) ?? [];
                var lay = RecordLayouts.ReadMany(p, [m.Key], files, masters, 0, keepBody: true)[m.Key];
                var self = files.TryGetValue(p.FileName, out var me) ? me.Style : Style.Full;
                var ids = new Navmeshes.Ids(new IdMap(p.FileName, self, masters.Select(x => (x, files.TryGetValue(x, out var y) ? y.Style : Style.Full))), files);
                NavmeshView earlier;
                try { earlier = Navmeshes.View(lay, ids); }
                catch (Exception e) when (Fatal.Recoverable(e)) { earlier = new NavmeshView { Plugin = p.FileName, Sig = m.Type, Problem = $"can't be read ({e.GetType().Name})" }; }
                lay.Body = null;
                if (FieldCompare.IsPartial(rec) && Navmeshes.LacksData(earlier)) continue;
                earlier.PartialWinner = m.Copies[i].Plugin.FileName;
                m.Navmesh = earlier;
                Log.Write($"navmesh: {m.Key}: the copy in {earlier.PartialWinner} is a partial form with no {(m.Type == "NAVI" ? "NVMI entries" : "NVNM")}, so {p.FileName}'s copy was read");
                break;
            }
        }
    }

    /// <summary>--versions (0.20.0): every copy of each match and what it changes (FindVersions.cs).</summary>
    static void FillVersions(List<Match> matches, LoadOrderSetup lo)
    {
        var all = Stopwatch.StartNew();
        Analyzer.Where = "comparing the copies in the plugin files";
        var stored = RecordVersions.Stored(matches.Select(m => m.Copies), lo, matches.Any(m => m.FieldCut.All));
        Log.Write($"versions: {stored.Count} copies differ in fields Mutagen doesn't read, {all.Elapsed.TotalSeconds:F1} s");
        foreach (var m in matches)
        {
            var sw = Stopwatch.StartNew();
            Analyzer.Where = $"comparing the copies of {m.Key}";
            m.Versions = RecordVersions.Compare(m.Key, m.Copies, lo.Plugins, out m.TypesDiffer, stored, m.FieldCut.All);
            Log.Write($"versions: {m.Key}: {m.Copies.Count} copies, {m.Versions.Sum(v => v.Changes.Count + v.NotShown)} changes" +
                      $"{(m.TypesDiffer ? ", record types differ" : "")}, {sw.Elapsed.TotalSeconds:F1} s");
        }
    }

    /// <summary>What the views print beside a match: the --plugin file (null in a load order) and the loaded plugins.</summary>
    sealed record View(string? PluginMode, HashSet<string> Loaded, int MaxRefs, int MaxOdds, int MaxLists = 0, bool SameValues = false);

    /// <summary>With --plugin, why the plugin itself didn't load (its load-order problems go to stderr), or null when it
    /// loaded. Both the listing and a record lookup stop with exit 2 then, so a lookup never answers from a master's copy
    /// or says "not found" for a plugin that wasn't read (code review round 2, 0.16.1).</summary>
    internal static string? Unloaded(LoadOrderSetup lo, string pluginPath)
    {
        var name = Path.GetFileName(pluginPath);
        if (lo.Plugins.Any(p => p.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
        var why = lo.Problems.FirstOrDefault(p => p.StartsWith(name, StringComparison.OrdinalIgnoreCase)) ?? lo.Problems.FirstOrDefault() ?? "it didn't load";
        foreach (var p in lo.Problems) Console.Error.WriteLine($"load-order problem: {p}");
        Log.Write($"stopped: {name} didn't load");
        return $"{SafeText.OneLine(name)} can't be read: {why}";
    }

    /// <summary>find --plugin with no record (0.16.1): every record the plugin holds, group by group as Mutagen reads
    /// them, at most max (0 = all), each through the same printer, then a summary of all of them.</summary>
    static int ListPlugin(LoadOrderSetup lo, List<PluginInfo> targets, string? type, int max, bool json, bool quiet, bool full, bool layout, bool rawDiff, bool navmesh, string version,
                          Stopwatch sw, out bool resultPrinted, out string cantWhy)
    {
        resultPrinted = false;
        cantWhy = "";
        var source = lo.OrderSource;
        // 0.29.0 (PMTW6 row 5): a mod archive's plugins are all listed, each record once (a record one plugin overrides from
        // another is listed under the first); the name is the plugin's, or the plugins' names joined
        var name = string.Join(", ", targets.Select(t => t.FileName));
        var unread = new List<string>();
        var all = new List<IMajorRecordGetter>();
        var holder = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
        var seen = new HashSet<FormKey>();
        foreach (var target in targets)
        {
            Analyzer.Where = $"listing the records in {target.FileName}";
            try
            {
                foreach (var r in target.Mod.EnumerateMajorRecords())
                {
                    if (seen.Add(r.FormKey)) { all.Add(r); holder[r.FormKey] = new() { (target, r) }; }
                    // code-review round 1: a plugin holding a FormID twice is still one holder (0.28.1 kept the first)
                    else if (!holder[r.FormKey].Any(h => ReferenceEquals(h.Item1, target))) holder[r.FormKey].Add((target, r));
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{target.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records aren't listed"); }
        }
        if (all.Count == 0 && unread.Count > 0)
        {
            // Not an empty plugin: its records couldn't be read at all, so the run failed (exit 2), not "not found".
            foreach (var u in unread) Console.Error.WriteLine($"note: {u}");
            cantWhy = $"{SafeText.OneLine(name)}'s records can't be read; check the file or download it again";
            Log.Write($"stopped: no record of {name} could be read");
            return 2;
        }
        string Sig(IMajorRecordGetter r) => Checker.SigsOf(r.GetType())?.FirstOrDefault() ?? Analyzer.TypeShort(r.GetType());
        var byType = all.GroupBy(Sig).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (Type: g.Key, Count: g.Count())).ToList();
        var ownKeys = targets.Select(t => t.Mod.ModKey).ToHashSet();
        int newCount = all.Count(r => ownKeys.Contains(r.FormKey.ModKey));
        var kept = all.Where(r => type == null || Checker.SigsOf(r.GetType())?.Contains(type) == true).ToList();
        var listed = max == 0 ? kept : kept.Take(max).ToList();
        Log.Write($"{name}: {all.Count} records ({newCount} new), {kept.Count} kept{(type != null ? $" of type {type}" : "")}, {listed.Count} listed");

        var known = listed.ToDictionary(r => r.FormKey, r => holder[r.FormKey]);
        var byKey = Copies(known.Keys.ToHashSet(), known, lo.Plugins, unread).ToDictionary(m => m.Key);
        var matches = listed.Select(r => byKey[r.FormKey]).ToList();
        foreach (var u in unread) Console.Error.WriteLine($"note: {u}");
        FillFields(matches, lo, full, name, new CutShort(max == 0));
        if (layout) FillLayout(matches, lo);
        RawDiffs.Summary? rawSummary = null;
        if (rawDiff)
        {
            // 0.31.0: the listed plugin's own copy (the first of the archive's plugins that holds it), not a later one
            var own = targets.Select(t => t.Index).ToHashSet();
            FillRawDiff(matches, lo, m => Math.Max(0, m.Copies.FindIndex(c => own.Contains(c.Plugin.Index))));
            rawSummary = RawDiffs.Summarize(matches.Select(m => m.RawDiff!));
        }
        Navmeshes.Summary? navSummary = null;
        if (navmesh)
        {
            // 0.31.0: as --raw-diff, the listed plugin's own copy; only navmesh records get a block in a listing
            var own = targets.Select(t => t.Index).ToHashSet();
            var navs = matches.Where(m => m.Type is "NAVM" or "NAVI").ToList();
            FillNavmesh(navs, lo, m => Math.Max(0, m.Copies.FindIndex(c => own.Contains(c.Plugin.Index))), lookup: false);
            navSummary = Navmeshes.Summarize(navs.Select(m => m.Navmesh!));
        }

        var summary =$"{name} holds {all.Count} record{(all.Count == 1 ? "" : "s")}: {newCount} new, {all.Count - newCount} override{(all.Count - newCount == 1 ? "" : "s")}" +
                      (byType.Count > 0 ? $"; by type: {string.Join(", ", byType.Select(t => $"{t.Type} {t.Count}"))}" : "");
        resultPrinted = true;
        if (kept.Count == 0)
        {
            var what = $"no records{(type != null ? $" of type {type}" : "")} in {name}";
            if (json) Console.WriteLine(Json(version, null, type, source, lo.Plugins.Count, matches, "not found", null, root => ListJson(root, name, targets, kept.Count, byType)));
            else
            {
                Console.WriteLine(summary);
                Console.WriteLine($"RESULT: NOT FOUND ({what})");
            }
            Log.Write($"result: not found ({what}), exit code 1, {sw.Elapsed.TotalSeconds:F1} s");
            return 1;
        }
        if (json) Console.WriteLine(Json(version, null, type, source, lo.Plugins.Count, matches, "found", null, root =>
        {
            ListJson(root, name, targets, kept.Count, byType);
            if (rawSummary != null) root["rawDiffSummary"] = RawDiffs.SummaryJson(rawSummary);   // 0.31.0, the listed records only
            if (navSummary != null) root["navmeshSummary"] = Navmeshes.SummaryJson(navSummary);   // 0.31.0, the listed records only
        }));
        else
        {
            if (!quiet) Console.WriteLine($"sf-mod-check {version} find: every record{(type != null ? $" of type {type}" : "")} in {name} (load order: {source})");
            foreach (var m in matches) Print(m);
            Console.WriteLine();
            if (kept.Count > listed.Count)
                Console.WriteLine($"... and {kept.Count - listed.Count} more record{(kept.Count - listed.Count == 1 ? "" : "s")} (--max 0 lists them all, or --type narrows the list)");
            Console.WriteLine(summary);
            if (rawSummary != null)
                Console.WriteLine(RawDiffs.SummaryLine(rawSummary) + (listed.Count < kept.Count ? $" (of the {listed.Count} listed records; --max 0 compares them all)" : ""));
            if (navSummary != null)
                Console.WriteLine(Navmeshes.SummaryLine(navSummary) + (listed.Count < kept.Count ? $" (of the {listed.Count} listed records; --max 0 reads them all)" : ""));
            Console.WriteLine($"RESULT: FOUND {kept.Count} record{(kept.Count == 1 ? "" : "s")}{(type != null ? $" of type {type}" : "")} in {name}" +
                              $"{(listed.Count < kept.Count ? $", {listed.Count} listed" : "")} ({sw.Elapsed.TotalSeconds:F0} s)");
        }
        Log.Write($"result: found {kept.Count}, listed {listed.Count}, exit code 0, {sw.Elapsed.TotalSeconds:F1} s");
        return 0;
    }

    /// <summary>find --plugin with --npc-names and no record (0.36.1): the name of every NPC each listed plugin holds.</summary>
    static int ListNpcNames(LoadOrderSetup lo, List<PluginInfo> targets, string? type, int max, bool json, bool quiet, string version, Stopwatch sw,
                            out bool resultPrinted, out string cantWhy)
    {
        cantWhy = "";
        var name = string.Join(", ", targets.Select(t => t.FileName));
        var settings = new TemplateChainSettings(lo.Plugins, quiet || json ? null : Console.Error.WriteLine);
        var lists = targets.Select(t => TemplateChain.NamesOfPlugin(settings, t.FileName)).ToList();
        var found = lists.Any(l => l.Rows.Count > 0);
        resultPrinted = true;
        if (json) Console.WriteLine(Json(version, null, type, lo.OrderSource, lo.Plugins.Count, [], found ? "found" : "not found", null, root =>
        {
            root["plugin"] = name;
            root["plugins"] = new JsonArray(targets.Select(t => (JsonNode)t.FileName).ToArray());
            root["npcNames"] = new JsonArray(lists.Select(l => (JsonNode)TemplateChain.Json(l, max)).ToArray());
        }));
        else
        {
            if (!quiet) Console.WriteLine($"sf-mod-check {version} find: the name of every NPC in {SafeText.OneLine(name)} (load order: {lo.OrderSource})");
            foreach (var l in lists)
            {
                Console.WriteLine();
                foreach (var line in TemplateChain.Lines(l, max)) Console.WriteLine(line);
            }
            Console.WriteLine();
            var text = string.Join("; ", lists.Select(l => $"{l.Of}: {TemplateChain.Summary(l)}"));
            Console.WriteLine(found ? $"RESULT: FOUND ({text}) ({sw.Elapsed.TotalSeconds:F0} s)" : $"RESULT: NOT FOUND (no NPC in {text})");
        }
        Log.Write($"result: {lists.Sum(l => l.Rows.Count)} NPC name(s) in {name}, exit code {(found ? 0 : 1)}, {sw.Elapsed.TotalSeconds:F1} s");
        return found ? 0 : 1;
    }

    /// <summary>find --plugin X --needs M (0.43.0, MasterNeeds.cs).</summary>
    static int ListNeeds(LoadOrderSetup lo, List<PluginInfo> targets, string master, int max, bool json, bool quiet, string version, Stopwatch sw, out bool resultPrinted, out string cantWhy)
    {
        (resultPrinted, cantWhy) = (false, "");
        if (targets.Count != 1)
        {
            Console.Error.WriteLine($"--needs looks at one plugin, and the archive holds {targets.Count}: {string.Join(", ", targets.Select(t => SafeText.OneLine(t.FileName)))}. Unpack it and give one of them with --plugin.");
            cantWhy = "--needs with an archive of several plugins";
            return 2;
        }
        Analyzer.Where = $"looking for what {targets[0].FileName} needs from {master}";
        MasterNeeds r;
        try { r = MasterNeeds.Of(targets[0], master, lo.Plugins); }
        catch (EditRefusedException e)
        {
            Console.Error.WriteLine(SafeText.OneLine($"{e.Reason} {e.Fix}"));
            cantWhy = SafeText.OneLine(e.Reason);
            return 2;
        }
        if (r.Problem != null) { cantWhy = r.Problem; return 2; }
        resultPrinted = true;
        if (json) Console.WriteLine(Json(version, null, null, lo.OrderSource, lo.Plugins.Count, [], r.ExitCode == 1 ? "not found" : r.Found ? "found" : "not settled", null, root =>
        {
            root["plugin"] = targets[0].FileName;
            root["needs"] = r.Json(max);
        }));
        else
        {
            if (!quiet) Console.WriteLine($"sf-mod-check {version} find: what {r.Plugin} needs from {r.Master}");
            foreach (var l in r.Lines(max)) Console.WriteLine(l);
            Console.WriteLine($"RESULT: {r.ResultText} ({sw.Elapsed.TotalSeconds:F0} s)");
        }
        return r.ExitCode;
    }

    static void ListJson(JsonObject root, string plugin, List<PluginInfo> targets, int total, List<(string Type, int Count)> byType)
    {
        root["plugin"] = plugin;
        root["plugins"] = new JsonArray(targets.Select(t => (JsonNode)t.FileName).ToArray());
        root["total"] = total;
        root["listed"] = root["matches"]!.AsArray().Count;
        var bt = new JsonObject();
        foreach (var (t, n) in byType) bt[t] = n;
        root["byType"] = bt;
    }

    /// <summary>One record and every copy of it in the load order (in load order; the last one wins).</summary>
    internal sealed class Match
    {
        public required FormKey Key;
        public required List<(PluginInfo Plugin, IMajorRecordGetter Rec)> Copies;
        public (PluginInfo Plugin, IMajorRecordGetter Rec) Winner => Copies[^1];
        public string Type => Checker.SigsOf(Winner.Rec.GetType())?.FirstOrDefault() ?? Analyzer.TypeShort(Winner.Rec.GetType());
        public List<(string Name, string Value)> Fields = new();
        /// <summary>What was cut short in the fields, and in --full's tree and topic lines (0.37.1). Both know whether --max 0 was given.</summary>
        public CutShort FieldCut = new(), TreeCut = new();
        /// <summary>A list field's entries as text (0.16.1), at most MaxEntries per field; the field's line has the count.</summary>
        public Dictionary<string, (List<string> List, int Total)> Entries = new();
        /// <summary>--full (0.20.0): the winning copy's whole tree, or null without --full; TreeNotShown past the node cap.</summary>
        public List<TreeNode>? Tree;
        public int TreeNotShown;
        /// <summary>--versions (0.20.0): every copy and its changes, or null without --versions.</summary>
        public List<VersionInfo>? Versions;
        public bool TypesDiffer;
        /// <summary>--compare (0.38.1): the record's list beside another one, or null without --compare.</summary>
        public ListCompareResult? Lists;
        /// <summary>--compare with --every-field (0.43.0): every field of the record beside another one's, or null without it.</summary>
        public FieldPairs? Pair;
        /// <summary>--refs (0.20.0): the records that point at it, or null without --refs.</summary>
        public RefsInfo? Refs;
        /// <summary>--full on a dialogue topic (0.22.0): its lines, or null.</summary>
        public TopicLines? Lines;
        /// <summary>--layout (0.22.0): the winning copy's raw subrecords, or null without --layout.</summary>
        public RecordLayout? Layout;
        /// <summary>--raw-diff (0.31.0): the copy against the copy it overrides, or null without --raw-diff.</summary>
        public RawDiff? RawDiff;
        /// <summary>--navmesh (0.31.0): the copy's NVNM or NAVI entries read raw, or null without --navmesh.</summary>
        public NavmeshView? Navmesh;
        /// <summary>--stages (0.30.0): the quest's stages and objectives, or null without --stages.</summary>
        public QuestStagesInfo? Stages;
        /// <summary>--stage-effects (0.36.1): what the quest's stage fragments do, or null without it.</summary>
        public StageEffectsResult? StageEffects;
        /// <summary>--stage-checks (0.36.1): the records whose conditions check the quest's stages, or null without it.</summary>
        public StageUsersResult? StageChecks;
        /// <summary>--odds (0.36.1): what the leveled list can give, or null without it.</summary>
        public ListOddsResult? Odds;
        /// <summary>--template-chain (0.36.1): where the NPC's or ship's parts come from, or null without it.</summary>
        public TemplateChainResult? TemplateChain;
        /// <summary>--npc-names (0.36.1): the names of the NPCs in the list, or null without it.</summary>
        public TemplateNamesResult? NpcNames;
        /// <summary>0.32.0: the earlier plugins whose copies gave the fields a partial winning copy leaves out (empty when
        /// the winner is a full copy).</summary>
        public List<string> FieldsFrom = new();
        /// <summary>0.36.0: the fields a partial form holds only part of.</summary>
        public List<FieldCompare.PartOnly> InPart = new();
        /// <summary>0.38.0: the script property values that partial copies hold and the game doesn't use (Copy: an index into Copies).</summary>
        public List<(int Copy, UnusedValue Value)> Unused = new();
        /// <summary>0.38.0: each component Mutagen doesn't know, with the plugins whose copy has it.</summary>
        public List<(string Component, List<string> Plugins)> NotRead = new();
    }

    /// <summary>A record as the user names it. Text: without the eid: form. Key: only for a FormKey.</summary>
    sealed record RecordName(string Text, Kind Kind, FormKey Key);

    /// <summary>Reads an EditorID, a FormKey or a console FormID, or says on stderr why it can't be one (null, with why for
    /// the RESULT line).</summary>
    static RecordName? ReadName(string asked, bool pluginMode, out string why)
    {
        why = "bad arguments; see the message above";
        asked = asked.Trim();
        if (EmptyForcedEditorId(asked))
        {
            Console.Error.WriteLine($"{SafeText.OneLine(asked)} {EmptyEditorIdText}");
            why = "an empty EditorID";
            return null;
        }
        if (ForcedEditorId(asked) is { } eid) return new(eid, Kind.EditorId, default);
        var kind = ConsoleId.IsMatch(asked) ? Kind.FormId : asked.Contains(':') ? Kind.FormKey : Kind.EditorId;
        FormKey key = default;
        if (kind == Kind.FormKey && !FormKey.TryFactory(asked, out key))
        {
            Console.Error.WriteLine($"{SafeText.OneLine(asked)} isn't a FormKey: give six hex digits, a colon and the plugin's file name, for example 01295A:Starfield.esm.");
            why = "not a FormKey";
            return null;
        }
        if (kind == Kind.FormId && pluginMode)
        {
            // A console FormID's first two digits are a place in the game's whole load order, and --plugin loads only
            // the plugin and its masters, so it would name the wrong plugin (code review round 2, 0.16.1).
            Console.Error.WriteLine($"{SafeText.OneLine(asked)} is a console FormID, which depends on the game's whole load order, and --plugin loads only the plugin and its masters. " +
                                    "Give the record's FormKey (six hex digits, a colon and the plugin's file name, for example 000800:MyMod.esm) or its EditorID, or leave out --plugin and give --plugins or --mo2.");
            why = "a console FormID with --plugin";
            return null;
        }
        return new(asked, kind, key);
    }

    /// <summary>The records a name finds. notFoundWhy: why there can be none, when that is known.</summary>
    static List<Match> Lookup(RecordName n, string? type, LoadOrderSetup lo, List<string> unread, out string? notFoundWhy)
    {
        notFoundWhy = null;
        if (n.Kind == Kind.EditorId) return ByEditorId(n.Text, type, lo.Plugins, unread);
        var key = n.Key;
        if (n.Kind == Kind.FormId)
        {
            var fid = uint.Parse(n.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? n.Text[2..] : n.Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (FromConsoleId(fid, lo.Plugins, out notFoundWhy) is not { } fk) return new();
            key = fk;
            Log.Write($"console FormID {fid:X8} is {fk}");
        }
        if (!lo.Plugins.Any(p => p.FileName.Equals(key.ModKey.FileName, StringComparison.OrdinalIgnoreCase)))
            notFoundWhy = $"{key.ModKey.FileName} isn't in this load order";
        return Copies(new HashSet<FormKey> { key }, new(), lo.Plugins, unread)
            .Where(m => type == null || Checker.SigsOf(m.Winner.Rec.GetType())?.Contains(type) == true).ToList();
    }

    /// <summary>What wasn't found, for the RESULT line, and what to try.</summary>
    static (string What, string Hint) NotFoundText(RecordName n, string? type, string? notFoundWhy, LoadOrderSetup lo, LoadOrderInput input) =>
        (n.Kind switch
         {
             Kind.EditorId => $"no record with EditorID {SafeText.OneLine(n.Text)}",
             Kind.FormKey => $"no record {SafeText.OneLine(n.Text)}",
             _ => $"no record with FormID {SafeText.OneLine(n.Text)}",
         } + (type != null ? $" of type {type}" : "") + $" in {lo.Plugins.Count} plugins" + (notFoundWhy != null ? $": {notFoundWhy}" : ""),
         (n.Kind == Kind.EditorId ? "EditorIDs must match exactly (letter case doesn't matter). " : "") +
         $"The load order searched was {lo.OrderSource}" +
         (lo.Problems.Count + lo.RecordsNotRead > 0 ? $", with {lo.ProblemCounts} (plugins that didn't load, and what Mutagen can't read of a record, are not searched; --verbose lists them)" : "") + ". " +
         (input.Plugin != null
             ? "--plugin searches only that plugin and its masters; to search your whole load order, leave out --plugin (and give --plugins or --mo2)."
             : input.Mo2 != null
             ? "If the mod isn't in that load order, check that it is enabled in this MO2 profile (or name another one with --profile), or name the folder that holds the plugin with --extra-data."
             : input.Vortex != null
             ? $"If the mod isn't in that load order, check that it was enabled in Vortex when the load order was exported{input.Vortex.AndDeployed}, or name the folder that holds the plugin with --extra-data."
             : "If the mod isn't in that load order, give its Plugins.txt with --plugins (with Mod Organizer 2: --mo2 <MO2 folder>), or name the folder that holds the plugin with --extra-data.") +
         (n.Kind == Kind.FormId ? " A console FormID depends on the load order; the FormKey form (01295A:Starfield.esm) doesn't." : ""));

    /// <summary>Two records can share an EditorID, and --compare needs one: says which there are on stderr and
    /// returns the RESULT line's reason, or null when there is one.</summary>
    static string? SeveralRecords(List<Match> found, string name)
    {
        if (found.Count < 2) return null;
        Console.Error.WriteLine($"{SafeText.OneLine(name)} names {found.Count} records: {SafeText.OneLine(string.Join(", ", found.Select(m => $"{m.Type} {m.Key}")))}. Give the FormKey of the one you mean, or --type.");
        return $"{SafeText.OneLine(name)} names {found.Count} records";
    }

    /// <summary>The plugin a console FormID points at, by the load order's runtime index: full plugins 00 to FC, medium
    /// plugins FD and one more byte, light plugins FE and three more hex digits (from each plugin's header flags).</summary>
    internal static FormKey? FromConsoleId(uint fid, List<PluginInfo> plugins, out string? why)
    {
        why = null;
        var full = new List<PluginInfo>(); var medium = new List<PluginInfo>(); var light = new List<PluginInfo>();
        foreach (var p in plugins)
        {
            var style = Style.Full;
            try { style = RawHeader.Read(p.Path)?.Style ?? Style.Full; }
            catch (Exception e) when (Fatal.Recoverable(e)) { Log.Write($"console FormID: {p.FileName}'s header can't be read ({e.GetType().Name}); counted as a full plugin"); }
            // the game loads a .esl file as a light plugin whatever its header flags say
            if (p.FileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)) style = Style.Light;
            (style == Style.Light ? light : style == Style.Medium ? medium : full).Add(p);
        }
        Log.Write($"console FormID: {full.Count} full, {medium.Count} medium and {light.Count} light plugins");
        var top = fid >> 24;
        (List<PluginInfo> List, int Index, uint Local, string Kind) at = top switch
        {
            0xFE => (light, (int)((fid >> 12) & 0xFFF), fid & 0xFFF, "light"),
            0xFD => (medium, (int)((fid >> 16) & 0xFF), fid & 0xFFFF, "medium"),
            0xFF => (full, -1, 0, "full"),
            _ => (full, (int)top, fid & 0xFFFFFF, "full"),
        };
        if (top == 0xFF) { why = "FormIDs that start with FF belong to the save game, not a plugin"; return null; }
        if (at.Index >= at.List.Count)
        {
            why = $"this load order has {at.List.Count} {at.Kind} plugins, so none has index {at.Index:X}";
            return null;
        }
        return new FormKey(ModKey.FromFileName(at.List[at.Index].FileName), at.Local);
    }

    /// <summary>EditorID lookup: every plugin's records are read once for the EditorID; then the plugins that may hold
    /// other copies of the records found (their own plugin and the plugins with it as a master) are read for them.</summary>
    internal static List<Match> ByEditorId(string q, string? type, List<PluginInfo> plugins, List<string> unread)
    {
        var hits = new Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>>();
        foreach (var p in plugins)
        {
            Analyzer.Where = $"reading the EditorIDs in {p.FileName}";
            try
            {
                foreach (var r in p.Mod.EnumerateMajorRecords())
                    if (string.Equals(r.EditorID, q, StringComparison.OrdinalIgnoreCase)
                        && (type == null || Checker.SigsOf(r.GetType())?.Contains(type) == true))
                    {
                        if (!hits.TryGetValue(r.FormKey, out var list)) hits[r.FormKey] = list = new();
                        list.Add((p, r));
                    }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records weren't searched"); }
        }
        Log.Write($"EditorID {q}: {hits.Count} record(s) found by EditorID");
        if (hits.Count == 0) return new();
        return Copies(hits.Keys.ToHashSet(), hits, plugins, unread);
    }

    /// <summary>Every copy of the wanted records: read from each record's own plugin and the plugins that have it as a
    /// master (an override always lists the record's plugin as a master), skipping copies already known.</summary>
    internal static List<Match> Copies(HashSet<FormKey> wanted, Dictionary<FormKey, List<(PluginInfo, IMajorRecordGetter)>> known,
                              List<PluginInfo> plugins, List<string> unread)
    {
        bool MayHold(PluginInfo p, FormKey k) =>
            p.FileName.Equals(k.ModKey.FileName, StringComparison.OrdinalIgnoreCase)
            || p.Masters.Contains(k.ModKey.FileName.String, StringComparer.OrdinalIgnoreCase);
        bool Known(PluginInfo p, FormKey k) => known.TryGetValue(k, out var l) && l.Any(x => x.Item1.Index == p.Index);
        var found = wanted.ToDictionary(k => k, k => known.TryGetValue(k, out var l) ? new List<(PluginInfo, IMajorRecordGetter)>(l) : new());
        foreach (var p in plugins)
        {
            var look = wanted.Where(k => MayHold(p, k) && !Known(p, k)).ToHashSet();
            if (look.Count == 0) continue;
            Analyzer.Where = $"looking for {string.Join(", ", look)} in {p.FileName}";
            Log.Write($"reading {p.FileName} for {look.Count} record(s)");
            try
            {
                foreach (var r in p.Mod.EnumerateMajorRecords())
                    if (look.Contains(r.FormKey)) found[r.FormKey].Add((p, r));
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { unread.Add($"{p.FileName} couldn't be read in full ({e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}); its later records weren't searched"); }
        }
        return found.Where(f => f.Value.Count > 0)
            .Select(f => new Match { Key = f.Key, Copies = f.Value.OrderBy(c => c.Item1.Index).ToList() })
            .OrderBy(m => m.Copies[0].Plugin.Index).ThenBy(m => m.Key.ToString(), StringComparer.Ordinal).ToList();
    }

    internal static string? NameOf(IMajorRecordGetter r)
    {
        // a planet, a star, a material type and three more hold their name as a plain text
        try { return (r is ITranslatedNamedGetter t ? t.Name?.String : (r as INamedRequiredGetter)?.Name) is { Length: > 0 } n ? SafeText.OneLine(n) : null; }
        catch (Exception e) when (Fatal.Recoverable(e)) { return null; }
    }

    /// <summary>0.32.0 (partial-winner guard): a top-level field as the game uses it. A partial form (record flag 0x4000)
    /// holds only the fields it changes, and the game keeps the earlier copy's value for the rest, so the value comes
    /// from the newest copy that is not a partial form or holds the field (FieldCompare.ProvidesOptional, as find --where
    /// reads it); with none, the winning copy's own value. A copy of another record class (a FormKey reused as
    /// another type) stops the walk. from, when given, gets the index of the copy the value came from. 0.32.0 code review:
    /// a nullable field (an optional subrecord) counts as left out only when it is null, so a partial copy that sets it to
    /// 0 or false shows that value, not the earlier copy's. The header flags are always the winning copy's.</summary>
    internal static object? GameValue(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, System.Reflection.PropertyInfo p, HashSet<int>? from)
    {
        var winner = copies[^1].Rec;
        var quest = p.Name == PartialQuest.Field ? PartialQuest.Of(copies, PartialQuest.Say) : null;
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            var r = copies[i].Rec;
            if (r.GetType() != winner.GetType()) break;
            if (quest != null && FieldCompare.IsPartial(r))   // 0.38.0: without the values of a partial quest that the game doesn't use
            {
                if (!quest.Provides(i)) continue;
                from?.Add(i);
                if (quest.Used(i)?.Scripts.Any(s => s.Properties.Count > 0) == true) from?.Add(quest.ValuesFrom(i));
                return quest.Used(i);
            }
            // the record header (its flags) is the winning copy's own; a partial form's header isn't a field it leaves
            // out (0.32.0 code review)
            if (p.Name == "MajorRecordFlagsRaw") break;
            if (FieldCompare.ProvidesOptional(r, p, out var v)) { from?.Add(i); return Misread.Own(r, p.Name, v); }
        }
        from?.Add(copies.Count - 1);
        return Misread.Own(winner, p.Name, FieldCompare.Get(p, winner));
    }

    /// <summary>GameValue with its packed data as plain values (0.42.0).</summary>
    static object? PackedValue(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies, System.Reflection.PropertyInfo p)
    {
        var from = new HashSet<int>();
        var value = GameValue(copies, p, from);
        return PackedData.OpenField(copies[from.Max()], p.Name, value);
    }

    /// <summary>0.32.0: the record's name as the game shows it: the newest copy's that has one, back to the newest
    /// copy that is not a partial form (a partial form without a name keeps the earlier one). A copy of another record
    /// class stops the walk, as in GameValue (0.32.0 code review).</summary>
    internal static string? GameName(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            if (copies[i].Rec.GetType() != copies[^1].Rec.GetType()) return null;   // a FormKey reused as another type
            if (NameOf(copies[i].Rec) is { } n) return n;
            if (!FieldCompare.IsPartial(copies[i].Rec)) return null;
        }
        return null;
    }

    /// <summary>0.32.0: the record's EditorID as the game uses it (as GameName: a partial form without one keeps the
    /// earlier one).</summary>
    internal static string? GameEditorId(List<(PluginInfo Plugin, IMajorRecordGetter Rec)> copies)
    {
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            if (copies[i].Rec.GetType() != copies[^1].Rec.GetType()) return null;   // a FormKey reused as another type
            if (copies[i].Rec.EditorID is { Length: > 0 } e) return e;
            if (!FieldCompare.IsPartial(copies[i].Rec)) return null;
        }
        return null;
    }

    static string Quote(string s) => "\"" + SafeText.OneLine(s) + "\"";

    /// <summary>A link as "EditorID [FormKey]" (the EditorID from the load order, when the link names a record type).</summary>
    internal static string LinkText(IFormLinkGetter link, ILinkCache ids)
    {
        // A link to any record type would make Mutagen index every record of every type: the FormKey alone then.
        if (!typeof(IStarfieldMajorRecordGetter).IsAssignableTo(link.Type))
            try
            {
                if (ids.TryResolveIdentifier(link.FormKey, link.Type, out var editorId) && !string.IsNullOrEmpty(editorId))
                    return $"{SafeText.OneLine(editorId)} [{link.FormKey}]";
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { }
        return $"[{link.FormKey}]";
    }

    /// <summary>The winning copy's top-level fields as text: strings, numbers, enums and flags as they are, links as
    /// "EditorID [FormKey]", lists as their count; empty values are left out. Child records (a cell's references,
    /// a quest's topics) are records of their own and aren't listed. 0.16.1: a list's entries, one string each
    /// (conditions as ConditionText, others through Value one level down), at most MaxEntries per list. 0.32.0: get
    /// reads each field (GameValue, so a partial winning copy's left-out fields come from the earlier copy). cut: --max 0
    /// keeps every entry and value whole; it counts the values cut short.</summary>
    static (List<(string, string)>, Dictionary<string, (List<string>, int)>) FieldsOf(IMajorRecordGetter rec,
        Func<System.Reflection.PropertyInfo, object?> get, Func<IFormLinkGetter, string> link, CutShort cut)
    {
        var lines = new List<(string, string)>();
        var entries = new Dictionary<string, (List<string>, int)>();
        foreach (var p in FieldCompare.Fields(rec.GetType()))
        {
            if (p.Name is "EditorID" or "Name") continue;   // in the heading
            string? text;
            try
            {
                var v = Misread.Value(null, p.Name, get(p));
                text = Value(v, link, 0, cut);
                if (text != null && IsList(v))
                {
                    var list = new List<string>();
                    var total = 0;
                    foreach (var x in (IEnumerable)v!)
                    {
                        if (total++ >= MaxEntries && !cut.All) continue;
                        string entry;
                        try { entry = x is IConditionGetter c ? cut.Text(ConditionText(c, link), MaxEntryText) : Value(x, link, 1, cut, MaxEntryText) ?? "(empty)"; }
                        catch (Exception e) when (Fatal.Recoverable(e)) { entry = $"(unreadable: {e.GetType().Name})"; }
                        list.Add(entry);
                    }
                    entries[Misread.NameOf(p)] = (list, total);
                }
            }
            catch (Exception e) when (Fatal.Recoverable(e)) { text = $"(unreadable: {e.GetType().Name})"; }
            if (text != null) lines.Add((Misread.NameOf(p), text));
        }
        return (lines, entries);
    }

    /// <summary>A value Value prints as its count: a list, not text, a link or bytes.</summary>
    static bool IsList(object? v) => v is IEnumerable and not (string or ITranslatedStringGetter or IAssetLinkGetter or IFormLinkGetter or IEnumerable<byte>);

    static readonly Dictionary<CompareOperator, string> Ops = new()
    {
        [CompareOperator.EqualTo] = "==", [CompareOperator.NotEqualTo] = "!=", [CompareOperator.GreaterThan] = ">",
        [CompareOperator.GreaterThanOrEqualTo] = ">=", [CompareOperator.LessThan] = "<", [CompareOperator.LessThanOrEqualTo] = "<=",
    };

    /// <summary>One condition as "[OR ]Function(param1[, param2]) op value (run on RunOnType[: reference])" (0.16.1).
    /// The second parameter shows only when it isn't empty; the first too when both are empty; links as LinkText.</summary>
    internal static string ConditionText(IConditionGetter c, Func<IFormLinkGetter, string> link)
    {
        var d = c.Data;
        var t = d.GetType();
        object? Prop(string n) => t.GetProperty(n)?.GetValue(d);
        var p1 = t.GetProperty("FirstParameter") != null ? ParamText(Prop("FirstParameter"), link) : null;
        var p2 = t.GetProperty("SecondParameter") != null ? ParamText(Prop("SecondParameter"), link) : null;
        // Mutagen keeps a function's unused number parameters as 0, so 0 usually means "not used" and is left out. Where 0
        // is a real value it still prints: an alias function's alias index (GetIsAliasRef(0)) and GetStageDone's stage.
        var fn = d.Function.ToString();
        if (p1 is { Empty: true } e1 && Prop("FirstParameter") is int && fn.Contains("Alias", StringComparison.Ordinal)) p1 = (e1.Text, false);
        if (p2 is { Empty: true } e2 && Prop("SecondParameter") is int && fn == "GetStageDone") p2 = (e2.Text, false);
        var ps = new List<string>();
        if (p1 != null && (p1.Value.Text is { } a) && (!p1.Value.Empty || p2 is { Empty: false })) ps.Add(a);
        if (p2 is { Empty: false } q2) ps.Add(q2.Text);
        var value = c switch
        {
            IConditionGlobalGetter g => link(g.ComparisonValue),
            IConditionFloatGetter f => Convert.ToString(f.ComparisonValue, CultureInfo.InvariantCulture),
            _ => "?",
        };
        var or = c.Flags.HasFlag(Condition.Flag.OR) ? "OR " : "";
        var op = Ops.TryGetValue(c.CompareOperator, out var o) ? o : c.CompareOperator.ToString();
        var runOn = d.RunOnType == Condition.RunOnType.Reference && !d.Reference.IsNull
            ? $"Reference: {link(d.Reference)}" : Misread.Value(d, nameof(d.RunOnType), d.RunOnType)!.ToString();
        return $"{or}{d.Function}({string.Join(", ", ps)}) {op} {value} (run on {runOn})";
    }

    /// <summary>A condition parameter as text, and whether it is empty (a null link, 0, an empty string). A
    /// FormLinkOrIndex prints its link, or "alias N" / "package data N" when it holds an index.</summary>
    internal static (string Text, bool Empty)? ParamText(object? v, Func<IFormLinkGetter, string> link)
    {
        if (v == null) return null;
        var gi = v.GetType().GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition().Name == "IFormLinkOrIndexGetter`1");
        if (gi != null)
        {
            if ((bool)gi.GetMethod("UsesLink")!.Invoke(v, null)!)
            {
                var l = (IFormLinkGetter)gi.GetProperty("Link")!.GetValue(v)!;
                return l.IsNull ? ("None", true) : (link(l), false);
            }
            var idx = gi.GetProperty("Index")!.GetValue(v);
            var alias = (bool)gi.GetMethod("UsesAlias")!.Invoke(v, null)!;
            return ($"{(alias ? "alias" : "package data")} {idx}", false);
        }
        if (v is IFormLinkGetter fl) return fl.IsNull ? ("None", true) : (link(fl), false);
        if (v is string s) return (Quote(s), s.Length == 0);
        var text = v.GetType().IsPrimitive || v.GetType().IsEnum ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : SafeText.OneLine(v.ToString());
        // An enum parameter is always in use (GetIsSex(Male), GetPos(X)), so its first value (0) is never "empty".
        return (text, !v.GetType().IsEnum && FieldCompare.IsEmpty(v));
    }

    /// <summary>One value as text, or null when it is empty. A nested value (bounds, a model, a sound) shows its own
    /// non-empty parts one level down, cut at 200 characters. cut: null for a part of a value, which is cut as a whole.
    /// maxText: the characters a text may have.</summary>
    static string? Value(object? v, Func<IFormLinkGetter, string> link, int depth, CutShort? cut, int maxText = int.MaxValue)
    {
        switch (v)
        {
            case ITranslatedStringGetter ts: return string.IsNullOrEmpty(ts.String) ? null : Quoted(ts.String);
            case IAssetLinkGetter al: return string.IsNullOrEmpty(al.GivenPath) ? null : Quoted(al.GivenPath);
        }
        if (FieldCompare.IsEmpty(v)) return null;
        switch (v)
        {
            case IFormLinkGetter fl: return link(fl);
            case string s: return Quoted(s);
            case IEnumerable<byte> b: return $"({b.Count()} bytes)";
            case IEnumerable e: return Count(e);
        }
        var t = v!.GetType();
        if (v is Enum named) return FindWhere.EnumText(named);   // 0.40.0: as FindTree.LeafText
        if (t.IsPrimitive || v is decimal) return SafeText.OneLine(Convert.ToString(v, CultureInfo.InvariantCulture));
        if (depth >= 2 || t.Namespace?.StartsWith("Mutagen") != true) return SafeText.OneLine(v.ToString());
        var parts = new List<string>();
        foreach (var p in FieldCompare.NestedProperties(t))
        {
            string? part;
            try { part = Value(Misread.Get(p, v), link, depth + 1, null); }
            catch (Exception e) when (Fatal.Recoverable(e)) { part = $"(unreadable: {e.GetType().Name})"; }
            if (part != null) parts.Add($"{Misread.NameOf(p)}={part}");
        }
        if (parts.Count == 0) return null;
        var text = $"{{{string.Join(", ", parts)}}}";
        return cut?.Text(text, MaxNestedText) ?? text;

        string Quoted(string s) => cut?.Quoted(SafeText.OneLine(s), maxText) ?? Quote(s);
    }

    static string Count(IEnumerable e)
    {
        var n = e.Cast<object?>().Count();
        return $"({n} {(n == 1 ? "entry" : "entries")})";
    }

    static void Print(Match m, View? view = null)
    {
        PrintFields(m);
        if (m.Stages != null) foreach (var l in FindStages.Lines(m.Stages)) Console.WriteLine(l);   // --stages (0.30.0)
        if (m.StageEffects != null) foreach (var l in StageEffects.Lines(m.StageEffects)) Console.WriteLine(l);   // --stage-effects (0.36.1)
        if (m.StageChecks != null && view != null)   // --stage-checks (0.36.1)
            Console.WriteLine("  stage checks: " + string.Join(Environment.NewLine + "  ", StageUsers.Lines(m.StageChecks, view.MaxRefs)));
        if (m.Odds != null && view != null)   // --odds (0.36.1)
            Console.WriteLine("  odds: " + string.Join(Environment.NewLine + "  ", ListOdds.Lines(m.Odds, view.MaxOdds)));
        if (m.TemplateChain != null && view != null)   // --template-chain (0.36.1)
            Console.WriteLine("  template chain: " + string.Join(Environment.NewLine + "  ", TemplateChain.Lines(m.TemplateChain, view.MaxRefs)));
        if (m.NpcNames != null && view != null)   // --npc-names (0.36.1)
            Console.WriteLine("  " + string.Join(Environment.NewLine + "  ", TemplateChain.Lines(m.NpcNames, view.MaxRefs)));
        if (m.Lists != null && view != null)   // --compare (0.38.1)
            Console.WriteLine("  compare lists" + (m.Lists.Problem != null ? $": not compared: {SafeText.OneLine(m.Lists.Problem)}"
                : " (first -> second):" + string.Concat(ListCompare.Lines(m.Lists, view.MaxLists).Select(l => Environment.NewLine + "    " + l))));
        if (m.Pair != null && view != null)   // --every-field (0.43.0)
            Console.WriteLine("  compare fields" + (m.Pair.Problem != null ? $": not compared: {SafeText.OneLine(m.Pair.Problem)}"
                : " (first -> second):" + string.Concat(FindPair.Lines(m.Pair, view.MaxLists, view.SameValues, m.FieldCut.Fresh()).Select(l => Environment.NewLine + "    " + l))));
        if (m.Layout != null) foreach (var l in RecordLayouts.Lines(m.Layout, m.FieldCut)) Console.WriteLine(l);   // --layout (0.22.0)
        if (m.RawDiff != null) foreach (var l in RawDiffs.Lines(m.RawDiff, m.FieldCut)) Console.WriteLine(l);   // --raw-diff (0.31.0)
        if (m.Navmesh != null) foreach (var l in Navmeshes.Lines(m.Navmesh, m.FieldCut)) Console.WriteLine(l);   // --navmesh (0.31.0)
        if (m.Lines != null) foreach (var l in TopicInfos.Lines(m.Lines, m.TreeCut)) Console.WriteLine(l);   // --full on a topic (0.22.0)
        if (m.Tree != null && m.TreeCut.Values > 0) Console.WriteLine($"  {m.TreeCut.Note}");   // 0.37.1, for the tree and the lines
        if (m.Versions != null)
        {
            var definer = m.Key.ModKey.FileName.String;
            var loaded = view?.Loaded.Contains(definer) == true;
            var cut = m.FieldCut.Fresh();
            foreach (var l in RecordVersions.Lines(m.Versions, m.TypesDiffer, definer, loaded, view?.PluginMode, cut))
                Console.WriteLine(l);
            if (cut.Values > 0) Console.WriteLine($"    {cut.Note}");
        }
        if (m.Refs != null && view != null)
            foreach (var l in RecordRefs.Lines(m.Refs, view.MaxRefs, view.PluginMode)) Console.WriteLine(l);
    }

    /// <summary>The heading, the plugins and the fields (or --full's tree) of one match.</summary>
    static void PrintFields(Match m)
    {
        var (winner, rec) = m.Winner;
        // 0.32.0 (partial-winner guard): a partial winning copy without a name or EditorID keeps the earlier copy's
        var name = GameName(m.Copies);
        var eid = GameEditorId(m.Copies);
        Console.WriteLine();
        Console.WriteLine($"{(string.IsNullOrEmpty(eid) ? "(no EditorID)" : SafeText.OneLine(eid))} [{m.Key}] {m.Type}{(name != null ? $" \"{name}\"" : "")}");
        Console.WriteLine($"  defined in: {LoadOrderSetup.Display(m.Key.ModKey.FileName)}");
        Console.WriteLine($"  winner: {LoadOrderSetup.Display(winner.FileName)}");
        var others = m.Copies.Take(m.Copies.Count - 1).Select(c => c.Plugin.FileName)
            .Where(f => !f.Equals(m.Key.ModKey.FileName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0) Console.WriteLine($"  also in: {string.Join(", ", others)}");
        if (FieldCompare.IsPartial(rec))
            Console.WriteLine($"  partial form: the winning copy in {LoadOrderSetup.Display(winner.FileName)} is a partial form (flag 0x4000) that holds only " +
                              "the fields it changes; the game keeps the earlier copy's value for the rest" +
                              (m.FieldsFrom.Count > 0 ? $", so find shows those from {string.Join(", ", m.FieldsFrom.Select(f => SafeText.OneLine(f)))}"
                               // 0.32.0 code review: an earlier copy may be loaded and hold none of the fields left out, or
                               // be another record type, where the walk stops (GameValue)
                               : m.Copies.Count < 2 ? ", and no earlier copy of them is loaded"
                               : m.Copies[^2].Rec.GetType() == rec.GetType() ? ", and no earlier copy holds a field it leaves out"
                               : $", and the copy before it, in {SafeText.OneLine(m.Copies[^2].Plugin.FileName)}, is another record type, so find shows only the winning copy's own values"));
        foreach (var c in m.Copies.Where(c => FieldCompare.IsPartial(c.Rec)))   // 0.44.0
            Console.WriteLine($"  the partial form in {LoadOrderSetup.Display(c.Plugin.FileName)} sets: {PartialForm.Sets(c.Rec).Text}");
        foreach (var h in m.InPart)
            Console.WriteLine($"  held in part: {h.Field}: the partial form in {SafeText.OneLine(m.Copies[h.At].Plugin.FileName)} leaves out {h.Text}, which " +
                              $"{SafeText.OneLine(m.Copies[h.From].Plugin.FileName)}'s copy has; find shows the partial form's part");
        foreach (var (at, u) in m.Unused)
            Console.WriteLine($"  not used by the game: {u.Holds}, a script property value of the partial form in {SafeText.OneLine(m.Copies[at].Plugin.FileName)}; " +
                              $"{u.Instead}{(u.Used == null ? "" : ", and find shows that")}");
        foreach (var (component, plugins) in m.NotRead)
            Console.WriteLine($"  not read: the component {SafeText.OneLine(component)} in {string.Join(", ", plugins.Select(p => SafeText.OneLine(p)))}, which Mutagen doesn't know");
        if (m.Tree != null)
        {
            // --full (0.20.0) replaces the fields block
            if (m.Tree.Count == 0 && m.TreeNotShown == 0) return;
            Console.WriteLine("  tree:");
            // (the --stages hint only when --stages wasn't given)
            foreach (var l in FindTree.Lines(m.Tree, m.TreeNotShown, "    ", m.Winner.Rec is IQuestGetter && m.Stages == null, m.TreeCut)) Console.WriteLine(l);
            return;
        }
        if (m.Fields.Count == 0 || m.Stages != null || m.StageEffects != null || m.StageChecks != null || m.Odds != null ||
            m.TemplateChain != null || m.NpcNames != null || m.Lists != null || m.Pair != null) return;   // --stages (0.30.0) and the 0.36.1 views of one record replace the fields block
        Console.WriteLine("  fields:");
        var shown = m.FieldCut.All ? m.Fields : m.Fields.Take(MaxFieldLines).ToList();
        foreach (var (f, v) in shown)
        {
            Console.WriteLine($"    {f}: {v}");
            if (!m.Entries.TryGetValue(f, out var es)) continue;
            foreach (var e in es.List) Console.WriteLine($"      - {e}");
            if (es.Total > es.List.Count) Console.WriteLine($"      ... and {es.Total - es.List.Count} more ({m.FieldCut.Shows} them all)");
        }
        if (m.Fields.Count > shown.Count) Console.WriteLine($"    ... and {m.Fields.Count - shown.Count} more fields ({m.FieldCut.Shows} them all)");
        if (m.FieldCut.Values > 0) Console.WriteLine($"    {m.FieldCut.Note}");
    }

    /// <summary>0.40.0: a result that doesn't fit in one JSON text. Seen with --max 0: the versions of a navmesh map (one value of 227 million
    /// characters), and a list of 837,554 records.</summary>
    sealed class JsonTooLargeException(Exception inner) : Exception("the result is too large for JSON. Run it again without --json and save the text output, or ask for less with --max or --type", inner);

    static string Json(string version, string? q, string? type, string source, int pluginCount, List<Match> matches, string result, string? hint,
                       Action<JsonObject>? extra = null, View? view = null)
    {
        return Fitting(() =>
        {
            var root = new JsonObject
            {
                ["tool"] = "sf-mod-check find",
                ["version"] = version,
                ["query"] = q,
                ["type"] = type,
                ["loadOrder"] = new JsonObject { ["source"] = source, ["plugins"] = pluginCount },
                ["matches"] = new JsonArray(matches.Select(m => (JsonNode)MatchJson(m, view)).ToArray()),
                ["result"] = result,
            };
            extra?.Invoke(root);
            if (hint != null) root["hint"] = hint;
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        });
    }

    internal static string Fitting(Func<string> json)
    {
        try { return json(); }
        catch (Exception e) when (e is OutOfMemoryException || e is ArgumentException && e.Message.Contains("too large", StringComparison.Ordinal)) { throw new JsonTooLargeException(e); }
    }

    /// <summary>0.38.0: a script property value of a partial quest that the game doesn't use, as find and summary give it.</summary>
    internal static JsonObject UnusedJson(UnusedValue u, string plugin) => new()
    {
        ["plugin"] = plugin, ["script"] = u.Script, ["property"] = u.Property, ["value"] = u.Held, ["gameUses"] = u.Used,
        ["gameUsesFrom"] = u.Used == null ? null : u.From,
    };

    /// <summary>One record as an entry of "matches": a single find's, and a list's (0.36.1).</summary>
    static JsonObject MatchJson(Match m, View? view)
    {
        var fields = new JsonObject();
        foreach (var (f, v) in m.Fields) fields[f] = v;
        var entries = new JsonObject();   // 0.16.1: a list field's entries (at most MaxEntries; its count is in fields)
        foreach (var (f, es) in m.Entries) entries[f] = new JsonArray(es.List.Select(e => (JsonNode)e).ToArray());
        var o = new JsonObject
        {
            ["formKey"] = m.Key.ToString(),
            ["editorId"] = GameEditorId(m.Copies),   // 0.32.0: a partial winner keeps the earlier EditorID and name
            ["type"] = m.Type,
            ["name"] = GameName(m.Copies),
            ["definedIn"] = m.Key.ModKey.FileName.String,
            ["winner"] = m.Winner.Plugin.FileName,
            ["plugins"] = new JsonArray(m.Copies.Select(c => (JsonNode)c.Plugin.FileName).ToArray()),
            ["fields"] = fields,
            ["entries"] = entries,
        };
        if (m.Copies.Any(c => FieldCompare.IsPartial(c.Rec)))   // 0.44.0
            o["partialForms"] = new JsonArray(m.Copies.Where(c => FieldCompare.IsPartial(c.Rec)).Select(c => (Plugin: c.Plugin.FileName, Sets: PartialForm.Sets(c.Rec))).Select(c => (JsonNode)new JsonObject
            {
                ["plugin"] = c.Plugin, ["sets"] = new JsonArray(c.Sets.Names.Select(n => (JsonNode)n).ToArray()), ["unreadable"] = new JsonArray(c.Sets.Unread.Select(n => (JsonNode)n).ToArray()),
                ["inDoubt"] = new JsonArray(c.Sets.Unsure.Select(n => (JsonNode)n).ToArray()),
            }).ToArray());
        if (FieldCompare.IsPartial(m.Winner.Rec))
        {
            // 0.32.0 (partial-winner guard): only for a partial winner, so other JSON is unchanged
            o["winnerPartial"] = true;
            o["fieldsFrom"] = new JsonArray(m.FieldsFrom.Select(f => (JsonNode)f).ToArray());
            if (m.InPart.Count > 0)   // 0.36.0
                o["heldInPart"] = new JsonArray(m.InPart.Select(h => (JsonNode)new JsonObject
                {
                    ["field"] = h.Field, ["plugin"] = m.Copies[h.At].Plugin.FileName, ["leavesOut"] = h.Text, ["heldBy"] = m.Copies[h.From].Plugin.FileName,
                }).ToArray());
        }
        if (m.Unused.Count > 0)   // 0.38.0: only when there is one
            o["unusedScriptProperties"] = new JsonArray(m.Unused.Select(x => (JsonNode)UnusedJson(x.Value, m.Copies[x.Copy].Plugin.FileName)).ToArray());
        if (m.NotRead.Count > 0)   // 0.38.0: only when there is one
            o["componentsNotRead"] = new JsonArray(m.NotRead.Select(n => (JsonNode)new JsonObject
            {
                ["component"] = n.Component, ["plugins"] = new JsonArray(n.Plugins.Select(p => (JsonNode)p).ToArray()),
            }).ToArray());
        if (m.Tree != null)
        {
            // --full (0.20.0): only with the flag, so the JSON without it is unchanged
            o["tree"] = FindTree.Json(m.Tree);
            if (m.TreeNotShown > 0) o["treeNotShown"] = m.TreeNotShown;
        }
        if (m.Lines != null) o["infos"] = TopicInfos.Json(m.Lines, m.TreeCut.All ? int.MaxValue : TopicInfos.MaxJson);   // --full on a topic (0.22.0)
        if (m.Stages != null) o["stages"] = FindStages.Json(m.Stages);   // --stages (0.30.0)
        if (m.StageEffects != null) o["stageEffects"] = StageEffects.Json(m.StageEffects);   // --stage-effects (0.36.1)
        if (m.StageChecks != null) o["stageChecks"] = StageUsers.Json(m.StageChecks, view?.MaxRefs ?? DefaultMax);   // --stage-checks (0.36.1)
        if (m.Odds != null) o["odds"] = ListOdds.Json(m.Odds);   // --odds (0.36.1)
        if (m.TemplateChain != null) o["templateChain"] = TemplateChain.Json(m.TemplateChain, view?.MaxRefs ?? DefaultMax);   // --template-chain (0.36.1)
        if (m.NpcNames != null) o["npcNames"] = TemplateChain.Json(m.NpcNames, view?.MaxRefs ?? DefaultMax);   // --npc-names (0.36.1)
        if (m.Layout != null) o["layout"] = RecordLayouts.Json(m.Layout);   // --layout (0.22.0)
        var cut = m.FieldCut.Fresh();
        if (m.Lists is { } l)   // --compare (0.38.1)
            o["compare"] = new JsonObject { ["compared"] = l.Problem == null, ["complete"] = l.Complete, ["equal"] = l.Equal, ["lists"] = ListCompare.Json(l) };
        if (m.Pair is { } pair)   // --every-field (0.43.0)
            o["compare"] = new JsonObject { ["compared"] = pair.Problem == null, ["complete"] = pair.Complete, ["equal"] = pair.Complete && pair.Differ.Count == 0, ["fields"] = FindPair.Json(pair, view?.SameValues == true) };
        if (m.RawDiff != null) o["rawDiff"] = RawDiffs.Json(m.RawDiff, m.FieldCut);   // --raw-diff (0.31.0)
        if (m.Navmesh != null) o["navmesh"] = Navmeshes.Json(m.Navmesh, m.FieldCut);   // --navmesh (0.31.0)
        if (m.Versions != null) o["versions"] = RecordVersions.Json(m.Versions, m.TypesDiffer, cut);   // --versions (0.20.0)
        if (m.Refs != null) o["refs"] = RecordRefs.Json(m.Refs, view?.MaxRefs ?? DefaultMax);   // --refs (0.20.0)
        // 0.37.1: what is cut short in this object, and how to see it; only when something is
        var values = m.FieldCut.Values + m.TreeCut.Values + cut.Values;
        var lists = new JsonObject();
        foreach (var (f, es) in m.Entries) if (es.Total > es.List.Count) lists[f] = es.Total - es.List.Count;
        if (values > 0 || lists.Count > 0 || m.TreeNotShown > 0 || m.Versions?.Any(v => v.NotShown > 0) == true
            || new[] { "infos", "layout", "rawDiff" }.Any(k => o[k]?["notShown"] != null) || o["navmesh"]?["entriesNotShown"] != null)
            o["cutShort"] = new JsonObject { ["values"] = values, ["entriesNotShown"] = lists, ["seeAll"] = $"{m.FieldCut.Shows} everything" };
        return o;
    }
}
