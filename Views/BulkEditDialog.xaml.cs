using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Modinator.Views.EditHelpers;

namespace Modinator.Views;

public partial class BulkEditDialog : Window
{
    private readonly List<long> _addresses;
    // Identity of each address AS OF THE FORGE SCAN the user selected from.
    // REQUIRED, and an address missing from it is treated as stale: the
    // selection survives a Forge rescan while the cache is rebuilt, so an
    // item sold between selecting and applying simply has no entry here —
    // which is precisely the case that must be refused, not waved through.
    private readonly IReadOnlyDictionary<long, ItemIdentity> _identities;
    private readonly bool _is64 = Base.Instance.TargetIs64Bit;
    private readonly int _structSize = Base.Instance.TargetIs64Bit
        ? Marshal.SizeOf(typeof(ItemNative64))
        : Marshal.SizeOf(typeof(ItemNative));

    // Items skipped because a different item (or reused memory) is at the
    // cached address now. Reported separately from failures.
    public int StaleCount { get; private set; }

    // Baseline values read from the first item (used for diff comparison).
    private int _baseHeroStats;
    private int _baseTowerStats;
    private int _baseResistances;
    private int _baseDamage;
    private int _baseRangedDamage;
    private int _baseElementalDamage;
    private int _baseBlocking;
    private int _baseKnockback;
    private int _baseChargeSpeed;
    private int _baseShotsPerSecond;
    private int _baseProjectiles;
    private int _baseProjectileSpeed;
    private int _baseClipAmmo;
    private int _baseReloadSpeed;
    private float _baseDrawScale;
    private float _baseSwingSpeed;
    private string _baseDescription = "";
    private string _baseForgerName = "";
    private int _baseLevel;
    private int _baseMaxLevel;
    private int _baseStoredMana;
    private byte _baseLevelRequirement;
    private int _baseColor1R, _baseColor1G, _baseColor1B;
    private int _baseColor2R, _baseColor2G, _baseColor2B;

    public int AppliedCount { get; private set; }
    public int FailedCount { get; private set; }

    // internal: ItemIdentity is assembly-internal (same as the other Models
    // types the views take).
    internal BulkEditDialog(List<long> addresses, string typeLabel,
                            IReadOnlyDictionary<long, ItemIdentity> identities)
    {
        InitializeComponent();
        // Item Search scans on the UI thread, so the layout check may not
        // have run this attach; start it now (worker) for the write gate.
        _ = System.Threading.Tasks.Task.Run(LayoutRegistry.Ensure);
        // Removal is only offered while the watermark is switched off.
        BtnRemoveMarks.Visibility = Watermark.Enabled ? Visibility.Collapsed : Visibility.Visible;

        _addresses = addresses;
        _identities = identities;

        Title = $"Bulk Edit \u2014 {addresses.Count} items";
        TxtHeader.Text = $"Bulk Edit \u2014 {addresses.Count} {typeLabel}";

        // A stale first selection (item moved/unloaded since the scan) used
        // to throw out of the constructor and crash the dialog open \u2014 fail
        // soft instead: explain and close. _loadFailed also hard-gates
        // APPLY/MAX, so even if the close races the dialog becoming visible,
        // nothing can be written against the zeroed baselines.
        if (!LoadBaseline())
        {
            _loadFailed = true;
            Base.RaiseMessage(
                "None of the selected items could be verified \u2014 they may have moved, " +
                "been sold, or unloaded since the scan. Rescan the Forge Viewer and " +
                "re-select before editing.",
                "Bulk Edit");
            Loaded += (s, e) => Close();
        }
    }

    private bool _loadFailed;

    // Items whose Description/ForgerName allocation failed during the last
    // bulk pass (numerics still applied \u2014 see WriteStringBestEffort).
    private int _stringWriteFailures;

    // Does the address still hold the item the Forge scan cached there?
    // No recorded identity => STALE (see _identities).
    private bool StillSameItem(long address, in ItemNative live)
        => _identities.TryGetValue(address, out var id) && id.Matches(live);

    private bool StillSameItem64(long address, in ItemNative64 live)
        => _identities.TryGetValue(address, out var id) && id.Matches(live);

