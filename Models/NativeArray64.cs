using System.Runtime.InteropServices;

// 64-bit UE3 TArray / FString header (16 bytes: 8-byte data pointer + count + max).
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct NativeArray64
{
    public long Address;
    public int CurrentLength;
    public int MaximumLength;

    public NativeArray64(int length)
    {
        Address = 0;
        CurrentLength = length;
        MaximumLength = length;
    }
}
