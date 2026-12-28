// `recipe --list`, `--add` and `--remove` (0.41.0): the lines of a recipe file, so that a window can work on one too.
// A line has the number it has in the file, as a run's messages give it. An old number is no use once the file has changed,
// so --remove needs the stamp of the file that was listed. Everything else in the file stays byte for byte.
using System.Text;
using System.Text.Json.Nodes;

namespace SfModCheck;

static class RecipeLines
{
    /// <summary>A recipe file: its bytes, its text, how the text is stored, and the stamp that says it is still the same.</summary>
    internal sealed record Loaded(byte[] Bytes, string Text, Encoding Encoding)
    {
        public string Stamp => CleanReceipt.Sha256(Bytes)[..12];
    }

    static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);

    internal static Loaded Load(string file)
    {
        var bytes = File.ReadAllBytes(file);
        try
        {
            using var rd = new StreamReader(new MemoryStream(bytes), Utf8, detectEncodingFromByteOrderMarks: true);
            var text = rd.ReadToEnd();
            return new(bytes, text, rd.CurrentEncoding);
        }
        catch (DecoderFallbackException) { throw new EditRefusedException($"{RecipeCommand.Name(file)} isn't UTF-8 text.", "Give a text file with one command on each line, saved as UTF-8."); }
    }

    /// <summary>A recipe with this text at this place, read as a run would read it.</summary>
    static Recipe Read(string file, string text) => Recipe.Of(text, Path.GetDirectoryName(file)!, Path.Combine(Path.GetDirectoryName(file)!, "new"));

    public static int List(string file, bool json, string version, TextWriter stdout)
    {
        var loaded = Load(file);
        var entries = Read(file, loaded.Text).Entries;
        var bad = entries.Count(e => e.Problem != null);
        if (json)
        {
            stdout.WriteLine(new JsonObject
            {
                ["tool"] = "sf-mod-check", ["version"] = version, ["recipe"] = file, ["stamp"] = loaded.Stamp,
                ["lines"] = new JsonArray([.. entries.Select(e => new JsonObject { ["number"] = e.Number, ["text"] = e.Text, ["problem"] = e.Problem?.Reason, ["fix"] = e.Problem?.Fix })]),
            }.ToJsonString(PatchSources.Json));
            return 0;
        }
        stdout.WriteLine($"sf-mod-check {version} recipe: {RecipeCommand.Name(file)}");
        foreach (var e in entries)
        {
            stdout.WriteLine($"line {e.Number}: {SafeText.OneLine(e.Text)}");
            if (e.Problem != null) stdout.WriteLine($"  can't run yet: {SafeText.OneLine(e.Problem.Reason)} {SafeText.OneLine(e.Problem.Fix)}");
        }
        stdout.WriteLine($"RESULT: LISTED ({RecipeCommand.Count(entries.Count, "line")}{(bad > 0 ? $", {bad} can't run yet" : "")}; stamp {loaded.Stamp})");
        return 0;
    }

    public static int Add(string file, string line, TextWriter stdout)
    {
        var (old, _) = Own(file);
        line = line.Trim();
        if (line.Length == 0 || line.StartsWith('#') || line.AsSpan().ContainsAny('\r', '\n')) throw new EditRefusedException("--add takes one command, not an empty line, a comment or several lines.", $"Give one line in quotes, for example: --add \"{RecipeCommand.LineExample}\"");
        var end = old.Text.Contains("\r\n") ? "\r\n" : old.Text.Contains('\n') ? "\n" : Environment.NewLine;
        var text = old.Text + (old.Text.Length == 0 || old.Text.EndsWith('\n') ? "" : end) + line + end;
        var added = Read(file, text).Entries[^1];
        added.Require();
        return Done(file, old, text, "ADDED", added, stdout);
    }

    public static int Remove(string file, int number, string stamp, TextWriter stdout)
    {
        var (old, before) = Own(file);
        if (!old.Stamp.Equals(stamp.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new EditRefusedException($"{RecipeCommand.Name(file)} isn't the file that was listed: its stamp is {old.Stamp} now, not {SafeText.OneLine(stamp)}.", "List it again with --list, and give the line's number and the stamp from there.");
        var gone = before.Entries.Find(e => e.Number == number)
            ?? throw new EditRefusedException($"{RecipeCommand.Name(file)} has no command on line {number}.", "--list shows the lines with a command.");
        var all = old.Text.Split('\n').ToList();
        all.RemoveAt(number - 1);
        var text = string.Join('\n', all);
        // the lines after it must still mean what they did
        var after = Read(file, text);
        foreach (var (was, now) in before.Entries.Where(e => e != gone).Zip(after.Entries))
            if (was.Problem == null && now.Problem != null)
                throw new EditRefusedException($"line {was.Number} needs line {number}: without it, {now.Problem.Reason}", $"Take out line {was.Number} first, or change it in a text editor.");
        if (after.Inputs.Find(i => !before.Inputs.Exists(b => b.Full == i.Full)) is { } other)
            throw new EditRefusedException($"a later line reads the file that line {number} makes, and without that line it would read {SafeText.OneLine(other.Full)} instead.", "Take out the later line first, or change it in a text editor.");
        return Done(file, old, text, "REMOVED", gone, stdout);
    }

    /// <summary>The recipe that is written over: empty when there is none yet. A file with lines must be a recipe by them, and a new one
    /// can't have a mod file's name.</summary>
    static (Loaded File, Recipe Recipe) Own(string file)
    {
        var old = File.Exists(file) && OutGuard.ContentKind(file) == null ? Load(file) : new([], "", Utf8);
        var recipe = Read(file, old.Text);
        if (recipe.Entries.Exists(e => Recipe.IsCommand(e.Text))) return (old, recipe);
        if (recipe.Entries.Count > 0) throw new EditRefusedException($"{RecipeCommand.Name(file)} isn't a recipe: none of its lines is a command.", "Give the recipe's own file, or a new file name.");
        if (OutGuard.Problem(file, "the recipe file", "recipe lines", "MyPatch.txt") is { } bad) throw new EditRefusedException(bad.Message, "Give the recipe's own file.");
        return (old, recipe);
    }

    static int Done(string file, Loaded old, string text, string done, Recipe.Entry line, TextWriter stdout)
    {
        byte[] Stored(string t) => [.. old.Encoding.GetPreamble(), .. old.Encoding.GetBytes(t)];
        if (old.Bytes.Length > 0 && !Stored(old.Text).AsSpan().SequenceEqual(old.Bytes)) throw new EditRefusedException($"{RecipeCommand.Name(file)} can't be saved without changing its other lines.", "Save it as UTF-8 text first.");
        var made = new Loaded(Stored(text), text, old.Encoding);
        var temp = file + ".new";
        if (File.Exists(temp)) throw new EditRefusedException($"{SafeText.OneLine(temp)} is in the way: the new text is written there first.", "Move that file away.");
        try
        {
            File.WriteAllBytes(temp, made.Bytes);
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
        Log.Write($"recipe: {done} line {line.Number}: {line.Text}");
        stdout.WriteLine($"line {line.Number}: {SafeText.OneLine(line.Text)}");
        stdout.WriteLine($"RESULT: {done} (line {line.Number} of {RecipeCommand.Name(file)}; stamp {made.Stamp})");
        return 0;
    }
}
