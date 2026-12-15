using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using Silverpine.ModdingTools;
using UnityEngine;

internal static class Program
{
    private static int passed;
    private static void Check(bool value, string message)
    { if (!value) throw new Exception(message); passed++; Console.WriteLine("PASS " + message); }
    private static T Shell<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static StatusEffectsTarget Target(params StatusEffect[] effects)
    { var result = Shell<StatusEffectsTarget>(); result.statusEffects = effects.ToList(); return result; }
    private static byte[] Save(StatusEffectsTarget target)
    { using var stream = new MemoryStream(); target.Serialize(new BinaryWriter(stream)); return stream.ToArray(); }
    private static StatusEffectsTarget Load(byte[] bytes)
    { var target = Target(); using var reader = new BinaryReader(new MemoryStream(bytes)); target.Deserialize(reader); return target; }

    public static int Main()
    {
        try
        {
            Check(Type.GetType("Mono.Runtime") != null, "test uses Silverpine's actual Mono runtime");
            Type[] patches = new[] { "RacialTraitSavePatch", "RacialTraitLoadPatch", "RacialTraitResolvePatch", "RacialTraitIdPatch",
                "RacialTraitReconcilePatch", "RacialTraitCreatorPatch", "RacialTraitCreatorOpenPatch", "RacialTraitIconPatch", "RacialTraitStatusDisplayPatch" }
                .Select(name => typeof(RacialTraits).Assembly.GetType("Silverpine.ModdingTools." + name)!).ToArray();
            AccessTools.Method(typeof(FrameworkDiagnostics), "InstallPatches").Invoke(null, new object[] { "character.racial-traits", patches });
            var status = FrameworkDiagnostics.Features.Single(x => x.Id == "character.racial-traits");
            Check(status.Available, "all production racial-trait hooks installed atomically: " + status.Detail);
            foreach (MethodBase target in new MethodBase[] {
                AccessTools.Method(typeof(MainMenuUI), "GetRacialStatusEffect"), AccessTools.Method(typeof(MainMenuUI), "GetRacialIDFromStatusEffectType"),
                AccessTools.Method(typeof(MainMenuUI), "SetPlayerProperties"), AccessTools.Method(typeof(StatusEffectsTarget), "Serialize"),
                AccessTools.Method(typeof(StatusEffectsTarget), "Deserialize"), AccessTools.Method(typeof(CustomPlayerCharacterDefinitionEditorUI), "UpdateRacialsRoot"),
                AccessTools.Method(typeof(CustomPlayerCharacterDefinitionEditorUI), "Open"), AccessTools.Method(typeof(StatusEffectField), "SetStatusEffect"),
                AccessTools.Method(typeof(StatusEffectUI), "Draw") })
                Check(Harmony.GetPatchInfo(target).Owners.Contains(Plugin.PluginGuid + ".feature.character.racial-traits"),
                    "installed " + target.DeclaringType!.Name + "." + target.Name);

            var registration = RacialTraits.Register<ProbeTrait>("tests.mono", new RacialTraitDefinition { Id = "tests.mono.probe" });
            var menu = Shell<MainMenuUI>();
            Check(menu.GetRacialStatusEffect("Fur") is Racial_Fur, "native racial lookup is unchanged");
            Check(menu.GetRacialIDFromStatusEffectType(typeof(Racial_Fur)) == "Fur", "native racial identity is unchanged");
            var effect = menu.GetRacialStatusEffect(registration.RacialId) as ProbeTrait ?? throw new Exception("Custom trait lookup failed");
            Check(effect.remainingTurns == -1, "patched main-menu lookup returns custom trait");
            Check(menu.GetRacialIDFromStatusEffectType(typeof(ProbeTrait)) == registration.RacialId, "patched identity resolves arbitrary custom class names");
            var player = Target();
            int notifications = 0;
            player.OnStatusEffectsChanged += () => notifications++;
            player.AddStatusEffect(effect, -1, true);
            player.AddStatusEffect(menu.GetRacialStatusEffect(registration.RacialId), -1, true);
            Check(player.statusEffects.Count == 1 && ProbeTrait.Applied == 1 && notifications == 2, "native application applies once and uses normal status notifications");
            effect.Value = 419;
            player.statusEffects.Add(new Racial_Fur { remainingTurns = -1, maxTurns = -1 });
            byte[] bytes = Save(player);
            var restored = Load(bytes);
            Check(restored.statusEffects.Count == 2 && restored.statusEffects.OfType<ProbeTrait>().Single().Value == 419,
                "patched native save/load restores custom state alongside native effects");
            Check(restored.statusEffects.All(x => ReferenceEquals(x.target, restored)) && ProbeTrait.Applied == 1,
                "native deserialization attaches targets without double-applying traits");
            registration.Dispose();
            var missing = Load(bytes);
            Check(missing.statusEffects.Any(x => x.GetType().Name == "UnavailableRacialTrait"), "patched native load preserves a missing provider");
            Check(Save(missing).SequenceEqual(bytes), "patched native resave preserves missing provider bytes");
            using var returned = RacialTraits.Register<ProbeTrait>("tests.mono", new RacialTraitDefinition { Id = "tests.mono.probe" });
            Check(Load(Save(missing)).statusEffects.OfType<ProbeTrait>().Single().Value == 419, "reinstalled provider recovers data through native loading");
            player.RemoveStatusEffect(effect);
            Check(ProbeTrait.Expired == 1, "native effect removal invokes the provider's expiry callback");
            Check(menu.GetRacialStatusEffect("modtools.racial:tests.missing.trait").Name == "Unavailable trait", "missing definition previews no longer throw native type-resolution errors");
            CheckStatusDisplay();
            CheckOtherHooks();
            Console.WriteLine(passed + " Mono integration checks passed. Live Unity GUI rendering still requires an in-game check.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static int claims, releases;
    private static bool NoPrefabAssets(ref UnityEngine.Object[] __result)
    {
        __result = Array.Empty<UnityEngine.Object>();
        return false;
    }
    private static void CheckOtherHooks()
    {
        var harmony = new Harmony("tests.moddingtools.additional-hooks");
        // The headless Mono process has no scene assets. The native static
        // serializer initializer normally reads the prefab catalog from Unity.
        harmony.Patch(AccessTools.Method(typeof(Resources), "LoadAll", new[] { typeof(string), typeof(Type) }),
            prefix: new HarmonyMethod(typeof(Program), nameof(NoPrefabAssets)));
        var hooks = typeof(RacialTraits).Assembly.GetTypes().Where(t =>
            !t.Name.StartsWith("RacialTrait", StringComparison.Ordinal) &&
            t.GetCustomAttributes(typeof(HarmonyPatch), false).Length != 0).ToArray();
        foreach (var hook in hooks)
        {
            var patched = harmony.CreateClassProcessor(hook).Patch();
            Check(patched != null && patched.Count > 0, "installed " + hook.Name + " on Silverpine Mono");
        }
        Check(hooks.Any(t => t.Name == "SerializablePrefabDeserializePatch") &&
            hooks.Any(t => t.Name == "DialogueActionDrawPatch"), "prefab and conversation hook coverage");
    }
    private sealed class VisualBoundary : Exception { }
    private static bool StopClaim() { claims++; throw new VisualBoundary(); }
    private static bool SkipCoroutine(ref Coroutine __result) { releases++; __result = null!; return false; }

    private static void CheckStatusDisplay()
    {
        // Only replace engine-bound visuals in this isolated process. Production Draw, filtering,
        // native row retirement, trait resolution and serialization all execute their actual code.
        var fixture = new Harmony("tests.racialtraits.status-display.visuals");
        var previousPlayer = Player.Instance;
        fixture.Patch(AccessTools.Method(typeof(StatusEffectUI), "Claim"), prefix: new HarmonyMethod(typeof(Program), nameof(StopClaim)));
        fixture.Patch(AccessTools.Method(typeof(MonoBehaviour), "StartCoroutine", new[] { typeof(IEnumerator) }),
            prefix: new HarmonyMethod(typeof(Program), nameof(SkipCoroutine)));
        try
        {
            var hud = Shell<StatusEffectUI>();
            var mappings = new Dictionary<StatusEffect, StatusEffectField>();
            AccessTools.Field(typeof(StatusEffectUI), "mappings").SetValue(hud, mappings);
            var player = Shell<Player>(); Player.Instance = player;
            var menu = Shell<MainMenuUI>();
            var hidden = menu.GetRacialStatusEffect("modtools.racial:tests.mono.probe");
            var missing = menu.GetRacialStatusEffect("modtools.racial:tests.mono.absent");
            player.statusEffectsTarget = Target(hidden, new Racial_Fur(), missing);
            var draw = AccessTools.Method(typeof(StatusEffectUI), "Draw");
            byte[] before = Save(player.statusEffectsTarget);
            draw.Invoke(hud, null);
            Check(claims == 0 && mappings.Count == 0, "actual gameplay draw creates no rows for default-hidden or missing racial traits");
            Check(Save(player.statusEffectsTarget).SequenceEqual(before), "actual display draw leaves active and saved effects untouched");
            mappings[hidden] = Shell<StatusEffectField>();
            draw.Invoke(hud, null);
            Check(mappings.Count == 0 && releases == 1, "actual native draw retires an already-mapped hidden row through its release path");
            Check(menu.GetRacialStatusEffect("modtools.racial:tests.mono.probe") is ProbeTrait,
                "hidden gameplay traits still resolve for character-creator previews");

            using var visible = RacialTraits.Register<Racial_HudTrait>("tests.mono", new RacialTraitDefinition
                { Id = "tests.mono.hud", ShowInStatusDisplay = true });
            player.statusEffectsTarget = Target(new Racial_HudTrait());
            bool reachedVisuals = false;
            try { draw.Invoke(hud, null); }
            catch (TargetInvocationException ex) when (ex.InnerException is VisualBoundary) { reachedVisuals = true; }
            Check(reachedVisuals && claims == 1, "opted-in Racial-named class reaches the real native row-creation path");

            player.statusEffectsTarget = Target(new StatusEffect_Poison());
            reachedVisuals = false;
            try { draw.Invoke(hud, null); }
            catch (TargetInvocationException ex) when (ex.InnerException is VisualBoundary) { reachedVisuals = true; }
            Check(reachedVisuals && claims == 2, "ordinary native effects still reach the native row-creation path");
        }
        finally { Player.Instance = previousPlayer; fixture.UnpatchSelf(); }
    }
}

public sealed class ProbeTrait : StatusEffect
{
    public static int Applied, Expired;
    public int Value;
    public override string Name => "Mono probe";
    public override string Description => "Test-only trait";
    public override string SpriteName => "thickskin";
    public override void OnApply() => Applied++;
    public override void OnExpire() => Expired++;
    public override void Serialize(BinaryWriter writer) { base.Serialize(writer); writer.Write(Value); }
    public override void Deserialize(BinaryReader reader) { base.Deserialize(reader); Value = reader.ReadInt32(); }
}

public sealed class Racial_HudTrait : StatusEffect
{
    public override string Name => "Visible racial probe";
    public override string Description => "Test-only visible trait";
    public override string SpriteName => "thickskin";
}
