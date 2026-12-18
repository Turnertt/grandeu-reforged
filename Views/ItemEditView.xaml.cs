using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using static Modinator.Views.EditHelpers;

namespace Modinator.Views;

public partial class ItemEditView : UserControl
{
    private long Address;
    private string ItemDisplayName;
    private ItemNative _lastNative;
    private ItemNative64 _lastNative64;
    // Colour values the boxes were seeded with on the last Refresh, so UPDATE
    // can tell an untouched colour from an edited one.
    private (int R, int G, int B) _seedC1, _seedC2;
    // Identity of the item as of the last Refresh. Every write re-reads the
    // address and refuses if a different item (or freed/reused memory) is
    // there now — see ItemIdentity. REFRESH re-captures, so a user who has
    // seen the new contents can edit them knowingly.
    private ItemIdentity _openedIdentity;
    private bool _hasIdentity;
    private DupeSession _templateSourceSession;
    private CancellationTokenSource? _templateCapture;
    private ItemIconSpec? _baseIconSpec;
    private int _iconVersion;

    // Re-read the item and confirm it is still the one this screen loaded.
    // Returns false (and explains in the status pill) when it is not.
    private bool VerifyStillSameItem(out ItemNative live)
    {
        live = default;
        if (!LayoutRegistry.ItemBlockOk(out string why)) { StatusText.Text = "Not written — " + why; return false; }
        int size = Marshal.SizeOf(typeof(ItemNative));
        live = Base.Push<ItemNative>(Base.Instance.ReadMemory(Address, size));
        if (!_hasIdentity || _openedIdentity.Matches(live)) return true;
        StatusText.Text = "Not written — " + ItemIdentity.ChangedMessage;
        return false;
    }

    private bool VerifyStillSameItem64(out ItemNative64 live)
    {
        live = default;
        if (!LayoutRegistry.ItemBlockOk(out string why)) { StatusText.Text = "Not written — " + why; return false; }
        int size = Marshal.SizeOf(typeof(ItemNative64));
        live = Base.Push<ItemNative64>(Base.Instance.ReadMemory(Address, size));
        if (!_hasIdentity || _openedIdentity.Matches(live)) return true;
        StatusText.Text = "Not written — " + ItemIdentity.ChangedMessage;
        return false;
    }

    public ItemEditView(long address, string name)
    {
        InitializeComponent();
        _ = System.Threading.Tasks.Task.Run(LayoutRegistry.Ensure);
        BtnMore.Content = DropMenu.ButtonContent("MORE");
        var more = new DropMenu(BtnMore);
        more.Add("\uE8F1", "Add to templates", () => BtnAddTemplate_Click(this, new RoutedEventArgs()));
        var unmark = more.Add("\uE75C", "Remove watermark", RemoveWatermark);
        more.Add("\uE74D", "Delete item", () => BtnDelete_Click(this, new RoutedEventArgs()), danger: true);
        more.Opening += () => unmark.Visibility = Watermark.Enabled ? Visibility.Collapsed : Visibility.Visible;
        Address = address;
        string resolved = Base.Instance.TargetIs64Bit
            ? ItemNames.DisplayName64(address - DDLayout.X64.ItemNativeOffset)
            : DupeMemory.ItemNameOrEmpty(unchecked((int)address));
        if (resolved.Length == 0) resolved = Watermark.StripColorTags(name);
        ItemDisplayName = string.IsNullOrWhiteSpace(resolved) ? "Item" : resolved;
        StatusText.Text = Base.Truncate(ItemDisplayName);
        Loaded += OnLoaded;
        Unloaded += (_, _) => _templateCapture?.Cancel();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Populate enum combos
        CboEquipmentType.Items.Clear();
        foreach (var val in Enum.GetValues(typeof(EquipmentType)))
            CboEquipmentType.Items.Add(val);

        CboQuality2.Items.Clear();
        foreach (Quality2 val in Enum.GetValues(typeof(Quality2)))
            CboQuality2.Items.Add(new Quality2Choice(val));

        CboQuality3.Items.Clear();
        foreach (var val in Enum.GetValues(typeof(Quality3)))
            CboQuality3.Items.Add(val);

        TxtMemoryAddress.Text = Base.AddressToString(Address);

        Refresh();
    }

