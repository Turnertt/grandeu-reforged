using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Modinator;

internal readonly record struct DupeSession(int Pid, long Generation)
{
    public static DupeSession Current => new(Base.AttachedPid, Base.Instance.AttachmentGeneration);
    public void Check()
    {
        if (Pid == 0 || this != Current) throw new InvalidOperationException("The game connection changed. Pick the items again.");
    }
}

// What the Item Dupe source is, for ranking targets. Class alone is too
// coarse: one class (HeroEquipment) covers every weapon, every armor piece
// and most pets, so "same class" alone would recommend almost everything.
// WeaponType is null when unknown (template sources).
internal sealed record DupeSourceShape(string ClassPath, string ArchetypePath, int EquipmentType, int? WeaponType)
{
    // 2 = same base item, 1 = same kind, 0 = neither. `item` is the ItemNative(64) address.
    public int Match(long item)
    {
        if (Base.Instance.TargetIs64Bit) return Match64(item);
        return Match32(unchecked((int)item));
    }

    private int Match32(int item)
    {
        try
        {
            int obj = unchecked(item - 0x38);
            if (DupeMemory.ClassPath(obj) != ClassPath) return 0;
            int archetype = GameChain.RdInt(item);
            if (ArchetypePath.Length > 0 && GameChain.IsGamePtr(archetype) && GameReflection.ObjectPath(archetype) == ArchetypePath) return 2;
            if (Base.Instance.ReadMemory(obj + 0xDA, 1)[0] != EquipmentType) return 0;
            if (WeaponType is int weapon && EquipmentType == (int)global::EquipmentType.Weapon &&
                Base.Instance.ReadMemory(obj + DupeMemory.WeaponTypeOffset(obj), 1)[0] != weapon) return 0;
            return 1;
        }
        catch { return 0; }
    }

    private int Match64(long item)
    {
        try
        {
            long obj = item - DDLayout.X64.ItemNativeOffset;
            if (DupeMemory.ClassPath64(obj) != ClassPath) return 0;
            long archetype = Base.Instance.ReadPtr(item);
            if (ArchetypePath.Length > 0 && GameChain.IsGamePtr64(archetype) && GameReflection64.ObjectPath(archetype) == ArchetypePath) return 2;
            byte eqType = Base.Instance.ReadMemory(obj + 0x112, 1)[0];
            if (eqType != EquipmentType) return 0;
            if (WeaponType is int weapon && EquipmentType == (int)global::EquipmentType.Weapon &&
                Base.Instance.ReadMemory(obj + DupeMemory.WeaponTypeOffset64(obj), 1)[0] != weapon) return 0;
            return 1;
        }
        catch { return 0; }
    }
}

internal static class DupeMemory
{
    public const int WeaponTypeObjectOffset = 0x824; // UHeroEquipment.weaponType (EWeaponType)

    // UHeroEquipment.weaponType by name; WeaponTypeObjectOffset (live-verified,
    // DD1_INTERNALS §8b) when the reader isn't trusted this attach.
    public static int WeaponTypeOffset(int obj)
    {
        int o = GameReflection.FieldOffset(obj, "weaponType");
        return o > 0 ? o : WeaponTypeObjectOffset;
    }

    // The same byte relative to the item (ItemNative) address = object + 0x38.
    public static int WeaponTypeItemOffset(int item) => WeaponTypeOffset(unchecked(item - 0x38)) - 0x38;

    public static int WeaponTypeOffset64(long obj)
    {
        int o = GameReflection64.FieldOffset(obj, "weaponType");
        return o > 0 ? o : DDLayout.X64.EquipWeaponType;
    }

    public static int WeaponTypeItemOffset64(long item)
        => WeaponTypeOffset64(item - DDLayout.X64.ItemNativeOffset) - DDLayout.X64.ItemNativeOffset;

    public static bool IsObject64(long p)
    {
        if (!GameChain.IsGamePtr64(p) || (p & 7) != 0) return false;
        long vt = Base.Instance.ReadPtr(p);
        if (!Base.Instance.IsCodePtr(vt)) return false;
        return GameChain.IsGamePtr64(Base.Instance.ReadPtr(p + DDLayout.X64.UObjectClass));
    }

