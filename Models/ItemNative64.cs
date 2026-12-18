using System.Runtime.InteropServices;

// 64-bit UHeroEquipmentNative + BaseEquipmentName block, starting at UObject + 0x58
// (ObjectArchetype). Every field offset is live-verified against Binaries\Win64\DunDefGame.exe
// (new dumps/x64-layout-2026-12-17.txt). Total size = 0x228 bytes (0x58..0x280).
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct ItemNative64
{
    public long EquipmentTemplate;                              // obj+0x058 (rel +0x000)

    public int R0;                                              // obj+0x060 (rel +0x008)

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)]
    public int[] StatModifiers;                                 // obj+0x064 (rel +0x00C)

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
    public DamageNative64[] DamageReductions;                   // obj+0x08C (rel +0x034, 4*12 = 48 B)

    public int WeaponDamageBonus;                               // obj+0x0BC (rel +0x064)
    public int WeaponNumberOfProjectilesBonus;                  // obj+0x0C0
    public int WeaponSpeedOfProjectilesBonus;                   // obj+0x0C4

    public DamageNative64 WeaponAdditionalDamage;               // obj+0x0C8 (12 B: Type@0xC8, Amount@0xD0)

    public float WeaponDrawScaleMultiplier;                     // obj+0x0D4
    public float MaxRandomElementalDamageMultiplier;            // obj+0x0D8
    public float WeaponSwingSpeedMultiplier;                    // obj+0x0DC

    public int Flags;                                           // obj+0x0E0

    public int WeaponReloadSpeedBonus;                          // obj+0x0E4
    public int WeaponKnockbackBonus;                            // obj+0x0E8
    public int WeaponAltDamageBonus;                            // obj+0x0EC
    public int WeaponBlockingBonus;                             // obj+0x0F0
    public int WeaponClipAmmoBonus;                             // obj+0x0F4
    public int AdditionalAllowedUpgradeResistancePoints;        // obj+0x0F8
    public int RequirementLevelOverride;                        // obj+0x0FC
    public int WeaponChargeSpeedBonus;                          // obj+0x100
    public int WeaponShotsPerSecondBonus;                       // obj+0x104

    public byte NameIndex_Base;                                 // obj+0x108
    public Quality2 NameIndex_QualityDescriptor;                // obj+0x109
    public Quality3 NameIndex_DamageReduction;                  // obj+0x10A
    public byte PrimaryColorSet;                                // obj+0x10B
    public byte SecondaryColorSet;                              // obj+0x10C

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
    public byte[] R1;                                           // obj+0x10D..0x10F

    public byte Mystery;                                        // obj+0x110
    public byte ManualLR;                                       // obj+0x111
    public EquipmentType EquipmentType;                         // obj+0x112

    // bHideQualityDescriptors (0x113), bEquipmentFeatureByte1 (0x114),
    // bEquipmentFeatureByte2 (0x115) + 2 alignment pad bytes -> PrimaryColorSets @ 0x118
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)]
    public byte[] R2;                                           // obj+0x113..0x117

    public NativeArray64 PrimaryColorSets;                      // obj+0x118 (16 B)
    public NativeArray64 SecondaryColorSets;                    // obj+0x128 (16 B)

    public LinearColorNative PrimaryColorOverride;              // obj+0x138 (16 B)
    public LinearColorNative SecondaryColorOverride;            // obj+0x148 (16 B)

    public int MaximumSellWorth;                                // obj+0x158
    public int MinimumSellWorth;                                // obj+0x15C
    public int ShopMinimumSellWorth;                            // obj+0x160
    public int MaxEquipmentLevel;                               // obj+0x164

    public NativeArray64 EquipmentName;                         // obj+0x168 (16 B: UserEquipmentName)
    public NativeArray64 Description;                           // obj+0x178 (16 B: EquipmentDescription)

    // 172-byte instance gap (0x188..0x234): StatEquipmentIDs[10] @ 0x188,
    // StatEquipmentTiers[10] @ 0x1B0, QualityBeamColorOverride @ 0x1D8,
    // FeatureArray[10] @ 0x1E8, EquipmentTimeStamp (16 B) @ 0x210,
    // EquipmentFeatureString (16 B) @ 0x220, equipmentTemplateUniqueID @ 0x230.
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 172)]
    public byte[] _InstancePad;                                 // obj+0x188..0x233

    public NativeArray64 ForgerName;                            // obj+0x234 (16 B: UserForgerName)

    public Vector DroppedLocation;                              // obj+0x244 (12 B)

    public int FolderID;                                        // obj+0x250
    public int Level;                                           // obj+0x254
    public int StoredMana;                                      // obj+0x258
    public int UserID;                                          // obj+0x25C

    public float MyRatingPercent;                               // obj+0x260
    public float MyRating;                                      // obj+0x264

    public int EquipmentID1;                                    // obj+0x268
    public int EquipmentID2;                                    // obj+0x26C

    public NativeArray64 BaseEquipmentName;                     // obj+0x270 (16 B: UHeroEquipment.EquipmentName)
}