    private void Refresh()
    {
        try
        {
            bool is64 = Base.Instance.TargetIs64Bit;
            ItemUser user;
            if (is64)
            {
                int size = Marshal.SizeOf(typeof(ItemNative64));
                byte[] data = Base.Instance.ReadMemory(Address, size);
                _lastNative64 = Base.Push<ItemNative64>(data);
                _openedIdentity = ItemIdentity.Of(_lastNative64);
                user = Base.ItemToUser(_lastNative64);
            }
            else
            {
                int size = Marshal.SizeOf(typeof(ItemNative));
                byte[] data = Base.Instance.ReadMemory(Address, size);
                _lastNative = Base.Push<ItemNative>(data);
                _openedIdentity = ItemIdentity.Of(_lastNative);
                user = Base.ItemToUser(_lastNative);
            }
            _hasIdentity = true;
            _templateSourceSession = DupeSession.Current;

            string itemName = Base.ReadItemString(Address, "EquipmentName");
            string description = Base.ReadItemString(Address, "Description");
            string forgerName = Base.ReadItemString(Address, "ForgerName");
            _storedForgerName = forgerName ?? "";

            // Numeric / string fields: show current value as grey hint, leave
            // textbox empty. On save, empty = keep as-is, so the user can type
            // without clearing. Color R/G/B and combo boxes stay populated.

            // Hero Stats
            SetHint(TxtHeroHealth, user.HeroHealth.ToString());
            SetHint(TxtHeroSpeed, user.HeroSpeed.ToString());
            SetHint(TxtHeroDamage, user.HeroDamage.ToString());
            SetHint(TxtHeroCasting, user.HeroCasting.ToString());
            SetHint(TxtHeroSkill1, user.HeroSkill1.ToString());
            SetHint(TxtHeroSkill2, user.HeroSkill2.ToString());

            // Tower Stats
            SetHint(TxtTowerHealth, user.TowerHealth.ToString());
            SetHint(TxtTowerSpeed, user.TowerSpeed.ToString());
            SetHint(TxtTowerDamage, user.TowerDamage.ToString());
            SetHint(TxtTowerRange, user.TowerRange.ToString());

            // Weapon
            SetHint(TxtDamage, user.Damage.ToString());
            SetHint(TxtRangedDamage, user.RangedDamage.ToString());
            SetHint(TxtBlocking, user.Blocking.ToString());
            SetHint(TxtKnockback, user.Knockback.ToString());
            SetHint(TxtChargeSpeed, user.ChargeSpeed.ToString());
            SetHint(TxtShotsPerSecond, user.ShotsPerSecond.ToString());
            SetHint(TxtNumProjectiles, user.NumberOfProjectiles.ToString());
            SetHint(TxtSpeedOfProjectiles, user.SpeedOfProjectiles.ToString());
            SetHint(TxtClipAmmo, user.ClipAmmo.ToString());
            SetHint(TxtReloadSpeed, user.ReloadSpeed.ToString());
            SetHint(TxtDrawScale, user.DrawScale.ToString("G", CultureInfo.InvariantCulture));
            SetHint(TxtSwingSpeed, user.SwingSpeed.ToString("G", CultureInfo.InvariantCulture));

            // Resistance
            SetHint(TxtGeneric, user.Generic?.Value.ToString() ?? "0");
            SetHint(TxtPoison, user.Poison?.Value.ToString() ?? "0");
            SetHint(TxtFire, user.Fire?.Value.ToString() ?? "0");
            SetHint(TxtLightning, user.Lightning?.Value.ToString() ?? "0");

            // Elemental Damage
            SetHint(TxtElementalDamage, user.ElementalDamage?.Value.ToString() ?? "0");
            SetHint(TxtElementalType, is64
                ? _lastNative64.WeaponAdditionalDamage.DamageType.ToString("X")
                : _lastNative.WeaponAdditionalDamage.DamageType.ToString("X"));

            // Quality
            SetHint(TxtQuality1, user.Quality1.ToString());
            foreach (Quality2Choice c in CboQuality2.Items)
                if (c.Value == user.Quality2) { CboQuality2.SelectedItem = c; break; }
            CboQuality3.SelectedItem = user.Quality3;
            SetHint(TxtQualityFlag, user.QualityFlag.ToString());

            // Colors — stay populated so live previews work. An item with
            // no override shows its default (the selected color set entry)
            // instead of black; see ItemColors.Shown. UPDATE only writes a
            // color whose boxes differ from this seed.
            var shown1 = is64 ? ItemColors.Shown(_lastNative64, primary: true)  : ItemColors.Shown(_lastNative, primary: true);
            TxtColor1R.Text = shown1.R.ToString();
            TxtColor1G.Text = shown1.G.ToString();
            TxtColor1B.Text = shown1.B.ToString();
            _seedC1 = (shown1.R, shown1.G, shown1.B);
            var shown2 = is64 ? ItemColors.Shown(_lastNative64, primary: false) : ItemColors.Shown(_lastNative, primary: false);
            TxtColor2R.Text = shown2.R.ToString();
            TxtColor2G.Text = shown2.G.ToString();
            TxtColor2B.Text = shown2.B.ToString();
            _seedC2 = (shown2.R, shown2.G, shown2.B);

            // Live 2D icon preview header
            _baseIconSpec = is64
                ? ItemIconSpec.FromLive64(Address, _lastNative64)
                : ItemIconSpec.FromLive(unchecked((int)Address), _lastNative);
            string displayName = ItemNames.DisplayName64(Address - DDLayout.Current.ItemNativeOffset);
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = is64 ? itemName : DupeMemory.ItemName(unchecked((int)Address));
            TxtPreviewName.Text = Watermark.StripColorTags(string.IsNullOrWhiteSpace(displayName) ? (itemName ?? "") : displayName);
            TxtPreviewMeta.Text = $"{ForgeViewerView.TypeLabel(user.EquipmentType)}  ·  {QualityDisplay.Name(user.Quality2)}  ·  Lv {user.Level:N0} / {user.MaxLevel:N0}";
            var tCol = ForgeViewerView.GetTypeColor(user.EquipmentType);
            LiveIconSlot.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(70, tCol.R, tCol.G, tCol.B));
            ItemPreviewBar.Visibility = Visibility.Visible;
            UpdateLiveIconPreview();

            // Bind per-item custom weapon stat icons (e.g. Holy Scythe) & real elemental icon
            string? archPath = _baseIconSpec?.ArchetypePath;
            Behaviors.GameIcon.BindArchetypeStatImage(ImgDamage,             archPath, 1,  "weapon_damage");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgRangedDamage,       archPath, 0,  "weapon_ranged");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgBlocking,           archPath, 8,  "weapon_blocking");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgKnockback,          archPath, 6,  "weapon_knockback");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgChargeSpeed,        archPath, 7,  "weapon_chargespeed");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgShotsPerSecond,     archPath, 3,  "weapon_shotspersec");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgNumProjectiles,     archPath, 9,  "weapon_projectiles");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgSpeedOfProjectiles, archPath, 10, "weapon_projspeed");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgClipAmmo,           archPath, 4,  "weapon_clipammo");
            Behaviors.GameIcon.BindArchetypeStatImage(ImgReloadSpeed,        archPath, 5,  "weapon_reload");
            Behaviors.GameIcon.BindImage(ImgElementalDamage, _baseIconSpec?.ElementalIconKey ?? "resist_generic");

            // Identity
            SetHint(TxtItemName, itemName ?? "");
            // Hint only — colour runs stripped so the watermark doesn't show
            // as tag soup. Leaving the box blank still writes the raw text
            // (BtnUpdate_Click re-reads it), so nothing is lost.
            // Stored line breaks surface as a literal \n so they can be seen and
            // re-typed in a single-line box; the write path turns them back.
            SetHint(TxtDescription, Watermark.StripColorTags(description).Replace("\n", "\\n"));
            // Stripped for the same reason as Description: a coloured forger
            // name would otherwise show as raw tags. Leaving the box blank
            // still preserves the stored text verbatim.
            SetHint(TxtForgerName, ColorMarkup.Strip(forgerName));
            UpdateForgerWarning();
            CboEquipmentType.SelectedItem = user.EquipmentType;
            SetHint(TxtEquipmentTemplate, user.EquipmentTemplate ?? "");

            // Weapon class (EWeaponType) — read-only. Lives outside the
            // marshaled ItemNative (DupeMemory.WeaponTypeItemOffset, by name);
            // only meaningful for weapons. Empty catch per the memory-read
            // convention — a failed read just shows the dash.
            if (user.EquipmentType == EquipmentType.Weapon)
            {
                string cls = "—";
                try
                {
                    int wtOff = Base.Instance.TargetIs64Bit
                        ? (DDLayout.X64.EquipWeaponType - DDLayout.X64.ItemNativeOffset)
                        : DupeMemory.WeaponTypeItemOffset(unchecked((int)Address));
                    byte[]? wb = Base.Instance.ReadMemory(Address + wtOff, 1);
                    if (wb != null && wb.Length > 0) cls = WeaponClass.Name(wb[0]);
                }
                catch { }
                TxtWeaponClass.Text = cls;
            }
            else
            {
                TxtWeaponClass.Text = "—";
            }

            // Economy
            SetHint(TxtMaxValue, user.MaximumValue.ToString());
            SetHint(TxtMinValue, user.MinimumValue.ToString());
            SetHint(TxtRating, user.Rating.ToString("G", CultureInfo.InvariantCulture));
            SetHint(TxtRatingPercent, user.RatingPercent.ToString("G", CultureInfo.InvariantCulture));

            // Level
            SetHint(TxtLevel, user.Level.ToString());
            SetHint(TxtMaxLevel, user.MaxLevel.ToString());
            SetHint(TxtStoredMana, user.StoredMana.ToString());
            SetHint(TxtLevelRequirement, user.LevelRequirement.ToString());
            SetHint(TxtID1, user.ID1.ToString());
            SetHint(TxtID2, user.ID2.ToString());

            // Keep the item's name visible — the user should always see
            // WHICH item this screen is editing.
            StatusText.Text = $"{Base.Truncate(ItemDisplayName)} — refreshed";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Read error: " + ex.Message;
        }
    }

    // Try in-place write; fall back to a fresh allocation if the string is
    // longer than the existing buffer. WriteUniInPlace silently bails when
    // the buffer is too small, so without this the UI appears to succeed
    // but memory never changes.
    // ── Colour editor + forger-name warning ─────────────────────────

    // The item's stored forger name, so the warning can reflect "this item is
    // already unsellable" and not just "you are typing one right now".
    private string _storedForgerName = "";

    // Stages the description without its watermark into the box, like the
    // color editor does: UPDATE stays the single write path (identity
    // check, backup), and Refresh / Back still cancels it.
    private void RemoveWatermark()
    {
        string current = ColorMarkup.NormalizeNewlines(TxtDescription.Text);
        if (current.Length == 0)
        {
            try { current = Base.ReadItemString(Address, "Description") ?? ""; }
            catch { current = ""; }
        }
        if (!Watermark.IsMarked(current))
        {
            StatusText.Text = "This item's description has no watermark.";
            return;
        }
        TxtDescription.Text = Watermark.Remove(current).Replace("\n", "\\n");
        StatusText.Text = "Watermark removed — press UPDATE to write it to the item.";
    }

    private void BtnColorDescription_Click(object sender, RoutedEventArgs e)
        => OpenColorEditor(TxtDescription, "Description", "Description", isForgerName: false);

    private void BtnColorForger_Click(object sender, RoutedEventArgs e)
        => OpenColorEditor(TxtForgerName, "ForgerName", "Forger Name", isForgerName: true);

    private void OpenColorEditor(TextBox box, string field, string title, bool isForgerName)
    {
        string current = box.Text ?? "";
        if (current.Length == 0)
        {
            // An empty box means "keep what's stored" (see StrOr in the update
            // path), so the editor has to start from the item's real text —
            // tags and all — rather than from blank.
            try { current = Base.ReadItemString(Address, field) ?? ""; }
            catch { current = ""; }
        }

        var dlg = new ColorTextDialog(current, title, isForgerName)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;

        // Stage into the textbox rather than writing to memory here: UPDATE
        // stays the single write path, so nothing lands on the item behind
        // the user's back and CANCEL on the editor really cancels.
        // Stage line breaks as the literal escape the hint uses, so what sits
        // in this single-line box is visible and re-typeable; the write path
        // (NormalizeNewlines) turns them back into real newlines.
        box.Text = dlg.ResultMarkup.Replace("\n", "\\n");
        StatusText.Text = "Colors staged — press UPDATE to write them to the item.";
    }

    private void TxtForgerName_TextChanged(object sender, TextChangedEventArgs e)
        => UpdateForgerWarning();

    private void UpdateForgerWarning()
    {
        // Can fire from InitializeComponent before the label exists.
        if (LblForgerWarn == null) return;
        string typed = TxtForgerName.Text ?? "";
        // Empty box keeps the stored name, so that is what decides it.
        bool willHaveForger = typed.Length > 0
            ? !string.IsNullOrWhiteSpace(ColorMarkup.Strip(typed))
            : !string.IsNullOrWhiteSpace(ColorMarkup.Strip(_storedForgerName));
        LblForgerWarn.Visibility = willHaveForger ? Visibility.Visible : Visibility.Collapsed;
    }

    private NativeArray WriteStringWithFallback(NativeArray existing, string data, string fieldName)
    {
        if (existing.MaximumLength >= data.Length + 1)
            return Base.WriteUniInPlace(existing, data);
        return Base.WriteUni(unchecked((int)Address), fieldName, data);
    }

    // 64-bit DD1 uses tbbmalloc.dll: replacing an FString pointer with a VirtualAllocEx
    // page crashes scalable_free when the game drops, resizes, or unloads the item.
    // Always write in-place into the game's existing buffer (truncating if needed), or
    // leave the FString untouched if the item has no allocated buffer for that field.
    private static NativeArray64 WriteStringInPlace64(NativeArray64 existing, string data, bool changed)
    {
        if (!changed && existing.Address < 0x10000L)
            return existing;
        if (existing.Address < 0x10000L || existing.MaximumLength < 2)
            return existing;
        if (data.Length + 1 <= existing.MaximumLength)
            return Base.WriteUniInPlace(existing, data);
        if (!changed)
            return existing;
        return Base.WriteUniInPlace(existing, data[..(existing.MaximumLength - 1)]);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        Refresh();
    }

    private async void BtnAddTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_templateCapture != null || Window.GetWindow(this) is not MainWindow main) return;
        if (!_hasIdentity)
        {
            StatusText.Text = "Refresh the item before saving a template.";
            return;
        }
        if (!Base.OpenProcess()) return;
        var identity = _openedIdentity;
        var session = _templateSourceSession;
        long address = Address;
        using var capture = new CancellationTokenSource();
        _templateCapture = capture;
        SetTemplateCaptureBusy(true);
        StatusText.Text = "Reading item for the template library…";
        try
        {
            var entry = await Task.Run(() => main.ReadForDupe(_ =>
                ItemTemplateCapture.Capture(address, identity, session, capture.Token)));
            capture.Token.ThrowIfCancellationRequested();
            var editor = new ItemTemplateEditDialog(entry, isNew: true) { Owner = main };
            bool saved = editor.ShowDialog() == true;
            StatusText.Text = saved ? "Template saved: " + editor.Saved!.Name : "Template not saved.";
        }
        catch (OperationCanceledException) { StatusText.Text = "Template capture cancelled."; }
        catch (Exception ex) { StatusText.Text = "Template not saved: " + ex.Message; }
        finally
        {
            _templateCapture = null;
            SetTemplateCaptureBusy(false);
        }
    }

    private void SetTemplateCaptureBusy(bool busy)
    {
        BtnMore.IsEnabled = BtnBack.IsEnabled = BtnRefresh.IsEnabled = BtnMax.IsEnabled =
            BtnMaxConfig.IsEnabled = BtnUpdate.IsEnabled = ItemEditorForm.IsEnabled = !busy;
        BtnCancelTemplate.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnCancelTemplate_Click(object sender, RoutedEventArgs e) => _templateCapture?.Cancel();

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
            main.NavigateBackFromEditor();
    }

    private void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        var v = new FieldValidator();

        // Re-read the current state so we know what to keep for unchanged
        // (empty-textbox) fields. Any field left blank means "same as what's
        // in memory right now".
        bool is64 = Base.Instance.TargetIs64Bit;
        ItemUser current;
        string curItemName, curDescription, curForgerName;
        try
        {
            if (is64)
            {
                if (!VerifyStillSameItem64(out ItemNative64 live64)) return;
                _lastNative64 = live64;
                current = Base.ItemToUser(_lastNative64);
            }
            else
            {
                if (!VerifyStillSameItem(out ItemNative liveNow)) return;
                _lastNative = liveNow;
                current = Base.ItemToUser(_lastNative);
            }
            curItemName = Base.ReadItemString(Address, "EquipmentName") ?? "";
            curDescription = Base.ReadItemString(Address, "Description") ?? "";
            curForgerName = Base.ReadItemString(Address, "ForgerName") ?? "";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Read before write failed: " + ex.Message;
            return;
        }

        ItemUser user = current;

        // Hero Stats
        user.HeroHealth  = IntOr(v, TxtHeroHealth,  "Hero Health",  current.HeroHealth);
        user.HeroSpeed   = IntOr(v, TxtHeroSpeed,   "Hero Speed",   current.HeroSpeed);
        user.HeroDamage  = IntOr(v, TxtHeroDamage,  "Hero Damage",  current.HeroDamage);
        user.HeroCasting = IntOr(v, TxtHeroCasting, "Hero Casting", current.HeroCasting);
        user.HeroSkill1  = IntOr(v, TxtHeroSkill1,  "Hero Skill 1", current.HeroSkill1);
        user.HeroSkill2  = IntOr(v, TxtHeroSkill2,  "Hero Skill 2", current.HeroSkill2);

        // Tower Stats
        user.TowerHealth = IntOr(v, TxtTowerHealth, "Tower Health", current.TowerHealth);
        user.TowerSpeed  = IntOr(v, TxtTowerSpeed,  "Tower Speed",  current.TowerSpeed);
        user.TowerDamage = IntOr(v, TxtTowerDamage, "Tower Damage", current.TowerDamage);
        user.TowerRange  = IntOr(v, TxtTowerRange,  "Tower Range",  current.TowerRange);

        // Weapon
        user.Damage              = IntOr(v, TxtDamage,              "Weapon Damage",    current.Damage);
        user.RangedDamage        = IntOr(v, TxtRangedDamage,        "Ranged Damage",    current.RangedDamage);
        user.Blocking            = IntOr(v, TxtBlocking,            "Blocking",         current.Blocking);
        user.Knockback           = IntOr(v, TxtKnockback,           "Knockback",        current.Knockback);
        user.ChargeSpeed         = IntOr(v, TxtChargeSpeed,         "Charge Speed",     current.ChargeSpeed);
        user.ShotsPerSecond      = IntOr(v, TxtShotsPerSecond,      "Shots/Second",     current.ShotsPerSecond);
        user.NumberOfProjectiles = IntOr(v, TxtNumProjectiles,      "# Projectiles",    current.NumberOfProjectiles);
        user.SpeedOfProjectiles  = IntOr(v, TxtSpeedOfProjectiles,  "Projectile Speed", current.SpeedOfProjectiles);
        user.ClipAmmo            = IntOr(v, TxtClipAmmo,            "Clip Ammo",        current.ClipAmmo);
        user.ReloadSpeed         = IntOr(v, TxtReloadSpeed,         "Reload Speed",     current.ReloadSpeed);
        user.DrawScale           = FloatOr(v, TxtDrawScale,         "Draw Scale",       current.DrawScale);
        user.SwingSpeed          = FloatOr(v, TxtSwingSpeed,        "Swing Speed",      current.SwingSpeed);

        // Resistance — each is a DamageUser composed of value + (preserved) type
        int curGen = current.Generic?.Value ?? 0;
        int curPoi = current.Poison?.Value ?? 0;
        int curFir = current.Fire?.Value ?? 0;
        int curLig = current.Lightning?.Value ?? 0;
        if (is64)
        {
            user.Generic   = DamageUser.From64(true, new DamageNative64 { Value = IntOr(v, TxtGeneric,   "Generic Resist",   curGen), DamageType = _lastNative64.DamageReductions[0].DamageType });
            user.Poison    = DamageUser.From64(true, new DamageNative64 { Value = IntOr(v, TxtPoison,    "Poison Resist",    curPoi), DamageType = _lastNative64.DamageReductions[1].DamageType });
            user.Fire      = DamageUser.From64(true, new DamageNative64 { Value = IntOr(v, TxtFire,      "Fire Resist",      curFir), DamageType = _lastNative64.DamageReductions[2].DamageType });
            user.Lightning = DamageUser.From64(true, new DamageNative64 { Value = IntOr(v, TxtLightning, "Lightning Resist", curLig), DamageType = _lastNative64.DamageReductions[3].DamageType });
            int curEdv = current.ElementalDamage?.Value ?? 0;
            user.ElementalDamage = DamageUser.From64(false, new DamageNative64 { Value = IntOr(v, TxtElementalDamage, "Elemental Damage", curEdv), DamageType = _lastNative64.WeaponAdditionalDamage.DamageType });
        }
        else
        {
            user.Generic   = new DamageUser(true, new DamageNative { Value = IntOr(v, TxtGeneric,   "Generic Resist",   curGen), DamageType = _lastNative.DamageReductions[0].DamageType });
            user.Poison    = new DamageUser(true, new DamageNative { Value = IntOr(v, TxtPoison,    "Poison Resist",    curPoi), DamageType = _lastNative.DamageReductions[1].DamageType });
            user.Fire      = new DamageUser(true, new DamageNative { Value = IntOr(v, TxtFire,      "Fire Resist",      curFir), DamageType = _lastNative.DamageReductions[2].DamageType });
            user.Lightning = new DamageUser(true, new DamageNative { Value = IntOr(v, TxtLightning, "Lightning Resist", curLig), DamageType = _lastNative.DamageReductions[3].DamageType });
            int curEdv = current.ElementalDamage?.Value ?? 0;
            user.ElementalDamage = new DamageUser(false, new DamageNative { Value = IntOr(v, TxtElementalDamage, "Elemental Damage", curEdv), DamageType = _lastNative.WeaponAdditionalDamage.DamageType });
        }

        // Quality
        user.Quality1 = ByteOr(v, TxtQuality1, "Quality 1", current.Quality1);
        if (CboQuality2.SelectedItem is Quality2Choice q2) user.Quality2 = q2.Value;
        if (CboQuality3.SelectedItem is Quality3 q3) user.Quality3 = q3;
        user.QualityFlag = ByteOr(v, TxtQualityFlag, "Quality Flag", current.QualityFlag);

        // Colors — the R/G/B boxes are kept populated so the picker/preview
        // works. DD1 items accept negative and HDR (>255) values for glow
        // effects, so parse as Int rather than Byte.
        // Colour overrides are written ONLY when the boxes differ from what
        // Refresh seeded. They used to be rebuilt from the boxes on every
        // UPDATE with alpha 0, which turned an item black the moment anything
        // else on it was edited. When they are written, A = 255 (1.0f) is the
        // real FLinearColor alpha now that ItemNative is aligned (2026-09-27);
        // before that the "A" slot landed on the previous field's last dword
        // and the true alpha was never written.
        LinearColor c1 = new LinearColor();
        c1.R = v.Int(TxtColor1R, "Color 1 R");
        c1.G = v.Int(TxtColor1G, "Color 1 G");
        c1.B = v.Int(TxtColor1B, "Color 1 B");
        c1.A = 255;
        bool color1Edited = (c1.R, c1.G, c1.B) != _seedC1;
        user.Color1Override = c1;

        LinearColor c2 = new LinearColor();
        c2.R = v.Int(TxtColor2R, "Color 2 R");
        c2.G = v.Int(TxtColor2G, "Color 2 G");
        c2.B = v.Int(TxtColor2B, "Color 2 B");
        c2.A = 255;
        bool color2Edited = (c2.R, c2.G, c2.B) != _seedC2;
        user.Color2Override = c2;

        // Identity
        user.ItemName          = StrOr(TxtItemName, curItemName);
        user.Description       = StrOr(TxtDescription, curDescription);
        user.ForgerName        = StrOr(TxtForgerName, curForgerName);
        if (CboEquipmentType.SelectedItem is EquipmentType et) user.EquipmentType = et;
        user.EquipmentTemplate = StrOr(TxtEquipmentTemplate, current.EquipmentTemplate);

        // Economy
        user.MaximumValue = IntOr(v, TxtMaxValue, "Maximum Value", current.MaximumValue);
        user.MinimumValue = IntOr(v, TxtMinValue, "Minimum Value", current.MinimumValue);
        user.Rating       = FloatOr(v, TxtRating, "Rating", current.Rating);
        user.RatingPercent = FloatOr(v, TxtRatingPercent, "Rating %", current.RatingPercent);

        // Level
        user.Level            = IntOr(v, TxtLevel,            "Level",             current.Level);
        user.MaxLevel         = IntOr(v, TxtMaxLevel,         "Max Level",         current.MaxLevel);
        user.StoredMana       = IntOr(v, TxtStoredMana,       "Stored Mana",       current.StoredMana);
        user.LevelRequirement = ByteOr(v, TxtLevelRequirement, "Level Requirement", current.LevelRequirement);
        user.ID1              = IntOr(v, TxtID1,              "ID 1",              current.ID1);
        user.ID2              = IntOr(v, TxtID2,              "ID 2",              current.ID2);

        if (!v.IsValid)
        {
            StatusText.Text = $"Invalid input ({v.ErrorCount}): " + v.Report();
            v.FocusFirstError();
            return;
        }

        try
        {
            if (is64)
            {
                ItemNative64 native64 = Base.ItemToNative64(user);
                if (string.IsNullOrWhiteSpace(TxtEquipmentTemplate.Text))
                    native64.EquipmentTemplate = _lastNative64.EquipmentTemplate;
                native64._InstancePad = _lastNative64._InstancePad;
                native64.R0 = _lastNative64.R0;
                native64.R1 = _lastNative64.R1;
                native64.R2 = _lastNative64.R2;
                native64.Flags = _lastNative64.Flags;
                native64.AdditionalAllowedUpgradeResistancePoints = _lastNative64.AdditionalAllowedUpgradeResistancePoints;
                native64.RequirementLevelOverride = _lastNative64.RequirementLevelOverride;
                native64.PrimaryColorSet = _lastNative64.PrimaryColorSet;
                native64.SecondaryColorSet = _lastNative64.SecondaryColorSet;
                native64.PrimaryColorSets = _lastNative64.PrimaryColorSets;
                native64.SecondaryColorSets = _lastNative64.SecondaryColorSets;
                if (!color1Edited) native64.PrimaryColorOverride   = _lastNative64.PrimaryColorOverride;
                if (!color2Edited) native64.SecondaryColorOverride = _lastNative64.SecondaryColorOverride;
                ItemColors.KeepOtherDefault(ref native64, _lastNative64, color1Edited, color2Edited);
                native64.ShopMinimumSellWorth = _lastNative64.ShopMinimumSellWorth;
                native64.MaxRandomElementalDamageMultiplier = _lastNative64.MaxRandomElementalDamageMultiplier;
                native64.FolderID = _lastNative64.FolderID;
                native64.UserID = _lastNative64.UserID;
                native64.DroppedLocation = _lastNative64.DroppedLocation;
                native64.BaseEquipmentName = _lastNative64.BaseEquipmentName;

                bool nameChanged = !string.IsNullOrEmpty(TxtItemName.Text);
                bool descChanged = !string.IsNullOrEmpty(TxtDescription.Text);
                bool forgerChanged = !string.IsNullOrEmpty(TxtForgerName.Text);
                string rawDesc = ColorMarkup.NormalizeNewlines(user.Description);
                string markedDesc = Watermark.Apply(rawDesc);
                string compactDesc = Watermark.ApplyCompact(rawDesc);
                int descRoom = _lastNative64.Description.Address >= 0x10000L ? _lastNative64.Description.MaximumLength : 0;
                string finalDesc = (markedDesc.Length + 1 <= descRoom || !Watermark.Enabled) ? markedDesc
                                 : (compactDesc != rawDesc && compactDesc.Length + 1 <= descRoom) ? compactDesc
                                 : rawDesc;

                native64.EquipmentName = WriteStringInPlace64(_lastNative64.EquipmentName, user.ItemName ?? "", nameChanged);
                native64.Description   = WriteStringInPlace64(_lastNative64.Description,   finalDesc, descChanged || (Watermark.Enabled && finalDesc != curDescription));
                native64.ForgerName    = WriteStringInPlace64(_lastNative64.ForgerName,    user.ForgerName ?? "", forgerChanged);

                Base.Instance.WriteMemory(Address, Base.Push(native64));
            }
            else
            {
                ItemNative native = Base.ItemToNative(user);
                native._InstancePad = _lastNative._InstancePad;
                native.R0 = _lastNative.R0;
                native.R1 = _lastNative.R1;
                native.R2 = _lastNative.R2;
                native.Flags = _lastNative.Flags;
                native.AdditionalAllowedUpgradeResistancePoints = _lastNative.AdditionalAllowedUpgradeResistancePoints;
                native.RequirementLevelOverride = _lastNative.RequirementLevelOverride;
                native.PrimaryColorSet = _lastNative.PrimaryColorSet;
                native.SecondaryColorSet = _lastNative.SecondaryColorSet;
                native.PrimaryColorSets = _lastNative.PrimaryColorSets;
                native.SecondaryColorSets = _lastNative.SecondaryColorSets;
                if (!color1Edited) native.PrimaryColorOverride   = _lastNative.PrimaryColorOverride;
                if (!color2Edited) native.SecondaryColorOverride = _lastNative.SecondaryColorOverride;
                ItemColors.KeepOtherDefault(ref native, _lastNative, color1Edited, color2Edited);
                native.ShopMinimumSellWorth = _lastNative.ShopMinimumSellWorth;
                native.MaxRandomElementalDamageMultiplier = _lastNative.MaxRandomElementalDamageMultiplier;
                native.FolderID = _lastNative.FolderID;
                native.UserID = _lastNative.UserID;
                native.DroppedLocation = _lastNative.DroppedLocation;
                native.BaseEquipmentName = _lastNative.BaseEquipmentName;

                native.EquipmentName = WriteStringWithFallback(_lastNative.EquipmentName, user.ItemName ?? "", "EquipmentName");
                native.Description   = WriteStringWithFallback(_lastNative.Description,   Watermark.Apply(ColorMarkup.NormalizeNewlines(user.Description)), "Description");
                native.ForgerName    = WriteStringWithFallback(_lastNative.ForgerName,    user.ForgerName ?? "",  "ForgerName");

                byte[] bytes = Base.Push(native);
                Base.Instance.WriteMemory(Address, bytes);
            }

            StatusText.Text = $"{Base.Truncate(ItemDisplayName)} — updated";
            Refresh();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Write error: " + ex.Message;
        }
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Delete this item from game memory?\n\nThis zeros out the item data. Save a backup first.",
            "Delete Item", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;
        try
        {
            bool is64 = Base.Instance.TargetIs64Bit;
            if (is64) { if (!VerifyStillSameItem64(out _)) return; }
            else      { if (!VerifyStillSameItem(out _)) return; }
            int size = is64 ? Marshal.SizeOf(typeof(ItemNative64)) : Marshal.SizeOf(typeof(ItemNative));
            byte[] zeros = new byte[size];
            Base.Instance.WriteMemory(Address, zeros);
            StatusText.Text = "Deleted (zeroed)";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Delete error: " + ex.Message;
        }
    }

    // Color preview updates
    private void Color1_Changed(object sender, TextChangedEventArgs e)
    {
        UpdateColorPreview(TxtColor1R, TxtColor1G, TxtColor1B, Color1Preview);
        UpdateLiveIconPreview();
    }

    private void Color2_Changed(object sender, TextChangedEventArgs e)
    {
        UpdateColorPreview(TxtColor2R, TxtColor2G, TxtColor2B, Color2Preview);
        UpdateLiveIconPreview();
    }

    private void UpdateLiveIconPreview()
    {
        if (LiveIconSlot == null || LiveIconImg == null) return;
        if (_baseIconSpec is not { IsValid: true })
        {
            LiveIconSlot.Visibility = Visibility.Collapsed;
            return;
        }
        int.TryParse(TxtColor1R?.Text, out int r1);
        int.TryParse(TxtColor1G?.Text, out int g1);
        int.TryParse(TxtColor1B?.Text, out int b1);
        int.TryParse(TxtColor2R?.Text, out int r2);
        int.TryParse(TxtColor2G?.Text, out int g2);
        int.TryParse(TxtColor2B?.Text, out int b2);
        bool edited = (r1, g1, b1) != _seedC1 || (r2, g2, b2) != _seedC2;
        var spec = _baseIconSpec.WithEditedColors(edited, r1, g1, b1, r2, g2, b2);
        int ver = ++_iconVersion;
        LiveIconSlot.Tag = ver;
        ItemCard.BindIconAsync(spec, LiveIconSlot, LiveIconImg, LiveIconShimmer, ver);
    }

    private void UpdateColorPreview(TextBox rBox, TextBox gBox, TextBox bBox, Border preview)
    {
        if (preview == null || rBox == null || gBox == null || bBox == null) return;
        // Tolerant parsing — preview updates on every keystroke, including
        // in-progress values. Full validation happens on Update.
        int.TryParse(rBox.Text, out int r);
        int.TryParse(gBox.Text, out int g);
        int.TryParse(bBox.Text, out int b);
        r = Math.Clamp(r, 0, 255);
        g = Math.Clamp(g, 0, 255);
        b = Math.Clamp(b, 0, 255);
        preview.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b));
    }

    // Color picker dialogs
    private void BtnPickColor1_Click(object sender, RoutedEventArgs e)
    {
        var initial = new LinearColor();
        int.TryParse(TxtColor1R.Text, out int r); initial.R = r;
        int.TryParse(TxtColor1G.Text, out int g); initial.G = g;
        int.TryParse(TxtColor1B.Text, out int b); initial.B = b;

        var dlg = new ColorPickerDialog(initial);
        dlg.Owner = Window.GetWindow(this);
        if (dlg.ShowDialog() == true && dlg.Result != null)
        {
            TxtColor1R.Text = dlg.Result.R.ToString();
            TxtColor1G.Text = dlg.Result.G.ToString();
            TxtColor1B.Text = dlg.Result.B.ToString();
        }
    }

    private void BtnPickColor2_Click(object sender, RoutedEventArgs e)
    {
        var initial = new LinearColor();
        int.TryParse(TxtColor2R.Text, out int r); initial.R = r;
        int.TryParse(TxtColor2G.Text, out int g); initial.G = g;
        int.TryParse(TxtColor2B.Text, out int b); initial.B = b;

        var dlg = new ColorPickerDialog(initial);
        dlg.Owner = Window.GetWindow(this);
        if (dlg.ShowDialog() == true && dlg.Result != null)
        {
            TxtColor2R.Text = dlg.Result.R.ToString();
            TxtColor2G.Text = dlg.Result.G.ToString();
            TxtColor2B.Text = dlg.Result.B.ToString();
        }
    }

    // ── MAX stats ───────────────────────────────────────────────────
    //
    // Gear: open the config dialog to set per-field max values.
    // MAX: load the current in-memory values and apply the rules:
    //   - Hero/Tower stats + Description + Forger: always applied (if config has them)
    //   - Other numeric fields: applied only if the item's current value is non-zero
    //   - Config values left null: skipped entirely regardless of item state
    // Form fields get populated; user still has to click UPDATE to commit.

    private void BtnMaxConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new MaxItemConfigDialog(MaxItemConfig.Load());
        dlg.Owner = Window.GetWindow(this);
        dlg.ShowDialog();
    }

    private void BtnCopyTemplate_Click(object sender, RoutedEventArgs e)
    {
        // The box uses the placeholder pattern -- the "current" value lives
        // in Placeholder.Text while Text stays empty until the user edits.
        // Prefer what they typed; fall back to the placeholder otherwise.
        string text = TxtEquipmentTemplate.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
            text = Modinator.Behaviors.Placeholder.GetText(TxtEquipmentTemplate) ?? "";
        if (string.IsNullOrWhiteSpace(text)) return;
        try { Clipboard.SetText(text); }
        catch { /* clipboard can transiently fail when another app holds it */ }
    }

    private void BtnCopyMemoryAddress_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(TxtMemoryAddress.Text); }
        catch { /* clipboard can transiently fail when another app holds it */ }
    }

    private void BtnMax_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var cfg = MaxItemConfig.Load();

            // Read current item state so we know which fields are non-zero.
            // MAX only fills the form (UPDATE does the write), but populating
            // it from a DIFFERENT item than the one on screen would mislead.
            ItemUser cur;
            if (Base.Instance.TargetIs64Bit)
            {
                if (!VerifyStillSameItem64(out ItemNative64 live64)) return;
                _lastNative64 = live64;
                cur = Base.ItemToUser(_lastNative64);
            }
            else
            {
                if (!VerifyStillSameItem(out ItemNative liveNow)) return;
                _lastNative = liveNow;
                cur = Base.ItemToUser(_lastNative);
            }

            // Always-apply: hero/tower stats + strings.
            Set(TxtHeroHealth,  cfg.HeroHealth);
            Set(TxtHeroSpeed,   cfg.HeroSpeed);
            Set(TxtHeroDamage,  cfg.HeroDamage);
            Set(TxtHeroCasting, cfg.HeroCasting);
            Set(TxtHeroSkill1,  cfg.HeroSkill1);
            Set(TxtHeroSkill2,  cfg.HeroSkill2);
            Set(TxtTowerHealth, cfg.TowerHealth);
            Set(TxtTowerSpeed,  cfg.TowerSpeed);
            Set(TxtTowerDamage, cfg.TowerDamage);
            Set(TxtTowerRange,  cfg.TowerRange);

            // ── Weapon stats — class-aware via shared MaxCompat (same rules
            // the bulk path uses; see max_item_weapontype_research.md).
            // weaponType lives outside the marshaled ItemNative
            // (object+0x824, by name via DupeMemory.WeaponTypeItemOffset).
            bool isWeapon = cur.EquipmentType == EquipmentType.Weapon;
            byte wt = 0;
            if (isWeapon)
            {
                try
                {
                    int wtOff = Base.Instance.TargetIs64Bit
                        ? (DDLayout.X64.EquipWeaponType - DDLayout.X64.ItemNativeOffset)
                        : DupeMemory.WeaponTypeItemOffset(unchecked((int)Address));
                    byte[]? b = Base.Instance.ReadMemory(Address + wtOff, 1);
                    if (b != null && b.Length > 0) wt = b[0];
                }
                catch { }
            }
            bool WOk(WeaponStat s, bool present)
                => MaxCompat.WeaponStatApplies(s, cur.EquipmentType, wt, present);

            ApplyW (TxtDamage,             cfg.Damage,          WOk(WeaponStat.Damage,          cur.Damage != 0));
            ApplyW (TxtRangedDamage,       cfg.RangedDamage,    WOk(WeaponStat.RangedDamage,    cur.RangedDamage != 0));
            ApplyW (TxtBlocking,           cfg.Blocking,        WOk(WeaponStat.Blocking,        cur.Blocking != 0));
            ApplyW (TxtKnockback,          cfg.Knockback,       WOk(WeaponStat.Knockback,       cur.Knockback != 0));
            ApplyW (TxtChargeSpeed,        cfg.ChargeSpeed,     WOk(WeaponStat.ChargeSpeed,     cur.ChargeSpeed != 0));
            ApplyW (TxtShotsPerSecond,     cfg.ShotsPerSecond,  WOk(WeaponStat.ShotsPerSecond,  cur.ShotsPerSecond != 0));
            ApplyW (TxtNumProjectiles,     cfg.NumProjectiles,  WOk(WeaponStat.NumProjectiles,  cur.NumberOfProjectiles != 0));
            ApplyW (TxtSpeedOfProjectiles, cfg.ProjectileSpeed, WOk(WeaponStat.ProjectileSpeed, cur.SpeedOfProjectiles != 0));
            ApplyW (TxtClipAmmo,           cfg.ClipAmmo,        WOk(WeaponStat.ClipAmmo,        cur.ClipAmmo != 0));
            ApplyW (TxtReloadSpeed,        cfg.ReloadSpeed,     WOk(WeaponStat.ReloadSpeed,     cur.ReloadSpeed != 0));
            ApplyWF(TxtDrawScale,          cfg.DrawScale,       WOk(WeaponStat.DrawScale,       cur.DrawScale != 0f));
            // SwingSpeed: MaxCompat already excludes it for pets (Familiar).
            ApplyWF(TxtSwingSpeed,         cfg.SwingSpeed,      WOk(WeaponStat.SwingSpeed,      cur.SwingSpeed != 0f));

            ApplyW(TxtGeneric,   cfg.Generic,   MaxCompat.ResistApplies(cur.EquipmentType, (cur.Generic?.Value   ?? 0) != 0));
            ApplyW(TxtPoison,    cfg.Poison,    MaxCompat.ResistApplies(cur.EquipmentType, (cur.Poison?.Value    ?? 0) != 0));
            ApplyW(TxtFire,      cfg.Fire,      MaxCompat.ResistApplies(cur.EquipmentType, (cur.Fire?.Value      ?? 0) != 0));
            ApplyW(TxtLightning, cfg.Lightning, MaxCompat.ResistApplies(cur.EquipmentType, (cur.Lightning?.Value ?? 0) != 0));
            ApplyW(TxtElementalDamage, cfg.ElementalDamage,
                   MaxCompat.ElementalApplies(cur.EquipmentType, (cur.ElementalDamage?.Value ?? 0) != 0));

            SetIfNonzero(TxtQuality1,    cfg.Quality1,    cur.Quality1);
            SetIfNonzero(TxtQualityFlag, cfg.QualityFlag, cur.QualityFlag);

            SetIfNonzero(TxtLevel,            cfg.Level,            cur.Level);
            SetIfNonzero(TxtMaxLevel,         cfg.MaxLevel,         cur.MaxLevel);
            SetIfNonzero(TxtStoredMana,       cfg.StoredMana,       cur.StoredMana);
            // LevelRequirement populates unconditionally — every item has
            // one and users expect MAX to set it regardless of current val.
            Set(TxtLevelRequirement, cfg.LevelRequirement);
            SetIfNonzero(TxtID1,              cfg.ID1,              cur.ID1);
            SetIfNonzero(TxtID2,              cfg.ID2,              cur.ID2);

            SetIfNonzero(TxtMaxValue,        cfg.MaxValue,      cur.MaximumValue);
            SetIfNonzero(TxtMinValue,        cfg.MinValue,      cur.MinimumValue);
            SetIfNonzeroFloat(TxtRating,        cfg.Rating,        cur.Rating);
            SetIfNonzeroFloat(TxtRatingPercent, cfg.RatingPercent, cur.RatingPercent);

            // Strings — applied if config has them (non-empty).
            if (!string.IsNullOrEmpty(cfg.Description)) TxtDescription.Text = cfg.Description;
            if (!string.IsNullOrEmpty(cfg.ForgerName))  TxtForgerName.Text  = cfg.ForgerName;

            StatusText.Text = "MAX applied — click UPDATE to save";
        }
        catch (Exception ex)
        {
            StatusText.Text = "MAX failed: " + ex.Message;
        }
    }

    private static void Set(TextBox tb, int? v)
    {
        if (v.HasValue) tb.Text = v.Value.ToString();
    }

    private static void SetIfNonzero(TextBox tb, int? cfgMax, int current)
    {
        if (cfgMax.HasValue && current != 0) tb.Text = cfgMax.Value.ToString();
    }

    private static void SetIfNonzeroFloat(TextBox tb, float? cfgMax, float current)
    {
        if (cfgMax.HasValue && current != 0f)
            tb.Text = cfgMax.Value.ToString("G", CultureInfo.InvariantCulture);
    }

    private static void ApplyW(TextBox tb, int? cfgMax, bool ok)
    {
        if (ok && cfgMax.HasValue) tb.Text = cfgMax.Value.ToString();
    }

    private static void ApplyWF(TextBox tb, float? cfgMax, bool ok)
    {
        if (ok && cfgMax.HasValue)
            tb.Text = cfgMax.Value.ToString("G", CultureInfo.InvariantCulture);
    }
}
