using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Modinator.Views;

// Templates section with two primary tabs:
//   - Template Library: saved items drawn as Forge-style cards (offline).
//     DUPLICATE hands the selected template to Item Dupe; ADD TEMPLATE jumps
//     straight to the Template Creator tab.
//   - Template Creator: embedded picker with Forge, Players & Floor (Hero-
//     Viewer player cards + floor drops), and Import (drag-and-drop + file
//     picker for shared .json templates / packs).
public partial class TemplatesView : UserControl, ITourDemoHost
{
    private const int FloorRediscoverEveryTicks = 4;

    private readonly Button _use, _edit, _export, _delete, _more;
    private bool _adding;
    private bool _creatorMode;
    private int _templateCount;

    // Template Creator state (lazy-loaded on first visit to each sub-tab)
    private bool _creatorForgeLoaded, _creatorForgeBusy;
    private bool _creatorSessionStarted, _creatorSessionBusy, _creatorSessionPending;
    private List<MultiplayerItem> _floorKnown = new();
    private string _sessionKeys = "";
    private int _sessionTicks;
    private CancellationTokenSource _creatorCancel = new();
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public TemplatesView()
    {
        InitializeComponent();

        // ── Template Library ─────────────────────────────────────
        Browser.Configure("TEMPLATES", "\uE8F1", "Search templates by name, item, or description...",
            "Click to select  ·  double-click to edit  ·  drop .json files to import",
            "No templates yet. Open Template Creator in the sidebar to save one, or drop a .json file here.");
        Browser.AddNewestSort(select: false);

        _use = AddAction("DUPLICATE", "\uE8C8", "Open Item Dupe with this template as the source.", Use);
        _use.Name = "BtnTplDuplicate";
        _use.Style = (Style)FindResource("AccentButton");
        _edit = AddAction("EDIT", "\uE70F", "Change the template's name, stats, colors or text.", () => Edit(duplicate: false));
        _edit.Name = "BtnTplEdit";
        _export = AddAction("EXPORT", "\uEDE1", "Export this template as a shareable .json file.", ExportSelected);
        _export.Name = "BtnTplExport";
        _export.Visibility = Visibility.Collapsed;
        _delete = AddAction("DELETE", "\uE74D", "Remove this template from the library.", Delete);
        _delete.Name = "BtnTplDelete";
        _delete.Style = (Style)FindResource("DangerButton");
        _more = AddAction("MORE", null, "More template actions.", () => { });
        _more.Name = "BtnTplMore";
        _more.Content = DropMenu.ButtonContent("MORE");
        var menu = new DropMenu(_more);
        var clone = menu.Add("\uE8C8", "Clone template", () => Edit(duplicate: true));
        var exportOne = menu.Add("\uEDE1", "Export template…", ExportSelected);
        var exportAll = menu.Add("\uE74E", "Export all templates…", ExportAll);
        menu.Add("\uE896", "Import templates…", ImportDialog);
        menu.Add("\uE838", "Show file location", ShowFileLocation);
        menu.Opening += () =>
        {
            bool hasSel = SelectedTemplate != null;
            DropMenu.SetEnabled(clone, hasSel);
            DropMenu.SetEnabled(exportOne, hasSel);
            DropMenu.SetEnabled(exportAll, _templateCount > 0);
        };

        Browser.SelectionChanged += UpdateButtons;
        Browser.Activated += _ => Edit(duplicate: false);

        // ── Template Creator browsers ────────────────────────────
        CreatorForgeBrowser.Configure("YOUR ITEMS", "\uE71C", "Search items by name, description, or level...",
            "Click to select  ·  double-click to add as template",
            "No items found in your item box or on your heroes.");
        CreatorSessionBrowser.Configure("PLAYERS & FLOOR", "\uE716", "Search items, players or heroes...",
            "Click to select  ·  double-click to add as template  ·  new drops appear within a few seconds",
            "No player gear or floor items found. Join a game, then press REFRESH.");

        AddRefresh(CreatorForgeBrowser, "Read your item box and hero gear again.", () => LoadCreatorForge());
        AddRefresh(CreatorSessionBrowser, "Rescan players' gear and floor items now.", () => RefreshCreatorSession(discover: true));

        foreach (var b in new[] { CreatorForgeBrowser, CreatorSessionBrowser })
        {
            b.SelectionChanged += UpdateCreatorAddButton;
            b.Activated += _ => CaptureSelectedCreatorItem();
        }

        _sessionTimer.Tick += (_, _) =>
        {
            if (!IsVisible || CreatorPanel.Visibility != Visibility.Visible ||
                CreatorSessionBrowser.Visibility != Visibility.Visible)
            {
                _sessionTimer.Stop();
                return;
            }
            _sessionTicks++;
            RefreshCreatorSession(discover: _sessionTicks % FloorRediscoverEveryTicks == 0, quiet: true);
        };

        // The view instance is cached by MainWindow; reload on every visit so
        // a template just added from the Forge Viewer is already here.
        Loaded += (_, _) =>
        {
            ApplyMode();
        };
        Unloaded += (_, _) =>
        {
            _sessionTimer.Stop();
            _creatorCancel.Cancel();
            _creatorCancel = new CancellationTokenSource();
        };
        UpdateButtons();
    }

