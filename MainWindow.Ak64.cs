using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace Modinator;

// 64-bit Auto-Kill, Unlimited Mana, Max Tower Units, and Game Speed loop.
// Dispatched from AutoKillTickCore() when attached to Binaries\Win64\DunDefGame.exe.
// Uses GameReflection64.FindWorldInfos + DDLayout.X64 (live-verified 2026-12-17)
// so the 32-bit AK path stays completely untouched and zero 4 GB sweeps are needed.
public partial class MainWindow
{
    private long _cachedWorldInfo64;
    private long _cachedPlayerPawn64;
    private long _lastWiSearch64;
    private long _ak64AttachGen = -1;

    // Game-class offsets resolved by name per attach (DDLayout.X64 as fallback),
    // so future 64-bit DD1 patches that shift these fields keep working automatically.
    private int _ak64ManaOff = DDLayout.X64.ControllerManaPower;
    private int _ak64MaxManaOff = DDLayout.X64.ControllerMaxManaPower;
    private int _ak64MaxTowerOff = DDLayout.X64.GriMaxTowerUnits;
    private int _ak64LobbyOff = DDLayout.X64.GriLevelFlagsOffset;
    private uint _ak64LobbyMask = DDLayout.X64.GriIsLobbyMask;
    private int _ak64GameplayOff = DDLayout.X64.GriLevelFlagsOffset;
    private uint _ak64GameplayMask = DDLayout.X64.GriIsGameplayMask;
    private int _ak64TargetableOff = DDLayout.X64.MainTargetableActors;
    private int _ak64TargetingTeamOff = DDLayout.X64.DamageableTargetingTeam;
    private bool _ak64CtrlResolved, _ak64GriResolved, _ak64GameResolved, _ak64TargetResolved;

    private void SyncAk64Session()
    {
        long gen = Base.Instance.AttachmentGeneration;
        if (gen == _ak64AttachGen) return;
        _ak64AttachGen = gen;
        _cachedWorldInfo64 = 0;
        _cachedPlayerPawn64 = 0;
        _lastWiSearch64 = 0;
        var lay = DDLayout.X64;
        _ak64ManaOff = lay.ControllerManaPower;
        _ak64MaxManaOff = lay.ControllerMaxManaPower;
        _ak64MaxTowerOff = lay.GriMaxTowerUnits;
        _ak64LobbyOff = lay.GriLevelFlagsOffset;
        _ak64LobbyMask = lay.GriIsLobbyMask;
        _ak64GameplayOff = lay.GriLevelFlagsOffset;
        _ak64GameplayMask = lay.GriIsGameplayMask;
        _ak64TargetableOff = lay.MainTargetableActors;
        _ak64TargetingTeamOff = lay.DamageableTargetingTeam;
        _ak64CtrlResolved = _ak64GriResolved = _ak64GameResolved = _ak64TargetResolved = false;
    }

    private void ResolveGriOffsets64(long gri)
    {
        if (_ak64GriResolved || !Base.Instance.IsHeapPtr(gri)) return;
        int mt = GameReflection64.FieldOffset(gri, "MaxTowerUnits");
        if (mt > 0) _ak64MaxTowerOff = mt;
        var lobby = GameReflection64.BoolField(gri, "IsLobbyLevel");
        if (lobby.offset > 0 && lobby.mask != 0) { _ak64LobbyOff = lobby.offset; _ak64LobbyMask = lobby.mask; }
        var game = GameReflection64.BoolField(gri, "IsGameplayLevel");
        if (game.offset > 0 && game.mask != 0) { _ak64GameplayOff = game.offset; _ak64GameplayMask = game.mask; }
        _ak64GriResolved = true;
    }

    private void ResolveCtrlOffsets64(long ctrl)
    {
        if (_ak64CtrlResolved || !Base.Instance.IsHeapPtr(ctrl)) return;
        int mp = GameReflection64.FieldOffset(ctrl, "ManaPower");
        int mm = GameReflection64.FieldOffset(ctrl, "MaxManaPower");
        if (mp > 0) _ak64ManaOff = mp;
        if (mm > 0) _ak64MaxManaOff = mm;
        _ak64CtrlResolved = true;
    }

    private void ResolveGameOffsets64(long gameInfo)
    {
        if (_ak64GameResolved || !Base.Instance.IsHeapPtr(gameInfo)) return;
        int ta = GameReflection64.FieldOffset(gameInfo, "TargetableActors");
        if (ta > 0) _ak64TargetableOff = ta;
        _ak64GameResolved = true;
    }

    private void ResolveTargetOffsets64(long actor)
    {
        if (_ak64TargetResolved || !Base.Instance.IsHeapPtr(actor)) return;
        int tt = GameReflection64.FieldOffset(actor, "TargetingTeam");
        if (tt > 0) _ak64TargetingTeamOff = tt;
        _ak64TargetResolved = true;
    }

