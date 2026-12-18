using System.Runtime.InteropServices;

// 64-bit UE3 FDamageReduction / FAdditionalDamage (12 bytes under #pragma pack(4):
// 8-byte UClass* DamageType + 4-byte int Value).
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct DamageNative64
{
    public long DamageType;
    public int Value;
}
