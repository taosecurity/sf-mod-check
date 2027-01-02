// `sf-mod-check edit` (0.25.0), plan step 5: the command line, the text report and --json around EditProof.Run
// (EditCommand.cs). Design: NOTES.md, "## 0.25.0 (SmcDialogue)", "Step 1 design".
//   sf-mod-check edit <plugin> --out <new.esm> [--drop-master <name>] [--add-master <name>]... [--sort-masters] [--compact light|medium] [--renumber <from>] [--change-id <record>=<new ID>]... [--set-light|--set-medium|--clear-light|--clear-medium] [--set-esm|--clear-esm] [--set-author <text>] [--set-description <text>]
//                     [--set-text <record> --text "<text>" [--response N]]... [--import-text <table>] [--rename-editorids <old>=<new>] [--restore-names] [--fix-lists] [--rebuild-onam] [--persistent on|off <reference>]... [--redirect <old>=<new>]... [--unlink-injected <plugin>] [--new-record <type>=<EditorID>]... [--remove <record>]... [--with-children] [--data <dir>] [--masters-dir <dir>]...
//                     [--type <type> [--where "<filter>"]... [--set "<field>=<value>"|"<field>*=<number>" [--round nearest|down|up] [--min <n>] [--max <n>]]... [--set-raw "<subrecord>=<hex>"]... [--clear "<field>"]... [--add-row "<list>"|"<list>=<row>"]... [--remove-row "<list>[<row>]"]... [--move-row "<list>[<row>]=<place>"]... [--copy-field "<field>=<record>"]... [--add-to "<list>=<record>"]... [--remove-from "<list>=<record>"]... [--import-table <table>] [--remove-chosen] [--as-overrides] [--preview]]
//                     [--json] [--quiet] [--verbose|--log <file>]
// Exit 0 = kept, 1 = a proof failed (the new file deleted), 2 = refused or couldn't run.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;

namespace SfModCheck;

/// <summary>The edit command's arguments, as parsed.</summary>
public sealed class EditArgs
{
    public string Input = "";
    public string? Out;
    public EditPlan Plan = new();
    public string DataDir = DataFolder.Default;
    public bool DataGiven;
    public List<string> MastersDirs = [];
    public bool Json, Quiet, Verbose;
    public string? Log;
}

