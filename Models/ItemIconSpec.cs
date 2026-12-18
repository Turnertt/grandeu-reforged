using System.Globalization;
using System.Text.Json;

namespace Modinator;

// Plain-data snapshot describing how to render an item's 2D inventory icon.
// Captured at scan / template-load time so icon rendering never touches live
// game memory and works identically offline (Templates tab).
internal sealed class ItemIconSpec
{
    private const int OFF_EQUIPMENT_ICON_MAT = 0x904;

    public string ArchetypePath { get; init; } = "";
    public string IconMatPath { get; init; } = "";
    public bool HasOverrides { get; init; }
    public bool HasResolvedColors { get; init; }
    public LinearColorNative PrimaryColor { get; init; }
    public LinearColorNative SecondaryColor { get; init; }
    public byte PrimaryColorSet { get; init; }
    public byte SecondaryColorSet { get; init; }
    public float RatingPercent { get; init; }
    public string ElementalIconKey { get; init; } = "resist_generic";

    public bool IsValid => !string.IsNullOrEmpty(IconMatPath) || !string.IsNullOrEmpty(ArchetypePath);

    // Returns a copy reflecting live R/G/B edits (0..255+ scale, matching the
    // item/template editors' LinearColorToUser / UserToLinearColor convention).
    public ItemIconSpec WithEditedColors(bool anyEdited, int r1, int g1, int b1, int r2, int g2, int b2)
    {
        if (!anyEdited && !HasOverrides) return this;
        return new ItemIconSpec
        {
            ArchetypePath = ArchetypePath,
            IconMatPath = IconMatPath,
            HasOverrides = true,
            HasResolvedColors = true,
            PrimaryColor = new LinearColorNative { R = r1 / 255f, G = g1 / 255f, B = b1 / 255f, A = 1f },
            SecondaryColor = new LinearColorNative { R = r2 / 255f, G = g2 / 255f, B = b2 / 255f, A = 1f },
            PrimaryColorSet = PrimaryColorSet,
            SecondaryColorSet = SecondaryColorSet,
            RatingPercent = RatingPercent,
        };
    }

    // Stable key for caching rendered BitmapSources across redraws/scrolling.
    public string CacheKey => string.Create(CultureInfo.InvariantCulture,
        $"{IconMatPath}|{ArchetypePath}|{(HasOverrides ? 1 : 0)}|{(HasResolvedColors ? 1 : 0)}|" +
        $"{PrimaryColor.R:F3},{PrimaryColor.G:F3},{PrimaryColor.B:F3}|" +
        $"{SecondaryColor.R:F3},{SecondaryColor.G:F3},{SecondaryColor.B:F3}|" +
        $"{PrimaryColorSet},{SecondaryColorSet}|{RatingPercent:F2}");

