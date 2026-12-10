using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Cora.World
{
    /// <summary>
    /// Текстовий формат набору параметрів (Copy / Paste, Save / Load):
    /// <code>
    /// # Cora world preset
    /// version: 1
    /// seed: 123
    /// arena: 60
    /// climate: +0.25
    /// ...
    /// </code>
    /// Розбір суворий: невідомі, пропущені й повторені параметри, нечислові значення й значення поза межами — помилка
    /// з номером рядка. Зайві знаки після коми округлюються до двох (арена — до цілого метра) з попередженням.
    /// </summary>
    public static class WorldPresetText
    {
        /// <summary>2 — з Anomaly й Weather (етап 3). Набори версії 1 (без них) теж приймаються: ці осі стають 0.</summary>
        public const int Version = 2;
        public const int MaxLength = 16 * 1024;

        // У порядку панелі.
        private static readonly (string key, WorldAxis axis)[] AxisKeys =
        {
            ("verticality", WorldAxis.Verticality),
            ("anomaly", WorldAxis.Anomaly),
            ("climate", WorldAxis.Climate),
            ("terrain", WorldAxis.Terrain),
            ("humidity", WorldAxis.Humidity),
            ("sea_level", WorldAxis.SeaLevel),
            ("nature", WorldAxis.Nature),
            ("population", WorldAxis.Population),
            ("weather", WorldAxis.Weather),
        };

        /// <summary>Параметри, яких не було у версії 1.</summary>
        private static bool AddedInV2(string key) => key == "anomaly" || key == "weather";

        /// <summary>Результат розбору: помилка (англ. + укр.) або стан і попередження.</summary>
        public struct Result
        {
            public bool ok;
            public WorldState state;
            public string error, errorLocal;
            public List<string> warnings, warningsLocal;
        }

        public static string Serialize(WorldState s)
        {
            var sb = new StringBuilder();
            sb.Append("# Cora world preset\n");
            sb.Append("version: ").Append(Version).Append('\n');
            sb.Append("seed: ").Append(Mathf.Clamp(s.seed, WorldState.MinSeed, WorldState.MaxSeed)).Append('\n');
            sb.Append("arena: ").Append(ArenaScale.RoundedSize(s.size)).Append('\n');
            foreach (var (key, axis) in AxisKeys)
                sb.Append(key).Append(": ").Append(Format(s[axis])).Append('\n');
            return sb.ToString();
        }

        private static string Format(float v)
        {
            v = Round2(v);
            if (Mathf.Abs(v) < 0.005f) v = 0f;
            return v.ToString("+0.00;-0.00;+0.00", CultureInfo.InvariantCulture);
        }

        public static float Round2(float v) => (float)Math.Round(v, 2, MidpointRounding.AwayFromZero);

        public static Result Parse(string text)
        {
            var r = new Result { warnings = new List<string>(), warningsLocal = new List<string>() };
            if (string.IsNullOrWhiteSpace(text))
                return Fail(r, "Nothing to paste: the text is empty.", "Нічого вставляти: текст порожній.");
            if (text.Length > MaxLength)
                return Fail(r, $"The text is too long ({text.Length} characters).", $"Текст задовгий ({text.Length} символів) — це не набір параметрів Cora.");

            var seen = new Dictionary<string, int>();     // ключ → рядок
            var values = new Dictionary<string, string>();
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li].Trim();
                if (li == 0) line = line.TrimStart('﻿');
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;
                int sep = line.IndexOf(':');
                int eq = line.IndexOf('=');
                if (sep < 0 || (eq >= 0 && eq < sep)) sep = eq;
                int n = li + 1;
                if (sep <= 0)
                    return Fail(r, $"Line {n}: expected \"name: value\", got \"{Short(line)}\".",
                                   $"Рядок {n}: очікується «назва: значення», а тут «{Short(line)}».");
                string key = line.Substring(0, sep).Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                if (key == "sealevel") key = "sea_level";
                if (key == "size") key = "arena";
                string val = line.Substring(sep + 1).Trim();
                if (!IsKnown(key))
                    return Fail(r, $"Line {n}: unknown parameter \"{Short(key)}\".", $"Рядок {n}: невідомий параметр «{Short(key)}».");
                if (seen.TryGetValue(key, out int prev))
                    return Fail(r, $"Line {n}: \"{key}\" is repeated (first on line {prev}).", $"Рядок {n}: «{key}» повторюється (уперше в рядку {prev}).");
                if (val.Length == 0)
                    return Fail(r, $"Line {n}: \"{key}\" has no value.", $"Рядок {n}: у «{key}» немає значення.");
                seen[key] = n;
                values[key] = val;
            }

            // version — спершу, від неї залежить, які параметри обов'язкові.
            if (!values.ContainsKey("version"))
                return Fail(r, "Missing parameter: version.", "Бракує параметра: version.");
            if (!TryNumber(values["version"], out double ver) || Math.Abs(ver - Math.Round(ver)) > 1e-9)
                return Fail(r, $"Line {seen["version"]}: version must be a whole number.", $"Рядок {seen["version"]}: версія має бути цілим числом.");
            int version = (int)Math.Round(ver);
            if (version < 1 || version > Version)
                return Fail(r, $"Unsupported preset version {ver} (expected 1–{Version}).", $"Непідтримувана версія набору: {ver} (очікується 1–{Version}).");

            // Усі параметри на місці.
            var missing = new List<string>();
            foreach (var k in AllKeys())
                if (!values.ContainsKey(k) && !(version < 2 && AddedInV2(k))) missing.Add(k);
            if (missing.Count > 0)
            {
                string list = string.Join(", ", missing);
                return Fail(r, $"Missing parameters: {list}.", $"Бракує параметрів: {list}.");
            }

            var s = new WorldState();
            // seed
            if (!TryNumber(values["seed"], out double seed))
                return Fail(r, $"Line {seen["seed"]}: seed is not a number (\"{Short(values["seed"])}\").", $"Рядок {seen["seed"]}: seed — не число («{Short(values["seed"])}»).");
            if (Math.Abs(seed - Math.Round(seed)) > 1e-9)
                return Fail(r, $"Line {seen["seed"]}: seed must be a whole number.", $"Рядок {seen["seed"]}: seed має бути цілим числом.");
            if (seed < WorldState.MinSeed || seed > WorldState.MaxSeed)
                return Fail(r, $"Line {seen["seed"]}: seed must be {WorldState.MinSeed}–{WorldState.MaxSeed}.", $"Рядок {seen["seed"]}: seed має бути від {WorldState.MinSeed} до {WorldState.MaxSeed}.");
            s.seed = (int)Math.Round(seed);

            // arena (метри)
            string av = values["arena"];
            int x = av.IndexOfAny(new[] { 'x', 'X', '×' });           // «60 × 60 m» теж приймаємо
            if (x > 0) av = av.Substring(0, x);
            av = av.Replace("m", "").Replace("м", "").Trim();
            if (!TryNumber(av, out double arena))
                return Fail(r, $"Line {seen["arena"]}: arena is not a number of meters (\"{Short(values["arena"])}\").", $"Рядок {seen["arena"]}: арена — не число метрів («{Short(values["arena"])}»).");
            if (arena < ArenaScale.MinSize || arena > ArenaScale.MaxSize)
                return Fail(r, $"Line {seen["arena"]}: arena must be {ArenaScale.MinSize}–{ArenaScale.MaxSize} m.", $"Рядок {seen["arena"]}: арена має бути від {ArenaScale.MinSize} до {ArenaScale.MaxSize} м.");
            double arenaR = Math.Round(arena, MidpointRounding.AwayFromZero);
            if (Math.Abs(arenaR - arena) > 1e-9)
                Warn(r, $"arena rounded to {arenaR} m", $"арену округлено до {arenaR} м");
            s.size = ArenaScale.AxisFromSize((float)arenaR);

            // осі
            foreach (var (key, axis) in AxisKeys)
            {
                if (!values.ContainsKey(key)) { s[axis] = 0f; continue; }   // версія 1: Anomaly / Weather ще не було
                int n = seen[key];
                if (!TryNumber(values[key], out double v))
                    return Fail(r, $"Line {n}: \"{key}\" is not a number (\"{Short(values[key])}\").", $"Рядок {n}: «{key}» — не число («{Short(values[key])}»).");
                if (v < -1.0 - 1e-9 || v > 1.0 + 1e-9)
                    return Fail(r, $"Line {n}: \"{key}\" must be between -1 and +1 (got {values[key]}).", $"Рядок {n}: «{key}» має бути від -1 до +1 (а тут {values[key]}).");
                double vr = Math.Round(v, 2, MidpointRounding.AwayFromZero);
                if (Math.Abs(vr - v) > 1e-9) Warn(r, $"{key} rounded to {Format((float)vr)}", $"«{key}» округлено до {Format((float)vr)}");
                s[axis] = Mathf.Clamp((float)vr, -1f, 1f);
            }

            r.ok = true;
            r.state = s;
            return r;
        }

        private static IEnumerable<string> AllKeys()
        {
            yield return "version";
            yield return "seed";
            yield return "arena";
            foreach (var (key, _) in AxisKeys) yield return key;
        }

        private static bool IsKnown(string key)
        {
            foreach (var k in AllKeys()) if (k == key) return true;
            return false;
        }

        /// <summary>Число з крапкою або комою; «+» дозволено; NaN і нескінченність — ні.</summary>
        private static bool TryNumber(string s, out double v)
        {
            s = s.Trim().Replace(',', '.').Replace('−', '-');
            bool ok = double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                                      CultureInfo.InvariantCulture, out v);
            return ok && !double.IsNaN(v) && !double.IsInfinity(v);
        }

        private static string Short(string s) => s.Length > 24 ? s.Substring(0, 24) + "…" : s;

        private static Result Fail(Result r, string en, string ua)
        {
            r.ok = false;
            r.error = en;
            r.errorLocal = ua;
            return r;
        }

        private static void Warn(Result r, string en, string ua)
        {
            r.warnings.Add(en);
            r.warningsLocal.Add(ua);
        }
    }
}
