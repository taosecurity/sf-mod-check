// One "how to fix" line per check (step 5a, 2026-11-09): the sf-mod-check command that fixes it first, for the cases it
// covers, else that sf-mod-check can't yet; Creation Kit steps as the local CK docs have them. Printed once per check,
// after that check's last finding, as "HINT [check] ...". --no-hints turns them off. Findings never depend on this
// table: it only adds text after them. Every check name the checker can report must have an entry here (a test asserts it).
namespace SfModCheck;

public static class Hints
{
    public static readonly IReadOnlyDictionary<string, string> ByCheck = new Dictionary<string, string>
    {
        ["structure"] =
            "The file itself is damaged (or a tool wrote it wrongly). sf-mod-check can't repair a damaged file yet. " +
            "Rebuild it from your Creation Kit project, a backup or your builder.",
        ["header"] =
            "A missing master: install it (sf-mod-check can't remove a master that isn't installed). A master that " +
            "is installed and not used: `sf-mod-check edit <plugin> --out <new file> --drop-master <master>` removes " +
            "it, and `sf-mod-check clean <plugin>` drops every unused one. Master order: `sf-mod-check edit <plugin> " +
            "--out <new file> --sort-masters`. A next FormID that is too low: `sf-mod-check clean <plugin>` raises " +
            "it. `edit --set-light` and `--set-medium` set the Light or Medium flag of a full plugin, `--clear-light` " +
            "and `--clear-medium` take it off again, and `--set-esm` and `--clear-esm` set and clear the ESM flag. " +
            "sf-mod-check can't take the Light or the Medium flag off a plugin that has both yet: in the " +
            "Creation Kit, File > Convert Active File to... makes a small, medium or full master. It can't repair " +
            "the other header faults yet.",
        ["ids"] =
            "Own FormIDs must fit the plugin type (light 000-FFF, medium 0000-FFFF). Records written medium-style in " +
            "a full plugin: `sf-mod-check edit <plugin> --out <new file> --set-medium` sets the flag that goes with " +
            "them, if it is meant to be a medium plugin. sf-mod-check can't fix an ID outside the range yet: edit " +
            "--compact, --renumber, --change-id, --clear-light and --clear-medium refuse a plugin that has records " +
            "outside its type's range already. In the Creation Kit, File > Compact Active File Form " +
            "IDs for... fits a plugin into a small or medium master. It also can't give a record with a duplicate " +
            "FormID another one yet, or a record whose master index is past the master list, which is read as the " +
            "plugin's own.",
        ["read"] =
            "Mutagen (the library sf-mod-check reads plugins with) can't read this record or a part of it, so the " +
            "game may not either. sf-mod-check can't repair it yet: make the record again in the Creation Kit, or ask " +
            "the plugin's author. A component Mutagen doesn't know isn't a fault by itself: leave it in.",
        ["assets"] =
            "A missing script means the record's script never runs; a missing model shows as an empty or error mesh. " +
            "Pack the file into the mod's own archive (<plugin name> - Main.ba2), install it as a loose file under " +
            "Data, or fix the path in the record: `sf-mod-check edit <plugin> --out <new file> --type <type> --where " +
            "\"EditorID = <name>\" --set \"<field>=<path>\"` sets the path, such as Model.File. `sf-mod-check find " +
            "<record> --full` shows the names of the fields. In a list, name the row too, counted from 0: " +
            "`VirtualMachineAdapter.Scripts[0].Name=<script>` names another script. sf-mod-check can't change a path " +
            "in a .nif or .mat file yet. If the file comes from " +
            "another mod, make that mod a master or a requirement. A folder or file name in the path that ends in a " +
            "dot or a space works only as a loose file on Windows: remove the dot or space in the record. A missing " +
            "material or texture makes a surface look wrong in the game: pack the .mat or .dds file with the mod " +
            "(textures go in <plugin name> - Textures.ba2) or fix the path in the .nif or .mat that names it. A " +
            "missing mesh means that part of the model doesn't show: pack the .mesh file (under geometries) with the " +
            "mod, or export the model again with its geometry. A missing sound is silent in the game: pack the .wem " +
            "file the sound bank streams (sound\\soundbanks\\<id>.wem) with the mod, or generate the bank again in " +
            "Wwise. Run with --verbose to see which archives were read.",
        ["records"] =
            "Deleted records can crash the game when the game or another mod still uses them. `sf-mod-check clean " +
            "<plugin>` undeletes and disables the placed references that the plugin deletes from a master, in a new " +
            "copy; add --restore-deleted for a master's other deleted records and --restore-navmesh for its deleted " +
            "navmeshes (not for one the mod replaced with its own navmesh, which is meant to stay deleted). " +
            "`sf-mod-check edit <plugin> --out <new file> --remove <record>` takes one deleting override out. In the " +
            "Creation Kit, tick Initially Disabled on a vanilla reference instead of deleting it.",
        ["links"] =
            "A field points at a record that doesn't exist (often a missing master), is the wrong type or is " +
            "deleted. `sf-mod-check edit <plugin> --out <new file> --fix-lists` takes each entry whose record doesn't exist " +
            "out of form lists, leveled lists, containers and the items of NPCs, and makes it none in the properties of " +
            "scripts. An entry in a list of keywords, a form list and a few more (see edit " +
            "--help): `--type <type> --remove-from \"<list>=<record>\"`. A row of another list: `--type <type> --where " +
            "\"EditorID = <name>\" --remove-row \"<list>[<row>]\"`, with the rows counted from 0. Any other link: " +
            "`--type <type> --where \"EditorID = <name>\" --set \"<field>=<record>\"` names another record, and " +
            "`--clear \"<field>\"` takes the link out (neither in a navmesh). For a link to a deleted record, or to one that doesn't " +
            "exist (give its FormKey): `--redirect <old>=<new>` points the links to it at another record of the same " +
            "type and reports the ones it leaves; it refuses a deleted navmesh or dialogue line, and a missing " +
            "record when none of the links to it says which type it takes. sf-mod-check can't repair every broken " +
            "link yet. 'Injected record': the plugin adds a record in a master's FormID range, fine only if you " +
            "meant it. `--change-id <record>=<new ID>` gives it an ID of the plugin's own. Links to a record that " +
            "another plugin added that way are broken without that plugin: `--unlink-injected <plugin>` takes out " +
            "the ones in lists and optional fields. 'Overrides ..., which is a <type>': the record has a master " +
            "record's FormID but another type. The game keeps whichever record loads first and silently drops the " +
            "other (armor and armor addon may replace each other). sf-mod-check can't give it a FormID of its own " +
            "yet; `sf-mod-check edit <plugin> --out <new file> --remove <record>` takes it out.",
        ["navi"] =
            "The navmesh info map (NAVI) points at a navmesh that doesn't exist, isn't a navmesh or is deleted. If " +
            "the plugin deletes a navmesh that a master has, `sf-mod-check clean <plugin> --restore-navmesh` brings " +
            "it back (don't, if the mod replaced it with its own navmesh: both would be in the cell). sf-mod-check " +
            "can't repair the map or other navmesh data yet: in the Creation Kit, load the cell, finalize its " +
            "navmeshes (NavMesh > Finalize Navmeshes > Loaded Area) and save.",
        ["conditions"] =
            "A condition leaves its form parameter empty, where the game's own uses of that function always fill it, " +
            "uses a function number the game doesn't have, or names an alias its quest doesn't have. `sf-mod-check " +
            "find <record> --full` shows the conditions, counted from 0. `sf-mod-check edit <plugin> --out <new file> " +
            "--type <type> --where \"EditorID = <name>\" --set \"Conditions[0].First=<record>\"` fills parameter 1 " +
            "(Second is parameter 2; where a parameter is an alias, give the alias's number), `--set \"Conditions[0].Third=<alias>\"` " +
            "names the alias that the condition runs on, `--set \"Conditions[0].Function=<function>\"` gives another function, and `--remove-row \"Conditions[0]\"` takes the condition out. CK: open the record's condition list, edit the condition and pick the " +
            "form, a real function or one of the quest's aliases (or remove the condition).",
        ["dialogue"] =
            "A dialogue response has an empty Emotion. `sf-mod-check edit <plugin> --out <new file> --type INFO " +
            "--where \"FormKey = <line>\" --set \"Responses[0].Emotion=AnimFaceArchetypeNeutral\"` sets it. The finding " +
            "counts the responses from 1 and edit counts them from 0, so response 1 is Responses[0]. CK: open the topic info, edit " +
            "the response and set its Emotion Type (Neutral is fine).",
        ["scenes"] =
            "A scene uses a quest alias its quest doesn't have, or has no quest. `sf-mod-check find <record> --full` " +
            "shows the alias numbers of the scene and of its quest, and the rows of its lists, counted from 0. " +
            "`sf-mod-check edit <plugin> --out <new file> --type SCEN --where \"EditorID = <scene>\" --set " +
            "\"Actions[Index=<the finding's number>].AliasID=<number>\"` changes the alias of an action, because the finding " +
            "names an action by its Index and not by its row. `--set \"Actors[0].ID=<number>\"` changes the alias " +
            "of an actor. sf-mod-check can't give a scene a quest yet. CK: open " +
            "the scene's quest, check the Quest Aliases tab, then fix each scene actor, action and condition that " +
            "names the alias (or set the scene's quest).",
        ["scene-stops-quest"] =
            "The scene stops its whole quest when it ends, and the quest has other scenes. That is right only when no other " +
            "scene or stage of the quest is needed after this one, for example when the quest plays just one of its scenes. " +
            "`sf-mod-check edit <plugin> --out <new file> --type SCEN --where \"EditorID = <scene>\" --remove-from " +
            "\"Flags=StopQuestWhenSceneEnds\"` takes the flag out. " +
            "CK: open the quest's Scenes tab, select the scene and clear 'Stop quest on end'. BuildKit 0.6.0 to 0.12.0 set " +
            "this flag on every plain scene: build the plugin again with 0.12.1 or later.",
        ["perk-tab-count"] =
            "Starfield compares the number of condition tabs a perk effect stores with its own number for that entry point, " +
            "and skips the effect when they differ (read in Starfield.exe 1.16.244), so that part of the perk does nothing. If a program or " +
            "script built the plugin, make it store the number the message names (PerkConditionTabCount in Mutagen). " +
            "The count goes with the entry point: when the entry point is changed, set the count to the new one's. " +
            "`sf-mod-check edit <plugin> --out <new file> --type PERK --where \"EditorID = <perk>\" --set " +
            "\"Ranks[0].Effects[0].PerkConditionTabCount=<number>\"` sets it. The finding counts ranks and effects from 1 " +
            "and edit counts them from 0, so this is rank 1, effect 1.",
        ["leveled-list-loop"] =
            "A leveled list has itself among its entries, straight away or through the other lists the message names, so " +
            "the game may go round the list again, without end when the list gives all its entries or has no other entry. What the game " +
            "really does hasn't been tested. Take one of the entries the message names out of its list, or point it at the " +
            "record you meant. `sf-mod-check edit <plugin> --out <new file> --type LVLI --where \"EditorID = <list>\" " +
            "--remove-row \"Entries[1]\"` takes entry 2 out, and `--set \"Entries[1].Reference=<record>\"` points it at " +
            "another record: the finding counts the entries from 1, and edit counts them from 0.",
        ["line-group"] =
            "A line's dialogue group is a line of the same topic in every plugin of the game. " +
            "`sf-mod-check find <topic> --plugin <plugin> --full` lists the topic's lines (TopicInfoList); the finding names " +
            "the topic. `sf-mod-check edit <plugin> --out <new file> --type INFO --where \"FormKey = <line>\" --set " +
            "\"DialogGroup=<group>\"` gives the line the group that the topic's other lines have.",
        ["undoes-official"] =
            "If a finding says that a record puts a value back, the plugin's copy of that record still has an older value, so the " +
            "update's change is gone while the mod is active. That is right only if you meant it. `sf-mod-check find <record> --plugin <the update> --versions` shows " +
            "what the update changed. For a number, a choice or flags, `sf-mod-check edit <plugin> --out <new file> --type " +
            "<type> --where \"EditorID = <name>\" --set \"<field>=<the update's value>\"` sets it. For anything else, make your " +
            "change again on the newest copy of the record. If a finding says that texts were not compared, it isn't known whether one " +
            "of them is an older one: put the string files where it says and run check again.",
        ["listens-after-end"] =
            "A registration stays until it is taken back, so the script is still called for each of these events when its " +
            "work is over. Call the matching function, such as UnregisterForRemoteEvent or UnregisterForCustomEvent, in the " +
            "function that empties the variable. sf-mod-check can't change a script.",
        ["waits-for-alias"] =
            "Make the alias optional: `sf-mod-check edit <plugin> --out <new file> --type QUST --where \"EditorID = <quest>\" " +
            "--add-to \"Aliases[ID=<the finding's alias number>].Flags=0x2\"` (0x2 is Optional). The quest then starts with the alias " +
            "empty, so its scripts have to test it for None and fill it later.",
        ["never-completed"] =
            "Ask for the stage that ends the quest instead, with GetStageDone. If the quest is your own, give its last stage the " +
            "flag \"Complete Quest\" in the Creation Kit, or call CompleteQuest in its script.",
        ["scene-no-ending"] =
            "Set the global to a value that one of the scene's last phases asks for, or let the script do itself what the " +
            "fragments of those phases do. `sf-mod-check find <scene> --plugin <plugin> --full` shows the phases and their " +
            "conditions. sf-mod-check can't change a script.",
        ["quest-stage-unset"] =
            "A stage of a quest the plugin adds is never set: no start stage, dialogue response, scene or script " +
            "SetStage call sets it, so its log entry and fragment never run. CK: open the quest's Quest Stages tab, " +
            "then set the stage from a topic info's or scene's 'Set Parent Quest Stage' field or a script (SetStage), " +
            "or tick the stage's Start Up Stage box. If another mod's script or the game's engine sets it, ignore " +
            "this. A NOTE means a script's stage number or the script itself couldn't be read, so the stages weren't " +
            "checked. A WARNING that says the check stopped is not about a stage: any error inside the check can " +
            "cause it (for example a script that couldn't be read); run again with --verbose and report it.",
        ["quest-stage-missing"] =
            "A script sets a quest stage the quest doesn't have, so the call does nothing. CK: add the stage on the " +
            "quest's Quest Stages tab, or fix the number in the script (or in the script property the record sets) and " +
            "compile it again.",
        ["quest-fragment-cast"] =
            "A quest's stage fragment casts the quest to a script the quest doesn't have, so the cast gives None and " +
            "the calls through it fail. This happens when a fragment script made for one quest is used on another. CK: " +
            "open the quest's Scripts tab and add the script the fragment expects, or give the quest its own fragments " +
            "that use the script it has, and compile them. A WARNING means the fragment tests the cast first or never " +
            "calls through it. A NOTE names quests that weren't checked because a script couldn't be found or read.",
        ["script-property"] =
            "A record gives its script a value the script can't use, or leaves out one it needs. The compiled script " +
            "(.pex) decides, so first make sure it is the current one. `sf-mod-check find <record> --full` shows the " +
            "values. `sf-mod-check edit <plugin> --out <new file> --type <type> --where \"EditorID = <name>\" --set " +
            "\"VirtualMachineAdapter.Scripts[Name=<script>].Properties[Name=<property>].Object=<record>\"` names another " +
            "record, and `.Data=` in place of `.Object=` gives a number, a text, true or false. It can't make another " +
            "kind of property from one. For a property that the finding calls \"with no value\" and `find` doesn't show, use " +
            "these options in place of that `--set`: `--add-row \"VirtualMachineAdapter.Scripts[Name=<script>].Properties=[<row>]\" " +
            "--set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Name=<property>\" --set " +
            "\"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Object=<record>\"`. They copy the script's row <row>, " +
            "counted from 0, so choose one that has the same kind of value (a record, an alias, a number, a text, or true or false). " +
            "For an alias, <record> is its quest, and `--set \"VirtualMachineAdapter.Scripts[Name=<script>].Properties[last].Alias=<alias number>\"` " +
            "goes with them, because the new property has the alias of the copied row until then. " +
            "If there is no such row, use the CK. CK: open the record's script properties and fill the " +
            "property again with the right kind of form (an alias must exist in the quest). An ERROR means the script " +
            "uses a property that stays empty. A Mandatory property with no value is empty (None, 0 or False) in the " +
            "game. A NOTE names records that weren't fully checked because a script couldn't be found or read.",
        ["partial-quest-property"] =
            "A partial copy of a quest (record flag 0x4000) sets a script property, and sf-mod-check counts that value as not used by " +
            "the game: the script gets the value of the earlier full copy, or its own default. README (Traps, \"Partial forms\") says " +
            "what of this was tested in the game. Set the value from a script, or ship a full copy of the quest (every field, without " +
            "the partial form flag). A full copy also replaces what plugins loaded before it change in the quest.",
        ["topic-info-list"] =
            "A topic's list of lines names lines that sit under another topic. This happens when a tool or script " +
            "copies a topic and keeps the original's list. Every topic in Starfield.esm lists only its own lines. If " +
            "a tool wrote the plugin, make it write each topic's own list. `sf-mod-check edit <plugin> --out <new " +
            "file> --type DIAL --where \"FormKey = <topic>\" --remove-row \"TopicInfoList[0]\"` takes a line out of the " +
            "list, and `--add-row TopicInfoList --set \"TopicInfoList[last]=<line>\"` puts one in. `sf-mod-check find " +
            "<topic> --full` shows the rows, counted from 0.",
        ["topic-group-shared"] =
            "The header of a dialogue group has lines of its own but still links a master's shared line, usually " +
            "because it was copied from a header that plays another character's lines. The game may play those lines " +
            "instead (not proven). `sf-mod-check edit <plugin> --out <new file> --type INFO --where \"FormKey = " +
            "<line>\" --clear SharedDialog` takes that link out. Ignore this if you meant the group " +
            "to use the shared line.",
        ["scene-phase-missing"] =
            "A dialogue line starts a scene at a part (phase) name the scene doesn't have (letter case aside), so the " +
            "jump goes to the wrong place. `sf-mod-check edit <plugin> --out <new file> --type INFO --where \"FormKey = " +
            "<line>\" --set \"StartScenePhase=<phase>\"` names another phase. CK: open the topic info and pick the " +
            "scene's real phase in its Start Scene phase field, or rename the scene's phase to match.",
        ["scene-no-exit"] =
            "Every choice in this part of the scene leads back to the same choices, so the player can't leave the " +
            "conversation. CK: give at least one choice's response a way out: the End Running Scene flag, a jump to " +
            "another scene or a later phase, or no jump so the scene moves on.",
        ["stage-gate-unset"] =
            "A line or scene needs a quest stage done that nothing in the plugin sets, so it never plays. CK: set the " +
            "stage from a topic info's or scene's 'Set Parent Quest Stage' field or a script (SetStage), or fix the " +
            "condition's stage number. If another mod or the game sets it, ignore this. A NOTE means a script or a " +
            "stage number couldn't be read, so it wasn't checked.",
        ["stage-set-unchecked"] =
            "The plugin sets a quest stage that no condition in the plugin checks. That is fine when a script, the " +
            "stage's own fragment or its log entry is the point; otherwise add the GetStageDone condition you meant " +
            "to the line or scene, or drop the stage set.",
        ["scene-topic-unused"] =
            "A topic of the Scene category has spoken lines, but no scene action or player choice uses it, so they " +
            "never play. `sf-mod-check edit <plugin> --out <new file> --remove <topic> --with-children` deletes a " +
            "topic the plugin adds, with its lines. CK: add the topic to a scene's Dialogue or Player Dialogue action. " +
            "`edit --add-row \"Actions=[0]\"` copies an action of a scene, but a scene made that way hasn't been tried in " +
            "the game.",
        ["editorids"] =
            "Give each new record its own Editor ID that no master uses either. `sf-mod-check edit <plugin> --out " +
            "<new file> --type <type> --where \"FormKey = <record>\" --set \"EditorID=<new name>\"` renames one record, " +
            "also one of two that share a name. `--rename-editorids <old>=<new>` renames many of the plugin's own " +
            "records: every own Editor ID that holds the old text changes. CK: open the form and change its ID. This usually comes from duplicating a record or " +
            "Copy as New Record.",
        ["editorid-prefix"] =
            "Start every new record's Editor ID with the prefix (so the Object Window filter finds them all). " +
            "`sf-mod-check edit <plugin> --out <new file> --rename-editorids =<prefix>` puts it in front of every own " +
            "record's Editor ID that doesn't have it (scripts that use an old name need the new one). CK: open the " +
            "form and change its ID. A record copied from another author's mod keeps its name: list it in the " +
            "--editorid-exceptions file instead (Name* covers a whole prefix).",
        ["trees"] =
            "The plugin edits an official Story Manager or Planet Content Manager node. Every mod that edits the same " +
            "node conflicts, and the last one loaded wins. CK: make your own node under the official branch. Once " +
            "your own node does the job, `sf-mod-check edit <plugin> --out <new file> --remove <record>` takes the " +
            "override out. Keep the edit only if you mean to.",
        ["ships"] =
            "A ship the plugin adds has a cockpit but lacks a system every official player ship has (cockpit, " +
            "reactor, grav drive, engine, fuel tank, landing gear, docker, landing bay). sf-mod-check can't add a " +
            "ship module yet. CK: open the ship in the Spaceship Editor, add a module for each missing system and run " +
            "its flight check. A ship only NPCs fly (an enemy or a quest ship) can ignore this.",
        ["itm"] =
            "Identical to Master (ITM) records change nothing but can undo other mods' edits to the same record. " +
            "`sf-mod-check clean <plugin>` removes them in a new copy (add --preview to see what it would do first). " +
            "In the CK they come from opening a form and pressing OK without changes.",
    };

    /// <summary>The hint for a check, or null if none (never expected: a test checks that every check has one).</summary>
    public static string? For(string check) => ByCheck.TryGetValue(check, out var h) ? h : null;
}
