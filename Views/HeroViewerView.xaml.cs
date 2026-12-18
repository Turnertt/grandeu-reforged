using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Modinator.Views;

// Hero deck viewer — the Forge Viewer's sibling for heroes. Walks the
// same authoritative HeroManager chain (DD1_INTERNALS.md §3), then
// ActiveHeroes instead of ItemBoxEquipments:
//
//   playerPawn +0x22C → ADunDefPlayerController
//              +0x3B8 → Player (ULocalPlayer)
//              +0x194 → ViewportClient (UDunDefViewportClient)
//              +0xCFC → TheHeroManager (UDunDefHeroManager)
//   Heroes  = HeroManager.ActiveHeroes TArray @ +0x36C (UDunDefHero*)
//
// Per-hero fields (v10.0 SDK, DD_UDKGame_classes.hpp `class UDunDefHero`):
//   +0x0424  HeroClassDisplayName (FString — localized class name)
//   +0x0444  ClassNameColor (FLinearColor, 4 floats RGBA)
//   +0x0504  the HeroNative block (StatModifiers[10] / Level / LevelCap /
//            LevelCapDemo / Experience / … / HeroName@+0x564) — the same
//            address Hero Search edits, so ShowEditor(Genus.Hero) works.
//   +0x053C  ManaPower (the hero's banked mana)
//   +0x05B0  HeroEquipments TArray (UHeroEquipment*; ItemNative @ he+0x38)
//   +0x05C8  HeroWeaponEquipment (the held weapon's UHeroEquipment*)
//   +0x05D8  BasedOnHeroTemplate (fallback for class name/color)
//
// Read-only view: all writes happen in the existing Hero/Item editors it
// opens. All reads via Base.Instance (the sanctioned Scanner path).
public partial class HeroViewerView : UserControl, ITourDemoHost
{
    // LocalLoadedHeroes / ActiveHeroes are read via GameChain.ReadLocalHeroes /
    // ReadActiveHeroes — their HeroManager offsets are version-fragile and
    // discovered + pinned (see GameChain), not hardcoded here.
    // UDunDefHero field positions (class display name, HeroNative base,
    // equipment, weapon, template) come from HeroFields — by name, with the
    // offsets in the header above as the fallback.
    // UDunDefHero.ManaPower per the SDK. A header readout was tried 2026-09-04
    // and did NOT match the in-game mana, so it was removed; verify against a
    // live value before displaying anything from this offset.
    private bool _tourDemoCardAdded;

    public void OnTourStep(string tourId, int stepIndex)
    {
        if (tourId != "HeroViewer") return;
        if (stepIndex >= 2 && CardPanel.Children.Count == 0 && !_tourDemoCardAdded)
        {
            _tourDemoCardAdded = true;
            var demoHero = new HeroCardData
            {
                HeroName = "Sir Reginald (Demo)",
                ClassName = "Squire",
                Level = 100,
                MaxLevel = 100,
                User = new HeroUser
                {
                    HeroHealth = 1200, HeroDamage = 1800, HeroSpeed = 400, HeroCasting = 500,
                    TowerHealth = 1500, TowerDamage = 2100, TowerRange = 900, TowerSpeed = 1100,
                },
                Equipped = new List<HeroEquippedSlot>
                {
                    new HeroEquippedSlot
                    {
                        Name = "Obsidian Gladius (Demo)",
                        Held = true,
                        User = new ItemUser { EquipmentType = EquipmentType.Weapon, Quality2 = (Quality2)22, Level = 250, MaxLevel = 250, Damage = 18500 },
                    },
                    new HeroEquippedSlot
                    {
                        Name = "Crystal Guardian (Demo)",
                        User = new ItemUser { EquipmentType = EquipmentType.Familiar, Quality2 = (Quality2)20, Level = 180, MaxLevel = 180, TowerDamage = 540 },
                    },
                }
            };
            var card = HeroCardBuilder.Build(this, demoHero, "Double-click hero to edit", "Double-click to open in Item Editor");
            CardPanel.Children.Add(card);
            EmptyState.Visibility = Visibility.Collapsed;
        }
    }

    public void OnTourEnd(string tourId)
    {
        if (!_tourDemoCardAdded) return;
        _tourDemoCardAdded = false;
        CardPanel.Children.Clear();
        EmptyState.Visibility = Visibility.Visible;
    }

    private const int OFF_HERO_MANA          = 0x53C;
    private const int OFF_HE_ITEMNATIVE      = 0x38;  // UHeroEquipment → inline ItemNative

    public HeroViewerView()
    {
        InitializeComponent();
    }

    // ── Scan ─────────────────────────────────────────────────────────

    private void BtnScan_Click(object sender, RoutedEventArgs e) => _ = RunHeroScanAsync();

