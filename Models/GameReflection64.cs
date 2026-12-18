using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace Modinator;

// 64-bit UE3 reflection reader for Binaries\Win64\DunDefGame.exe.
// Uses the live-verified Win64 UE3 header layout (new dumps/x64-layout-2026-12-17.txt):
//   FNameEntry.Name       +0x14 (ASCII, null-terminated)
//   UObject               Size 0x60: InternalIndex +0x08, Outer +0x40, Name +0x48, Class +0x50, Archetype +0x58
//   UField.Next           +0x68
//   UStruct.SuperField    +0x60, Children +0x80, PropertySize +0x88
//   UProperty.Offset      +0x94
//   UBoolProperty.BitMask +0xD0
// Finds GNames and GObjects by scanning writable PE32+ sections for 16-byte
// TArray headers validated by content ("None"/"ByteProperty"/"IntProperty" for
// GNames; self-index round trip for GObjects). Read-only; all reads via Base.Instance.
internal static class GameReflection64
{
    private const int OFF_FNAME_STR     = 0x14;
    private const int OFF_OBJ_INDEX     = 0x08;
    private const int OFF_OBJ_OUTER     = 0x40;
    private const int OFF_OBJ_NAME      = 0x48;
    private const int OFF_OBJ_CLASS     = 0x50;
    private const int OFF_FIELD_SUPER   = 0x60;
    private const int OFF_FIELD_NEXT    = 0x68;
    private const int OFF_STRUCT_CHILD  = 0x80;
    private const int OFF_STRUCT_SIZE   = 0x88;
    private const int OFF_PROP_OFFSET   = 0x94;
    private const int OFF_BOOL_BITMASK  = 0xD0;

    private static readonly object _gate = new();
    private static (int pid, long gen) _session;
    private static long _namesHeader, _namesData;
    private static int _namesCount;
    private static long _objsHeader;
    private static bool _searched;
    private static bool? _trusted;
    private static string _status = "not checked yet (64-bit)";
    private static string _globalsStatus = "not searched yet (64-bit)";
    private static string _objectStatus = "not walked yet (64-bit)";
    private static long _liveHeroManager, _viewportClient;
    private static readonly List<long> _worldInfos = new();
    private static readonly Dictionary<int, string> _nameCache = new();
    private static readonly Dictionary<long, string> _classNameCache = new();
    private static readonly Dictionary<string, HashSet<long>> _classesByLeaf = new(StringComparer.Ordinal);
    private static readonly Dictionary<(long cls, string field), int> _fieldOffsets = new();
    private static readonly Dictionary<(long cls, string field), (int offset, uint mask)> _boolFields = new();
    private static readonly Dictionary<(long cls, string name), bool> _classMatches = new();

    public static string Status { get { lock (_gate) { SyncSession(); return _status; } } }
    public static string GlobalsStatus { get { lock (_gate) { SyncSession(); FindGlobalsLocked(); return _globalsStatus; } } }
    public static string ObjectListStatus { get { lock (_gate) { SyncSession(); return _objectStatus; } } }
    public static long ViewportClient { get { lock (_gate) { SyncSession(); return _viewportClient; } } }
    public static long ObjectsHeader { get { lock (_gate) { SyncSession(); FindGlobalsLocked(); return _objsHeader; } } }
    public static bool? Trusted { get { lock (_gate) { SyncSession(); return _trusted; } } }

    private static void SyncSession()
    {
        var now = (Base.AttachedPid, Base.Instance.AttachmentGeneration);
        if (now == _session) return;
        _session = now;
        _namesHeader = _namesData = _objsHeader = 0;
        _namesCount = 0;
        _searched = false;
        _trusted = null;
        _status = "not checked yet (64-bit)";
        _globalsStatus = "not searched yet (64-bit)";
        _objectStatus = "not walked yet (64-bit)";
        _liveHeroManager = _viewportClient = 0;
        _worldInfos.Clear();
        _nameCache.Clear();
        _classNameCache.Clear();
        _classesByLeaf.Clear();
        _fieldOffsets.Clear();
        _boolFields.Clear();
        _classMatches.Clear();
    }

    private static bool IsValidPtr(long p) => Base.Instance.IsHeapPtr(p);

    private static long ReadPtr(long addr) => Base.Instance.ReadPtr(addr);
    private static int ReadI32(long addr) => Base.Instance.ReadI32(addr);
    private static uint ReadU32(long addr) => Base.Instance.ReadU32(addr);