    public static ItemNative64 ReadItem64(long address)
    {
        if (!IsObject64(address - DDLayout.X64.ItemNativeOffset))
            throw new InvalidDataException("Item object is no longer available.");
        var n = Base.Push<ItemNative64>(Base.Instance.ReadMemory(address, Marshal.SizeOf<ItemNative64>()));
        if (!IsObject64(n.EquipmentTemplate) || !Enum.IsDefined(n.EquipmentType) || n.EquipmentType == EquipmentType.All ||
            n.Level < 0 || n.MaxEquipmentLevel < 0 || n.Level > 1000000 || n.MaxEquipmentLevel > 1000000)
            throw new InvalidDataException("Item layout could not be verified. Rescan before copying.");
        return n;
    }

    public static List<long> ReadArray64(long address, int limit)
    {
        if (!Base.Instance.ReadTArray(address, out long data, out int count, out int max))
            throw new InvalidDataException("Equipment list is not available yet.");
        if (count < 0 || count > limit || max < count || max > limit || (count > 0 && !GameChain.IsGamePtr64(data)))
            throw new InvalidDataException("Equipment list is not available yet.");
        if (count == 0) return new();
        byte[] b = Base.Instance.ReadMemory(data, count * 8);
        var result = new List<long>(count);
        for (int i = 0; i < count; i++)
        {
            long p = BitConverter.ToInt64(b, i * 8);
            if (GameChain.IsGamePtr64(p)) result.Add(p);
        }
        return result;
    }

    public static string ReadString64(long field)
    {
        if (!Base.Instance.ReadTArray(field, out long p, out int count, out int max))
            throw new InvalidDataException("Text is not available yet.");
        if (count == 0) return "";
        if (count < 0 || count > 16384 || max < count || max > 1048576 || !GameChain.IsGamePtr64(p))
            throw new InvalidDataException("Text is not available yet.");
        return Encoding.Unicode.GetString(Base.Instance.ReadMemory(p, count * 2)).TrimEnd('\0');
    }

    public static bool IsObject(int p)
    {
        if (!GameChain.IsGamePtr(p) || (p & 3) != 0) return false;
        uint vt = unchecked((uint)GameChain.RdInt(p));
        return vt >= 0x00400000 && vt <= 0x02000000 && GameChain.IsGamePtr(GameChain.RdInt(p + 0x34));
    }

    public static ItemNative ReadItem(int address)
    {
        if (!IsObject(unchecked(address - 0x38))) throw new InvalidDataException("Item object is no longer available.");
        var n = Base.Push<ItemNative>(Base.Instance.ReadMemory(address, Marshal.SizeOf<ItemNative>()));
        if (!IsObject(n.EquipmentTemplate) || !Enum.IsDefined(n.EquipmentType) || n.EquipmentType == EquipmentType.All ||
            n.Level < 0 || n.MaxEquipmentLevel < 0 || n.Level > 1000000 || n.MaxEquipmentLevel > 1000000)
            throw new InvalidDataException("Item layout could not be verified. Rescan before copying.");
        return n;
    }