    internal System.Threading.Tasks.Task AutoScanAsync(MainWindow host)
        => RunHeroScanAsync(host, silent: true);

    private async System.Threading.Tasks.Task RunHeroScanAsync(MainWindow? host = null, bool silent = false)
    {
        // Re-entrancy guard: a second click during the multi-second
        // recalibrate await would run a concurrent scan (racing the first
        // ForceStructuralReseed) and append duplicate hero cards.
        if (!BtnScan.IsEnabled) return;
        BtnScan.IsEnabled = false;
        CardPanel.Children.Clear();
        // Ensure the Scanner is attached to the live game before any reads
        // — matches the Forge Viewer. Without this the Hero scan could run
        // against a not-yet-attached / stale Scanner and leave attachment
        // state inconsistent for a later Calibrate.
        if (!Base.OpenProcess(notify: !silent))
        {
            string off = GameChain.DescribeScanFailure(0);
            LblStatus.Text = off;
            UpdateEmptyState(off);
            BtnScan.IsEnabled = true;
            return;
        }
        try
        {
            MainWindow? mw = host ?? Window.GetWindow(this) as MainWindow;
            if (mw == null) return; // finally re-enables the button

            // The chain resolve can be a multi-second WorldInfo sweep on a
            // cold cache — run it (and the roster read) off the UI thread,
            // like the Forge Viewer. The pawn-scan calls serialize on
            // MainWindow's scan gate against the Auto-Kill task.
            LblStatus.Text = "Locating heroes...";
            long heroMgr = await System.Threading.Tasks.Task.Run(() => ResolveHeroManager(mw));

            if (heroMgr == 0)
            {
                heroMgr = await System.Threading.Tasks.Task.Run(() =>
                {
                    mw.InvalidatePawnScanCache();
                    return ResolveHeroManager(mw);
                });
                if (heroMgr == 0)
                {
                    LblStatus.Text = "Recalibrating from live memory...";
                    heroMgr = await System.Threading.Tasks.Task.Run(() =>
                    {
                        mw.ForceStructuralReseed();
                        return ResolveHeroManager(mw);
                    });
                }
            }

            if (heroMgr == 0)
            {
                string why = GameChain.DescribeScanFailure(_lastResolvedPawn);
                LblStatus.Text = why;
                UpdateEmptyState(why);
                return;
            }

            long hm = heroMgr;
            var heroes = await System.Threading.Tasks.Task.Run(() =>
            {
                var list = GameChain.ReadLocalHeroes64(hm);
                if (list.Count == 0) list = GameChain.ReadActiveHeroes64(hm);
                if (list.Count > 0) HeroFields.Of64(list[0]);
                return list;
            });

            int shown = 0;
            foreach (long hero in heroes)
            {
                var card = TryBuildHeroCard(hero);
                if (card != null) { CardPanel.Children.Add(card); shown++; }
            }

            LblStatus.Text = shown > 0
                ? $"Showing {shown} hero{(shown == 1 ? "" : "es")}"
                : "No heroes found — make sure your hero deck is loaded, then rescan.";
            UpdateEmptyState("No heroes found.\nMake sure your hero deck is loaded, then rescan.");
        }
        catch (Exception ex)
        {
            LblStatus.Text = "Scan failed: " + ex.Message;
            UpdateEmptyState("Scan failed — is the game running?");
        }
        finally { BtnScan.IsEnabled = true; }
    }

    private void UpdateEmptyState(string emptyText)
    {
        bool hasCards = CardPanel.Children.Count > 0;
        EmptyState.Visibility = hasCards ? Visibility.Collapsed : Visibility.Visible;
        if (!hasCards) EmptyText.Text = emptyText;
    }

    // ── Card construction ────────────────────────────────────────────

