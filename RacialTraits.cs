#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Silverpine.ModdingTools;

/// <summary>Creator metadata. The effect supplies Name, Description and the fallback SpriteName.</summary>
public sealed class RacialTraitDefinition
{
    public string Id { get; set; } = "";
    public int Order { get; set; }
    /// <summary>Show this trait in the gameplay status display. False by default; creator previews are unaffected.</summary>
    public bool ShowInStatusDisplay { get; set; }
    /// <summary>Optional caller-owned icon, kept alive for the registration's lifetime.</summary>
    public Sprite? Icon { get; set; }
    /// <summary>Optional additive stats for NPC systems. Values are signed, and default to zero.</summary>
    public NpcRacialModifiers NpcModifiers { get; set; }
    /// <summary>Optional third-person dialogue text about the wearer. %NAME% expands to their name.</summary>
    public string? NpcDescription { get; set; }
    /// <summary>Optional observation for other characters in the scene. %NAME% identifies the wearer.</summary>
    public string? NpcVisibleDescription { get; set; }
    internal RacialTraitDefinition Snapshot() => new()
    { Id = Id?.Trim() ?? "", Order = Order, Icon = Icon, ShowInStatusDisplay = ShowInStatusDisplay,
      NpcModifiers = NpcModifiers, NpcDescription = NpcDescription, NpcVisibleDescription = NpcVisibleDescription };
}

public struct NpcRacialModifiers
{
    public int MaxHealth, MaxEnergy, CarryCapacity, AttackDamage, NormalArmor, FireArmor, FrostArmor;
    public bool NightVision, LargeClaws, Bioluminescence, Slow, ColdWeakness;
}

/// <summary>Attach an owned instance to an NPC to supply saved racial IDs from another mod's character data.</summary>
public sealed class NpcRacialTraitSource : MonoBehaviour
{
    public List<string> RacialIds = new();
}

/// <summary>Exact-registration handle. Disposing removes the choice, not effects already applied to a player.</summary>
public sealed class RacialTraitRegistration : IDisposable
{
    internal RacialTraitRegistration(string owner, RacialTraitDefinition definition, Type type, Func<StatusEffect> create)
    { OwnerId = owner; Definition = definition; EffectType = type; Create = create; RacialId = RacialTraits.Prefix + definition.Id; }
    internal RacialTraitDefinition Definition { get; }
    internal Func<StatusEffect> Create { get; }
    public string OwnerId { get; }
    public string Id => Definition.Id;
    /// <summary>Stable value stored in a custom player definition's racials list. Never store its display name.</summary>
    public string RacialId { get; }
    public Type EffectType { get; }
    public string DisplayName { get; internal set; } = "";
    public string Description { get; internal set; } = "";
    public string? NpcDescription => Definition.NpcDescription;
    public string? NpcVisibleDescription => Definition.NpcVisibleDescription;
    public NpcRacialModifiers NpcModifiers => Definition.NpcModifiers;
    public bool IsRegistered => RacialTraits.IsCurrent(this);
    public bool Unregister() => RacialTraits.Unregister(this);
    public void Dispose() => Unregister();
}

/// <summary>
/// Adds custom StatusEffect types to the native custom-player creator. Register on the Unity main
/// thread during plugin Awake, before definitions are used; retain registrations for the process lifetime.
/// </summary>
public static class RacialTraits
{
    internal const string Prefix = "modtools.racial:";
    private static readonly Dictionary<string, RacialTraitRegistration> active = new(StringComparer.Ordinal);
    // Keep identity reservations after disposal: existing instances still need safe serialization.
    private static readonly Dictionary<string, RacialTraitRegistration> knownIds = new(StringComparer.Ordinal);
    private static readonly Dictionary<Type, RacialTraitRegistration> knownTypes = new();
    /// <summary>Changes on successful registration, replacement or removal. Main thread only.</summary>
    public static int Revision { get; private set; }