    private void AutoKillTickCore64()
    {
        SyncAk64Session();
        var lay = DDLayout.X64;

        // Validate cached WorldInfo every tick (map change reallocates WorldInfo).
        if (_cachedWorldInfo64 != 0 && !ValidateWorldInfo64(_cachedWorldInfo64, lay))
        {
            _cachedWorldInfo64 = 0;
            _cachedPlayerPawn64 = 0;
        }

        if (_cachedWorldInfo64 == 0)
        {
            long now = Environment.TickCount64;
            if (now - _lastWiSearch64 < 1500) return;
            _lastWiSearch64 = now;
            _cachedWorldInfo64 = FindBestWorldInfo64(lay);
            if (_cachedWorldInfo64 == 0)
            {
                if (_autoKillEnabled) SetAkStatus("Auto Kill: waiting for level...");
                return;
            }
        }

        long wi = _cachedWorldInfo64;

        // 1. Game Speed (TimeDilation)
        {
            float target = _speedMultiplier;
            byte[]? curB = Base.Instance.TryReadMemory(wi + lay.WorldInfoTimeDilation, 4);
            if (curB != null)
            {
                float cur = BitConverter.ToSingle(curB, 0);
                if (float.IsFinite(cur) && cur >= 0.01f && cur <= 25f && Math.Abs(cur - target) > 0.005f)
                {
                    try { Base.Instance.WriteMemory(wi + lay.WorldInfoTimeDilation, BitConverter.GetBytes(target)); }
                    catch { }
                }
            }
        }

        // 2. Gameplay-level check (GRI level flags: gameplay && !lobby)
        long gri = Base.Instance.ReadPtr(wi + lay.WorldInfoGRI);
        ResolveGriOffsets64(gri);
        bool inGameplay = IsGameplayLevel64(gri);

        // 3. Max Tower Units (GRI.MaxTowerUnits — 8-byte slot!)
        if (_maxTowerUnits && inGameplay && Base.Instance.IsHeapPtr(gri))
        {
            int curUnits = Base.Instance.ReadI32(gri + _ak64MaxTowerOff);
            if (curUnits >= 0 && curUnits <= 1_000_000 && curUnits != MAX_TOWER_UNITS_VALUE)
            {
                byte[] buf = new byte[8];
                BitConverter.GetBytes(MAX_TOWER_UNITS_VALUE).CopyTo(buf, 0);
                // Upper dword = 0 (DD1_INTERNALS §8: 4-byte-only write crashes tower allocator)
                try { Base.Instance.WriteMemory(gri + _ak64MaxTowerOff, buf); }
                catch { }
            }
        }

        // 4. Walk PawnList for local player pawn + Auto-Kill enemies
        long head = Base.Instance.ReadPtr(wi + lay.WorldInfoPawnList);
        if (!Base.Instance.IsHeapPtr(head)) return;

        var visited = new HashSet<long>();
        long curPawn = head;
        long localPlayer = 0;
        int killedPawns = 0;

        while (Base.Instance.IsHeapPtr(curPawn) && visited.Add(curPawn) && visited.Count <= 2048)
        {
            long nextPawn = Base.Instance.ReadPtr(curPawn + lay.PawnNextPawn);
            long pri = Base.Instance.ReadPtr(curPawn + lay.PawnPRI);
            long ctl = Base.Instance.ReadPtr(curPawn + lay.PawnController);

            // Identify local player pawn (has Controller -> LocalPlayer -> ViewportClient)
            bool isPlayer = Base.Instance.IsHeapPtr(pri);
            if (isPlayer && localPlayer == 0 && Base.Instance.IsHeapPtr(ctl))
            {
                long lp = Base.Instance.ReadPtr(ctl + lay.PlayerControllerPlayer);
                if (Base.Instance.IsHeapPtr(lp) && Base.Instance.IsHeapPtr(Base.Instance.ReadPtr(lp + lay.LocalPlayerViewportClient)))
                    localPlayer = curPawn;
            }

            // Auto-Kill non-player pawns in gameplay levels
            if (_autoKillEnabled && inGameplay && !isPlayer)
            {
                byte[]? hpB = Base.Instance.TryReadMemory(curPawn + lay.PawnHealth, 8);
                if (hpB != null)
                {
                    int hp = BitConverter.ToInt32(hpB, 0);
                    int hpMax = BitConverter.ToInt32(hpB, 4);
                    if (hp > 0 && hpMax > 0 && hpMax <= AK_MAX_PLAUSIBLE_HP && hp <= hpMax * 4L + 1000)
                    {
                        byte[]? lsB = Base.Instance.TryReadMemory(curPawn + lay.ActorLifeSpan, 4);
                        if (lsB != null)
                        {
                            float ls = BitConverter.ToSingle(lsB, 0);
                            if (float.IsFinite(ls) && ls >= 0f && ls <= 100000f && (ls == 0f || ls > 0.1f))
                            {
                                try
                                {
                                    Base.Instance.WriteMemory(curPawn + lay.PawnHealth, BitConverter.GetBytes(0));
                                    Base.Instance.WriteMemory(curPawn + lay.ActorLifeSpan, BitConverter.GetBytes(0.05f));
                                    killedPawns++;
                                }
                                catch { }
                            }
                        }
                    }
                }
            }

            curPawn = nextPawn;
        }

        if (localPlayer != 0) _cachedPlayerPawn64 = localPlayer;

        // 5. Unlimited Mana (local player's controller: ManaPower = MaxManaPower)
        if (_unlimitedMana && inGameplay && Base.Instance.IsHeapPtr(_cachedPlayerPawn64))
        {
            long ctrl = Base.Instance.ReadPtr(_cachedPlayerPawn64 + lay.PawnController);
            if (Base.Instance.IsHeapPtr(ctrl))
            {
                ResolveCtrlOffsets64(ctrl);
                int mana = Base.Instance.ReadI32(ctrl + _ak64ManaOff);
                int maxMana = Base.Instance.ReadI32(ctrl + _ak64MaxManaOff);
                if (maxMana > 0 && maxMana <= 1_000_000 && mana < maxMana)
                {
                    try { Base.Instance.WriteMemory(ctrl + _ak64ManaOff, BitConverter.GetBytes(maxMana)); }
                    catch { }
                }
            }
        }

        // 6. Auto-Kill enemy towers & crystals (WorldInfo.Game -> TargetableActors)
        int killedTowers = 0;
        if (_autoKillEnabled && inGameplay)
        {
            long gameInfo = Base.Instance.ReadPtr(wi + lay.WorldInfoGame);
            if (Base.Instance.IsHeapPtr(gameInfo))
            {
                ResolveGameOffsets64(gameInfo);
                var targets = GameChain.ReadPtrArray64(gameInfo + _ak64TargetableOff);
                foreach (long actor in targets)
                {
                    ResolveTargetOffsets64(actor);
                    int team = Base.Instance.ReadI32(actor + _ak64TargetingTeamOff);
                    if (team != 2) continue; // 2 = enemy (targets PLAYERS)
                    byte[]? lsB = Base.Instance.TryReadMemory(actor + lay.ActorLifeSpan, 4);
                    if (lsB == null) continue;
                    float ls = BitConverter.ToSingle(lsB, 0);
                    if (float.IsFinite(ls) && (ls == 0f || ls > 0.1f))
                    {
                        try
                        {
                            Base.Instance.WriteMemory(actor + lay.ActorLifeSpan, BitConverter.GetBytes(0.05f));
                            killedTowers++;
                        }
                        catch { }
                    }
                }
            }
        }

        if (_autoKillEnabled)
        {
            if (!inGameplay)
                SetAkStatus("Auto Kill: active (lobby/tavern — waiting for wave)");
            else if (killedPawns > 0 || killedTowers > 0)
                SetAkStatus($"Auto Kill (64-bit): active (cleared {killedPawns} enemies, {killedTowers} towers)");
            else
                SetAkStatus("Auto Kill (64-bit): active");
        }
    }

