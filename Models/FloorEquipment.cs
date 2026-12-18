namespace Modinator;

// A live source token, never persisted into an ItemTemplate. The catalogue
// slot plus actor header distinguishes a recycled pickup from the one chosen.
internal sealed record FloorSource(long Actor, long World, long Class, int InternalIndex,
    int NameIndex, int NameNumber, long Outer, long CatalogueHeader, int CatalogueSlot);

internal static class FloorEquipment
{
    private readonly record struct Flag(int Offset, uint Mask);

    private sealed record Layout(int World, int Equipment, Flag Hidden, Flag Deleted,
        Flag FadeOut, Flag Transferred, Flag AutoDestroyed, bool ByName)
    {
        public string Describe() =>
            (ByName ? "by name" : "compiled fallback (reflection unavailable)") +
            $": equipment +0x{Equipment:X}, flags +0x{Transferred.Offset:X}";
    }

    private static readonly Layout Fallback32 = new(0x110, 0x324, new(0xB0, 0x4), new(0xB0, 0x10),
        new(0x314, 0x08), new(0x314, 0x10), new(0x314, 0x20), ByName: false);

    private static readonly Layout Fallback64 = new(DDLayout.X64.ActorWorldInfo, DDLayout.X64.DroppedEquipObject,
        new(DDLayout.X64.ActorFlags, 0x4), new(DDLayout.X64.ActorFlags, 0x10),
        new(DDLayout.X64.DroppedEquipFlags, 0x08), new(DDLayout.X64.DroppedEquipFlags, 0x10),
        new(DDLayout.X64.DroppedEquipFlags, 0x20), ByName: false);

    private static Layout LayoutOf(long actor)
    {
        bool is64 = Base.Instance.TargetIs64Bit;
        int world = is64 ? GameReflection64.FieldOffset(actor, "WorldInfo") : GameReflection.FieldOffset(unchecked((int)actor), "WorldInfo");
        int equipment = is64 ? GameReflection64.FieldOffset(actor, "MyEquipmentObject") : GameReflection.FieldOffset(unchecked((int)actor), "MyEquipmentObject");
        Flag Bool(string name)
        {
            var (offset, mask) = is64 ? GameReflection64.BoolField(actor, name) : GameReflection.BoolField(unchecked((int)actor), name);
            return new(offset, mask);
        }
        var flags = new[] { Bool("bHidden"), Bool("bDeleteMe"), Bool("DoFadeOut"), Bool("bTransferredToItemBox"), Bool("bAutoDestroyed") };
        if (world <= 0 || equipment <= 0 || flags.Any(f => f.Offset <= 0)) return is64 ? Fallback64 : Fallback32;
        return new(world, equipment, flags[0], flags[1], flags[2], flags[3], flags[4], ByName: true);
    }

    private static bool IsSet(long actor, Flag flag) => (Base.Instance.ReadU32(actor + flag.Offset) & flag.Mask) != 0;

    private static bool IsRemoved(long actor, Layout l) =>
        IsSet(actor, l.Transferred) || IsSet(actor, l.AutoDestroyed) || IsSet(actor, l.Hidden) || IsSet(actor, l.Deleted);

    public static bool IsFading(FloorSource source)
    {
        try { return IsSet(source.Actor, LayoutOf(source.Actor).FadeOut); } catch { return false; }
    }