    public static RacialTraitRegistration Register<T>(string ownerId, RacialTraitDefinition definition)
        where T : StatusEffect, new()
    {
        ownerId = ValidateId(ownerId, nameof(ownerId));
        if (definition == null) throw new ArgumentNullException(nameof(definition));
        string id = ValidateId(definition.Id, nameof(definition.Id));
        if (!id.StartsWith(ownerId + ".", StringComparison.Ordinal))
            throw new ArgumentException("Trait IDs must start with the owner ID followed by a dot. ModContext qualifies local IDs automatically.");
        Type type = typeof(T);
        if (type == typeof(StatusEffect) || type.Assembly == typeof(StatusEffect).Assembly || type == typeof(UnavailableRacialTrait))
            throw new ArgumentException("Use a distinct custom StatusEffect subclass for each trait, not a native effect type.");
        if (knownIds.TryGetValue(id, out var old) && (old.OwnerId != ownerId || old.EffectType != type))
            throw new InvalidOperationException("Trait ID '" + id + "' is reserved for another owner or effect type.");
        if (knownTypes.TryGetValue(type, out var other) && other.Id != id)
            throw new InvalidOperationException("Each trait needs its own StatusEffect type; this type already belongs to '" + other.Id + "'.");
        var copy = definition.Snapshot();
        var registration = new RacialTraitRegistration(ownerId, copy, type, () => new T());
        // Reject broken metadata before changing an existing registration. Constructors/getters must be side-effect free.
        StatusEffect sample = registration.Create();
        registration.DisplayName = sample.Name;
        registration.Description = sample.Description;
        if (string.IsNullOrWhiteSpace(registration.DisplayName) || registration.Description == null || sample.SpriteName == null)
            throw new ArgumentException("A racial effect must supply Name, Description and SpriteName (an empty sprite name is allowed).");
        active[registration.RacialId] = registration;
        knownIds[id] = registration;
        knownTypes[type] = registration;
        unchecked { Revision++; }
        return registration;
    }

    /// <summary>Ordered snapshot. No disk scan or per-frame discovery.</summary>
    public static IReadOnlyList<RacialTraitRegistration> GetRegistered() => active.Values
        .OrderBy(x => x.Definition.Order).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Look up an active trait by the exact RacialId stored in a character definition.</summary>
    public static bool TryGetRegistered(string racialId, out RacialTraitRegistration registration) =>
        TryGet(racialId, out registration);

    /// <summary>The live NPC's linked playerSILC selection, including vanilla and unavailable IDs. Treat as read-only.</summary>
    public static IReadOnlyList<string> GetNpcSelection(NeuralNPC npc)
    {
        if (npc)
        {
            var custom = npc.GetComponent<CustomNPCHandler>();
            string name = custom ? custom.customContentName : npc.npcName.ToString();
            if (!string.IsNullOrEmpty(name) && CustomContentDefinition_NPC.loaded.TryGetValue(name, out var definition) &&
                definition.enabled && (custom || definition.overrideExisting) && !string.IsNullOrEmpty(definition.customPlayerCharacterDefinitionName) &&
                CustomContentDefinition_PlayerCharacter.loaded.TryGetValue(definition.customPlayerCharacterDefinitionName, out var pc) &&
                pc.racials != null) return pc.racials;
        }
        return Array.Empty<string>();
    }

    private static IEnumerable<string> AssignedIds(NeuralNPC npc)
    {
        foreach (var id in GetNpcSelection(npc)) yield return id;
        if (!npc.TryGetComponent<NpcRacialTraitSource>(out _)) yield break;
        foreach (var source in npc.GetComponents<NpcRacialTraitSource>())
            if (source.enabled && source.RacialIds != null)
                foreach (var id in source.RacialIds) yield return id;
    }

    /// <summary>Unique active registrations on an NPC from its character selection, attached sources and live effects.</summary>
    public static IEnumerable<RacialTraitRegistration> GetForNpc(NeuralNPC npc)
    {
        if (active.Count == 0 || !npc) yield break;
        HashSet<RacialTraitRegistration>? seen = null;
        foreach (var id in AssignedIds(npc))
            if (TryGet(id, out var trait) && (seen ??= new()).Add(trait)) yield return trait;
        if (!npc.TryGetComponent<StatusEffectsTarget>(out var target)) yield break;
        foreach (var effect in target.statusEffects)
            if (effect != null && knownTypes.TryGetValue(effect.GetType(), out var trait) && trait.IsRegistered &&
                (seen ??= new()).Add(trait)) yield return trait;
    }

    /// <summary>Test a registered trait on the actual wearer. NPCs can own a selection without a party or status component.</summary>
    public static bool HasTrait<T>(GameObject wearer) where T : StatusEffect
    {
        return knownTypes.TryGetValue(typeof(T), out var trait) && trait.IsRegistered && HasTrait(wearer, trait);
    }

    /// <summary>Query another mod's trait using its stable saved ID without referencing its assembly.</summary>
    public static bool HasTrait(GameObject wearer, string racialId) =>
        TryGetRegistered(racialId, out var trait) && HasTrait(wearer, trait);

    private static bool HasTrait(GameObject wearer, RacialTraitRegistration trait)
    {
        if (!wearer) return false;
        if (wearer.TryGetComponent<NeuralNPC>(out var npc) && AssignedIds(npc).Contains(trait.RacialId, StringComparer.Ordinal))
            return true;
        if (wearer.TryGetComponent<StatusEffectsTarget>(out var target))
            foreach (var effect in target.statusEffects)
                if (effect?.GetType() == trait.EffectType) return true;
        return false;
    }