    private bool LoadBaseline()
    {
        // The baseline drives the diff for every write, so it must come from
        // an item that is verifiably still the one selected. Scan forward for
        // the first usable address rather than insisting on _addresses[0] —
        // otherwise one stale item at the head of a 50-item selection would
        // refuse to open the dialog at all.
        long address = 0;
        LinearColor shown1, shown2;
        if (_is64)
        {
            ItemNative64? found64 = null;
            foreach (long candidate in _addresses)
            {
                try
                {
                    byte[] raw = Base.Instance.ReadMemory(candidate, _structSize);
                    if (raw == null || raw.Length < _structSize) continue;
                    var native = Base.Push<ItemNative64>(raw);
                    if (!StillSameItem64(candidate, native)) continue;
                    found64 = native;
                    address = candidate;
                    break;
                }
                catch { }
            }
            if (found64 is not ItemNative64 b64) return false;
            _baseHeroStats = b64.StatModifiers[0];
            _baseTowerStats = b64.StatModifiers[6];
            _baseResistances = b64.DamageReductions[0].Value;
            _baseDamage = b64.WeaponDamageBonus;
            _baseRangedDamage = b64.WeaponAltDamageBonus;
            _baseElementalDamage = b64.WeaponAdditionalDamage.Value;
            _baseBlocking = b64.WeaponBlockingBonus;
            _baseKnockback = b64.WeaponKnockbackBonus;
            _baseChargeSpeed = b64.WeaponChargeSpeedBonus;
            _baseShotsPerSecond = b64.WeaponShotsPerSecondBonus;
            _baseProjectiles = b64.WeaponNumberOfProjectilesBonus;
            _baseProjectileSpeed = b64.WeaponSpeedOfProjectilesBonus;
            _baseClipAmmo = b64.WeaponClipAmmoBonus;
            _baseReloadSpeed = b64.WeaponReloadSpeedBonus;
            _baseDrawScale = b64.WeaponDrawScaleMultiplier;
            _baseSwingSpeed = b64.WeaponSwingSpeedMultiplier;
            _baseLevel = b64.Level;
            _baseMaxLevel = b64.MaxEquipmentLevel;
            _baseStoredMana = b64.StoredMana;
            _baseLevelRequirement = b64.ManualLR;
            shown1 = ItemColors.Shown(b64, primary: true);
            shown2 = ItemColors.Shown(b64, primary: false);
        }
        else
        {
            ItemNative? found = null;
            foreach (long candidate in _addresses)
            {
                try
                {
                    byte[] raw = Base.Instance.ReadMemory(candidate, _structSize);
                    if (raw == null || raw.Length < _structSize) continue;
                    var native = Base.Push<ItemNative>(raw);
                    if (!StillSameItem(candidate, native)) continue;
                    found = native;
                    address = candidate;
                    break;
                }
                catch { }
            }
            if (found is not ItemNative baseline) return false;

            _baseHeroStats = baseline.StatModifiers[0];
            _baseTowerStats = baseline.StatModifiers[6];
            _baseResistances = baseline.DamageReductions[0].Value;
            _baseDamage = baseline.WeaponDamageBonus;
            _baseRangedDamage = baseline.WeaponAltDamageBonus;
            _baseElementalDamage = baseline.WeaponAdditionalDamage.Value;
            _baseBlocking = baseline.WeaponBlockingBonus;
            _baseKnockback = baseline.WeaponKnockbackBonus;
            _baseChargeSpeed = baseline.WeaponChargeSpeedBonus;
            _baseShotsPerSecond = baseline.WeaponShotsPerSecondBonus;
            _baseProjectiles = baseline.WeaponNumberOfProjectilesBonus;
            _baseProjectileSpeed = baseline.WeaponSpeedOfProjectilesBonus;
            _baseClipAmmo = baseline.WeaponClipAmmoBonus;
            _baseReloadSpeed = baseline.WeaponReloadSpeedBonus;
            _baseDrawScale = baseline.WeaponDrawScaleMultiplier;
            _baseSwingSpeed = baseline.WeaponSwingSpeedMultiplier;
            _baseLevel = baseline.Level;
            _baseMaxLevel = baseline.MaxEquipmentLevel;
            _baseStoredMana = baseline.StoredMana;
            _baseLevelRequirement = baseline.ManualLR;
            shown1 = ItemColors.Shown(baseline, primary: true);
            shown2 = ItemColors.Shown(baseline, primary: false);
        }

        _baseDescription = Base.ReadItemString(address, "Description") ?? "";
        _baseForgerName = Base.ReadItemString(address, "ForgerName") ?? "";

        _baseColor1R = shown1.R;
        _baseColor1G = shown1.G;
        _baseColor1B = shown1.B;
        _baseColor2R = shown2.R;
        _baseColor2G = shown2.G;
        _baseColor2B = shown2.B;

        // Show baseline values as grey placeholder text. Empty-on-Apply means
        // "no change" — matches the Item/Hero edit UX. Color R/G/B boxes
        // stay populated because the live preview swatch reads from them.
        SetHint(TxtHeroStats, _baseHeroStats.ToString());
        SetHint(TxtTowerStats, _baseTowerStats.ToString());
        SetHint(TxtResistances, _baseResistances.ToString());
        SetHint(TxtDamage, _baseDamage.ToString());
        SetHint(TxtRangedDamage, _baseRangedDamage.ToString());
        SetHint(TxtElementalDamage, _baseElementalDamage.ToString());
        SetHint(TxtBlocking, _baseBlocking.ToString());
        SetHint(TxtKnockback, _baseKnockback.ToString());
        SetHint(TxtChargeSpeed, _baseChargeSpeed.ToString());
        SetHint(TxtShotsPerSecond, _baseShotsPerSecond.ToString());
        SetHint(TxtProjectiles, _baseProjectiles.ToString());
        SetHint(TxtProjectileSpeed, _baseProjectileSpeed.ToString());
        SetHint(TxtClipAmmo, _baseClipAmmo.ToString());
        SetHint(TxtReloadSpeed, _baseReloadSpeed.ToString());
        SetHint(TxtDrawScale, _baseDrawScale.ToString(CultureInfo.InvariantCulture));
        SetHint(TxtSwingSpeed, _baseSwingSpeed.ToString(CultureInfo.InvariantCulture));
        // Hint only — the raw _baseDescription is what the diff and the write
        // use, so stripping colour runs here is display-safe.
        SetHint(TxtDescription, Watermark.StripColorTags(_baseDescription).Replace("\n", "\\n"));
        SetHint(TxtForgerName, _baseForgerName ?? string.Empty);
        SetHint(TxtLevel, _baseLevel.ToString());
        SetHint(TxtMaxLevel, _baseMaxLevel.ToString());
        SetHint(TxtStoredMana, _baseStoredMana.ToString());
        SetHint(TxtLevelRequirement, _baseLevelRequirement.ToString());
        TxtColor1R.Text = _baseColor1R.ToString();
        TxtColor1G.Text = _baseColor1G.ToString();
        TxtColor1B.Text = _baseColor1B.ToString();
        TxtColor2R.Text = _baseColor2R.ToString();
        TxtColor2G.Text = _baseColor2G.ToString();
        TxtColor2B.Text = _baseColor2B.ToString();
        UpdateColorPreview(TxtColor1R, TxtColor1G, TxtColor1B, Color1Preview);
        UpdateColorPreview(TxtColor2R, TxtColor2G, TxtColor2B, Color2Preview);
        return true;
    }

