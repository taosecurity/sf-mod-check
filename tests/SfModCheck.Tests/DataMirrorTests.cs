// 0.33.0: the Data-folder copy (DataMirror.cs, DataFolder.cs): smoke tests, then the full set (changed, removed,
// locked file, lock contention, waiting for a first copy, two sources, overlap, mirror off, bad variable, hand-given path).
using System.Diagnostics;
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class DataMirrorTests
{
    static readonly WriteOptions NoGap = new() { GapCheck = false, FixEffects = false };

    internal static MirrorSettings Fast(TextWriter err) => new() { Err = err, RetryDelay = TimeSpan.FromMilliseconds(10), LockWait = TimeSpan.FromMilliseconds(200), LockPoll = TimeSpan.FromMilliseconds(20) };

    static void Put(string path, string text, DateTime time)
    {
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, time);
    }

    [Fact]
    public void First_sync_copies_the_plugins_a_second_copies_nothing_and_changes_are_followed()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = s.Sub("Mirror");
        var t = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        Put(Path.Combine(data, "A.esm"), "aaaa", t);
        Put(Path.Combine(data, "B.esp"), "bbbbbb", t);
        Put(Path.Combine(data, "C.esl"), "c", t);
        File.WriteAllText(Path.Combine(data, "A - Main.ba2"), "not a plugin");
        Directory.CreateDirectory(Path.Combine(data, "Strings"));

        var err = new StringWriter();
        var r1 = DataMirror.Sync(data, mirror, quiet: false, Fast(err));
        Assert.Equal(Path.Combine(Path.GetFullPath(mirror), DataMirror.SubfolderName(data)), r1.Folder);
        Assert.Equal(12, Path.GetFileName(r1.Folder).Length);
        Assert.Equal(["A.esm", "B.esp", "C.esl"], r1.Copied);
        Assert.Equal(0, r1.Unchanged);
        Assert.Empty(r1.Removed);
        Assert.Equal("bbbbbb", File.ReadAllText(Path.Combine(r1.Folder, "B.esp")));
        Assert.Equal(t, File.GetLastWriteTimeUtc(Path.Combine(r1.Folder, "B.esp")));
        Assert.False(File.Exists(Path.Combine(r1.Folder, "A - Main.ba2")), "an archive was copied");
        Assert.False(Directory.Exists(Path.Combine(r1.Folder, "Strings")), "a folder was copied");
        Assert.Equal(DataMirror.Normalize(data), File.ReadAllText(Path.Combine(r1.Folder, DataMirror.SourceName)).Trim());
        Assert.Equal($"mirror {r1.Folder}: 3 copied, 0 removed, 0 unchanged (source {DataMirror.Normalize(data)})", r1.Summary);
        Assert.Empty(Directory.GetFiles(r1.Folder, "*.partial"));

        var r2 = DataMirror.Sync(data, mirror, quiet: false, Fast(err));
        Assert.Empty(r2.Copied);
        Assert.Empty(r2.Removed);
        Assert.Equal(3, r2.Unchanged);

        // changed (same size, newer time), removed, added
        Put(Path.Combine(data, "B.esp"), "BBBBBB", t.AddMinutes(1));
        File.Delete(Path.Combine(data, "C.esl"));
        Put(Path.Combine(data, "D.esm"), "dd", t);
        var r3 = DataMirror.Sync(data, mirror, quiet: false, Fast(err));
        Assert.Equal(["B.esp", "D.esm"], r3.Copied);
        Assert.Equal(["C.esl"], r3.Removed);
        Assert.Equal(1, r3.Unchanged);
        Assert.Equal("BBBBBB", File.ReadAllText(Path.Combine(r3.Folder, "B.esp")));
        Assert.False(File.Exists(Path.Combine(r3.Folder, "C.esl")));
        Assert.True(File.Exists(Path.Combine(r3.Folder, DataMirror.SourceName)), "source.txt was removed with the plugins");
        Assert.DoesNotContain("warning", err.ToString());
    }

    [Fact]
    public void A_localized_plugin_read_from_the_copy_keeps_its_names_and_the_resolver_maps_a_Data_path()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = s.Sub("Mirror");
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up localized mod", localized: true);
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);
        Assert.True(Directory.Exists(Path.Combine(data, "Strings")), "the test plugin's string files weren't written next to it");

        var err = new StringWriter();
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(err);
        try
        {
            DataFolder.Reset(mirror, quiet: true);
            var copy = DataFolder.PluginPath(Path.Combine(data, "Mod.esm"), data);
            var folder = DataFolder.Plugins(data);
            Assert.Equal(Path.Combine(folder, "Mod.esm"), copy);
            Assert.True(File.Exists(copy));
            Assert.Single(DataFolder.Results);   // synced once for the process, not once per call
            Assert.Equal(DataMirror.Normalize(data), DataFolder.RealOf(copy));
            Assert.Equal(DataMirror.Normalize(data), DataFolder.ForAssets(folder));
            Assert.Null(DataFolder.RealOf(Path.Combine(data, "Mod.esm")));
            Assert.Equal("", err.ToString());   // --quiet: no summary

            using (var mod = DataFolder.Open(copy))
                Assert.Equal("Lucky Rock", mod.MiscItems.Single().Name?.String);
            // without the strings override Mutagen looks next to the copy and the name reads empty: the override is what
            // keeps it
            using (var bare = StarfieldMod.CreateFromBinaryOverlay(copy, StarfieldRelease.Starfield))
                Assert.True(string.IsNullOrEmpty(bare.MiscItems.Single().Name?.String));
            // the masters a check reads: names from the Data folder too
            using (var masters = DataFolder.MastersFor(folder))
            {
                masters.Open("Mod.esm");
                Assert.Equal("Lucky Rock", masters.LoadOrder.Single(p => p.ModKey.FileName == "Mod.esm").MiscItems.Single().Name?.String);
            }
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    [Fact]
    public void The_exe_reads_a_Data_plugin_from_the_copy_with_SFMODCHECK_MIRROR_set()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = Path.Combine(s.Dir, "Mirror");   // made by the run
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up localized mod", localized: true);
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);

        var (code, stdout, stderr) = Run(mirror, "text", Path.Combine(data, "Mod.esm"), "--data", data);
        Assert.True(code == 0, stdout + stderr);
        Assert.Contains("      Name: Lucky Rock", stdout.Replace("\r", "").Split('\n'));
        var folder = Path.Combine(Path.GetFullPath(mirror), DataMirror.SubfolderName(data));
        Assert.Contains($"mirror {folder}: 2 copied, 0 removed, 0 unchanged (source {DataMirror.Normalize(data)})", stderr);
        Assert.True(File.Exists(Path.Combine(folder, "Mod.esm")));

        var (code2, stdout2, stderr2) = Run(mirror, "text", Path.Combine(data, "Mod.esm"), "--data", data, "--quiet");
        Assert.True(code2 == 0, stdout2 + stderr2);
        Assert.DoesNotContain("mirror ", stderr2);   // --quiet hides the summary
    }

    static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    static (string Data, string Mirror) Folders(Sandbox s) => (s.Sub("Data"), s.Sub("Mirror"));

    [Fact]
    public void A_changed_plugin_is_copied_again_whether_its_size_or_its_time_changed_and_the_copy_has_the_sources_time()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "Size.esm"), "aaaa", T0);
        Put(Path.Combine(data, "Time.esm"), "bbbb", T0);
        Put(Path.Combine(data, "Same.esm"), "cccc", T0);
        var err = new StringWriter();
        var first = DataMirror.Sync(data, mirror, true, Fast(err));
        Assert.Equal(3, first.Copied.Count);

        Put(Path.Combine(data, "Size.esm"), "aaaaaaaa", T0);                    // size only
        Put(Path.Combine(data, "Time.esm"), "BBBB", T0.AddSeconds(7));          // time only
        var r = DataMirror.Sync(data, mirror, true, Fast(err));
        Assert.Equal(["Size.esm", "Time.esm"], r.Copied);
        Assert.Equal(1, r.Unchanged);
        Assert.Equal("aaaaaaaa", File.ReadAllText(Path.Combine(r.Folder, "Size.esm")));
        Assert.Equal("BBBB", File.ReadAllText(Path.Combine(r.Folder, "Time.esm")));
        Assert.Equal(T0, File.GetLastWriteTimeUtc(Path.Combine(r.Folder, "Size.esm")));
        Assert.Equal(T0.AddSeconds(7), File.GetLastWriteTimeUtc(Path.Combine(r.Folder, "Time.esm")));
        Assert.Equal("", err.ToString());
    }

    [Fact]
    public void A_removed_plugins_copy_is_deleted_and_a_file_that_is_not_a_plugin_in_the_subfolder_is_left_alone()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "Gone.esp"), "x", T0);
        Put(Path.Combine(data, "Stay.esp"), "y", T0);
        var r1 = DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        var note = Path.Combine(r1.Folder, "notes.txt");
        File.WriteAllText(note, "mine");
        File.Delete(Path.Combine(data, "Gone.esp"));
        var r2 = DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        Assert.Equal(["Gone.esp"], r2.Removed);
        Assert.False(File.Exists(Path.Combine(r2.Folder, "Gone.esp")));
        Assert.True(File.Exists(Path.Combine(r2.Folder, "Stay.esp")));
        Assert.Equal("mine", File.ReadAllText(note));
        Assert.True(File.Exists(Path.Combine(r2.Folder, DataMirror.SourceName)));
    }

    const string Sharing = "The process cannot access the file because it is being used by another process.";

    [Fact]
    public void A_locked_source_keeps_the_old_copy_and_warns_naming_the_plugin()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "Held.esm"), "old!", T0);
        Put(Path.Combine(data, "Free.esm"), "free", T0);
        var first = DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        Put(Path.Combine(data, "Held.esm"), "newer", T0.AddMinutes(5));
        Put(Path.Combine(data, "Free.esm"), "fresh", T0.AddMinutes(5));

        var err = new StringWriter();
        var settings = Fast(err);
        var tries = 0;
        var real = settings.OpenSource;
        settings.OpenSource = path =>
        {
            if (Path.GetFileName(path) != "Held.esm") return real(path);
            tries++;
            throw new IOException(Sharing);
        };
        var r = DataMirror.Sync(data, mirror, false, settings);
        Assert.Equal(3, tries);                                   // 3 tries
        Assert.Equal(["Free.esm"], r.Copied);
        Assert.Equal(["Held.esm"], r.KeptOld);
        Assert.Equal("old!", File.ReadAllText(Path.Combine(r.Folder, "Held.esm")));
        Assert.Equal("fresh", File.ReadAllText(Path.Combine(r.Folder, "Free.esm")));
        Assert.Empty(Directory.GetFiles(r.Folder, "*.partial"));
        Assert.Contains("warning: mirror: can't copy Held.esm", err.ToString());
        Assert.Contains("this run reads the older copy", err.ToString());
        Assert.Contains("1 not updated (older copy used)", r.Summary);

        // --quiet hides progress and the summary, not the warning
        var quietErr = new StringWriter();
        var q = Fast(quietErr);
        q.OpenSource = settings.OpenSource;
        DataMirror.Sync(data, mirror, true, q);
        Assert.Contains("warning: mirror: can't copy Held.esm", quietErr.ToString());
    }

    [Fact]
    public void A_locked_source_with_no_old_copy_warns_leaves_it_out_and_the_run_goes_on()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "Held.esm"), "held", T0);
        Put(Path.Combine(data, "Free.esm"), "free", T0);
        var err = new StringWriter();
        var settings = Fast(err);
        var real = settings.OpenSource;
        settings.OpenSource = path => Path.GetFileName(path) == "Held.esm" ? throw new IOException(Sharing) : real(path);
        var r = DataMirror.Sync(data, mirror, false, settings);
        Assert.Equal(["Free.esm"], r.Copied);
        Assert.Equal(["Held.esm"], r.LeftOut);
        Assert.False(File.Exists(Path.Combine(r.Folder, "Held.esm")));
        Assert.Empty(Directory.GetFiles(r.Folder, "*.partial"));
        Assert.Contains("warning: mirror: can't copy Held.esm", err.ToString());
        Assert.Contains("no older copy", err.ToString());
        Assert.Contains("1 left out (no copy)", r.Summary);
    }

    [Fact]
    public void A_held_lock_with_a_copy_of_every_plugin_uses_the_copy_as_it_is_with_a_warning_and_copies_nothing()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "A.esm"), "one!", T0);
        var first = DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        Put(Path.Combine(data, "A.esm"), "two!!", T0.AddMinutes(1));

        var err = new StringWriter();
        MirrorResult r;
        using (new FileStream(Path.Combine(first.Folder, DataMirror.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            r = DataMirror.Sync(data, mirror, true, Fast(err));      // --quiet: the warning still shows
        Assert.True(r.UsedAsIs);
        Assert.Empty(r.Copied);
        Assert.Equal("one!", File.ReadAllText(Path.Combine(first.Folder, "A.esm")));
        Assert.Contains("warning: mirror: another sf-mod-check run is still updating", err.ToString());
        Assert.StartsWith($"mirror {first.Folder}: used as it is, 1 plugins (another sf-mod-check run was updating it; source", r.Summary);
        Assert.DoesNotContain("waiting up to", err.ToString());   // the first waiting line is progress: hidden by --quiet

        // the lock was only held for that run: the next run copies
        var again = DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        Assert.Equal(["A.esm"], again.Copied);
        Assert.Equal("two!!", File.ReadAllText(Path.Combine(first.Folder, "A.esm")));
    }

    [Fact]
    public void A_held_lock_with_a_plugin_missing_waits_with_progress_lines_then_gives_up_with_a_warning()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "Have.esm"), "have", T0);
        Put(Path.Combine(data, "Missing.esm"), "miss", T0);
        var folder = DataMirror.FolderFor(mirror, data);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(data, "Have.esm"), Path.Combine(folder, "Have.esm"));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "Have.esm"), T0);

        var err = new StringWriter();
        var settings = Fast(err);
        settings.LockWait = TimeSpan.FromMilliseconds(100);
        settings.LockMaxWait = TimeSpan.FromMilliseconds(600);
        settings.LockLineEvery = TimeSpan.FromMilliseconds(150);
        MirrorResult r;
        using (new FileStream(Path.Combine(folder, DataMirror.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            r = DataMirror.Sync(data, mirror, false, settings);
        var text = err.ToString();
        Assert.Contains("mirror: another sf-mod-check run is updating the copy", text);
        Assert.Contains("mirror: still waiting for another sf-mod-check run to copy the plugins (1 of 2 copied", text);
        Assert.Contains("warning: mirror: gave up waiting for another sf-mod-check run", text);
        Assert.Contains("1 of 2 plugins have no copy and are left out", text);
        Assert.True(r.UsedAsIs);
        Assert.False(File.Exists(Path.Combine(folder, "Missing.esm")));
    }

    [Fact]
    public void A_run_that_waits_for_a_lock_gets_it_when_the_other_run_lets_go_and_then_copies()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        Put(Path.Combine(data, "A.esm"), "aaaa", T0);
        var folder = DataMirror.FolderFor(mirror, data);
        Directory.CreateDirectory(folder);
        var err = new StringWriter();
        var settings = Fast(err);
        settings.LockWait = TimeSpan.FromSeconds(5);
        var held = new FileStream(Path.Combine(folder, DataMirror.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(300); held.Dispose(); });
        release.Start();
        var r = DataMirror.Sync(data, mirror, false, settings);
        release.Join();
        Assert.False(r.UsedAsIs);
        Assert.Equal(["A.esm"], r.Copied);
        Assert.Contains("waiting up to", err.ToString());
    }

    [Fact]
    public void Two_Data_folders_get_two_subfolders_each_with_its_source_text()
    {
        using var s = new Sandbox();
        var mirror = s.Sub("Mirror");
        var d1 = s.Sub("Data1");
        var d2 = s.Sub("Data2");
        Put(Path.Combine(d1, "One.esm"), "1", T0);
        Put(Path.Combine(d2, "Two.esm"), "22", T0);
        var r1 = DataMirror.Sync(d1, mirror, true, Fast(new StringWriter()));
        var r2 = DataMirror.Sync(d2, mirror, true, Fast(new StringWriter()));
        Assert.NotEqual(r1.Folder, r2.Folder);
        Assert.Equal(DataMirror.Normalize(d1), File.ReadAllText(Path.Combine(r1.Folder, DataMirror.SourceName)).Trim());
        Assert.Equal(DataMirror.Normalize(d2), File.ReadAllText(Path.Combine(r2.Folder, DataMirror.SourceName)).Trim());
        Assert.True(File.Exists(Path.Combine(r1.Folder, "One.esm")));
        Assert.False(File.Exists(Path.Combine(r1.Folder, "Two.esm")));
        Assert.True(File.Exists(Path.Combine(r2.Folder, "Two.esm")));
        Assert.Equal(2, Directory.GetDirectories(mirror).Length);
    }

    [Fact]
    public void A_mirror_folder_inside_the_Data_folder_or_the_Data_folder_itself_is_refused_and_nothing_is_written_there()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        Put(Path.Combine(data, "A.esm"), "a", T0);
        var inside = Path.Combine(data, "Mirror");
        var e1 = Assert.Throws<MirrorException>(() => DataMirror.Sync(data, inside, true, Fast(new StringWriter())));
        Assert.Contains("SFMODCHECK_MIRROR", e1.Message);
        Assert.Contains("overlap", e1.Message);
        Assert.False(Directory.Exists(inside));
        Assert.Throws<MirrorException>(() => DataMirror.Sync(data, data, true, Fast(new StringWriter())));
        // a mirror folder that holds the Data folder is refused too
        Assert.Throws<MirrorException>(() => DataMirror.Sync(data, s.Dir, true, Fast(new StringWriter())));
        Assert.Equal(["A.esm"], Directory.GetFiles(data).Select(f => Path.GetFileName(f)!).ToArray());
    }

    [Fact]
    public void With_SFMODCHECK_MIRROR_unset_no_mirror_folder_is_made_and_the_output_is_the_same_as_with_it_set()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = Path.Combine(s.Dir, "Mirror");
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);

        var (c0, o0, e0) = Run(null, "text", Path.Combine(data, "Mod.esm"), "--data", data);
        Assert.True(c0 == 0, o0 + e0);
        Assert.DoesNotContain("mirror", e0);
        Assert.False(Directory.Exists(mirror), "a mirror folder was made with the variable unset");
        var (c1, o1, e1) = Run(mirror, "text", Path.Combine(data, "Mod.esm"), "--data", data);
        Assert.True(c1 == 0, o1 + e1);
        Assert.Equal(o0, o1);   // the same text with the copy as without
        Assert.True(Directory.Exists(mirror));
        var (c2, o2, e2) = Run("", "text", Path.Combine(data, "Mod.esm"), "--data", data);   // empty = off
        Assert.True(c2 == 0 && o2 == o0 && !e2.Contains("mirror"), o2 + e2);
    }

    [Fact]
    public void A_bad_SFMODCHECK_MIRROR_stops_with_exit_2_and_says_it_cannot_check()
    {
        using var s = new Sandbox();
        var file = Path.Combine(s.Dir, "afile.txt");
        File.WriteAllText(file, "not a folder");
        var (code, stdout, stderr) = Run(file, "text", Path.Combine(s.Dir, "nope.esm"), "--data", s.Dir);
        Assert.Equal(2, code);
        Assert.Contains("RESULT: CANNOT CHECK (SFMODCHECK_MIRROR is not a usable folder path)", stdout);
        Assert.Contains("SFMODCHECK_MIRROR is not a usable folder path", stderr);
    }

    [Fact]
    public void A_plugin_given_by_hand_inside_the_Data_folder_is_read_from_its_copy()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = Path.Combine(s.Dir, "Mirror");
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);
        var plugin = Path.Combine(data, "Mod.esm");
        var (c1, o1, e1) = Run(mirror, "text", plugin, "--data", data, "--quiet");
        Assert.True(c1 == 0, o1 + e1);
        // change the copy in place, same size and time: the run can't tell, so what it prints shows where it read from
        var copy = Path.Combine(DataMirror.FolderFor(mirror, data), "Mod.esm");
        var time = File.GetLastWriteTimeUtc(copy);
        var bytes = File.ReadAllBytes(copy);
        var at = bytes.AsSpan().IndexOf("Lucky Rock"u8);
        Assert.True(at > 0, "the made-up plugin doesn't hold the name as plain text");
        "Lucky Rack"u8.CopyTo(bytes.AsSpan(at));
        File.WriteAllBytes(copy, bytes);
        File.SetLastWriteTimeUtc(copy, time);
        var (c2, o2, e2) = Run(mirror, "text", plugin, "--data", data, "--quiet");
        Assert.True(c2 == 0, o2 + e2);
        Assert.Contains("Lucky Rack", o2);
        Assert.DoesNotContain("Lucky Rock", o2);
        var (c3, o3, e3) = Run(null, "text", plugin, "--data", data, "--quiet");
        Assert.True(c3 == 0 && o3.Contains("Lucky Rock"), o3 + e3);   // without the mirror the live plugin is read
    }

    // code review round 1 (0.33.0): triage caught the sync's overlap error as an unreadable file and went on without
    // the game's plugins; a mirror that can't be used must stop every command with exit 2
    [Fact]
    public void A_mirror_that_overlaps_the_Data_folder_stops_triage_with_exit_2()
    {
        using var s = new Sandbox();
        var data = s.Sub("Game\\Data");
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var mod = s.Sub("mod");
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text("Lucky Rock");
        using (var g = new GameData(data)) PluginWriter.Write(m, mod, g, NoGap);
        var out_ = Path.Combine(s.Dir, "triage");
        var (code, stdout, stderr) = Run(s.Dir, "triage", mod, "--game", Path.GetDirectoryName(data)!, "--out", out_, "--quiet");
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("overlap", stdout + stderr);
        Assert.Equal(["Starfield.esm"], Directory.GetFiles(data).Select(f => Path.GetFileName(f)!).ToArray());
    }

    [Fact]
    public void A_failed_sync_is_remembered_and_raised_again_as_a_MirrorException()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        Put(Path.Combine(data, "A.esm"), "a", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(new StringWriter());
        try
        {
            DataFolder.Reset(s.Dir, quiet: true);   // holds the Data folder: refused
            var e1 = Assert.Throws<MirrorException>(() => DataFolder.Plugins(data));
            var e2 = Assert.Throws<MirrorException>(() => DataFolder.Plugins(data));
            Assert.Contains("overlap", e2.Message);
            Assert.Equal(e1.Message, e2.Message);
            Assert.Empty(DataFolder.Results);
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    // code review round 1 (0.33.0): edit, diff and gap read a Data plugin's copy without checking it was made, and
    // stopped on a bare "could not find file" for a path in the mirror folder
    [Fact]
    public void Edit_diff_and_gap_say_why_when_a_Data_plugin_has_no_copy()
    {
        using var s = new Sandbox();
        var data = s.Sub("Data");
        var mirror = Path.Combine(s.Dir, "Mirror");
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod"), data, g, NoGap);
        var plugin = Path.Combine(data, "Mod.esm");
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(new StringWriter());
        try
        {
            DataFolder.Reset(mirror, quiet: true);
            var folder = DataFolder.Plugins(data);
            File.Delete(Path.Combine(folder, "Mod.esm"));   // as when the plugin was held open during the first sync
            void Says(Exception e)
            {
                Assert.IsType<FileNotFoundException>(e);
                Assert.Contains("Mod.esm couldn't be copied to the SFMODCHECK_MIRROR folder", e.Message);
            }
            Says(Assert.ThrowsAny<Exception>(() => EditProof.Run(plugin, Path.Combine(s.Dir, "Out.esm"), new EditPlan { SetLight = true }, data, [])));
            var input = new DiffInput { Path = plugin, Kind = TriageInputKind.Plugin };
            Says(Assert.ThrowsAny<Exception>(() => DiffCommand.Gather(input, Path.Combine(s.Dir, "unpacked"), data, folder)));
            Assert.False(File.Exists(Path.Combine(s.Dir, "Out.esm")));
            // gap, in process (the same sync, so the copy stays missing): the RESULT line says why
            var oldOut = Console.Out; var oldErr = Console.Error;
            var o = new StringWriter(); var e = new StringWriter();
            int code;
            Console.SetOut(o); Console.SetError(e);
            try { code = GapCheck.Command([plugin, "--data", data, "--quiet"], "9.9.9", "byline"); }
            finally { Console.SetOut(oldOut); Console.SetError(oldErr); }
            Assert.True(code == 2, o.ToString() + e);
            Assert.Contains("Mod.esm couldn't be copied to the SFMODCHECK_MIRROR folder", o.ToString());
            // code review round 2 (0.33.0): the older --gap-check form read the live plugin, not its copy
            o = new StringWriter(); e = new StringWriter();
            Console.SetOut(o); Console.SetError(e);
            try { code = GapCheck.Cli([plugin, "--data", data, "--quiet"]); }
            finally { Console.SetOut(oldOut); Console.SetError(oldErr); }
            Assert.True(code == 2, o.ToString() + e);
            Assert.Contains("Mod.esm couldn't be copied to the SFMODCHECK_MIRROR folder", e.ToString());
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    // 0.36.1: edit wrote its new file from an older copy of its input, with only a warning. It stops now, and since
    // 0.37.0 clean does too; every other command still reads the older copy with the warning.

    /// <summary>A made-up Data folder with a base game and a Mod.esm holding one item of the given name.</summary>
    static string PutMod(string data, string itemName, DateTime time)
    {
        if (!File.Exists(Path.Combine(data, "Starfield.esm")))
            using (var g = new GameData(data)) PluginWriter.Write(BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game"), data, g, NoGap);
        var m = BuildKit.Plugin.New("Mod.esm", PluginStyle.Full, "test", "made-up mod");
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text(itemName);
        var path = Path.Combine(data, "Mod.esm");
        File.Delete(path);
        using (var g = new GameData(data)) PluginWriter.Write(m, data, g, NoGap);
        File.SetLastWriteTimeUtc(path, time);
        return path;
    }

    static FileStream HoldLock(string mirror, string data) =>
        new(Path.Combine(DataMirror.FolderFor(mirror, data), DataMirror.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    static (int Code, string Stdout, string Stderr) Edit(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        return (EditCommand.Run(args, "9.9.9", "byline", o, e), o.ToString(), e.ToString());
    }

    [Fact]
    public void Edit_stops_when_its_inputs_copy_was_kept_old_and_other_commands_go_on_with_the_warning()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        var plugin = PutMod(data, "Old Rock", T0);
        var err = new StringWriter();
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(err);
        try
        {
            DataMirror.Sync(data, mirror, true, DataMirror.Settings);
            PutMod(data, "Newer Rock", T0.AddMinutes(5));
            var real = DataMirror.Settings.OpenSource;
            DataMirror.Settings.OpenSource = path => Path.GetFileName(path) == "Mod.esm" ? throw new IOException(Sharing) : real(path);
            DataFolder.Reset(mirror, quiet: true);
            var newFile = Path.Combine(s.Dir, "Out.esm");
            var (code, stdout, stderr) = Edit(plugin, "--out", newFile, "--set-light", "--data", data);
            Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
            Assert.Contains("RESULT: REFUSED (The copy of Mod.esm in the SFMODCHECK_MIRROR folder", stdout);
            Assert.Contains("is out of date", stdout);
            Assert.Contains("Close any program that has Mod.esm open", stderr);
            Assert.Contains("Run edit again when the mod manager has finished", stderr);
            Assert.False(File.Exists(newFile), "a new file was made from the older copy");
            Assert.Contains("warning: mirror: can't copy Mod.esm", err.ToString());
            // --json says the same
            var (jcode, json, _) = Edit(plugin, "--out", newFile, "--set-light", "--data", data, "--json");
            Assert.Equal(2, jcode);
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            Assert.Equal("refused", (string?)node["result"]);
            Assert.Contains("Mod.esm", (string?)node["error"]);
            Assert.Contains("mod manager has finished", (string?)node["fix"]);
            // another command reads the older copy, as before
            var input = new DiffInput { Path = plugin, Kind = TriageInputKind.Plugin };
            DiffCommand.Gather(input, Path.Combine(s.Dir, "unpacked"), data, DataFolder.Plugins(data));

            // a plugin outside the Data folder is never copied: edit reads it live, whatever its namesake's copy is
            var build = PutMod(s.Sub("build"), "Built Rock", T0);
            var (bcode, bout, berr) = Edit(build, "--out", newFile, "--set-light", "--data", data);
            Assert.True(bcode == 0, $"exit {bcode}\n{bout}{berr}");
            Assert.Contains("RESULT: KEPT", bout);
            Assert.True(File.ReadAllBytes(newFile).AsSpan().IndexOf("Built Rock"u8) > 0, "the new file isn't made from the build folder's plugin");
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    [Fact]
    public void Edit_goes_on_when_another_run_holds_the_lock_but_its_inputs_copy_is_current()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        var plugin = PutMod(data, "Lucky Rock", T0);
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(new StringWriter());
        try
        {
            DataMirror.Sync(data, mirror, true, DataMirror.Settings);
            DataFolder.Reset(mirror, quiet: true);
            using var held = HoldLock(mirror, data);
            var newFile = Path.Combine(s.Dir, "Out.esm");
            var (code, stdout, stderr) = Edit(plugin, "--out", newFile, "--set-light", "--data", data);
            Assert.True(code == 0, $"exit {code}\n{stdout}{stderr}");
            Assert.True(DataFolder.Results.Single().UsedAsIs);
            Assert.True(File.Exists(newFile));
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    [Fact]
    public async Task The_exe_stops_edit_but_not_text_when_another_program_holds_the_lock_and_the_copy_is_older()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        var plugin = PutMod(data, "Old Rock", T0);
        DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        PutMod(data, "Newer Rock", T0.AddMinutes(5));
        var newFile = Path.Combine(s.Dir, "Out.esm");
        using var held = HoldLock(mirror, data);   // this test is the other program: both runs wait their 10 s side by side
        var edit = Task.Run(() => Run(mirror, "edit", plugin, "--out", newFile, "--set-light", "--data", data, "--quiet"));
        var text = Task.Run(() => Run(mirror, "text", plugin, "--data", data, "--quiet"));
        var (code, stdout, stderr) = await edit;
        var (tcode, tout, terr) = await text;
        Assert.True(tcode == 0, $"exit {tcode}\n{tout}{terr}");
        Assert.Contains("Old Rock", tout);
        Assert.Contains("warning: mirror: another sf-mod-check run is still updating", terr);
        Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
        Assert.Contains("RESULT: REFUSED (The copy of Mod.esm in the SFMODCHECK_MIRROR folder", stdout);
        Assert.Contains("Run edit again when the mod manager has finished", stderr);
        Assert.False(File.Exists(newFile), "a new file was made from the older copy");
    }

    /// <summary>PutMod's Mod.esm with a copy of a base item that changes nothing, so clean has something to remove.</summary>
    static string PutDirtyMod(string data, string itemName, DateTime time, string file = "Mod.esm")
    {
        if (!File.Exists(Path.Combine(data, "Starfield.esm")))
        {
            var b = BuildKit.Plugin.New("Starfield.esm", PluginStyle.Full, "test", "made-up base game");
            b.MiscItems.AddNew("B_Rock").Value = 5;
            using var bg = new GameData(data);
            PluginWriter.Write(b, data, bg, NoGap);
        }
        var m = BuildKit.Plugin.New(file, PluginStyle.Full, "test", "made-up mod");
        m.MiscItems.AddNew("L_Rock").Name = Localized.Text(itemName);
        var path = Path.Combine(data, file);
        File.Delete(path);
        using (var g = new GameData(data))
        {
            m.MiscItems.GetOrAddAsOverride(g.Open("Starfield.esm").MiscItems.Single());
            PluginWriter.Write(m, data, g, NoGap);
        }
        File.SetLastWriteTimeUtc(path, time);
        return path;
    }

    static (int Code, string Stdout, string Stderr) Clean(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        return (CleanCommand.Run(args, "9.9.9", "byline", o, e), o.ToString(), e.ToString());
    }

    /// <summary>0.37.0: copy writes a plugin from the one the records come from and, with --into, from another. Neither can be an older copy.</summary>
    [Theory]
    [InlineData("Mod.esm")]
    [InlineData("Mine.esm")]
    public void Copy_stops_when_the_copy_of_a_plugin_it_reads_was_kept_old(string old)
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        foreach (var name in new[] { "Mod.esm", "Mine.esm" }) PutDirtyMod(data, "Old Rock", T0, name);
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(new StringWriter());
        try
        {
            DataMirror.Sync(data, mirror, true, DataMirror.Settings);
            PutDirtyMod(data, "Newer Rock", T0.AddMinutes(5), old);
            var real = DataMirror.Settings.OpenSource;
            DataMirror.Settings.OpenSource = path => Path.GetFileName(path) == old ? throw new IOException(Sharing) : real(path);
            DataFolder.Reset(mirror, quiet: true);
            var made = Path.Combine(s.Dir, "New.esm");
            (int Code, string Stdout, string Stderr) Copy()
            {
                var (o, e) = (new StringWriter(), new StringWriter());
                return (CopyCommand.Run([Path.Combine(data, "Mod.esm"), "--record", "L_Rock", "--as-new", "--prefix", "N_", "--into", Path.Combine(data, "Mine.esm"), "--out", made, "--data", data], "9.9.9", "byline", o, e), o.ToString(), e.ToString());
            }
            var (code, stdout, stderr) = Copy();
            Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
            Assert.StartsWith($"RESULT: REFUSED (The copy of {old} in the SFMODCHECK_MIRROR folder is out of date", ExeTests.ResultLine(stdout));
            Assert.Contains("Run copy again", stderr);
            Assert.False(File.Exists(made), "something was written");

            DataMirror.Settings.OpenSource = real;
            DataFolder.Reset(mirror, quiet: true);
            (code, stdout, stderr) = Copy();
            Assert.True(code == 0, $"exit {code}\n{stdout}{stderr}");
        }
        finally { DataFolder.Reset(); DataMirror.Settings = before; }
    }

    [Fact]
    public void The_exe_stops_clean_when_another_program_holds_the_plugin_open_and_the_copy_is_older()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        var plugin = PutDirtyMod(data, "Old Rock", T0);
        DataMirror.Sync(data, mirror, true, Fast(new StringWriter()));
        PutDirtyMod(data, "Newer Rock", T0.AddMinutes(5));
        var outDir = Path.Combine(s.Dir, "cleaned");
        string[] args = ["clean", plugin, "--out", outDir, "--data", data, "--quiet"];
        using (new FileStream(plugin, FileMode.Open, FileAccess.Read, FileShare.None))   // this test is the other program
        {
            var (code, stdout, stderr) = Run(mirror, args);
            Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
            Assert.StartsWith("RESULT: CANNOT CLEAN (The copy of Mod.esm in the SFMODCHECK_MIRROR folder is out of date", ExeTests.ResultLine(stdout));
            Assert.Contains("Close any program that has Mod.esm open", stderr);
            Assert.Contains("Run clean again", stderr);
            Assert.Contains("warning: mirror: can't copy Mod.esm", stderr);
            Assert.False(Directory.Exists(outDir), "something was written");
        }
        // the other program is closed: the same command cleans the new version
        var (code2, stdout2, stderr2) = Run(mirror, args);
        Assert.True(code2 == 0, $"exit {code2}\n{stdout2}{stderr2}");
        Assert.StartsWith("RESULT: CLEANED", ExeTests.ResultLine(stdout2));
        Assert.True(File.ReadAllBytes(Path.Combine(outDir, "Mod.esm")).AsSpan().IndexOf("Newer Rock"u8) > 0, "the cleaned plugin isn't made from the newer version");
    }

    [Fact]
    public void Clean_refuses_only_the_plugins_whose_copy_is_older()
    {
        using var s = new Sandbox();
        var (data, mirror) = Folders(s);
        var stale = PutDirtyMod(data, "Old Rock", T0);
        PutDirtyMod(data, "Other Rock", T0, "Other.esm");
        var before = DataMirror.Settings;
        DataMirror.Settings = Fast(new StringWriter());
        try
        {
            DataMirror.Sync(data, mirror, true, DataMirror.Settings);
            PutDirtyMod(data, "Newer Rock", T0.AddMinutes(5));
            // another sf-mod-check run is still updating the copies: only Mod.esm's differs from its plugin
            DataFolder.Reset(mirror, quiet: true);
            using (HoldLock(mirror, data))
            {
                var outDir = Path.Combine(s.Dir, "all");
                var (code, stdout, stderr) = Clean(data, "--out", outDir, "--data", data);
                Assert.True(code == 2, $"exit {code}\n{stdout}{stderr}");
                Assert.StartsWith("RESULT: NOT ALL CLEANED (1 cleaned, 1 refused, 1 skipped", ExeTests.ResultLine(stdout));
                Assert.Contains("another sf-mod-check run is still updating the copies", stdout);
                Assert.Contains("Run clean again when the mod manager has finished and the other sf-mod-check run has ended", stdout);
                Assert.False(File.Exists(Path.Combine(outDir, "Mod.esm")));
                Assert.Contains("The copy of Mod.esm", File.ReadAllText(Path.Combine(outDir, CleanReport.MdName)));
                Assert.True(File.Exists(Path.Combine(outDir, "Other.esm")));

                // a preview would list the older version's changes, so it is refused too
                var (pcode, pout, _) = Clean(stale, "--preview", "--out", Path.Combine(s.Dir, "preview"), "--data", data);
                Assert.Equal(2, pcode);
                Assert.StartsWith("RESULT: CANNOT CLEAN (The copy of Mod.esm", ExeTests.ResultLine(pout));
                Assert.False(Directory.Exists(Path.Combine(s.Dir, "preview")));

                // a plugin outside the Data folder is never copied: clean reads it live, whatever its namesake's copy is
                var build = PutDirtyMod(s.Sub("build"), "Built Rock", T0);
                var (bcode, bout, berr) = Clean(build, "--out", Path.Combine(s.Dir, "built"), "--data", data);
                Assert.True(bcode == 0, $"exit {bcode}\n{bout}{berr}");
                Assert.True(File.ReadAllBytes(Path.Combine(s.Dir, "built", "Mod.esm")).AsSpan().IndexOf("Built Rock"u8) > 0);
            }
        }
        finally
        {
            DataFolder.Reset();
            DataMirror.Settings = before;
        }
    }

    /// <summary>The built program with SFMODCHECK_MIRROR set to mirror (null = not set; ExeTests.RunSplit always clears it).</summary>
    internal static (int Code, string Stdout, string Stderr) Run(string? mirror, params string[] args)
    {
        var dir = AppContext.BaseDirectory;
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sf-mod-check.exe" : "sf-mod-check");
        var psi = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(dir, "sf-mod-check.dll") } };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["SFMODCHECK_CACHE_DIR"] = Path.Combine(TestSetup.RunDir, "exe-cache");
        if (mirror == null) psi.Environment.Remove("SFMODCHECK_MIRROR");
        else psi.Environment["SFMODCHECK_MIRROR"] = mirror;
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(120_000), "sf-mod-check didn't finish in 2 minutes");
        return (p.ExitCode, stdout.Result, stderr.Result);
    }
}