    private Border? TryBuildHeroCard(long hero)
    {
        var f = HeroFields.Of64(hero);
        long nativeAddr = hero + f.Native;
        HeroUser u;
        int level, maxLevel;
        HeroPortraitSpec? portrait;
        try
        {
            if (Base.Instance.TargetIs64Bit)
            {
                int size = Marshal.SizeOf(typeof(HeroNative64));
                var native64 = Base.Push<HeroNative64>(Base.Instance.ReadMemory(nativeAddr, size));
                u = Base.HeroToUser(native64);
                level = native64.Level;
                maxLevel = native64.MaxLevel;
                portrait = HeroPortraitSpec.FromLive64(hero, native64);
            }
            else
            {
                int size = Marshal.SizeOf(typeof(HeroNative));
                var native32 = Base.Push<HeroNative>(Base.Instance.ReadMemory(nativeAddr, size));
                u = Base.HeroToUser(native32);
                level = native32.Level;
                maxLevel = native32.MaxLevel;
                portrait = HeroPortraitSpec.FromLive(unchecked((int)hero), native32);
            }
        }
        catch { return null; }

        if (level < 0 || level > 1000) return null;

        string heroName = StripColorTags(SafeReadHeroName(nativeAddr));
        if (string.IsNullOrWhiteSpace(heroName)) heroName = "(unnamed hero)";

        string className = ReadFString(hero + f.ClassDisplayName);
        if (string.IsNullOrWhiteSpace(className))
        {
            long tmpl = RdPtr(hero + f.Template);
            if (IsGamePtr(tmpl))
                className = ReadFString(tmpl + f.ClassDisplayName);
        }
        if (string.IsNullOrWhiteSpace(className)) className = "Hero";

        long heldHe = RdPtr(hero + f.Weapon);
        var equipment = ReadPtrArray(hero + f.Equipments);
        var equipped = new List<HeroEquippedSlot>(equipment.Count);
        foreach (long he in equipment)
        {
            var slot = TryReadEquipSlot(he, he == heldHe);
            if (slot != null) equipped.Add(slot);
        }

        var data = new HeroCardData
        {
            HeroAddress = hero,
            NativeAddress = nativeAddr,
            HeroName = heroName,
            ClassName = className,
            Level = level,
            MaxLevel = maxLevel,
            User = u,
            Portrait = portrait,
            Equipped = equipped
        };

        return HeroCardBuilder.Build(
            this,
            data,
            headerHint: "Double-click to edit hero",
            slotTooltipHint: "Double-click to edit item",
            onCardDoubleClick: () => OpenEditor(nativeAddr, Base.Genus.Hero, heroName),
            onSlotDoubleClick: slot => OpenEditor(slot.Address, Base.Genus.Item, slot.Name));
    }

    private HeroEquippedSlot? TryReadEquipSlot(long he, bool held)
    {
        long addr = he + DDLayout.Current.ItemNativeOffset;
        try
        {
            ItemUser u;
            ItemIconSpec? icon;
            string name;
            if (Base.Instance.TargetIs64Bit)
            {
                int size = Marshal.SizeOf(typeof(ItemNative64));
                var native64 = Base.Push<ItemNative64>(Base.Instance.ReadMemory(addr, size));
                u = Base.ItemToUser(native64);
                icon = ItemIconSpec.FromLive64(addr, native64);
                name = ItemNames.DisplayName64(he);
            }
            else
            {
                int size = Marshal.SizeOf(typeof(ItemNative));
                var native32 = Base.Push<ItemNative>(Base.Instance.ReadMemory(addr, size));
                u = Base.ItemToUser(native32);
                icon = ItemIconSpec.FromLive(unchecked((int)addr), native32);
                name = DupeMemory.ItemNameOrEmpty(unchecked((int)addr));
            }
            if (string.IsNullOrWhiteSpace(name))
                name = QualityDisplay.Name(u.Quality2) + " " + TypeLabel(u.EquipmentType);
            return new HeroEquippedSlot
            {
                Address = addr,
                User = u,
                Name = name,
                Icon = icon,
                Held = held
            };
        }
        catch { return null; }
    }

    private void OpenEditor(long address, Base.Genus genus, string name)
    {
        try
        {
            if (Application.Current.MainWindow is MainWindow main)
                main.ShowEditor(address, genus, name);
        }
        catch (Exception ex)
        {
            Base.RaiseMessage("Failed to open editor: " + ex.Message, "Hero Viewer");
        }
    }

    private long _lastResolvedPawn;

    private long ResolveHeroManager(MainWindow main)
    {
        _lastResolvedPawn = 0;
        long hm = GameChain.ResolveHeroManagerByObjectList64();
        if (hm != 0) return hm;
        _lastResolvedPawn = (uint)main.ResolvePlayerPawnAddress();
        return GameChain.ResolveHeroManager64(_lastResolvedPawn);
    }

    private static List<long> ReadPtrArray(long tarrayAddr) => GameChain.ReadPtrArray64(tarrayAddr);
    private static string ReadFString(long addr) => GameChain.ReadFString64(addr);

    private string SafeReadHeroName(long nativeAddr)
    {
        try { return Base.ReadHeroString(nativeAddr, "HeroName") ?? ""; }
        catch { return ""; }
    }

    private static string StripColorTags(string s) => ItemDupeView.StripColorTags(s);
    private static string TypeLabel(EquipmentType t) => ForgeViewerView.TypeLabel(t);

    private static bool IsGamePtr(long p) => GameChain.IsGamePtr64(p);
    private static long RdPtr(long addr) => GameChain.RdPtr64(addr);
}
