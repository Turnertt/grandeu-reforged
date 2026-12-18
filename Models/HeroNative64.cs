using System.Runtime.InteropServices;

// 64-bit UDunDefHero editable block, starting at hero + 0x68C (HeroHealthModifier).
// Live-verified against Binaries\Win64\DunDefGame.exe (new dumps/x64-layout-2026-12-17.txt):
//   +0x68C StatModifiers[10] (40 B)
//   +0x6B4 HeroLevel (4 B), +0x6B8 HeroLevelCap (4 B), +0x6BC HeroLevelCapDemo (4 B), +0x6C0 HeroExperience (4 B)
//   +0x6C4 ManaPower .. GUIDs (56 B: 0x6C4..0x6FC — 4 MaterialInstance pointers grew 4->8 B = +16 B over x86's 40 B)
//   +0x6FC HeroName (16 B FString)
//   +0x70C colorTemplates (16 B TArray: 0x70C..0x71C)
//   +0x71C color1 (16 B), +0x72C color2 (16 B), +0x73C color3 (16 B)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct HeroNative64
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)]
    public int[] StatModifiers;                 // hero+0x68C (40 B)

    public int Level;                           // hero+0x6B4
    public int MaxLevel;                        // hero+0x6B8
    public int MaxDemoLevel;                    // hero+0x6BC
    public int Experience;                      // hero+0x6C0

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 56)]
    public byte[] R1;                           // hero+0x6C4..0x6FB

    public NativeArray64 HeroName;              // hero+0x6FC (16 B)

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
    public byte[] R2;                           // hero+0x70C..0x71B (colorTemplates TArray)

    public HeroColorNative Color1;              // hero+0x71C (16 B)
    public HeroColorNative Color2;              // hero+0x72C (16 B)
    public HeroColorNative Color3;              // hero+0x73C (16 B)
}
