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
public partial class HeroViewerView : UserControl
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
    private const int OFF_HERO_MANA          = 0x53C;
    private const int OFF_HE_ITEMNATIVE      = 0x38;  // UHeroEquipment → inline ItemNative

    public HeroViewerView()
    {
        InitializeComponent();
    }

    // ── Scan ─────────────────────────────────────────────────────────

    private async void BtnScan_Click(object sender, RoutedEventArgs e)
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
        if (!Base.OpenProcess())
        {
            string off = GameChain.DescribeScanFailure(0);
            LblStatus.Text = off;
            UpdateEmptyState(off);
            BtnScan.IsEnabled = true;
            return;
        }
        try
        {
            if (Window.GetWindow(this) is not MainWindow mw) return; // finally re-enables the button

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

        // ── Shell ──
        var card = new Border
        {
            Width = 376,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            Background = (Brush)FindResource("SurfaceLightBrush"),
            ClipToBounds = true
        };
        var mainStack = new StackPanel();
        card.Child = new Grid { Children = { mainStack } };

        // ── Header band — 80x80 hero portrait + name + class pill + level ──
        var headerBand = new Border
        {
            Background = (Brush)FindResource("SurfaceLighterBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(10, 10, 0, 0)
        };
        var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var portrait = HeroPortraitSpec.FromLive(hero, native);
        if (portrait is { IsValid: true })
        {
            var headerDock = new DockPanel { LastChildFill = true };
            var accentColor = FindResource("AccentBrush") is SolidColorBrush ab ? ab.Color : Color.FromRgb(88, 101, 242);
            var portSlot = ItemCard.CreateHeroPortraitSlot(portrait, accentColor, size: 80, cornerRadius: 12);
            portSlot.VerticalAlignment = VerticalAlignment.Center;
            portSlot.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(portSlot, Dock.Left);
            headerDock.Children.Add(portSlot);
            headerDock.Children.Add(header);
            headerBand.Child = headerDock;
        }
        else
        {
            headerBand.Child = header;
        }

        header.Children.Add(new TextBlock
        {
            Text = heroName,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        metaRow.Children.Add(new Border
        {
            Background = (Brush)FindResource("AccentSubtleBrush"),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = className,
                Foreground = (Brush)FindResource("AccentBrush"),
                FontWeight = FontWeights.Bold,
                FontSize = 10.5
            }
        });
        metaRow.Children.Add(new TextBlock
        {
            Text = $"Lv {native.Level} / {native.MaxLevel}",
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        });
        header.Children.Add(metaRow);

        header.Children.Add(new TextBlock
        {
            Text = "Double-click to edit hero",
            FontSize = 9.5,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(0, 6, 0, 0)
        });
        mainStack.Children.Add(headerBand);

        // ── Stats (rule-separated icon-over-number rows, consistent with Forge cards) ──
        var statsBody = new StackPanel { Margin = new Thickness(14, 10, 14, 4) };
        mainStack.Children.Add(statsBody);

        var (fallbackAb1, fallbackAb2) = Behaviors.GameIcon.HeroAbilityKeys(className);
        string ab1Icon = !string.IsNullOrEmpty(portrait?.Ability1IconPath) ? portrait.Ability1IconPath : fallbackAb1;
        string ab2Icon = !string.IsNullOrEmpty(portrait?.Ability2IconPath) ? portrait.Ability2IconPath : fallbackAb2;

        var heroRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        AddStatColumn(heroRow, "hero_health",  "HP",      u.HeroHealth,  fallbackKey: "hero_health");
        AddStatColumn(heroRow, "hero_speed",   "Speed",   u.HeroSpeed,   fallbackKey: "hero_speed");
        AddStatColumn(heroRow, "hero_damage",  "Damage",  u.HeroDamage,  fallbackKey: "hero_damage");
        AddStatColumn(heroRow, "hero_casting", "Casting", u.HeroCasting, fallbackKey: "hero_casting");
        statsBody.Children.Add(heroRow);

        // Middle row — the 2 class skills centered between Hero and Tower stats (matches in-game UI)
        var skillRow = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 2,
            Width = 174,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 2)
        };
        AddStatColumn(skillRow, ab1Icon, "Skill 1", u.HeroSkill1, fallbackKey: fallbackAb1);
        AddStatColumn(skillRow, ab2Icon, "Skill 2", u.HeroSkill2, fallbackKey: fallbackAb2);
        statsBody.Children.Add(skillRow);

        statsBody.Children.Add(HairlineDivider());

        var towerRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        AddStatColumn(towerRow, "tower_health", "Tower HP",   u.TowerHealth, fallbackKey: "tower_health");
        AddStatColumn(towerRow, "tower_speed",  "Tower Rate", u.TowerSpeed,  fallbackKey: "tower_speed");
        AddStatColumn(towerRow, "tower_damage", "Tower Dmg",  u.TowerDamage, fallbackKey: "tower_damage");
        AddStatColumn(towerRow, "tower_range",  "Tower AOE",  u.TowerRange,  fallbackKey: "tower_range");
        statsBody.Children.Add(towerRow);

        // ── Equipment (DD1 in-game paper-doll slot layout) ──
        int heldHe = RdPtr(hero + f.Weapon);
        var equipment = ReadPtrArray(hero + f.Equipments);
        var equipped = new List<EquippedSlot>(equipment.Count);
        foreach (int he in equipment)
        {
            var slot = TryReadEquipSlot(he, he == heldHe);
            if (slot != null) equipped.Add(slot);
        }

        var equipStack = new StackPanel { Margin = new Thickness(12, 8, 12, 12) };
        equipStack.Children.Add(HairlineDivider(topMargin: 2, bottomMargin: 8));
        equipStack.Children.Add(SectionLabel($"I N V E N T O R Y   ·   {equipped.Count}"));
        equipStack.Children.Add(new Border { Height = 7 });

        BuildPaperDoll(equipStack, equipped, className);
        mainStack.Children.Add(equipStack);

        // ── Interactions: double-click the card (outside item slots)
        //    opens the hero editor. ──
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonDown += (_, e2) =>
        {
            if (e2.ClickCount == 2) OpenEditor(nativeAddr, Base.Genus.Hero, heroName);
        };

        return card;
    }

    private sealed class EquippedSlot
    {
        public int Address;
        public ItemUser User = new();
        public string Name = "";
        public ItemIconSpec? Icon;
        public bool Held;
    }

    private EquippedSlot? TryReadEquipSlot(int he, bool held)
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
            return new EquippedSlot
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

    // Arranges equipped gear like DD1's Inventory screen, showing only slots
    // relevant to the hero's class (or any slot that actually holds an item):
    //   Top strip : [ Hat ]       [ Mask ]
    //   Row 0     : [ Weapon ]    [ Helmet ]   [ Bracers ]
    //   Row 1     : [ Shield ]    [ Torso ]    [ Gloves ]
    //   Row 2     : [ Familiar ]  [ Boots ]    [ Weapon 2 / Familiar 2 ]
    private void BuildPaperDoll(Panel host, List<EquippedSlot> items, string className)
    {
        var remaining = new List<EquippedSlot>(items);
        EquippedSlot? Take(Func<EquippedSlot, bool> pred)
        {
            int idx = remaining.FindIndex(x => pred(x));
            if (idx < 0) return null;
            var hit = remaining[idx];
            remaining.RemoveAt(idx);
            return hit;
        }

        bool HasClass(params string[] names) =>
            names.Any(n => className.Contains(n, StringComparison.OrdinalIgnoreCase));

        bool usesShield      = HasClass("Squire", "Countess", "Guardian");
        bool usesSecondWpn   = HasClass("Barbarian", "Jester", "Series EV", "EV");
        bool isSummoner      = HasClass("Summoner");
        bool usesWeapon      = !isSummoner;

        var hat       = Take(x => x.User.EquipmentType == EquipmentType.Hat);
        var mask      = Take(x => x.User.EquipmentType == EquipmentType.Mask);
        var helmet    = Take(x => x.User.EquipmentType == EquipmentType.ArmorHelmet);
        var torso     = Take(x => x.User.EquipmentType == EquipmentType.ArmorTorso);
        var boots     = Take(x => x.User.EquipmentType == EquipmentType.ArmorBoots);
        var bracers   = Take(x => x.User.EquipmentType == EquipmentType.ArmGuard);
        var gloves    = Take(x => x.User.EquipmentType == EquipmentType.ArmorGloves);
        var shield    = Take(x => x.User.EquipmentType == EquipmentType.Shield);
        var weapon1   = Take(x => x.User.EquipmentType == EquipmentType.Weapon && x.Held)
                     ?? Take(x => x.User.EquipmentType == EquipmentType.Weapon);
        var familiar1 = Take(x => x.User.EquipmentType == EquipmentType.Familiar);
        // Bottom-right secondary slot: 2nd weapon (Barbarian/EV/Jester), 2nd familiar (Summoner), or any overflow item.
        var second    = Take(x => x.User.EquipmentType == EquipmentType.Weapon)
                     ?? Take(x => x.User.EquipmentType == EquipmentType.Familiar)
                     ?? (remaining.Count > 0 ? Take(_ => true) : null);

        // Top accessory bar: Hat | Mask (compact horizontal tiles, like DD1's top row)
        var accGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 5) };
        accGrid.Children.Add(BuildAccessoryTile(hat, "HAT"));
        accGrid.Children.Add(BuildAccessoryTile(mask, "MASK"));
        host.Children.Add(accGrid);

        // Main 3x3 paper-doll grid (empty slots irrelevant to this class stay blank)
        UIElement SlotOrBlank(EquippedSlot? s, bool relevant, string label) =>
            s != null ? BuildDollTile(s, label)
            : relevant ? BuildEmptyDollTile(label)
            : new Border { MinHeight = 94, Margin = new Thickness(2.5) };

        string secondLabel = isSummoner ? "FAMILIAR 2" : "WEAPON 2";
        bool showSecond = usesSecondWpn || isSummoner;

        var doll = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        doll.Children.Add(SlotOrBlank(weapon1,   usesWeapon,  "WEAPON"));
        doll.Children.Add(BuildDollTile(helmet,               "HELMET"));
        doll.Children.Add(BuildDollTile(bracers,              "BRACERS"));
        doll.Children.Add(SlotOrBlank(shield,    usesShield,  "SHIELD"));
        doll.Children.Add(BuildDollTile(torso,                "TORSO"));
        doll.Children.Add(BuildDollTile(gloves,               "GLOVES"));
        doll.Children.Add(BuildDollTile(familiar1,            "FAMILIAR"));
        doll.Children.Add(BuildDollTile(boots,                "BOOTS"));
        doll.Children.Add(SlotOrBlank(second,    showSecond,  secondLabel));
        host.Children.Add(doll);

        // Overflow row only if a modded hero somehow carries >11 equipped items
        if (remaining.Count > 0)
        {
            var overflow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var r in remaining)
                overflow.Children.Add(BuildDollTile(r, TypeLabel(r.User.EquipmentType).ToUpperInvariant()));
            host.Children.Add(overflow);
        }
    }

    private Border BuildAccessoryTile(EquippedSlot? slot, string placeholder)
    {
        if (slot == null)
        {
            return new Border
            {
                Height = 42,
                Margin = new Thickness(2.5, 0, 2.5, 0),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = placeholder,
                    FontSize = 8.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Opacity = 0.55,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        var qColor = ForgeViewerView.GetAccentColor(slot.User.Quality2);
        var restBorder = new SolidColorBrush(Color.FromArgb(145, qColor.R, qColor.G, qColor.B));
        var hoverBorder = new SolidColorBrush(qColor);

        var dock = new DockPanel { LastChildFill = true, Margin = new Thickness(5, 4, 6, 4) };
        if (slot.Icon is { IsValid: true })
        {
            var icon = ItemCard.CreateIconSlot(slot.Icon, qColor, size: 32, cornerRadius: 5);
            icon.Margin = new Thickness(0, 0, 7, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = slot.Name,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = $"Lv {slot.User.Level}",
            FontSize = 8.5,
            Foreground = (Brush)FindResource("TextMutedBrush")
        });
        dock.Children.Add(text);

        var tile = new Border
        {
            Height = 42,
            Margin = new Thickness(2.5, 0, 2.5, 0),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)FindResource("SurfaceLighterBrush"),
            BorderBrush = restBorder,
            BorderThickness = new Thickness(1.5),
            Cursor = Cursors.Hand,
            ToolTip = BuildSlotTooltip(slot),
            Child = dock
        };
        tile.MouseEnter += (_, _) => tile.BorderBrush = hoverBorder;
        tile.MouseLeave += (_, _) => tile.BorderBrush = restBorder;
        tile.MouseLeftButtonDown += (_, e2) =>
        {
            if (e2.ClickCount == 2) { OpenEditor(slot.Address, Base.Genus.Item, slot.Name); e2.Handled = true; }
        };
        return tile;
    }

    private Border BuildDollTile(EquippedSlot? slot, string placeholder)
    {
        if (slot == null) return BuildEmptyDollTile(placeholder);

        var qColor = ForgeViewerView.GetAccentColor(slot.User.Quality2);
        var restBorder = new SolidColorBrush(Color.FromArgb(145, qColor.R, qColor.G, qColor.B));
        var hoverBorder = new SolidColorBrush(qColor);

        var stack = new StackPanel
        {
            Margin = new Thickness(5, 6, 5, 5),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (slot.Icon is { IsValid: true })
        {
            var icon = ItemCard.CreateIconSlot(slot.Icon, qColor, size: 48, cornerRadius: 7);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(icon);
        }

        stack.Children.Add(new TextBlock
        {
            Text = slot.Name,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 11.5,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = 23,
            Margin = new Thickness(0, 4, 0, 0)
        });

        var sub = new TextBlock
        {
            FontSize = 8.5,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        };
        if (slot.Held)
        {
            sub.Inlines.Add(new System.Windows.Documents.Run("IN HAND · ")
            {
                Foreground = (Brush)FindResource("AccentBrush"),
                FontWeight = FontWeights.Bold
            });
        }
        sub.Inlines.Add(new System.Windows.Documents.Run($"Lv {slot.User.Level}")
        {
            Foreground = (Brush)FindResource("TextMutedBrush")
        });
        stack.Children.Add(sub);

        var tile = new Border
        {
            MinHeight = 94,
            Margin = new Thickness(2.5),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("SurfaceLighterBrush"),
            BorderBrush = restBorder,
            BorderThickness = new Thickness(1.5),
            Cursor = Cursors.Hand,
            ToolTip = BuildSlotTooltip(slot),
            Child = stack
        };
        tile.MouseEnter += (_, _) => tile.BorderBrush = hoverBorder;
        tile.MouseLeave += (_, _) => tile.BorderBrush = restBorder;
        tile.MouseLeftButtonDown += (_, e2) =>
        {
            if (e2.ClickCount == 2) { OpenEditor(slot.Address, Base.Genus.Item, slot.Name); e2.Handled = true; }
        };
        return tile;
    }

    private Border BuildEmptyDollTile(string placeholder) => new()
    {
        MinHeight = 94,
        Margin = new Thickness(2.5),
        CornerRadius = new CornerRadius(8),
        Background = new SolidColorBrush(Color.FromArgb(string.IsNullOrEmpty(placeholder) ? (byte)12 : (byte)26, 0, 0, 0)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(string.IsNullOrEmpty(placeholder) ? (byte)25 : (byte)55, 255, 255, 255)),
        BorderThickness = new Thickness(1),
        Child = string.IsNullOrEmpty(placeholder) ? null : new TextBlock
        {
            Text = placeholder,
            FontSize = 8.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static string BuildSlotTooltip(EquippedSlot slot)
    {
        var u = slot.User;
        var sb = new System.Text.StringBuilder();
        sb.Append(slot.Name);
        sb.Append($"\n{QualityDisplay.Name(u.Quality2)} {TypeLabel(u.EquipmentType)} · Lv {u.Level} / {u.MaxLevel}");
        if (slot.Held) sb.Append(" (In Hand)");
        foreach (var (_, label, value) in HeadlineStats(u))
            sb.Append($"\n{label}: {value:N0}");
        sb.Append("\n\nDouble-click to edit item");
        return sb.ToString();
    }

    private Border HairlineDivider(double topMargin = 7, double bottomMargin = 7) => new()
    {
        Height = 1,
        Background = (Brush)FindResource("BorderBrush"),
        Opacity = 0.55,
        Margin = new Thickness(0, topMargin, 0, bottomMargin)
    };

    // Forge-card style stat column: icon over bold tabular number over muted label.
    private void AddStatColumn(Panel parent, string iconKey, string label, int value, string? fallbackKey = null)
    {
        var col = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 2),
            ToolTip = label + ": " + value.ToString("N0")
        };
        var img = new Image
        {
            Width = 20, Height = 20,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        Behaviors.GameIcon.BindImage(img, iconKey, fallbackKey);
        col.Children.Add(img);

        var num = new TextBlock
        {
            Text = ForgeViewerView.FormatStatValue(value),
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
        col.Children.Add(num);

        col.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0)
        });
        parent.Children.Add(col);
    }

    // The "couple main stats" for an equipment mini-card, in priority
    // order: damage items lead with Attack/Ranged/Elemental, everything
    // else with resists; remaining slots go to the biggest hero/tower
    // stat. At most 3 chips, zero values skipped.
    private static List<(string icon, string label, int value)> HeadlineStats(ItemUser u)
    {
        var picks = new List<(string icon, string label, int value)>();
        bool isDamageItem = u.EquipmentType == EquipmentType.Weapon
                         || u.EquipmentType == EquipmentType.Familiar;

        var primary = isDamageItem
            ? new (string, string, int)[]
            {
                ("weapon_damage",  "Attack",    u.Damage),
                ("weapon_ranged",  "Ranged",    u.RangedDamage),
                ("resist_generic", "Elemental", u.ElementalDamage?.Value ?? 0),
            }
            : new (string, string, int)[]
            {
                ("resist_generic",   "Generic",   u.Generic?.Value   ?? 0),
                ("resist_poison",    "Poison",    u.Poison?.Value    ?? 0),
                ("resist_fire",      "Fire",      u.Fire?.Value      ?? 0),
                ("resist_lightning", "Lightning", u.Lightning?.Value ?? 0),
            };
        foreach (var p in primary)
        {
            if (p.Item3 != 0 && picks.Count < 3) picks.Add(p);
        }

        if (picks.Count < 3)
        {
            var secondary = new (string, string, int)[]
            {
                ("hero_damage",  "Hero Dmg",  u.HeroDamage),
                ("tower_damage", "Tower Dmg", u.TowerDamage),
                ("hero_health",  "Hero HP",   u.HeroHealth),
                ("tower_health", "Tower HP",  u.TowerHealth),
            };
            // biggest first
            Array.Sort(secondary, (a, b) => Math.Abs(b.Item3).CompareTo(Math.Abs(a.Item3)));
            foreach (var s in secondary)
                if (s.Item3 != 0 && picks.Count < 3) picks.Add(s);
        }
        return picks;
    }

    // Spaced-caps muted section label (matches the rest of the app).
    private TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        Foreground = (Brush)FindResource("TextMutedBrush")
    };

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
