#nullable enable
using BepInEx;
using Silverpine.ModdingTools;

namespace Example.RacialTraitsMod;

[BepInPlugin(Id, "Example Racial Traits", "1.0.0")]
[BepInDependency("Saelac.Silverpine.ModdingTools", "1.15.0")]
public sealed class ExampleTraitPlugin : BaseUnityPlugin
{
    public const string Id = "example.racialtraits";
    private ModContext? context;

    private void Awake()
    {
        context = new ModContext(Id, "Example Racial Traits");
        RacialTraitRegistration trait = context.RegisterRacialTrait<StoneSkin>(new RacialTraitDefinition
        {
            Id = "stone-skin",
            NpcModifiers = new NpcRacialModifiers { NormalArmor = 2 },
            NpcDescription = "%NAME% has naturally armored skin.",
            Order = 100,
            ShowInStatusDisplay = false // Default. Opt in with true to show a gameplay status icon.
            // Icon = mySprite; // Optional. Keep the caller-owned sprite alive.
        });

        // The creator stores this automatically when the user selects it.
        // Code generating a CustomContentDefinition_PlayerCharacter can also use:
        // definition.racials.Add(trait.RacialId);
        // Saved ID: modtools.racial:example.racialtraits.stone-skin
    }

    // Do not dispose context from the BepInEx bootstrap host's OnDestroy.
    // Silverpine destroys that host during startup; registrations must survive it.
}

public sealed class StoneSkin : StatusEffect
{
    public override string Name => "Stone Skin";
    public override string Description => "+2 normal armor.";
    public override string SpriteName => "thickskin"; // Existing native icon, unless Icon was supplied.

    // These run for actual gameplay, never for constructing a creator preview.
    public override void OnApply() => Player.Instance.damagable.armorValues[DamageType.Normal] += 2;
    public override void OnExpire() => Player.Instance.damagable.armorValues[DamageType.Normal] -= 2;

    // The inherited Serialize/Deserialize preserve effect duration. Native saves already
    // preserve this armor value, so do not add the bonus again from Deserialize.
    // For extra per-instance fields, override Serialize/Deserialize and call base first.
}
