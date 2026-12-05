using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Modinator;

// Pure-C# UE3 Startup_INT.upk + TFC reader and UI_EquipmentIcon shader renderer.
// Zero external tools, zero NuGet packages, no WPF dependency.
//
// Reads 128x128 equipment icon textures directly from DD1's CookedPCConsole
// directory (99.45% inline in Startup_INT.upk; the remaining 6 in *.tfc),
// decodes PF_DXT5 / PF_DXT1 / PF_A8R8G8B8, and evaluates the exact
// DunDefPickups.Materials.UI_EquipmentIcon linear-space pixel shader +
// HeroEquipment.GetEquipmentColorSet(true) color math.
internal static class UpkIconStore
{
    private struct Chunk { public int UncompOff, UncompSize, CompOff, CompSize; }
    private struct Export
    {
        public int ClassIdx, SuperIdx, OuterIdx, NameIdx, NameNum, ArchIdx;
        public int SerialSize, SerialOff;
    }
    private struct Import { public int OuterIdx, NameIdx; }

    private sealed class DecodedTex
    {
        public int Width, Height;
        public byte[] Rgba = Array.Empty<byte>();
    }

    private sealed class MicInfo
    {
        public int IconTexExp0 = -1;
        public int ColorLayersTexExp0 = -1;
        public float IntensityPrim = 1f;
        public float IntensitySec = 1f;
        public float Rating = 0f;
        public LinearColorNative PrimaryG = new() { R = 1f, G = 0.2f, B = 0.2f, A = 1f };
        public LinearColorNative SecondaryR = new() { R = 0.1f, G = 0.25f, B = 1f, A = 1f };
        public LinearColorNative SecondaryB = new() { R = 1f, G = 1f, B = 1f, A = 1f };
        public LinearColorNative ColorBrightness = new() { R = 1f, G = 1f, B = 1f, A = 1f };
        public LinearColorNative QualityColor = new() { R = 10f, G = 6.7f, B = 0f, A = 1f };
        public LinearColorNative ExtraMult = new() { R = 1f, G = 1f, B = 1f, A = 1f };
        // UI_EquipmentIcon_RoboChicken uses ColorLayers.B for PrimaryColor_G
        // and ColorLayers.G for (1 - PrimaryColor_G).
        public bool RoboChickenMode;
        // DunDefStatUI.Materials.ColorableUI_noclamp static switch "Alt Colorization Method"
        public bool AltColorization;
        // DunDefPickups.Materials.UI_EquipmentIcon static switch "SupportsColorization" (default true)
        public bool SupportsColorization = true;
    }

    private sealed class ArchetypeIconInfo
    {
        public int IconMatExp0 = -1;
        public bool UseColorSets = true;
        public bool IconUseRating = false;
        public float IconMultPrim = 1f;
        public float IconMultSec = 1f;
        public LinearColorNative IconAddPrim;
        public LinearColorNative IconAddSec;
        public LinearColorNative ExtraMult = new() { R = 1f, G = 1f, B = 1f, A = 1f };
        public LinearColorNative[]? PrimarySets;
        public LinearColorNative[]? SecondarySets;
        public string?[]? StatIconPaths;
    }

    private static readonly object _gate = new();
    private static bool _initialized;
    private static bool _available;
    private static string? _cookedDir;
    private static string? _upkPath;

    private static string[] _names = Array.Empty<string>();
    private static Import[] _imports = Array.Empty<Import>();
    private static Export[] _exports = Array.Empty<Export>();
    private static Chunk[] _chunks = Array.Empty<Chunk>();

    private static readonly Dictionary<string, int> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> _byLeaf = new(StringComparer.OrdinalIgnoreCase);

    // Bounded caches so x86 memory stays low.
    private static readonly Dictionary<int, byte[]> _chunkCache = new();
    private static readonly LinkedList<int> _chunkLru = new();
    private const int MaxCachedChunks = 16;

    private static readonly Dictionary<int, DecodedTex?> _texCache = new();
    private static readonly LinkedList<int> _texLru = new();
    private const int MaxCachedTextures = 192;

    private static readonly Dictionary<int, MicInfo?> _micCache = new();
    private static readonly Dictionary<int, ArchetypeIconInfo?> _archCache = new();

    private static int _altColorizationNameIdx = -1;
    private static int _supportsColorizationNameIdx = -1;

    private static readonly float[] SrgbToLinTable = BuildSrgbToLinTable();

