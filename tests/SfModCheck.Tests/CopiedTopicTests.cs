// The two rules for a copied dialogue topic (0.36.0): topic-info-list, a topic whose list of lines (TIFL) names lines that
// sit under another topic, and topic-group-shared, a group header with lines of its own that still links a shared line.
// A made-up master with two topics stands in for the quest the topics are copied from. No game data.
using BuildKit;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Noggog;
using Xunit;

namespace SfModCheck.Tests;

public class CopiedTopicTests
{
    const string ListRule = "topic-info-list", GroupRule = "topic-group-shared", Source = "TestTalk.esm";

    /// <summary>The master's records: topic TT_Hello with two lines, topic TT_Shared with a group header and one line.</summary>
    sealed record Talk(FormKey Quest, FormKey Hello, FormKey Line1, FormKey Line2, FormKey SharedHeader);

    static Talk AddMaster(World w, PluginStyle style = PluginStyle.Full)
    {
        var m = Plugin.New(Source, style, "test", "made-up master with dialogue");
        var q = m.Quests.AddNew("TT_Quest");
        var hello = Topic(m, q, "TT_Hello");
        var l1 = Line(m, hello, "TT_Line1");
        var l2 = Line(m, hello, "TT_Line2");
        ListOwn(hello);
        var shared = Topic(m, q, "TT_Shared");
        var header = Line(m, shared, "TT_SharedHeader", spoken: false);
        Line(m, shared, "TT_SharedLine").DialogGroup.SetTo(header.FormKey);
        ListOwn(shared);
        PluginWriter.Write(m, w.Dir, w.Game, new WriteOptions { GapCheck = false, FixEffects = false });
        w.Game.Open(Source);
        return new(q.FormKey, hello.FormKey, l1.FormKey, l2.FormKey, header.FormKey);
    }

    static DialogTopic Topic(StarfieldMod m, Quest q, string editorId)
    {
        var t = new DialogTopic(m) { EditorID = editorId, Quest = q.ToLink<IQuestGetter>() };
        q.DialogTopics.Add(t);
        return t;
    }

    static DialogResponses Line(StarfieldMod m, DialogTopic t, string editorId, bool spoken = true)
    {
        var i = new DialogResponses(m) { EditorID = editorId };
        if (spoken) i.Responses.Add(new DialogResponse { ResponseText = "made-up line" });
        t.Responses.Add(i);
        return i;
    }

    static void ListOwn(DialogTopic t) => List(t, t.Responses.Select(r => r.FormKey).ToArray());

    static void List(DialogTopic t, params FormKey[] lines) =>
        t.TopicInfoList = lines.Select(l => (IFormLinkGetter<IDialogResponsesGetter>)l.ToLink<IDialogResponsesGetter>()).ToExtendedList();

    [Theory]
    [InlineData(PluginStyle.Full)]
    [InlineData(PluginStyle.Light)]
    public void A_copied_topic_that_lists_the_original_topics_lines_is_an_error(PluginStyle style)
    {
        using var w = new World();
        var talk = AddMaster(w, style);
        var r = w.Check(w.Build("copied", m =>
        {
            var t = Topic(m, m.Quests.First(), "SFM_CopiedTopic");
            Line(m, t, "SFM_CopiedLine");
            List(t, talk.Line1, talk.Line2);
        }));
        var f = Assert.Single(r.Findings, f => f.Check == ListRule);
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("SFM_CopiedTopic", f.Text);
        Assert.Contains("names 2 lines that belong to another topic", f.Text);
        Assert.Contains($"{talk.Line1} (in topic {talk.Hello})", f.Text);
        Assert.DoesNotContain("own", f.Text);   // a count that `clean` can change: log only
    }

    [Fact]
    public void A_line_of_another_topic_of_the_same_plugin_is_an_error_too()
    {
        using var w = new World();
        var r = w.Check(w.Build("sibling", m =>
        {
            var a = Topic(m, m.Quests.First(), "SFM_TopicA");
            var b = Topic(m, m.Quests.First(), "SFM_TopicB");
            var la = Line(m, a, "SFM_LineA");
            Line(m, b, "SFM_LineB");
            ListOwn(b);
            List(a, la.FormKey, b.Responses[0].FormKey);
        }));
        var f = Assert.Single(r.Findings, f => f.Check == ListRule);
        Assert.Contains("SFM_TopicA", f.Text);
        Assert.Contains("names 1 line that belongs to another topic", f.Text);
        Assert.DoesNotContain("own line", f.Text);
    }

    [Fact]
    public void A_topic_that_lists_its_own_lines_is_fine()
    {
        using var w = new World();
        var r = w.Check(w.Build("own", m =>
        {
            var t = Topic(m, m.Quests.First(), "SFM_OwnTopic");
            Line(m, t, "SFM_OwnLine1");
            Line(m, t, "SFM_OwnLine2");
            ListOwn(t);
        }));
        Expect.No(r, ListRule);
        Expect.No(r, GroupRule);
    }