    private static string GetNameLocked(int idx)
    {
        if (idx < 0) return "";
        if (_nameCache.TryGetValue(idx, out var cached)) return cached;
        if (idx >= _namesCount && _namesHeader != 0)
        {
            if (Base.Instance.ReadTArray(_namesHeader, out long d, out int n, out _) && IsValidPtr(d) && n > _namesCount && n < 2_000_000)
            {
                _namesData = d;
                _namesCount = n;
            }
        }
        if (idx >= _namesCount || _namesData == 0) return "";
        long entry = ReadPtr(_namesData + (long)idx * 8);
        if (!IsValidPtr(entry)) { _nameCache[idx] = ""; return ""; }
        byte[]? b = Base.Instance.TryReadMemory(entry, 128);
        if (b == null) return "";
        int end = OFF_FNAME_STR;
        while (end < b.Length && b[end] != 0) end++;
        string s = Encoding.ASCII.GetString(b, OFF_FNAME_STR, end - OFF_FNAME_STR);
        _nameCache[idx] = s;
        return s;
    }

    private static string ObjNameLocked(long obj)
        => IsValidPtr(obj) ? GetNameLocked(ReadI32(obj + OFF_OBJ_NAME)) : "";

    private static string ClassNameLocked(long obj)
    {
        if (!IsValidPtr(obj)) return "";
        long cls = ReadPtr(obj + OFF_OBJ_CLASS);
        if (!IsValidPtr(cls)) return "";
        if (_classNameCache.TryGetValue(cls, out var cn)) return cn;
        cn = ObjNameLocked(cls);
        if (cn.Length > 0) _classNameCache[cls] = cn;
        return cn;
    }

    private static string ObjectPathLocked(long obj)
    {
        if (!IsValidPtr(obj)) return "";
        var parts = new List<string>(6);
        long cur = obj;
        for (int i = 0; i < 8 && IsValidPtr(cur); i++)
        {
            string nm = ObjNameLocked(cur);
            if (nm.Length == 0) break;
            parts.Add(nm);
            cur = ReadPtr(cur + OFF_OBJ_OUTER);
        }
        parts.Reverse();
        return string.Join(".", parts);
    }