    private static void CheckActor(FloorSource source, long world)
    {
        bool is64 = Base.Instance.TargetIs64Bit;
        if (world == 0 || source.World != world ||
            !(is64 ? DupeMemory.IsObject64(world) : DupeMemory.IsObject(unchecked((int)world))) ||
            !(is64 ? DupeMemory.IsObject64(source.Actor) : DupeMemory.IsObject(unchecked((int)source.Actor))))
            throw new InvalidOperationException("The lobby or floor item changed. Refresh floor items.");

        var lay = DDLayout.Current;
        var layout = LayoutOf(source.Actor);
        if (is64)
        {
            byte[] header = Base.Instance.ReadMemory(source.Actor, lay.UObjectArchetype);
            if (BitConverter.ToInt64(header, lay.UObjectClass) != source.Class ||
                BitConverter.ToInt32(header, lay.UObjectInternalIndex) != source.InternalIndex ||
                BitConverter.ToInt32(header, lay.UObjectName) != source.NameIndex ||
                BitConverter.ToInt32(header, lay.UObjectName + 4) != source.NameNumber ||
                BitConverter.ToInt64(header, lay.UObjectOuter) != source.Outer ||
                Base.Instance.ReadPtr(source.Actor + layout.World) != world || IsRemoved(source.Actor, layout))
                throw new InvalidOperationException("That floor item was picked up, removed or replaced. Refresh floor items.");
            if (!Base.Instance.ReadTArray(source.CatalogueHeader, out long data, out int count, out int max) ||
                !GameChain.IsGamePtr64(data) || count < 0 || count > 2000000 || max < count || max > 2000000 ||
                source.CatalogueSlot < 0 || source.CatalogueSlot >= count ||
                Base.Instance.ReadPtr(data + (long)source.CatalogueSlot * 8) != source.Actor)
                throw new InvalidOperationException("That floor item is no longer in the current game. Refresh floor items.");
        }
        else
        {
            byte[] header = Base.Instance.ReadMemory(source.Actor, 0x38);
            if ((uint)BitConverter.ToInt32(header, 0x34) != source.Class ||
                BitConverter.ToInt32(header, 4) != source.InternalIndex ||
                BitConverter.ToInt32(header, 0x2C) != source.NameIndex ||
                BitConverter.ToInt32(header, 0x30) != source.NameNumber ||
                (uint)BitConverter.ToInt32(header, 0x28) != source.Outer ||
                (uint)Base.Instance.ReadI32(source.Actor + layout.World) != world || IsRemoved(source.Actor, layout))
                throw new InvalidOperationException("That floor item was picked up, removed or replaced. Refresh floor items.");
            byte[] catalogue = Base.Instance.ReadMemory(source.CatalogueHeader, 12);
            int data = BitConverter.ToInt32(catalogue, 0), count = BitConverter.ToInt32(catalogue, 4), max = BitConverter.ToInt32(catalogue, 8);
            if (!GameChain.IsGamePtr(data) || count < 0 || count > 2000000 || max < count || max > 2000000 ||
                source.CatalogueSlot < 0 || source.CatalogueSlot >= count ||
                (uint)Base.Instance.ReadI32(unchecked(data + source.CatalogueSlot * 4)) != source.Actor)
                throw new InvalidOperationException("That floor item is no longer in the current game. Refresh floor items.");
        }
    }

    public static void Verify(MultiplayerItem item, long world)
    {
        item.Session.Check();
        var source = item.Floor ?? throw new InvalidOperationException("No floor source was captured.");
        CheckActor(source, world);
        bool is64 = Base.Instance.TargetIs64Bit;
        var lay = DDLayout.Current;
        long eqPtr = Base.Instance.ReadPtr(source.Actor + LayoutOf(source.Actor).Equipment);
        bool idMatch = is64
            ? item.Identity.Matches(DupeMemory.ReadItem64(item.Address))
            : item.Identity.Matches(DupeMemory.ReadItem(unchecked((int)item.Address)));
        if (eqPtr != item.Address - lay.ItemNativeOffset || !idMatch)
            throw new InvalidOperationException("That floor item's equipment changed. Refresh floor items.");
        item.Session.Check();
    }