public static class EditCommand
{
    public const string Usage =
        "usage: sf-mod-check edit <plugin> --out <new plugin> [--drop-master <master>]\n" +
        "                         [--set-light | --set-medium | --clear-light | --clear-medium] [--set-esm | --clear-esm]\n" +
        "                         [--set-author \"<name>\"] [--set-description \"<text>\"] [--new-record \"<type>=<EditorID>\"]...\n" +
        "                         [--add-master <master>]... [--sort-masters] [--compact light|medium] [--renumber <from>]\n" +
        "                         [--change-id <record>=<new ID>]... [--rebuild-onam]\n" +
        "                         [--set-text <INFO or MESG> --text \"<new text>\" [--response <n>]]... [--import-text <table>]\n" +
        "                         [--rename-editorids <old>=<new>] [--restore-names] [--fix-lists] [--persistent on|off <reference>]... [--make-partial <record>]...\n" +
        "                         [--redirect <old>=<new>]... [--unlink-injected <plugin>] [--remove <record>]... [--with-children]\n" +
        "                         [--type <type> [--where \"<filter>\"]... [--set \"<field>=<value>\"]...\n" +
        "                          [--set \"<field>*=<number>\" [--round nearest|down|up] [--min <number>] [--max <number>]]...\n" +
        "                          [--import-table <table>] [--remove-chosen] [--set-raw \"<subrecord>=<hex>\"]...\n" +
        "                          [--clear \"<field>\"]... [--add-row \"<list>\" | --add-row \"<list>=<row>\"]... [--remove-row \"<list>[<row>]\"]...\n" +
        "                          [--move-row \"<list>[<row>]=<place>\"]... [--copy-field \"<field>=<record>\"]...\n" +
        "                          [--add-to \"<list>=<record>\"]... [--remove-from \"<list>=<record>\"]... [--as-overrides] [--preview]]\n" +
        "                         [--data <Data folder>] [--masters-dir <folder>]... [--json] [--quiet] [--verbose] [--log <file>]\n" +
        "  Makes a few safe changes to a finished plugin and writes them to a NEW file. The plugin itself is never changed.\n" +
        "  The new file is kept only when three proofs pass on it: diff (only the intended changes), gap (no new loss) and\n" +
        "  check (no new ERROR). Otherwise it is deleted, and the proof that failed says why.\n" +
        "  --out          the new plugin file; it must not exist yet, and it can't be the input or named like one of its\n" +
        "                 masters. An .esl name needs a light plugin (the game loads every .esl as light), and an .esl\n" +
        "                 input without the light flag needs an .esl --out or --set-light. A new name gives a WARNING when\n" +
        "                 the plugin is localized or has \"<name> - *.ba2\" archives beside it: the game finds both by the\n" +
        "                 plugin's name, so copy or rename them to match, or give the new file the original's name.\n" +
        "  --drop-master  remove a master the plugin doesn't use (the FormIDs after it are renumbered); refused if anything uses it,\n" +
        "                 also a condition. A number that only looks like a FormID is left alone (and the report counts it). Refused\n" +
        "                 when a number that may be a link would change, or sits in bytes that nobody reads.\n" +
        "  --add-master   put another plugin at the end of the master list, by its file name. Repeat it for more. The plugin's own\n" +
        "                 FormIDs are renumbered when they come after it. Refused when it isn't found, is a master already, or needs\n" +
        "                 this plugin itself. Its own masters aren't added with it.\n" +
        "  --sort-masters put the master list in order: the files the game always loads first, then the others as they are, with each\n" +
        "                 one after its own masters. This is the order `check` asks for; the game itself goes by your load order.\n" +
        "                 With --add-master, the new masters are sorted too. FormIDs that change are renumbered, and a link that\n" +
        "                 would change where edit can't place it is refused. Neither goes in one run with --drop-master or --remove.\n" +
        "  --compact      light or medium: give the plugin's own records outside that type's range (000800 to 000FFF, or to 00FFFF) the\n" +
        "                 lowest free IDs in it. The others keep theirs, and so do overrides. Every link in the plugin follows. It doesn't\n" +
        "                 set the flag: --compact light --set-light in one run makes a light plugin, and --compact medium --set-medium\n" +
        "                 a medium one.\n" +
        "  --renumber     give all the plugin's own records new IDs from this one on (hex, 000800 or more), in the order they have.\n" +
        "                 A save, another plugin or a script that uses an old ID loses the record after either one, and a WARNING says so,\n" +
        "                 with the files that need a new name too. Neither goes in one run with the other options that change the\n" +
        "                 master list or remove records. A link that would change where edit can't place it is refused.\n" +
        "  --change-id    give one record a new ID: MyMod_Sword=000900 for one of the plugin's own, or MyMod_Sword=0ABCDE:Starfield.esm\n" +
        "                 for one in a master's range, which makes it a record that this plugin puts there. The record is an EditorID,\n" +
        "                 a FormKey or a console FormID, and every link in the plugin follows. Refused when the plugin or a master has a\n" +
        "                 record with that ID, and for an override, which keeps the ID of the record it changes. The master's file isn't\n" +
        "                 changed. The same option puts such a record back into the plugin's own range. The WARNINGs of --renumber\n" +
        "                 count here too. Repeat it for more records.\n" +
        "  --set-light    set the light flag; refused unless the plugin is full and its own records are 000800 to 000FFF\n" +
        "  --set-medium   set the medium flag; refused unless the plugin is full and its own records are 000800 to 00FFFF\n" +
        "  --clear-light  make a light plugin a full one. Its own FormIDs are written in the full form then, in links too; refused when\n" +
        "                 a link would change where edit can't place it, and for a plugin with records below 000800. A WARNING says\n" +
        "                 what the new type does to plugins that have this one as a master.\n" +
        "  --clear-medium make a medium plugin a full one. FormIDs that are written in the medium form get the full one, in links too;\n" +
        "                 refused when a link would change where edit can't place it. A WARNING says what the new type does to plugins\n" +
        "                 that have this one as a master, here and with --set-medium.\n" +
        "  --set-esm      set the master flag (ESM), and bring the header's ONAM list up to date\n" +
        "  --clear-esm    clear the master flag. The ONAM list stays, and is brought up to date, because nobody has tested how the game\n" +
        "                 loads an .esm or .esp file without the flag: a WARNING says so. In one run each of the two goes only with --set-light,\n" +
        "                 --set-medium, --set-author, --set-description, --set-text and --rename-editorids.\n" +
        "  --set-author   the author's name in the plugin's header: --set-author \"My Name\". An empty text (\"\") takes the old one out.\n" +
        "  --set-description  the description in the plugin's header: --set-description \"Adds one rifle.\". An empty text\n" +
        "                 (\"\") takes the old one out.\n" +
        "  --set-text     replace one line's text: an INFO's response text (NAM1) or a MESG's description (DESC), named by\n" +
        "                 EditorID, FormKey (000801:MyMod.esm) or console FormID. Give the new text with --text after it,\n" +
        "                 and --response <n> for an INFO's other responses (numbered from 1, as `find --full` shows them).\n" +
        "                 Repeat --set-text for more records (one line per record in a run). A localized plugin is\n" +
        "                 refused (its text is in .STRINGS files). The text is stored in Windows-1252, as the Creation Kit does,\n" +
        "                 or as UTF-8 with a WARNING when a letter isn't in there.\n" +
        "  --import-text  put a translation into the plugin: a table that `text --export` wrote, with its Translation column filled in.\n" +
        "                 It can come back from a spreadsheet as CSV UTF-8 or Unicode Text. A row without a translation changes nothing.\n" +
        "                 Refused when a row's record, field or original text isn't the plugin's any more; the message names the line.\n" +
        "                 The texts are stored as Windows-1252, or all as UTF-8 with a WARNING when a letter needs it. A localized\n" +
        "                 plugin is refused. In one run it goes only with --set-light, --set-medium,\n" +
        "                 --set-author, --set-description and --rename-editorids.\n" +
        "  --rename-editorids  rename the plugin's own records: Old_=New_ replaces Old_ with New_ wherever an EditorID has it,\n" +
        "                 and =New_ puts New_ in front of every one. Capitals count. A name that has the new text already is left\n" +
        "                 alone. Overrides and game settings keep their names. Refused when a new name is taken in the plugin or\n" +
        "                 a master. Scripts, FormIDs and other plugins' links don't change, but a WARNING names each record that\n" +
        "                 something finds by its EditorID: a voice type, a worldspace, an AVMD record.\n" +
        "                 Console commands and batch files that use an old name need the new one.\n" +
        "  --restore-names  give each record the plugin overrides the name (FULL) its master has again. The last master of the list that has\n" +
        "                 the record counts. A localized master, such as Starfield.esm, gives its English names. A WARNING names each\n" +
        "                 override that has a name where the master has none, or the other way round; it stays as it is. A localized\n" +
        "                 plugin is refused (its names are in .STRINGS files).\n" +
        "  --fix-lists    take out of the plugin's form lists, leveled lists, containers and NPCs' items each entry whose record doesn't\n" +
        "                 exist, which `check` reports as an ERROR. An entry's conditions go with it, and the entries after it move up one\n" +
        "                 place. In the properties of a script such an entry becomes none and keeps its place. --fix-lists and\n" +
        "                 --restore-names don't go in one run with --persistent, --redirect, --remove or the options that change the master\n" +
        "                 list or the FormIDs.\n" +
        "  --rebuild-onam write the header's ONAM list again from the plugin's records. In a plugin with the master flag, the game ignores\n" +
        "                 changes to a master's temporary references that aren't in that list. Changed navmeshes, topics, lines, scenes and\n" +
        "                 dialogue branches of a full or medium master go in it too. Refused when the list is right already. In one run it\n" +
        "                 goes only with --set-light, --set-medium, --set-author, --set-description, --set-text and\n" +
        "                 --rename-editorids.\n" +
        "  --make-partial  make this override a partial form, which sets only the fields that it changes; the game takes the others from\n" +
        "                 the plugins before it. It takes interior cells, locations, quests and worldspaces, because the official plugins\n" +
        "                 have partial forms of those and no others, and it may change only what theirs do: a location's own lists and\n" +
        "                 its properties, a worldspace's outer bounds, and nothing in a cell or a quest. Any other change in the record refuses\n" +
        "                 the run, and so does a field that the record lacks and its master has, except the lists that only a\n" +
        "                 location's own plugin holds. Repeat it for more records. In one run it goes only with --set-light,\n" +
        "                 --set-medium, --set-author and --set-description.\n" +
        "  --persistent   on or off, then a placed reference: set or clear its persistent flag and move it to the group that goes with\n" +
        "                 the flag. Outside, a persistent reference goes under the world's persistent cell, which is copied from the\n" +
        "                 master when the plugin doesn't have it, and a temporary one under the cell at its position, which the plugin\n" +
        "                 must have. A reference that is persistent in a master can't be made temporary. A WARNING names what links to a\n" +
        "                 reference that is temporary now and may need a persistent one, such as a quest's alias. Repeat it for more\n" +
        "                 references. In one run it goes only with --set-light, --set-medium, --set-author, --set-description, --set-text and\n" +
        "                 --rename-editorids.\n" +
        "  --redirect     make what links to one record link to another of the same type: each is an EditorID, a FormKey or a console\n" +
        "                 FormID, and can be a master's record. Repeat it for more. Both records stay, and so do the links in the old\n" +
        "                 one and in what belongs to it. Only this plugin's records change. A WARNING\n" +
        "                 names each place that keeps the old record. Not in one run with --remove or the options that\n" +
        "                 renumber: to replace a record, run --redirect first, then --remove on the new file.\n" +
        "                 The old record can be one that doesn't exist, named by its FormKey: this repairs the broken links to it. The\n" +
        "                 new one must then be of a type that each field with such a link takes, and one of them must say which.\n" +
        "  --unlink-injected\n" +
        "                 take out the links to records that this other plugin put into the range of one of this plugin's masters. Without\n" +
        "                 the other plugin they are broken links. It takes out entries of the lists that --remove-from knows and optional\n" +
        "                 links that have a field of their own; any other link to such a record refuses the run, and the message names it.\n" +
        "                 The report gives the `copy` command that keeps the records as they were in the other plugin. In one run it goes\n" +
        "                 only with --set-light, --set-medium, --set-author and --set-description.\n" +
        "  --new-record   make a record from nothing: \"MESG=MyMod_Hello\" is a new message with that EditorID. The types are MESG, FLST,\n" +
        "                 GLOB, KYWD, COBJ, MISC, LVLI and LMSW. It gets the plugin's next free FormID. --type, --where and --set can\n" +
        "                 choose and fill it in the same run. Repeat it for more records. " + NewRecord.NotTried + "\n" +
        "  --remove       take a record out of the plugin, named by EditorID, FormKey or console FormID. Repeat it for more\n" +
        "                 records. Without an override, the game uses the master's record again. Refused while a record that stays\n" +
        "                 links to a new record that would go; the message names it. Not in one run with --drop-master. A save or\n" +
        "                 another plugin that uses a removed new record loses it, and a WARNING says so.\n" +
        "  --with-children also remove everything that belongs to a cell, worldspace, quest or topic named with --remove;\n" +
        "                 without it, one that has records of its own is refused\n" +
        "  --set          give a field one value in every chosen record: \"Weight=2.5\", \"Name=New name\", \"Race=MyMod_Race\". Fields have\n" +
        "                 the names that --where uses, with a dot for a part of one (an NPC's Weight.Thin). It changes\n" +
        "                 numbers, texts, links to one record, named values (\"SoundLevel=Loud\"), \"true\" or \"false\", file paths\n" +
        "                 (\"Model.File=MyMod\\Cup.nif\", stored as given; the file isn't looked for) and a whole set of flags (\"Flags=0x30\").\n" +
        "                 A named value or a flag can be given as its number. Its name is taken only when it is proven for Starfield;\n" +
        "                 the refusal of another name gives the number. A place takes its numbers with commas (\"Position=1.5, 2, 3\"), a\n" +
        "                 color red, green and blue (\"Color=255, 128, 0\"), a percentage \"25%\" or \"0.25\", and raw bytes hex (\"01 08\").\n" +
        "                 In a list, say which row is meant, as find --full counts them: \"Aliases[2].Name=New\", the last one with\n" +
        "                 \"Aliases[last].Name=New\", or the only one with a value, \"Aliases[Name=Old].Name=New\". A record that doesn't\n" +
        "                 have the field yet gets it. A localized plugin's translated texts can be set only with --as-overrides.\n" +
        "                 \"EditorID=MyMod_NewName\" gives one record a new name.\n" +
        "                 The parts of a condition are Function, First, Second, Third, Value, Operator, RunOn, Reference and Or:\n" +
        "                 \"Conditions[0].Value=1\", \"Conditions[0].First=alias 3\". Another function takes other parameters, so set them\n" +
        "                 after it: --set \"Conditions[0].Function=GetIsID\" --set \"Conditions[0].First=MyMod_Cup\"\n" +
        "                 Packed data (REFL, ReflectionDiff, a component's PCCC or PTCL) goes on by the names that find --full prints:\n" +
        "                 \"REFL.Entries[0].OverrideMaterialPath=Items\\MyMod\\Blue.mat\". --clear and the options for rows do too.\n" +
        "                 With a sign before the =, the new value is worked out from the old one: \"AttackDamage*=1.2\", \"Value/=2\",\n" +
        "                 \"Weight+=0.5\" or \"Weight-=0.5\". A record that doesn't have the field is left out and counted.\n" +
        "  --round        nearest, down or up: make the result of the --set before it a whole number. Without it, a result with\n" +
        "                 decimals is refused in a field of whole numbers.\n" +
        "  --min, --max   the lowest and the highest result of the --set before them. In a share, such as Entries[0].ChanceNone,\n" +
        "                 \"=0.3\" means 30%, but the numbers of +=, -=, --min and --max count in percent: \"+=5\" makes 30% of 25%.\n" +
        "  --import-table give records the values of a table that `find --plugin <plugin> --type <type> --fields <fields>\n" +
        "                 --export <new table>` wrote and you changed in a spreadsheet. Save it there as CSV UTF-8 or Unicode Text.\n" +
        "                 The FormKey column says which record a row is for. One wrong row stops the run, and the message names its line.\n" +
        "  --remove-chosen  take out every record that --type and --where choose. It is refused for the same reasons as --remove.\n" +
        "  --set-raw      give one stored subrecord new bytes, in hex: \"MDOB=01 08 00 00\". DNAM[1] is the second DNAM of the record. A\n" +
        "                 WARNING says that sf-mod-check can't tell what the bytes mean.\n" +
        "  --clear        take a field out of every chosen record: \"SharedDialog\". A link that must stay is set to none.\n" +
        "  --add-row      add an empty row to the end of a list, or a copy of a row: \"ConstructableComponents=[0]\"\n" +
        "  --remove-row   take one row out of a list: \"Entries[3]\"\n" +
        "  --move-row     move a row of a list to another place, counted from 0, or to last: \"Conditions[3]=0\"\n" +
        "  --copy-field   give the chosen records a field as another record has it: \"VirtualMachineAdapter=MyMod_Door01\"\n" +
        "  --add-to       add a record to the end of a list in every chosen record: \"Keywords=MyMod_Keyword\". The lists are Keywords,\n" +
        "                 AttachParentSlots, ForcedLocations, AdditionalRaces (ARMA), Items (FLST and OTFT), and an NPC's HeadParts,\n" +
        "                 ActorEffect and Packages; a race has ActorEffect too. A record that has the entry already isn't changed.\n" +
        "                 It also sets one flag and leaves the others as they are: \"Flags=Essential\", or its number, \"Flags=0x2\".\n" +
        "                 A flag in the record's header: \"MajorRecordFlagsRaw=Initially Disabled\", or its number.\n" +
        "  --remove-from  take a record out of such a list. In a form list, the entry's conditions go with it. Or take out\n" +
        "                 one flag: \"Flags=Essential\".\n" +
        "  --type         the type of the records these options change, for example MISC. Only records that the plugin itself holds are\n" +
        "                 changed, new ones and overrides. Navmeshes can only be removed.\n" +
        "  --where        change only the records that match this filter, for example \"Weight = 0\". It works as in `find`.\n" +
        "                 \"FormKey = 000800:MyMod.esm\" and \"EditorID = MyMod_Cup\" choose one record.\n" +
        "                 Repeat it to narrow the records down.\n" +
        "  --as-overrides write only the records that change, as overrides in a new plugin with this one as a master, the way `copy`\n" +
        "                 does. The new plugin gets the masters it needs. From a localized plugin, such as Starfield.esm, it holds the\n" +
        "                 records' English texts itself. A record with a text that isn't in the English string tables is refused.\n" +
        "  --preview      list every record that would change, with its old and new value, or go, and write nothing; --out isn't\n" +
        "                 needed then.\n" +
        "                 These options go in one run only with --as-overrides, --new-record, --set-light,\n" +
        "                 --set-medium, --set-author and --set-description. --remove and --with-children go with\n" +
        "                 --remove-chosen, also in a preview. Repeat an option for more changes;\n" +
        "                 they are made in the order of the command line. All --add-to and --remove-from options for one list\n" +
        "                 are made together, where the first of them stands.\n" +
        "  --data         the game's Data folder, for the masters (default: Steam's usual folder)\n" +
        "  --masters-dir  look for masters here first (default: the plugin's own folder), then in the Data folder\n" +
        "  --json         print one JSON object: the edits, each proof's result, the warnings and whether the new file was kept\n" +
        "  --quiet        leave out the tool's name and version line\n" +
        "  --verbose      also print the log (each step and proof in detail) to stderr\n" +
        "  --log <file>   write that log to a file, for a bug report\n" +
        "Exit 0 = the new file was kept (or a preview was made), 1 = a proof failed (nothing kept), 2 = refused or could not run.";

