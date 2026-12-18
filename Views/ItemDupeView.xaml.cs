using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Modinator.Views;

// Dedicated item-dupe tab. Two sides: SOURCE (copied from) and TARGET
// (overwritten). Both are chosen in ItemPickerDialog, which looks like the
// Forge Viewer and reads the game itself: the target from your own items,
// the source from your items, the template library, or other players' gear
// and floor drops.
//
// Transfer policy = the engine's own FEquipmentNetInfo value-set only
// (DD1_INTERNALS.md §4): start from the sacrificial (preserve
// EVERYTHING — identity, the 6 NativeArray buffers, Flags/Mystery/pad),
// copy ONLY value/archetype fields from source, write the 3 user strings
// into target-owned buffers (in-place, or the existing allocation fallback).
// Never raw-copy the
// whole ItemNative; never copy a per-instance NativeArray pointer. This
// is the lowest-crash external dupe and supersedes the old removed
// ItemEditView clone button.
public partial class ItemDupeView : UserControl, ITourDemoHost
{
    private long? _sacrificialAddr;
    private long? _sourceAddr;
    // Identity of each picked item CAPTURED AT PICK TIME, from live memory.
    // Deliberately not looked up in any scan list at write time: a list is
    // replaced by the next rescan, and "address not in the list" must never
    // count as a PASS — that is the exact case the gate exists for (the item
    // was sold, so it vanished from the new scan), and it would sail straight
    // through into a write against freed, possibly reused memory.
    private ItemIdentity? _sacrificialId;
    private ItemIdentity? _sourceId;
    private DupeSession _sourceSession, _targetSession;
    private ItemTemplate? _templateSource;
    private MultiplayerItem? _remoteSource;
    private CancellationTokenSource? _operation;
    private bool _busy;

    // Read the item now and remember what it is. Returns false if it can't
    // be read — a selection we can't identify is one we must never write to.
    private static bool TryCaptureIdentity(long addr, out ItemIdentity id)
    {
        id = default;
        try
        {
            if (Base.Instance.TargetIs64Bit)
                id = ItemIdentity.Of(DupeMemory.ReadItem64(addr));
            else
                id = ItemIdentity.Of(DupeMemory.ReadItem(unchecked((int)addr)));
            return true;
        }
        catch { return false; }
    }

    public ItemDupeView()
    {
        InitializeComponent();
        Unloaded += (_, _) => _operation?.Cancel();
    }

