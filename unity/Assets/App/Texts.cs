using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using UnityEngine;
using Vistara.Core;

namespace Vistara.App
{
    public enum Language { English, German }

    /// The texts of texts/ and how the user wants to read them.
    public static class Texts
    {
        static Dictionary<string, string> words = new Dictionary<string, string>();
        static AppAssets? assets;
        /// On an iPhone the scan app, which keeps its own settings in the same place, writes these before it opens the rooms.
#if UNITY_IOS && !UNITY_EDITOR
        const string LanguageKey = "home.language", UnitsKey = "home.units";
#else
        const string LanguageKey = "language", UnitsKey = "units";
#endif

        public static event Action? Changed;

        public static Language Language { get; private set; }
        public static Units Units { get; private set; }
        public static CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

        public static void Load(AppAssets from)
        {
            // The editor keeps statics from one play to the next.
            (assets, Changed) = (from, null);
            Set((Language)PlayerPrefs.GetInt(LanguageKey, (int)Language.English), (Units)PlayerPrefs.GetInt(UnitsKey, (int)Units.Metric));
        }

        public static void Set(Language language, Units units)
        {
            (Language, Units) = (language, units);
            PlayerPrefs.SetInt(LanguageKey, (int)language);
            PlayerPrefs.SetInt(UnitsKey, (int)units);
            Culture = CultureInfo.GetCultureInfo(language == Language.German ? "de-DE" : "en-US");
            words = JsonConvert.DeserializeObject<Dictionary<string, string>>((language == Language.German ? assets!.german : assets!.english).text)!;
            Changed?.Invoke();
        }

        public static string Get(string key, params (string Name, string Value)[] values)
        {
            if (!words.TryGetValue(key, out var text))
                return key;
            foreach (var (name, value) in values)
                text = text.Replace("{" + name + "}", value);
            return text;
        }

        public static string Show(double metres) => Length.Show(metres, Units, Culture);

        public static string ShowArea(double squareMetres) => Units == Units.Imperial
            ? $"{(squareMetres / 0.09290304).ToString("0", Culture)} sq ft" : $"{squareMetres.ToString("0.0", Culture)} m²";

        /// The name the user gave, or the word for what it is.
        /// There is a word for this kind of furniture.
        public static bool Knows(string category) => words.ContainsKey("furniture." + category);

        public static string NameOf(Core.Furniture furniture)
        {
            if (furniture.Name != "")
                return furniture.Name;
            return words.TryGetValue("furniture." + furniture.Category, out var word) ? word : Get("furniture.unknown");
        }
    }
}
