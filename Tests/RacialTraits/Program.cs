using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using Mono.Cecil;
using Silverpine.ModdingTools;

if (args.Length != 1) throw new ArgumentException("Usage: RacialTraitChecks <game directory>");
string game = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    foreach (string directory in new[] { Path.Combine(game, "Silverpine_Data", "Managed"), Path.Combine(game, "BepInEx", "core") })
    {
        string path = Path.Combine(directory, name.Name + ".dll");
        if (File.Exists(path)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }
    return null;
};
Checks.Run(game);

static class Checks
{
    private static int passed;
    private static readonly Assembly Framework = typeof(RacialTraits).Assembly;
    private static void Check(bool value, string description)
    { if (!value) throw new Exception(description); Console.WriteLine("PASS " + description); passed++; }
    private static object? Call(string type, string name, params object?[] args) =>
        Framework.GetType("Silverpine.ModdingTools." + type)!.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args);
    private static bool Rejects<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is T || ex is TargetInvocationException { InnerException: T }) { return true; }
    }
    private static RacialTraitDefinition Def(string id, int order = 0) => new() { Id = "tests.racials." + id, Order = order };
    private static RacialTraitRegistration Register<T>(string id, int order = 0) where T : StatusEffect, new() =>
        RacialTraits.Register<T>("tests.racials", Def(id, order));
    private static byte[] Write(params StatusEffect[] effects)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        Call("RacialTraitPersistence", "Write", effects.ToList(), writer);
        return stream.ToArray();
    }
    private static List<StatusEffect> Read(byte[] bytes)
    { using var reader = new BinaryReader(new MemoryStream(bytes)); return (List<StatusEffect>)Call("RacialTraitPersistence", "Read", reader)!; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(string game)
    {
        Check(Rejects<ArgumentNullException>(() => RacialTraits.Register<StoneTrait>("tests.racials", null!)), "null definitions rejected");
        Check(Rejects<ArgumentException>(() => RacialTraits.Register<StoneTrait>("", Def("stone"))), "empty owner rejected");
        Check(Rejects<ArgumentException>(() => RacialTraits.Register<StoneTrait>("tests.racials", new() { Id = "someone.else" })), "unqualified/foreign IDs rejected");
        Check(Rejects<ArgumentException>(() => Register<StoneTrait>("../bad")), "reserved or unsafe ID characters rejected");
        Check(Rejects<ArgumentException>(() => Register<StatusEffect>("base")), "untyped base effects rejected");
        Check(Rejects<ArgumentException>(() => Register<Racial_Fur>("fur")), "native effect types cannot be hijacked");
        Check(Rejects<ArgumentException>(() => Register<BadMetadataTrait>("bad")), "invalid display metadata rejected before registration");

        var definition = Def("stone", 20);
        var stone = RacialTraits.Register<StoneTrait>("tests.racials", definition);
        definition.Id = "mutated"; definition.Order = -200;
        Check(stone.Id == "tests.racials.stone" && stone.RacialId == "modtools.racial:tests.racials.stone", "registration snapshots metadata and exposes the saved racial ID");
        using var other = Register<OtherTrait>("other", 10);
        Check(RacialTraits.GetRegistered().SequenceEqual(new[] { other, stone }), "choices sort by order then stable ID");
        Check(Rejects<InvalidOperationException>(() => Register<OtherTrait>("stone")), "different effect cannot replace an ID");
        Check(Rejects<InvalidOperationException>(() => Register<StoneTrait>("duplicate-type")), "one effect type cannot back multiple trait IDs");
        var replacement = Register<StoneTrait>("stone", 20);
        stone.Dispose();
        Check(!stone.IsRegistered && replacement.IsRegistered, "stale handle cannot remove a replacement");
        var first = (StatusEffect)Call("RacialTraits", "Resolve", replacement.RacialId)!;
        var second = (StatusEffect)Call("RacialTraits", "Resolve", replacement.RacialId)!;
        Check(first is StoneTrait && !ReferenceEquals(first, second) && first.remainingTurns == -1, "resolving returns a fresh permanent effect");
        Check(StoneTrait.Applies == 0, "registration and previews never apply gameplay effects");

        var native = new Racial_Fur { remainingTurns = -1, maxTurns = -1 };
        using (var stream = new MemoryStream())
        {
            using var writer = new BinaryWriter(stream);
            TypeSerializationUtility.SerializeListWithType(new List<StatusEffect> { native }, writer);
            Check(Write(native).SequenceEqual(stream.ToArray()), "vanilla-only status saves are byte-for-byte unchanged");
        }
        Check(Read(Write()).Count == 0, "empty native lists round-trip");
        var custom = new StoneTrait { Value = 73, remainingTurns = -1, maxTurns = -1 };
        byte[] saved = Write(native, custom, new OtherTrait { Value = 31 });
        var loaded = Read(saved);
        Check(loaded.Count == 3 && loaded[0] is Racial_Fur && loaded.OfType<StoneTrait>().Single(x => x.GetType() == typeof(StoneTrait)).Value == 73 && loaded.OfType<OtherTrait>().Single().Value == 31,
            "native effects and two independent mod traits round-trip together");
        Check(StoneTrait.Applies == 0, "loading does not double-apply bonuses already serialized by the game");
        Check(Read(Write(custom, native, new OtherTrait())).Select(x => x.GetType()).SequenceEqual(new[] { typeof(StoneTrait), typeof(Racial_Fur), typeof(OtherTrait) }),
            "custom and native effect order survives serialization");
        using (var reader = new BinaryReader(new MemoryStream(saved)))
            Check(TypeSerializationUtility.DeserializeListWithType<StatusEffect>(reader).Single() is Racial_Fur,
                "vanilla reader can still read the native list without resolving plugin CLR types");
        replacement.Dispose();
        loaded = Read(saved);
        Check(loaded.Count == 3 && loaded.Any(x => x.GetType().Name == "UnavailableRacialTrait"), "missing mod becomes an inactive placeholder without breaking other effects");
        byte[] missingSaved = Write(loaded.ToArray());
        Check(missingSaved.SequenceEqual(saved), "saving with a missing provider preserves the original payload exactly");
        Check(Write(custom).Length > 0, "disposed registration retains safe serialization for existing instances");
        Check(Rejects<InvalidOperationException>(() => Register<OtherTrait>("stone")), "disposed IDs remain reserved against reassignment");
        replacement = Register<StoneTrait>("stone");
        Check(Read(missingSaved).OfType<StoneTrait>().Single(x => x.GetType() == typeof(StoneTrait)).Value == 73, "restoring the provider recovers its saved state on next load");

        StoneTrait.FailRestore = true;
        loaded = Read(saved);
        Check(loaded.Any(x => x.GetType().Name == "UnavailableRacialTrait") && Write(loaded.ToArray()).SequenceEqual(saved),
            "broken deserializer is isolated and original payload survives a resave");
        var savedIds = ((IEnumerable<string>)Call("RacialTraits", "SelectRacialIds", loaded,
            new Func<StatusEffect, string>(effect => effect is Racial_Fur ? "Fur" : throw new Exception("Placeholder must use its own ID")))!).ToArray();
        var additions = (IEnumerable<string>)Call("RacialTraits", "ExceptAvailable", new[] { replacement.RacialId, other.RacialId }, savedIds)!;
        Check(!additions.Any(), "failed restore placeholders retain distinct identities and prevent bonus reapplication");
        StoneTrait.FailRestore = false;
        Check(Read(Write(loaded.ToArray())).OfType<StoneTrait>().Single(x => x.GetType() == typeof(StoneTrait)).Value == 73, "fixed deserializer can recover the retained bytes");
        StoneTrait.FailSave = true;
        Check(Rejects<InvalidOperationException>(() => Write(custom)), "capture errors are not silently turned into lost traits");
        StoneTrait.FailSave = false;
        Check(Rejects<InvalidDataException>(() => Write(custom, custom)), "duplicate custom trait records rejected");
        Check(Rejects<InvalidDataException>(() => Read(saved[..^1])), "truncated framed payload rejected");
        Check(Rejects<InvalidDataException>(() => Read(saved.Concat(new byte[] { 9 }).ToArray())), "unexpected trailing save data rejected");
        using var huge = Register<HugeTrait>("huge");
        Check(Rejects<InvalidDataException>(() => Write(new HugeTrait())), "oversize custom payload rejected");
        CheckBadRecords();

        var missing = (StatusEffect)Call("RacialTraits", "Resolve", "modtools.racial:tests.absent.trait")!;
        Check(missing.GetType().Name == "UnavailableRacialTrait" && missing.remainingTurns == -1, "unavailable definition IDs produce a harmless preview");
        var fakeTarget = (StatusEffectsTarget)RuntimeHelpers.GetUninitializedObject(typeof(StatusEffectsTarget));
        fakeTarget.statusEffects = new List<StatusEffect> { missing };
        Call("RacialTraits", "RemoveReconciledTrait", fakeTarget, missing.GetType());
        Check(fakeTarget.statusEffects.Single() == missing, "failed resolver cannot bulk-remove other missing provider records");
        var filtered = (IEnumerable<StatusEffect>)Call("RacialTraits", "FilterRacials", new[] { native, custom, missing },
            new Func<StatusEffect, bool>(effect => effect.GetType().Name.StartsWith("Racial")))!;
        Check(filtered.SequenceEqual(new StatusEffect[] { native, custom, missing }), "native reconciliation includes arbitrary custom classes and retains missing trait identities");
        var differences = (IEnumerable<string>)Call("RacialTraits", "ExceptAvailable",
            new[] { "Fur", replacement.RacialId, "modtools.racial:tests.absent.trait" }, Array.Empty<string>())!;
        Check(differences.SequenceEqual(new[] { "Fur", replacement.RacialId }), "reconciliation does not apply/remove unavailable placeholders by shared CLR type");
        replacement.Dispose();
        var neverApplied = (StatusEffect)Call("RacialTraits", "Resolve", replacement.RacialId)!;
        byte[] pending = Write(neverApplied);
        replacement = Register<StoneTrait>("stone");
        Check(Read(pending).Count == 0, "never-applied missing selections stay absent so native reconciliation applies them once");
        using (var context = new ModContext("tests.context"))
        {
            var owned = context.RegisterRacialTrait<ContextTrait>(new() { Id = "trait" });
            Check(owned.Id == "tests.context.trait", "ModContext qualifies IDs automatically");
            context.Dispose();
            Check(!owned.IsRegistered && Rejects<ObjectDisposedException>(() => context.RegisterRacialTrait<ContextTrait>(new() { Id = "trait" })),
                "context cleanup unregisters the exact choice and rejects reuse");
        }
        CheckVisibility();
        CheckNativeContracts(game);
        CheckTranspilers();
        replacement.Dispose();
        Check(!replacement.Unregister(), "repeated unregister is idempotent");
        Console.WriteLine($"{passed} racial-trait checks passed. Native Unity rendering still requires an in-game check.");
    }

    private static void CheckBadRecords()
    {
        byte[] Record(string marker, int count, string owner, string id, int size)
        {
            using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory);
            writer.Write(0); writer.Write(marker); writer.Write(count); writer.Write(owner); writer.Write(id); writer.Write(0); writer.Write(size);
            return memory.ToArray();
        }
        const string marker = "ModdingTools.RacialTraits.1";
        Check(Rejects<InvalidDataException>(() => Read(Record("new-format", 0, "", "", 0))), "unknown extension version rejected");
        Check(Rejects<InvalidDataException>(() => Read(Record(marker, 1025, "", "", 0))), "unbounded record counts rejected");
        Check(Rejects<InvalidDataException>(() => Read(Record(marker, 1, "tests", "modtools.racial:tests.trait", -1))), "negative payload lengths rejected");
        Check(Rejects<InvalidDataException>(() => Read(Record(marker, 1, "tests", "ordinary-id", 0))), "non-framework record IDs rejected");
        var mismatch = Read(Record(marker, 1, "another.owner", "modtools.racial:tests.racials.stone", 0));
        Check(mismatch.Single().GetType().Name == "UnavailableRacialTrait", "owner mismatch cannot activate another provider's saved record");
    }

    private static void CheckVisibility()
    {
        bool Hidden(StatusEffect effect) => (bool)Call("RacialTraits", "HideFromStatusDisplay", effect)!;
        StatusEffect[] Display(List<StatusEffect> effects) =>
            ((IEnumerable<StatusEffect>)Call("RacialTraits", "StatusDisplayEffects", effects)!).ToArray();
        using var hidden = Register<VisibilityTrait>("visibility.default");
        var metadata = Def("visibility.shown"); metadata.ShowInStatusDisplay = true;
        using var shown = RacialTraits.Register<Racial_VisibleTrait>("tests.racials", metadata);
        var hiddenEffect = new VisibilityTrait();
        var shownEffect = new Racial_VisibleTrait();
        Check(!new RacialTraitDefinition().ShowInStatusDisplay && Hidden(hiddenEffect), "racial traits hide by default without requiring racial in their class name");
        Check(!Hidden(shownEffect), "explicit opt-in displays even a class named Racial_VisibleTrait");
        metadata.ShowInStatusDisplay = false;
        Check(!Hidden(shownEffect), "registration snapshots the display preference");
        Check(Hidden(new Racial_Fur()) && !Hidden(new StatusEffect_Poison()), "native racial and normal effect visibility remain unchanged");
        Check(Hidden(new UnregisteredRacialTrait()) && !Hidden(new UnregisteredEffect()), "unregistered mod effects retain the native class-name visibility rule");
        var unavailable = (StatusEffect)Call("RacialTraits", "Resolve", "modtools.racial:tests.missing.visibility")!;
        Check(Hidden(unavailable), "missing-provider placeholders remain hidden from gameplay status icons");
        var poison = new StatusEffect_Poison();
        var gameplay = new List<StatusEffect> { hiddenEffect, shownEffect, new Racial_Fur(), poison };
        byte[] before = Write(gameplay.ToArray());
        Check(Display(gameplay).SequenceEqual(new StatusEffect[] { shownEffect, poison }), "display filters only the intended traits and retains effect order");
        Check(gameplay.Count == 4 && Write(gameplay.ToArray()).SequenceEqual(before), "visibility does not change active effects or saved data");
        Check(RacialTraits.GetRegistered().Contains(hidden) && Call("RacialTraits", "Resolve", hidden.RacialId) is VisibilityTrait,
            "hidden traits remain available for selection and character previews");
        using var replacement = RacialTraits.Register<Racial_VisibleTrait>("tests.racials", metadata);
        Check(Hidden(shownEffect) && new[] { shownEffect }.Except(Display(gameplay)).Single() == shownEffect,
            "changing visibility retires an existing displayed row on the next native redraw");
        hidden.Dispose();
        Check(Hidden(hiddenEffect), "unregistering a creator choice cannot reveal an already-applied hidden trait");
        using var context = new ModContext("tests.visibility-context");
        using var owned = context.RegisterRacialTrait<ContextVisibleTrait>(new() { Id = "shown", ShowInStatusDisplay = true });
        Check(!Hidden(new ContextVisibleTrait()), "ModContext preserves the explicit visibility opt-in");
    }

    private static void CheckNativeContracts(string game)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(game, "Silverpine_Data", "Managed", "Assembly-CSharp.dll"));
        var types = assembly.MainModule.Types;
        var creator = types.Single(t => t.Name == nameof(CustomPlayerCharacterDefinitionEditorUI));
        Check(creator.Fields.Any(f => f.Name == "selectedRacialIDs" && f.FieldType.FullName.Contains("System.String")) &&
            creator.Fields.Any(f => f.Name == "racialsRoot" && f.FieldType.Name == "GameObject"), "installed creator exposes expected selection and root fields");
        var update = creator.Methods.Single(m => m.Name == "UpdateRacialsRoot");
        Check(update.Body.Instructions.Count(i => i.Operand is MethodReference m && m.DeclaringType.Name == "GenericListUI" && m.Name == "DrawIntoRoot") == 1,
            "installed creator has exactly one native list injection point");
        var target = types.Single(t => t.Name == nameof(StatusEffectsTarget));
        Check(target.Methods.Single(m => m.Name == "Deserialize").Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "target") &&
            !target.Methods.Single(m => m.Name == "Deserialize").Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "OnApply"),
            "installed native loader attaches targets without reapplying saved bonuses");
        var main = types.Single(t => t.Name == nameof(MainMenuUI));
        Check(main.NestedTypes.Where(t => t.Name.Contains("FinishCharacterCreationCoroutine")).SelectMany(t => t.Methods)
            .Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference m && m.Name == "GetRacialStatusEffect"),
            "installed new-game coroutine uses the patched racial resolver");
        var definition = types.Single(t => t.Name == "CustomContentDefinition_PlayerCharacter");
        Check(definition.Fields.Any(f => f.Name == "racials" && f.FieldType.FullName.Contains("System.String")), "native definitions persist racial IDs as strings");
    }

    private static void CheckTranspilers()
    {
        void Rewrite(string patch, MethodBase original, string expectedHelper, int expectedCount)
        {
            // Supply the runtime's IL generator: bundled MonoMod's default Cecil generator predates .NET 9.
            var generator = new DynamicMethod("RacialTraitILProbe", typeof(void), Type.EmptyTypes, typeof(Checks).Module, true).GetILGenerator();
            var instructions = PatchProcessor.GetOriginalInstructions(original, generator);
            var rewritten = ((IEnumerable<CodeInstruction>)Call(patch, "Transpiler", instructions)!).ToArray();
            Check(rewritten.Count(i => i.operand is MethodInfo m && m.Name == expectedHelper) == expectedCount,
                patch + " rewrites the actual installed game IL");
            Check(Rejects<InvalidOperationException>(() => ((IEnumerable<CodeInstruction>)Call(patch, "Transpiler", (object)Array.Empty<CodeInstruction>())!).ToArray()),
                patch + " fails closed on unsupported game IL");
        }
        Rewrite("RacialTraitCreatorPatch", AccessTools.Method(typeof(CustomPlayerCharacterDefinitionEditorUI), "UpdateRacialsRoot"), "Draw", 1);
        Rewrite("RacialTraitReconcilePatch", AccessTools.Method(typeof(MainMenuUI), "SetPlayerProperties"), "ExceptAvailable", 2);
        Rewrite("RacialTraitSavePatch", AccessTools.Method(typeof(StatusEffectsTarget), "Serialize"), "Write", 1);
        Rewrite("RacialTraitLoadPatch", AccessTools.Method(typeof(StatusEffectsTarget), "Deserialize"), "Read", 1);
        Rewrite("RacialTraitStatusDisplayPatch", AccessTools.Method(typeof(StatusEffectUI), "Draw"), "StatusDisplayEffects", 2);
        Rewrite("RacialTraitStatusDisplayPatch", AccessTools.Method(typeof(StatusEffectUI), "Draw"), "HideFromStatusDisplay", 1);
    }
}