    public const string Example = "sf-mod-check edit MyMod.esm --out MyMod-fixed.esm --set-light";
    const string Tool = "sf-mod-check edit";
    const string TextExample = "--set-text MyMod_GreetingInfo --text \"The new line.\"";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static readonly CommandSpec Spec = new("edit", "Make a few safe changes to a finished plugin, in a new file.")
    {
        Help = "Removes an unused master, adds or sorts masters, gives the plugin's own records new FormIDs, gives one record a new FormID, also in a master's range, sets or clears the light, the medium and the master flag, sets the header's author and description, makes simple records from nothing, replaces the text of dialogue lines and messages, puts in a translation, renames the plugin's own records, gives overrides their master's names again, takes broken entries out of " + ListFix.What + ", writes the header's ONAM list again, makes placed references persistent or temporary, makes overrides partial forms, redirects links from one record to another, takes out links to records that another plugin put into a master's range, changes a field or a list in many records at once, puts an edited table back in, or removes records. " +
               "Give at least one of --drop-master, --add-master, --sort-masters, --compact, --renumber, --change-id, --set-light, --set-medium, --clear-light, --clear-medium, --set-esm, --clear-esm, --set-author, --set-description, --set-text, --import-text, --rename-editorids, --restore-names, --fix-lists, --rebuild-onam, --persistent, --make-partial, --redirect, --unlink-injected, --set, --set-raw, --clear, --add-row, --remove-row, --move-row, --copy-field, --add-to, --remove-from, --import-table, --new-record, --remove and --remove-chosen. The new file is kept only when three proofs pass on it, and the plugin itself is never changed.",
        Arguments = [new("plugin", "The plugin to read. It is never changed.", Accepts.Plugin) { Required = true }],
        Options =
        [
            new("--out", "The new plugin file. It must not exist yet, its folder must exist, and it can't have the name of one of the plugin's masters.", Accepts.Plugin)
                { What = "the new plugin's file name", Example = "MyMod-fixed.esm", ValueName = "new plugin", Output = true },
            new("--drop-master", "Remove this master, given by its file name. It is refused when the plugin still uses anything from it.", Accepts.Text)
                { What = "the master's file name", Example = "UnusedMaster.esm", ValueName = "master's file name", Excludes = EditPairs.Excludes("--drop-master") },
            new(MasterList.Add, "Put this plugin at the end of the master list, given by its file name. The FormIDs that change are renumbered. " +
                "It is refused when it isn't found, is a master already, or needs the plugin itself.", Accepts.Text)
                { What = "the new master's file name", Example = "OtherMod.esm", ValueName = "master's file name", Repeatable = true, Excludes = EditPairs.Excludes(MasterList.Add) },
            new(MasterList.Sort, "Put the master list in order: the files the game always loads first, then the others as they are, with each one after its own masters. " +
                "The FormIDs that change are renumbered. It is refused when the list is in order already.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(MasterList.Sort) },
            new(FormIdChange.Compact, "Give the plugin's own records outside the range of a light or medium plugin the lowest free IDs in it. The others keep theirs, and every link in the plugin follows. " +
                "It doesn't set the flag; --set-light or --set-medium can do that in the same run. A save, another plugin or a script that uses an old ID loses the record.", Accepts.Choice)
            {
                What = "light or medium", Example = "light", Excludes = EditPairs.Excludes(FormIdChange.Compact),
                Choices = [new("light", "IDs 000800 to 000FFF, up to 2,048 records."), new("medium", "IDs 000800 to 00FFFF, up to 63,488 records.")],
            },
            new(FormIdChange.Renumber, "Give all the plugin's own records new IDs from this one on, in the order they have. The ID is in hex, 000800 or more. Every link in the plugin follows. " +
                "A save, another plugin or a script that uses an old ID loses the record.", Accepts.Text)
                { What = "the first new ID in hex", Example = "001000", ValueName = "from", Excludes = EditPairs.Excludes(FormIdChange.Renumber) },
            new(ChangeId.Option, "Give one record a new ID, of the plugin's own or, with the master's file name after a colon, in that master's range. Every link in the plugin follows, and the master's file isn't changed. " +
                "It is refused when the plugin or a master has a record with that ID, and for an override. A save, another plugin or a script that uses the old ID loses the record.", Accepts.Text)
                { What = "<record>=<new ID>, or <record>=<new ID>:<master>", Example = "MyMod_Sword=000900", ValueName = "record=new ID", Repeatable = true, Excludes = EditPairs.Excludes(ChangeId.Option) },
            new("--set-light", "Set the light flag. It is refused unless the plugin is a full one and its own records are 000800 to 000FFF.", Accepts.Switch)
                { Excludes = EditPairs.Excludes("--set-light") },
            new(FormIdChange.SetMedium, "Set the medium flag. It is refused unless the plugin is a full one and its own records are 000800 to 00FFFF. A WARNING says what the new type does to plugins that have this one as a master.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(FormIdChange.SetMedium) },
            new(FormIdChange.ClearMedium, "Make a medium plugin a full one. FormIDs that are written in the medium form get the full one, in links too, and it is refused when a link would change where edit can't place it.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(FormIdChange.ClearMedium) },
            new(HeaderEdit.ClearLight, "Make a light plugin a full one. Its own FormIDs are written in the full form then, in links too, and it is refused when a link would change where edit can't place it.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(HeaderEdit.ClearLight) },
            new(HeaderEdit.SetEsm, "Set the master flag (ESM), and bring the header's ONAM list up to date.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(HeaderEdit.SetEsm) },
            new(HeaderEdit.ClearEsm, "Clear the master flag (ESM), and bring the header's ONAM list, which stays, up to date. Nobody has tested how the game loads an .esm or .esp file without the flag, and a WARNING says so.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(HeaderEdit.ClearEsm) },
            new(HeaderEdit.SetAuthor, "Give the plugin's header this author. An empty text takes the old one out.", Accepts.Text)
                { What = "the author's name", Example = "\"My Name\"", ValueName = "name", Excludes = EditPairs.Excludes(HeaderEdit.SetAuthor) },
            new(HeaderEdit.SetDescription, "Give the plugin's header this description. An empty text takes the old one out.", Accepts.Text)
                { What = "the description in quotes", Example = "\"Adds one rifle.\"", ValueName = "text", Excludes = EditPairs.Excludes(HeaderEdit.SetDescription) },
            new("--set-text", "Replace the text of this dialogue line (INFO) or message (MESG). A localized plugin is refused.", Accepts.Record)
            {
                What = "the INFO or MESG to change (EditorID, FormKey or console FormID)", Example = "MyMod_GreetingInfo --text \"The new line.\"",
                RecordTypes = ["INFO", "MESG"], Repeatable = true, Excludes = EditPairs.Excludes("--set-text"),
            },
            new("--text", "The new text. It is taken as it is, so it can start with dashes, and an empty text empties the line.", Accepts.Text)
                { What = "the new text in quotes", Example = "\"The new line.\"", BelongsTo = "--set-text", Required = true },
            new("--response", "Which response of an INFO to change, counted from 1. A message has only one text.", Accepts.Integer)
                { What = "a response number (from 1)", Example = "2", BelongsTo = "--set-text", Minimum = 1, Default = "1" },
            new(TextImport.Option, "Put the translations of a table that text --export wrote into the plugin. A row without a translation changes nothing. It is refused when a row's text isn't in the plugin any more. A localized plugin is refused.", Accepts.File)
            {
                What = "a table of texts, with the Translation column filled in", Example = "MyMod-texts.tsv", ValueName = "table",
                Excludes = EditPairs.Excludes(TextImport.Option),
            },
            new(EditorIdRename.Option, "Rename the plugin's own records. Old_=New_ replaces Old_ with New_ wherever an EditorID has it, and =New_ puts New_ in front of every EditorID. " +
                "Overrides and game settings keep their names. It is refused when a new name is taken in the plugin or a master.", Accepts.Text)
                { What = "<old>=<new>, or =<prefix>", Example = "Old_=New_", ValueName = "old=new", Excludes = EditPairs.Excludes(EditorIdRename.Option) },
            new(NameRestore.Option, "Give each record the plugin overrides the name (FULL) its master has again, from the last master of the list that has the record. A localized master gives its English names. " +
                "Only a name that both have is changed; a WARNING says where only one has one. A localized plugin is refused.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(NameRestore.Option) },
            new(FormListFix.Option, "Take out of the plugin's form lists, leveled lists, containers and NPCs' items each entry whose record doesn't exist, which check reports as an ERROR. The entry's conditions go with it, and the entries after it move up one place. " +
                "In the properties of a script such an entry becomes none and keeps its place. It is refused when there is no such entry.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(FormListFix.Option) },
            new(OnamList.Option, "Write the header's ONAM list again from the plugin's records. In a plugin with the master flag, the game ignores changes to a master's temporary references that aren't in that list. " +
                "It is refused when the list is right already, or when the plugin has no master flag.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(OnamList.Option) },
            new(PersistentFlag.Option, "Set or clear a placed reference's persistent flag, and move the reference to the group that goes with it. Outside, a persistent reference goes under the world's persistent cell, which is copied from the master when the plugin doesn't have it, and a temporary one under the cell at its position. " +
                "It is refused when the reference has the flag already, and off is refused for one that is persistent in a master.", Accepts.Group)
            {
                What = "on or off, then a placed reference", Example = "on MyMod_DoorRef", Repeatable = true,
                Excludes = EditPairs.Excludes(PersistentFlag.Option),
                Parts =
                [
                    new("state", "Whether the reference is persistent after it.", Accepts.Choice) { Choices = [new("on", "Persistent: it is there also when its cell isn't loaded."), new("off", "Temporary: it is there only while its cell is loaded.")] },
                    new("reference", "The placed reference (EditorID, FormKey or console FormID).", Accepts.Record) { RecordTypes = [.. Clean.RefSigs] },
                ],
            },
            new(MakePartial.Option, "Make this override a partial form, which sets only the fields that it changes and leaves the others to its master. It takes interior cells, locations, quests and worldspaces, as the official plugins do, " +
                "and refuses a change that no official partial form of the type makes.", Accepts.Record)
                { What = "a record the plugin overrides (EditorID or FormKey)", Example = "CityNewAtlantis", Repeatable = true, RecordTypes = [.. MakePartial.Types], Excludes = EditPairs.Excludes(MakePartial.Option) },
            new(LinkRedirect.Option, "Make what links to one record link to another of the same type. Each can be the plugin's own record or a master's. Both records stay, and so do the links in the old one and in what belongs to it. " +
                "Only this plugin's records change; a WARNING names each place that keeps the old record. The old record can be the FormKey of one that doesn't exist, which repairs the broken links to it.", Accepts.Text)
                { What = "<old>=<new>, each an EditorID, FormKey or console FormID", Example = "MyMod_OldSword=MyMod_NewSword", ValueName = "old=new", Repeatable = true, Excludes = EditPairs.Excludes(LinkRedirect.Option) },
            new(InjectedLinks.Option, "Take out the links to records that this other plugin, given by its file name, put into the range of one of this plugin's masters. The report gives the copy command that keeps the records as they were in the other plugin. " +
                "It is refused when a link to such a record is in a place it can't be taken out of; the message names it.", Accepts.Text)
                { What = "the other plugin's file name", Example = "OtherMod.esm", ValueName = "plugin's file name", Excludes = EditPairs.Excludes(InjectedLinks.Option) },
            new(NewRecord.Option, "Make a record of this type from nothing, with this EditorID and the plugin's next free FormID. The types are MESG, FLST, GLOB, KYWD, COBJ, MISC, LVLI and LMSW.", Accepts.Text)
                { What = "<type>=<EditorID>", Example = "\"MESG=MyMod_Hello\"", ValueName = "type=EditorID", Repeatable = true, Excludes = EditPairs.Excludes(NewRecord.Option) },
            new(RecordRemoval.Option, "Take this record out of the plugin, a new one or an override. It is refused while a record that stays links to a new record that would go. " +
                "A save or another plugin that uses a removed new record loses it.", Accepts.Record)
                { What = "a record to remove (EditorID, FormKey or console FormID)", Example = "MyMod_OldSword", Repeatable = true, Excludes = EditPairs.Excludes(RecordRemoval.Option) },
            new(RecordRemoval.WithChildren, "Also remove everything that belongs to a removed cell, worldspace, quest or topic: its placed objects and navmeshes, its cells, its topics, lines, scenes and branches. It goes with --remove or --remove-chosen.", Accepts.Switch),
            new(BulkEdit.Set, "Give this field this value in every chosen record: a number, a text, a link to a record, a named value, true or false, a file's path or a whole set of flags. Fields have the names that --where uses, and a row of a list is Aliases[2], Aliases[last] or Aliases[Name=MyAlias]. " +
                "A record that doesn't have the field yet gets it. It is refused when it can't be shown where the record stores the field. --type and --where choose the records.", Accepts.Text)
                { What = "<field>=<value>", Example = "\"Weight=2.5\"", ValueName = "field=value", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(BulkEdit.Set) },
            new(ValueMath.Round, "Make the result of the --set before it a whole number. That --set has a sign before its =, as in \"Value*=1.2\".", Accepts.Choice)
            {
                What = "nearest, down or up", Example = "nearest", BelongsTo = BulkEdit.Set,
                Choices = [new("nearest", "The nearest whole number."), new("down", "The next lower one."), new("up", "The next higher one.")],
            },
            new(ValueMath.Min, "The lowest result of the --set before it, which has a sign before its =.", Accepts.Number)
                { What = "a number", Example = "1", BelongsTo = BulkEdit.Set },
            new(ValueMath.Max, "The highest result of the --set before it, which has a sign before its =.", Accepts.Number)
                { What = "a number", Example = "200", BelongsTo = BulkEdit.Set },
            new(TableImport.Option, "Give records the values of a table that find --fields --export wrote, after you changed it in a spreadsheet. The FormKey column says which record a row is for. One wrong row stops the run.", Accepts.File)
                { What = "a table that find --fields --export wrote", Example = "weapons.tsv", ValueName = "table", Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(TableImport.Option) },
            new(RemoveChosen.Option, "Take out every record that --type and --where choose, new ones and overrides. It is refused for the same reasons as --remove.", Accepts.Switch)
                { Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(RemoveChosen.Option) },
            new(BulkEdit.SetRaw, "Give one stored subrecord of every chosen record these bytes, in hex, whole. DNAM[1] is the second DNAM. A WARNING says that sf-mod-check can't tell what the bytes mean.", Accepts.Text)
                { What = "<subrecord>=<hex>", Example = BulkEdit.ExampleOf(BulkEdit.SetRaw), ValueName = "subrecord=hex", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(BulkEdit.SetRaw) },
            new(ListRows.Clear, "Take this field out of every chosen record. A link that must stay is set to none.", Accepts.Text)
                { What = "<field>", Example = BulkEdit.ExampleOf(ListRows.Clear), ValueName = "field", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(ListRows.Clear) },
            new(ListRows.Add, "Add an empty row to the end of this list in every chosen record, or a copy of a row, such as [0] or [last].", Accepts.Text)
                { What = "<list> or <list>=<row>", Example = BulkEdit.ExampleOf(ListRows.Add), ValueName = "list", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(ListRows.Add) },
            new(ListRows.Remove, "Take this row out of a list in every chosen record. Rows count from 0, as find --full shows them.", Accepts.Text)
                { What = "<list>[<row>]", Example = BulkEdit.ExampleOf(ListRows.Remove), ValueName = "list[row]", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(ListRows.Remove) },
            new(ListRows.Move, "Move this row of a list to another place, counted from 0, in every chosen record.", Accepts.Text)
                { What = "<list>[<row>]=<place>", Example = BulkEdit.ExampleOf(ListRows.Move), ValueName = "list[row]=place", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(ListRows.Move) },
            new(CopyField.Option, "Give every chosen record this field as another record has it.", Accepts.Text)
                { What = "<field>=<record>", Example = BulkEdit.ExampleOf(CopyField.Option), ValueName = "field=record", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(CopyField.Option) },
            new(BulkEdit.AddTo, "Add this record to the end of a list in every chosen record, such as Keywords, a form list's Items or an armor addon's AdditionalRaces. Or set one flag of a set, by its name or number. A record that has the entry or the flag already stays as it is.", Accepts.Text)
                { What = "<list>=<record> or <field>=<flag>", Example = "\"Keywords=MyMod_Keyword\"", ValueName = "list=record", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(BulkEdit.AddTo) },
            new(BulkEdit.RemoveFrom, "Take this record out of a list in every chosen record. A form list's conditions for the entry go with it. Or take out one flag of a set. A record that doesn't have the entry or the flag stays as it is.", Accepts.Text)
                { What = "<list>=<record> or <field>=<flag>", Example = "\"Keywords=MyMod_Keyword\"", ValueName = "list=record", Repeatable = true, Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(BulkEdit.RemoveFrom) },
            new(BulkEdit.Type, "The type of the records that --set, --add-to, --remove-from, --import-table and the options for rows and fields change, or that --remove-chosen takes out. Only the ones the plugin itself holds are changed, new records and overrides.", Accepts.RecordType)
                { What = "a four-letter record type", Example = "MISC" },
            new(BulkEdit.Where, "Change only the records that match this filter, as find --where does. Give it again for more filters; a record must match them all.", Accepts.Text)
                { What = "a filter such as \"Weight = 0\"", Example = "\"Weight = 0\"", ValueName = "filter", Repeatable = true, Needs = [BulkEdit.Type] },
            new(BulkEdit.Overrides, "Write only the records that change, as overrides in a new plugin that has this one as a master. From a localized plugin, such as Starfield.esm, the new one holds the records' English texts itself.", Accepts.Switch)
                { Needs = [BulkEdit.Type], Excludes = EditPairs.Excludes(BulkEdit.Overrides) },
            new(BulkEdit.Preview, "List each record that would change, with its old and new value, and write nothing. It goes with --type or --new-record.", Accepts.Switch)
                { Excludes = EditPairs.Excludes(BulkEdit.Preview) },
            CommonOptions.Data with { Help = "The game's Data folder, for the masters. Without it, Steam's usual folder is used, or the plugin's own folder when Steam's has no Starfield.esm." },
            CommonOptions.MastersDir with { Help = "A folder to look for masters in before the Data folder. Without it, the plugin's own folder is searched first." },
            new("--json", "Print one JSON object: the edits, each proof's result, the warnings and whether the new file was kept.", Accepts.Switch),
            CommonOptions.Quiet,
            CommonOptions.Verbose,
            CommonOptions.Log with { Example = "edit-log.txt" },
        ],
        OneOf = [["--out", BulkEdit.Preview]],
        Writes = WriteKind.File,
        WritesTo = "--out",
        Preview = new(BulkEdit.Preview, WriteKind.Nothing),
        Returns =
        [
            new(OutputKind.Text, "stdout"),
            new(OutputKind.Json, "stdout") { With = ["--json"] },
            new(OutputKind.Plugin, "--out"),
        ],
        ExitCodes =
        [
            new(0, ExitResult.Ok, "The new file was kept, or a preview was made."),
            new(1, ExitResult.Failed, "A proof failed, so nothing was kept."),
            new(2, ExitResult.Failed, "It refused or could not run."),
        ],
    };

    /// <summary>edit's own option names: a --text followed by one of these is a missing text, not the text.</summary>
    static readonly HashSet<string> OptionNames = new(Spec.Options.Select(o => o.Name).Concat(["-h", "--help"]), StringComparer.OrdinalIgnoreCase);

    /// <summary>A header text that is an option's name was forgotten: the option takes the next argument as it is.</summary>
    static ArgProblem? Forgotten(string option, string v) => !OptionNames.Contains(v.Trim()) ? null
        : new($"{option} needs {Spec.Option(option)!.What} after it, but the next argument is the option {SafeText.OneLine(v.Trim())} (a text that is exactly an option's name can't be given).");

    /// <summary>The arguments, or null with an error text (exit 2), or null with help set.</summary>
    public static EditArgs? Parse(string[] a, out string? error, out bool help)
    {
        var o = new EditArgs();
        string? input = null;
        TextEdit? open = null;      // the last --set-text, until its --text comes
        bool lastHasResponse = false;
        var reader = new OptionReader(Spec);
        reader.Value("--out", v =>
        {
            if (o.Out != null) return new("give --out once: edit writes one new file.");
            o.Out = v;
            return null;
        });
        reader.Value("--drop-master", v =>
        {
            if (o.Plan.DropMaster != null)
                return new($"give --drop-master once per run (got {SafeText.OneLine(o.Plan.DropMaster)} and {SafeText.OneLine(v)}). Run edit again on the new file for the next one.");
            o.Plan.DropMaster = v.Trim();
            return null;
        });
        reader.Value(MasterList.Add, v => o.Plan.AddMasters.Add(v.Trim()));
        reader.Switch(MasterList.Sort, () => o.Plan.SortMasters = true);
        reader.Value(FormIdChange.Compact, v =>
        {
            if (o.Plan.Compact != null) return new($"give {FormIdChange.Compact} once: light or medium.");
            o.Plan.Compact = v.Trim().ToLowerInvariant() switch { "light" => Style.Light, "medium" => Style.Medium, _ => null };
            return o.Plan.Compact == null ? new($"{FormIdChange.Compact} takes light or medium, not \"{SafeText.OneLine(v)}\".") : null;
        });
        reader.Value(FormIdChange.Renumber, v =>
        {
            if (o.Plan.RenumberFrom != null) return new($"give {FormIdChange.Renumber} once: the first new ID.");
            o.Plan.RenumberFrom = FormIdChange.ParseFrom(v, out var wrong);
            return o.Plan.RenumberFrom == null ? new(wrong) : null;
        });
        reader.Value(ChangeId.Option, v =>
        {
            if (ChangeId.Parse(v, out var wrong) is not { } change) return new(wrong);
            o.Plan.ChangeIds.Add(change);
            return null;
        });
        reader.Switch("--set-light", () => o.Plan.SetLight = true);
        reader.Switch(FormIdChange.SetMedium, () => o.Plan.SetMedium = true);
        reader.Switch(HeaderEdit.ClearLight, () => o.Plan.ClearLight = true);
        reader.Switch(FormIdChange.ClearMedium, () => o.Plan.ClearMedium = true);
        reader.Switch(HeaderEdit.SetEsm, () => o.Plan.SetEsm = true);
        reader.Switch(HeaderEdit.ClearEsm, () => o.Plan.ClearEsm = true);
        reader.AsIs(HeaderEdit.SetAuthor, v => { o.Plan.Author = v; return Forgotten(HeaderEdit.SetAuthor, v); }, before: () => o.Plan.Author != null ? new($"give {HeaderEdit.SetAuthor} once: a plugin has one author text.") : null);
        reader.AsIs(HeaderEdit.SetDescription, v => { o.Plan.Description = v; return Forgotten(HeaderEdit.SetDescription, v); }, before: () => o.Plan.Description != null ? new($"give {HeaderEdit.SetDescription} once: a plugin has one description.") : null);
        reader.Value("--set-text", v =>
        {
            open = new TextEdit(v.Trim(), 1, "");
            lastHasResponse = false;
            return null;
        }, before: () => open != null ? new(NoText(open)) : null);
        reader.Value("--response", v =>
        {
            if (!int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                return new($"--response needs a whole number (responses are numbered from 1, as `find --full` shows them), not \"{SafeText.OneLine(v)}\".");
            if (open != null) open = open with { Response = n };
            else o.Plan.Texts[^1] = o.Plan.Texts[^1] with { Response = n };
            lastHasResponse = true;
            return null;
        }, before: () =>
            lastHasResponse ? new("give --response once for each --set-text.")
            : open == null && o.Plan.Texts.Count == 0
                ? new("--response belongs to a --set-text: give it after --set-text <record>, for example: --set-text MyMod_GreetingInfo --response 2 --text \"The new line.\"")
            : null);
        reader.AsIs("--text", v =>
        {
            if (OptionNames.Contains(v.Trim()))
                return new($"--text needs the new text after it, but the next argument is the option {SafeText.OneLine(v.Trim())}. Give the text in quotes, for example: {TextExample} (a line that is exactly an option name can't be given).");
            o.Plan.Texts.Add(open! with { Text = v });
            open = null;
            return null;
        }, before: () => open == null ? new($"--text belongs to a --set-text: give the record first, for example: {TextExample}") : null);
        reader.Value(EditorIdRename.Option, v =>
        {
            if (o.Plan.Rename != null)
                return new($"give {EditorIdRename.Option} once per run (got {SafeText.OneLine(o.Plan.Rename.ToString())} and {SafeText.OneLine(v)}). Run edit again on the new file for the next one.");
            o.Plan.Rename = EditorIdRename.Parse(v, out var wrong);
            return o.Plan.Rename == null ? new(wrong) : null;
        });
        reader.Value(TextImport.Option, v =>
        {
            if (o.Plan.ImportText != null) return new($"give {TextImport.Option} once per run (got {SafeText.OneLine(o.Plan.ImportText)} and {SafeText.OneLine(v)}). Run edit again on the new file for the next one.");
            if (v.Trim().Length == 0) return new($"{TextImport.Option} needs a table: the file that `sf-mod-check text <plugin> --export <file>` wrote, with its Translation column filled in.");
            o.Plan.ImportText = v;
            return null;
        });
        reader.Switch(NameRestore.Option, () => o.Plan.RestoreNames = true);
        reader.Switch(FormListFix.Option, () => o.Plan.FixLists = true);
        reader.Switch(OnamList.Option, () => o.Plan.RebuildOnam = true);
        reader.Value(MakePartial.Option, v => { o.Plan.MakePartial.Add(v.Trim()); });
        reader.Group(PersistentFlag.Option, v =>
        {
            if (v[0].Trim().ToLowerInvariant() is not ("on" or "off") and var state) return new($"{PersistentFlag.Option} takes on or off and then the reference, not \"{SafeText.OneLine(state)}\", for example: {PersistentFlag.Option} on MyMod_DoorRef.");
            o.Plan.Persistent.Add(new(v[0].Trim().Equals("on", StringComparison.OrdinalIgnoreCase), v[1].Trim()));
            return null;
        }, tooFew: new($"{PersistentFlag.Option} needs two values: on or off, and the reference, for example: {PersistentFlag.Option} on MyMod_DoorRef."));
        reader.Value(LinkRedirect.Option, v =>
        {
            if (RedirectNames.Parse(v, out var wrong) is not { } names) return new(wrong);
            o.Plan.Redirects.Add(names);
            return null;
        });
        reader.Value(InjectedLinks.Option, v =>
        {
            if (o.Plan.UnlinkInjected != null) return new($"give {InjectedLinks.Option} once per run (got {SafeText.OneLine(o.Plan.UnlinkInjected)} and {SafeText.OneLine(v)}). Run edit again on the new file for the next one.");
            o.Plan.UnlinkInjected = v.Trim();
            return null;
        });
        reader.Value(NewRecord.Option, v =>
        {
            if (NewRecordName.Parse(v, out var wrong) is not { } name) return new(wrong);
            o.Plan.NewRecords.Add(name);
            return null;
        });
        reader.Value(RecordRemoval.Option, v => o.Plan.Remove.Add(v.Trim()));
        reader.Switch(RecordRemoval.WithChildren, () => o.Plan.WithChildren = true);
        BulkPlan Bulk() => o.Plan.Bulk ??= new();
        foreach (var option in BulkEdit.Options)
            reader.Value(option, v =>
            {
                if (BulkChange.Parse(option, v, out var wrong) is not { } change) return new(wrong);
                Bulk().Changes.Add(change);
                return null;
            });
        // --round, --min and --max say more about the --set before them
        void Math(string option, Func<BulkChange, string?> has, Func<BulkChange, string, BulkChange> with, Func<string, string?> wrong)
        {
            BulkChange? Last() => o.Plan.Bulk?.Changes is [.., { Sign: not null } last] ? last : null;
            reader.Value(option, v =>
            {
                if (wrong(v.Trim()) is { } why) return new(why);
                Bulk().Changes[^1] = with(Last()!, v.Trim());
                return null;
            }, before: () => Last() is not { } set ? new($"{option} belongs to a {BulkEdit.Set} with a sign before its =: give it after that, for example: {BulkEdit.Set} {ValueMath.Example} {option} {Spec.Option(option)!.Example}")
                : has(set) != null ? new($"give {option} once for each {BulkEdit.Set}.") : null);
        }
        Math(ValueMath.Round, c => c.Round, (c, v) => c with { Round = v }, v => Spec.Option(ValueMath.Round)!.Choices.Any(x => x.Value == v) ? null : $"{ValueMath.Round} takes nearest, down or up, not \"{SafeText.OneLine(v)}\".");
        Math(ValueMath.Min, c => c.Min, (c, v) => c with { Min = v }, v => ValueMath.NotANumber(ValueMath.Min, v));
        Math(ValueMath.Max, c => c.Max, (c, v) => c with { Max = v }, v => ValueMath.NotANumber(ValueMath.Max, v));
        reader.Value(TableImport.Option, v =>
        {
            if (Bulk().Table is { } first) return new($"give {TableImport.Option} once per run (got {SafeText.OneLine(first)} and {SafeText.OneLine(v)}). Run edit again on the new file for the next one.");
            Bulk().Table = v;
            return null;
        });
        reader.Switch(RemoveChosen.Option, () => Bulk().RemoveChosen = true);
        reader.Value(BulkEdit.Type, v =>
        {
            if (Bulk().Type != null) return new($"give {BulkEdit.Type} once: the type of the records to change.");
            Bulk().Type = v;
            return null;
        });
        reader.Value(BulkEdit.Where, v => Bulk().Where.Add(v));
        reader.Switch(BulkEdit.Overrides, () => Bulk().Overrides = true);
        reader.Switch(BulkEdit.Preview, () => Bulk().Preview = true);
        reader.Value("--data", v => { o.DataDir = v; o.DataGiven = true; });
        reader.Value("--masters-dir", o.MastersDirs.Add);
        reader.Value("--log", v => { o.Log = v; });
        reader.Switch("--json", () => o.Json = true);
        reader.Switch("--quiet", () => o.Quiet = true);
        reader.Switch("--verbose", () => o.Verbose = true);
        reader.Argument(v =>
        {
            if (v.Trim().Length == 0) return new($"the plugin name is empty: give the plugin to edit, for example: {Example}");
            if (input != null)
                return new($"edit takes one plugin per run: got {SafeText.OneLine(input)} and {SafeText.OneLine(v)}. A path with spaces needs quotes around it, and new text goes after --text.");
            input = v;
            return null;
        });
        error = reader.Read(a, out help)?.Message;
        if (help || error != null) return null;
        if (open != null) { error = NoText(open); return null; }
        if (input == null) { error = $"give the plugin to edit, for example: {Example}"; return null; }
        if (o.Plan.WithChildren && o.Plan.Remove.Count == 0 && o.Plan.Bulk?.RemoveChosen != true) { error = $"{RecordRemoval.WithChildren} belongs to {RecordRemoval.Option} or {RemoveChosen.Option}: name the cell, worldspace, quest or topic to remove, for example: {RecordRemoval.Option} MyMod_OldQuest {RecordRemoval.WithChildren}"; return null; }
        if (EditPairs.Problem(o.Plan) is { } pair) { error = pair; return null; }
        if (o.Plan.NewRecords.Count > 0 && o.Plan.Bulk is { Preview: true, Type: null, Where.Count: 0, Overrides: false, Asks: false })
            (o.Plan.Bulk, o.Plan.OnlyAsk) = (null, true);   // a preview of the new records alone
        if (o.Plan.Bulk is { } bulk)
        {
            var example = $"{BulkEdit.Type} MISC {BulkEdit.Set} {BulkEdit.ExampleOf(BulkEdit.Set)}";
            if (!bulk.Asks)
            {
                var alone = bulk.Type != null ? BulkEdit.Type : bulk.Where.Count > 0 ? BulkEdit.Where : bulk.Overrides ? BulkEdit.Overrides : BulkEdit.Preview;
                error = $"{alone} goes with {BulkEdit.Set}, {BulkEdit.AddTo} or {BulkEdit.RemoveFrom}, or another option that changes a field or a row, or with {TableImport.Option} or {RemoveChosen.Option}: say what to change, for example: {example}";
                return null;
            }
            if (bulk.Type == null) { error = $"{(bulk.Changes.Count > 0 ? bulk.Changes[0].Option : bulk.Table != null ? TableImport.Option : RemoveChosen.Option)} needs {BulkEdit.Type}, the type of the records to {(bulk.RemoveChosen ? "remove" : "change")}, for example: {(bulk.RemoveChosen ? $"{BulkEdit.Type} GLOB {BulkEdit.Where} \"EditorID ~ MyMod_Old\" {RemoveChosen.Option}" : bulk.Table != null ? $"{BulkEdit.Type} WEAP {TableImport.Option} weapons.tsv" : example)}"; return null; }
        }
        o.Input = input;
        return o;
    }

    static string NoText(TextEdit open) =>
        $"--set-text {SafeText.OneLine(open.Record)} has no --text after it: give the new text, for example: --set-text {SafeText.OneLine(open.Record)} --text \"The new line.\"";

    static bool ProtectedName(string p) =>
        Path.GetExtension(p).ToLowerInvariant() is ".esm" or ".esp" or ".esl" or ".ba2" or ".zip" or ".7z" or ".rar" or ".pex";

    /// <summary>Why --log can't be used, or null. Checked before the log is opened, so a bad --log never truncates
    /// anything: not a folder, not a plugin, archive or script name, not an NTFS stream, and not the input or --out
    /// (by full path and by real path, through links).</summary>
    public static string? LogProblem(string log, string input, string? outPath, string? table = null, string? values = null)
    {
        const string example = "for example --log edit-log.txt";
        string full;
        try { full = Path.GetFullPath(log); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"can't use --log \"{SafeText.OneLine(log)}\": {e.Message} Give --log a .txt file, {example}";
        }
        var shown = SafeText.OneLine(full);
        if (Directory.Exists(full)) return $"can't use --log {shown}: that is a folder. Give --log a file name, {example}";
        if (OperatingSystem.IsWindows() && DiffCommand.HasStreamColon(full))
            return $"won't write the log to {shown}: a ':' after the drive writes into another file or folder (an NTFS stream). Give --log a plain path, {example}";
        if (ProtectedName(full)) return $"won't write the log to {shown}: that name is a plugin, archive or script. Give --log a .txt file, {example}";
        if (DiffCommand.RealPath(full, out var why, out var kind) is not { } real)
            return $"can't use --log {shown}: {why}, so it can't be told whether it is the input or --out. {DiffCommand.PathHint(kind, "--log")}, {example}";
        if (ProtectedName(real))
            return $"won't write the log to {shown}: its real path is {SafeText.OneLine(real)}, a plugin, archive or script. Give --log a .txt file, {example}";
        foreach (var (other, name) in new[] { (input, "the input"), (outPath, "--out"), (table, "the table of " + TextImport.Option), (values, "the table of " + TableImport.Option) })
        {
            if (string.IsNullOrWhiteSpace(other)) continue;
            string otherFull;
            try { otherFull = Path.GetFullPath(other); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }   // refused later, with its own message
            if (string.Equals(full, otherFull, StringComparison.OrdinalIgnoreCase)
                || DiffCommand.RealPath(otherFull) is { } otherReal && string.Equals(real, otherReal, StringComparison.OrdinalIgnoreCase))
                return $"won't write the log to {shown}: that is {name}. Give --log another file, {example}";
        }
        return null;
    }

    public static int Run(string[] a, string version, string byline) => Run(a, version, byline, Console.Out, Console.Error);

    /// <summary>The command, writing to the given streams (the tests run it in process, for the CorruptForTest hook).</summary>
    public static int Run(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr)
    {
        bool json = a.Contains("--json");
        string input = "", outPath = "";
        try { return RunLogged(a, version, byline, stdout, stderr, ref json, ref input, ref outPath); }
        catch (Exception e)
        {
            // anything not caught on the way (a damaged plugin Mutagen can't read, a locked file): one RESULT line, exit 2.
            // EditProof.Run has already deleted its temporary file.
            stdout.WriteLine(Fatal.ResultLine(e, () =>
            {
                var why = $"{e.GetType().Name}: {SafeText.OneLine(e.Message.Split('\n')[0])}";
                return json ? StopJson(version, input, outPath, "cannot run", why, null) : $"RESULT: CANNOT EDIT ({why})";
            }));
            Fatal.AfterResult(() =>
            {
                stderr.WriteLine(Log.On ? "The log has the full error." : "For the full error, run again with --log edit-log.txt and look at that file.");
                Log.Write($"stopped: {e}");
            });
            return 2;
        }
        finally { Log.Close(); }
    }

    static string StopJson(string version, string input, string outPath, string result, string error, string? fix)
    {
        var o = new JsonObject
        {
            ["tool"] = Tool, ["version"] = version, ["input"] = input, ["out"] = outPath,
            ["edits"] = new JsonArray(), ["proof"] = new JsonObject(), ["kept"] = false,
            ["result"] = result, ["error"] = error,
        };
        if (fix != null) o["fix"] = fix;
        return o.ToJsonString(Indented);
    }

    internal static string SafeFullPath(string p)
    {
        try { return Path.GetFullPath(p); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return p; }
    }

    /// <summary>The Data folder a run reads, and why that one: with no --data and no game in Steam's usual place, the plugin's
    /// own folder stands in (masters are looked for there first anyway).</summary>
    internal static (string Dir, string Why) DataFor(string input, string dataDir, bool given)
    {
        if (given) return (dataDir, "from --data");
        if (!TriageCommand.HasStarfield(dataDir))
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(input)) is { } own && Directory.Exists(own))
                    return (own, "the plugin's own folder (Steam's usual folder has no Starfield.esm; give --data for another one)");
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { /* the input is refused later */ }
        }
        return (dataDir, "Steam's usual folder (no --data given)");
    }

    static int RunLogged(string[] a, string version, string byline, TextWriter stdout, TextWriter stderr, ref bool json, ref string input, ref string outPath)
    {
        var o = Parse(a, out var error, out var help);
        if (help) { stdout.WriteLine(Usage); return 0; }   // asked-for help: stdout, exit 0, no RESULT line
        if (o == null)
        {
            stderr.WriteLine(error);
            stderr.WriteLine(Usage);
            stdout.WriteLine(json ? StopJson(version, input, outPath, "cannot run", "bad arguments: " + error, null) : "RESULT: CANNOT EDIT (bad arguments; see the message above)");
            return 2;
        }
        // parsed: from here the format is the parsed --json (a "--json" given as --text's value is text, not the option)
        var asJson = json = o.Json;
        input = o.Input; outPath = o.Out ?? "";
        var inShown = input; var outShown = outPath;
        int Stop(string why, string detail, string? fix = null, string result = "cannot run")
        {
            stderr.WriteLine(detail);
            if (fix != null) stderr.WriteLine(fix);
            Log.Write($"stopped: {detail}{(fix != null ? " " + fix : "")}");
            stdout.WriteLine(asJson ? StopJson(version, inShown, outShown, result, why, fix)
                                  : $"RESULT: {(result == "refused" ? "REFUSED" : "CANNOT EDIT")} ({SafeText.OneLine(why)})");
            return 2;
        }
        if (!o.Quiet && !o.Json) stderr.WriteLine(byline);
        if (o.Verbose) Log.ToStderr();
        if (o.Log != null)
        {
            if (LogProblem(o.Log, o.Input, o.Out, o.Plan.ImportText, o.Plan.Bulk?.Table) is { } lp) return Stop("the log file can't be used", lp);
            if (Log.ToFile(o.Log) is { } le) return Stop(Log.FailWhy, le);
        }
        Log.Write($"sf-mod-check {version} edit on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Log.Write($"arguments: {string.Join(" ", a.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}");
        Log.Write($"working folder: {Environment.CurrentDirectory}");

        foreach (var md in o.MastersDirs)
            if (!Directory.Exists(md))
                return Stop($"the --masters-dir folder {SafeFullPath(md)} doesn't exist",
                    $"can't use --masters-dir {SafeFullPath(md)}: that folder doesn't exist. Check the path (a path with spaces needs quotes around it).");
        if (o.DataGiven && !Directory.Exists(o.DataDir))
            return Stop($"the Data folder {SafeFullPath(o.DataDir)} doesn't exist",
                $"can't use --data {SafeFullPath(o.DataDir)}: that folder doesn't exist. Give the game's Data folder, the one that holds Starfield.esm (a path with spaces needs quotes around it).");
        var (dataDir, dataWhy) = DataFor(o.Input, o.DataDir, o.DataGiven);
        Log.Write($"Data folder: {SafeFullPath(dataDir)}: {dataWhy}");
        Log.Write($"edits asked for: {(o.Plan.DropMaster != null ? $"drop-master {o.Plan.DropMaster}; " : "")}{string.Concat(o.Plan.AddMasters.Select(m => $"add-master {m}; "))}{(o.Plan.SortMasters ? "sort-masters; " : "")}{(o.Plan.Compact is { } to ? $"compact {to}; " : "")}{(o.Plan.RenumberFrom is { } first ? $"renumber {first:X6}; " : "")}{string.Concat(o.Plan.ChangeIds.Select(c => $"change-id {c}; "))}{(o.Plan.SetLight ? "set-light; " : "")}{(o.Plan.SetMedium ? "set-medium; " : "")}{(o.Plan.ClearMedium ? "clear-medium; " : "")}{(o.Plan.ClearLight ? "clear-light; " : "")}{(o.Plan.SetEsm ? "set-esm; " : "")}{(o.Plan.ClearEsm ? "clear-esm; " : "")}{(o.Plan.Author != null ? $"set-author {o.Plan.Author}; " : "")}{(o.Plan.Description != null ? $"set-description {o.Plan.Description}; " : "")}{string.Concat(o.Plan.NewRecords.Select(n => $"new-record {n.Type}={n.EditorId}; "))}{(o.Plan.RebuildOnam ? "rebuild-onam; " : "")}{o.Plan.Texts.Count} set-text{(o.Plan.ImportText != null ? $"; import-text {o.Plan.ImportText}" : "")}{(o.Plan.Rename != null ? $"; rename-editorids {o.Plan.Rename}" : "")}{(o.Plan.RestoreNames ? "; restore-names" : "")}{(o.Plan.FixLists ? "; fix-lists" : "")}{string.Concat(o.Plan.Persistent.Select(p => $"; persistent {(p.On ? "on" : "off")} {p.Record}"))}{string.Concat(o.Plan.Redirects.Select(r => $"; redirect {r}"))}{(o.Plan.UnlinkInjected != null ? $"; unlink-injected {o.Plan.UnlinkInjected}" : "")}{(o.Plan.Remove.Count > 0 ? $"; {o.Plan.Remove.Count} remove{(o.Plan.WithChildren ? " with children" : "")}" : "")}{(o.Plan.Bulk is { } many ? $"; {string.Join("; ", many.Changes.Select(c => $"{c.Option[2..]} {c.Field}{c.Sign}={c.Value}"))}{(many.Table != null ? $"import-table {many.Table}" : "")}{(many.RemoveChosen ? "remove-chosen" : "")} in {many.Type}{string.Concat(many.Where.Select(w => $" where {w}"))}{(many.Overrides ? ", as overrides" : "")}{(many.Preview ? ", preview" : "")}" : "")}");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        EditOutcome outcome;
        try { outcome = EditProof.Run(o.Input, o.Out, o.Plan, dataDir, o.MastersDirs, dataIsOwnFolder: dataDir != o.DataDir); }
        catch (EditRefusedException r)
        {
            inShown = SafeFullPath(o.Input); outShown = o.Out != null ? SafeFullPath(o.Out) : "";
            // a reason can carry names read from the plugin (masters, signatures): one line, no control characters
            var reason = SafeText.OneLine(r.Reason);
            return Stop(reason, $"edit refused: {reason}", SafeText.OneLine(r.Fix), "refused");
        }
        input = outcome.Input; outPath = outcome.Out;
        var secs = sw.Elapsed.TotalSeconds;
        Log.Write($"edit: {(outcome.Preview ? "preview" : outcome.Kept ? "kept" : "not kept")}, exit code {(outcome.Kept || outcome.Preview ? 0 : 1)}, {secs:F1} s");
        stdout.WriteLine(json ? Json(version, outcome) : Text(version, outcome, secs));
        return outcome.Kept || outcome.Preview ? 0 : 1;
    }

    /// <summary>The text report: each change, each proof, kept or not, then one RESULT line.</summary>
    public static string Text(string version, EditOutcome o, double seconds)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"sf-mod-check {version} edit: {SafeText.OneLine(Path.GetFileName(o.Input))}{(o.Out == "" ? "" : $" -> {SafeText.OneLine(Path.GetFileName(o.Out))}")}{(o.Preview ? ", preview" : "")}");
        foreach (var c in o.Edit.Changes.Where(c => c.Renamed == null && c.Removed == null && c.Moved == null && c.Redirected == null && c.Dropped == null && c.Named == null && c.Translated == null && c.Bulk == null))
            sb.AppendLine($"edit {c.Edit}{(c.Record != null ? " " + SafeText.OneLine(c.Record) : "")}: {SafeText.OneLine(c.What)}");
        var moved = o.Edit.Changes.Where(c => c.Moved != null).ToList();
        LongList.Write(sb, "edit", moved, c => $"edit new ID: {SafeText.OneLine(c.What)}", c => c.Moved!.Value.Type, (type, some) => $"edit new IDs for {some.Count} {type}",
            c => $"{(c.Moved!.Value.EditorId is { } name ? SafeText.OneLine(name) + " " : "")}{SafeText.OneLine(FormIdChange.Ids(FormKey.Factory(c.Record!), FormKey.Factory(c.Moved.Value.NewRecord)))}");
        var redirected = o.Edit.Changes.Where(c => c.Redirected != null).ToList();
        LongList.Write(sb, "edit", redirected, c => $"redirected {SafeText.OneLine(c.What)}", c => c.Redirected!.Value.Type, (type, some) => $"redirected {some.Sum(c => c.Redirected!.Value.Links)} links in {type} records",
            c => SafeText.OneLine($"{c.Redirected!.Value.EditorId ?? c.Record} ({c.Redirected.Value.Field})"));
        var renamed = o.Edit.Changes.Where(c => c.Renamed != null).ToList();
        LongList.Write(sb, "edit", renamed, c => $"renamed {SafeText.OneLine(c.What)} [{SafeText.OneLine(c.Record)}]", c => c.Renamed!.Value.Type,
            (type, some) => $"renamed {some.Count} {type}", c => SafeText.OneLine($"{c.Renamed!.Value.Old} -> {c.Renamed.Value.New}"));
        var named = o.Edit.Changes.Where(c => c.Named != null).ToList();
        LongList.Write(sb, "edit", named, c => $"restored name: {SafeText.OneLine(c.What)}", c => c.Named!.Value.Type,
            (type, some) => $"restored the names of {some.Count} {type}", c => SafeText.OneLine($"\"{c.Named!.Value.Old}\" -> \"{c.Named.Value.New}\""));
        var translated = o.Edit.Changes.Where(c => c.Translated != null).ToList();
        LongList.Write(sb, "edit", translated, c => $"new text: {SafeText.OneLine(c.What)}", c => c.Translated!.Value.Type,
            (type, some) => $"new texts: {some.Count} in {type} records", c => Short($"\"{c.Translated!.Value.Old}\" -> \"{c.Translated.Value.New}\""));
        var dropped = o.Edit.Changes.Where(c => c.Dropped != null).ToList();
        LongList.Write(sb, "edit", dropped, c => $"fixed {(c.Dropped!.Value.Property == null ? "list" : "script")}: {SafeText.OneLine(c.What)}", c => c.Dropped!.Value.EditorId ?? c.Record!,
            (name, some) => $"fixed {SafeText.OneLine(name)}: {some.Count} entries dropped{(some.Count(c => c.Dropped!.Value.Property != null) is > 0 and var n ? $" or none now ({n} in scripts)" : "")}", c => SafeText.OneLine(c.Dropped!.Value.Target));
        var removed = o.Edit.Changes.Where(c => c.Removed != null).ToList();
        static string Stays(EditChange c) => c.Removed!.Value.Override ? " (an override; the master's record stays)" : "";
        if (o.Preview) foreach (var c in removed) sb.AppendLine($"would remove {CopyRecords.Shown(c.Removed!.Value.Type, c.Removed.Value.EditorId, FormKey.Factory(c.Record!))}{Stays(c)}");
        else LongList.Write(sb, "edit", removed, c => SafeText.OneLine(c.What) + Stays(c), c => c.Removed!.Value.Type,
            (type, some) => $"removed {some.Count} {type}", c => SafeText.OneLine(c.Removed!.Value.EditorId ?? c.Record!));
        var bulk = o.Edit.Changes.Where(c => c.Bulk != null).ToList();
        if (o.Preview) foreach (var c in bulk) sb.AppendLine($"would change {SafeText.OneLine(c.What)}");   // a preview names every one
        else LongList.Write(sb, "edit", bulk, c => $"changed {SafeText.OneLine(c.What)}", c => $"--{c.Edit} {c.Bulk!.Value.Field}{(c.Edit == BulkEdit.Set[2..] || c.Edit == TableImport.Option[2..] ? "" : "=" + (c.Bulk.Value.New ?? c.Bulk.Value.Old))}",   // one group for each entry, so that a record counts once in it
            (option, some) => $"changed {some[0].Bulk!.Value.Field} in {some.Count} {some[0].Bulk!.Value.Type} ({SafeText.OneLine(option)})",
            c => SafeText.OneLine(c.Bulk!.Value.EditorId ?? c.Record!));
        var changed = bulk.Select(c => c.Record).Distinct().Count();
        if (o.Edit.Bulk?.Count.Same is > 0 and var same) sb.AppendLine($"already so: {same} of the records chosen, left as {(same == 1 ? "it is" : "they are")}");
        if (o.Overrides is var (records, masters, texts))
        {
            sb.AppendLine($"overrides: {records} record{(records == 1 ? "" : "s")} in a new plugin with the masters {string.Join(", ", masters.Select(SafeText.OneLine))}");
            if (texts is { } n) sb.AppendLine(OwnTexts.Line(n, Path.GetFileName(o.Input)));
        }
        var made = o.Edit.Changes.Count(c => c.Made != null);
        var (loss, unread) = (o.Edit.Removal?.LossWarning(), o.Edit.Removal?.Unread ?? []);
        void WarnOfRemoval()
        {
            if (loss != null) sb.AppendLine($"WARNING: {loss}");
            LongList.Write(sb, "edit", unread, u => $"WARNING: {u}", u => u.Sig, (type, some) => $"WARNING: {some.Count} places in {type} records, for each: {UnreadPlace.Why}", u => u.Name);
        }
        if (o.Preview)
        {
            foreach (var w in o.Warnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
            WarnOfRemoval();
            if (o.Edit.StoredWarning is { } how) sb.AppendLine($"WARNING: {how}");
            if (o.Edit.Bulk?.RawWarning is { } bytes) sb.AppendLine($"WARNING: {bytes}");
            foreach (var w in o.Edit.Header?.Warnings ?? []) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
            if (o.Edit.TypeWarning is { } type) sb.AppendLine($"WARNING: {type}");
            foreach (var n in o.Notes) sb.AppendLine($"NOTE: {n}");
            static string Would(int n, string what) => $"{n} record{(n == 1 ? "" : "s")} would {what}; ";
            sb.Append($"RESULT: PREVIEW ({(made == 0 ? "" : Would(made, "be made"))}{(removed.Count == 0 ? "" : Would(removed.Count, "go"))}{(changed == 0 && made + removed.Count > 0 ? "" : Would(changed, "change"))}nothing was written; {seconds:F1} s)");
            return sb.ToString();
        }
        foreach (var p in o.Proof)
            sb.AppendLine($"proof {p.Name}: {(p.Passed ? "passed" : "FAILED")}: {SafeText.OneLine(p.Reason)}");
        foreach (var w in o.Warnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
        LongList.Write(sb, "edit", o.Edit.Links, l => $"WARNING: {l}", l => l.Sig, (type, some) => $"WARNING: {some.Count} {type}, for each: {some[0].Why}", l => SafeText.OneLine(l.Name));
        foreach (var w in o.Edit.IdWarnings) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
        foreach (var w in o.Edit.Header?.Warnings ?? []) sb.AppendLine($"WARNING: {SafeText.OneLine(w)}");
        if (o.Edit.TypeWarning is { } newType) sb.AppendLine($"WARNING: {newType}");
        WarnOfRemoval();
        var left = o.Edit.Redirect?.Left ?? [];
        LongList.Write(sb, "edit", left, l => $"WARNING: {l}", l => $"{l.Sig} {l.Why}", (_, some) => $"WARNING: {some.Count} places in {some[0].Sig} records still hold a redirected record, for each: {some[0].Why}", l => $"{l.Name} ({l.Field})");
        var leftNames = o.Edit.Names?.Left ?? [];
        LongList.Write(sb, "edit", leftNames, l => $"WARNING: {l}", l => l.Sig, (type, some) => $"WARNING: {some.Count} {type} keep the name they have or lack; for the first, {some[0].Why}", l => l.Name);
        var needs = o.Edit.Persistent?.Left ?? [];
        LongList.Write(sb, "edit", needs, l => $"WARNING: {l}", l => l.Sig, (type, some) => $"WARNING: {some.Count} {type} link to a reference that is temporary now, for each: {NeedsPersistent.Why}", l => $"{l.Name} ({l.Field})");
        if (o.Edit.StoredWarning is { } stored) sb.AppendLine($"WARNING: {stored}");
        if (o.Edit.Bulk?.RawWarning is { } raw) sb.AppendLine($"WARNING: {raw}");
        foreach (var n in o.Notes) sb.AppendLine($"NOTE: {n}");
        var placed = o.Edit.Changes.Count(c => c.Placed != null);
        static string Warned(int n, string about) => n == 0 ? "" : $"{n} warning{(n == 1 ? "" : "s")} about {about}; ";
        var warned = (made == 0 ? "" : $"{made} record{(made == 1 ? "" : "s")} made; ") + Warned(o.Edit.Header?.Warnings.Count ?? 0, "the header") + (moved.Count == 0 ? "" : $"{moved.Count} record{(moved.Count == 1 ? "" : "s")} renumbered; ") + Warned(o.Edit.IdWarnings.Count, "the old IDs") + Warned(o.Edit.TypeWarning == null ? 0 : 1, "the new type") + (renamed.Count == 0 ? "" : $"{renamed.Count} record{(renamed.Count == 1 ? "" : "s")} renamed; ")
            + (o.Edit.Redirect?.Count is var (links, by) ? $"{links} link{(links == 1 ? "" : "s")} in {by} record{(by == 1 ? "" : "s")} redirected; " : "") + Warned(left.Count, "links that stay")
            + (named.Count == 0 ? "" : $"{named.Count} name{(named.Count == 1 ? "" : "s")} restored; ") + Warned(leftNames.Count, "names that stay")
            + (o.Edit.Changes.Count(c => c.Partial != null) is > 0 and var forms ? $"{forms} override{(forms == 1 ? "" : "s")} made {(forms == 1 ? "a partial form" : "partial forms")}; " : "")
            + (translated.Count == 0 ? "" : $"{translated.Count} text{(translated.Count == 1 ? "" : "s")} imported; ") + Warned(o.Edit.StoredWarning == null ? 0 : 1, "how the texts are stored") + Warned(o.Edit.Bulk?.RawWarning == null ? 0 : 1, "new bytes")
            + (o.Edit.Lists?.Count is ( > 0 and var entries, var lists) ? $"{entries} entr{(entries == 1 ? "y" : "ies")} dropped from {lists} list{(lists == 1 ? "" : "s")}; " : "")
            + (o.Edit.Lists?.Emptied is ( > 0 and var places, var scripted) ? $"{places} script entr{(places == 1 ? "y" : "ies")} none now in {scripted} record{(scripted == 1 ? "" : "s")}; " : "")
            + (placed == 0 ? "" : $"{placed} reference{(placed == 1 ? "" : "s")} changed; ") + Warned(needs.Count, "references that are temporary now")
            + (changed == 0 ? "" : $"{changed} record{(changed == 1 ? "" : "s")} changed; ")
            + (removed.Count == 0 ? "" : $"{removed.Count} record{(removed.Count == 1 ? "" : "s")} removed; ") + Warned((loss != null ? 1 : 0) + unread.Count, "the removed records")
            + Warned(o.Warnings.Count, "the new name") + Warned(o.Edit.Links.Count, "records found by their EditorID");
        if (o.Kept)
        {
            sb.AppendLine($"kept {SafeText.OneLine(o.Out)}");
            sb.Append($"RESULT: KEPT ({o.Proof.Count} proofs passed; {SafeText.OneLine(Path.GetFileName(o.Out))}; {warned}{seconds:F1} s)");
        }
        else
        {
            var f = o.Failed;
            sb.AppendLine($"not kept: {FailedText(f)}. The new file was deleted; the input is unchanged.");
            sb.Append($"RESULT: NOT KEPT (the {f?.Name ?? "edit"} proof failed; {seconds:F1} s)");
        }
        return sb.ToString();
    }

    static string Short(string text) => SafeText.OneLine(text.Length > 100 ? text[..100] + "..." : text);

    static string FailedText(ProofResult? f) => f == null ? "a proof didn't run" : $"the {f.Name} proof failed: {SafeText.OneLine(f.Reason)}";

    /// <summary>The --json report: tool, version, input, out, edits (each with what it changed), proof (diff, gap and
    /// check, each with passed and reason), warnings (0.29.0: what the new name loses; 0.37.0: records found by their EditorID, what a removal loses, what uses old IDs or the plugin's old type, links --redirect and names --restore-names leave, what may need a reference --persistent made temporary, and texts --import-text stored as UTF-8), kept, and result ("kept", "preview" or "not kept", the last with error naming the failed proof). With --set, --add-to or --remove-from also alreadySo, the number of chosen records that stay as they are, and with --as-overrides overrides, the number of records in the new plugin and its masters.</summary>
    public static string Json(string version, EditOutcome o)
    {
        var proof = new JsonObject();
        foreach (var p in o.Proof) proof[p.Name] = new JsonObject { ["passed"] = p.Passed, ["reason"] = p.Reason };
        var root = new JsonObject
        {
            ["tool"] = Tool,
            ["version"] = version,
            ["input"] = o.Input,
            ["out"] = o.Out,
            ["edits"] = new JsonArray(o.Edit.Changes.Select(c =>
            {
                var edit = new JsonObject { ["edit"] = c.Edit, ["record"] = c.Record, ["changed"] = c.What };
                if (c.Renamed is { } r) (edit["type"], edit["oldEditorId"], edit["newEditorId"]) = (r.Type, r.Old, r.New);
                if (c.Removed is { } gone) (edit["type"], edit["editorId"], edit["override"]) = (gone.Type, gone.EditorId, gone.Override);
                if (c.Made is { } its0) (edit["type"], edit["editorId"]) = (its0.Type, its0.EditorId);
                if (c.Redirected is { } l) (edit["type"], edit["editorId"], edit["field"], edit["links"], edit["oldTarget"], edit["newTarget"]) = (l.Type, l.EditorId, l.Field, l.Links, l.From, l.To);
                if (c.Named is { } n) (edit["type"], edit["editorId"], edit["oldName"], edit["newName"], edit["master"]) = (n.Type, n.EditorId, n.Old, n.New, n.Master);
                if (c.Translated is { } t) (edit["type"], edit["editorId"], edit["field"], edit["number"], edit["oldText"], edit["newText"]) = (t.Type, t.EditorId, t.Field, t.Number, t.Old, t.New);
                if (c.Dropped is { } d) (edit["type"], edit["editorId"], edit["entry"], edit["oldTarget"]) = (d.Type, d.EditorId, d.Entry, d.Target);
                if (c.Dropped is { Property: { } place }) edit["property"] = place;
                if (c.Placed is { } p) (edit["type"], edit["editorId"], edit["persistent"], edit["oldCell"], edit["newCell"]) = (p.Type, p.EditorId, p.Persistent, p.OldCell, p.NewCell);
                if (c.Partial is { } f) (edit["type"], edit["editorId"], edit["sets"], edit["leftOut"]) = (f.Type, f.EditorId, new JsonArray(f.Sets.Select(x => (JsonNode)x).ToArray()), f.LeftOut);
                if (c.Bulk is { } b) (edit["type"], edit["editorId"], edit["field"], edit["oldValue"], edit["newValue"]) = (b.Type, b.EditorId, b.Field, b.Old, b.New);
                if (c.FromParent is { } its) edit["oldValueFromParent"] = its;
                if (c.Moved is { } m) (edit["type"], edit["editorId"], edit["newRecord"]) = (m.Type, m.EditorId, m.NewRecord);
                return (JsonNode)edit;
            }).ToArray()),
            ["proof"] = proof,
            ["warnings"] = new JsonArray(o.AllWarnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()),
            ["kept"] = o.Kept,
            ["result"] = o.Preview ? "preview" : o.Kept ? "kept" : "not kept",
        };
        if (o.Edit.Bulk is { } bulk) root["alreadySo"] = bulk.Count.Same;
        if (o.Edit.Bulk != null || o.Edit.New != null || o.Edit.Chosen != null || o.MadePartial) root["notes"] = new JsonArray(o.Notes.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        if (o.Overrides is var (records, masters, texts)) root["overrides"] = new JsonObject { ["records"] = records, ["masters"] = new JsonArray(masters.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()), ["texts"] = texts is { } n ? OwnTexts.Json(n) : null };
        if (!o.Kept && !o.Preview) root["error"] = FailedText(o.Failed);
        return root.ToJsonString(Indented);
    }
}