    private static bool FindGlobalsLocked()
    {
        if (_searched) return _namesHeader != 0 && _objsHeader != 0;
        _searched = true;

        var sw = Stopwatch.StartNew();
        long imgBase = Base.Instance.ModuleBase;
        int imgSize = Base.Instance.ModuleSize;

        byte[]? hdr = Base.Instance.TryReadMemory(imgBase, 0x1000);
        if (hdr == null || hdr[0] != (byte)'M' || hdr[1] != (byte)'Z')
        {
            _globalsStatus = $"PE header unreadable at 0x{imgBase:X}";
            return false;
        }
        int pe = BitConverter.ToInt32(hdr, 0x3C);
        if (pe < 0 || pe + 0x100 > hdr.Length || hdr[pe] != (byte)'P' || hdr[pe + 1] != (byte)'E')
        {
            _globalsStatus = "invalid PE signature";
            return false;
        }
        ushort numSec = BitConverter.ToUInt16(hdr, pe + 6);
        uint peStamp = BitConverter.ToUInt32(hdr, pe + 8);
        ushort optSize = BitConverter.ToUInt16(hdr, pe + 20);
        int secStart = pe + 24 + optSize;

        // Fast path: check pinned 64-bit RVAs if they match this build and validate by content.
        if (peStamp != 0 && Tunables.GlobalsTimeDateStamp64 == peStamp &&
            Tunables.GNamesRva64 != 0 && Tunables.GObjectsRva64 != 0)
        {
            long pNamesHdr = imgBase + Tunables.GNamesRva64;
            long pObjsHdr = imgBase + Tunables.GObjectsRva64;
            if (Base.Instance.ReadTArray(pNamesHdr, out long np, out int nn, out int nm) &&
                IsValidPtr(np) && nn >= 10000 && nn <= 2_000_000 && nm >= nn && ValidateGNamesLocked(np, nn) &&
                Base.Instance.ReadTArray(pObjsHdr, out long op, out int on, out int om) &&
                IsValidPtr(op) && on >= 10000 && on <= 2_000_000 && om >= on && ValidateGObjectsLocked(op, on, imgBase, imgSize))
            {
                _namesHeader = pNamesHdr; _namesData = np; _namesCount = nn;
                _objsHeader = pObjsHdr;
                sw.Stop();
                _trusted = true;
                _status = "verified (64-bit UE3)";
                _globalsStatus = $"GNames=0x{_namesHeader:X} ({_namesCount:N0}), GObjects=0x{_objsHeader:X} (pinned, {sw.ElapsedMilliseconds} ms)";
                Base.LogEvent($"Reflection64: {_globalsStatus}");
                return true;
            }
        }

        for (int s = 0; s < numSec && secStart + (s + 1) * 40 <= hdr.Length; s++)
        {
            int o = secStart + s * 40;
            uint vsize = BitConverter.ToUInt32(hdr, o + 8);
            uint vaddr = BitConverter.ToUInt32(hdr, o + 12);
            uint chars = BitConverter.ToUInt32(hdr, o + 36);
            bool isWrite = (chars & 0x80000000u) != 0;
            if (!isWrite || vsize == 0 || vsize > 0x04000000u) continue;

            long secBase = imgBase + vaddr;
            byte[]? data = Base.Instance.TryReadMemory(secBase, (int)vsize);
            if (data == null) continue;

            for (int off = 0; off <= data.Length - 16; off += 8)
            {
                long ptr = BitConverter.ToInt64(data, off);
                int num = BitConverter.ToInt32(data, off + 8);
                int max = BitConverter.ToInt32(data, off + 12);
                if (!IsValidPtr(ptr) || (ptr & 7) != 0) continue;
                if (num < 10000 || num > 2_000_000 || max < num || max > num * 4 + 4096) continue;

                long hdrAddr = secBase + off;

                if (_namesHeader == 0 && ValidateGNamesLocked(ptr, num))
                {
                    _namesHeader = hdrAddr;
                    _namesData = ptr;
                    _namesCount = num;
                }
                else if (_objsHeader == 0 && ValidateGObjectsLocked(ptr, num, imgBase, imgSize))
                {
                    _objsHeader = hdrAddr;
                }

                if (_namesHeader != 0 && _objsHeader != 0) break;
            }
            if (_namesHeader != 0 && _objsHeader != 0) break;
        }

        sw.Stop();
        if (_namesHeader != 0 && _objsHeader != 0)
        {
            _trusted = true;
            _status = "verified (64-bit UE3)";
            _globalsStatus = $"GNames=0x{_namesHeader:X} ({_namesCount:N0}), GObjects=0x{_objsHeader:X} ({sw.ElapsedMilliseconds} ms)";
            Base.LogEvent($"Reflection64: {_globalsStatus}");
            if (peStamp != 0)
                Tunables.PinGlobals64(_namesHeader - imgBase, _objsHeader - imgBase, peStamp);
            return true;
        }

        _trusted = false;
        _status = "globals not found (64-bit)";
        _globalsStatus = $"GNames=0x{_namesHeader:X}, GObjects=0x{_objsHeader:X} ({sw.ElapsedMilliseconds} ms)";
        return false;
    }

    private static bool ValidateGNamesLocked(long dataPtr, int count)
    {
        if (count < 10000 || count > 1_000_000) return false;
        long e0 = ReadPtr(dataPtr);
        long e1 = ReadPtr(dataPtr + 8);
        long e2 = ReadPtr(dataPtr + 16);
        if (!IsValidPtr(e0) || !IsValidPtr(e1) || !IsValidPtr(e2)) return false;
        return ReadRawFName(e0) == "None" && ReadRawFName(e1) == "ByteProperty" && ReadRawFName(e2) == "IntProperty";
    }

    private static string ReadRawFName(long entry)
    {
        byte[]? b = Base.Instance.TryReadMemory(entry, 48);
        if (b == null) return "";
        int end = OFF_FNAME_STR;
        while (end < b.Length && b[end] != 0) end++;
        return Encoding.ASCII.GetString(b, OFF_FNAME_STR, end - OFF_FNAME_STR);
    }