    // ── Color previews + picker ─────────────────────────────────────

    private void Color1_Changed(object sender, TextChangedEventArgs e)
        => UpdateColorPreview(TxtColor1R, TxtColor1G, TxtColor1B, Color1Preview);

    private void Color2_Changed(object sender, TextChangedEventArgs e)
        => UpdateColorPreview(TxtColor2R, TxtColor2G, TxtColor2B, Color2Preview);

    private static void UpdateColorPreview(TextBox r, TextBox g, TextBox b, Border preview)
    {
        if (preview == null || r == null || g == null || b == null) return;
        int.TryParse(r.Text, out int ri);
        int.TryParse(g.Text, out int gi);
        int.TryParse(b.Text, out int bi);
        // Preview clamps to 0-255 for display; the underlying value (possibly
        // negative or HDR) gets written to memory as-is on Apply.
        preview.Background = new SolidColorBrush(
            Color.FromRgb((byte)Math.Clamp(ri, 0, 255),
                          (byte)Math.Clamp(gi, 0, 255),
                          (byte)Math.Clamp(bi, 0, 255)));
    }

    private void BtnPickColor1_Click(object sender, RoutedEventArgs e)
        => OpenPickerFor(TxtColor1R, TxtColor1G, TxtColor1B);

    private void BtnPickColor2_Click(object sender, RoutedEventArgs e)
        => OpenPickerFor(TxtColor2R, TxtColor2G, TxtColor2B);

