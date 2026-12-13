#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Silverpine.ModdingTools;

[HarmonyPatch(typeof(MainMenuUI), nameof(MainMenuUI.GetRacialStatusEffect))]
internal static class RacialTraitResolvePatch
{
    private static bool Prefix(string racialName, ref StatusEffect __result)
    {
        if (!RacialTraits.IsCustomId(racialName)) return true;
        __result = RacialTraits.Resolve(racialName);
        return false;
    }
}

[HarmonyPatch(typeof(MainMenuUI), nameof(MainMenuUI.GetRacialIDFromStatusEffectType))]
internal static class RacialTraitIdPatch
{
    private static bool Prefix(Type racialType, ref string __result)
    {
        if (!RacialTraits.TryGet(racialType, out var registration)) return true;
        __result = registration.RacialId;
        return false;
    }
}

internal static class RacialTraitCreator
{
    private static readonly FieldInfo Selected = AccessTools.Field(typeof(CustomPlayerCharacterDefinitionEditorUI), "selectedRacialIDs")
        ?? throw new MissingFieldException("Custom player creator selectedRacialIDs");
    internal static readonly MethodInfo Refresh = AccessTools.Method(typeof(CustomPlayerCharacterDefinitionEditorUI), "UpdateRacialsRoot")
        ?? throw new MissingMethodException("Custom player creator UpdateRacialsRoot");

    internal static List<GameObject> Draw(GenericListUI list, IEnumerable<ListUIItem> native, GameObject root,
        CustomPlayerCharacterDefinitionEditorUI creator)
    {
        var selected = (List<string>)Selected.GetValue(creator);
        var choices = new List<ListUIItem>(native);
        var registrations = RacialTraits.GetRegistered();
        foreach (var registration in registrations)
            AddChoice(registration.RacialId, registration.Definition.Icon);
        // Keep missing selections visible and removable; never silently drop them on editing/resaving a definition.
        foreach (string missing in selected.Where(RacialTraits.IsCustomId).Distinct()
            .Where(id => !RacialTraits.TryGet(id, out _))) AddChoice(missing, null);
        return list.DrawIntoRoot(choices, root);

        void AddChoice(string id, Sprite? icon)
        {
            StatusEffect effect = RacialTraits.Resolve(id);
            if (icon == null) icon = Resources.Load<Sprite>("Sprites/StatusEffect/sprite_statuseffect_" + effect.SpriteName);
            choices.Add(new ListUIItem_Generic(id, icon, "", () =>
            {
                // Read the current list: native Close/SetForEdit replace it.
                var current = (List<string>)Selected.GetValue(creator);
                if (!current.Remove(id)) current.Add(id);
                Refresh.Invoke(creator, null);
            }));
        }
    }

    internal static void LabelRows(GameObject root)
    {
        foreach (Transform child in root.transform)
        {
            var label = child.GetComponentInChildren<TextMeshProUGUI>();
            if (label == null || !RacialTraits.IsCustomId(label.text)) continue;
            string id = label.text;
            StatusEffect effect = RacialTraits.Resolve(id);
            label.text = effect is UnavailableRacialTrait ? "Unavailable: " + id.Substring(RacialTraits.Prefix.Length) : effect.Name;
        }
    }
}

[HarmonyPatch(typeof(CustomPlayerCharacterDefinitionEditorUI), "UpdateRacialsRoot")]
internal static class RacialTraitCreatorPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        int changed = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(GenericListUI) && method.Name == "DrawIntoRoot")
            {
                var instance = new CodeInstruction(OpCodes.Ldarg_0);
                instance.labels.AddRange(instruction.labels); instruction.labels.Clear();
                instance.blocks.AddRange(instruction.blocks); instruction.blocks.Clear();
                yield return instance;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(RacialTraitCreator), nameof(RacialTraitCreator.Draw));
                changed++;
            }
            yield return instruction;
        }
        if (changed != 1) throw new InvalidOperationException("Unrecognized character-creator racial list; injection was not installed.");
    }
    // Native highlighting and tooltips use stable IDs first; only then replace their labels with display names.
    private static void Postfix(GameObject ___racialsRoot) => RacialTraitCreator.LabelRows(___racialsRoot);
}

[HarmonyPatch(typeof(CustomPlayerCharacterDefinitionEditorUI), nameof(CustomPlayerCharacterDefinitionEditorUI.Open))]
internal static class RacialTraitCreatorOpenPatch
{
    private static void Postfix(CustomPlayerCharacterDefinitionEditorUI __instance) => RacialTraitCreator.Refresh.Invoke(__instance, null);
}

[HarmonyPatch(typeof(StatusEffectField), nameof(StatusEffectField.SetStatusEffect))]
internal static class RacialTraitIconPatch
{
    private static void Postfix(StatusEffect statusEffect, Image ___image)
    {
        if (RacialTraits.TryGet(statusEffect.GetType(), out var registration) && registration.Definition.Icon != null)
            ___image.sprite = registration.Definition.Icon;
    }
}