    private static bool ValidateGObjectsLocked(long dataPtr, int count, long imgBase, int imgSize)
    {
        if (count < 10000 || count > 2_000_000) return false;
        byte[]? sample = Base.Instance.TryReadMemory(dataPtr, 64 * 8);
        if (sample == null) return false;
        int hits = 0;
        for (int k = 1; k < 64 && hits < 5; k++)
        {
            long obj = BitConverter.ToInt64(sample, k * 8);
            if (!IsValidPtr(obj)) continue;
            long vt = ReadPtr(obj);
            if (vt < imgBase || vt >= imgBase + imgSize) continue;
            if (ReadI32(obj + OFF_OBJ_INDEX) == k) hits++;
        }
        return hits >= 4;
    }

    private static bool WalkObjectsLocked()
    {
        if (!FindGlobalsLocked()) return false;
        if (!Base.Instance.ReadTArray(_objsHeader, out long dataPtr, out int count, out _) || !IsValidPtr(dataPtr) || count <= 0 || count > 2_000_000)
            return false;

        var sw = Stopwatch.StartNew();
        byte[]? ptrBytes = Base.Instance.TryReadMemory(dataPtr, count * 8);
        if (ptrBytes == null) return false;

        _worldInfos.Clear();
        _classesByLeaf.Clear();
        long hmFound = 0, vpFound = 0;

        for (int i = 0; i < count; i++)
        {
            long obj = BitConverter.ToInt64(ptrBytes, i * 8);
            if (!IsValidPtr(obj)) continue;

            string cn = ClassNameLocked(obj);
            if (cn.Length == 0) continue;

            if (cn == "Class")
            {
                string leaf = ObjNameLocked(obj);
                if (leaf.Length > 0)
                {
                    if (!_classesByLeaf.TryGetValue(leaf, out var set))
                        _classesByLeaf[leaf] = set = new HashSet<long>();
                    set.Add(obj);
                }
            }
            else if (cn == "DunDefHeroManager")
            {
                string nm = ObjNameLocked(obj);
                if (!nm.StartsWith("Default__", StringComparison.Ordinal))
                {
                    string outer = ObjNameLocked(ReadPtr(obj + OFF_OBJ_OUTER));
                    if (outer == "Transient") hmFound = obj;
                }
            }
            else if (cn == "DunDefViewportClient")
            {
                string nm = ObjNameLocked(obj);
                if (!nm.StartsWith("Default__", StringComparison.Ordinal))
                    vpFound = obj;
            }
            else if (cn == "WorldInfo")
            {
                string nm = ObjNameLocked(obj);
                if (!nm.StartsWith("Default__", StringComparison.Ordinal))
                    _worldInfos.Add(obj);
            }
        }

        _liveHeroManager = hmFound;
        _viewportClient = vpFound;
        sw.Stop();
        _objectStatus = $"walked {count:N0} objects in {sw.ElapsedMilliseconds} ms (HM=0x{hmFound:X}, WI={_worldInfos.Count})";
        return true;
    }

    public static long FindLiveHeroManager()
    {
        lock (_gate)
        {
            SyncSession();
            if (IsLiveHeroManagerLocked(_liveHeroManager)) return _liveHeroManager;
            WalkObjectsLocked();
            return _liveHeroManager;
        }
    }

    private static bool IsLiveHeroManagerLocked(long hm)
    {
        if (!IsValidPtr(hm)) return false;
        if (!FindGlobalsLocked()) return false;
        if (ClassNameLocked(hm) != "DunDefHeroManager") return false;
        string nm = ObjNameLocked(hm);
        if (nm.StartsWith("Default__", StringComparison.Ordinal)) return false;
        return ObjNameLocked(ReadPtr(hm + OFF_OBJ_OUTER)) == "Transient";
    }