    private static float[] BuildSrgbToLinTable()
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++) t[i] = MathF.Pow(i / 255f, 2.2f);
        return t;
    }

    private static byte LinToSrgb(float v)
    {
        if (v <= 0f) return 0;
        if (v >= 1f) return 255;
        return (byte)Math.Clamp((int)MathF.Round(MathF.Pow(v, 1f / 2.2f) * 255f), 0, 255);
    }

    public static bool IsAvailable { get { lock (_gate) return _available; } }

    // Call whenever we learn DD1's exe path (e.g., on attach) so offline sessions
    // also know where CookedPCConsole lives.
    public static void HintGameExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        try
        {
            // <game>\Binaries\Win32\DunDefGame.exe -> <game>\UDKGame\CookedPCConsole
            string? dir = Path.GetDirectoryName(exePath);
            if (dir == null) return;
            string candidate = Path.GetFullPath(Path.Combine(dir, "..", "..", "UDKGame", "CookedPCConsole"));
            if (File.Exists(Path.Combine(candidate, "Startup_INT.upk")))
            {
                lock (_gate)
                {
                    if (!string.Equals(_cookedDir, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        _cookedDir = candidate;
                        _initialized = false; // allow re-init if previously unavailable or changed
                        _chunkCache.Clear();
                        _chunkLru.Clear();
                        _texCache.Clear();
                        _texLru.Clear();
                        _micCache.Clear();
                        _archCache.Clear();
                    }
                }
            }
        }
        catch { }
    }

    // Renders an item's 2D icon to BGRA32 pixels (ready for WPF BitmapSource.Create).
    // Returns null if DD1's Startup_INT.upk isn't found or the item has no readable icon.
    // Thread-safe; call from a worker thread.
    public static byte[]? RenderBgra32(ItemIconSpec spec, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (spec == null || !spec.IsValid) return null;

        lock (_gate)
        {
            if (!EnsureLoadedLocked()) return null;

            ArchetypeIconInfo? arch = null;
            int archExp0 = FindExportLocked(spec.ArchetypePath);
            if (archExp0 >= 0) arch = GetArchetypeLocked(archExp0);

            int iconExp0 = FindExportLocked(spec.IconMatPath);
            if (iconExp0 < 0 && arch != null) iconExp0 = arch.IconMatExp0;
            if (iconExp0 < 0) return null;

            string cls = ClassNameLocked(iconExp0);
            if (cls == "Texture2D")
            {
                var tex = GetTextureLocked(iconExp0);
                if (tex == null) return null;
                width = tex.Width;
                height = tex.Height;
                return RgbaToBgra(tex.Rgba);
            }

            if (cls == "Material")
            {
                var matMic = GetMaterialAsMicLocked(iconExp0);
                if (matMic == null || matMic.IconTexExp0 < 0) return null;
                var mBase = GetTextureLocked(matMic.IconTexExp0);
                if (mBase == null) return null;
                DecodedTex? mLayers = matMic.ColorLayersTexExp0 >= 0 ? GetTextureLocked(matMic.ColorLayersTexExp0) : null;
                width = mBase.Width;
                height = mBase.Height;
                return CompositeIcon(mBase, mLayers, matMic, matMic.PrimaryG, matMic.SecondaryR, matMic.ExtraMult, 0f);
            }

            if (cls != "MaterialInstanceConstant") return null;
            var mic = GetMicLocked(iconExp0, 0);
            if (mic == null || mic.IconTexExp0 < 0) return null;

            var baseTex = GetTextureLocked(mic.IconTexExp0);
            if (baseTex == null) return null;

            DecodedTex? layersTex = (mic.SupportsColorization && mic.ColorLayersTexExp0 >= 0)
                ? GetTextureLocked(mic.ColorLayersTexExp0)
                : null;

            // Compute PrimaryColor_G and SecondaryColor_R per HeroEquipment.GetEquipmentColorSet(true)
            LinearColorNative primG = mic.PrimaryG;
            LinearColorNative secR = mic.SecondaryR;
            bool useColorSets = arch?.UseColorSets ?? true;

            if (useColorSets)
            {
                float multP = arch?.IconMultPrim ?? 1f;
                float multS = arch?.IconMultSec ?? 1f;
                var addP = arch?.IconAddPrim ?? default;
                var addS = arch?.IconAddSec ?? default;

                if (spec.HasOverrides)
                {
                    primG = new LinearColorNative
                    {
                        R = spec.PrimaryColor.R + addP.R,
                        G = spec.PrimaryColor.G + addP.G,
                        B = spec.PrimaryColor.B + addP.B,
                        A = 1f
                    };
                    secR = new LinearColorNative
                    {
                        R = spec.SecondaryColor.R + addS.R,
                        G = spec.SecondaryColor.G + addS.G,
                        B = spec.SecondaryColor.B + addS.B,
                        A = 1f
                    };
                }
                else
                {
                    LinearColorNative pEntry = default, sEntry = default;
                    bool haveColors = false;
                    if (spec.HasResolvedColors)
                    {
                        pEntry = spec.PrimaryColor;
                        sEntry = spec.SecondaryColor;
                        haveColors = true;
                    }
                    else if (arch?.PrimarySets is { Length: > 0 } ps && arch.SecondarySets is { Length: > 0 } ss)
                    {
                        pEntry = ps[spec.PrimaryColorSet < ps.Length ? spec.PrimaryColorSet : 0];
                        sEntry = ss[spec.SecondaryColorSet < ss.Length ? spec.SecondaryColorSet : 0];
                        haveColors = true;
                    }

                    if (haveColors)
                    {
                        primG = new LinearColorNative
                        {
                            R = pEntry.R * multP + addP.R,
                            G = pEntry.G * multP + addP.G,
                            B = pEntry.B * multP + addP.B,
                            A = 1f
                        };
                        secR = new LinearColorNative
                        {
                            R = sEntry.R * multS + addS.R,
                            G = sEntry.G * multS + addS.G,
                            B = sEntry.B * multS + addS.B,
                            A = 1f
                        };
                    }
                }
            }

            float rating = (arch != null && arch.IconUseRating) ? spec.RatingPercent : 0f;
            var extraMult = arch != null ? arch.ExtraMult : mic.ExtraMult;

            width = baseTex.Width;
            height = baseTex.Height;
            return CompositeIcon(baseTex, layersTex, mic, primG, secR, extraMult, rating);
        }
    }

    // Renders a hero's 2D portrait icon to BGRA32 pixels using the portrait MIC's
    // Color_Base + Color_Channels (.G = Color1, .R = Color2, .B = Color3).
    public static byte[]? RenderHeroPortraitBgra32(HeroPortraitSpec spec, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (spec == null || !spec.IsValid) return null;

        lock (_gate)
        {
            if (!EnsureLoadedLocked()) return null;
            int exp0 = FindExportLocked(spec.PortraitMatPath);
            if (exp0 < 0) return null;

            string cls = ClassNameLocked(exp0);
            if (cls == "Texture2D")
            {
                var tex = GetTextureLocked(exp0);
                if (tex == null) return null;
                width = tex.Width; height = tex.Height;
                return RgbaToBgra(tex.Rgba);
            }

            MicInfo? mic = cls == "MaterialInstanceConstant" ? GetMicLocked(exp0, 0)
                         : cls == "Material" ? GetMaterialAsMicLocked(exp0)
                         : null;
            if (mic == null || mic.IconTexExp0 < 0) return null;

            var baseTex = GetTextureLocked(mic.IconTexExp0);
            if (baseTex == null) return null;
            DecodedTex? chTex = mic.ColorLayersTexExp0 >= 0 ? GetTextureLocked(mic.ColorLayersTexExp0) : null;

            int w = baseTex.Width, h = baseTex.Height;
            width = w; height = h;
            byte[] src = baseTex.Rgba;
            byte[]? lay = chTex?.Rgba;
            int lw = chTex?.Width ?? 0, lh = chTex?.Height ?? 0;

            float brR = mic.ColorBrightness.R > 0f ? mic.ColorBrightness.R : 1f;
            float brG = mic.ColorBrightness.G > 0f ? mic.ColorBrightness.G : 1f;
            float brB = mic.ColorBrightness.B > 0f ? mic.ColorBrightness.B : 1f;

            // If the hero has no custom colors set (all 0,0,0), fall back to the
            // portrait MIC's own baked default colors.
            bool anyHeroColor = (spec.Color1.R != 0f || spec.Color1.G != 0f || spec.Color1.B != 0f)
                             || (spec.Color2.R != 0f || spec.Color2.G != 0f || spec.Color2.B != 0f)
                             || (spec.Color3.R != 0f || spec.Color3.G != 0f || spec.Color3.B != 0f);
            float c1R = anyHeroColor ? spec.Color1.R : mic.PrimaryG.R;
            float c1G = anyHeroColor ? spec.Color1.G : mic.PrimaryG.G;
            float c1B = anyHeroColor ? spec.Color1.B : mic.PrimaryG.B;
            float c2R = anyHeroColor ? spec.Color2.R : mic.SecondaryR.R;
            float c2G = anyHeroColor ? spec.Color2.G : mic.SecondaryR.G;
            float c2B = anyHeroColor ? spec.Color2.B : mic.SecondaryR.B;
            float c3R = anyHeroColor ? spec.Color3.R : mic.SecondaryB.R;
            float c3G = anyHeroColor ? spec.Color3.G : mic.SecondaryB.G;
            float c3B = anyHeroColor ? spec.Color3.B : mic.SecondaryB.B;

            byte[] bgra = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    float r = SrgbToLinTable[src[i + 0]];
                    float g = SrgbToLinTable[src[i + 1]];
                    float b = SrgbToLinTable[src[i + 2]];
                    float a = src[i + 3] / 255f;

                    if (lay != null)
                    {
                        int lx = (x * lw) / w, ly = (y * lh) / h;
                        int li = (ly * lw + lx) * 4;
                        float mR = SrgbToLinTable[lay[li + 0]]; // Color2 (SecondaryColor_R)
                        float mG = SrgbToLinTable[lay[li + 1]]; // Color1 (PrimaryColor_G)
                        float mB = SrgbToLinTable[lay[li + 2]]; // Color3 (SecondaryColor_B)
                        if (mic.AltColorization)
                        {
                            float luma = (r + g + b) * 0.333f;
                            float maskSum = Math.Clamp((mR + mG + mB) * 2f, 0f, 1f);
                            float tR = mG * (c1R * brG) + mR * (c2R * brR) + mB * (c3R * brB);
                            float tG = mG * (c1G * brG) + mR * (c2G * brR) + mB * (c3G * brB);
                            float tB = mG * (c1B * brG) + mR * (c2B * brR) + mB * (c3B * brB);
                            r = r * (1f - maskSum) + luma * tR;
                            g = g * (1f - maskSum) + luma * tG;
                            b = b * (1f - maskSum) + luma * tB;
                        }
                        else
                        {
                            r += mG * c1R + mR * c2R + mB * c3R;
                            g += mG * c1G + mR * c2G + mB * c3G;
                            b += mG * c1B + mR * c2B + mB * c3B;
                        }
                    }

                    bgra[i + 0] = LinToSrgb(b);
                    bgra[i + 1] = LinToSrgb(g);
                    bgra[i + 2] = LinToSrgb(r);
                    bgra[i + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
                }
            }
            return bgra;
        }
    }

    // Well-known DD1 stat, elemental, and hero-ability Texture2D paths in Startup_INT.upk.
    public static readonly Dictionary<string, string> StatIconPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hero_health"]        = "DunDefUI_HUDIcons.InventoryIcons.player_health",
        ["hero_speed"]         = "DunDefUI_HUDIcons.InventoryIcons.player_speed",
        ["hero_damage"]        = "DunDefUI_HUDIcons.InventoryIcons.player_damage",
        ["hero_casting"]       = "DunDefUI_HUDIcons.InventoryIcons.player_rate",
        ["tower_health"]       = "DunDefUI_HUDIcons.InventoryIcons.defense_health",
        ["tower_speed"]        = "DunDefUI_HUDIcons.InventoryIcons.defense_rate",
        ["tower_damage"]       = "DunDefUI_HUDIcons.InventoryIcons.defense_damage",
        ["tower_range"]        = "DunDefUI_HUDIcons.InventoryIcons.defense_areaOfAffect",
        ["weapon_damage"]      = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_BaseDamage",
        ["weapon_ranged"]      = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_RangedDamage",
        ["weapon_blocking"]    = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_BlockingResistance",
        ["weapon_chargespeed"] = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_ChargeSpeed",
        ["weapon_clipammo"]    = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_ClipAmmo",
        ["weapon_knockback"]   = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_KnockbackBonus",
        ["weapon_projectiles"] = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_NumProjectiles",
        ["weapon_projspeed"]   = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_ProjectileSpeed",
        ["weapon_reload"]      = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_ReloadSpeed",
        ["weapon_shotspersec"] = "DunDefUI_HeroInfo.Textures.EquipmentStatIcon_ShotsPerSecond",
        ["resist_generic"]     = "DunDefUI_HeroInfo.Textures.Stat_Icon_DamageResistance_Generic",
        ["resist_fire"]        = "DunDefUI_HeroInfo.Textures.Stat_Icon_DamageResistance_Fire",
        ["resist_lightning"]   = "DunDefUI_HeroInfo.Textures.Stat_Icon_DamageResistance_Lightning",
        ["resist_poison"]      = "DunDefUI_HeroInfo.Textures.Stat_Icon_DamageResistance_Poison",
        ["mana_icon"]          = "DunDefUI_HeroInfo.Textures.HeroInfo_ManaIcon",
        ["health_heart"]       = "DunDefUI_HeroInfo.Textures.HeroInfo_HealthIcon",

        // Per-hero-class ability icons (square tiles for Hero Viewer)
        ["ability_mage_1"]     = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.mage_manaBomb_square",
        ["ability_mage_2"]     = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.mage_overCharge_square",
        ["ability_squire_1"]   = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.squire_circularSlice_square",
        ["ability_squire_2"]   = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.squire_bloodrage_square",
        ["ability_huntress_1"] = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.hunress_peircingShot_square",
        ["ability_huntress_2"] = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.hunress_invisibility_square",
        ["ability_monk_1"]     = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.monk_playerBoost_square",
        ["ability_monk_2"]     = "DunDefUI_HUDIcons.InventoryIcons.PlayerSpecific.monk_DefenseBoost_square",
        ["ability_guardian_1"] = "Guardian.Abilities.DivineJudgement.Ability_DivineJudgement_square",
        ["ability_guardian_2"] = "Guardian.Abilities.ShieldBash.Ability_ShieldBash_square",
    };

    // Returns the archetype's 11-entry EquipmentStatIcons UPK paths (if any),
    // e.g. Holy Scythe's custom skull damage icon & health-steal icon.
    public static string?[]? GetArchetypeStatIcons(string? archetypePath)
    {
        if (string.IsNullOrWhiteSpace(archetypePath)) return null;
        lock (_gate)
        {
            if (!EnsureLoadedLocked()) return null;
            int archExp0 = FindExportLocked(archetypePath);
            if (archExp0 < 0) return null;
            return GetArchetypeLocked(archExp0)?.StatIconPaths;
        }
    }

    // Renders a standalone Texture2D from Startup_INT.upk by either a logical
    // stat key ("hero_health") or full UPK path. Thread-safe; worker thread only.
    public static byte[]? RenderTextureBgra32(string keyOrPath, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(keyOrPath)) return null;
        string path = StatIconPaths.TryGetValue(keyOrPath, out var mapped) ? mapped : keyOrPath;

        lock (_gate)
        {
            if (!EnsureLoadedLocked()) return null;
            int exp0 = FindExportLocked(path);
            if (exp0 < 0) return null;

            string cls = ClassNameLocked(exp0);
            int texExp0 = -1;
            if (cls == "Texture2D") texExp0 = exp0;
            else if (cls == "MaterialInstanceConstant") texExp0 = GetMicLocked(exp0, 0)?.IconTexExp0 ?? -1;
            else if (cls == "Material") texExp0 = GetMaterialAsMicLocked(exp0)?.IconTexExp0 ?? -1;
            if (texExp0 < 0) return null;

            var tex = GetTextureLocked(texExp0);
            if (tex == null) return null;
            width = tex.Width;
            height = tex.Height;
            return RgbaToBgra(tex.Rgba);
        }
    }

    private static byte[] RgbaToBgra(byte[] rgba)
    {
        byte[] bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i + 0] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i + 0];
            bgra[i + 3] = rgba[i + 3];
        }
        return bgra;
    }

    // Evaluates DunDefPickups.Materials.UI_EquipmentIcon in linear space.
    private static byte[] CompositeIcon(
        DecodedTex icon, DecodedTex? layers, MicInfo mic,
        LinearColorNative primG, LinearColorNative secR,
        LinearColorNative extraMult, float rating)
    {
        int w = icon.Width, h = icon.Height;
        byte[] src = icon.Rgba;
        byte[]? lay = layers?.Rgba;
        int lw = layers?.Width ?? 0, lh = layers?.Height ?? 0;

        float rPow120 = rating > 0f ? MathF.Pow(rating, 1.20f) : 0f;
        float rPow060 = rating > 0f ? MathF.Pow(rating, 0.60f) : 0f;
        // DD1's UI overwrites UI_Opacity=1 and UI_Color=(1,1,1) at draw time;
        // cooked MICs sometimes retain transient fade-out values like 0.0067.
        float multR = extraMult.R;
        float multG = extraMult.G;
        float multB = extraMult.B;

        byte[] bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                float r = SrgbToLinTable[src[i + 0]];
                float g = SrgbToLinTable[src[i + 1]];
                float b = SrgbToLinTable[src[i + 2]];
                float a = src[i + 3] / 255f;

                if (lay != null)
                {
                    int lx = (x * lw) / w, ly = (y * lh) / h;
                    int li = (ly * lw + lx) * 4;
                    float mSec = SrgbToLinTable[lay[li + 0]] * mic.IntensitySec;
                    if (mic.RoboChickenMode)
                    {
                        float mInvPrim = SrgbToLinTable[lay[li + 1]] * mic.IntensityPrim;
                        float mPrim = SrgbToLinTable[lay[li + 2]] * mic.IntensityPrim;
                        r += mSec * secR.R + mPrim * primG.R + mInvPrim * (1f - primG.R);
                        g += mSec * secR.G + mPrim * primG.G + mInvPrim * (1f - primG.G);
                        b += mSec * secR.B + mPrim * primG.B + mInvPrim * (1f - primG.B);
                    }
                    else
                    {
                        float mPrim = SrgbToLinTable[lay[li + 1]] * mic.IntensityPrim;
                        r += mSec * secR.R + mPrim * primG.R;
                        g += mSec * secR.G + mPrim * primG.G;
                        b += mSec * secR.B + mPrim * primG.B;
                    }
                }

                if (rating > 0f)
                {
                    // Clamp lerp alpha to [0, 1] so HDR modded colors don't extrapolate negative.
                    float aR = Math.Clamp(MathF.Pow(MathF.Max(0f, r), 1.25f) * rPow120, 0f, 1f);
                    float aG = Math.Clamp(MathF.Pow(MathF.Max(0f, g), 1.25f) * rPow120, 0f, 1f);
                    float aB = Math.Clamp(MathF.Pow(MathF.Max(0f, b), 1.25f) * rPow120, 0f, 1f);
                    float lR = r + (mic.QualityColor.R - r) * aR;
                    float lG = g + (mic.QualityColor.G - g) * aG;
                    float lB = b + (mic.QualityColor.B - b) * aB;
                    r += (lR * 1.5f) * rPow060;
                    g += (lG * 1.5f) * rPow060;
                    b += (lB * 1.5f) * rPow060;
                }

                r *= multR;
                g *= multG;
                b *= multB;

                bgra[i + 0] = LinToSrgb(b);
                bgra[i + 1] = LinToSrgb(g);
                bgra[i + 2] = LinToSrgb(r);
                bgra[i + 3] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
            }
        }
        return bgra;
    }

    // ── Startup_INT.upk discovery & indexing ─────────────────────

    private static bool EnsureLoadedLocked()
    {
        if (_initialized) return _available;
        _initialized = true;
        _available = false;

        string? dir = _cookedDir ?? DiscoverCookedDir();
        if (string.IsNullOrEmpty(dir)) return false;
        string? upk = FindStartupUpk(dir);
        if (string.IsNullOrEmpty(upk)) return false;

        try
        {
            LoadUpkIndexLocked(upk);
            _cookedDir = dir;
            _upkPath = upk;
            _available = true;
            Base.LogEvent($"Icons: indexed {Path.GetFileName(upk)} ({_byPath.Count} icon assets)");
            return true;
        }
        catch (Exception ex)
        {
            Base.LogEvent($"Icons: failed to index {Path.GetFileName(upk)}: {ex.Message}");
            return false;
        }
    }

    private static string? FindStartupUpk(string cookedDir)
    {
        string intl = Path.Combine(cookedDir, "Startup_INT.upk");
        if (File.Exists(intl)) return intl;
        try
        {
            var any = Directory.GetFiles(cookedDir, "Startup_*.upk");
            return any.Length > 0 ? any[0] : null;
        }
        catch { return null; }
    }

    private static string? DiscoverCookedDir()
    {
        // 1. Running DunDefGame.exe process
        try
        {
            var procs = Process.GetProcessesByName("DunDefGame");
            foreach (var p in procs)
            {
                try
                {
                    string? exe = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string cand = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe)!, "..", "..", "UDKGame", "CookedPCConsole"));
                        if (File.Exists(Path.Combine(cand, "Startup_INT.upk"))) return cand;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        // 2. Steam library folders (reads libraryfolders.vdf + default Steam path)
        var steamRoots = new List<string>();
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string defSteam = Path.Combine(pf86, "Steam");
        if (Directory.Exists(defSteam)) steamRoots.Add(defSteam);

        string vdf = Path.Combine(defSteam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            try
            {
                string text = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                {
                    string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(lib)) steamRoots.Add(lib);
                }
            }
            catch { }
        }

        foreach (string root in steamRoots)
        {
            string cand = Path.Combine(root, "steamapps", "common", "Dungeon Defenders", "UDKGame", "CookedPCConsole");
            if (File.Exists(Path.Combine(cand, "Startup_INT.upk"))) return cand;
        }

        return null;
    }

    private static void LoadUpkIndexLocked(string upkPath)
    {
        using var fs = new FileStream(upkPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);

        uint magic = br.ReadUInt32();
        if (magic != 0x9E2A83C1) throw new InvalidDataException("Not a UE3 package");
        br.ReadUInt16(); br.ReadUInt16(); // ver, lic
        br.ReadInt32(); // totalHeaderSize
        int fl = br.ReadInt32();
        if (fl > 0 && fl < 1024) br.ReadBytes(fl);
        br.ReadUInt32(); // pkgFlags
        int nameCount = br.ReadInt32(), nameOff = br.ReadInt32();
        int expCount = br.ReadInt32(), expOff = br.ReadInt32();
        int impCount = br.ReadInt32(), impOff = br.ReadInt32();
        br.ReadBytes(4 * 5 + 16); // depends, ieGuids, impGuids, expGuids, thumb, guid
        int genCount = br.ReadInt32();
        for (int i = 0; i < genCount; i++) br.ReadBytes(12);
        br.ReadBytes(8); // engineVer, cookerVer
        uint compFlags = br.ReadUInt32();
        int chunkCount = br.ReadInt32();

        byte[] headerBuf;
        int headerBase;
        if (compFlags != 0 && chunkCount > 0)
        {
            _chunks = new Chunk[chunkCount];
            for (int i = 0; i < chunkCount; i++)
                _chunks[i] = new Chunk
                {
                    UncompOff = br.ReadInt32(),
                    UncompSize = br.ReadInt32(),
                    CompOff = br.ReadInt32(),
                    CompSize = br.ReadInt32()
                };
            headerBase = _chunks[0].UncompOff;
            headerBuf = ReadDecompressedChunk(fs, _chunks[0].CompOff);
        }
        else
        {
            _chunks = Array.Empty<Chunk>();
            headerBase = 0;
            int headerLen = Math.Max(nameOff, Math.Max(expOff, impOff)) + expCount * 80;
            fs.Position = 0;
            headerBuf = br.ReadBytes((int)Math.Min(fs.Length, headerLen));
        }

        using var ms = new MemoryStream(headerBuf);
        using var nbr = new BinaryReader(ms);

        ms.Position = nameOff - headerBase;
        _names = new string[nameCount];
        for (int i = 0; i < nameCount; i++)
        {
            int len = nbr.ReadInt32();
            if (len < 0) _names[i] = Encoding.Unicode.GetString(nbr.ReadBytes((-len) * 2)).TrimEnd('\0');
            else if (len > 0) _names[i] = Encoding.ASCII.GetString(nbr.ReadBytes(len)).TrimEnd('\0');
            else _names[i] = "";
            nbr.ReadUInt64();
        }

        ms.Position = impOff - headerBase;
        _imports = new Import[impCount];
        for (int i = 0; i < impCount; i++)
        {
            nbr.ReadInt64(); // pkg
            nbr.ReadInt64(); // cls
            int outer = nbr.ReadInt32();
            int name = nbr.ReadInt32(); nbr.ReadInt32();
            _imports[i] = new Import { OuterIdx = outer, NameIdx = name };
        }

        ms.Position = expOff - headerBase;
        _exports = new Export[expCount];
        for (int i = 0; i < expCount; i++)
        {
            int cls = nbr.ReadInt32(), sup = nbr.ReadInt32(), outer = nbr.ReadInt32();
            int name = nbr.ReadInt32(), nameNum = nbr.ReadInt32();
            int arch = nbr.ReadInt32();
            nbr.ReadInt64(); // objFlags
            int serSize = nbr.ReadInt32(), serOff = nbr.ReadInt32();
            nbr.ReadInt32(); // expFlags
            int netCnt = nbr.ReadInt32();
            if (netCnt > 0) nbr.ReadBytes(netCnt * 4);
            nbr.ReadBytes(20); // guid + pkgFlags
            _exports[i] = new Export
            {
                ClassIdx = cls, SuperIdx = sup, OuterIdx = outer,
                NameIdx = name, NameNum = nameNum, ArchIdx = arch,
                SerialSize = serSize, SerialOff = serOff
            };
        }

        _byPath.Clear();
        _byLeaf.Clear();
        _altColorizationNameIdx = Array.IndexOf(_names, "Alt Colorization Method");
        _supportsColorizationNameIdx = Array.IndexOf(_names, "SupportsColorization");
        for (int i = 0; i < expCount; i++)
        {
            string cls = ClassNameLocked(i);
            if (cls == "MaterialInstanceConstant" || cls == "Material" || cls == "Texture2D" || cls.StartsWith("HeroEquipment", StringComparison.Ordinal))
            {
                string fp = FullPathLocked(i + 1);
                _byPath[fp] = i;
                string leaf = ObjNameLocked(i + 1);
                _byLeaf.TryAdd(leaf, i);
            }
        }
    }

    private static int FindExportLocked(string? path)
    {
        if (string.IsNullOrEmpty(path)) return -1;
        if (_byPath.TryGetValue(path, out int idx)) return idx;
        // Strip leading "Startup_INT." if live memory prefixed the outer package
        int dot = path.IndexOf('.');
        if (dot > 0 && _byPath.TryGetValue(path[(dot + 1)..], out idx)) return idx;
        // Fallback: match by leaf object name (e.g. GenieEyeStaff_Icon_MIC)
        int lastDot = path.LastIndexOf('.');
        string leaf = lastDot >= 0 ? path[(lastDot + 1)..] : path;
        return _byLeaf.TryGetValue(leaf, out idx) ? idx : -1;
    }

    private static string NameOfLocked(int nameIdx, int num)
    {
        if ((uint)nameIdx >= (uint)_names.Length) return "";
        return num > 0 ? _names[nameIdx] + "_" + (num - 1) : _names[nameIdx];
    }

    private static string ObjNameLocked(int idx)
    {
        if (idx == 0) return "None";
        if (idx < 0) return _names[_imports[-idx - 1].NameIdx];
        var e = _exports[idx - 1];
        return NameOfLocked(e.NameIdx, e.NameNum);
    }

    private static string FullPathLocked(int idx)
    {
        var parts = new List<string>(6);
        int cur = idx, guard = 0;
        while (cur != 0 && guard++ < 16)
        {
            parts.Add(ObjNameLocked(cur));
            cur = cur < 0 ? _imports[-cur - 1].OuterIdx : _exports[cur - 1].OuterIdx;
        }
        parts.Reverse();
        return string.Join('.', parts);
    }

    private static string ClassNameLocked(int expIndex0)
    {
        int cls = _exports[expIndex0].ClassIdx;
        return cls == 0 ? "Class" : ObjNameLocked(cls);
    }

    private static byte[] ReadExportBytesLocked(int expIndex0)
    {
        var e = _exports[expIndex0];
        int start = e.SerialOff, size = e.SerialSize;
        if (size <= 0) return Array.Empty<byte>();

        if (_chunks.Length == 0)
        {
            using var fs = new FileStream(_upkPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Position = start;
            byte[] buf = new byte[size];
            fs.ReadExactly(buf);
            return buf;
        }

        byte[] result = new byte[size];
        int copied = 0;
        FileStream? sharedFs = null;
        try
        {
            for (int ci = 0; ci < _chunks.Length; ci++)
            {
                var ch = _chunks[ci];
                if (start + copied >= ch.UncompOff && start + copied < ch.UncompOff + ch.UncompSize)
                {
                    if (!_chunkCache.TryGetValue(ci, out byte[]? dec))
                    {
                        sharedFs ??= new FileStream(_upkPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        dec = ReadDecompressedChunk(sharedFs, ch.CompOff);
                        if (_chunkCache.Count >= MaxCachedChunks && _chunkLru.First != null)
                        {
                            _chunkCache.Remove(_chunkLru.First.Value);
                            _chunkLru.RemoveFirst();
                        }
                        _chunkCache[ci] = dec;
                        _chunkLru.AddLast(ci);
                    }
                    int offInCh = (start + copied) - ch.UncompOff;
                    int take = Math.Min(size - copied, ch.UncompSize - offInCh);
                    Buffer.BlockCopy(dec, offInCh, result, copied, take);
                    copied += take;
                    if (copied >= size) break;
                }
            }
        }
        finally { sharedFs?.Dispose(); }
        return result;
    }

    // ── Property readers (Archetype, MIC, Texture2D) ─────────────

    private static ArchetypeIconInfo? GetArchetypeLocked(int exp0)
    {
        if (_archCache.TryGetValue(exp0, out var cached)) return cached;
        var info = new ArchetypeIconInfo();

        // Walk archetype chain from root down so child overrides parent.
        var chain = new List<int>();
        int cur = exp0, guard = 0;
        while (cur >= 0 && guard++ < 8)
        {
            chain.Add(cur);
            int archRef = _exports[cur].ArchIdx;
            cur = archRef > 0 ? archRef - 1 : -1;
        }
        chain.Reverse();

        foreach (int idx in chain)
        {
            byte[] data = ReadExportBytesLocked(idx);
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms);
            if (ms.Length < 8) continue;
            br.ReadInt32(); // NetIndex
            while (ms.Position + 8 <= ms.Length)
            {
                string prop = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                if (prop == "None") break;
                string type = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                int size = br.ReadInt32();
                br.ReadInt32(); // arrIdx
                if (type == "StructProperty")
                {
                    string sn = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                    long end = ms.Position + size;
                    if (sn == "LinearColor" && size == 16)
                    {
                        var c = new LinearColorNative { R = br.ReadSingle(), G = br.ReadSingle(), B = br.ReadSingle(), A = br.ReadSingle() };
                        if (prop == "IconColorAddPrimary") info.IconAddPrim = c;
                        else if (prop == "IconColorAddSecondary") info.IconAddSec = c;
                        else if (prop == "ExtraEquipmentColorMultiplier") info.ExtraMult = c;
                    }
                    ms.Position = end;
                }
                else if (type == "BoolProperty")
                {
                    bool v = br.ReadByte() != 0;
                    if (prop == "UseColorSets") info.UseColorSets = v;
                    else if (prop == "bIconUseEquipmentRating") info.IconUseRating = v;
                }
                else if (type == "ByteProperty") { br.ReadInt64(); ms.Position += size; }
                else if (type == "FloatProperty")
                {
                    float f = br.ReadSingle();
                    if (prop == "IconColorMultPrimary") info.IconMultPrim = f;
                    else if (prop == "IconColorMultSecondary") info.IconMultSec = f;
                }
                else if (type == "ObjectProperty")
                {
                    int o = br.ReadInt32();
                    if (prop == "EquipmentIconMat" && o > 0) info.IconMatExp0 = o - 1;
                }
                else if (type == "ArrayProperty" && prop == "EquipmentStatIcons")
                {
                    long end = ms.Position + size;
                    int cnt = br.ReadInt32();
                    if (cnt > 0 && cnt <= 32 && ms.Position + cnt * 4 <= end)
                    {
                        var arr = new string?[cnt];
                        for (int k = 0; k < cnt; k++)
                        {
                            int o = br.ReadInt32();
                            if (o > 0) arr[k] = FullPathLocked(o);
                        }
                        info.StatIconPaths = arr;
                    }
                    ms.Position = end;
                }
                else if (type == "ArrayProperty" && (prop == "PrimaryColorSets" || prop == "SecondaryColorSets"))
                {
                    long end = ms.Position + size;
                    int cnt = br.ReadInt32();
                    if (cnt > 0 && cnt <= 256 && ms.Position + cnt * 16 <= end)
                    {
                        var arr = new LinearColorNative[cnt];
                        for (int k = 0; k < cnt; k++)
                            arr[k] = new LinearColorNative { R = br.ReadSingle(), G = br.ReadSingle(), B = br.ReadSingle(), A = br.ReadSingle() };
                        if (prop == "PrimaryColorSets") info.PrimarySets = arr;
                        else info.SecondarySets = arr;
                    }
                    ms.Position = end;
                }
                else ms.Position += size;
            }
        }

        _archCache[exp0] = info;
        return info;
    }

    private static MicInfo? GetMicLocked(int exp0, int depth)
    {
        if (depth > 4) return null;
        if (_micCache.TryGetValue(exp0, out var cached)) return cached;

        byte[] data = ReadExportBytesLocked(exp0);
        int parentExp0 = -1;
        int parentMatExp0 = -1;
        // First pass: see if Parent is another MIC or a Material so we inherit its defaults first.
        var mic = new MicInfo();
        using (var ms = new MemoryStream(data))
        using (var br = new BinaryReader(ms))
        {
            if (ms.Length < 8) return null;
            br.ReadInt32();
            while (ms.Position + 8 <= ms.Length)
            {
                string prop = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                if (prop == "None") break;
                string type = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                int size = br.ReadInt32(); br.ReadInt32();
                if (type == "StructProperty" || type == "ByteProperty") { br.ReadInt64(); ms.Position += size; }
                else if (type == "BoolProperty") br.ReadByte();
                else if (type == "ObjectProperty")
                {
                    int o = br.ReadInt32();
                    if (prop == "Parent" && o > 0)
                    {
                        string pCls = ClassNameLocked(o - 1);
                        if (pCls == "MaterialInstanceConstant") parentExp0 = o - 1;
                        else if (pCls == "Material") parentMatExp0 = o - 1;
                    }
                }
                else ms.Position += size;
            }
        }

        if (parentExp0 >= 0)
        {
            var parentMic = GetMicLocked(parentExp0, depth + 1);
            if (parentMic != null)
            {
                mic.IconTexExp0 = parentMic.IconTexExp0;
                mic.ColorLayersTexExp0 = parentMic.ColorLayersTexExp0;
                mic.IntensityPrim = parentMic.IntensityPrim;
                mic.IntensitySec = parentMic.IntensitySec;
                mic.Rating = parentMic.Rating;
                mic.PrimaryG = parentMic.PrimaryG;
                mic.SecondaryR = parentMic.SecondaryR;
                mic.SecondaryB = parentMic.SecondaryB;
                mic.ColorBrightness = parentMic.ColorBrightness;
                mic.QualityColor = parentMic.QualityColor;
                mic.ExtraMult = parentMic.ExtraMult;
                mic.RoboChickenMode = parentMic.RoboChickenMode;
                mic.AltColorization = parentMic.AltColorization;
                mic.SupportsColorization = parentMic.SupportsColorization;
            }
        }
        else if (parentMatExp0 >= 0)
        {
            // Defer inheriting parent Material textures until after reading this MIC's
            // own TextureParameterValues: a MIC that overrides EquipmentIcon without
            // EquipmentIconColorLayers (e.g. armor) must NOT inherit UI_EquipmentIcon's
            // placeholder leather_boots_Icon as its color mask.
            var matDefaults = GetMaterialAsMicLocked(parentMatExp0);
            if (matDefaults != null) mic.RoboChickenMode = matDefaults.RoboChickenMode;
        }

        using (var ms = new MemoryStream(data))
        using (var br = new BinaryReader(ms))
        {
            br.ReadInt32();
            while (ms.Position + 8 <= ms.Length)
            {
                string prop = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                if (prop == "None") break;
                string type = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                int size = br.ReadInt32(); br.ReadInt32();
                if (type == "StructProperty" || type == "ByteProperty") { br.ReadInt64(); ms.Position += size; }
                else if (type == "BoolProperty") br.ReadByte();
                else if (type == "ArrayProperty" &&
                         (prop == "TextureParameterValues" || prop == "ScalarParameterValues" || prop == "VectorParameterValues"))
                {
                    long end = ms.Position + size;
                    int cnt = br.ReadInt32();
                    for (int k = 0; k < cnt && ms.Position < end; k++)
                    {
                        string pName = ""; int pObj = 0; float pFloat = 0f; LinearColorNative pCol = default;
                        while (ms.Position + 8 <= end)
                        {
                            string sp = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                            if (sp == "None") break;
                            string st = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                            int ss = br.ReadInt32(); br.ReadInt32();
                            if (st == "NameProperty") { string v = NameOfLocked(br.ReadInt32(), br.ReadInt32()); if (sp == "ParameterName") pName = v; }
                            else if (st == "ObjectProperty") { int o = br.ReadInt32(); if (sp == "ParameterValue") pObj = o; }
                            else if (st == "FloatProperty") { float f = br.ReadSingle(); if (sp == "ParameterValue") pFloat = f; }
                            else if (st == "StructProperty")
                            {
                                string sn = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                                if (sn == "LinearColor" && ss == 16)
                                    pCol = new LinearColorNative { R = br.ReadSingle(), G = br.ReadSingle(), B = br.ReadSingle(), A = br.ReadSingle() };
                                else ms.Position += ss;
                            }
                            else if (st == "BoolProperty") br.ReadByte();
                            else if (st == "ByteProperty") { br.ReadInt64(); ms.Position += ss; }
                            else ms.Position += ss;
                        }
                        if (prop == "TextureParameterValues")
                        {
                            if ((pName == "EquipmentIcon" || pName == "Color_Base") && pObj > 0) mic.IconTexExp0 = pObj - 1;
                            else if ((pName == "EquipmentIconColorLayers" || pName == "Color_Channels") && pObj > 0) mic.ColorLayersTexExp0 = pObj - 1;
                            else if (mic.IconTexExp0 < 0 && pObj > 0 && ClassNameLocked(pObj - 1) == "Texture2D") mic.IconTexExp0 = pObj - 1;
                        }
                        else if (prop == "ScalarParameterValues")
                        {
                            if (pName == "Intensity_PrimaryColor_G") mic.IntensityPrim = pFloat;
                            else if (pName == "Intensity_SecondaryColor_R") mic.IntensitySec = pFloat;
                            else if (pName == "EquipmentRating") mic.Rating = pFloat;
                        }
                        else if (prop == "VectorParameterValues")
                        {
                            if (pName == "PrimaryColor_G") mic.PrimaryG = pCol;
                            else if (pName == "SecondaryColor_R") mic.SecondaryR = pCol;
                            else if (pName == "SecondaryColor_B") mic.SecondaryB = pCol;
                            else if (pName == "ColorBrightness") mic.ColorBrightness = pCol;
                            else if (pName == "EquipmentQualityColor") mic.QualityColor = pCol;
                            else if (pName == "ExtraEquipmentColorMultiplier") mic.ExtraMult = pCol;
                        }
                    }
                    ms.Position = end;
                }
                else ms.Position += size;
            }

            // If this MIC didn't override EquipmentIcon at all (e.g. RoboChicken_Familiar_Icon_MIC),
            // inherit both textures from its parent Material's expression graph.
            if (mic.IconTexExp0 < 0 && parentMatExp0 >= 0)
            {
                var matDefaults = GetMaterialAsMicLocked(parentMatExp0);
                if (matDefaults != null)
                {
                    mic.IconTexExp0 = matDefaults.IconTexExp0;
                    if (mic.ColorLayersTexExp0 < 0) mic.ColorLayersTexExp0 = matDefaults.ColorLayersTexExp0;
                }
            }

            // Check FStaticParameterSet binary tail for static switch overrides.
            if (_altColorizationNameIdx >= 0 || _supportsColorizationNameIdx >= 0)
            {
                int tailStart = (int)ms.Position;
                for (int p = tailStart; p + 16 <= data.Length; p += 4)
                {
                    int nIdx = BitConverter.ToInt32(data, p);
                    if (BitConverter.ToInt32(data, p + 4) != 0 || BitConverter.ToInt32(data, p + 12) == 0)
                        continue;
                    if (nIdx == _altColorizationNameIdx)
                        mic.AltColorization = BitConverter.ToInt32(data, p + 8) != 0;
                    else if (nIdx == _supportsColorizationNameIdx)
                        mic.SupportsColorization = BitConverter.ToInt32(data, p + 8) != 0;
                }
            }
        }

        _micCache[exp0] = mic;
        return mic;
    }

    // Reads default EquipmentIcon / EquipmentIconColorLayers textures from a
    // parent UMaterial's expression graph (needed for custom-parent MICs like
    // RoboChicken_Familiar_Icon_MIC whose textures aren't overridden on the MIC).
    private static MicInfo? GetMaterialAsMicLocked(int matExp0)
    {
        if (_micCache.TryGetValue(matExp0, out var cached)) return cached;
        var mic = new MicInfo
        {
            RoboChickenMode = ObjNameLocked(matExp0 + 1).Equals("UI_EquipmentIcon_RoboChicken", StringComparison.OrdinalIgnoreCase)
        };
        try
        {
            byte[] data = ReadExportBytesLocked(matExp0);
            var exprs = new List<int>();
            using (var ms = new MemoryStream(data))
            using (var br = new BinaryReader(ms))
            {
                if (ms.Length >= 8)
                {
                    br.ReadInt32();
                    while (ms.Position + 8 <= ms.Length)
                    {
                        string prop = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                        if (prop == "None") break;
                        string type = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                        int size = br.ReadInt32(); br.ReadInt32();
                        if (type == "StructProperty" || type == "ByteProperty") { br.ReadInt64(); ms.Position += size; }
                        else if (type == "BoolProperty") br.ReadByte();
                        else if (type == "ArrayProperty" && prop == "Expressions")
                        {
                            long end = ms.Position + size;
                            int cnt = br.ReadInt32();
                            for (int i = 0; i < cnt && ms.Position + 4 <= end; i++) exprs.Add(br.ReadInt32());
                            ms.Position = end;
                        }
                        else ms.Position += size;
                    }
                }
            }

            int fallbackTex = -1;
            foreach (int eid in exprs)
            {
                if (eid <= 0) continue;
                string eCls = ClassNameLocked(eid - 1);
                if (!eCls.Contains("TextureSample", StringComparison.Ordinal)) continue;
                byte[] ed = ReadExportBytesLocked(eid - 1);
                string pName = ""; int texObj = 0;
                using var ems = new MemoryStream(ed);
                using var ebr = new BinaryReader(ems);
                if (ems.Length < 8) continue;
                ebr.ReadInt32();
                while (ems.Position + 8 <= ems.Length)
                {
                    string ep = NameOfLocked(ebr.ReadInt32(), ebr.ReadInt32());
                    if (ep == "None") break;
                    string et = NameOfLocked(ebr.ReadInt32(), ebr.ReadInt32());
                    int esz = ebr.ReadInt32(); ebr.ReadInt32();
                    if (et == "StructProperty" || et == "ByteProperty") { ebr.ReadInt64(); ems.Position += esz; }
                    else if (et == "BoolProperty") ebr.ReadByte();
                    else if (et == "NameProperty") { string v = NameOfLocked(ebr.ReadInt32(), ebr.ReadInt32()); if (ep == "ParameterName") pName = v; }
                    else if (et == "ObjectProperty") { int o = ebr.ReadInt32(); if (ep == "Texture") texObj = o; }
                    else ems.Position += esz;
                }
                if (texObj > 0 && ClassNameLocked(texObj - 1) == "Texture2D")
                {
                    if (pName == "EquipmentIcon") mic.IconTexExp0 = texObj - 1;
                    else if (pName == "EquipmentIconColorLayers") mic.ColorLayersTexExp0 = texObj - 1;
                    else if (fallbackTex < 0) fallbackTex = texObj - 1;
                }
            }
            if (mic.IconTexExp0 < 0) mic.IconTexExp0 = fallbackTex;
        }
        catch { }

        _micCache[matExp0] = mic;
        return mic;
    }

    private static DecodedTex? GetTextureLocked(int texExp0)
    {
        if (_texCache.TryGetValue(texExp0, out var cached)) return cached;

        DecodedTex? result = null;
        try
        {
            byte[] data = ReadExportBytesLocked(texExp0);
            string fmt = "PF_DXT5";
            string tfcName = "";
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms);
            br.ReadInt32(); // NetIndex
            while (ms.Position + 8 <= ms.Length)
            {
                string prop = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                if (prop == "None") break;
                string type = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                int size = br.ReadInt32(); br.ReadInt32();
                if (type == "StructProperty") { br.ReadInt64(); ms.Position += size; }
                else if (type == "BoolProperty") br.ReadByte();
                else if (type == "ByteProperty")
                {
                    br.ReadInt64();
                    if (size == 8) { string v = NameOfLocked(br.ReadInt32(), br.ReadInt32()); if (prop == "Format") fmt = v; }
                    else br.ReadByte();
                }
                else if (type == "NameProperty")
                {
                    string v = NameOfLocked(br.ReadInt32(), br.ReadInt32());
                    if (prop == "TextureFileCacheName") tfcName = v;
                }
                else ms.Position += size;
            }

            // SourceArt FUntypedBulkData
            int sf = br.ReadInt32(); br.ReadInt32(); int sd = br.ReadInt32(); br.ReadInt32();
            if ((sf & 0x20) == 0 && (sf & 0x01) == 0 && sd > 0) ms.Position += sd;

            int mc = br.ReadInt32();
            for (int m = 0; m < mc && m < 16 && ms.Position + 24 <= ms.Length; m++)
            {
                int bf = br.ReadInt32();
                int bElem = br.ReadInt32();
                int bDisk = br.ReadInt32();
                int bOff = br.ReadInt32();
                bool unused = (bf & 0x20) != 0;
                bool external = (bf & 0x01) != 0;
                bool lzo = (bf & 0x10) != 0;

                byte[]? mipBytes = null;
                if (!unused && !external && bDisk > 0 && ms.Position + bDisk <= ms.Length)
                {
                    mipBytes = br.ReadBytes(bDisk);
                }
                int sx = br.ReadInt32(), sy = br.ReadInt32();

                if (!unused && external && bDisk > 0 && !string.IsNullOrEmpty(tfcName) && _cookedDir != null)
                {
                    string tfcPath = Path.Combine(_cookedDir, tfcName + ".tfc");
                    if (File.Exists(tfcPath))
                    {
                        using var tfs = new FileStream(tfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        mipBytes = lzo ? ReadDecompressedChunk(tfs, bOff) : ReadRawSlice(tfs, bOff, bDisk);
                    }
                }

                if (mipBytes != null && sx > 0 && sy > 0 && sx <= 1024 && sy <= 1024)
                {
                    byte[]? rgba = DecodeTextureRgba(mipBytes, sx, sy, fmt);
                    if (rgba != null)
                    {
                        result = new DecodedTex { Width = sx, Height = sy, Rgba = rgba };
                        break;
                    }
                }
            }
        }
        catch { result = null; }

        if (_texCache.Count >= MaxCachedTextures && _texLru.First != null)
        {
            _texCache.Remove(_texLru.First.Value);
            _texLru.RemoveFirst();
        }
        _texCache[texExp0] = result;
        _texLru.AddLast(texExp0);
        return result;
    }

    private static byte[] ReadRawSlice(FileStream fs, long off, int len)
    {
        fs.Position = off;
        byte[] buf = new byte[len];
        fs.ReadExactly(buf);
        return buf;
    }

    // ── Pure-C# LZO1X Decompressor (UE3 COMPRESS_LZO) ────────────

    private static byte[] ReadDecompressedChunk(FileStream fs, long compOffset)
    {
        fs.Position = compOffset;
        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        uint magic = br.ReadUInt32();
        if (magic != 0x9E2A83C1) throw new InvalidDataException("Bad UE3 chunk magic");
        int blockSize = br.ReadInt32();
        br.ReadInt32(); // totalComp
        int totalUncomp = br.ReadInt32();
        int numBlocks = (totalUncomp + blockSize - 1) / blockSize;
        int[] bComp = new int[numBlocks], bUncomp = new int[numBlocks];
        for (int i = 0; i < numBlocks; i++) { bComp[i] = br.ReadInt32(); bUncomp[i] = br.ReadInt32(); }
        byte[] outBuf = new byte[totalUncomp];
        int outPos = 0;
        for (int i = 0; i < numBlocks; i++)
        {
            byte[] cBuf = br.ReadBytes(bComp[i]);
            int n = Lzo1xDecompress(cBuf, 0, outBuf, outPos);
            if (n != bUncomp[i]) throw new InvalidDataException("LZO block size mismatch");
            outPos += n;
        }
        return outBuf;
    }

    private static int Lzo1xDecompress(byte[] src, int srcOff, byte[] dst, int dstOff)
    {
        int ip = srcOff, op = dstOff, t;
        if (src[ip] > 17)
        {
            t = src[ip++] - 17;
            if (t < 4) goto match_next;
            do { dst[op++] = src[ip++]; } while (--t > 0);
            goto first_literal_run;
        }
    outer_loop:
        t = src[ip++];
        if (t >= 16) goto match;
        if (t == 0) { while (src[ip] == 0) { t += 255; ip++; } t += 15 + src[ip++]; }
        dst[op++] = src[ip++]; dst[op++] = src[ip++]; dst[op++] = src[ip++];
        do { dst[op++] = src[ip++]; } while (--t > 0);
    first_literal_run:
        t = src[ip++];
        if (t >= 16) goto match;
        {
            int m = op - (1 + 0x0800) - (t >> 2) - (src[ip++] << 2);
            dst[op++] = dst[m++]; dst[op++] = dst[m++]; dst[op++] = dst[m++];
        }
        goto match_done;
    match:
        if (t >= 64)
        {
            int m = op - 1 - ((t >> 2) & 7) - (src[ip++] << 3);
            t = (t >> 5) - 1;
            dst[op++] = dst[m++]; dst[op++] = dst[m++];
            do { dst[op++] = dst[m++]; } while (--t > 0);
        }
        else if (t >= 32)
        {
            t &= 31;
            if (t == 0) { while (src[ip] == 0) { t += 255; ip++; } t += 31 + src[ip++]; }
            int m = op - 1 - ((src[ip] >> 2) + (src[ip + 1] << 6)); ip += 2;
            dst[op++] = dst[m++]; dst[op++] = dst[m++];
            do { dst[op++] = dst[m++]; } while (--t > 0);
        }
        else if (t >= 16)
        {
            int m = op - ((t & 8) << 11);
            t &= 7;
            if (t == 0) { while (src[ip] == 0) { t += 255; ip++; } t += 7 + src[ip++]; }
            m -= (src[ip] >> 2) + (src[ip + 1] << 6); ip += 2;
            if (m == op) return op - dstOff;
            m -= 0x4000;
            dst[op++] = dst[m++]; dst[op++] = dst[m++];
            do { dst[op++] = dst[m++]; } while (--t > 0);
        }
        else
        {
            int m = op - 1 - (t >> 2) - (src[ip++] << 2);
            dst[op++] = dst[m++]; dst[op++] = dst[m++];
        }
    match_done:
        t = src[ip - 2] & 3;
        if (t == 0) goto outer_loop;
    match_next:
        dst[op++] = src[ip++];
        if (t > 1) { dst[op++] = src[ip++]; if (t > 2) dst[op++] = src[ip++]; }
        t = src[ip++];
        goto match;
    }

    // ── Pure-C# DXT1 / DXT5 / A8R8G8B8 Decoder (returns RGBA8) ───

    private static void DecodeRgb565(ushort c, out byte r, out byte g, out byte b)
    {
        r = (byte)(((c >> 11) & 31) * 255 / 31);
        g = (byte)(((c >> 5) & 63) * 255 / 63);
        b = (byte)((c & 31) * 255 / 31);
    }

    private static byte[]? DecodeTextureRgba(byte[] raw, int w, int h, string fmt)
    {
        byte[] rgba = new byte[w * h * 4];
        if (fmt == "PF_A8R8G8B8")
        {
            if (raw.Length < w * h * 4) return null;
            for (int i = 0; i < w * h; i++)
            {
                rgba[i * 4 + 0] = raw[i * 4 + 2];
                rgba[i * 4 + 1] = raw[i * 4 + 1];
                rgba[i * 4 + 2] = raw[i * 4 + 0];
                rgba[i * 4 + 3] = raw[i * 4 + 3];
            }
            return rgba;
        }
        if (fmt != "PF_DXT1" && fmt != "PF_DXT5") return null;

        bool dxt5 = fmt == "PF_DXT5";
        int blockSize = dxt5 ? 16 : 8;
        int bxCount = Math.Max(1, (w + 3) / 4);
        int byCount = Math.Max(1, (h + 3) / 4);
        if (raw.Length < bxCount * byCount * blockSize) return null;

        Span<byte> cr = stackalloc byte[4], cg = stackalloc byte[4], cb = stackalloc byte[4], ca = stackalloc byte[4];
        Span<byte> alphas = stackalloc byte[8];

        int off = 0;
        for (int by = 0; by < byCount; by++)
        {
            for (int bx = 0; bx < bxCount; bx++)
            {
                ulong aBits = 0;
                if (dxt5)
                {
                    byte a0 = raw[off], a1 = raw[off + 1];
                    alphas[0] = a0; alphas[1] = a1;
                    if (a0 > a1)
                    {
                        for (int k = 1; k <= 6; k++) alphas[k + 1] = (byte)(((7 - k) * a0 + k * a1) / 7);
                    }
                    else
                    {
                        for (int k = 1; k <= 4; k++) alphas[k + 1] = (byte)(((5 - k) * a0 + k * a1) / 5);
                        alphas[6] = 0; alphas[7] = 255;
                    }
                    aBits = raw[off + 2] | ((ulong)raw[off + 3] << 8) | ((ulong)raw[off + 4] << 16)
                          | ((ulong)raw[off + 5] << 24) | ((ulong)raw[off + 6] << 32) | ((ulong)raw[off + 7] << 40);
                }
                int cOff = dxt5 ? off + 8 : off;
                ushort c0 = (ushort)(raw[cOff] | (raw[cOff + 1] << 8));
                ushort c1 = (ushort)(raw[cOff + 2] | (raw[cOff + 3] << 8));
                uint cBits = (uint)(raw[cOff + 4] | (raw[cOff + 5] << 8) | (raw[cOff + 6] << 16) | (raw[cOff + 7] << 24));
                DecodeRgb565(c0, out cr[0], out cg[0], out cb[0]); ca[0] = 255;
                DecodeRgb565(c1, out cr[1], out cg[1], out cb[1]); ca[1] = 255;
                if (dxt5 || c0 > c1)
                {
                    cr[2] = (byte)((2 * cr[0] + cr[1]) / 3); cg[2] = (byte)((2 * cg[0] + cg[1]) / 3); cb[2] = (byte)((2 * cb[0] + cb[1]) / 3); ca[2] = 255;
                    cr[3] = (byte)((cr[0] + 2 * cr[1]) / 3); cg[3] = (byte)((cg[0] + 2 * cg[1]) / 3); cb[3] = (byte)((cb[0] + 2 * cb[1]) / 3); ca[3] = 255;
                }
                else
                {
                    cr[2] = (byte)((cr[0] + cr[1]) / 2); cg[2] = (byte)((cg[0] + cg[1]) / 2); cb[2] = (byte)((cb[0] + cb[1]) / 2); ca[2] = 255;
                    cr[3] = 0; cg[3] = 0; cb[3] = 0; ca[3] = 0;
                }
                for (int py = 0; py < 4; py++)
                {
                    int y = by * 4 + py; if (y >= h) continue;
                    for (int px = 0; px < 4; px++)
                    {
                        int x = bx * 4 + px; if (x >= w) continue;
                        int pi = py * 4 + px;
                        int ci = (int)((cBits >> (pi * 2)) & 3);
                        byte a = dxt5 ? alphas[(int)((aBits >> (pi * 3)) & 7)] : ca[ci];
                        int dst = (y * w + x) * 4;
                        rgba[dst + 0] = cr[ci]; rgba[dst + 1] = cg[ci]; rgba[dst + 2] = cb[ci]; rgba[dst + 3] = a;
                    }
                }
                off += blockSize;
            }
        }
        return rgba;
    }
}