    internal static string ValidateId(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("An ID is required.", parameter);
        value = value.Trim();
        if (value.Length > 200 || value.Any(c => !(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') &&
            !(c >= '0' && c <= '9') && c != '.' && c != '-' && c != '_'))
            throw new ArgumentException("Use at most 200 ASCII letters, digits, dots, hyphens or underscores for IDs.", parameter);
        return value;
    }

    internal static bool IsCurrent(RacialTraitRegistration registration) =>
        active.TryGetValue(registration.RacialId, out var current) && ReferenceEquals(current, registration);
    internal static bool Unregister(RacialTraitRegistration registration)
    {
        if (!IsCurrent(registration) || !active.Remove(registration.RacialId)) return false;
        unchecked { Revision++; }
        return true;
    }
    internal static bool IsCustomId(string? id) => id != null && id.StartsWith(Prefix, StringComparison.Ordinal);
    internal static bool TryGet(string racialId, out RacialTraitRegistration registration) =>
        active.TryGetValue(racialId ?? "", out registration!);
    internal static bool TryGet(Type type, out RacialTraitRegistration registration) => knownTypes.TryGetValue(type, out registration!);

    // Only StatusEffectUI.Draw uses these helpers. Never filter the gameplay list, persistence,
    // or character-creator previews. Retired registrations still describe already-applied traits.
    internal static bool HideFromStatusDisplay(StatusEffect effect)
    {
        if (effect is UnavailableRacialTrait) return true;
        if (TryGet(effect.GetType(), out var registration)) return !registration.Definition.ShowInStatusDisplay;
        // Preserve the native rule for all unregistered effects, including vanilla racials.
        return effect.GetType().Name.IndexOf("racial", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static IEnumerable<StatusEffect> StatusDisplayEffects(List<StatusEffect> effects) =>
        effects.Where(effect => !HideFromStatusDisplay(effect));

    internal static StatusEffect Resolve(string racialId)
    {
        if (TryGet(racialId, out var registration))
        {
            try
            {
                StatusEffect effect = registration.Create();
                effect.remainingTurns = effect.maxTurns = -1;
                return effect;
            }
            catch (Exception ex) { FrameworkDiagnostics.Report(registration.OwnerId, "create racial trait " + registration.Id, ex); }
        }
        FrameworkDiagnostics.Record("Unavailable racial trait '" + racialId + "'. Restore its mod before playing or saving this character.");
        return new UnavailableRacialTrait(new RacialTraitRecord { RacialId = racialId });
    }

    // The game recognizes native racials by CLR name. Registered types need no special class-name convention.
    internal static IEnumerable<StatusEffect> FilterRacials(IEnumerable<StatusEffect> source, Func<StatusEffect, bool> nativePredicate) =>
        source.Where(effect => effect is UnavailableRacialTrait || knownTypes.ContainsKey(effect.GetType()) || nativePredicate(effect));

    // A failed restore must still count as the saved trait. Otherwise native reconciliation would
    // add a fresh instance and double-apply bonuses already present in the serialized player stats.
    internal static IEnumerable<string> SelectRacialIds(IEnumerable<StatusEffect> source, Func<StatusEffect, string> nativeSelector) =>
        source.Select(effect => effect is UnavailableRacialTrait missing ? missing.Record.RacialId : nativeSelector(effect));

    // Native load reconciliation must not try to apply/remove unavailable traits by the shared placeholder type.
    // Their framed saved payloads stay untouched, including when a provider temporarily isn't installed.
    internal static IEnumerable<string> ExceptAvailable(IEnumerable<string> first, IEnumerable<string> second) =>
        first.Except(second).Where(id => !IsCustomId(id) || TryGet(id, out _));

    internal static void RemoveReconciledTrait(StatusEffectsTarget target, Type type)
    {
        // A failing provider constructor resolves to a placeholder, never permission to remove
        // every missing provider's saved payload through their shared placeholder CLR type.
        if (type != typeof(UnavailableRacialTrait)) target.RemoveStatusEffectsOfType(type);
    }
}

internal sealed class RacialTraitRecord
{
    internal string Owner = "";
    internal string RacialId = "";
    internal int Position;
    internal byte[] Payload = Array.Empty<byte>();
}

// Deliberately not named Racial_*: native reconciliation must not mistake all missing IDs for one trait.
internal sealed class UnavailableRacialTrait : StatusEffect
{
    internal readonly RacialTraitRecord Record;
    internal UnavailableRacialTrait(RacialTraitRecord record) { Record = record; remainingTurns = maxTurns = -1; }
    public override string Name => "Unavailable trait";
    public override string SpriteName => "interacting";
    public override string Description => Record.RacialId + " requires its mod. Its saved data is retained, but its behavior is inactive.";
}
