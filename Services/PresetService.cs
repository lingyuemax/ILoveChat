using System;
using System.Collections.Generic;
using System.Linq;
using LiteAIChat.Models;

namespace LiteAIChat.Services
{
    public static class PresetService
    {
        public const string DefaultPresetId = "default-relay";

        private static readonly HashSet<string> LegacyUnwantedBuiltInIds =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "deepseek-official",
                "openai-official",
                "gemini-official",
                "claude-official"
            };

        public static ApiPreset CreateDefaultPreset()
        {
            var defaults = new AppSettings();
            return new ApiPreset
            {
                Id = DefaultPresetId,
                Name = Loc.T("默认预设", "Default"),
                Protocol = defaults.Protocol,
                BaseUrl = defaults.BaseUrl,
                CustomAppendPath = defaults.CustomAppendPath,
                ApiKey = defaults.ApiKey,
                Model = defaults.Model,
                EnableSystemPrompt = defaults.EnableSystemPrompt,
                SystemPrompt = defaults.SystemPrompt,
                IsBuiltIn = true
            };
        }

        public static void EnsureInitialized(AppSettings settings)
        {
            if (settings == null) return;

            if (settings.Presets == null)
            {
                settings.Presets = new List<ApiPreset>();
            }

            // Remove unused empty template presets from earlier version without touching anything with a key.
            settings.Presets.RemoveAll(p =>
                p != null
                && p.IsBuiltIn
                && LegacyUnwantedBuiltInIds.Contains(p.Id ?? "")
                && string.IsNullOrWhiteSpace(p.ApiKey));

            if (settings.Presets.Count == 0)
            {
                var initial = CaptureFromSettings(settings, Loc.T("默认预设", "Default"), isBuiltIn: true);
                initial.Id = DefaultPresetId;
                settings.Presets.Add(initial);
                settings.ActivePresetId = initial.Id;
                return;
            }

            foreach (var preset in settings.Presets)
            {
                if (string.IsNullOrWhiteSpace(preset.Id))
                    preset.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(preset.Name))
                    preset.Name = Loc.T("未命名预设", "Untitled Preset");
                if (!preset.EnableSystemPrompt.HasValue)
                    preset.EnableSystemPrompt = settings.EnableSystemPrompt;
                if (preset.SystemPrompt == null)
                    preset.SystemPrompt = settings.SystemPrompt ?? "";
            }

            if (string.IsNullOrWhiteSpace(settings.ActivePresetId)
                || !settings.Presets.Any(p => p.Id == settings.ActivePresetId))
            {
                settings.ActivePresetId = settings.Presets[0].Id;
            }
        }

        public static void ApplyPresetToSettings(ApiPreset preset, AppSettings settings)
        {
            if (preset == null || settings == null) return;
            settings.Protocol = preset.Protocol;
            settings.BaseUrl = preset.BaseUrl ?? "";
            settings.CustomAppendPath = preset.CustomAppendPath ?? "";
            settings.ApiKey = preset.ApiKey ?? "";
            settings.Model = preset.Model ?? "";
            if (preset.EnableSystemPrompt.HasValue)
                settings.EnableSystemPrompt = preset.EnableSystemPrompt.Value;
            if (preset.SystemPrompt != null)
                settings.SystemPrompt = preset.SystemPrompt;
            settings.ActivePresetId = preset.Id;
        }

        public static void UpdatePresetFromSettings(ApiPreset preset, AppSettings settings)
        {
            if (preset == null || settings == null) return;
            preset.Protocol = settings.Protocol;
            preset.BaseUrl = settings.BaseUrl ?? "";
            preset.CustomAppendPath = settings.CustomAppendPath ?? "";
            preset.ApiKey = settings.ApiKey ?? "";
            preset.Model = settings.Model ?? "";
            preset.EnableSystemPrompt = settings.EnableSystemPrompt;
            preset.SystemPrompt = settings.SystemPrompt ?? "";
        }

        public static ApiPreset CaptureFromSettings(AppSettings settings, string name, bool isBuiltIn)
        {
            return new ApiPreset
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = string.IsNullOrWhiteSpace(name) ? Loc.T("自定义预设", "Custom Preset") : name.Trim(),
                Protocol = settings.Protocol,
                BaseUrl = settings.BaseUrl ?? "",
                CustomAppendPath = settings.CustomAppendPath ?? "",
                ApiKey = settings.ApiKey ?? "",
                Model = settings.Model ?? "",
                EnableSystemPrompt = settings.EnableSystemPrompt,
                SystemPrompt = settings.SystemPrompt ?? "",
                IsBuiltIn = isBuiltIn
            };
        }

        public static void ResetToSingleDefaultPreset(AppSettings settings)
        {
            var customPresets = (settings.Presets ?? new List<ApiPreset>())
                .Where(p => !p.IsBuiltIn)
                .ToList();
            var list = new List<ApiPreset> { CreateDefaultPreset() };
            list.AddRange(customPresets);
            settings.Presets = list;
            settings.ActivePresetId = DefaultPresetId;
        }
    }
}
