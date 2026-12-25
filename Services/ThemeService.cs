using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LiteAIChat.Models;

namespace LiteAIChat.Services
{
    /// <summary>
    /// Design tokens follow DeepSeek's open-source web client (deepseek-ai/chat-demo)
    /// and the dsh (DeepSeek Harness) semantic token naming: neutral-bluish surfaces,
    /// brand blue #3964FE, hairline borders, 12/20/24 radius scale.
    /// </summary>
    public static class ThemeService
    {
        public static readonly IReadOnlyList<ThemeDefinition> Themes = new List<ThemeDefinition>
        {
            new ThemeDefinition
            {
                Id = "light", Name = Loc.T("浅色", "Light"), IsDark = false,
                BgPrimary = "#FFFFFF", BgSecondary = "#F9FAFB", BgInput = "#FFFFFF",
                BgSurface = "#F5F6F7", BgCard = "#F9FAFB", BgHover = "#F1F3F5",
                BgCodeBlock = "#F9FAFB", BgUserBubble = "#EDF3FE", BgAssistantBubble = "#FFFFFF",
                Border = "#E5E7EB", BorderSubtle = "#F0F1F3",
                TextPrimary = "#0F1115", TextSecondary = "#61666B", TextTertiary = "#81858C",
                Caption = "#ADB2B8", TextOnAccent = "#FFFFFF",
                Accent = "#3964FE", AccentHover = "#5686FE", BrandText = "#3964FE", AccentSoft = "#EDF3FE",
                SidebarActive = "#E4EDFD", SidebarActiveText = "#3964FE", SidebarHover = "#F1F3F5",
                ErrorBg = "#FDECEC", ErrorText = "#EC1313"
            },
            new ThemeDefinition
            {
                Id = "dark", Name = Loc.T("深色", "Dark"), IsDark = true,
                BgPrimary = "#151517", BgSecondary = "#1B1B1C", BgInput = "#2C2C2E",
                BgSurface = "#262628", BgCard = "#202022", BgHover = "#2C2C2E",
                BgCodeBlock = "#1B1B1C", BgUserBubble = "#2C2C2E", BgAssistantBubble = "#151517",
                Border = "#353638", BorderSubtle = "#232325",
                TextPrimary = "#F9FAFB", TextSecondary = "#CFD3D6", TextTertiary = "#ADB2B8",
                Caption = "#81858C", TextOnAccent = "#FFFFFF",
                Accent = "#5686FE", AccentHover = "#3964FE", BrandText = "#679EFE", AccentSoft = "#283142",
                SidebarActive = "#353638", SidebarActiveText = "#FFFFFF", SidebarHover = "#2C2C2E",
                ErrorBg = "#3A2224", ErrorText = "#F25A5A"
            }
        };

        public static ThemeDefinition GetTheme(string id)
        {
            switch ((id ?? "").Trim().ToLowerInvariant())
            {
                // Legacy skin ids from earlier versions.
                case "light":
                case "frost":
                case "amber":
                case "emerald":
                    return Themes[0];
                case "dark":
                case "obsidian":
                case "sakura":
                case "midnight":
                    return Themes[1];
                default:
                    return Themes[0];
            }
        }

        public static void ApplyTheme(string themeId)
        {
            var theme = GetTheme(themeId);
            var resources = Application.Current.Resources;
            resources["CardRadius"] = new CornerRadius(20);
            resources["ButtonRadius"] = new CornerRadius(12);
            resources["HeadlineFont"] = new FontFamily(theme.HeadlineFont);
            SetBrush(resources, "BgPrimaryBrush", theme.BgPrimary);
            SetBrush(resources, "BgSecondaryBrush", theme.BgSecondary);
            SetBrush(resources, "BgInputBrush", theme.BgInput);
            SetBrush(resources, "BgSurfaceBrush", theme.BgSurface);
            SetBrush(resources, "BgCardBrush", theme.BgCard);
            SetBrush(resources, "BgHoverBrush", theme.BgHover);
            SetBrush(resources, "BgCodeBlockBrush", theme.BgCodeBlock);
            SetBrush(resources, "BgInlineCodeBrush", theme.BgSurface);
            SetBrush(resources, "BgUserBubbleBrush", theme.BgUserBubble);
            SetBrush(resources, "BgAssistantBubbleBrush", theme.BgAssistantBubble);
            SetBrush(resources, "TextPrimaryBrush", theme.TextPrimary);
            SetBrush(resources, "TextSecondaryBrush", theme.TextSecondary);
            SetBrush(resources, "TextTertiaryBrush", theme.TextTertiary);
            SetBrush(resources, "CaptionBrush", theme.Caption);
            SetBrush(resources, "TextOnAccentBrush", theme.TextOnAccent);
            SetBrush(resources, "AccentBrush", theme.Accent);
            SetBrush(resources, "AccentHoverBrush", theme.AccentHover);
            SetBrush(resources, "BrandTextBrush", theme.BrandText);
            SetBrush(resources, "AccentSoftBrush", theme.AccentSoft);
            SetBrush(resources, "SidebarActiveBrush", theme.SidebarActive);
            SetBrush(resources, "SidebarActiveTextBrush", theme.SidebarActiveText);
            SetBrush(resources, "SidebarHoverBrush", theme.SidebarHover);
            SetBrush(resources, "BorderBrushTheme", theme.Border);
            SetBrush(resources, "BorderSubtleBrush", theme.BorderSubtle);
            SetBrush(resources, "ErrorBgBrush", theme.ErrorBg);
            SetBrush(resources, "ErrorTextBrush", theme.ErrorText);
        }

        /// <summary>Small preview swatch used by the appearance picker.</summary>
        public static Brush BuildPreviewBrush(ThemeDefinition theme)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            brush.GradientStops.Add(new GradientStop(ParseColor(theme.BgSecondary), 0.0));
            brush.GradientStops.Add(new GradientStop(ParseColor(theme.BgPrimary), 0.5));
            brush.GradientStops.Add(new GradientStop(ParseColor(theme.BgUserBubble), 1.0));
            brush.Freeze();
            return brush;
        }

        public static Brush BuildAccentBrush(ThemeDefinition theme)
        {
            var brush = new SolidColorBrush(ParseColor(theme.Accent));
            brush.Freeze();
            return brush;
        }

        private static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        private static void SetBrush(ResourceDictionary resources, string key, string hex)
        {
            var brush = new SolidColorBrush(ParseColor(hex));
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