[HarmonyPatch(typeof(StatusEffectUI), "Draw")]
internal static class RacialTraitStatusDisplayPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int predicates = 0, lists = 0;
        for (int i = 0; i + 3 < code.Count; i++)
        {
            if (!code[i].Calls(AccessTools.Method(typeof(object), nameof(GetType))) ||
                !code[i + 1].Calls(AccessTools.PropertyGetter(typeof(MemberInfo), nameof(MemberInfo.Name))) ||
                code[i + 2].opcode != OpCodes.Ldstr || !Equals(code[i + 2].operand, "racial") ||
                !code[i + 3].Calls(AccessTools.Method(typeof(UnityExtensions), "ContainsIgnoreCase", new[] { typeof(string), typeof(string) })))
                continue;
            // Keep instruction positions/labels stable; reject branches into the middle of the replaced expression.
            if (code.Skip(i + 1).Take(3).Any(x => x.labels.Count != 0 || x.blocks.Count != 0))
                throw new InvalidOperationException("Unsupported status-display visibility expression.");
            code[i].opcode = OpCodes.Call;
            code[i].operand = AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.HideFromStatusDisplay));
            for (int offset = 1; offset <= 3; offset++) { code[i + offset].opcode = OpCodes.Nop; code[i + offset].operand = null; }
            predicates++;
        }
        foreach (var instruction in code)
        {
            yield return instruction;
            if (instruction.opcode == OpCodes.Ldfld && instruction.operand is FieldInfo field &&
                field.DeclaringType == typeof(StatusEffectsTarget) && field.Name == nameof(StatusEffectsTarget.statusEffects))
            {
                // Both native removal and addition passes see the same filtered view. Existing hidden
                // rows are released through the native pool instead of remaining as blank HUD slots.
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.StatusDisplayEffects)));
                lists++;
            }
        }
        if (predicates != 1 || lists != 2)
            throw new InvalidOperationException("Unrecognized gameplay status display; racial visibility support was not installed.");
    }
}

[HarmonyPatch(typeof(MainMenuUI), "SetPlayerProperties")]
internal static class RacialTraitReconcilePatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        int where = 0, select = 0, except = 0, remove = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo removal && removal.DeclaringType == typeof(StatusEffectsTarget) &&
                removal.Name == "RemoveStatusEffectsOfType" && !removal.IsGenericMethod &&
                removal.GetParameters().Select(x => x.ParameterType).SequenceEqual(new[] { typeof(Type) }))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.RemoveReconciledTrait));
                remove++;
            }
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Enumerable) && method.IsGenericMethod)
            {
                Type[] arguments = method.GetGenericArguments();
                if (method.Name == "Where" && arguments.Length == 1 && arguments[0] == typeof(StatusEffect))
                {
                    instruction.operand = AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.FilterRacials));
                    where++;
                }
                if (method.Name == "Select" && arguments.SequenceEqual(new[] { typeof(StatusEffect), typeof(string) }))
                {
                    instruction.operand = AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.SelectRacialIds));
                    select++;
                }
                if (method.Name == "Except" && arguments.Length == 1 && arguments[0] == typeof(string) && method.GetParameters().Length == 2)
                {
                    instruction.operand = AccessTools.Method(typeof(RacialTraits), nameof(RacialTraits.ExceptAvailable));
                    except++;
                }
            }
            yield return instruction;
        }
        if (where != 1 || select != 1 || except != 2 || remove != 1) throw new InvalidOperationException("Unrecognized player racial reconciliation; injection was not installed.");
    }
}

internal static class RacialTraitSerializationPatch
{
    internal static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, string nativeName, string helper)
    {
        int changed = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(TypeSerializationUtility) &&
                method.Name == nativeName && method.IsGenericMethod && method.GetGenericArguments().SequenceEqual(new[] { typeof(StatusEffect) }))
            {
                instruction.operand = AccessTools.Method(typeof(RacialTraitPersistence), helper);
                changed++;
            }
            yield return instruction;
        }
        if (changed != 1) throw new InvalidOperationException("Unrecognized status-effect serialization; racial save support was not installed.");
    }
}

[HarmonyPatch(typeof(StatusEffectsTarget), nameof(StatusEffectsTarget.Serialize))]
internal static class RacialTraitSavePatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        RacialTraitSerializationPatch.Replace(instructions, "SerializeListWithType", nameof(RacialTraitPersistence.Write));
}

[HarmonyPatch(typeof(StatusEffectsTarget), nameof(StatusEffectsTarget.Deserialize))]
internal static class RacialTraitLoadPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        RacialTraitSerializationPatch.Replace(instructions, "DeserializeListWithType", nameof(RacialTraitPersistence.Read));
}
