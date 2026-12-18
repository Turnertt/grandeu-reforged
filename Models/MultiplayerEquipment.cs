namespace Modinator;

internal sealed record MultiplayerItem(long Address, long Pri, long Hero, ItemIdentity Identity,
    DupeSession Session, string Player, string HeroName, string Name, string Type, string Quality, int Level)
{
    public FloorSource? Floor { get; init; }
    // DoFadeOut set on the pickup actor: still on the floor and still a
    // valid source (2026-09-27), just shown so the user knows.
    public bool Fading { get; init; }
    public string SourceDescription => Floor != null ? (Fading ? "Floor item · current lobby · fading" : "Floor item · current lobby") : Player + " · " + HeroName;
    public string Key => $"{Floor?.Actor ?? 0:X}:{Floor?.World ?? 0:X}:{Pri:X}:{Hero:X}:{Address:X}:{Identity.Id1}:{Identity.Id2}:{Identity.Template}";
}

// Note: a human-readable breakdown of what a floor scan skipped ("2 fading ·
// 1 picked up or removed"), empty when nothing was.
internal sealed record MultiplayerScan(List<MultiplayerItem> Items, int Players, int Unavailable, string Note = "");

internal static class MultiplayerEquipment
{
    private static int Off(long obj, string field, int fallback)
    {
        int o = Base.Instance.TargetIs64Bit
            ? GameReflection64.FieldOffset(obj, field)
            : GameReflection.FieldOffset(unchecked((int)obj), field);
        return o > 0 ? o : fallback;
    }

    public static List<long> Players(long world)
    {
        var lay = DDLayout.Current;
        if (Base.Instance.TargetIs64Bit)
        {
            if (!DupeMemory.IsObject64(world)) return new();
            long gri = Base.Instance.ReadPtr(world + Off(world, "GRI", lay.WorldInfoGRI));
            if (!DupeMemory.IsObject64(gri)) return new();
            return DupeMemory.ReadArray64(gri + Off(gri, "PRIArray", lay.GriPRIArray), 128).Distinct().Where(DupeMemory.IsObject64).ToList();
        }
        int w32 = unchecked((int)world);
        if (!DupeMemory.IsObject(w32)) return new();
        int gri32 = GameChain.RdInt(w32 + Off(world, "GRI", lay.WorldInfoGRI));
        if (!DupeMemory.IsObject(gri32)) return new();
        return DupeMemory.ReadArray(gri32 + Off((uint)gri32, "PRIArray", lay.GriPRIArray), 128)
            .Distinct().Where(DupeMemory.IsObject).Select(p => (long)(uint)p).ToList();
    }

    private static List<long> Equipment(long hero)
    {
        if (Base.Instance.TargetIs64Bit)
        {
            if (!DupeMemory.IsObject64(hero)) throw new InvalidOperationException("Player equipment is not available yet.");
            var f = HeroFields.Of64(hero);
            int level = Base.Instance.ReadI32(hero + f.Level), cap = Base.Instance.ReadI32(hero + f.LevelCap);
            if (level < 0 || level > 1000 || cap < 1 || cap > 10000)
                throw new InvalidOperationException("Player hero layout could not be verified.");
            var items = DupeMemory.ReadArray64(hero + f.Equipments, 128);
            long weapon = Base.Instance.ReadPtr(hero + f.Weapon);
            if (GameChain.IsGamePtr64(weapon)) items.Add(weapon);
            return items.Distinct().ToList();
        }
        int h32 = unchecked((int)hero);
        if (!DupeMemory.IsObject(h32)) throw new InvalidOperationException("Player equipment is not available yet.");
        var f32 = HeroFields.Of(h32);
        int lvl32 = GameChain.RdInt(h32 + f32.Level), cap32 = GameChain.RdInt(h32 + f32.LevelCap);
        if (lvl32 < 0 || lvl32 > 1000 || cap32 < 1 || cap32 > 10000)
            throw new InvalidOperationException("Player hero layout could not be verified.");
        var items32 = DupeMemory.ReadArray(h32 + f32.Equipments, 128).Select(p => (long)(uint)p).ToList();
        int wpn32 = GameChain.RdInt(h32 + f32.Weapon);
        if (GameChain.IsGamePtr(wpn32)) items32.Add((uint)wpn32);
        return items32.Distinct().ToList();
    }

