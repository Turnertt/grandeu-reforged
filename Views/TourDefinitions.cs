using System;
using System.Collections.Generic;

namespace Modinator.Views;

internal enum TourAnchorKind
{
    Center,
    Element,
    TopRightTitleBar,
}

internal enum TourPlacement
{
    Auto,
    Below,
    Above,
    Right,
    Left,
}

internal sealed class TourStep
{
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string? Tip { get; init; }
    public TourAnchorKind Anchor { get; init; } = TourAnchorKind.Element;
    /// <summary>
    /// Element x:Name to spotlight. Supports dotted paths across UserControl
    /// boundaries (e.g. "Browser.ActionsHost"). Looked up first in the active
    /// view, then in MainWindow.
    /// </summary>
    public string? TargetName { get; init; }
    public TourPlacement PreferredPlacement { get; init; } = TourPlacement.Auto;
    public double SpotlightPadding { get; init; } = 6;
}

internal sealed class TourDefinition
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string NavTag { get; init; } = "";
    public IReadOnlyList<TourStep> Steps { get; init; } = Array.Empty<TourStep>();
}

internal static class TourDefinitions
{
    public static readonly IReadOnlyList<TourDefinition> All = new[]
    {
        new TourDefinition
        {
            Id = "Home",
            DisplayName = "Home",
            NavTag = "Home",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Welcome to Grandeu: Reforged",
                    Body = "A visual memory editor for **Dungeon Defenders 1**. Your save file is backed up automatically before your first edit each session.",
                    Tip = "Click the [[?]] button in the title bar anytime to replay a tab's walkthrough.",
                },
                new TourStep
                {
                    TargetName = "SidebarNavPanel",
                    PreferredPlacement = TourPlacement.Right,
                    Title = "Pick a Tool",
                    Body = "Open **Forge Viewer**, **Hero Viewer**, **Item Dupe**, or **Templates** from the sidebar.",
                },
                new TourStep
                {
                    Anchor = TourAnchorKind.TopRightTitleBar,
                    Title = "Title-Bar Toggles & Help",
                    Body = "Quick switches right above for **Help (?)**, **Always On Top**, **Auto-Kill**, **Automate 'G'**, **Unlimited Mana**, and **Max Tower Units**.",
                    Tip = "Bind global hotkeys for these toggles in **Settings**.",
                },
                new TourStep
                {
                    TargetName = "GameSpeedSection",
                    PreferredPlacement = TourPlacement.Right,
                    Title = "Game Speed",
                    Body = "Click a speed preset (**0.5x–15x**) or type a custom multiplier and press [[Enter]].",
                },
            }
        },

        new TourDefinition
        {
            Id = "ForgeViewer",
            DisplayName = "Forge Viewer",
            NavTag = "ForgeViewer",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Forge Viewer",
                    Body = "Browse, filter, and edit every item in your **item box** and equipped on your **heroes** — individually or in bulk.",
                },
                new TourStep
                {
                    TargetName = "BtnScan",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "1. Scan Your Items",
                    Body = "Click [[SCAN ALL]] to load every item in your forge and on your heroes. Auto-scans at startup when DD1 is already open.",
                },
                new TourStep
                {
                    TargetName = "ForgeFilterSection",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "2. Search & Filter",
                    Body = "Filter your box by **Source**, **Type**, **Sort**, or **Folder**, or use the search bar above to find items by name.",
                },
                new TourStep
                {
                    TargetName = "CardScroller",
                    PreferredPlacement = TourPlacement.Above,
                    Title = "3. Double-Click to Edit",
                    Body = "[[Double-click]] any item card to open it in the **Item Editor** and change its stats, level, name, or colors.",
                },
                new TourStep
                {
                    TargetName = "BtnBulk",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "4. Bulk Edit",
                    Body = "Hold [[Ctrl + Click]] to select multiple items (or pick a Type and click **SELECT ALL**), then click [[BULK EDIT]] to edit them all at once.",
                },
            }
        },

        new TourDefinition
        {
            Id = "HeroViewer",
            DisplayName = "Hero Viewer",
            NavTag = "HeroViewer",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Hero Viewer",
                    Body = "Inspect your entire **hero deck** at a glance with live Hero, Skill, and Tower stats plus each hero's equipped paper-doll gear.",
                },
                new TourStep
                {
                    TargetName = "BtnScan",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "1. Scan Your Heroes",
                    Body = "Click [[SCAN HEROES]] to load your hero deck with live Hero, Skill, and Tower stats plus all equipped gear.",
                },
                new TourStep
                {
                    TargetName = "HeroCardHeaderArea",
                    PreferredPlacement = TourPlacement.Right,
                    Title = "2. Double-Click to Edit Hero",
                    Body = "[[Double-click]] a hero card to open the **Hero Editor** and change hero stats, level, XP, or banked mana.",
                },
                new TourStep
                {
                    TargetName = "HeroCardEquipArea",
                    PreferredPlacement = TourPlacement.Right,
                    Title = "3. Double-Click Equipped Items",
                    Body = "[[Double-click]] any equipped gear slot in a hero's inventory to jump straight into the **Item Editor** for that item.",
                },
            }
        },

        new TourDefinition
        {
            Id = "ItemDupe",
            DisplayName = "Item Dupe",
            NavTag = "ItemDupe",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Item Dupe",
                    Body = "Copy any item's stats, visuals, and text onto another item you own. The **source** is read-only; the **target** is !!overwritten!!.",
                },
                new TourStep
                {
                    TargetName = "BtnPickSource",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "1. Open Source Picker",
                    Body = "Click [[PICK SOURCE]] to choose what you want to copy. The source item is **read-only** and never modified.",
                },
                new TourStep
                {
                    TargetName = "DemoPickerPanel",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "2. Choose Any Source",
                    Body = "Inside the picker, switch between **Your Items**, **Templates**, or **Players & Floor**, click an item, and press [[CHOOSE SOURCE]].",
                },
                new TourStep
                {
                    TargetName = "BtnPickSacrificial",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "3. Open Target Picker",
                    Body = "Now your source (**Obsidian Gladius**) is loaded! Click [[PICK TARGET]] to choose an unwanted item you own to !!overwrite!!.",
                },
                new TourStep
                {
                    TargetName = "DemoPickerPanel",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "4. Choose Sacrificial Target",
                    Body = "Pick a cheap or unwanted item from **Your Items**. Matching item types appear at the top so the copy lands cleanly.",
                },
                new TourStep
                {
                    TargetName = "BtnDupe",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "5. Overwrite Target",
                    Body = "Both sides are ready (**Source → Target**). Click [[OVERWRITE TARGET]] to write the copy live into the game — you'll be asked to confirm first.",
                },
            }
        },

        new TourDefinition
        {
            Id = "Templates",
            DisplayName = "Template Library",
            NavTag = "Templates",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Template Library",
                    Body = "Store favorite items on disk as portable **`.json`** blueprints so you can duplicate them into any game, edit them offline, or share them with friends.",
                },
                new TourStep
                {
                    TargetName = "Browser",
                    PreferredPlacement = TourPlacement.Above,
                    Title = "1. Select a Saved Blueprint",
                    Body = "Templates are saved on disk as portable **`.json`** files. Click any card to select it and unlock the toolbar actions.",
                },
                new TourStep
                {
                    TargetName = "BtnTplDuplicate",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "2. Duplicate into Game",
                    Body = "Click [[DUPLICATE]] to send the selected template straight into **Item Dupe** as your Source — then just pick a target item to overwrite.",
                },
                new TourStep
                {
                    TargetName = "BtnTplEdit",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "3. Edit Offline",
                    Body = "Click [[EDIT]] (or [[double-click]] a card) to tweak the template's stats, name, colors, or description offline without touching live gear.",
                },
                new TourStep
                {
                    TargetName = "BtnTplExport",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "4. Export & Share",
                    Body = "Click [[EXPORT]] to save this single template as a `.json` file you can share with friends.",
                },
                new TourStep
                {
                    TargetName = "BtnTplMore",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "5. Packs & More",
                    Body = "Open **MORE** to **Clone** a template, **Export all templates** as a pack, **Import** files, or open the folder on disk.",
                },
            }
        },

        new TourDefinition
        {
            Id = "TemplateCreator",
            DisplayName = "Template Creator",
            NavTag = "TemplateCreator",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Template Creator",
                    Body = "Save new blueprints into your **Template Library** by capturing gear from other players, floor drops, your own Forge, or imported `.json` files.",
                },
                new TourStep
                {
                    TargetName = "TabCreatorSession",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "1. Players & Floor Tab",
                    Body = "Shows gear worn by **everyone in your current game** (as hero cards) plus **items lying on the floor**. New drops appear automatically.",
                },
                new TourStep
                {
                    TargetName = "TabCreatorForge",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "2. Forge Tab",
                    Body = "Browse **your own item box and hero gear** to save blueprints of items you already own.",
                },
                new TourStep
                {
                    TargetName = "TabCreatorImport",
                    PreferredPlacement = TourPlacement.Below,
                    Title = "3. Import Tab",
                    Body = "Drop or browse for shared **`.json` template files** or template packs from disk to add them to your library.",
                },
                new TourStep
                {
                    TargetName = "CreatorBodyGrid",
                    PreferredPlacement = TourPlacement.Above,
                    Title = "4. Select an Item",
                    Body = "Click any player's equipped gear tile or floor drop to select it (sample shown here).",
                },
                new TourStep
                {
                    TargetName = "BtnCreatorAdd",
                    PreferredPlacement = TourPlacement.Above,
                    Title = "5. Add as Template",
                    Body = "Click [[ADD AS TEMPLATE]] to save a **read-only** blueprint to your **Template Library**. Nothing in the game is changed.",
                },
            }
        },

        new TourDefinition
        {
            Id = "AdvancedSearch",
            DisplayName = "Advanced Search",
            NavTag = "ItemSearch",
            Steps = new[]
            {
                new TourStep
                {
                    Anchor = TourAnchorKind.Center,
                    Title = "Advanced Search",
                    Body = "Legacy raw memory scanners (**Item**, **Hero**, and **Misc Search**) kept as a fallback when you want to search memory directly by exact field values.",
                },
                new TourStep
                {
                    TargetName = "ResultsSection",
                    PreferredPlacement = TourPlacement.Right,
                    Title = "Raw Memory Results",
                    Body = "Fallback memory scanners for exact values. [[Double-click]] any result here to open its editor.",
                },
                new TourStep
                {
                    TargetName = "TrackedPanel",
                    PreferredPlacement = TourPlacement.Above,
                    Title = "Tracked Items",
                    Body = "Opened items stay pinned here across tabs. [[Right-click]] a row to **freeze** its values in memory.",
                },
            }
        },
    };

    public static TourDefinition? FindById(string id)
    {
        foreach (var t in All)
            if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
                return t;
        return null;
    }

    public static string? TourIdForNav(string navTag) => navTag switch
    {
        "Home" => "Home",
        "ForgeViewer" => "ForgeViewer",
        "HeroViewer" => "HeroViewer",
        "ItemDupe" => "ItemDupe",
        "Templates" => "Templates",
        "TemplateCreator" => "TemplateCreator",
        "ItemSearch" or "HeroSearch" or "MiscSearch" => "AdvancedSearch",
        _ => null,
    };
}
