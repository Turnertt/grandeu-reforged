using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Modinator.Views;

internal sealed class HeroEquippedSlot
{
    public long Address { get; init; }
    public ItemUser User { get; init; } = new();
    public string Name { get; init; } = "";
    public ItemIconSpec? Icon { get; init; }
    public bool Held { get; init; }
    public ItemCardData? CardData { get; init; }
    public bool Dimmed { get; init; }
    public string? SelectionKey => CardData?.Key;
}

internal sealed class HeroCardData
{
    public long Pri { get; init; }
    public long HeroAddress { get; init; }
    public long NativeAddress { get; init; }
    public string? PlayerName { get; init; }
    public string HeroName { get; init; } = "";
    public string ClassName { get; init; } = "Hero";
    public int Level { get; init; }
    public int MaxLevel { get; init; }
    public HeroUser User { get; init; } = new();
    public HeroPortraitSpec? Portrait { get; init; }
    public List<HeroEquippedSlot> Equipped { get; init; } = new();
}

// Shared Hero-Viewer card builder (80x80 portrait, 3-row Hero/Skill/Tower
// stats, and class-aware DD1 paper-doll equipment layout). Used by both
// HeroViewerView (double-click hero/item to edit) and ItemBrowser's
// Players & Floor view (click item to select, double-click to pick).
internal static class HeroCardBuilder
{
    internal static Border Build(
        FrameworkElement host,
        HeroCardData data,
        string headerHint,
        string slotTooltipHint,
        Action? onCardDoubleClick = null,
        Action<HeroEquippedSlot>? onSlotClick = null,
        Action<HeroEquippedSlot>? onSlotDoubleClick = null,
        string? selectedKey = null,
        Action<string, Action<bool>>? registerSelection = null)
    {
        object Res(string key) => host.FindResource(key);

        var card = new Border
        {
            Width = 376,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Res("BorderBrush"),
            Background = (Brush)Res("SurfaceLightBrush"),
            ClipToBounds = true
        };
        var mainStack = new StackPanel();
        card.Child = new Grid { Children = { mainStack } };

        // ── Header band — 80x80 hero portrait + name + class pill + level ──
        var headerBand = new Border
        {
            Name = "HeroCardHeaderArea",
            Background = (Brush)Res("SurfaceLighterBrush"),
            BorderBrush = (Brush)Res("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(10, 10, 0, 0)
        };
        var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        if (data.Portrait is { IsValid: true })
        {
            var headerDock = new DockPanel { LastChildFill = true };
            var accentColor = Res("AccentBrush") is SolidColorBrush ab ? ab.Color : Color.FromRgb(88, 101, 242);
            var portSlot = ItemCard.CreateHeroPortraitSlot(data.Portrait, accentColor, size: 80, cornerRadius: 12);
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

        bool hasPlayer = !string.IsNullOrWhiteSpace(data.PlayerName);
        header.Children.Add(new TextBlock
        {
            Text = hasPlayer ? data.PlayerName : data.HeroName,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Res("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (hasPlayer && !string.IsNullOrWhiteSpace(data.HeroName)
            && !string.Equals(data.PlayerName, data.HeroName, StringComparison.OrdinalIgnoreCase))
        {
            header.Children.Add(new TextBlock
            {
                Text = data.HeroName,
                FontSize = 11.5,
                Foreground = (Brush)Res("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        metaRow.Children.Add(new Border
        {
            Background = (Brush)Res("AccentSubtleBrush"),
            BorderBrush = (Brush)Res("AccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = data.ClassName,
                Foreground = (Brush)Res("AccentBrush"),
                FontWeight = FontWeights.Bold,
                FontSize = 10.5
            }
        });
        metaRow.Children.Add(new TextBlock
        {
            Text = $"Lv {data.Level} / {data.MaxLevel}",
            Foreground = (Brush)Res("TextSecondaryBrush"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        });
        header.Children.Add(metaRow);

        if (!string.IsNullOrEmpty(headerHint))
        {
            header.Children.Add(new TextBlock
            {
                Text = headerHint,
                FontSize = 9.5,
                Foreground = (Brush)Res("TextMutedBrush"),
                Margin = new Thickness(0, 6, 0, 0)
            });
        }
        mainStack.Children.Add(headerBand);

        // ── Stats (rule-separated icon-over-number rows, consistent with Forge cards) ──
        var statsBody = new StackPanel { Margin = new Thickness(14, 10, 14, 4) };
        mainStack.Children.Add(statsBody);

        var (fallbackAb1, fallbackAb2) = Behaviors.GameIcon.HeroAbilityKeys(data.ClassName);
        string ab1Icon = !string.IsNullOrEmpty(data.Portrait?.Ability1IconPath) ? data.Portrait.Ability1IconPath : fallbackAb1;
        string ab2Icon = !string.IsNullOrEmpty(data.Portrait?.Ability2IconPath) ? data.Portrait.Ability2IconPath : fallbackAb2;
        var u = data.User;

        var heroRow = new UniformGrid { Columns = 4 };
        AddStatColumn(host, heroRow, "hero_health",  "HP",      u.HeroHealth,  fallbackKey: "hero_health");
        AddStatColumn(host, heroRow, "hero_speed",   "Speed",   u.HeroSpeed,   fallbackKey: "hero_speed");
        AddStatColumn(host, heroRow, "hero_damage",  "Damage",  u.HeroDamage,  fallbackKey: "hero_damage");
        AddStatColumn(host, heroRow, "hero_casting", "Casting", u.HeroCasting, fallbackKey: "hero_casting");
        statsBody.Children.Add(heroRow);

        var skillRow = new UniformGrid
        {
            Columns = 2,
            Width = 174,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 2)
        };
        AddStatColumn(host, skillRow, ab1Icon, "Skill 1", u.HeroSkill1, fallbackKey: fallbackAb1);
        AddStatColumn(host, skillRow, ab2Icon, "Skill 2", u.HeroSkill2, fallbackKey: fallbackAb2);
        statsBody.Children.Add(skillRow);

        statsBody.Children.Add(HairlineDivider(host));

        var towerRow = new UniformGrid { Columns = 4 };
        AddStatColumn(host, towerRow, "tower_health", "Tower HP",   u.TowerHealth, fallbackKey: "tower_health");
        AddStatColumn(host, towerRow, "tower_speed",  "Tower Rate", u.TowerSpeed,  fallbackKey: "tower_speed");
        AddStatColumn(host, towerRow, "tower_damage", "Tower Dmg",  u.TowerDamage, fallbackKey: "tower_damage");
        AddStatColumn(host, towerRow, "tower_range",  "Tower AOE",  u.TowerRange,  fallbackKey: "tower_range");
        statsBody.Children.Add(towerRow);

        // ── Equipment (DD1 in-game paper-doll slot layout) ──
        var equipStack = new StackPanel { Name = "HeroCardEquipArea", Margin = new Thickness(12, 8, 12, 12) };
        equipStack.Children.Add(HairlineDivider(host, topMargin: 2, bottomMargin: 8));
        equipStack.Children.Add(SectionLabel(host, $"I N V E N T O R Y   ·   {data.Equipped.Count}"));
        equipStack.Children.Add(new Border { Height = 7 });

        BuildPaperDoll(host, equipStack, data.Equipped, data.ClassName,
            slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection);
        mainStack.Children.Add(equipStack);

        if (onCardDoubleClick != null)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonDown += (_, e2) =>
            {
                if (e2.ClickCount == 2) onCardDoubleClick();
            };
        }

        return card;
    }

    // Arranges equipped gear like DD1's Inventory screen, showing only slots
    // relevant to the hero's class (or any slot that actually holds an item):
    //   Top strip : [ Hat ]       [ Mask ]
    //   Row 0     : [ Weapon ]    [ Helmet ]   [ Bracers ]
    //   Row 1     : [ Shield ]    [ Torso ]    [ Gloves ]
    //   Row 2     : [ Familiar ]  [ Boots ]    [ Weapon 2 / Familiar 2 ]
    private static void BuildPaperDoll(
        FrameworkElement host,
        Panel panel,
        List<HeroEquippedSlot> items,
        string className,
        string slotTooltipHint,
        Action<HeroEquippedSlot>? onSlotClick,
        Action<HeroEquippedSlot>? onSlotDoubleClick,
        string? selectedKey,
        Action<string, Action<bool>>? registerSelection)
    {
        var remaining = new List<HeroEquippedSlot>(items);
        HeroEquippedSlot? Take(Func<HeroEquippedSlot, bool> pred)
        {
            int idx = remaining.FindIndex(x => pred(x));
            if (idx < 0) return null;
            var hit = remaining[idx];
            remaining.RemoveAt(idx);
            return hit;
        }

        bool HasClass(params string[] names) =>
            names.Any(n => className.Contains(n, StringComparison.OrdinalIgnoreCase));

        bool usesShield    = HasClass("Squire", "Countess", "Guardian");
        bool usesSecondWpn = HasClass("Barbarian", "Jester", "Series EV", "EV");
        bool isSummoner    = HasClass("Summoner");
        bool usesWeapon    = !isSummoner;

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
        var second    = Take(x => x.User.EquipmentType == EquipmentType.Weapon)
                     ?? Take(x => x.User.EquipmentType == EquipmentType.Familiar)
                     ?? (remaining.Count > 0 ? Take(_ => true) : null);

        var accGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 5) };
        accGrid.Children.Add(BuildAccessoryTile(host, hat,  "HAT",  slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        accGrid.Children.Add(BuildAccessoryTile(host, mask, "MASK", slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        panel.Children.Add(accGrid);

        UIElement SlotOrBlank(HeroEquippedSlot? s, bool relevant, string label) =>
            s != null ? BuildDollTile(host, s, label, slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection)
            : relevant ? BuildEmptyDollTile(host, label)
            : new Border { MinHeight = 94, Margin = new Thickness(2.5) };

        string secondLabel = isSummoner ? "FAMILIAR 2" : "WEAPON 2";
        bool showSecond = usesSecondWpn || isSummoner;

        var doll = new UniformGrid { Columns = 3 };
        doll.Children.Add(SlotOrBlank(weapon1, usesWeapon, "WEAPON"));
        doll.Children.Add(BuildDollTile(host, helmet,    "HELMET",   slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(BuildDollTile(host, bracers,   "BRACERS",  slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(SlotOrBlank(shield, usesShield, "SHIELD"));
        doll.Children.Add(BuildDollTile(host, torso,     "TORSO",    slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(BuildDollTile(host, gloves,    "GLOVES",   slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(BuildDollTile(host, familiar1, "FAMILIAR", slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(BuildDollTile(host, boots,     "BOOTS",    slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
        doll.Children.Add(SlotOrBlank(second, showSecond, secondLabel));
        panel.Children.Add(doll);

        if (remaining.Count > 0)
        {
            var overflow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var r in remaining)
                overflow.Children.Add(BuildDollTile(host, r, ForgeViewerView.TypeLabel(r.User.EquipmentType).ToUpperInvariant(),
                    slotTooltipHint, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection));
            panel.Children.Add(overflow);
        }
    }

    private static Border BuildAccessoryTile(
        FrameworkElement host,
        HeroEquippedSlot? slot,
        string placeholder,
        string slotTooltipHint,
        Action<HeroEquippedSlot>? onSlotClick,
        Action<HeroEquippedSlot>? onSlotDoubleClick,
        string? selectedKey,
        Action<string, Action<bool>>? registerSelection)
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
                    Foreground = (Brush)host.FindResource("TextMutedBrush"),
                    Opacity = 0.55,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        var qColor = ForgeViewerView.GetAccentColor(slot.User.Quality2);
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
            Foreground = (Brush)host.FindResource("TextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock
        {
            Text = $"Lv {slot.User.Level}",
            FontSize = 8.5,
            Foreground = (Brush)host.FindResource("TextMutedBrush")
        });
        dock.Children.Add(text);

        var tile = new Border
        {
            Height = 42,
            Margin = new Thickness(2.5, 0, 2.5, 0),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)host.FindResource("SurfaceLighterBrush"),
            BorderThickness = new Thickness(1.5),
            ToolTip = BuildSlotTooltip(slot, slotTooltipHint),
            Child = dock
        };
        WireTileInteraction(host, tile, slot, qColor, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection);
        return tile;
    }

    private static Border BuildDollTile(
        FrameworkElement host,
        HeroEquippedSlot? slot,
        string placeholder,
        string slotTooltipHint,
        Action<HeroEquippedSlot>? onSlotClick,
        Action<HeroEquippedSlot>? onSlotDoubleClick,
        string? selectedKey,
        Action<string, Action<bool>>? registerSelection)
    {
        if (slot == null) return BuildEmptyDollTile(host, placeholder);

        var qColor = ForgeViewerView.GetAccentColor(slot.User.Quality2);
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
            Foreground = (Brush)host.FindResource("TextPrimaryBrush"),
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
            sub.Inlines.Add(new Run("IN HAND · ")
            {
                Foreground = (Brush)host.FindResource("AccentBrush"),
                FontWeight = FontWeights.Bold
            });
        }
        sub.Inlines.Add(new Run($"Lv {slot.User.Level}")
        {
            Foreground = (Brush)host.FindResource("TextMutedBrush")
        });
        stack.Children.Add(sub);

        var tile = new Border
        {
            MinHeight = 94,
            Margin = new Thickness(2.5),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)host.FindResource("SurfaceLighterBrush"),
            BorderThickness = new Thickness(1.5),
            ToolTip = BuildSlotTooltip(slot, slotTooltipHint),
            Child = stack
        };
        WireTileInteraction(host, tile, slot, qColor, onSlotClick, onSlotDoubleClick, selectedKey, registerSelection);
        return tile;
    }

    private static void WireTileInteraction(
        FrameworkElement host,
        Border tile,
        HeroEquippedSlot slot,
        Color qColor,
        Action<HeroEquippedSlot>? onSlotClick,
        Action<HeroEquippedSlot>? onSlotDoubleClick,
        string? selectedKey,
        Action<string, Action<bool>>? registerSelection)
    {
        var restBorder = new SolidColorBrush(Color.FromArgb(145, qColor.R, qColor.G, qColor.B));
        var hoverBorder = new SolidColorBrush(qColor);
        var restBg = (Brush)host.FindResource("SurfaceLighterBrush");
        var selectedBorder = (Brush)host.FindResource("AccentBrush");
        var selectedBg = (Brush)host.FindResource("AccentSubtleBrush");

        if (slot.Dimmed)
        {
            tile.BorderBrush = restBorder;
            tile.Opacity = 0.28;
            return;
        }

        bool isSelected = slot.SelectionKey != null && slot.SelectionKey == selectedKey;
        void ApplyVisual(bool selected, bool hovered = false)
        {
            isSelected = selected;
            if (selected)
            {
                tile.BorderBrush = selectedBorder;
                tile.Background = selectedBg;
                tile.BorderThickness = new Thickness(2);
            }
            else
            {
                tile.BorderBrush = hovered ? hoverBorder : restBorder;
                tile.Background = restBg;
                tile.BorderThickness = new Thickness(1.5);
            }
        }

        ApplyVisual(isSelected);
        if (slot.SelectionKey != null && registerSelection != null)
            registerSelection(slot.SelectionKey, sel => ApplyVisual(sel));

        tile.Cursor = Cursors.Hand;
        tile.MouseEnter += (_, _) => { if (!isSelected) ApplyVisual(false, hovered: true); };
        tile.MouseLeave += (_, _) => { if (!isSelected) ApplyVisual(false, hovered: false); };
        tile.MouseLeftButtonDown += (_, e2) =>
        {
            if (onSlotClick != null)
            {
                onSlotClick(slot);
                e2.Handled = true;
            }
            if (e2.ClickCount == 2 && onSlotDoubleClick != null)
            {
                onSlotDoubleClick(slot);
                e2.Handled = true;
            }
        };
    }

    private static Border BuildEmptyDollTile(FrameworkElement host, string placeholder) => new()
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
            Foreground = (Brush)host.FindResource("TextMutedBrush"),
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static string BuildSlotTooltip(HeroEquippedSlot slot, string hint)
    {
        var u = slot.User;
        var sb = new StringBuilder();
        sb.Append(slot.Name);
        sb.Append($"\n{QualityDisplay.Name(u.Quality2)} {ForgeViewerView.TypeLabel(u.EquipmentType)} · Lv {u.Level} / {u.MaxLevel}");
        if (slot.Held) sb.Append(" (In Hand)");
        foreach (var (_, label, value) in HeadlineStats(u))
            sb.Append($"\n{label}: {value:N0}");
        if (!string.IsNullOrEmpty(hint) && !slot.Dimmed)
            sb.Append("\n\n" + hint);
        return sb.ToString();
    }

    private static Border HairlineDivider(FrameworkElement host, double topMargin = 7, double bottomMargin = 7) => new()
    {
        Height = 1,
        Background = (Brush)host.FindResource("BorderBrush"),
        Opacity = 0.55,
        Margin = new Thickness(0, topMargin, 0, bottomMargin)
    };

    private static void AddStatColumn(FrameworkElement host, Panel parent, string iconKey, string label, int value, string? fallbackKey = null)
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
            Foreground = (Brush)host.FindResource("TextPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };
        Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
        col.Children.Add(num);

        col.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 8,
            Foreground = (Brush)host.FindResource("TextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0)
        });
        parent.Children.Add(col);
    }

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
            Array.Sort(secondary, (a, b) => Math.Abs(b.Item3).CompareTo(Math.Abs(a.Item3)));
            foreach (var s in secondary)
                if (s.Item3 != 0 && picks.Count < 3) picks.Add(s);
        }
        return picks;
    }

    private static TextBlock SectionLabel(FrameworkElement host, string text) => new()
    {
        Text = text,
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        Foreground = (Brush)host.FindResource("TextMutedBrush")
    };
}