    public static List<int> ReadArray(int address, int limit)
    {
        byte[] h = Base.Instance.ReadMemory(address, 12);
        int data = BitConverter.ToInt32(h, 0), count = BitConverter.ToInt32(h, 4), max = BitConverter.ToInt32(h, 8);
        if (count < 0 || count > limit || max < count || max > limit || (count > 0 && !GameChain.IsGamePtr(data)))
            throw new InvalidDataException("Equipment list is not available yet.");
        if (count == 0) return new();
        byte[] b = Base.Instance.ReadMemory(data, count * 4);
        var result = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            int p = BitConverter.ToInt32(b, i * 4);
            if (GameChain.IsGamePtr(p)) result.Add(p);
        }
        return result;
    }

    public static string ReadString(int field)
    {
        byte[] h = Base.Instance.ReadMemory(field, 12);
        int p = BitConverter.ToInt32(h, 0), count = BitConverter.ToInt32(h, 4), max = BitConverter.ToInt32(h, 8);
        if (count == 0) return "";
        if (count < 0 || count > 16384 || max < count || max > 1048576 || !GameChain.IsGamePtr(p))
            throw new InvalidDataException("Text is not available yet.");
        return Encoding.Unicode.GetString(Base.Instance.ReadMemory(p, count * 2)).TrimEnd('\0');
    }

    // ── Item definition vs instance state (2026-09-27) ──────────────
    //
    // The game's own FEquipmentNetInfo carries behavior flags as part of the
    // item's DEFINITION (can be upgraded, allow renaming at max, disable
    // randomization, is secondary, UseWeaponCoreStats, the Weapon*BonusUse
    // bits, level-name/requirement rules); a copy must take those from the
    // source. The same +0xA8 word also holds INSTANCE state that belongs to
    // the target and must survive: locked, was attached, shop item, the two
    // online-verified bits, added to defender store. Masks come from the
    // game by name (UBoolProperty.BitMask); the constants are the
    // live-verified fallback for the current build.
    private static readonly (string name, uint mask)[] InstanceStateBits =
    [
        ("bIsLocked", 0x8000), ("bWasAttached", 0x10000), ("bIsShopEquipment", 0x20000),
        ("bIsNameOnlineVerified", 0x80000), ("bIsForgerNameOnlineVerified", 0x100000), ("bWasAddedToDefenderStore", 0x200000),
    ];

    // Bits of the +0xA8 word that stay with the target. `sample` is any live
    // UHeroEquipment object (used only to resolve the names).
    public static uint InstanceStateMask(int sample)
    {
        uint mask = 0;
        foreach (var (name, fallback) in InstanceStateBits)
        {
            var bf = GameReflection.BoolField(sample, name);
            mask |= bf.offset == 0xA8 ? bf.mask : fallback;
        }
        return mask;
    }

    public static uint InstanceStateMask64(long sample)
    {
        uint mask = 0;
        foreach (var (name, fallback) in InstanceStateBits)
        {
            var bf = GameReflection64.BoolField(sample, name);
            mask |= bf.offset == 0xE0 ? bf.mask : fallback;
        }
        return mask;
    }

    public static int MergeFlags(int sourceFlags, int targetFlags, uint instanceMask)
        => unchecked((int)(((uint)sourceFlags & ~instanceMask) | ((uint)targetFlags & instanceMask)));

    // "UDKGame.HeroEquipment_Familiar_Melee" for a live UObject ("?" if unreadable).
    public static string ClassPath(int obj) => IsObject(obj) ? GameReflection.ObjectPath(GameChain.RdInt(obj + 0x34)) : "?";

    public static string ClassPath64(long obj)
        => IsObject64(obj) ? GameReflection64.ObjectPath(Base.Instance.ReadPtr(obj + DDLayout.X64.UObjectClass)) : "?";

    public static string ArchetypeClassPath(int itemAddress) => ClassPath(GameChain.RdInt(itemAddress));

    public static string ArchetypeClassPath64(long itemAddress) => ClassPath64(Base.Instance.ReadPtr(itemAddress));

    public static string ItemName(long address)
    {
        string name = ItemNameOrEmpty(address);
        return name.Length == 0 ? "Unnamed item" : name;
    }

    public static string ItemNameOrEmpty(long address)
    {
        try
        {
            string raw = Base.Instance.TargetIs64Bit
                ? ItemNames.DisplayName64(address - DDLayout.X64.ItemNativeOffset)
                : ItemNames.DisplayName(unchecked((int)address - 0x38));
            string name = Watermark.StripColorTags(raw);
            return string.IsNullOrWhiteSpace(name) ? "" : name;
        }
        catch { return ""; }
    }

    // A template reference is "<class path> <object path>" (Key); first token.
    public static string TemplateClassPath(string reference)
    {
        int sp = reference?.IndexOf(' ') ?? -1;
        return sp > 0 ? reference![..sp] : "?";
    }

    public static string ClassLeaf(string classPath) => classPath[(classPath.LastIndexOf('.') + 1)..];
}