    // ── Sidebar mode switching (Template Library vs Template Creator) ──

    internal void SetMode(bool creator)
    {
        _creatorMode = creator;
        ApplyMode();
    }

    private void ApplyMode()
    {
        Browser.Visibility = _creatorMode ? Visibility.Collapsed : Visibility.Visible;
        CreatorPanel.Visibility = _creatorMode ? Visibility.Visible : Visibility.Collapsed;
        if (!_creatorMode)
        {
            _sessionTimer.Stop();
            Reload();
        }
        else if (IsLoaded)
        {
            UpdateCreatorView();
        }
    }

    private void ReturnToLibrary(Guid? select = null)
    {
        if (Window.GetWindow(this) is MainWindow main)
            main.NavigateToView("Templates");
        else
            SetMode(false);
        Reload(select);
    }

    private void CreatorTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateCreatorView();
    }

    private ItemBrowser? ActiveCreatorBrowser
        => TabCreatorForge.IsChecked == true ? CreatorForgeBrowser
         : TabCreatorSession.IsChecked == true ? CreatorSessionBrowser
         : null;

    private void UpdateCreatorView()
    {
        if (CreatorPanel.Visibility != Visibility.Visible)
        {
            _sessionTimer.Stop();
            return;
        }

        bool isForge   = TabCreatorForge.IsChecked == true;
        bool isSession = TabCreatorSession.IsChecked == true;
        bool isImport  = TabCreatorImport.IsChecked == true;

        CreatorForgeBrowser.Visibility   = isForge   ? Visibility.Visible : Visibility.Collapsed;
        CreatorSessionBrowser.Visibility = isSession ? Visibility.Visible : Visibility.Collapsed;
        CreatorImportPanel.Visibility    = isImport  ? Visibility.Visible : Visibility.Collapsed;
        CreatorActionBar.Visibility      = isImport  ? Visibility.Collapsed : Visibility.Visible;

        if (isForge && !_creatorForgeLoaded)
        {
            LoadCreatorForge();
        }
        if (isSession)
        {
            if (!_creatorSessionStarted)
            {
                _creatorSessionStarted = true;
                RefreshCreatorSession(discover: true);
            }
            _sessionTimer.Start();
        }
        else
        {
            _sessionTimer.Stop();
        }

        UpdateCreatorAddButton();
    }

    private void UpdateCreatorAddButton()
    {
        var active = ActiveCreatorBrowser;
        BtnCreatorAdd.IsEnabled = !_adding && active?.Selected != null;
    }

    // ── Interactive walkthrough demo (non-destructive) ───────────────

    private bool _demoLibraryActive;
    private bool _demoCreatorActive;

    public void OnTourStep(string tourId, int stepIndex)
    {
        if (tourId == "Templates")
        {
            if (_templateCount == 0 && !_demoLibraryActive)
            {
                _demoLibraryActive = true;
                var demo1 = MakeDemoCard("demo-tpl-1", "Obsidian Gladius (Demo)", EquipmentType.Weapon, 22, 250, 250, 420, 580, 490, 18500, "Demo template");
                var demo2 = MakeDemoCard("demo-tpl-2", "Crystal Guardian (Demo)", EquipmentType.Familiar, 20, 180, 180, 310, 220, 540, 0, "Demo template");
                Browser.SetItems(new[] { demo1, demo2 }, "Demo items shown for walkthrough");
                Browser.Select(demo1.Key);
            }
            else if (Browser.Selected == null)
            {
                // Make sure action buttons light up during the tour
                _use.IsEnabled = _edit.IsEnabled = _delete.IsEnabled = true;
                _export.Visibility = Visibility.Visible;
            }
            return;
        }

        if (tourId == "TemplateCreator")
        {
            if (TabCreatorSession.IsChecked != true)
                TabCreatorSession.IsChecked = true;

            if (stepIndex >= 4 && !_demoCreatorActive && !CreatorSessionBrowser.HasItems)
            {
                _demoCreatorActive = true;
                var swordCard = MakeDemoCard("demo-cr-sword", "Obsidian Gladius (Demo)", EquipmentType.Weapon, 22, 250, 250, 420, 580, 490, 18500, "Players");
                var staffCard = MakeDemoCard("demo-cr-floor", "Mythical Staff (Demo)", EquipmentType.Weapon, 18, 120, 160, 190, 340, 280, 6400, "Floor");
                var demoPlayer = new HeroCardData
                {
                    PlayerName = "Demo Player",
                    HeroName = "Sir Reginald",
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
                        new HeroEquippedSlot { Name = swordCard.Name, User = swordCard.User, CardData = swordCard, Held = true },
                    }
                };
                CreatorSessionBrowser.SetItems(new[] { swordCard, staffCard }, "Demo session shown for walkthrough", players: new[] { demoPlayer });
                CreatorSessionBrowser.Select(swordCard.Key);
            }

            if (stepIndex >= 5)
                BtnCreatorAdd.IsEnabled = true;
        }
    }

    public void OnTourEnd(string tourId)
    {
        if (_demoLibraryActive)
        {
            _demoLibraryActive = false;
            Reload();
        }
        else if (tourId == "Templates")
        {
            UpdateButtons();
        }

        if (_demoCreatorActive)
        {
            _demoCreatorActive = false;
            _creatorSessionStarted = false;
            CreatorSessionBrowser.SetItems(Array.Empty<ItemCardData>());
            UpdateCreatorAddButton();
        }
    }

    private static ItemCardData MakeDemoCard(
        string key, string name, EquipmentType type, int quality, int lvl, int maxLvl,
        int heroHp, int heroDmg, int towerDmg, int wpnDmg, string source)
    {
        return new ItemCardData
        {
            Key = key,
            Name = name,
            BaseName = name,
            Source = source,
            ForgerName = "Demo",
            Footer = "Sample item — not saved",
            Payload = new ItemTemplate { Name = name, ItemName = name },
            User = new ItemUser
            {
                EquipmentType = type,
                Quality2 = (Quality2)quality,
                Level = lvl,
                MaxLevel = maxLvl,
                HeroHealth = heroHp,
                HeroDamage = heroDmg,
                TowerDamage = towerDmg,
                Damage = wpnDmg,
            }
        };
    }

    private void AddRefresh(ItemBrowser browser, string toolTip, Action refresh)
    {
        var button = new Button
        {
            Content = "REFRESH",
            Tag = "\uE72C",
            ContentTemplate = (DataTemplate)FindResource("IconButtonContent"),
            Padding = new Thickness(14, 7, 14, 7),
            Height = 32,
            ToolTip = toolTip
        };
        button.Click += (_, _) => refresh();
        browser.Actions.Children.Add(button);
    }

    // ── Template Library actions ─────────────────────────────────

    // glyph null: text only.
    private Button AddAction(string text, string? glyph, string toolTip, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(14, 7, 14, 7),
            Height = 32,
            Margin = new Thickness(Browser.Actions.Children.Count == 0 ? 0 : 8, 0, 0, 0),
            ToolTip = toolTip
        };
        if (glyph != null)
        {
            button.Tag = glyph;
            button.ContentTemplate = (DataTemplate)FindResource("IconButtonContent");
        }
        button.Click += (_, _) => onClick();
        Browser.Actions.Children.Add(button);
        return button;
    }

    private ItemTemplate? SelectedTemplate => Browser.Selected?.Payload as ItemTemplate;

    private void UpdateButtons()
    {
        bool hasSel = SelectedTemplate != null;
        _use.IsEnabled = _edit.IsEnabled = _delete.IsEnabled = hasSel;
        _export.Visibility = hasSel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reload(Guid? select = null)
    {
        try
        {
            var entries = ItemTemplateLibrary.Load(out int unreadable);
            var cards = new List<ItemCardData>(entries.Count);
            foreach (var entry in entries)
            {
                try { cards.Add(ItemCard.FromTemplate(entry)); }
                catch { unreadable++; }
            }
            _templateCount = cards.Count;
            Browser.SetItems(cards, unreadable > 0 ? unreadable + " unreadable files skipped" : "", keepView: true);
            if (select is Guid id) Browser.Select(id.ToString("N"));
        }
        catch (Exception ex)
        {
            _templateCount = 0;
            Browser.SetItems(Array.Empty<ItemCardData>());
            Browser.SetMessage("Library unavailable: " + ex.Message);
        }
    }

    private void Use()
    {
        if (SelectedTemplate is ItemTemplate entry && Window.GetWindow(this) is MainWindow main)
            main.UseTemplateInDupe(entry);
    }

    // Opens the template editor on a draft; a save switches back to the
    // Library tab (if we came from Template Creator), reloads, and selects it.
    private void OpenEditor(ItemTemplate draft, bool isNew)
    {
        var editor = new ItemTemplateEditDialog(draft, isNew) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() == true && editor.Saved is ItemTemplate saved)
        {
            ReturnToLibrary(saved.Id);
            Browser.SetMessage("Saved “" + saved.Name + "”.");
        }
    }

    private static ItemTemplate CopyOf(ItemTemplate entry)
    {
        var draft = entry.Copy(newIdentity: true);
        draft.Name = (entry.Name.Length > 113 ? entry.Name[..113] : entry.Name) + " (copy)";
        return draft;
    }

    private void Edit(bool duplicate)
    {
        if (SelectedTemplate is not ItemTemplate entry) return;
        try { OpenEditor(duplicate ? CopyOf(entry) : entry.Copy(), isNew: duplicate); }
        catch (Exception ex) { Browser.SetMessage("Template could not be opened: " + ex.Message); }
    }

    // ── Template Creator: Forge & Players/Floor scanning ─────────

    private async void LoadCreatorForge()
    {
        if (_creatorForgeBusy || Window.GetWindow(this) is not MainWindow main) return;
        _creatorForgeBusy = true;
        _creatorForgeLoaded = true;
        if (!Base.OpenProcess(notify: false))
        {
            CreatorForgeBrowser.SetItems(Array.Empty<ItemCardData>());
            CreatorForgeBrowser.SetMessage("Start Dungeon Defenders first, then press REFRESH.");
            _creatorForgeBusy = false;
            return;
        }
        CreatorForgeBrowser.SetMessage("Reading your items…");
        try
        {
            var progress = new Progress<int>(n =>
            {
                if (_creatorForgeBusy && IsLoaded) CreatorForgeBrowser.SetMessage($"Reading your items… {n:N0}");
            });
            var scan = await Task.Run(() => ForgeViewerView.ScanForPicker(main, progress));
            if (!IsLoaded) return;
            CreatorForgeBrowser.SetItems(scan.items, scan.failed > 0 ? scan.failed + " unreadable (refresh)" : "", keepView: true);
        }
        catch (Exception ex)
        {
            if (!IsLoaded) return;
            CreatorForgeBrowser.SetItems(Array.Empty<ItemCardData>());
            CreatorForgeBrowser.SetMessage("Items not reachable — " + ex.Message);
        }
        finally
        {
            _creatorForgeBusy = false;
            UpdateCreatorAddButton();
        }
    }

    private async void RefreshCreatorSession(bool discover, bool quiet = false)
    {
        if (!IsLoaded || Window.GetWindow(this) is not MainWindow main) return;
        if (_creatorSessionBusy)
        {
            if (discover && !quiet) _creatorSessionPending = true;
            return;
        }
        if (!Base.OpenProcess(notify: false))
        {
            if (!quiet)
            {
                CreatorSessionBrowser.SetItems(Array.Empty<ItemCardData>());
                CreatorSessionBrowser.SetMessage("Start Dungeon Defenders and join a game, then press REFRESH.");
            }
            return;
        }

        _creatorSessionBusy = true;
        var known = discover ? null : _floorKnown.ToList();
        var cancel = _creatorCancel.Token;
        bool loud = discover && !quiet;
        if (loud)
        {
            CreatorSessionBrowser.SetMessage("Finding player gear and floor items…");
            CreatorSessionBrowser.SetProgress(0);
        }
        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (!loud || !_creatorSessionBusy || !IsLoaded) return;
                CreatorSessionBrowser.SetMessage(p.Message);
                CreatorSessionBrowser.SetProgress(p.Fraction);
            });
            var read = await Task.Run(() => main.ReadForDupe(
                world => ItemPickerDialog.ReadSession(world, known, progress, cancel), discoverWorld: loud));
            if (!IsLoaded) return;
            _floorKnown = read.Floor;
            string keys = string.Join("|", read.Cards.Select(c => c.Key).OrderBy(k => k, StringComparer.Ordinal));
            if (loud || keys != _sessionKeys)
            {
                _sessionKeys = keys;
                CreatorSessionBrowser.SetItems(read.Cards, read.Note, keepView: true, players: read.Players);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                _floorKnown = new();
                _sessionKeys = "";
                CreatorSessionBrowser.SetItems(Array.Empty<ItemCardData>(), keepView: true);
                CreatorSessionBrowser.SetMessage("Items unavailable: " + ex.Message);
            }
        }
        finally
        {
            _creatorSessionBusy = false;
            if (IsLoaded)
            {
                if (loud) CreatorSessionBrowser.SetProgress(null);
                if (_creatorSessionPending) { _creatorSessionPending = false; RefreshCreatorSession(discover: true); }
                UpdateCreatorAddButton();
            }
        }
    }

    private void BtnCreatorAdd_Click(object sender, RoutedEventArgs e) => CaptureSelectedCreatorItem();

    private async void CaptureSelectedCreatorItem()
    {
        if (_adding || Window.GetWindow(this) is not MainWindow main) return;
        var active = ActiveCreatorBrowser;
        if (active?.Selected is not ItemCardData picked) return;

        if (!Base.OpenProcess())
        {
            active.SetMessage("Start the game first — adding a template reads an item from it.");
            return;
        }

        _adding = true;
        UpdateCreatorAddButton();
        try
        {
            var remote = picked.Payload as MultiplayerItem;
            long address = remote?.Address ?? picked.Address;
            if (address == 0) throw new InvalidOperationException("No item was picked.");

            active.SetWorking("Reading the item for the template library…");
            ItemIdentity identity = remote?.Identity ?? (Base.Instance.TargetIs64Bit
                ? ItemIdentity.Of(DupeMemory.ReadItem64(address))
                : ItemIdentity.Of(DupeMemory.ReadItem(unchecked((int)address))));
            DupeSession session = remote?.Session ?? DupeSession.Current;
            var draft = await Task.Run(() => main.ReadForDupe(world =>
                ItemTemplateCapture.Capture(address, identity, session, CancellationToken.None,
                    remote != null ? () => MultiplayerEquipment.Verify(remote, world) : null),
                discoverWorld: remote != null));
            active.SetProgress(null);
            OpenEditor(draft, isNew: true);
        }
        catch (Exception ex)
        {
            active.SetProgress(null);
            active.SetMessage("Template not saved: " + ex.Message);
            Base.LogEvent("Add template failed: " + ex.Message);
            Base.RaiseMessage("That item could not be saved as a template.\n\n" + ex.Message, "Add template");
        }
        finally
        {
            active.SetProgress(null);
            _adding = false;
            UpdateCreatorAddButton();
        }
    }

    private void Delete()
    {
        if (SelectedTemplate is not ItemTemplate entry) return;
        if (MessageBox.Show(Application.Current.MainWindow, $"Delete template “{entry.Name}”?", "Delete template",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { ItemTemplateLibrary.Delete(entry); Reload(); Toast.Show("“" + entry.Name + "” was removed from your templates.", ToastKind.Info, "Template deleted"); }
        catch (Exception ex) { Browser.SetMessage("Template was not deleted: " + ex.Message); }
    }

    // Explorer with the selected template's file highlighted, or just the
    // library folder when nothing is selected.
    private void ShowFileLocation()
    {
        try
        {
            Directory.CreateDirectory(ItemTemplateLibrary.Folder);
            string? file = SelectedTemplate is ItemTemplate entry
                ? Path.Combine(ItemTemplateLibrary.Folder, entry.Id.ToString("N") + ".json") : null;
            string arguments = file != null && File.Exists(file)
                ? "/select,\"" + file + "\""
                : "\"" + ItemTemplateLibrary.Folder + "\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
        }
        catch (Exception ex) { Browser.SetMessage("Could not open the folder: " + ex.Message); }
    }

    // ── Export / Import (single file, pack, and drag-and-drop) ───

    private void ExportSelected()
    {
        if (SelectedTemplate is not ItemTemplate entry) return;
        var dlg = new SaveFileDialog
        {
            Title = "Export item template",
            Filter = "Item Template (*.json)|*.json",
            DefaultExt = ".json",
            FileName = ItemTemplateLibrary.SafeFileName(entry.Name) + ".json"
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            ItemTemplateLibrary.ExportSingle(entry, dlg.FileName);
            Toast.Show($"Exported “{entry.Name}” to {Path.GetFileName(dlg.FileName)}.", ToastKind.Success, "Template exported");
        }
        catch (Exception ex)
        {
            Toast.Show("Export failed: " + ex.Message, ToastKind.Error, "Export template");
        }
    }

    private void ExportAll()
    {
        var entries = ItemTemplateLibrary.Load(out _);
        if (entries.Count == 0)
        {
            Toast.Show("There are no templates to export.", ToastKind.Info, "Export templates");
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "Export all item templates",
            Filter = "Item Template Pack (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"GrandeuReforged-Templates-{DateTime.Now:yyyy-MM-dd}.json"
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            ItemTemplateLibrary.ExportPack(entries, dlg.FileName);
            string noun = entries.Count == 1 ? "template" : "templates";
            Toast.Show($"Exported {entries.Count} {noun} to {Path.GetFileName(dlg.FileName)}.", ToastKind.Success, "Templates exported");
        }
        catch (Exception ex)
        {
            Toast.Show("Export failed: " + ex.Message, ToastKind.Error, "Export templates");
        }
    }

    private void BtnSelectImportFiles_Click(object sender, RoutedEventArgs e) => ImportDialog();

    private void ImportDialog()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import item templates",
            Filter = "Item Templates (*.json)|*.json",
            Multiselect = true
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || dlg.FileNames.Length == 0) return;
        ImportFiles(dlg.FileNames);
    }

    private void ImportFiles(IEnumerable<string> paths)
    {
        var valid = new List<ItemTemplate>();
        var errors = new List<string>();
        foreach (string path in paths)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{Path.GetFileName(path)}: not a .json file");
                continue;
            }
            try
            {
                valid.AddRange(ItemTemplateLibrary.ParseImportFile(path));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        if (valid.Count == 0)
        {
            string reason = errors.Count > 0 ? errors[0] : "No valid templates found.";
            LblImportStatus.Text = "Import failed: " + reason;
            LblImportStatus.Visibility = Visibility.Visible;
            Toast.Show(reason, ToastKind.Error, "Import failed");
            return;
        }

        try
        {
            var saved = ItemTemplateLibrary.ImportIntoLibrary(valid);
            ReturnToLibrary(saved[0].Id);
            string noun = saved.Count == 1 ? "template" : "templates";
            if (errors.Count == 0)
            {
                LblImportStatus.Text = $"Imported {saved.Count} {noun}.";
                LblImportStatus.Visibility = Visibility.Visible;
                Toast.Show($"Imported {saved.Count} {noun}.", ToastKind.Success, "Templates imported");
            }
            else
            {
                LblImportStatus.Text = $"Imported {saved.Count} {noun}; skipped {errors.Count} ({errors[0]}).";
                LblImportStatus.Visibility = Visibility.Visible;
                Toast.Show($"Imported {saved.Count} {noun}; skipped {errors.Count} ({errors[0]}).",
                    ToastKind.Info, "Import partial");
            }
        }
        catch (Exception ex)
        {
            LblImportStatus.Text = "Import failed: " + ex.Message;
            LblImportStatus.Visibility = Visibility.Visible;
            Toast.Show("Import failed: " + ex.Message, ToastKind.Error, "Import failed");
        }
    }

    private static bool HasJsonDrop(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return false;
        return files.Any(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        bool ok = HasJsonDrop(e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasJsonDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            ImportFiles(files);
        e.Handled = true;
    }
}
