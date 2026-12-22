// The links rule on links held in script struct members. Up to 0.33.0 a struct member that pointed at a missing record
// passed `check`, because Mutagen 0.54.4's EnumerateFormLinks skipped them. Mutagen 0.55.0 (sf-mod-check 0.34.0) lists
// them, so these tests guard against a Mutagen version that skips them again. Made-up plugins only; no game data.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class StructLinkCheckTests
{
    static readonly FormKey Missing = new(ModKey.FromFileName(World.Full), 0xFFFFF0);

    static ScriptObjectProperty To(FormKey fk) => new() { Name = "Target", Object = new FormLink<IStarfieldMajorRecordGetter>(fk) };

    /// <summary>A script with the link in a struct property, or in a list of structs.</summary>
    static ScriptEntry Holder(FormKey fk, bool list = false) => new()
    {
        Name = "SfmTest:Holder",
        Properties = { list
            ? new ScriptStructListProperty { Name = "Many", Structs = { new ScriptEntryStructs { Members = { To(fk) } } } }
            : new ScriptStructProperty { Name = "One", Members = { new ScriptEntry { Properties = { To(fk) } } } } },
    };

    static List<Finding> Links(Result r) => r.Findings.Where(f => f.Check == "links").ToList();

    [Theory]
    [InlineData("struct")]
    [InlineData("list")]
    [InlineData("fragment")]
    [InlineData("alias")]
    public void A_struct_member_that_links_a_missing_record_is_an_error(string where)
    {
        using var w = new World();
        var r = w.Check(w.Build("structmissing", m =>
        {
            var q = m.Quests.AddNew("SFM_StructQuest");
            (q.Aliases ??= new()).Add(new QuestReferenceAlias { ID = 0, Name = "SFM_Alias" });
            q.VirtualMachineAdapter = where switch
            {
                "fragment" => new QuestAdapter { Script = Holder(Missing) },
                "alias" => new QuestAdapter { Aliases = { new QuestFragmentAlias
                    { Property = new ScriptObjectProperty { Object = q.ToLink<IStarfieldMajorRecordGetter>(), Alias = 0 }, Scripts = { Holder(Missing) } } } },
                _ => new QuestAdapter { Scripts = { Holder(Missing, where == "list") } },
            };
        }));
        var f = Assert.Single(Links(r));
        Assert.Equal("ERROR", f.Severity);
        Assert.Contains("SFM_StructQuest", f.Text);
        Assert.Contains("links to FFFFF0:TestFull.esm, which doesn't exist", f.Text);
    }

    [Fact]
    public void A_struct_member_that_links_an_existing_record_is_fine_and_counts_as_a_link()
    {
        using var w = new World();
        int Count(string file, bool link) => Run(w.Check(w.Build(file, m =>
        {
            var q = m.Quests.AddNew("SFM_StructQuest");
            q.VirtualMachineAdapter = new QuestAdapter { Scripts = { link ? Holder(w.FullKw) : new ScriptEntry { Name = "SfmTest:Holder" } } };
        })));
        static int Run(Result r) { Assert.Empty(Links(r)); return r.Links; }
        Assert.Equal(Count("without", false) + 1, Count("with", true));
    }

    [Fact]
    public void A_struct_member_that_links_a_deleted_record_is_a_warning()
    {
        using var w = new World();
        var r = w.Check(w.Build("structdeleted", m =>
        {
            var gone = m.Globals.AddNew("SFM_Gone");
            gone.IsDeleted = true;
            m.Quests.AddNew("SFM_StructQuest").VirtualMachineAdapter = new QuestAdapter { Scripts = { Holder(gone.FormKey) } };
        }));
        var f = Assert.Single(Links(r));
        Assert.Equal("WARNING", f.Severity);
        Assert.Contains("SFM_StructQuest", f.Text);
        Assert.Contains("which is deleted", f.Text);
    }

    // Mutagen's list for a quest holds its scenes' plain links but not their struct links, so a scene's struct link must
    // not take the quest's own link to the same record away
    [Fact]
    public void A_childs_struct_link_does_not_hide_its_quests_own_link()
    {
        using var w = new World();
        var r = w.Check(w.Build("structchild", m =>
        {
            var q = m.Quests.AddNew("SFM_StructQuest");
            q.VirtualMachineAdapter = new QuestAdapter { Scripts = { new ScriptEntry { Name = "SfmTest:Plain", Properties = { To(Missing) } } } };
            q.Scenes.Add(new Scene(m) { EditorID = "SFM_StructScene", Quest = q.ToNullableLink<IQuestGetter>(),
                VirtualMachineAdapter = new SceneAdapter { Scripts = { Holder(Missing) } } });
        }));
        var links = Links(r);
        Assert.Equal(2, links.Count);
        Assert.Single(links, f => f.Text.Contains("SFM_StructQuest"));
        Assert.Single(links, f => f.Text.Contains("SFM_StructScene"));
    }
}
