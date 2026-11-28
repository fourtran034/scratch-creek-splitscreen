using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace ScratchCreek.LocalCoop {
    // GameplayManagerScratchCreek.Start() sets LocalizationSettings.SelectedLocale = AvailableLocales.Locales[0] (English),
    // so from chapter 4 on the whole game (prompts, subtitles, loading text) switches away from the language the
    // player picked in the menu, and stays that way for the later chapters. Keep the player's choice.
    public sealed partial class CampaignInputBridge {
        static Locale localeBeforeChapterStart;

        internal static string ModText(string russian, string english) {
            try { return ModText(LocalizationSettings.SelectedLocale, russian, english); }
            catch { return english; }
        }

        internal static string ModText(Locale locale, string russian, string english) {
            string code = locale?.Identifier.Code;
            return code != null && (code.Equals("ru", StringComparison.OrdinalIgnoreCase) ||
                code.StartsWith("ru-", StringComparison.OrdinalIgnoreCase)) ? russian : english;
        }

        void BindLocaleKeep(Harmony hooks, BindingFlags flags) {
            var start = AccessTools.DeclaredMethod(typeof(GameplayManagerScratchCreek), "Start", Type.EmptyTypes);
            if (start == null) { gateNotes.Add("locale keep: GameplayManagerScratchCreek.Start missing"); return; }
            hooks.Patch(start,
                prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LocaleKeepPrefix), flags)),
                postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LocaleKeepPostfix), flags)));
        }

        static void LocaleKeepPrefix() {
            try { localeBeforeChapterStart = LocalizationSettings.SelectedLocale; } catch { localeBeforeChapterStart = null; }
        }

        static void LocaleKeepPostfix() {
            try {
                var keep = localeBeforeChapterStart;
                localeBeforeChapterStart = null;
                if (keep == null) return;
                var now = LocalizationSettings.SelectedLocale;
                if (now == keep) return;
                LocalizationSettings.SelectedLocale = keep;
                self?.Logger.LogInfo("Locale kept: chapter start switched " + keep.Identifier.Code + " -> " + (now == null ? "null" : now.Identifier.Code) + ", restored.");
            } catch (Exception ex) { self?.WarnOnce("Locale keep: " + ex.Message); }
        }
    }
}
