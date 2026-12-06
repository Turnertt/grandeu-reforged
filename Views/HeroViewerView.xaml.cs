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
            int heroMgr = await System.Threading.Tasks.Task.Run(() => ResolveHeroManager(mw));

            // Auto-recalibrate (self-healing), mirroring the Forge Viewer:
            // if the chain didn't resolve, re-derive the WorldInfo + seed
            // structurally from live memory in the background, then retry
            // once — no trip to Settings → CALIBRATE for the common
            // post-patch / post-restart miss.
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
                // Staged diagnosis — not running / 64-bit unsupported /
                // menu (no pawn) / chain broke.
                string why = GameChain.DescribeScanFailure(_lastResolvedPawn);
                LblStatus.Text = why;
                UpdateEmptyState(why);
                return;
            }

            // LocalLoadedHeroes (stride 8) is the player's FULL hero
            // roster — verified live to hold every saved hero, vs
            // ActiveHeroes (stride 4) which is only the in-play hero(es)
            // and made the viewer look like it showed just one. Both read
            // through GameChain's self-healing (discovered + pinned)
            // offsets. Fall back to ActiveHeroes if the full list is
            // somehow empty.
            int hm = heroMgr;
            var heroes = await System.Threading.Tasks.Task.Run(() =>
            {
                var list = GameChain.ReadLocalHeroes(hm);
                if (list.Count == 0) list = GameChain.ReadActiveHeroes(hm);
                // Resolve the hero field layout here (worker) so the card
                // builds below are cache hits on the UI thread.
                if (list.Count > 0) HeroFields.Of(list[0]);
                return list;
            });

            int shown = 0;
            foreach (int hero in heroes)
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

    private Border? TryBuildHeroCard(int hero)
    {
        var f = HeroFields.Of(hero);
        int nativeAddr = hero + f.Native;
        HeroNative native;
        HeroUser u;
        try
        {
            int size = Marshal.SizeOf(typeof(HeroNative));
            native = Base.Push<HeroNative>(Base.Instance.ReadMemory(nativeAddr, size));
            u = Base.HeroToUser(native);
        }
        catch { return null; }

        // Sanity: a real hero has a plausible level (cap is 100; 1000 is
        // generous). Protects against a stale ActiveHeroes entry pointing at
        // freed memory. Same bound as GameChain.LooksLikeHero.
        if (native.Level < 0 || native.Level > 1000) return null;

        string heroName = StripColorTags(SafeReadHeroName(nativeAddr));
        if (string.IsNullOrWhiteSpace(heroName)) heroName = "(unnamed hero)";

        // Class display name (instance, archetype template as fallback).
        // One accent colour for every class — per-class colours read noisy.
        string className = ReadFString(hero + f.ClassDisplayName);
        if (string.IsNullOrWhiteSpace(className))
        {
            int tmpl = RdPtr(hero + f.Template);
            if (IsGamePtr(tmpl))
                className = ReadFString(tmpl + f.ClassDisplayName); // archetype: same class
        }
        if (string.IsNullOrWhiteSpace(className)) className = "Hero";

        // ── Equipment (DD1 in-game paper-doll slot layout) ──
        int heldHe = RdPtr(hero + f.Weapon);
        var equipment = ReadPtrArray(hero + f.Equipments);
        var equipped = new List<HeroEquippedSlot>(equipment.Count);
        foreach (int he in equipment)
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
            Level = native.Level,
            MaxLevel = native.MaxLevel,
            User = u,
            Portrait = HeroPortraitSpec.FromLive(hero, native),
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

    private HeroEquippedSlot? TryReadEquipSlot(int he, bool held)
    {
        int addr = he + OFF_HE_ITEMNATIVE;
        try
        {
            int size = Marshal.SizeOf(typeof(ItemNative));
            var native = Base.Push<ItemNative>(Base.Instance.ReadMemory(addr, size));
            var u = Base.ItemToUser(native);
            string name = DupeMemory.ItemNameOrEmpty(addr);
            if (name.Length == 0)
                name = QualityDisplay.Name(u.Quality2) + " " + TypeLabel(u.EquipmentType);
            return new HeroEquippedSlot
            {
                Address = addr,
                User = u,
                Name = name,
                Icon = ItemIconSpec.FromLive(addr, native),
                Held = held
            };
        }
        catch { return null; }
    }

    private void OpenEditor(int address, Base.Genus genus, string name)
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

    // ── Memory helpers (shared GameChain; see Models/GameChain.cs) ───

    // Last pawn the chain resolution saw — feeds the staged failure message.
    private int _lastResolvedPawn;

    // Worker-thread safe: takes the window reference instead of calling
    // Window.GetWindow (UI-thread only).
    private int ResolveHeroManager(MainWindow main)
    {
        // Object-list route first (no character needed) — same shape as the
        // Forge Viewer; the pawn chain is the fallback.
        _lastResolvedPawn = 0;
        int hm = GameChain.ResolveHeroManagerByObjectList();
        if (hm != 0) return hm;
        _lastResolvedPawn = main.ResolvePlayerPawnAddress();
        return GameChain.ResolveHeroManager(_lastResolvedPawn);
    }

    private static List<int> ReadPtrArray(int tarrayAddr) => GameChain.ReadPtrArray(tarrayAddr);
    private static string ReadFString(int addr) => GameChain.ReadFString(addr);

    private string SafeReadHeroName(int nativeAddr)
    {
        try { return Base.ReadUni<HeroNative>(nativeAddr, "HeroName") ?? ""; }
        catch { return ""; }
    }

    // Shared display helpers — single homes in their owning views (same
    // pattern as ForgeViewerView.FormatStatValue/GetAccentColor).
    private static string StripColorTags(string s) => ItemDupeView.StripColorTags(s);
    private static string TypeLabel(EquipmentType t) => ForgeViewerView.TypeLabel(t);

    private static bool IsGamePtr(int p) => GameChain.IsGamePtr(p);
    private static int RdPtr(int addr) => GameChain.RdPtr(addr);
}