    public static MultiplayerScan Read(long world, CancellationToken cancel,
        IReadOnlyList<MultiplayerItem>? known = null, IProgress<ScanProgress>? progress = null)
    {
        var session = DupeSession.Current;
        session.Check();
        bool is64 = Base.Instance.TargetIs64Bit;
        var lay = DDLayout.Current;
        if (!(is64 ? DupeMemory.IsObject64(world) : DupeMemory.IsObject(unchecked((int)world))))
            throw new InvalidOperationException("Join a lobby or map, then refresh floor items.");
        var items = new List<MultiplayerItem>();
        var seen = new HashSet<long>();
        int missing = 0;
        string note = "";
        if (known != null)
        {
            foreach (var item in known)
            {
                cancel.ThrowIfCancellationRequested();
                try { Verify(item, world); if (seen.Add(item.Address)) items.Add(item); }
                catch (OperationCanceledException) { throw; }
                catch { missing++; }
            }
        }
        else
        {
            long catalogue = is64 ? GameReflection64.ObjectsHeader : (uint)GameReflection.ObjectsHeader;
            int fading = 0, removed = 0, noEquipment = 0, live = 0;
            string layoutNote = "no pickups";

            void Visit(long actor, long actorClass, int slot)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var layout = LayoutOf(actor);
                    layoutNote = layout.Describe();
                    if (Base.Instance.ReadPtr(actor + layout.World) != world) return;
                    live++;
                    if (IsRemoved(actor, layout)) { removed++; return; }
                    long equipmentObject = Base.Instance.ReadPtr(actor + layout.Equipment);
                    if (!(is64 ? GameChain.IsGamePtr64(equipmentObject) : GameChain.IsGamePtr(unchecked((int)equipmentObject))))
                    { noEquipment++; return; }

                    FloorSource source;
                    if (is64)
                    {
                        byte[] h = Base.Instance.ReadMemory(actor, lay.UObjectArchetype);
                        source = new FloorSource(actor, world, actorClass,
                            BitConverter.ToInt32(h, lay.UObjectInternalIndex),
                            BitConverter.ToInt32(h, lay.UObjectName),
                            BitConverter.ToInt32(h, lay.UObjectName + 4),
                            BitConverter.ToInt64(h, lay.UObjectOuter),
                            catalogue, slot);
                    }
                    else
                    {
                        byte[] h = Base.Instance.ReadMemory(actor, 0x38);
                        source = new FloorSource(actor, world, actorClass,
                            BitConverter.ToInt32(h, 4),
                            BitConverter.ToInt32(h, 0x2C),
                            BitConverter.ToInt32(h, 0x30),
                            (uint)BitConverter.ToInt32(h, 0x28),
                            catalogue, slot);
                    }
                    CheckActor(source, world);
                    long address = equipmentObject + lay.ItemNativeOffset;
                    ItemIdentity id;
                    string typeName, qualityName;
                    int level;
                    if (is64)
                    {
                        var n64 = DupeMemory.ReadItem64(address);
                        id = ItemIdentity.Of(n64);
                        typeName = n64.EquipmentType.ToString();
                        qualityName = QualityDisplay.Name(n64.NameIndex_QualityDescriptor);
                        level = n64.Level;
                    }
                    else
                    {
                        var n32 = DupeMemory.ReadItem(unchecked((int)address));
                        id = ItemIdentity.Of(n32);
                        typeName = n32.EquipmentType.ToString();
                        qualityName = QualityDisplay.Name(n32.NameIndex_QualityDescriptor);
                        level = n32.Level;
                    }
                    bool isFading = IsSet(actor, layout.FadeOut);
                    var item = new MultiplayerItem(address, 0, 0, id, session,
                        "Floor", "Current lobby", DupeMemory.ItemName(address), typeName, qualityName, level)
                    { Floor = source, Fading = isFading };
                    Verify(item, world);
                    if (seen.Add(address)) { items.Add(item); if (isFading) fading++; }
                }
                catch (OperationCanceledException) { throw; }
                catch { missing++; }
            }

            if (is64)
            {
                GameReflection64.ForEachInstance("DunDefDroppedEquipment", Visit);
            }
            else
            {
                var walk = new DelegateProgress<(int done, int total)>(p =>
                    progress?.Report(new ScanProgress($"Finding floor items… {p.done:N0} / {p.total:N0}",
                        p.total > 0 ? (double)p.done / p.total : 0)));
                GameReflection.ForEachInstance("DunDefDroppedEquipment",
                    (a, c, s) => Visit((uint)a, (uint)c, s), walk, cancel);
            }

            note = Describe(items.Count, fading, removed, noEquipment, missing);
            Base.LogEvent($"Floor: {live} live pickups -> {items.Count} listed ({fading} fading), {removed} removed, " +
                          $"{noEquipment} without equipment data, {missing} unreadable; layout {layoutNote}");
        }
        cancel.ThrowIfCancellationRequested();
        session.Check();
        return new(items, 0, missing, note);
    }

    private static string Describe(int listed, int fading, int removed, int noEquipment, int unreadable)
    {
        var parts = new List<string>();
        if (fading > 0) parts.Add($"{fading} fading");
        if (removed > 0) parts.Add($"{removed} picked up or removed");
        if (noEquipment > 0) parts.Add($"{noEquipment} without equipment data");
        if (unreadable > 0) parts.Add($"{unreadable} unreadable");
        return parts.Count == 0 ? "" : string.Join(" · ", parts);
    }
}

// Progress of a floor scan: a status line plus a 0..1 fraction for the bar.
internal readonly record struct ScanProgress(string Message, double Fraction);

// IProgress<T> that just invokes a delegate on the reporting thread (no
// SynchronizationContext hop — used to adapt one progress stream to another).
internal sealed class DelegateProgress<T> : IProgress<T>
{
    private readonly Action<T> _report;
    public DelegateProgress(Action<T> report) => _report = report;
    public void Report(T value) => _report(value);
}