    [Fact]
    public void An_override_that_adds_a_line_and_lists_the_masters_lines_is_fine()
    {
        using var w = new World();
        var talk = AddMaster(w);
        var r = w.Check(w.Build("override", m =>
        {
            var q = new Quest(talk.Quest, StarfieldRelease.Starfield) { EditorID = "TT_Quest" };
            m.Quests.Add(q);
            var t = new DialogTopic(talk.Hello, StarfieldRelease.Starfield) { EditorID = "TT_Hello", Quest = q.ToLink<IQuestGetter>() };
            q.DialogTopics.Add(t);
            var added = Line(m, t, "SFM_AddedLine");
            List(t, talk.Line1, added.FormKey, talk.Line2);
        }));
        Expect.No(r, ListRule);
    }

    /// <summary>`clean` keeps a cleaned plugin only when `check` finds no new ERROR in it, so the text must not change
    /// when `clean` removes a line that equals its master from under the topic.</summary>
    [Fact]
    public void Clean_keeps_a_plugin_whose_topic_has_the_error_and_a_line_like_the_masters()
    {
        using var w = new World();
        var talk = AddMaster(w);
        var master = w.Game.Open(Source).Quests.Single();
        var path = w.Build("cleaned", m =>
        {
            var q = new Quest(talk.Quest, StarfieldRelease.Starfield) { EditorID = "TT_Quest" };
            m.Quests.Add(q);
            var t = new DialogTopic(talk.Hello, StarfieldRelease.Starfield) { EditorID = "TT_Hello", Quest = q.ToLink<IQuestGetter>() };
            q.DialogTopics.Add(t);
            t.Responses.Add((DialogResponses)master.DialogTopics.First(x => x.FormKey == talk.Hello).Responses.First(x => x.FormKey == talk.Line1).DeepCopy());
            Line(m, t, "SFM_AddedLine");
            List(t, talk.Line1, talk.SharedHeader);
        });
        Assert.Single(w.Check(path).Findings, f => f.Check == ListRule);
        var o = new StringWriter();
        var code = CleanCommand.Run([path, "--data", w.Dir, "--out", Path.Combine(w.Dir, "out"), "--quiet"], "0.0.0", "", o, o);
        Assert.True(code == 0, o.ToString());
        Assert.Contains("ITMs removed: 1 (1 INFO)", o.ToString());
    }

    [Fact]
    public void A_listed_line_that_does_not_exist_is_left_to_the_links_check()
    {
        using var w = new World();
        var talk = AddMaster(w);
        var r = w.Check(w.Build("missing", m =>
        {
            var t = Topic(m, m.Quests.First(), "SFM_MissingTopic");
            List(t, Line(m, t, "SFM_MissingLine").FormKey, new FormKey(talk.Quest.ModKey, 0xABCDE));
        }));
        Expect.No(r, ListRule);
        Assert.Contains(r.Findings, f => f.Check == "links" && f.Text.Contains("0ABCDE"));
    }

    /// <summary>A topic with a group header that has the number of lines given; share: the header links the master's shared line.</summary>
    static void Group(StarfieldMod m, int lines, FormKey? share)
    {
        var t = Topic(m, m.Quests.First(), "SFM_GroupTopic");
        var header = Line(m, t, "SFM_Header", spoken: false);
        if (share is { } s) header.SharedDialog.SetTo(s);
        for (var n = 1; n <= lines; n++) Line(m, t, "SFM_GroupLine" + n).DialogGroup.SetTo(header.FormKey);
        ListOwn(t);
    }

    [Fact]
    public void A_group_header_with_its_own_lines_that_links_a_shared_line_is_a_warning()
    {
        using var w = new World();
        var talk = AddMaster(w);
        var f = Assert.Single(w.Check(w.Build("header", m => Group(m, 2, talk.SharedHeader))).Findings, f => f.Check == GroupRule);
        Assert.Equal("WARNING", f.Severity);
        Assert.Contains("SFM_Header", f.Text);
        Assert.Contains("with 2 lines of its own", f.Text);
        Assert.Contains($"{talk.SharedHeader}", f.Text);
    }

    [Fact]
    public void A_header_with_only_the_shared_link_or_only_its_own_lines_is_fine()
    {
        using var w = new World();
        var talk = AddMaster(w);
        Expect.No(w.Check(w.Build("only-shared", m => Group(m, 0, talk.SharedHeader))), GroupRule);
        Expect.No(w.Check(w.Build("only-own", m => Group(m, 2, null))), GroupRule);
    }
}
