using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Modinator.Behaviors;

// Shared, zero-duplication cache for DD1 stat, elemental, and hero-ability
// icons loaded directly from Startup_INT.upk. Each icon is decoded once into
// a frozen BitmapSource / ImageBrush and shared by reference across every view.
//
// XAML usage: <Image beh:GameIcon.Key="hero_health" Width="22" Height="22" ... />
public static class GameIcon
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key",
        typeof(string),
        typeof(GameIcon),
        new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject obj) => (string?)obj.GetValue(KeyProperty);
    public static void SetKey(DependencyObject obj, string? value) => obj.SetValue(KeyProperty, value);

    private static readonly object _gate = new();
    private static readonly Dictionary<string, BitmapSource?> _bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageBrush?> _brushes = new(StringComparer.OrdinalIgnoreCase);

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Image img && e.NewValue is string key && !string.IsNullOrWhiteSpace(key))
            BindImage(img, key);
    }

    public static string NormalizeKey(string keyOrPath) => keyOrPath?.Trim() ?? "";

    public static BitmapSource? GetOrLoadBitmap(string keyOrPath)
    {
        string key = NormalizeKey(keyOrPath);
        if (key.Length == 0) return null;

        lock (_gate)
        {
            if (_bitmaps.TryGetValue(key, out var cached)) return cached;
        }

        BitmapSource? bmp = null;
        try
        {
            byte[]? bgra = UpkIconStore.RenderTextureBgra32(key, out int w, out int h);
            if (bgra != null && w > 0 && h > 0)
            {
                var created = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
                created.Freeze();
                bmp = created;
            }
        }
        catch { bmp = null; }

        lock (_gate)
        {
            // Only cache misses when Startup_INT.upk is actually loaded, so
            // icons still resolve once the game path is discovered on attach.
            if ((bmp != null || UpkIconStore.IsAvailable) && !_bitmaps.ContainsKey(key))
                _bitmaps[key] = bmp;
            return bmp;
        }
    }

    public static ImageBrush? GetOrLoadBrush(string keyOrPath)
    {
        string key = NormalizeKey(keyOrPath);
        if (key.Length == 0) return null;

        lock (_gate)
        {
            if (_brushes.TryGetValue(key, out var cached)) return cached;
        }

        var bmp = GetOrLoadBitmap(key);
        ImageBrush? brush = null;
        if (bmp != null)
        {
            brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
        }

        lock (_gate)
        {
            if (!_brushes.ContainsKey(key)) _brushes[key] = brush;
            return _brushes[key];
        }
    }

    public static void BindImage(Image img, string? keyOrPath, string? fallbackKey = null)
    {
        if (string.IsNullOrWhiteSpace(keyOrPath)) keyOrPath = fallbackKey;
        if (string.IsNullOrWhiteSpace(keyOrPath)) return;
        string key = NormalizeKey(keyOrPath);
        lock (_gate)
        {
            if (_bitmaps.TryGetValue(key, out var cached) && cached != null)
            {
                img.Source = cached;
                return;
            }
        }

        _ = Task.Run(() => GetOrLoadBitmap(key) ?? (!string.IsNullOrWhiteSpace(fallbackKey) ? GetOrLoadBitmap(fallbackKey) : null)).ContinueWith(t =>
        {
            var bmp = t.IsCompletedSuccessfully ? t.Result : null;
            img.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (bmp != null)
                {
                    img.Source = bmp;
                    img.Visibility = Visibility.Visible;
                }
                else if (img.Source == null)
                {
                    img.Visibility = Visibility.Collapsed;
                }
            });
        }, TaskScheduler.Default);
    }

    public static void BindBackground(Border border, string? keyOrPath)
    {
        if (string.IsNullOrWhiteSpace(keyOrPath)) return;
        string key = NormalizeKey(keyOrPath);
        lock (_gate)
        {
            if (_brushes.TryGetValue(key, out var cached))
            {
                if (cached != null) border.Background = cached;
                return;
            }
        }

        _ = Task.Run(() => GetOrLoadBrush(key)).ContinueWith(t =>
        {
            var brush = t.IsCompletedSuccessfully ? t.Result : null;
            border.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (brush != null)
                {
                    border.Background = brush;
                    border.Visibility = Visibility.Visible;
                }
                else if (border.Background == null)
                {
                    border.Visibility = Visibility.Collapsed;
                }
            });
        }, TaskScheduler.Default);
    }

    public static void BindArchetypeStatImage(Image img, string? archetypePath, int eqsIndex, string fallbackKey)
    {
        if (string.IsNullOrWhiteSpace(archetypePath) || eqsIndex < 0)
        {
            BindImage(img, fallbackKey);
            return;
        }

        _ = Task.Run(() =>
        {
            var custom = UpkIconStore.GetArchetypeStatIcons(archetypePath);
            string key = (custom != null && eqsIndex < custom.Length && !string.IsNullOrEmpty(custom[eqsIndex]))
                ? custom[eqsIndex]!
                : fallbackKey;
            return GetOrLoadBitmap(key) ?? GetOrLoadBitmap(fallbackKey);
        }).ContinueWith(t =>
        {
            var bmp = t.IsCompletedSuccessfully ? t.Result : null;
            img.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (bmp != null)
                {
                    img.Source = bmp;
                    img.Visibility = Visibility.Visible;
                }
                else if (img.Source == null)
                {
                    img.Visibility = Visibility.Collapsed;
                }
            });
        }, TaskScheduler.Default);
    }

    public static void BindArchetypeStatBackground(Border border, string? archetypePath, int eqsIndex, string fallbackKey)
    {
        if (string.IsNullOrWhiteSpace(archetypePath) || eqsIndex < 0)
        {
            BindBackground(border, fallbackKey);
            return;
        }

        _ = Task.Run(() =>
        {
            var custom = UpkIconStore.GetArchetypeStatIcons(archetypePath);
            string key = (custom != null && eqsIndex < custom.Length && !string.IsNullOrEmpty(custom[eqsIndex]))
                ? custom[eqsIndex]!
                : fallbackKey;
            return GetOrLoadBrush(key) ?? GetOrLoadBrush(fallbackKey);
        }).ContinueWith(t =>
        {
            var brush = t.IsCompletedSuccessfully ? t.Result : null;
            border.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (brush != null)
                {
                    border.Background = brush;
                    border.Visibility = Visibility.Visible;
                }
                else if (border.Background == null)
                {
                    border.Visibility = Visibility.Collapsed;
                }
            });
        }, TaskScheduler.Default);
    }

    public static void BindFill(Shape shape, string? keyOrPath)
    {
        if (string.IsNullOrWhiteSpace(keyOrPath)) return;
        string key = NormalizeKey(keyOrPath);
        lock (_gate)
        {
            if (_brushes.TryGetValue(key, out var cached))
            {
                if (cached != null) shape.Fill = cached;
                return;
            }
        }

        _ = Task.Run(() => GetOrLoadBrush(key)).ContinueWith(t =>
        {
            var brush = t.IsCompletedSuccessfully ? t.Result : null;
            if (brush == null) return;
            shape.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                shape.Fill = brush;
            });
        }, TaskScheduler.Default);
    }

    public static (string ability1, string ability2) HeroAbilityKeys(string? heroClass)
    {
        if (string.IsNullOrWhiteSpace(heroClass)) return ("mana_icon", "mana_icon");
        if (heroClass.Contains("Apprentice", StringComparison.OrdinalIgnoreCase) ||
            heroClass.Contains("Adept", StringComparison.OrdinalIgnoreCase) ||
            heroClass.Contains("Mage", StringComparison.OrdinalIgnoreCase))
            return ("ability_mage_1", "ability_mage_2");
        if (heroClass.Contains("Squire", StringComparison.OrdinalIgnoreCase) ||
            heroClass.Contains("Countess", StringComparison.OrdinalIgnoreCase))
            return ("ability_squire_1", "ability_squire_2");
        if (heroClass.Contains("Huntress", StringComparison.OrdinalIgnoreCase) ||
            heroClass.Contains("Ranger", StringComparison.OrdinalIgnoreCase))
            return ("ability_huntress_1", "ability_huntress_2");
        if (heroClass.Contains("Monk", StringComparison.OrdinalIgnoreCase) ||
            heroClass.Contains("Initiate", StringComparison.OrdinalIgnoreCase))
            return ("ability_monk_1", "ability_monk_2");
        if (heroClass.Contains("Guardian", StringComparison.OrdinalIgnoreCase))
            return ("ability_guardian_1", "ability_guardian_2");
        return ("mana_icon", "mana_icon");
    }
}