    public static MultiplayerScan Read(long world, CancellationToken cancel)
    {
        var session = DupeSession.Current;
        session.Check();
        bool is64 = Base.Instance.TargetIs64Bit;
        var lay = DDLayout.Current;
        var players = Players(world);
        var result = new List<MultiplayerItem>();
        int missing = 0;
        foreach (long pri in players)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                long hero = is64
                    ? Base.Instance.ReadPtr(pri + Off(pri, "myHero", lay.PriMyHero))
                    : (uint)GameChain.RdInt(unchecked((int)pri) + Off(pri, "myHero", lay.PriMyHero));
                string playerName = Watermark.StripColorTags(is64
                    ? DupeMemory.ReadString64(pri + Off(pri, "PlayerName", lay.PriPlayerName))
                    : DupeMemory.ReadString(unchecked((int)pri) + Off(pri, "PlayerName", lay.PriPlayerName)));
                int heroNameOff = is64 ? HeroFields.Of64(hero).Name : HeroFields.Of(unchecked((int)hero)).Name;
                string heroName = Watermark.StripColorTags(is64
                    ? DupeMemory.ReadString64(hero + heroNameOff)
                    : DupeMemory.ReadString(unchecked((int)hero) + heroNameOff));
                foreach (long equipment in Equipment(hero))
                {
                    try
                    {
                        long address = equipment + lay.ItemNativeOffset;
                        ItemIdentity id;
                        string typeName, qualityName;
                        int level;
                        if (is64)
                        {
                            var n64 = DupeMemory.ReadItem64(address);
                            id = ItemIdentity.Of(n64);
                            if (!id.Matches(DupeMemory.ReadItem64(address))) continue;
                            typeName = n64.EquipmentType.ToString();
                            qualityName = QualityDisplay.Name(n64.NameIndex_QualityDescriptor);
                            level = n64.Level;
                        }
                        else
                        {
                            var n = DupeMemory.ReadItem(unchecked((int)address));
                            id = ItemIdentity.Of(n);
                            if (!id.Matches(DupeMemory.ReadItem(unchecked((int)address)))) continue;
                            typeName = n.EquipmentType.ToString();
                            qualityName = QualityDisplay.Name(n.NameIndex_QualityDescriptor);
                            level = n.Level;
                        }
                        string name = DupeMemory.ItemName(address);
                        result.Add(new(address, pri, hero, id, session, playerName, heroName,
                            name, typeName, qualityName, level));
                    }
                    catch { missing++; }
                }
            }
            catch { missing++; }
        }
        session.Check();
        return new(result, players.Count, missing);
    }

    public static void Verify(MultiplayerItem item, long world)
    {
        if (item.Floor != null) { FloorEquipment.Verify(item, world); return; }
        item.Session.Check();
        bool is64 = Base.Instance.TargetIs64Bit;
        var lay = DDLayout.Current;
        long liveHero = is64
            ? Base.Instance.ReadPtr(item.Pri + Off(item.Pri, "myHero", lay.PriMyHero))
            : (uint)GameChain.RdInt(unchecked((int)item.Pri) + Off(item.Pri, "myHero", lay.PriMyHero));
        bool idMatch = is64
            ? item.Identity.Matches(DupeMemory.ReadItem64(item.Address))
            : item.Identity.Matches(DupeMemory.ReadItem(unchecked((int)item.Address)));
        if (!Players(world).Contains(item.Pri) || liveHero != item.Hero ||
            !Equipment(item.Hero).Contains(item.Address - lay.ItemNativeOffset) ||
            !idMatch)
            throw new InvalidOperationException("That player left, changed heroes, or unequipped the item. Pick their equipment again.");
    }
}
