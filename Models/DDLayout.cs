namespace Modinator;

// Central bitness-aware UE3/DD1 offset table.
// X86 values are the long-verified 32-bit constants (DD1_INTERNALS.md §8b).
// X64 values are live-verified from Binaries\Win64\DunDefGame.exe (2026-12-17,
// dump: new dumps/x64-layout-2026-12-17.txt).
// GameReflection / LayoutRegistry still verify and override dynamic game-class
// offsets per attach; these are the authoritative defaults and fallbacks.
internal sealed class DDLayout
{
    public bool Is64Bit { get; init; }
    public int PtrSize => Is64Bit ? 8 : 4;
    public int TArraySize => Is64Bit ? 16 : 12;

    // Core UE3 reflection headers
    public int FNameStrOffset { get; init; }
    public int UObjectSize { get; init; }
    public int UObjectInternalIndex { get; init; }
    public int UObjectOuter { get; init; }
    public int UObjectName { get; init; }
    public int UObjectClass { get; init; }
    public int UObjectArchetype { get; init; }
    public int UFieldNext { get; init; }
    public int UStructSuperField { get; init; }
    public int UStructChildren { get; init; }
    public int UStructPropertySize { get; init; }
    public int UPropertyOffset { get; init; }
    public int UBoolPropertyBitMask { get; init; }

    // Item / Hero native block bases
    public int ItemNativeOffset { get; init; }   // offset from UHeroEquipment* to EquipmentTemplate (ObjectArchetype)
    public int HeroNativeOffset { get; init; }   // offset from UDunDefHero* to HeroHealthModifier

    // Engine classes
    public int ActorLocation { get; init; }
    public int ActorFlags { get; init; }
    public int ActorWorldInfo { get; init; }
    public int ActorLifeSpan { get; init; }
    public int PawnController { get; init; }
    public int PawnNextPawn { get; init; }
    public int PawnHealth { get; init; }
    public int PawnHealthMax { get; init; }
    public int PawnPRI { get; init; }
    public int WorldInfoTimeDilation { get; init; }
    public int WorldInfoGRI { get; init; }
    public int WorldInfoNetMode { get; init; }
    public int WorldInfoGame { get; init; }
    public int WorldInfoPawnList { get; init; }
    public int PlayerControllerPlayer { get; init; }
    public int LocalPlayerViewportClient { get; init; }
    public int GriPRIArray { get; init; }
    public int PriPlayerName { get; init; }

    // Game classes
    public int ViewportHeroManager { get; init; }
    public int HeroMgrItemFolders { get; init; }
    public int HeroMgrLocalLoadedHeroes { get; init; }
    public int HeroMgrActiveHeroes { get; init; }
    public int HeroMgrItemBoxEquipments { get; init; }
    public int HeroMgrItemBoxEntries { get; init; }

    public int HeroClassDisplayName { get; init; }
    public int HeroEquipments { get; init; }
    public int HeroWeaponEquipment { get; init; }
    public int HeroBasedOnTemplate { get; init; }
    public int HeroIconMatInst { get; init; }
    public int HeroIconMaterial { get; init; }
    public int HeroStatIcons { get; init; }
    public int HeroEquipmentStatIcons { get; init; }

    public int PriMyHero { get; init; }
    public int ControllerManaPower { get; init; }
    public int ControllerMaxManaPower { get; init; }
    public int GriMaxTowerUnits { get; init; }
    public int GriLevelFlagsOffset { get; init; }
    public uint GriIsLobbyMask { get; init; }
    public uint GriIsGameplayMask { get; init; }
    public int MainTargetableActors { get; init; }
    public int DamageableTargetingTeam { get; init; }
    public int DroppedEquipFlags { get; init; }
    public int DroppedEquipObject { get; init; }

    // Item extra fields (UHeroEquipment object-relative)
    public int EquipWeaponType { get; init; }
    public int EquipIconMat { get; init; }
    public int EquipStatIcons { get; init; }
    public int EquipRandomBaseNames { get; init; }

    // MaterialInstance fields (for 2D UPK icon/portrait resolution)
    public int MatInstParent { get; init; }
    public int MicScalarParams { get; init; }
    public int MicTextureParams { get; init; }
    public int MicVectorParams { get; init; }