// On-demand only; caller holds MainWindow's scan gate on a worker thread.
// SDK DD_Basic.cpp signatures + DD_Core_classes.hpp object header. No fixed
// addresses and no eager GObjects scan on view-open or a repeating refresh.
internal sealed class DupeReferenceResolver
{
    private readonly DupeSession _session = DupeSession.Current;
    private readonly CancellationToken _cancel;
    private readonly bool _is64 = Base.Instance.TargetIs64Bit;
    private readonly Dictionary<int, string> _names = new();
    private int _namesData, _namesCount, _objectsAddress;

    public DupeReferenceResolver(CancellationToken cancel)
    {
        _cancel = cancel;
        FindGlobals();
    }

    private void Check() { _cancel.ThrowIfCancellationRequested(); _session.Check(); }

    private void FindGlobals()
    {
        Check();
        if (_is64)
        {
            if (GameReflection64.ObjectsHeader == 0)
                throw new InvalidOperationException("This game build's item names could not be resolved. No template was applied.");
            return;
        }
        if (!GameReflection.TryGetGlobals(out int namesData, out int namesCount, out int objectsHeader))
            throw new InvalidOperationException("This game build's item names could not be resolved. No template was applied.");
        _namesData = namesData; _namesCount = namesCount; _objectsAddress = objectsHeader;
    }

    private static bool TryHeader(int address, out int data, out int count)
    {
        data = count = 0;
        try
        {
            var b = Base.Instance.ReadMemory(address, 12);
            data = BitConverter.ToInt32(b, 0); count = BitConverter.ToInt32(b, 4);
            int max = BitConverter.ToInt32(b, 8);
            return GameChain.IsGamePtr(data) && count > 0 && count <= 2000000 && max >= count && max <= 2000000;
        }
        catch { return false; }
    }

    private string Name(int index)
    {
        if (_names.TryGetValue(index, out string? cached)) return cached;
        if (index < 0 || index >= _namesCount) throw new InvalidDataException("Invalid object name.");
        int entry = GameChain.RdInt(unchecked(_namesData + index * 4));
        if (!GameChain.IsGamePtr(entry)) throw new InvalidDataException("Unreadable object name.");
        int flags = GameChain.RdInt(entry + 4);
        int str = (flags & 0x4000) == 0 ? entry + 0x10 : GameChain.RdInt(entry + 0x10);
        var bytes = new List<byte>();
        // Small chunks never cross an inaccessible page after an early NUL.
        for (int n = 0; n < 1024; n += 32)
        {
            byte[] part = Base.Instance.ReadMemory(unchecked(str + n), 32);
            foreach (byte c in part)
            {
                if (c == 0)
                {
                    if (bytes.Count == 0) throw new InvalidDataException("Empty object name.");
                    string name = Encoding.Latin1.GetString(bytes.ToArray());
                    _names[index] = name;
                    return name;
                }
                bytes.Add(c);
            }
        }
        throw new InvalidDataException("Object name is too long.");
    }

    private string ObjectName(byte[] h)
    {
        string name = Name(BitConverter.ToInt32(h, 0x2C));
        int number = BitConverter.ToInt32(h, 0x30);
        if (number < 0) throw new InvalidDataException("Invalid object name suffix.");
        return number == 0 ? name : name + "_" + number;
    }

    private string Path(int obj)
    {
        var parts = new List<string>();
        var seen = new HashSet<int>();
        while (obj != 0 && parts.Count < 32 && seen.Add(obj))
        {
            if (!DupeMemory.IsObject(obj)) throw new InvalidDataException("Item reference is no longer loaded.");
            byte[] h = Base.Instance.ReadMemory(obj, 0x38);
            parts.Add(ObjectName(h));
            obj = BitConverter.ToInt32(h, 0x28);
        }
        if (obj != 0) throw new InvalidDataException("Invalid item reference chain.");
        parts.Reverse();
        return string.Join('.', parts);
    }

