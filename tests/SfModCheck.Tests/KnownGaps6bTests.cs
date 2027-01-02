// 0.10.0 item 5b (README "Known gaps" until 0.9.1): conditions inside package target data, and alias numbers in the
// conditions of quests, dialogue responses and packages.
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Starfield;
using Xunit;

namespace SfModCheck.Tests;

public class KnownGaps6bTests
{
    static PackageDataTarget TargetWith(params Condition[] conds)
    {
        var t = new PackageDataTarget(new PackageTargetSelf());
        t.Conditions.AddRange(conds);
        return t;
    }

    [Fact]
    public void The_walker_finds_conditions_in_package_target_data()
    {
        var mod = new StarfieldMod(ModKey.FromFileName("SfmWalk.esm"), StarfieldRelease.Starfield);
        var pk = new Package(mod) { EditorID = "SFM_Package" };
        pk.Conditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 0 }, ComparisonValue = 1 });
        pk.Data[0] = TargetWith(new ConditionFloat { Data = new GetDeadConditionData(), ComparisonValue = 1 },
            new ConditionFloat { Data = new GetInFactionConditionData(), ComparisonValue = 1 });
        pk.Data[1] = new PackageDataBool { Data = true };
        var seen = new List<string>();
        ConditionWalker.ForEach(pk, c => seen.Add(c.Data.Function.ToString()));
        Assert.Equal(new[] { "GetIsAliasRef", "GetDead", "GetInFaction" }, seen);
    }

    static Package AddPackage(StarfieldMod m, params Condition[] targetConds)
    {
        var pk = new Package(m) { EditorID = "SFM_Package", OwnerQuest = m.Quests.First().ToNullableLink<IQuestGetter>() };
        pk.Data[0] = TargetWith(targetConds);
        m.Packages.Add(pk);
        return pk;
    }

    [Fact]
    public void A_package_target_condition_with_an_unknown_function_is_found()
    {
        using var w = new World();
        var p = w.Build("pkgfn", m => AddPackage(m, new ConditionFloat { Data = new UnknownConditionData { Function = (Condition.Function)9999 }, ComparisonValue = 1 }));
        var r = w.Check(p);
        Expect.Finding(r, "WARNING", "conditions", "SFM_Package");
        Expect.Finding(r, "WARNING", "conditions", "condition function 9999 isn't one sf-mod-check knows");
        Assert.DoesNotContain(r.Findings, f => f.Check == "read");
    }

    [Fact]
    public void Condition_functions_961_965_and_966_are_known_0290()
    {
        // 0.29.0 (PMTW6 plan step 7a): GetGamePlayOptionCurrentValue, IsInVehicle and AreVehiclesUnlocked (xEdit's
        // names) are real functions Mutagen 0.54.4 lacks; mods use them, so check gives no "isn't one sf-mod-check knows"
        using var w = new World();
        var p = w.Build("pkgknown", m => AddPackage(m,
            new ConditionFloat { Data = new UnknownConditionData { Function = (Condition.Function)961 }, ComparisonValue = 1 },
            new ConditionFloat { Data = new UnknownConditionData { Function = (Condition.Function)965 }, ComparisonValue = 1 },
            new ConditionFloat { Data = new UnknownConditionData { Function = (Condition.Function)966 }, ComparisonValue = 1 }));
        var r = w.Check(p);
        Assert.DoesNotContain(r.Findings, f => f.Check == "conditions" && f.Text.Contains("isn't one sf-mod-check knows"));
    }

    [Fact]
    public void A_package_target_condition_with_an_empty_form_parameter_is_found()
    {
        using var w = new World();
        var p = w.Build("pkgempty", m => AddPackage(m, new ConditionFloat { Data = new GetInCurrentLocationFormListConditionData(), ComparisonValue = 1 }));
        Expect.Finding(w.Check(p), "WARNING", "conditions", "SFM_Package");
    }

    [Fact]
    public void Alias_numbers_in_quest_response_and_package_conditions_must_be_in_the_quest()
    {
        using var w = new World();
        var p = w.Build("condalias", m =>
        {
            var q = m.Quests.First();
            q.DialogConditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 11 }, ComparisonValue = 1 });
            q.DialogTopics.First().Responses.First().Conditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 12 }, ComparisonValue = 1 });
            AddPackage(m, new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 13 }, ComparisonValue = 1 });
        });
        var r = w.Check(p);
        Expect.Finding(r, "WARNING", "conditions", "SFM_Quest");
        Expect.Finding(r, "WARNING", "conditions", "condition GetIsAliasRef tests alias 11, which its quest SFM_Quest");
        Expect.Finding(r, "WARNING", "conditions", "SFM_Info");
        Expect.Finding(r, "WARNING", "conditions", "tests alias 12, which its quest SFM_Quest");
        Expect.Finding(r, "WARNING", "conditions", "tests alias 13, which its quest SFM_Quest");
        Assert.DoesNotContain(r.Findings, f => f.Check == "scenes");
    }

    [Fact]
    public void Aliases_the_quest_has_and_packages_without_an_owner_quest_are_fine()
    {
        using var w = new World();
        var p = w.Build("condaliasok", m =>
        {
            var q = m.Quests.First();
            q.DialogConditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 0 }, ComparisonValue = 1 });
            q.DialogTopics.First().Responses.First().Conditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 0 }, ComparisonValue = 1 });
            AddPackage(m, new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 0 }, ComparisonValue = 1 });
            var loose = new Package(m) { EditorID = "SFM_LoosePackage" };   // no owner quest: no quest to check against
            loose.Conditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 40 }, ComparisonValue = 1 });
            m.Packages.Add(loose);
        });
        Expect.No(w.Check(p), "conditions");
    }

    [Fact]
    public void A_ref_collection_aliases_numbers_count_as_the_quests_aliases()
    {
        // 0.10.0 code review: AliasIds skipped collection aliases, so a condition on one warned falsely
        var mod = new StarfieldMod(ModKey.FromFileName("SfmColl.esm"), StarfieldRelease.Starfield);
        var cq = mod.Quests.AddNew("SFM_CollQuest");
        (cq.Aliases ??= new()).Add(new QuestCollectionAlias { Collection = { new CollectionAlias { ID = 5, ReferenceAlias = new QuestReferenceAlias { ID = 6 } } } });
        Assert.Equal(new uint[] { 5, 6 }, Rules.AliasIds(cq).Order());

        using var w = new World();
        var p = w.Build("condaliascoll", m =>
        {
            var q = m.Quests.First();
            q.Aliases!.Add(new QuestCollectionAlias { Collection = { new CollectionAlias { ID = 5, ReferenceAlias = new QuestReferenceAlias { ID = 6, Name = "SFM_Coll" } } } });
            q.DialogConditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 5 }, ComparisonValue = 1 });
            q.DialogTopics.First().Responses.First().Conditions.Add(new ConditionFloat { Data = new GetIsAliasRefConditionData { FirstParameter = 6 }, ComparisonValue = 1 });
        });
        Expect.No(w.Check(p), "conditions");
    }

    [Fact]
    public void Official_alias_uses_are_asked_for_only_for_official_records()
    {
        var mod = new StarfieldMod(ModKey.FromFileName("SfmWalk.esm"), StarfieldRelease.Starfield);
        var q = mod.Quests.AddNew("SFM_Quest");
        // a new record of a non-official plugin has no official versions, so the cache isn't asked
        Assert.Empty(Rules.OfficialAliasUses(null!, q, _ => false));
    }

    /// <summary>A run that stops (out of memory) while it finds out which types can hold a condition: the next plugin of a list (0.44.0) gets the right answer, and isn't told
    /// that there are none.</summary>
    [Fact]
    public void A_walk_that_stopped_half_way_leaves_no_wrong_answer()
    {
        for (var stops = 0; ; )
        {
            var left = stops + 1;
            var walker = new PartWalker(new Wanted(() => { if (--left == 0) throw new OutOfMemoryException(); }));
            try { walker.Reach(typeof(IPerkEntryPointModifyValueGetter)); Assert.InRange(stops, 3, 100); return; }
            catch (OutOfMemoryException) { stops++; }
            Assert.True(walker.Reach(typeof(IPerkEntryPointModifyValueGetter)), $"wrong after a stop at question {stops}");
        }
    }

    /// <summary>The type of a condition, as the walk asks whether a type is one.</summary>
    sealed class Wanted(Action ask) : System.Reflection.TypeDelegator(typeof(IConditionGetter))
    {
        public override bool IsAssignableFrom(Type? c) { ask(); return typeof(IConditionGetter).IsAssignableFrom(c); }
    }

    /// <summary>The same with a loop of types: Outer has an Inner and then a condition, and Inner only has an Outer. While Outer is being looked at, the answer for Inner is a
    /// guess ("no"), which is taken back at the end. The run stops at each question in turn: at the condition after Inner has its guess, and while that is taken back, too.</summary>
    [Fact]
    public void A_walk_that_stopped_half_way_leaves_no_guess_as_an_answer()
    {
        var wrong = new List<string>();
        var stops = 0;
        for (var stopped = true; stopped;)
        {
            stopped = false;
            var left = stops + 1;
            void Ask() { if (--left == 0) throw new OutOfMemoryException(); }
            MadeUp outer = new(typeof(IOuterGetter), Ask), inner = new(typeof(IInnerGetter), Ask);
            outer.Has = [new PartOf(inner), new PartOf(typeof(IConditionGetter))];
            inner.Has = [new PartOf(outer)];
            var walker = new PartWalker(new Wanted(Ask));
            try { walker.Reach(outer); }
            catch (OutOfMemoryException) { (stopped, stops) = (true, stops + 1); }
            left = 0;   // no more stops
            if (!walker.Reach(inner)) wrong.Add($"inner after stop {stops}");
            if (!walker.Reach(outer)) wrong.Add($"outer after stop {stops}");
        }
        Assert.Empty(wrong);
        Assert.InRange(stops, 10, 200);
    }

    interface IOuterGetter;
    interface IInnerGetter;

    /// <summary>A getter of Mutagen's that isn't there: the walk asks it for its parts, and every set of types asks it for its hash code.</summary>
    sealed class MadeUp(Type like, Action ask) : System.Reflection.TypeDelegator(like)
    {
        public System.Reflection.PropertyInfo[] Has = [];
        public override System.Reflection.Assembly Assembly => typeof(IConditionGetter).Assembly;
        public override System.Reflection.PropertyInfo[] GetProperties(System.Reflection.BindingFlags flags) { ask(); return Has; }
        public override int GetHashCode() { ask(); return base.GetHashCode(); }
    }

    /// <summary>A property of which only the type counts.</summary>
    sealed class PartOf(Type type) : System.Reflection.PropertyInfo
    {
        public override Type PropertyType => type;
        public override System.Reflection.ParameterInfo[] GetIndexParameters() => [];
        public override string Name => type.Name;
        public override Type? DeclaringType => null;
        public override Type? ReflectedType => null;
        public override System.Reflection.PropertyAttributes Attributes => default;
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override System.Reflection.MethodInfo[] GetAccessors(bool nonPublic) => [];
        public override System.Reflection.MethodInfo? GetGetMethod(bool nonPublic) => null;
        public override System.Reflection.MethodInfo? GetSetMethod(bool nonPublic) => null;
        public override object? GetValue(object? obj, System.Reflection.BindingFlags flags, System.Reflection.Binder? binder, object?[]? index, System.Globalization.CultureInfo? culture) => null;
        public override void SetValue(object? obj, object? value, System.Reflection.BindingFlags flags, System.Reflection.Binder? binder, object?[]? index, System.Globalization.CultureInfo? culture) { }
        public override object[] GetCustomAttributes(bool inherit) => [];
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => [];
        public override bool IsDefined(Type attributeType, bool inherit) => false;
    }
}