    public static readonly DDLayout X86 = new()
    {
        Is64Bit = false,
        FNameStrOffset = 0x10,
        UObjectSize = 0x3C,
        UObjectInternalIndex = 0x04,
        UObjectOuter = 0x28,
        UObjectName = 0x2C,
        UObjectClass = 0x34,
        UObjectArchetype = 0x38,
        UFieldNext = 0x44,
        UStructSuperField = 0x48,
        UStructChildren = 0x4C,
        UStructPropertySize = 0x50,
        UPropertyOffset = 0x6C,
        UBoolPropertyBitMask = 0x84,

        ItemNativeOffset = 0x38,
        HeroNativeOffset = 0x504,

        ActorLocation = 0x54,
        ActorFlags = 0xB0,
        ActorWorldInfo = 0x110,
        ActorLifeSpan = 0x114,
        PawnController = 0x22C,
        PawnNextPawn = 0x230,
        PawnHealth = 0x324,
        PawnHealthMax = 0x328,
        PawnPRI = 0x38C,
        WorldInfoTimeDilation = 0x374,
        WorldInfoGRI = 0x3D0,
        WorldInfoNetMode = 0x3D4,
        WorldInfoGame = 0x3FC,
        WorldInfoPawnList = 0x41C,
        PlayerControllerPlayer = 0x3B8,
        LocalPlayerViewportClient = 0x194,
        GriPRIArray = 0x264,
        PriPlayerName = 0x230,

        ViewportHeroManager = 0xCFC,
        HeroMgrItemFolders = 0x98,
        HeroMgrLocalLoadedHeroes = 0x36C,
        HeroMgrActiveHeroes = 0x378,
        HeroMgrItemBoxEquipments = 0x3A8,
        HeroMgrItemBoxEntries = 0x3B4,

        HeroClassDisplayName = 0x424,
        HeroEquipments = 0x5B0,
        HeroWeaponEquipment = 0x5C8,
        HeroBasedOnTemplate = 0x5D8,
        HeroIconMatInst = 0x544,
        HeroIconMaterial = 0x460,
        HeroStatIcons = 0x35C,
        HeroEquipmentStatIcons = 0x3B4,

        PriMyHero = 0x358,
        ControllerManaPower = 0x6B4,
        ControllerMaxManaPower = 0x6B8,
        GriMaxTowerUnits = 0x39C,
        GriLevelFlagsOffset = 0x2C4,
        GriIsLobbyMask = 0x00040000u,
        GriIsGameplayMask = 0x00080000u,
        MainTargetableActors = 0x394,
        DamageableTargetingTeam = 0x2CC,
        DroppedEquipFlags = 0x308,
        DroppedEquipObject = 0x318,

        EquipWeaponType = 0x824,
        EquipIconMat = 0x904,
        EquipStatIcons = 0x944,
        EquipRandomBaseNames = 0xA3C,

        MatInstParent = 0x90,
        MicScalarParams = 0xFC,
        MicTextureParams = 0x108,
        MicVectorParams = 0x114,
    };

    public static readonly DDLayout X64 = new()
    {
        Is64Bit = true,
        FNameStrOffset = 0x14,
        UObjectSize = 0x60,
        UObjectInternalIndex = 0x08,
        UObjectOuter = 0x40,
        UObjectName = 0x48,
        UObjectClass = 0x50,
        UObjectArchetype = 0x58,
        UFieldNext = 0x68,
        UStructSuperField = 0x60,
        UStructChildren = 0x80,
        UStructPropertySize = 0x88,
        UPropertyOffset = 0x94,
        UBoolPropertyBitMask = 0xD0,

        ItemNativeOffset = 0x58,
        HeroNativeOffset = 0x68C,

        ActorLocation = 0x80,
        ActorFlags = 0xE8,
        ActorWorldInfo = 0x14C,
        ActorLifeSpan = 0x154,
        PawnController = 0x2A4,
        PawnNextPawn = 0x2AC,
        PawnHealth = 0x3C0,
        PawnHealthMax = 0x3C4,
        PawnPRI = 0x438,
        WorldInfoTimeDilation = 0x430,
        WorldInfoGRI = 0x4B0,
        WorldInfoNetMode = 0x4B8,
        WorldInfoGame = 0x4EC,
        WorldInfoPawnList = 0x518,
        PlayerControllerPlayer = 0x498,
        LocalPlayerViewportClient = 0x1B4,
        GriPRIArray = 0x2F4,
        PriPlayerName = 0x2AC,

        ViewportHeroManager = 0xDB4,
        HeroMgrItemFolders = 0xDC,
        HeroMgrLocalLoadedHeroes = 0x500,
        HeroMgrActiveHeroes = 0x510,
        HeroMgrItemBoxEquipments = 0x550,
        HeroMgrItemBoxEntries = 0x560,

        HeroClassDisplayName = 0x57C,
        HeroEquipments = 0x754,
        HeroWeaponEquipment = 0x774,
        HeroBasedOnTemplate = 0x78C,
        HeroIconMatInst = 0x6CC,
        HeroIconMaterial = 0x5BC,
        HeroStatIcons = 0x43C,
        HeroEquipmentStatIcons = 0x494,

        PriMyHero = 0x418,
        ControllerManaPower = 0x874,
        ControllerMaxManaPower = 0x878,
        GriMaxTowerUnits = 0x484,
        GriLevelFlagsOffset = 0x368,
        GriIsLobbyMask = 0x00100000u,
        GriIsGameplayMask = 0x00200000u,
        MainTargetableActors = 0x498,
        DamageableTargetingTeam = 0x35C,
        DroppedEquipFlags = 0x3DC,
        DroppedEquipObject = 0x3EC,

        EquipWeaponType = 0x89C,
        EquipIconMat = 0x98C,
        EquipStatIcons = 0x9D4,
        EquipRandomBaseNames = 0xB00,

        MatInstParent = 0xC4,
        MicScalarParams = 0x158,
        MicTextureParams = 0x168,
        MicVectorParams = 0x178,
    };

    public static DDLayout Current => Base.Instance.TargetIs64Bit ? X64 : X86;
}