public class StoneTrait : StatusEffect
{
    public static int Applies;
    public static bool FailRestore, FailSave;
    public int Value;
    public override string Name => "Stone skin";
    public override string Description => "Test trait";
    public override string SpriteName => "thickskin";
    public override void OnApply() => Applies++;
    public override void Serialize(BinaryWriter writer)
    { if (FailSave) throw new InvalidOperationException("capture probe"); base.Serialize(writer); writer.Write(Value); }
    public override void Deserialize(BinaryReader reader)
    { if (FailRestore) throw new InvalidOperationException("restore probe"); base.Deserialize(reader); Value = reader.ReadInt32(); }
}
public sealed class OtherTrait : StoneTrait { }
public sealed class ContextTrait : StoneTrait { }
public sealed class BadMetadataTrait : StatusEffect { }
public sealed class HugeTrait : StoneTrait
{ public override void Serialize(BinaryWriter writer) => writer.Write(new byte[1024 * 1024 + 1]); }
public sealed class VisibilityTrait : StoneTrait { }
public sealed class Racial_VisibleTrait : StoneTrait { }
public sealed class ContextVisibleTrait : StoneTrait { }
public sealed class UnregisteredRacialTrait : StoneTrait { }
public sealed class UnregisteredEffect : StoneTrait { }