    private void OpenPickerFor(TextBox rBox, TextBox gBox, TextBox bBox)
    {
        var initial = new LinearColor();
        int.TryParse(rBox.Text, out int r); initial.R = r;
        int.TryParse(gBox.Text, out int g); initial.G = g;
        int.TryParse(bBox.Text, out int b); initial.B = b;

        var dlg = new ColorPickerDialog(initial);
        dlg.Owner = this;
        if (dlg.ShowDialog() == true && dlg.Result != null)
        {
            rBox.Text = dlg.Result.R.ToString();
            gBox.Text = dlg.Result.G.ToString();
            bBox.Text = dlg.Result.B.ToString();
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    // One bulk-apply pass captured from the form: each field's target value
    // plus its "actually changed vs baseline" flag. The write semantics are
    // identical to the original per-parameter version — this just gives the
    // ~50 values one home so apply/retry don't thread them all twice.
    private sealed class BulkPlan
    {
        public int HeroStats, TowerStats, Resistances;
        public int Damage, RangedDamage, ElementalDamage;
        public int Blocking, Knockback, ChargeSpeed, ShotsPerSecond;
        public int Projectiles, ProjectileSpeed, ClipAmmo, ReloadSpeed;
        public float DrawScale, SwingSpeed;
        public string Description = "", ForgerName = "";
        public int Level, MaxLevel, StoredMana;
        public byte LevelReq;
        public int C1R, C1G, C1B, C2R, C2G, C2B;

        public bool ChHeroStats, ChTowerStats, ChResistances;
        public bool ChDamage, ChRangedDamage, ChElementalDamage;
        public bool ChBlocking, ChKnockback, ChChargeSpeed, ChShotsPerSecond;
        public bool ChProjectiles, ChProjectileSpeed, ChClipAmmo, ChReloadSpeed;
        public bool ChDrawScale, ChSwingSpeed;
        public bool ChDescription, ChForgerName;
        public bool ChLevel, ChMaxLevel, ChStoredMana, ChLevelReq;
        public bool ChColor1, ChColor2;

        public int ChangedCount => new[]
        {
            ChHeroStats, ChTowerStats, ChResistances,
            ChDamage, ChRangedDamage, ChElementalDamage,
            ChBlocking, ChKnockback, ChChargeSpeed, ChShotsPerSecond,
            ChProjectiles, ChProjectileSpeed, ChClipAmmo, ChReloadSpeed,
            ChDrawScale, ChSwingSpeed,
            ChDescription, ChForgerName,
            ChLevel, ChMaxLevel, ChStoredMana, ChLevelReq,
            ChColor1, ChColor2,
        }.Count(c => c);
    }

    // Whole runs are refused, not single items: a moved field is moved on
    // every item. Only a positive Moved verdict refuses (LayoutRegistry).
    private static bool LayoutOk()
    {
        if (LayoutRegistry.ItemBlockOk(out string why)) return true;
        Base.RaiseMessage(why, "Bulk Edit");
        return false;
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (_loadFailed) return; // baselines are zeroed — dialog is closing
        if (!LayoutOk()) return;
        var v = new FieldValidator();
        var p = new BulkPlan();

        // Empty textbox = keep baseline (= no change for that field).
        p.HeroStats        = IntOr(v, TxtHeroStats,        "Hero Stats",        _baseHeroStats);
        p.TowerStats       = IntOr(v, TxtTowerStats,       "Tower Stats",       _baseTowerStats);
        p.Resistances      = IntOr(v, TxtResistances,      "Resistances",       _baseResistances);
        p.Damage           = IntOr(v, TxtDamage,           "Damage",            _baseDamage);
        p.RangedDamage     = IntOr(v, TxtRangedDamage,     "Ranged Damage",     _baseRangedDamage);
        p.ElementalDamage  = IntOr(v, TxtElementalDamage,  "Elemental Damage",  _baseElementalDamage);
        p.Blocking         = IntOr(v, TxtBlocking,         "Blocking",          _baseBlocking);
        p.Knockback        = IntOr(v, TxtKnockback,        "Knockback",         _baseKnockback);
        p.ChargeSpeed      = IntOr(v, TxtChargeSpeed,      "Charge Speed",      _baseChargeSpeed);
        p.ShotsPerSecond   = IntOr(v, TxtShotsPerSecond,   "Shots/Second",      _baseShotsPerSecond);
        p.Projectiles      = IntOr(v, TxtProjectiles,      "Projectiles",       _baseProjectiles);
        p.ProjectileSpeed  = IntOr(v, TxtProjectileSpeed,  "Projectile Speed",  _baseProjectileSpeed);
        p.ClipAmmo         = IntOr(v, TxtClipAmmo,         "Clip Ammo",         _baseClipAmmo);
        p.ReloadSpeed      = IntOr(v, TxtReloadSpeed,      "Reload Speed",      _baseReloadSpeed);
        p.DrawScale        = FloatOr(v, TxtDrawScale,      "Draw Scale",        _baseDrawScale);
        p.SwingSpeed       = FloatOr(v, TxtSwingSpeed,     "Swing Speed",       _baseSwingSpeed);
        p.Level            = IntOr(v, TxtLevel,            "Level",             _baseLevel);
        p.MaxLevel         = IntOr(v, TxtMaxLevel,         "Max Level",         _baseMaxLevel);
        p.StoredMana       = IntOr(v, TxtStoredMana,       "Stored Mana",       _baseStoredMana);
        p.LevelReq         = ByteOr(v, TxtLevelRequirement, "Level Requirement", _baseLevelRequirement);
        p.Description      = StrOr(TxtDescription, _baseDescription);
        p.ForgerName       = StrOr(TxtForgerName, _baseForgerName);

        // Colors — use Int (not Byte) so DD1 HDR/negative values pass through.
        p.C1R = v.Int(TxtColor1R, "Color 1 R");
        p.C1G = v.Int(TxtColor1G, "Color 1 G");
        p.C1B = v.Int(TxtColor1B, "Color 1 B");
        p.C2R = v.Int(TxtColor2R, "Color 2 R");
        p.C2G = v.Int(TxtColor2G, "Color 2 G");
        p.C2B = v.Int(TxtColor2B, "Color 2 B");

        if (!v.IsValid)
        {
            Base.RaiseMessage(v.Report(), "Invalid Input");
            v.FocusFirstError();
            return;
        }

        // Diff: determine which fields changed vs the baseline.
        p.ChHeroStats       = p.HeroStats != _baseHeroStats;
        p.ChTowerStats      = p.TowerStats != _baseTowerStats;
        p.ChResistances     = p.Resistances != _baseResistances;
        p.ChDamage          = p.Damage != _baseDamage;
        p.ChRangedDamage    = p.RangedDamage != _baseRangedDamage;
        p.ChElementalDamage = p.ElementalDamage != _baseElementalDamage;
        p.ChBlocking        = p.Blocking != _baseBlocking;
        p.ChKnockback       = p.Knockback != _baseKnockback;
        p.ChChargeSpeed     = p.ChargeSpeed != _baseChargeSpeed;
        p.ChShotsPerSecond  = p.ShotsPerSecond != _baseShotsPerSecond;
        p.ChProjectiles     = p.Projectiles != _baseProjectiles;
        p.ChProjectileSpeed = p.ProjectileSpeed != _baseProjectileSpeed;
        p.ChClipAmmo        = p.ClipAmmo != _baseClipAmmo;
        p.ChReloadSpeed     = p.ReloadSpeed != _baseReloadSpeed;
        p.ChDrawScale       = Math.Abs(p.DrawScale - _baseDrawScale) > 0.0001f;
        p.ChSwingSpeed      = Math.Abs(p.SwingSpeed - _baseSwingSpeed) > 0.0001f;
        p.ChDescription     = p.Description != (_baseDescription ?? string.Empty);
        p.ChForgerName      = p.ForgerName != (_baseForgerName ?? string.Empty);
        p.ChLevel           = p.Level != _baseLevel;
        p.ChMaxLevel        = p.MaxLevel != _baseMaxLevel;
        p.ChStoredMana      = p.StoredMana != _baseStoredMana;
        p.ChLevelReq        = p.LevelReq != _baseLevelRequirement;
        // Colors are diffed as a whole card — if any channel changed we write
        // all three, so a tweak to just G doesn't accidentally reset R/B.
        p.ChColor1 = p.C1R != _baseColor1R || p.C1G != _baseColor1G || p.C1B != _baseColor1B;
        p.ChColor2 = p.C2R != _baseColor2R || p.C2G != _baseColor2G || p.C2B != _baseColor2B;

        int changedCount = p.ChangedCount;
        if (changedCount == 0)
        {
            Base.RaiseMessage("No fields were changed.", "Bulk Edit");
            return;
        }

        var result = MessageBox.Show(
            $"Apply {changedCount} changed field(s) to {_addresses.Count} items?",
            "Confirm Bulk Edit",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        AppliedCount = 0;
        FailedCount = 0;
        StaleCount = 0;
        _stringWriteFailures = 0;

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (long address in _addresses)
            {
                // Identity gate first: a stale address is skipped outright —
                // no write, no retry (retrying can't make it the right item).
                if (CheckAddress(address) == AddrCheck.Stale) { StaleCount++; continue; }
                // Retry once — a target can transiently fail mid-game-tick.
                bool success = ApplyToItem(address, p) || ApplyToItem(address, p);
                if (success) AppliedCount++;
                else FailedCount++;
            }
        }
        finally { Mouse.OverrideCursor = null; }

        if (FailedCount > 0 || StaleCount > 0 || _stringWriteFailures > 0)
        {
            string msg = $"Bulk edit complete: {AppliedCount} succeeded, {FailedCount} failed.";
            if (StaleCount > 0)
                msg += $"\n\n{StaleCount} item(s) skipped — they changed or moved in memory " +
                       "since the Forge scan (sold, dropped, or reloaded). Rescan the Forge " +
                       "and re-select to edit what is there now.";
            if (_stringWriteFailures > 0)
                msg += $"\n\n{_stringWriteFailures} item(s) kept their old name/description " +
                       "(game memory allocation failed) — their numeric stats were still " +
                       "applied. Re-apply to retry the text.";
            Base.RaiseMessage(msg, "Bulk Edit");
        }

        DialogResult = true;
    }

    private enum AddrCheck
    {
        Ok,          // verified: still the item the scan cached
        Stale,       // a DIFFERENT item (or none recorded) — never write
        Unreadable,  // couldn't read; may be a transient blip
    }

    // Read the item at `address` and decide whether writing to it is safe.
    // Unreadable is kept distinct from Stale on purpose: a transient read
    // blip is what ApplyToItem's retry exists for, and ApplyToItem re-reads
    // and fails closed if the address really is dead — whereas Stale means
    // the memory is now something else and no retry can make it right.
    private AddrCheck CheckAddress(long address)
    {
        try
        {
            byte[] raw = Base.Instance.ReadMemory(address, _structSize);
            if (raw == null || raw.Length < _structSize) return AddrCheck.Unreadable;
            if (_is64)
                return StillSameItem64(address, Base.Push<ItemNative64>(raw)) ? AddrCheck.Ok : AddrCheck.Stale;
            return StillSameItem(address, Base.Push<ItemNative>(raw))
                ? AddrCheck.Ok : AddrCheck.Stale;
        }
        catch { return AddrCheck.Unreadable; }
    }

    private bool ApplyToItem(long address, BulkPlan p)
    {
        if (_is64) return ApplyToItem64(address, p);
        try
        {
            // Read current item from memory.
            byte[] raw = Base.Instance.ReadMemory(address, _structSize);
            ItemNative item = Base.Push<ItemNative>(raw);

            // Only overwrite changed fields.
            if (p.ChHeroStats)
            {
                for (int i = 0; i <= 5; i++)
                    item.StatModifiers[i] = p.HeroStats;
            }

            if (p.ChTowerStats)
            {
                for (int i = 6; i <= 9; i++)
                    item.StatModifiers[i] = p.TowerStats;
            }

            if (p.ChResistances)
            {
                for (int i = 0; i <= 3; i++)
                    item.DamageReductions[i].Value = p.Resistances;
            }

            if (p.ChDamage) item.WeaponDamageBonus = p.Damage;
            if (p.ChRangedDamage) item.WeaponAltDamageBonus = p.RangedDamage;
            if (p.ChElementalDamage) item.WeaponAdditionalDamage.Value = p.ElementalDamage;
            if (p.ChBlocking) item.WeaponBlockingBonus = p.Blocking;
            if (p.ChKnockback) item.WeaponKnockbackBonus = p.Knockback;
            if (p.ChChargeSpeed) item.WeaponChargeSpeedBonus = p.ChargeSpeed;
            if (p.ChShotsPerSecond) item.WeaponShotsPerSecondBonus = p.ShotsPerSecond;
            if (p.ChProjectiles) item.WeaponNumberOfProjectilesBonus = p.Projectiles;
            if (p.ChProjectileSpeed) item.WeaponSpeedOfProjectilesBonus = p.ProjectileSpeed;
            if (p.ChClipAmmo) item.WeaponClipAmmoBonus = p.ClipAmmo;
            if (p.ChReloadSpeed) item.WeaponReloadSpeedBonus = p.ReloadSpeed;
            if (p.ChDrawScale) item.WeaponDrawScaleMultiplier = p.DrawScale;
            if (p.ChSwingSpeed) item.WeaponSwingSpeedMultiplier = p.SwingSpeed;
            if (p.ChLevel) item.Level = p.Level;
            if (p.ChMaxLevel) item.MaxEquipmentLevel = p.MaxLevel;
            if (p.ChStoredMana) item.StoredMana = p.StoredMana;
            if (p.ChLevelReq) item.ManualLR = p.LevelReq;

            var beforeColors = item;
            if (p.ChColor1)
            {
                var c = new LinearColor { R = p.C1R, G = p.C1G, B = p.C1B, A = 255 };
                item.PrimaryColorOverride = Base.LinearColorToNative(c);
            }
            if (p.ChColor2)
            {
                var c = new LinearColor { R = p.C2R, G = p.C2G, B = p.C2B, A = 255 };
                item.SecondaryColorOverride = Base.LinearColorToNative(c);
            }
            ItemColors.KeepOtherDefault(ref item, beforeColors, p.ChColor1, p.ChColor2);

            int addr32 = unchecked((int)address);
            if (p.ChDescription)
                item.Description = WriteStringBestEffort(item.Description, Watermark.Apply(ColorMarkup.NormalizeNewlines(p.Description)), addr32, "Description");
            else
                item.Description = ApplyWatermarkOnly(item.Description, addr32);
            if (p.ChForgerName)
                item.ForgerName = WriteStringBestEffort(item.ForgerName, p.ForgerName, addr32, "ForgerName");

            // Write back to memory.
            byte[] data = Base.Push(item);
            Base.Instance.WriteMemory(address, data);

            // Verify by re-reading.
            byte[] verify = Base.Instance.ReadMemory(address, _structSize);
            ItemNative verifyItem = Base.Push<ItemNative>(verify);

            if (p.ChLevel && verifyItem.Level != p.Level) return false;
            if (p.ChDamage && verifyItem.WeaponDamageBonus != p.Damage) return false;
            if (p.ChHeroStats && verifyItem.StatModifiers[0] != p.HeroStats) return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool ApplyToItem64(long address, BulkPlan p)
    {
        try
        {
            byte[] raw = Base.Instance.ReadMemory(address, _structSize);
            ItemNative64 item = Base.Push<ItemNative64>(raw);

            if (p.ChHeroStats)
                for (int i = 0; i <= 5; i++) item.StatModifiers[i] = p.HeroStats;
            if (p.ChTowerStats)
                for (int i = 6; i <= 9; i++) item.StatModifiers[i] = p.TowerStats;
            if (p.ChResistances)
                for (int i = 0; i <= 3; i++) item.DamageReductions[i].Value = p.Resistances;

            if (p.ChDamage) item.WeaponDamageBonus = p.Damage;
            if (p.ChRangedDamage) item.WeaponAltDamageBonus = p.RangedDamage;
            if (p.ChElementalDamage) item.WeaponAdditionalDamage.Value = p.ElementalDamage;
            if (p.ChBlocking) item.WeaponBlockingBonus = p.Blocking;
            if (p.ChKnockback) item.WeaponKnockbackBonus = p.Knockback;
            if (p.ChChargeSpeed) item.WeaponChargeSpeedBonus = p.ChargeSpeed;
            if (p.ChShotsPerSecond) item.WeaponShotsPerSecondBonus = p.ShotsPerSecond;
            if (p.ChProjectiles) item.WeaponNumberOfProjectilesBonus = p.Projectiles;
            if (p.ChProjectileSpeed) item.WeaponSpeedOfProjectilesBonus = p.ProjectileSpeed;
            if (p.ChClipAmmo) item.WeaponClipAmmoBonus = p.ClipAmmo;
            if (p.ChReloadSpeed) item.WeaponReloadSpeedBonus = p.ReloadSpeed;
            if (p.ChDrawScale) item.WeaponDrawScaleMultiplier = p.DrawScale;
            if (p.ChSwingSpeed) item.WeaponSwingSpeedMultiplier = p.SwingSpeed;
            if (p.ChLevel) item.Level = p.Level;
            if (p.ChMaxLevel) item.MaxEquipmentLevel = p.MaxLevel;
            if (p.ChStoredMana) item.StoredMana = p.StoredMana;
            if (p.ChLevelReq) item.ManualLR = p.LevelReq;

            var beforeColors = item;
            if (p.ChColor1)
                item.PrimaryColorOverride = Base.LinearColorToNative(new LinearColor { R = p.C1R, G = p.C1G, B = p.C1B, A = 255 });
            if (p.ChColor2)
                item.SecondaryColorOverride = Base.LinearColorToNative(new LinearColor { R = p.C2R, G = p.C2G, B = p.C2B, A = 255 });
            ItemColors.KeepOtherDefault(ref item, beforeColors, p.ChColor1, p.ChColor2);

            if (p.ChDescription)
                item.Description = WriteStringBestEffort64(item.Description, Watermark.Apply(ColorMarkup.NormalizeNewlines(p.Description)));
            else
                item.Description = ApplyWatermarkOnly64(item.Description, address);
            if (p.ChForgerName)
                item.ForgerName = WriteStringBestEffort64(item.ForgerName, p.ForgerName);

            Base.Instance.WriteMemory(address, Base.Push(item));

            ItemNative64 verifyItem = Base.Push<ItemNative64>(Base.Instance.ReadMemory(address, _structSize));
            if (p.ChLevel && verifyItem.Level != p.Level) return false;
            if (p.ChDamage && verifyItem.WeaponDamageBonus != p.Damage) return false;
            if (p.ChHeroStats && verifyItem.StatModifiers[0] != p.HeroStats) return false;

            return true;
        }
        catch { return false; }
    }

    // ── MAX bulk ────────────────────────────────────────────────────
    //
    // Applies the shared MaxItemConfig to every selected item, re-evaluating
    // each item's current state individually (so an armor piece and a weapon
    // in the same selection get different rules applied). Numeric fields flow
    // through MaxItemConfig.ApplyTo; strings are handled here with the same
    // WriteUniInPlace-with-fallback pattern the APPLY path uses.

    private void BtnMaxConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new MaxItemConfigDialog(MaxItemConfig.Load());
        dlg.Owner = this;
        dlg.ShowDialog();
    }

    // Only reachable while the watermark is switched off (the button is
    // collapsed otherwise). Per item: identity gate, then the description
    // without its mark written into the item's OWN buffer — the text only
    // gets shorter, so it always fits and nothing is allocated.
    private void BtnRemoveMarks_Click(object sender, RoutedEventArgs e)
    {
        if (_loadFailed || Watermark.Enabled) return;
        if (!LayoutOk()) return;
        var confirm = MessageBox.Show(
            $"Remove the watermark from the descriptions of {_addresses.Count} items? Nothing else on them is changed.",
            "Remove watermarks", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        AppliedCount = 0;
        FailedCount = 0;
        StaleCount = 0;
        int unmarked = 0;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (long address in _addresses)
            {
                if (CheckAddress(address) == AddrCheck.Stale) { StaleCount++; continue; }
                try
                {
                    string current = Base.ReadItemString(address, "Description") ?? "";
                    if (!Watermark.IsMarked(current)) { unmarked++; continue; }
                    string cleaned = Watermark.Remove(current);
                    if (_is64)
                    {
                        ItemNative64 item = Base.Push<ItemNative64>(Base.Instance.ReadMemory(address, _structSize));
                        if (!GameChain.IsGamePtr64(item.Description.Address) || item.Description.MaximumLength < cleaned.Length + 1)
                        {
                            FailedCount++;
                            continue;
                        }
                        item.Description = Base.WriteUniInPlace(item.Description, cleaned);
                        Base.Instance.WriteMemory(address, Base.Push(item));
                    }
                    else
                    {
                        ItemNative item = Base.Push<ItemNative>(Base.Instance.ReadMemory(address, _structSize));
                        if (!GameChain.IsGamePtr(item.Description.Address) || item.Description.MaximumLength < cleaned.Length + 1)
                        {
                            FailedCount++;
                            continue;
                        }
                        item.Description = Base.WriteUniInPlace(item.Description, cleaned);
                        Base.Instance.WriteMemory(address, Base.Push(item));
                    }
                    AppliedCount++;
                }
                catch { FailedCount++; }
            }
        }
        finally { Mouse.OverrideCursor = null; }

        Base.LogEvent($"Bulk remove watermark: {AppliedCount} removed, {unmarked} had none, {FailedCount} failed, {StaleCount} stale");
        DialogResult = true;
    }

    private void BtnMax_Click(object sender, RoutedEventArgs e)
    {
        if (_loadFailed) return; // baselines are zeroed — dialog is closing
        if (!LayoutOk()) return;
        var cfg = MaxItemConfig.Load();

        var confirm = MessageBox.Show(
            $"Apply MAX config to {_addresses.Count} items? Each item is evaluated individually.",
            "Confirm MAX",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        AppliedCount = 0;
        FailedCount = 0;
        StaleCount = 0;
        _stringWriteFailures = 0;
        var failures = new List<(long addr, string step, string err)>();

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (long address in _addresses)
            {
                if (CheckAddress(address) == AddrCheck.Stale) { StaleCount++; continue; }
                var (ok, step, err) = ApplyMaxToAddress(address, cfg);
                if (!ok)
                {
                    // Retry once on failure — silently; only log the retry result.
                    (ok, step, err) = ApplyMaxToAddress(address, cfg);
                }
                if (ok) AppliedCount++;
                else { FailedCount++; failures.Add((address, step, err ?? "(unknown)")); }
            }
        }
        finally { Mouse.OverrideCursor = null; }

        string summary = $"MAX complete: {AppliedCount} succeeded, {FailedCount} failed.";
        if (StaleCount > 0)
            summary += $"\n{StaleCount} item(s) skipped — they changed or moved in memory since " +
                       "the Forge scan. Rescan the Forge and re-select to edit what is there now.";
        if (_stringWriteFailures > 0)
            summary += $"\n{_stringWriteFailures} item(s) kept their old name/description " +
                       "(allocation failed); numeric maxes still applied.";
        if (failures.Count > 0)
        {
            string logPath = WriteFailureLog(cfg, failures);
            summary += $"\n\nFailure log:\n{logPath}";

            // Summarize by step so the user immediately sees the common cause.
            var byStep = failures.GroupBy(f => f.step)
                                 .OrderByDescending(g => g.Count())
                                 .Select(g => $"  {g.Count()} @ {g.Key}");
            summary += "\n\nBreakdown:\n" + string.Join("\n", byStep);
        }
        Base.RaiseMessage(summary, "MAX");
        DialogResult = true;
    }

    // Returns (success, step-that-failed, error-message). On success step/err are empty.
    private (bool ok, string step, string? err) ApplyMaxToAddress(long address, MaxItemConfig cfg)
    {
        byte[] raw;
        try
        {
            raw = Base.Instance.ReadMemory(address, _structSize);
            if (raw == null || raw.Length < _structSize)
                return (false, "ReadMemory", $"returned {raw?.Length ?? 0} bytes, expected {_structSize}");
        }
        catch (Exception ex) { return (false, "ReadMemory", ex.GetType().Name + ": " + ex.Message); }

        if (_is64)
        {
            ItemNative64 item64;
            try { item64 = Base.Push<ItemNative64>(raw); }
            catch (Exception ex) { return (false, "Push<ItemNative64>", ex.GetType().Name + ": " + ex.Message); }

            byte wt64 = 0;
            try
            {
                int wtOff = DDLayout.X64.EquipWeaponType - DDLayout.X64.ItemNativeOffset;
                byte[]? wb = Base.Instance.ReadMemory(address + wtOff, 1);
                if (wb != null && wb.Length > 0) wt64 = wb[0];
            }
            catch { }

            try { item64 = cfg.ApplyTo(item64, wt64); }
            catch (Exception ex) { return (false, "ApplyTo", ex.GetType().Name + ": " + ex.Message); }

            try
            {
                if (!string.IsNullOrEmpty(cfg.Description))
                    item64.Description = WriteStringBestEffort64(item64.Description, Watermark.Apply(ColorMarkup.NormalizeNewlines(cfg.Description)));
                else
                    item64.Description = ApplyWatermarkOnly64(item64.Description, address);
                if (!string.IsNullOrEmpty(cfg.ForgerName))
                    item64.ForgerName = WriteStringBestEffort64(item64.ForgerName, cfg.ForgerName);
            }
            catch (Exception ex) { return (false, "Strings", ex.GetType().Name + ": " + ex.Message); }

            byte[] data64;
            try { data64 = Base.Push(item64); }
            catch (Exception ex) { return (false, "Push(item64)", ex.GetType().Name + ": " + ex.Message); }

            try { Base.Instance.WriteMemory(address, data64); }
            catch (Exception ex) { return (false, "WriteMemory", ex.GetType().Name + ": " + ex.Message); }

            return (true, "", null);
        }

        ItemNative item;
        try { item = Base.Push<ItemNative>(raw); }
        catch (Exception ex) { return (false, "Push<ItemNative>", ex.GetType().Name + ": " + ex.Message); }

        int addr32 = unchecked((int)address);
        byte weaponType = 0;
        try
        {
            byte[]? wb = Base.Instance.ReadMemory(addr32 + DupeMemory.WeaponTypeItemOffset(addr32), 1);
            if (wb != null && wb.Length > 0) weaponType = wb[0];
        }
        catch { }

        try { item = cfg.ApplyTo(item, weaponType); }
        catch (Exception ex) { return (false, "ApplyTo", ex.GetType().Name + ": " + ex.Message); }

        try
        {
            if (!string.IsNullOrEmpty(cfg.Description))
                item.Description = WriteStringBestEffort(item.Description, Watermark.Apply(ColorMarkup.NormalizeNewlines(cfg.Description)), addr32, "Description");
            else
                item.Description = ApplyWatermarkOnly(item.Description, addr32);
            if (!string.IsNullOrEmpty(cfg.ForgerName))
                item.ForgerName = WriteStringBestEffort(item.ForgerName, cfg.ForgerName, addr32, "ForgerName");
        }
        catch (Exception ex) { return (false, "Strings", ex.GetType().Name + ": " + ex.Message); }

        byte[] data;
        try { data = Base.Push(item); }
        catch (Exception ex) { return (false, "Push(item)", ex.GetType().Name + ": " + ex.Message); }

        try { Base.Instance.WriteMemory(address, data); }
        catch (Exception ex) { return (false, "WriteMemory", ex.GetType().Name + ": " + ex.Message); }

        return (true, "", null);
    }

    // Try in-place first (zero risk), then fall back to a fresh allocation.
    // If the alloc throws (VirtualAllocEx occasionally fails during bulk
    // edits), swallow it and keep the existing NativeArray — the numeric
    // writes for this item still succeed. Counted into
    // _stringWriteFailures so the summary can say so instead of silently
    // reporting full success.
    // Watermark an item whose Description the user did NOT edit. Both bulk
    // paths carry a single baseline string (p.Description / cfg.Description)
    // that belongs to the first item only, so writing that to every item
    // would clobber their individual descriptions — each item's own current
    // text has to be re-read instead. A read failure just skips the mark:
    // the watermark must never be the reason a bulk edit reports failure.
    private NativeArray ApplyWatermarkOnly(NativeArray existing, int address)
    {
        if (!Watermark.Enabled) return existing;
        try
        {
            string cur = Base.ReadUni<ItemNative>(address, "Description") ?? "";
            string marked = Watermark.Apply(cur);
            if (marked == cur) return existing;
            return WriteStringBestEffort(existing, marked, address, "Description");
        }
        catch { return existing; }
    }

    private NativeArray WriteStringBestEffort(NativeArray existing, string data, int address, string fieldName)
    {
        if (existing.MaximumLength >= data.Length + 1)
            return Base.WriteUniInPlace(existing, data);
        try
        {
            return Base.WriteUni(address, fieldName, data);
        }
        catch
        {
            _stringWriteFailures++;
            return existing;
        }
    }

    private NativeArray64 ApplyWatermarkOnly64(NativeArray64 existing, long address)
    {
        if (!Watermark.Enabled) return existing;
        try
        {
            if (existing.Address < 0x10000L || existing.MaximumLength < 2) return existing;
            string cur = Base.ReadItemString(address, "Description") ?? "";
            string marked = Watermark.Apply(cur);
            if (marked == cur) return existing;
            if (marked.Length + 1 <= existing.MaximumLength)
                return Base.WriteUniInPlace(existing, marked);
            string compact = Watermark.ApplyCompact(cur);
            if (compact != cur && compact.Length + 1 <= existing.MaximumLength)
                return Base.WriteUniInPlace(existing, compact);
            return existing;
        }
        catch { return existing; }
    }

    // 64-bit DD1 uses tbbmalloc.dll: never replace an FString buffer with VirtualAllocEx.
    private NativeArray64 WriteStringBestEffort64(NativeArray64 existing, string data)
    {
        if (existing.Address < 0x10000L || existing.MaximumLength < 2)
        {
            if (!string.IsNullOrEmpty(data)) _stringWriteFailures++;
            return existing;
        }
        if (data.Length + 1 <= existing.MaximumLength)
            return Base.WriteUniInPlace(existing, data);
        return Base.WriteUniInPlace(existing, data[..(existing.MaximumLength - 1)]);
    }

    private static string WriteFailureLog(MaxItemConfig cfg, List<(long addr, string step, string err)> failures)
    {
        string dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Modinator");
        System.IO.Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(
            dir, $"bulk_max_failures_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Bulk MAX failure log — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Failures: {failures.Count}");
        sb.AppendLine();
        sb.AppendLine("Config:");
        sb.AppendLine(System.Text.Json.JsonSerializer.Serialize(cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        sb.AppendLine();
        sb.AppendLine("Per-address failures:");
        foreach (var f in failures)
            sb.AppendLine($"  0x{f.addr:X8}  step={f.step}  err={f.err}");

        try { System.IO.File.WriteAllText(path, sb.ToString()); } catch { }
        return path;
    }
}
