using System;
using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Engine.ApexFlux;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Crisp SVG-style vector <see cref="Geometry"/> icons for all built-in base weapon types,
    /// plus a safe cached <see cref="ImageSource"/> loader for user-selected custom weapon images.
    /// </summary>
    internal static class ApexFluxWeaponIcons
    {
        private static readonly ConcurrentDictionary<string, ImageSource> s_imageCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns an SVG path geometry (24x24 viewbox) for a built-in base weapon type.</summary>
        public static Geometry GetVectorIcon(string builtInIconKey, ApexFluxWeaponClass fallbackCategory)
        {
            string key = string.IsNullOrWhiteSpace(builtInIconKey)
                ? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, fallbackCategory).Id
                : builtInIconKey.ToLowerInvariant();

            string pathData = key switch
            {
                // Light Sword (sleek diagonal katana)
                "base-lw" => "M19,3 L21,5 L10,16 L12,18 L10.5,19.5 L8,17 L4.5,20.5 L3.5,19.5 L7,16 L4.5,13.5 L6,12 L8,14 Z",
                // Medium Weapon (spear / balanced blade)
                "base-mw" => "M20,3 L14,5 L16,7 L4,19 L5,20 L17,8 L19,10 Z",
                // Heavy Weapon (broad greatsword)
                "base-hw" => "M18,2 L22,6 L11,17 L13,19 L11,21 L8,18 L5,21 L3,19 L6,16 L3,13 L5,11 L7,13 Z",
                // Bow (drawn bow & arrow)
                "base-bow" => "M5,4 C13,4 18,9 18,17 L16,17 C16,10.5 11.5,6 5,6 Z M4,19 L18,5 L14,5 L14,3 L21,3 L21,10 L19,10 L19,6 L5,20 Z",
                // Crossbow
                "base-crossbow" => "M4,11 L20,11 L20,13 L4,13 Z M11,4 L13,4 L13,20 L11,20 Z M6,6 C9,9 15,9 18,6 L19.5,7.5 C15.5,11 8.5,11 4.5,7.5 Z",
                // Magic / Skills (4-point arcane star)
                "base-skills" => "M12,2 L14.5,9.5 L22,12 L14.5,14.5 L12,22 L9.5,14.5 L2,12 L9.5,9.5 Z",
                // Pistol
                "base-pistol" => "M3,7 L19,7 L19,11 L11,11 L9,18 L5,18 L7,11 L3,11 Z",
                // Shotgun
                "base-shotgun" => "M2,9 L22,9 L22,12 L10,12 L7,17 L3,16 L6,12 L2,12 Z",
                // SMG
                "base-smg" => "M3,8 L20,8 L20,12 L14,12 L14,17 L11,17 L11,12 L8,12 L6,17 L3,16 L5,12 L3,12 Z",
                // Auto-Rifle
                "base-rifle" => "M2,9 L22,9 L22,12 L16,12 L17,17 L14,17 L13,12 L9,12 L7,17 L4,16 L6,12 L2,12 Z",
                _ => "M19,3 L21,5 L10,16 L12,18 L10.5,19.5 L8,17 L4.5,20.5 L3.5,19.5 L7,16 L4.5,13.5 L6,12 L8,14 Z",
            };

            try
            {
                var g = Geometry.Parse(pathData);
                if (g.CanFreeze) g.Freeze();
                return g;
            }
            catch
            {
                return Geometry.Empty;
            }
        }

        /// <summary>Loads and caches a custom user image (.png/.jpg/.webp/.ico) safely, returning null if missing.</summary>
        public static ImageSource TryLoadCustomImage(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            return s_imageCache.GetOrAdd(filePath, path =>
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 48;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                catch
                {
                    return null;
                }
            });
        }
    }
}