    // Capture from a live item (nativeAddr = ItemNative address = UHeroEquipment + 0x38).
    // Read-only; never throws. Worker thread only.
    public static ItemIconSpec? FromLive(int nativeAddr, in ItemNative native)
    {
        try
        {
            int equipObj = unchecked(nativeAddr - 0x38);
            string archPath = "";
            if (GameChain.IsGamePtr(native.EquipmentTemplate))
            {
                string p = GameReflection.ObjectPath(native.EquipmentTemplate);
                if (!string.IsNullOrEmpty(p) && p != "?") archPath = p;
            }

            string iconMatPath = "";
            if (GameChain.IsGamePtr(equipObj))
            {
                int off = GameReflection.FieldOffset(equipObj, "EquipmentIconMat");
                if (off <= 0) off = OFF_EQUIPMENT_ICON_MAT;
                int matPtr = GameChain.RdPtr(equipObj + off);
                if (GameChain.IsGamePtr(matPtr))
                {
                    string p = GameReflection.ObjectPath(matPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") iconMatPath = p;
                }
            }

            if (string.IsNullOrEmpty(iconMatPath) && string.IsNullOrEmpty(archPath))
                return null;

            bool hasOverrides = ItemColors.IsSet(native.PrimaryColorOverride) || ItemColors.IsSet(native.SecondaryColorOverride);
            LinearColorNative prim, sec;
            bool hasResolved;
            if (hasOverrides)
            {
                prim = native.PrimaryColorOverride;
                sec = native.SecondaryColorOverride;
                hasResolved = true;
            }
            else
            {
                bool okP = ItemColors.TryDefault(native, primary: true, out prim);
                bool okS = ItemColors.TryDefault(native, primary: false, out sec);
                hasResolved = okP && okS;
            }

            float rating = float.IsFinite(native.MyRatingPercent) ? Math.Clamp(native.MyRatingPercent, 0f, 1f) : 0f;
            string elemKey = "resist_generic";
            if (GameChain.IsGamePtr(native.WeaponAdditionalDamage.DamageType))
                elemKey = ElementKeyFromPath(GameReflection.ObjectPath(native.WeaponAdditionalDamage.DamageType));

            return new ItemIconSpec
            {
                ArchetypePath = archPath,
                IconMatPath = iconMatPath,
                HasOverrides = hasOverrides,
                HasResolvedColors = hasResolved,
                PrimaryColor = prim,
                SecondaryColor = sec,
                PrimaryColorSet = native.PrimaryColorSet,
                SecondaryColorSet = native.SecondaryColorSet,
                RatingPercent = rating,
                ElementalIconKey = elemKey,
            };
        }
        catch { return null; }
    }

    public static ItemIconSpec? FromLive64(long nativeAddr, in ItemNative64 native)
    {
        try
        {
            long equipObj = nativeAddr - DDLayout.X64.ItemNativeOffset;
            string archPath = "";
            if (GameChain.IsGamePtr64(native.EquipmentTemplate))
            {
                string p = GameReflection.ObjectPath64(native.EquipmentTemplate);
                if (!string.IsNullOrEmpty(p) && p != "?") archPath = p;
            }

            string iconMatPath = "";
            if (GameChain.IsGamePtr64(equipObj))
            {
                int off = GameReflection.FieldOffset64(equipObj, "EquipmentIconMat");
                if (off <= 0) off = DDLayout.X64.EquipIconMat;
                long matPtr = GameChain.RdPtr64(equipObj + off);
                if (GameChain.IsGamePtr64(matPtr))
                {
                    string p = GameReflection.ObjectPath64(matPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") iconMatPath = p;
                }
            }

            if (string.IsNullOrEmpty(iconMatPath) && string.IsNullOrEmpty(archPath))
                return null;

            bool hasOverrides = ItemColors.IsSet(native.PrimaryColorOverride) || ItemColors.IsSet(native.SecondaryColorOverride);
            LinearColorNative prim, sec;
            bool hasResolved;
            if (hasOverrides)
            {
                prim = native.PrimaryColorOverride;
                sec = native.SecondaryColorOverride;
                hasResolved = true;
            }
            else
            {
                bool okP = ItemColors.TryDefault(native, primary: true, out prim);
                bool okS = ItemColors.TryDefault(native, primary: false, out sec);
                hasResolved = okP && okS;
            }

            float rating = float.IsFinite(native.MyRatingPercent) ? Math.Clamp(native.MyRatingPercent, 0f, 1f) : 0f;
            string elemKey = "resist_generic";
            if (GameChain.IsGamePtr64(native.WeaponAdditionalDamage.DamageType))
                elemKey = ElementKeyFromPath(GameReflection.ObjectPath64(native.WeaponAdditionalDamage.DamageType));

            return new ItemIconSpec
            {
                ArchetypePath = archPath,
                IconMatPath = iconMatPath,
                HasOverrides = hasOverrides,
                HasResolvedColors = hasResolved,
                PrimaryColor = prim,
                SecondaryColor = sec,
                PrimaryColorSet = native.PrimaryColorSet,
                SecondaryColorSet = native.SecondaryColorSet,
                RatingPercent = rating,
                ElementalIconKey = elemKey,
            };
        }
        catch { return null; }
    }

    // Capture from a saved ItemTemplate (works completely offline).
    public static ItemIconSpec? FromTemplate(ItemTemplate t)
    {
        try
        {
            string rawRef = t.References != null && t.References.Length > 0 ? t.References[0] ?? "" : "";
            // Template references have the form "ClassName Package.Outer.Object"
            int sp = rawRef.IndexOf(' ');
            string archPath = sp >= 0 ? rawRef[(sp + 1)..].Trim() : rawRef.Trim();
            if (string.IsNullOrEmpty(archPath)) return null;

            var v = t.Values;
            var primOver = FromArgbArray(v.PrimaryColor);
            var secOver = FromArgbArray(v.SecondaryColor);
            bool hasOverrides = ItemColors.IsSet(primOver) || ItemColors.IsSet(secOver);

            LinearColorNative prim, sec;
            bool hasResolved;
            if (hasOverrides)
            {
                prim = primOver;
                sec = secOver;
                hasResolved = true;
            }
            else if (v.DefaultPrimaryColor is { Length: 4 } && v.DefaultSecondaryColor is { Length: 4 })
            {
                prim = FromArgbArray(v.DefaultPrimaryColor);
                sec = FromArgbArray(v.DefaultSecondaryColor);
                hasResolved = true;
            }
            else
            {
                prim = default;
                sec = default;
                hasResolved = false;
            }

            byte pSet = (byte)ReadScalarInt(v.Scalars, nameof(ItemNative.PrimaryColorSet));
            byte sSet = (byte)ReadScalarInt(v.Scalars, nameof(ItemNative.SecondaryColorSet));
            float rating = Math.Clamp(ReadScalarFloat(v.Scalars, nameof(ItemNative.MyRatingPercent)), 0f, 1f);
            string elemKey = t.References != null && t.References.Length > 5 ? ElementKeyFromPath(t.References[5]) : "resist_generic";

            return new ItemIconSpec
            {
                ArchetypePath = archPath,
                IconMatPath = "",
                HasOverrides = hasOverrides,
                HasResolvedColors = hasResolved,
                PrimaryColor = prim,
                SecondaryColor = sec,
                PrimaryColorSet = pSet,
                SecondaryColorSet = sSet,
                RatingPercent = rating,
                ElementalIconKey = elemKey,
            };
        }
        catch { return null; }
    }

    private static string ElementKeyFromPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "resist_generic";
        if (path.Contains("Fire", StringComparison.OrdinalIgnoreCase)) return "resist_fire";
        if (path.Contains("Poison", StringComparison.OrdinalIgnoreCase)) return "resist_poison";
        if (path.Contains("Lightning", StringComparison.OrdinalIgnoreCase) || path.Contains("Electric", StringComparison.OrdinalIgnoreCase)) return "resist_lightning";
        return "resist_generic";
    }

    // Template color arrays are stored in [A, R, G, B] order.
    private static LinearColorNative FromArgbArray(float[]? arr)
    {
        if (arr == null || arr.Length < 4) return default;
        return new LinearColorNative { R = arr[1], G = arr[2], B = arr[3], A = arr[0] };
    }

    private static int ReadScalarInt(Dictionary<string, JsonElement>? scalars, string key)
    {
        if (scalars != null && scalars.TryGetValue(key, out var el) && el.TryGetInt32(out int val))
            return val;
        return 0;
    }

    private static float ReadScalarFloat(Dictionary<string, JsonElement>? scalars, string key)
    {
        if (scalars != null && scalars.TryGetValue(key, out var el) && el.TryGetSingle(out float val) && float.IsFinite(val))
            return val;
        return 0f;
    }
}

// Plain-data snapshot describing how to render a hero's 2D portrait icon
// (including their active costume MIC and 3 custom hero colors).
internal sealed class HeroPortraitSpec
{
    private const int OFF_HERO_ICON_MAT = 0x454;
    private const int OFF_MY_HERO_ICON_MAT_INST = 0x544;
    private const int OFF_HERO_EQUIP_STAT_ICONS = 0x398;
    private const int OFF_MIC_PARENT = 0x90;