    private static bool ValidateWorldInfo64(long wi, DDLayout lay)
    {
        if (!Base.Instance.IsHeapPtr(wi)) return false;
        long vt = Base.Instance.ReadPtr(wi);
        if (!Base.Instance.IsCodePtr(vt)) return false;
        long game = Base.Instance.ReadPtr(wi + lay.WorldInfoGame);
        long gri = Base.Instance.ReadPtr(wi + lay.WorldInfoGRI);
        return Base.Instance.IsHeapPtr(game) || Base.Instance.IsHeapPtr(gri);
    }

    private static long FindBestWorldInfo64(DDLayout lay)
    {
        var worlds = GameReflection.FindWorldInfos64(rewalk: true);
        long best = 0;
        int bestPawns = -1;
        foreach (long wi in worlds)
        {
            if (!ValidateWorldInfo64(wi, lay)) continue;
            long head = Base.Instance.ReadPtr(wi + lay.WorldInfoPawnList);
            int count = 0;
            var seen = new HashSet<long>();
            long cur = head;
            while (Base.Instance.IsHeapPtr(cur) && seen.Add(cur) && count < 64)
            {
                count++;
                cur = Base.Instance.ReadPtr(cur + lay.PawnNextPawn);
            }
            if (count > bestPawns) { bestPawns = count; best = wi; }
        }
        return best;
    }

    private bool IsGameplayLevel64(long gri)
    {
        if (!Base.Instance.IsHeapPtr(gri)) return false;
        bool isLobby = (Base.Instance.ReadU32(gri + _ak64LobbyOff) & _ak64LobbyMask) != 0;
        bool isGameplay = (Base.Instance.ReadU32(gri + _ak64GameplayOff) & _ak64GameplayMask) != 0;
        return isGameplay && !isLobby;
    }

    private bool IsLobbyLevel64(long gri)
    {
        if (!Base.Instance.IsHeapPtr(gri)) return false;
        return (Base.Instance.ReadU32(gri + _ak64LobbyOff) & _ak64LobbyMask) != 0;
    }
}