    private void BtnPickSacrificial_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !Base.OpenProcess() || Window.GetWindow(this) is not MainWindow main) return;
        var picker = new ItemPickerDialog(main, ItemPickerDialog.Mode.Target, excludeAddress: _sourceAddr ?? 0,
            source: CurrentSourceShape());
        if (picker.ShowDialog() == true && picker.PickedAddress is long a)
        {
            if (!TryCaptureIdentity(a, out var id))
            {
                Base.RaiseMessage("Couldn't read that item — open the picker and choose it again.", "Item Dupe");
                return;
            }
            _sacrificialAddr = a;
            _sacrificialId = id;
            _targetSession = DupeSession.Current;
            ShowItem(true, a);
            RefreshDupeEnabled();
        }
    }

    private void BtnPickSource_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !Base.OpenProcess() || Window.GetWindow(this) is not MainWindow main) return;
        var picker = new ItemPickerDialog(main, ItemPickerDialog.Mode.Source, excludeAddress: _sacrificialAddr ?? 0);
        if (picker.ShowDialog() != true) return;
        if (picker.PickedTemplate is ItemTemplate template) { UseTemplate(template); return; }
        if (picker.PickedRemote is MultiplayerItem remote) { UseRemote(remote); return; }
        if (picker.PickedAddress is long a)
        {
            if (!TryCaptureIdentity(a, out var id))
            {
                Base.RaiseMessage("Couldn't read that item — open the picker and choose it again.", "Item Dupe");
                return;
            }
            _sourceAddr = a;
            _sourceId = id;
            _sourceSession = DupeSession.Current;
            _templateSource = null;
            _remoteSource = null;
            ShowItem(false, a);
            RefreshDupeEnabled();
        }
    }

    private void RefreshDupeEnabled()
    {
        bool ready = _sacrificialAddr is long s && (_templateSource != null || (_sourceAddr is long src && s != src));
        string? mismatch = ready && _sacrificialAddr is long sac && CurrentSourceClassPath() is string scp ? ClassMismatch(sac, scp) : null;
        BtnDupe.IsEnabled = !_busy && ready;
        // "Add to templates" lives in each card and only shows for a live
        // item (a template source is already in the library).
        BtnSaveTemplate.Visibility = _sourceAddr != null ? Visibility.Visible : Visibility.Collapsed;
        BtnSaveTargetTemplate.Visibility = _sacrificialAddr != null ? Visibility.Visible : Visibility.Collapsed;
        BtnSaveTemplate.IsEnabled = BtnSaveTargetTemplate.IsEnabled = !_busy;
        BtnPickSource.IsEnabled = BtnPickSacrificial.IsEnabled = BtnReset.IsEnabled = !_busy;
        BtnCancelOperation.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        if (_busy) return;
        TxtStatus.Text = (_sourceAddr == null && _templateSource == null) || _sacrificialAddr == null
            ? "Pick a source and a target item."
            : (_sacrificialAddr == _sourceAddr
                ? "Source and target must be different items."
                : "Ready. OVERWRITE TARGET will replace the target item." + (mismatch != null ? " " + mismatch : ""));
    }

    private bool _stackedLayout;

    private void WorkspaceScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool stack = e.NewSize.Width < 760;
        if (stack == _stackedLayout && e.PreviousSize.Width > 0) return;
        _stackedLayout = stack;

        if (stack)
        {
            ColGap.Width = new GridLength(0);
            ColRight.Width = new GridLength(0);
            Grid.SetColumn(SourceCardBorder, 0); Grid.SetRow(SourceCardBorder, 0);
            Grid.SetColumn(FlowIndicator,    0); Grid.SetRow(FlowIndicator,    1);
            Grid.SetColumn(TargetCardBorder, 0); Grid.SetRow(TargetCardBorder, 2);
            FlowArrowGlyph.Text = "\uE74B"; // Down arrow
            SourceCardBorder.MinHeight = 260;
            TargetCardBorder.MinHeight = 260;
        }
        else
        {
            ColGap.Width = new GridLength(56);
            ColRight.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(SourceCardBorder, 0); Grid.SetRow(SourceCardBorder, 0);
            Grid.SetColumn(FlowIndicator,    1); Grid.SetRow(FlowIndicator,    0);
            Grid.SetColumn(TargetCardBorder, 2); Grid.SetRow(TargetCardBorder, 0);
            FlowArrowGlyph.Text = "\uE72A"; // Right arrow
            SourceCardBorder.MinHeight = 380;
            TargetCardBorder.MinHeight = 380;
        }
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        _sacrificialAddr = null;
        _sourceAddr = null;
        _sacrificialId = null;
        _sourceId = null;
        _templateSource = null;
        _remoteSource = null;
        ClearCard(true);
        ClearCard(false);
        RefreshDupeEnabled();
    }

    private void ClearCard(bool sacrificial)
    {
        TextBlock metaT = sacrificial ? TxtSacMeta : TxtSrcMeta;
        TextBlock addrT = sacrificial ? TxtSacAddr : TxtSrcAddr;
        metaT.Text = "";
        addrT.Text = "";
        (sacrificial ? SacIconHost : SrcIconHost).Content = null;
        (sacrificial ? SacStats : SrcStats).Children.Clear();
        // Back to the centered empty state ("No X selected" lives there now).
        (sacrificial ? SacBody : SrcBody).Visibility = Visibility.Collapsed;
        (sacrificial ? SacEmpty : SrcEmpty).Visibility = Visibility.Visible;
    }

    // ── Interactive walkthrough demo (non-destructive) ───────────────

    private bool _tourDemoActive;

    public void OnTourStep(string tourId, int stepIndex)
    {
        if (tourId != "ItemDupe") return;
        _tourDemoActive = true;

        var demoSource = new ItemUser
        {
            EquipmentType = EquipmentType.Weapon,
            Quality2 = (Quality2)22, // Ultimate++
            Level = 250,
            MaxLevel = 250,
            HeroHealth = 420,
            HeroDamage = 580,
            HeroSpeed = 310,
            TowerDamage = 490,
            Damage = 18500,
        };
        var demoTarget = new ItemUser
        {
            EquipmentType = EquipmentType.Weapon,
            Quality2 = (Quality2)0, // Worn
            Level = 1,
            MaxLevel = 12,
            HeroHealth = 4,
            Damage = 18,
        };

        if (stepIndex >= 3)
            ShowDemoCard(sacrificial: false, "Obsidian Gladius (Demo)", "Weapon  /  Ultimate++  /  Lvl 250", "Demo source — read-only", demoSource);
        else
            ClearCard(sacrificial: false);

        if (stepIndex >= 5)
            ShowDemoCard(sacrificial: true, "Worn Iron Sword (Demo)", "Weapon  /  Worn  /  Lvl 1", "Demo target — will be overwritten", demoTarget);
        else
            ClearCard(sacrificial: true);

        // Show embedded picker menu preview on step 2 (Source picker) and step 4 (Target picker)
        if (stepIndex == 2)
        {
            DemoPickerHost.Visibility = Visibility.Visible;
            DemoPickerTitle.Text = "Pick Source Item";
            DemoPickerTabs.Visibility = Visibility.Visible;
            DemoPickerItem1Name.Text = "Obsidian Gladius (Demo)";
            DemoPickerItem1Meta.Text = "Weapon  ·  Ultimate++  ·  Lvl 250  ·  Dmg 18,500";
            DemoPickerBadgeText.Text = "SELECTED";
            DemoPickerItem2Name.Text = "Crystal Guardian (Demo)";
            DemoPickerItem2Meta.Text = "Familiar  ·  Ultimate+  ·  Lvl 180  ·  Tower Dmg +540";
            DemoPickerHint.Text = "Browse Your Items, saved Templates, or Players & Floor.";
            DemoPickerAction.Text = "CHOOSE SOURCE";
        }
        else if (stepIndex == 4)
        {
            DemoPickerHost.Visibility = Visibility.Visible;
            DemoPickerTitle.Text = "Pick Target Item (Will Be Overwritten)";
            DemoPickerTabs.Visibility = Visibility.Collapsed;
            DemoPickerItem1Name.Text = "Worn Iron Sword (Demo)";
            DemoPickerItem1Meta.Text = "Weapon  ·  Worn  ·  Lvl 1  ·  Item Box";
            DemoPickerBadgeText.Text = "SAME TYPE MATCH";
            DemoPickerItem2Name.Text = "Rusty Broadsword (Demo)";
            DemoPickerItem2Meta.Text = "Weapon  ·  Worn  ·  Lvl 3  ·  Item Box";
            DemoPickerHint.Text = "Only your own items appear here — matching types are listed first.";
            DemoPickerAction.Text = "CHOOSE TARGET";
        }
        else
        {
            DemoPickerHost.Visibility = Visibility.Collapsed;
        }

        BtnDupe.IsEnabled = stepIndex >= 5;
        BtnSaveTemplate.Visibility = Visibility.Collapsed;
        BtnSaveTargetTemplate.Visibility = Visibility.Collapsed;
        TxtStatus.Text = stepIndex switch
        {
            0 => "Pick a source and a target item.",
            1 => "Step 1: Click PICK SOURCE to open the source picker.",
            2 => "Step 2: Choose an item from Your Items, Templates, or Players & Floor.",
            3 => "Step 3: Source loaded! Now click PICK TARGET.",
            4 => "Step 4: Pick an unwanted item you own to overwrite.",
            _ => "Step 5: Ready — OVERWRITE TARGET copies Source onto Target.",
        };
    }

    public void OnTourEnd(string tourId)
    {
        if (!_tourDemoActive) return;
        _tourDemoActive = false;
        DemoPickerHost.Visibility = Visibility.Collapsed;

        // Restore real source card
        if (_templateSource != null)
            UseTemplate(_templateSource);
        else if (_sourceAddr is long sa)
            ShowItem(false, sa);
        else
            ClearCard(false);

        // Restore real target card
        if (_sacrificialAddr is long ta)
            ShowItem(true, ta);
        else
            ClearCard(true);

        RefreshDupeEnabled();
    }

    private void ShowDemoCard(bool sacrificial, string name, string meta, string footer, ItemUser stats)
    {
        TextBlock nameT = sacrificial ? TxtSacName : TxtSrcName;
        TextBlock metaT = sacrificial ? TxtSacMeta : TxtSrcMeta;
        TextBlock addrT = sacrificial ? TxtSacAddr : TxtSrcAddr;
        nameT.Text = name;
        nameT.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        metaT.Text = meta;
        addrT.Text = footer;
        (sacrificial ? SacIconHost : SrcIconHost).Content = null;
        BuildStats(sacrificial ? SacStats : SrcStats, stats);
        (sacrificial ? SacEmpty : SrcEmpty).Visibility = Visibility.Collapsed;
        (sacrificial ? SacBody : SrcBody).Visibility = Visibility.Visible;
    }

    // Fills one card's three text blocks and swaps the empty state out
    // for the populated body.
    private void ShowItem(bool sacrificial, long addr)
    {
        TextBlock nameT = sacrificial ? TxtSacName : TxtSrcName;
        TextBlock metaT = sacrificial ? TxtSacMeta : TxtSrcMeta;
        TextBlock addrT = sacrificial ? TxtSacAddr : TxtSrcAddr;
        try
        {
            bool is64 = Base.Instance.TargetIs64Bit;
            ItemUser u;
            ItemIconSpec? icon;
            if (is64)
            {
                int size = Marshal.SizeOf(typeof(ItemNative64));
                var native64 = Base.Push<ItemNative64>(Base.Instance.ReadMemory(addr, size));
                u = Base.ItemToUser(native64);
                icon = ItemIconSpec.FromLive64(addr, native64);
            }
            else
            {
                int size = Marshal.SizeOf(typeof(ItemNative));
                var native = Base.Push<ItemNative>(Base.Instance.ReadMemory(addr, size));
                u = Base.ItemToUser(native);
                icon = ItemIconSpec.FromLive(unchecked((int)addr), native);
            }
            string name = ResolveDisplayName(addr);
            string forger = StripColorTags(Base.ReadItemString(addr, "ForgerName") ?? "");

            nameT.Text = name;
            nameT.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimaryBrush");
            metaT.Text = $"{u.EquipmentType}  /  {QualityDisplay.Name(u.Quality2)}  /  Lvl {u.Level}" +
                         (string.IsNullOrWhiteSpace(forger) ? "" : $"  /  forged by {forger}");
            addrT.Text = Base.AddressToString(addr);
            SetCardIcon(sacrificial, icon, u.EquipmentType);
            BuildStats(sacrificial ? SacStats : SrcStats, u);
        }
        catch (Exception ex)
        {
            nameT.Text = "(could not read item)";
            nameT.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerBrush");
            metaT.Text = ex.Message;
            addrT.Text = "";
            (sacrificial ? SacIconHost : SrcIconHost).Content = null;
            (sacrificial ? SacStats : SrcStats).Children.Clear();
        }
        (sacrificial ? SacEmpty : SrcEmpty).Visibility = Visibility.Collapsed;
        (sacrificial ? SacBody : SrcBody).Visibility = Visibility.Visible;
    }

    private void SetCardIcon(bool sacrificial, ItemIconSpec? spec, EquipmentType equipType)
    {
        var host = sacrificial ? SacIconHost : SrcIconHost;
        host.Content = spec is { IsValid: true }
            ? ItemCard.CreateIconSlot(spec, ForgeViewerView.GetTypeColor(equipType), size: 72, cornerRadius: 10)
            : null;
    }

    // Renders the item's stat block — same icon set / layout the Forge
    // Viewer card uses. Zero-value rows are dropped so a card only shows
    // what the item actually has.
    private void BuildStats(Panel host, ItemUser u)
    {
        host.Children.Clear();

        AddStatGrid(host, new (string?, string, int)[]
        {
            ("hero_health",  "Hero HP",   u.HeroHealth),
            ("hero_damage",  "Hero Dmg",  u.HeroDamage),
            ("hero_speed",   "Hero Spd",  u.HeroSpeed),
            ("hero_casting", "Casting",   u.HeroCasting),
            ("tower_health", "Tower HP",  u.TowerHealth),
            ("tower_damage", "Tower Dmg", u.TowerDamage),
            ("tower_range",  "Tower Rng", u.TowerRange),
            ("tower_speed",  "Tower Spd", u.TowerSpeed),
        });

        var wpn = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        AddChip(wpn, "weapon_damage",      "Damage",      u.Damage);
        AddChip(wpn, "weapon_ranged",      "Ranged",      u.RangedDamage);
        AddChip(wpn, "weapon_knockback",   "Knockback",   u.Knockback);
        AddChip(wpn, "weapon_projectiles", "Projectiles", u.NumberOfProjectiles);
        AddChip(wpn, "weapon_projspeed",   "Proj Spd",    u.SpeedOfProjectiles);
        AddChip(wpn, "weapon_reload",      "Reload",      u.ReloadSpeed);
        AddChip(wpn, "weapon_chargespeed", "Charge",      u.ChargeSpeed);
        AddChip(wpn, "weapon_shotspersec", "Shots/s",     u.ShotsPerSecond);
        AddChip(wpn, "weapon_clipammo",    "Clip",        u.ClipAmmo);
        AddChip(wpn, "weapon_blocking",    "Block",       u.Blocking);
        if (wpn.Children.Count > 0) { AddDivider(host); host.Children.Add(wpn); }

        var res = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        AddChip(res, "resist_generic",   "Generic",   u.Generic?.Value   ?? 0);
        AddChip(res, "resist_poison",    "Poison",    u.Poison?.Value    ?? 0);
        AddChip(res, "resist_fire",      "Fire",      u.Fire?.Value      ?? 0);
        AddChip(res, "resist_lightning", "Lightning", u.Lightning?.Value ?? 0);
        if (res.Children.Count > 0) { AddDivider(host); host.Children.Add(res); }
    }

    private void AddStatGrid(Panel host, (string? icon, string label, int value)[] stats)
    {
        var grid = new Grid();
        for (int c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        int shown = 0;
        foreach (var (icon, label, value) in stats)
        {
            if (value == 0) continue;
            int row = shown / 4, col = shown % 4;
            if (col == 0) grid.RowDefinitions.Add(new RowDefinition());
            AddIconStat(grid, row, col, icon, label, value);
            shown++;
        }
        if (shown > 0) host.Children.Add(grid);
    }

    private void AddDivider(Panel host) => host.Children.Add(new Border
    {
        Height = 1,
        Background = (Brush)FindResource("BorderBrush"),
        Opacity = 0.4,
        Margin = new Thickness(0, 8, 0, 0)
    });

    private void AddIconStat(Grid grid, int row, int col, string? iconPath, string label, int value)
    {
        var panel = new StackPanel();
        var valRow = new StackPanel { Orientation = Orientation.Horizontal };
        if (iconPath != null)
        {
            var img = new Image
            {
                Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Behaviors.GameIcon.BindImage(img, iconPath);
            valRow.Children.Add(img);
        }
        valRow.Children.Add(new TextBlock
        {
            Text = value.ToString("N0"),
            FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(valRow);
        panel.Children.Add(new TextBlock
        {
            Text = label, FontSize = 9.5,
            Foreground = (Brush)FindResource("TextMutedBrush")
        });

        var tile = new Border
        {
            Background = (Brush)FindResource("SurfaceLightBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 6, 6),
            Child = panel
        };
        Grid.SetRow(tile, row);
        Grid.SetColumn(tile, col);
        grid.Children.Add(tile);
    }

    private void AddChip(WrapPanel parent, string iconPath, string label, int value)
    {
        if (value == 0) return;
        var chip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chipImg = new Image
        {
            Width = 13, Height = 13, Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85
        };
        RenderOptions.SetBitmapScalingMode(chipImg, BitmapScalingMode.HighQuality);
        Behaviors.GameIcon.BindImage(chipImg, iconPath);
        chip.Children.Add(chipImg);
        chip.Children.Add(new TextBlock
        {
            Text = $"{label} {value:N0}",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        parent.Children.Add(new Border
        {
            Background = (Brush)FindResource("SurfaceLightBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Child = chip
        });
    }

    // DD1 rich names/forgers embed <color:r,g,b>…</color> runs; strip
    // them for display (the bytes in memory are untouched — the dupe
    // copies the raw string, not this cleaned version).
    // internal: HeroViewerView reuses it for hero/equipment names.
    internal static string StripColorTags(string s) => Watermark.StripColorTags(s);

    // Same resolver as the Forge cards and the pickers (custom name →
    // rolled base name → archetype), so an item is called the same thing
    // here as in the list it was picked from.
    private static string ResolveDisplayName(long addr)
    {
        try { return DupeMemory.ItemName(addr); }
        catch { return "(unreadable item)"; }
    }

    internal static NativeArray WriteFit(NativeArray existing, string data, string field, List<string> notes, bool allowTruncate)
    {
        if (string.IsNullOrEmpty(data)) data = " ";
        int cap = existing.MaximumLength;
        if (!GameChain.IsGamePtr(existing.Address) || cap < 2 || cap > 1048576)
        {
            notes.Add($"{field} kept (target has no text buffer)");
            return existing;
        }
        if (data.Length + 1 <= cap) return Base.WriteUniInPlace(existing, data);
        if (allowTruncate && cap - 1 >= 8)
        {
            notes.Add($"{field} shortened to {cap - 1} characters to fit");
            return Base.WriteUniInPlace(existing, data[..(cap - 1)]);
        }
        notes.Add($"{field} left blank (the target's buffer is too small for it)");
        return Base.WriteUniInPlace(existing, " ");
    }

    internal static NativeArray64 WriteFit64(NativeArray64 existing, string data, string field, List<string> notes, bool allowTruncate)
    {
        if (string.IsNullOrEmpty(data)) data = " ";
        int cap = existing.MaximumLength;
        if (!GameChain.IsGamePtr64(existing.Address) || cap < 2 || cap > 1048576)
        {
            notes.Add($"{field} kept (target has no text buffer)");
            return existing;
        }
        if (data.Length + 1 <= cap) return Base.WriteUniInPlace(existing, data);
        if (allowTruncate && cap - 1 >= 8)
        {
            notes.Add($"{field} shortened to {cap - 1} characters to fit");
            return Base.WriteUniInPlace(existing, data[..(cap - 1)]);
        }
        notes.Add($"{field} left blank (the target's buffer is too small for it)");
        return Base.WriteUniInPlace(existing, " ");
    }

    internal static string? ClassMismatch(long sacrificialAddr, string sourceClassPath)
    {
        try
        {
            string target = Base.Instance.TargetIs64Bit
                ? DupeMemory.ClassPath64(sacrificialAddr - DDLayout.X64.ItemNativeOffset)
                : DupeMemory.ClassPath(unchecked((int)sacrificialAddr - 0x38));
            if (target == "?" || sourceClassPath == "?" || target == sourceClassPath) return null;
            return $"The target is a different kind of item than the source ({DupeMemory.ClassLeaf(target)} vs " +
                   $"{DupeMemory.ClassLeaf(sourceClassPath)}), so the copy might be unstable.";
        }
        catch { return null; }
    }

    // Class, base item, equipment type and weapon type of the current
    // source, for ranking targets in the picker. null = no source yet.
    private DupeSourceShape? CurrentSourceShape()
    {
        try
        {
            if (_templateSource is ItemTemplate t)
            {
                string reference = t.References[0];
                int space = reference.IndexOf(' ');
                int type = (int)t.Values.Preview().EquipmentType;
                return new DupeSourceShape(DupeMemory.TemplateClassPath(reference), space > 0 ? reference[(space + 1)..] : "", type, null);
            }
            if (_sourceAddr is long src)
            {
                if (Base.Instance.TargetIs64Bit)
                {
                    long archetype = Base.Instance.ReadPtr(src);
                    long obj = src - DDLayout.X64.ItemNativeOffset;
                    return new DupeSourceShape(DupeMemory.ClassPath64(archetype), GameReflection64.ObjectPath(archetype),
                        Base.Instance.ReadMemory(obj + 0x112, 1)[0],
                        Base.Instance.ReadMemory(obj + DupeMemory.WeaponTypeOffset64(obj), 1)[0]);
                }
                int src32 = unchecked((int)src);
                int arch32 = GameChain.RdInt(src32);
                int obj32 = unchecked(src32 - 0x38);
                return new DupeSourceShape(DupeMemory.ClassPath(arch32), GameReflection.ObjectPath(arch32),
                    Base.Instance.ReadMemory(obj32 + 0xDA, 1)[0],
                    Base.Instance.ReadMemory(obj32 + DupeMemory.WeaponTypeOffset(obj32), 1)[0]);
            }
        }
        catch { }
        return null;
    }

    private string? CurrentSourceClassPath()
    {
        if (_templateSource is ItemTemplate t) return DupeMemory.TemplateClassPath(t.References[0]);
        if (_sourceAddr is long src)
        {
            try
            {
                return Base.Instance.TargetIs64Bit
                    ? DupeMemory.ArchetypeClassPath64(src)
                    : DupeMemory.ArchetypeClassPath(unchecked((int)src));
            }
            catch { return null; }
        }
        return null;
    }
}