    public string PortraitMatPath { get; init; } = "";
    public string Ability1IconPath { get; init; } = "";
    public string Ability2IconPath { get; init; } = "";
    public HeroColorNative Color1 { get; init; }
    public HeroColorNative Color2 { get; init; }
    public HeroColorNative Color3 { get; init; }

    public bool IsValid => !string.IsNullOrEmpty(PortraitMatPath);

    public string CacheKey => string.Create(CultureInfo.InvariantCulture,
        $"HERO|{PortraitMatPath}|{Color1.R:F3},{Color1.G:F3},{Color1.B:F3}|" +
        $"{Color2.R:F3},{Color2.G:F3},{Color2.B:F3}|{Color3.R:F3},{Color3.G:F3},{Color3.B:F3}");

    public HeroPortraitSpec WithEditedColors(int r1, int g1, int b1, int r2, int g2, int b2, int r3, int g3, int b3) => new()
    {
        PortraitMatPath = PortraitMatPath,
        Color1 = new HeroColorNative { R = r1 / 255f, G = g1 / 255f, B = b1 / 255f, A = 1f },
        Color2 = new HeroColorNative { R = r2 / 255f, G = g2 / 255f, B = b2 / 255f, A = 1f },
        Color3 = new HeroColorNative { R = r3 / 255f, G = g3 / 255f, B = b3 / 255f, A = 1f },
    };