    public static bool? IsLiveHeroManager(long hm)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked()) return null;
            return IsLiveHeroManagerLocked(hm);
        }
    }

    public static bool? IsLiveObject(long obj)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked()) return null;
            if (!IsValidPtr(obj)) return false;
            return ClassNameLocked(obj).Length > 0;
        }
    }

    public static List<long> FindWorldInfos(bool rewalk)
    {
        lock (_gate)
        {
            SyncSession();
            if (rewalk || _worldInfos.Count == 0) WalkObjectsLocked();
            return new List<long>(_worldInfos);
        }
    }

    public static string ObjectPath(long obj)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked()) return "";
            return ObjectPathLocked(obj);
        }
    }

    public static string ObjectKey(long obj)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || !IsValidPtr(obj)) return "";
            long cls = ReadPtr(obj + OFF_OBJ_CLASS);
            if (!IsValidPtr(cls)) return "";
            string path = ObjectPathLocked(obj);
            string clsPath = ObjectPathLocked(cls);
            if (path.Length == 0 || clsPath.Length == 0) return "";
            return clsPath + " " + path;
        }
    }

    public static Dictionary<string, long> ResolveObjectKeys(
        HashSet<string> wanted, IProgress<string>? progress, CancellationToken cancel)
    {
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        if (wanted.Count == 0) return found;
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked()) return found;
            if (!Base.Instance.ReadTArray(_objsHeader, out long dataPtr, out int count, out _) ||
                !IsValidPtr(dataPtr) || count <= 0 || count > 2_000_000)
                return found;

            var leaves = new HashSet<string>(StringComparer.Ordinal);
            foreach (string k in wanted)
            {
                int dot = k.LastIndexOf('.');
                leaves.Add(dot >= 0 ? k[(dot + 1)..] : k);
            }

            const int chunk = 4096;
            for (int offset = 0; offset < count && found.Count < wanted.Count; offset += chunk)
            {
                cancel.ThrowIfCancellationRequested();
                int take = Math.Min(chunk, count - offset);
                byte[]? ptrs = Base.Instance.TryReadMemory(dataPtr + (long)offset * 8, take * 8);
                if (ptrs == null) continue;
                for (int i = 0; i < take && found.Count < wanted.Count; i++)
                {
                    long obj = BitConverter.ToInt64(ptrs, i * 8);
                    if (!IsValidPtr(obj)) continue;
                    string leaf = ObjNameLocked(obj);
                    if (!leaves.Contains(leaf)) continue;
                    long cls = ReadPtr(obj + OFF_OBJ_CLASS);
                    if (!IsValidPtr(cls)) continue;
                    string key = ObjectPathLocked(cls) + " " + ObjectPathLocked(obj);
                    if (wanted.Contains(key)) found[key] = obj;
                }
                progress?.Report($"Finding template references… {offset:N0} / {count:N0}");
            }
            return found;
        }
    }

    public static void RefreshClasses()
    {
        lock (_gate)
        {
            SyncSession();
            WalkObjectsLocked();
        }
    }

    public static long ClassByName(string package, string leaf, out string why)
    {
        lock (_gate)
        {
            SyncSession();
            if (_classesByLeaf.Count == 0) WalkObjectsLocked();
            if (!_classesByLeaf.TryGetValue(leaf, out var set) || set.Count == 0)
            {
                why = "not loaded";
                return 0;
            }
            long match = 0;
            foreach (long cls in set)
            {
                if (string.IsNullOrEmpty(package) || ObjNameLocked(ReadPtr(cls + OFF_OBJ_OUTER)) == package)
                {
                    if (match != 0) { why = "ambiguous"; return 0; }
                    match = cls;
                }
            }
            why = match != 0 ? "" : "package mismatch";
            return match;
        }
    }

    public static int ClassPropertySize(long cls)
    {
        lock (_gate)
        {
            SyncSession();
            if (!IsValidPtr(cls)) return -1;
            return ReadI32(cls + OFF_STRUCT_SIZE);
        }
    }

    private static bool IsSubclassLocked(long cls, string targetName)
    {
        if (!IsValidPtr(cls)) return false;
        var key = (cls, targetName);
        if (_classMatches.TryGetValue(key, out bool hit)) return hit;
        long cur = cls;
        for (int i = 0; i < 32 && IsValidPtr(cur); i++)
        {
            if (ObjNameLocked(cur) == targetName) { _classMatches[key] = true; return true; }
            cur = ReadPtr(cur + OFF_FIELD_SUPER);
        }
        _classMatches[key] = false;
        return false;
    }

    public static int ForEachInstance(string className, Action<long, long, int> visit)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked()) return -1;
            if (!Base.Instance.ReadTArray(_objsHeader, out long dataPtr, out int count, out _) || !IsValidPtr(dataPtr) || count <= 0 || count > 2_000_000)
                return -1;
            byte[]? ptrBytes = Base.Instance.TryReadMemory(dataPtr, count * 8);
            if (ptrBytes == null) return -1;

            int matched = 0;
            for (int i = 0; i < count; i++)
            {
                long obj = BitConverter.ToInt64(ptrBytes, i * 8);
                if (!IsValidPtr(obj)) continue;
                long cls = ReadPtr(obj + OFF_OBJ_CLASS);
                if (!IsSubclassLocked(cls, className)) continue;
                if (ObjNameLocked(obj).StartsWith("Default__", StringComparison.Ordinal)) continue;
                matched++;
                visit(obj, cls, i);
            }
            return matched;
        }
    }

    public static int FieldOffset(long obj, string field)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || !IsValidPtr(obj)) return -1;
            long cls = ReadPtr(obj + OFF_OBJ_CLASS);
            return ClassFieldOffsetLocked(cls, field);
        }
    }

    public static int ClassFieldOffset(long cls, string field)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || !IsValidPtr(cls)) return -1;
            return ClassFieldOffsetLocked(cls, field);
        }
    }

    public static (int offset, uint mask) BoolField(long obj, string field)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || !IsValidPtr(obj)) return (-1, 0);
            long cls = ReadPtr(obj + OFF_OBJ_CLASS);
            return ClassBoolFieldLocked(cls, field);
        }
    }

    public static (int offset, uint mask) ClassBoolField(long cls, string field)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || !IsValidPtr(cls)) return (-1, 0);
            return ClassBoolFieldLocked(cls, field);
        }
    }

    private static int ClassFieldOffsetLocked(long cls, string field)
    {
        var key = (cls, field);
        if (_fieldOffsets.TryGetValue(key, out int cached)) return cached;

        long cur = cls;
        for (int depth = 0; depth < 32 && IsValidPtr(cur); depth++)
        {
            long child = ReadPtr(cur + OFF_STRUCT_CHILD);
            for (int guard = 0; guard < 4000 && IsValidPtr(child); guard++)
            {
                if (ObjNameLocked(child) == field && ClassNameLocked(child).EndsWith("Property", StringComparison.Ordinal))
                {
                    int off = ReadI32(child + OFF_PROP_OFFSET);
                    if (off >= 0 && off < 0x10000)
                    {
                        _fieldOffsets[key] = off;
                        return off;
                    }
                }
                child = ReadPtr(child + OFF_FIELD_NEXT);
            }
            cur = ReadPtr(cur + OFF_FIELD_SUPER);
        }
        _fieldOffsets[key] = -1;
        return -1;
    }

    private static (int offset, uint mask) ClassBoolFieldLocked(long cls, string field)
    {
        var key = (cls, field);
        if (_boolFields.TryGetValue(key, out var cached)) return cached;

        long cur = cls;
        for (int depth = 0; depth < 32 && IsValidPtr(cur); depth++)
        {
            long child = ReadPtr(cur + OFF_STRUCT_CHILD);
            for (int guard = 0; guard < 4000 && IsValidPtr(child); guard++)
            {
                if (ObjNameLocked(child) == field && ClassNameLocked(child) == "BoolProperty")
                {
                    int off = ReadI32(child + OFF_PROP_OFFSET);
                    uint mask = ReadU32(child + OFF_BOOL_BITMASK);
                    if (off >= 0 && off < 0x10000 && mask != 0)
                    {
                        var res = (off, mask);
                        _boolFields[key] = res;
                        return res;
                    }
                }
                child = ReadPtr(child + OFF_FIELD_NEXT);
            }
            cur = ReadPtr(cur + OFF_FIELD_SUPER);
        }
        _boolFields[key] = (-1, 0);
        return (-1, 0);
    }

    public static long FindObjectByFullPath(string fullPath)
    {
        lock (_gate)
        {
            SyncSession();
            if (!FindGlobalsLocked() || string.IsNullOrEmpty(fullPath)) return 0;
            if (!Base.Instance.ReadTArray(_objsHeader, out long dataPtr, out int count, out _) || !IsValidPtr(dataPtr) || count <= 0 || count > 2_000_000)
                return 0;
            int dot = fullPath.LastIndexOf('.');
            string leaf = dot >= 0 ? fullPath[(dot + 1)..] : fullPath;

            byte[]? ptrBytes = Base.Instance.TryReadMemory(dataPtr, count * 8);
            if (ptrBytes == null) return 0;
            for (int i = 0; i < count; i++)
            {
                long obj = BitConverter.ToInt64(ptrBytes, i * 8);
                if (!IsValidPtr(obj)) continue;
                if (ObjNameLocked(obj) != leaf) continue;
                if (string.Equals(ObjectPathLocked(obj), fullPath, StringComparison.OrdinalIgnoreCase))
                    return obj;
            }
            return 0;
        }
    }
}
