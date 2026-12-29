using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using UnityEngine.Localization.Settings;

namespace DooDesch.Localization
{
    /// <summary>
    /// Player text in the game's language. English is the key; <c>Localization/&lt;language&gt;.json</c> holds the rest.
    /// Stands in for the author's shared L10n source, which is not public.
    /// </summary>
    internal static class L10n
    {
        private const float CheckSeconds = 2f;

        private static Dictionary<string, string> _texts = new Dictionary<string, string>();
        private static string _language = "en";
        private static float _nextCheck;

        /// <summary>Set once a scene is up. The game's language is not loaded yet while the mods are.</summary>
        internal static bool Ready;

        internal static string T(string english)
        {
            if (Ready && Time.unscaledTime >= _nextCheck) Check();
            return english != null && _texts.TryGetValue(english, out string text) && text.Length > 0 ? text : english;
        }

        /// <summary>Marks a text that is translated by whoever shows it.</summary>
        internal static string N(string english) => english;

        private static void Check()
        {
            _nextCheck = Time.unscaledTime + CheckSeconds;
            try
            {
                // The language the player set for all DooDesch mods comes before the game's.
                string code = MelonLoader.MelonPreferences.GetEntry<string>("DooDesch", "Language")?.Value;
                if (string.IsNullOrEmpty(code) || code == "auto") code = LocalizationSettings.SelectedLocale?.Identifier.Code;
                // "zh-Hans" and "pt-BR" are both found under their first two letters.
                string language = string.IsNullOrEmpty(code) || code.Length < 2 ? "en" : code.Substring(0, 2).ToLowerInvariant();
                if (language == _language) return;
                _language = language;
                using Stream file = Assembly.GetExecutingAssembly().GetManifestResourceStream("Yesla.Localization." + language + ".json");
                if (file == null) { _texts = new Dictionary<string, string>(); }
                else using (var reader = new StreamReader(file)) _texts = JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd());
                Yesla.Core.Log.Msg("[L10n] language " + language + ", " + _texts.Count + " texts.");
            }
            catch (Exception e)
            {
                Ready = false;
                Yesla.Core.Log.Warning("[L10n] the game's language could not be read - texts stay as they are: " + e.Message);
            }
        }
    }
}