    // Capture from a live UDunDefHero UObject address + HeroNative struct.
    // Read-only; never throws.
    public static HeroPortraitSpec? FromLive(int heroObj, in HeroNative native)
    {
        try
        {
            if (!GameChain.IsGamePtr(heroObj)) return null;
            string matPath = "";

            // Prefer MyHeroIconMatInst.Parent (already resolved for the active costume).
            int instOff = GameReflection.FieldOffset(heroObj, "MyHeroIconMatInst");
            if (instOff <= 0) instOff = OFF_MY_HERO_ICON_MAT_INST;
            int instPtr = GameChain.RdPtr(heroObj + instOff);
            if (GameChain.IsGamePtr(instPtr))
            {
                int parentOff = GameReflection.FieldOffset(instPtr, "Parent");
                if (parentOff <= 0) parentOff = OFF_MIC_PARENT;
                int parentPtr = GameChain.RdPtr(instPtr + parentOff);
                if (GameChain.IsGamePtr(parentPtr))
                {
                    string p = GameReflection.ObjectPath(parentPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") matPath = p;
                }
            }

            // Fallback: HeroIconMaterial on the hero itself (for inactive heroes).
            if (string.IsNullOrEmpty(matPath))
            {
                int matOff = GameReflection.FieldOffset(heroObj, "HeroIconMaterial");
                if (matOff <= 0) matOff = OFF_HERO_ICON_MAT;
                int matPtr = GameChain.RdPtr(heroObj + matOff);
                if (GameChain.IsGamePtr(matPtr))
                {
                    string p = GameReflection.ObjectPath(matPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") matPath = p;
                }
            }

            if (string.IsNullOrEmpty(matPath)) return null;

            // Read class-specific Skill 1 & Skill 2 icons from UDunDefHero.EquipmentStatIcons[5..6]
            // (LevelUpValueType: 0=None, 1..4=Hero stats, 5=LU_HEROABILITYONE, 6=LU_HEROABILITYTWO).
            string ab1 = "", ab2 = "";
            try
            {
                string ReadStatIcon(int obj, string field, int fallbackOff, int index)
                {
                    int off = GameReflection.FieldOffset(obj, field);
                    if (off <= 0) off = fallbackOff;
                    int p = GameChain.RdPtr(obj + off + index * 4);
                    if (!GameChain.IsGamePtr(p)) return "";
                    string s = GameReflection.ObjectPath(p);
                    return s == "?" ? "" : s;
                }

                ab1 = ReadStatIcon(heroObj, "EquipmentStatIcons", OFF_HERO_EQUIP_STAT_ICONS, 5);
                ab2 = ReadStatIcon(heroObj, "EquipmentStatIcons", OFF_HERO_EQUIP_STAT_ICONS, 6);
                if (ab1.Length == 0) ab1 = ReadStatIcon(heroObj, "StatIcons", 0x36C, 5);
                if (ab2.Length == 0) ab2 = ReadStatIcon(heroObj, "StatIcons", 0x36C, 6);

                if (ab1.Length == 0 || ab2.Length == 0)
                {
                    var hf = HeroFields.Of(heroObj);
                    int tmpl = GameChain.RdPtr(heroObj + hf.Template);
                    if (GameChain.IsGamePtr(tmpl))
                    {
                        if (ab1.Length == 0) ab1 = ReadStatIcon(tmpl, "EquipmentStatIcons", OFF_HERO_EQUIP_STAT_ICONS, 5);
                        if (ab2.Length == 0) ab2 = ReadStatIcon(tmpl, "EquipmentStatIcons", OFF_HERO_EQUIP_STAT_ICONS, 6);
                        if (ab1.Length == 0) ab1 = ReadStatIcon(tmpl, "StatIcons", 0x36C, 5);
                        if (ab2.Length == 0) ab2 = ReadStatIcon(tmpl, "StatIcons", 0x36C, 6);
                    }
                }
            }
            catch { }

            return new HeroPortraitSpec
            {
                PortraitMatPath = matPath,
                Ability1IconPath = ab1,
                Ability2IconPath = ab2,
                Color1 = native.Color1,
                Color2 = native.Color2,
                Color3 = native.Color3,
            };
        }
        catch { return null; }
    }

    public static HeroPortraitSpec? FromLive64(long heroObj, in HeroNative64 native)
    {
        try
        {
            if (!GameChain.IsGamePtr64(heroObj)) return null;
            string matPath = "";

            int instOff = GameReflection.FieldOffset64(heroObj, "MyHeroIconMatInst");
            if (instOff <= 0) instOff = DDLayout.X64.HeroIconMatInst;
            long instPtr = GameChain.RdPtr64(heroObj + instOff);
            if (GameChain.IsGamePtr64(instPtr))
            {
                int parentOff = GameReflection.FieldOffset64(instPtr, "Parent");
                if (parentOff <= 0) parentOff = DDLayout.X64.MatInstParent;
                long parentPtr = GameChain.RdPtr64(instPtr + parentOff);
                if (GameChain.IsGamePtr64(parentPtr))
                {
                    string p = GameReflection.ObjectPath64(parentPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") matPath = p;
                }
            }

            if (string.IsNullOrEmpty(matPath))
            {
                int matOff = GameReflection.FieldOffset64(heroObj, "HeroIconMaterial");
                if (matOff <= 0) matOff = DDLayout.X64.HeroIconMaterial;
                long matPtr = GameChain.RdPtr64(heroObj + matOff);
                if (GameChain.IsGamePtr64(matPtr))
                {
                    string p = GameReflection.ObjectPath64(matPtr);
                    if (!string.IsNullOrEmpty(p) && p != "?") matPath = p;
                }
            }

            if (string.IsNullOrEmpty(matPath)) return null;

            string ab1 = "", ab2 = "";
            try
            {
                string ReadStatIcon64(long obj, string field, int fallbackOff, int index)
                {
                    int off = GameReflection.FieldOffset64(obj, field);
                    if (off <= 0) off = fallbackOff;
                    long p = GameChain.RdPtr64(obj + off + index * 8L);
                    if (!GameChain.IsGamePtr64(p)) return "";
                    string s = GameReflection.ObjectPath64(p);
                    return s == "?" ? "" : s;
                }

                ab1 = ReadStatIcon64(heroObj, "EquipmentStatIcons", DDLayout.X64.HeroEquipmentStatIcons, 5);
                ab2 = ReadStatIcon64(heroObj, "EquipmentStatIcons", DDLayout.X64.HeroEquipmentStatIcons, 6);
                if (ab1.Length == 0) ab1 = ReadStatIcon64(heroObj, "StatIcons", DDLayout.X64.HeroStatIcons, 5);
                if (ab2.Length == 0) ab2 = ReadStatIcon64(heroObj, "StatIcons", DDLayout.X64.HeroStatIcons, 6);

                if (ab1.Length == 0 || ab2.Length == 0)
                {
                    var hf = HeroFields.Of64(heroObj);
                    long tmpl = GameChain.RdPtr64(heroObj + hf.Template);
                    if (GameChain.IsGamePtr64(tmpl))
                    {
                        if (ab1.Length == 0) ab1 = ReadStatIcon64(tmpl, "EquipmentStatIcons", DDLayout.X64.HeroEquipmentStatIcons, 5);
                        if (ab2.Length == 0) ab2 = ReadStatIcon64(tmpl, "EquipmentStatIcons", DDLayout.X64.HeroEquipmentStatIcons, 6);
                        if (ab1.Length == 0) ab1 = ReadStatIcon64(tmpl, "StatIcons", DDLayout.X64.HeroStatIcons, 5);
                        if (ab2.Length == 0) ab2 = ReadStatIcon64(tmpl, "StatIcons", DDLayout.X64.HeroStatIcons, 6);
                    }
                }
            }
            catch { }

            return new HeroPortraitSpec
            {
                PortraitMatPath = matPath,
                Ability1IconPath = ab1,
                Ability2IconPath = ab2,
                Color1 = native.Color1,
                Color2 = native.Color2,
                Color3 = native.Color3,
            };
        }
        catch { return null; }
    }
}