    public string Key(long obj)
    {
        Check();
        if (obj == 0) return "";
        if (_is64)
        {
            string k = GameReflection64.ObjectKey(obj);
            if (k.Length == 0) throw new InvalidDataException("Item reference is no longer loaded.");
            return k;
        }
        int o32 = unchecked((int)obj);
        string path = Path(o32);
        string cls = Path(GameChain.RdInt(o32 + 0x34));
        return cls + " " + path;
    }

    public long[] Resolve(string[] keys, IProgress<string>? progress, IEnumerable<long>? observed = null)
    {
        Check();
        if (_is64) return Resolve64(keys, progress, observed);
        var wanted = keys.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (long obj64 in (observed ?? []).Where(p => p != 0).Distinct())
        {
            int obj = unchecked((int)obj64);
            try { string key = Key(obj); if (wanted.Contains(key)) found[key] = obj; }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        int data = 0, count = 0;
        if (found.Count != wanted.Count && !TryHeader(_objectsAddress, out data, out count))
            throw new InvalidOperationException("This game build's item catalogue could not be resolved.");
        var leaves = wanted.Select(k => k[(k.LastIndexOf('.') + 1)..]).ToHashSet(StringComparer.Ordinal);
        for (int offset = 0; offset < count && found.Count < wanted.Count; offset += 4096)
        {
            Check();
            int take = Math.Min(4096, count - offset);
            byte[] pointers = Base.Instance.ReadMemory(unchecked(data + offset * 4), take * 4);
            for (int i = 0; i < take; i++)
            {
                try
                {
                    int obj = BitConverter.ToInt32(pointers, i * 4);
                    if (!GameChain.IsGamePtr(obj)) continue;
                    byte[] h = Base.Instance.ReadMemory(obj, 0x38);
                    if (!leaves.Contains(ObjectName(h))) continue;
                    string key = Key(obj);
                    if (wanted.Contains(key)) found[key] = obj;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* collected objects and unloading packages are normal */ }
            }
            progress?.Report($"Finding template references… {offset:N0} / {count:N0}");
        }
        Check();
        if (found.Count != wanted.Count)
            throw new InvalidOperationException("The template's item type or damage type is not loaded in this game. " +
                "Load an item of that type in the current game and retry. Nothing was written.");
        var result = keys.Select(k => k.Length == 0 ? 0L : (long)(uint)found[k]).ToArray();
        for (int i = 0; i < keys.Length; i++)
            if (Key(result[i]) != keys[i]) throw new InvalidOperationException("Item references changed. Retry the copy.");
        DupeMemory.ReadItem(unchecked((int)result[0] + 0x38));
        for (int i = 1; i < keys.Length; i++)
            if (result[i] != 0 && !keys[i].StartsWith("Core.Class ", StringComparison.Ordinal))
                throw new InvalidDataException("A template damage reference is not a class.");
        return result;
    }

    private long[] Resolve64(string[] keys, IProgress<string>? progress, IEnumerable<long>? observed)
    {
        var wanted = keys.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (long obj in (observed ?? []).Where(p => p != 0).Distinct())
        {
            try { string key = Key(obj); if (wanted.Contains(key)) found[key] = obj; }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        if (found.Count < wanted.Count)
        {
            var remaining = wanted.Where(k => !found.ContainsKey(k)).ToHashSet(StringComparer.Ordinal);
            foreach (var kv in GameReflection64.ResolveObjectKeys(remaining, progress, _cancel))
                found[kv.Key] = kv.Value;
        }
        Check();
        if (found.Count != wanted.Count)
            throw new InvalidOperationException("The template's item type or damage type is not loaded in this game. " +
                "Load an item of that type in the current game and retry. Nothing was written.");
        var result = keys.Select(k => k.Length == 0 ? 0L : found[k]).ToArray();
        for (int i = 0; i < keys.Length; i++)
            if (Key(result[i]) != keys[i]) throw new InvalidOperationException("Item references changed. Retry the copy.");
        DupeMemory.ReadItem64(result[0] + DDLayout.X64.ItemNativeOffset);
        for (int i = 1; i < keys.Length; i++)
            if (result[i] != 0 && !keys[i].StartsWith("Core.Class ", StringComparison.Ordinal))
                throw new InvalidDataException("A template damage reference is not a class.");
        return result;
    }
}
