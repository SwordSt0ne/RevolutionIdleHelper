using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;

namespace RevolutionIdleHelper
{
    /// <summary>
    /// Actions written against Revolution Idle's own classes (v1.098, from the member dumps).
    /// Each one goes through the same game functions a player's click would, and checks what it
    /// reads before changing anything, so a game update makes it stop with a message instead of guessing.
    /// </summary>
    public partial class Core
    {
        // ---------------------------------------------------------------- Unity

        /// <summary>
        /// The game's Unity prestige is UnityController.Unite(zodiac), where zodiac is one of the choices the game
        /// offers (UnityData.NextZodiacs). Uses the zodiac selected in the choice window if it's open, else the rarest offered.
        /// </summary>
        private void ReachUnity()
        {
            var unityData = GameBridge.Live("UnityData");
            var controller = GameBridge.TypeByName("UnityController") ?? throw new MissingMemberException("UnityController not found (game updated?).");

            object zodiac = null;
            string source = null;

            // 1. The zodiac you picked, if the choice window is open.
            var choiceType = GameBridge.TypeByName("DisplayZodiacChoice");
            var choice = choiceType != null ? GameBridge.FindInstance(choiceType) : null;
            if (choice != null)
            {
                try { zodiac = GameBridge.Get(choice, "SelectedZodiac"); source = "your selection"; } catch { }
                if (IsEmptyZodiac(zodiac)) zodiac = null;
            }

            // 2. Otherwise the rarest of the zodiacs the game is offering.
            if (zodiac == null)
            {
                if (!(GameBridge.Get(unityData, "zodiacsCalculated") is bool calculated && calculated))
                    GameBridge.Call(unityData, "CalculateNextZodiac");
                var offered = GameBridge.Items(GameBridge.Get(unityData, "NextZodiacs")).Where(z => !IsEmptyZodiac(z)).ToList();
                if (offered.Count == 0)
                    throw new InvalidOperationException("The game isn't offering any zodiacs yet, so there's nothing to Unite with.");
                zodiac = offered.OrderByDescending(z => GameBridge.ToInt(SafeGet(z, "rarity")) ?? 0).First();
                source = $"rarest of {offered.Count} offered";
            }

            var desc = $"{SafeText(zodiac, "rarity")} {SafeText(zodiac, "sign")}";
            GameBridge.Call(controller, "Unite", zodiac);
            _status = $"Unity reset done with a {desc} zodiac ({source}).";
            LoggerInstance.Msg(_status);
        }

        private static bool IsEmptyZodiac(object z)
        {
            if (z == null) return true;
            try { return GameBridge.Get(z, "IsEmpty") is bool b && b; } catch { return false; }
        }

        // ---------------------------------------------------------------- achievements

        /// <summary>
        /// Unlocks every achievement with the game's own GameData.UnlockAchievement(id), so rewards and Steam
        /// achievements trigger as normal. The ids come from Const.ACH_RANGES and are checked against Const.ACH_COUNT.
        /// </summary>
        private void UnlockAllAchievements()
        {
            var data = GameBridge.Live("GameData");
            var constType = GameBridge.TypeByName("Const") ?? throw new MissingMemberException("Const not found (game updated?).");

            int achCount = GameBridge.ToInt(GameBridge.Get(constType, "ACH_COUNT")) ?? -1;
            int secretCount = GameBridge.ToInt(SafeGet(constType, "ACH_SECRET_COUNT")) ?? 0;
            int secretLimit = GameBridge.ToInt(SafeGet(constType, "ACH_SECRET_ID_LIMIT")) ?? 0;

            // ACH_RANGES: one (first, last) pair per achievement tab.
            var ranges = new List<(int a, int b)>();
            foreach (var entry in GameBridge.Items(GameBridge.Get(constType, "ACH_RANGES")))
            {
                var value = GameBridge.Get(entry, "Value");
                int? a = GameBridge.ToInt(SafeGet(value, "Item1")), b = GameBridge.ToInt(SafeGet(value, "Item2"));
                if (a == null || b == null) throw new InvalidOperationException("Couldn't read Const.ACH_RANGES (game updated?).");
                ranges.Add((a.Value, b.Value));
            }
            LoggerInstance.Msg($"Achievements: ACH_COUNT={achCount}, secret={secretCount} (id limit {secretLimit}), ranges: " +
                               string.Join(", ", ranges.Select(r => $"{r.a}..{r.b}")));

            // Work out whether the pairs mean first..last (inclusive), first..end (exclusive) or start+count,
            // by which reading gives exactly ACH_COUNT ids. Refuse to guess otherwise.
            var readings = new (string name, Func<(int a, int b), IEnumerable<int>> expand)[]
            {
                ("inclusive", r => Enumerable.Range(r.a, Math.Max(0, r.b - r.a + 1))),
                ("exclusive", r => Enumerable.Range(r.a, Math.Max(0, r.b - r.a))),
                ("start+count", r => Enumerable.Range(r.a, Math.Max(0, r.b))),
            };
            List<int> ids = null;
            foreach (var (name, expand) in readings)
            {
                var candidate = ranges.SelectMany(expand).Distinct().ToList();
                if (candidate.Count == achCount || candidate.Count == achCount + secretCount)
                {
                    ids = candidate;
                    LoggerInstance.Msg($"Achievement ranges read as {name}: {ids.Count} ids.");
                    break;
                }
            }
            if (ids == null)
                throw new InvalidOperationException($"Achievement id ranges don't add up to ACH_COUNT ({achCount}); not unlocking anything. See the log for the ranges.");

            // Secret achievements, if the ranges don't already include them: ids in the 10000s up to ACH_SECRET_ID_LIMIT
            // (e.g. 10026, 10037), used only if a reading gives exactly ACH_SECRET_COUNT ids.
            if (ids.Count == achCount && secretCount > 0 && secretLimit > 10000)
            {
                var secret = new[] { (10000, secretLimit), (10001, secretLimit + 1), (10001, secretLimit), (10000, secretLimit + 1) }
                    .Select(r => Enumerable.Range(r.Item1, Math.Max(0, r.Item2 - r.Item1)).ToList())
                    .FirstOrDefault(c => c.Count == secretCount);
                if (secret != null) ids.AddRange(secret);
                else LoggerInstance.Warning("Couldn't pin down the secret achievement ids; leaving secret achievements alone.");
            }

            int unlocked = 0, already = 0, failed = 0;
            foreach (var id in ids)
            {
                try
                {
                    if (GameBridge.Call(data, "HasAchievement", id) is bool has && has) { already++; continue; }
                    GameBridge.Call(data, "UnlockAchievement", id);
                    unlocked++;
                }
                catch (Exception e)
                {
                    failed++;
                    if (failed <= 3) LoggerInstance.Warning($"Achievement {id}: {(e.InnerException ?? e).Message}");
                }
            }
            _status = $"Unlocked {unlocked} achievements ({already} already had" + (failed > 0 ? $", {failed} failed - see log" : "") + ").";
            LoggerInstance.Msg(_status);
        }

        // ---------------------------------------------------------------- animals

        /// <summary>
        /// Buys every animal you can, by selecting each one in the Eternity > Animals tab and pressing the game's own
        /// buy button (DisplayEternityAnimals.BuySelectedAnimal), so AP cost, unlock order and the owned limit all apply.
        /// Repeats until nothing more can be bought, since buying some animals unlocks others.
        /// </summary>
        private void BuyAllAnimalsInGame()
        {
            var displayType = GameBridge.TypeByName("DisplayEternityAnimals") ?? throw new MissingMemberException("DisplayEternityAnimals not found (game updated?).");
            var display = GameBridge.FindInstance(displayType)
                          ?? throw new InvalidOperationException("Open the Eternity > Animals tab first, then press Buy All Animals.");
            var eternity = GameBridge.Live("EternityData");
            var constType = GameBridge.TypeByName("Const") ?? throw new MissingMemberException("Const not found (game updated?).");

            // Animal ids: Const.CONFIG_ETR_ANIMAL_ID maps animals to ids (whichever side is the int).
            var ids = new List<int>();
            foreach (var entry in GameBridge.Items(GameBridge.Get(constType, "CONFIG_ETR_ANIMAL_ID")))
            {
                int? key = GameBridge.ToInt(SafeGet(entry, "Key")), val = GameBridge.ToInt(SafeGet(entry, "Value"));
                if (key != null && val == null) ids.Add(key.Value);
                else if (val != null && key == null) ids.Add(val.Value);
                else if (val != null) ids.Add(val.Value); // int -> int: the value is the id
            }
            ids = ids.Distinct().OrderBy(i => i).ToList();
            if (ids.Count == 0) throw new InvalidOperationException("Couldn't read the animal ids (game updated?).");
            LoggerInstance.Msg($"Animals: {ids.Count} ids, owned {SafeText(eternity, "OwnedAnimalsCount")} of max {SafeText(eternity, "maxOwnedAnimalsCount")}.");

            object previous = SafeGet(display, "SelectedAnimalId");
            int bought = 0;
            try
            {
                for (int pass = 0; pass < 10; pass++)
                {
                    bool progress = false;
                    foreach (var id in ids)
                    {
                        if (GameBridge.Call(eternity, "AnimalOwned", id) is bool owned && owned) continue;
                        GameBridge.Set(display, "SelectedAnimalId", id);
                        try { GameBridge.Call(display, "BuySelectedAnimal"); }
                        catch (Exception e) { LoggerInstance.Warning($"Animal {id}: {(e.InnerException ?? e).Message}"); continue; }
                        if (GameBridge.Call(eternity, "AnimalOwned", id) is bool nowOwned && nowOwned) { bought++; progress = true; }
                    }
                    if (!progress) break;
                }
            }
            finally
            {
                if (previous != null) { try { GameBridge.Set(display, "SelectedAnimalId", previous); } catch { } }
            }

            int left = ids.Count(id => !(GameBridge.Call(eternity, "AnimalOwned", id) is bool o && o));
            _status = bought > 0
                ? $"Bought {bought} animals" + (left > 0 ? $"; {left} still locked or too expensive." : ".")
                : (left > 0 ? $"No animals bought: the {left} left are locked, too expensive, or you're at the limit." : "You already own every animal.");
            LoggerInstance.Msg(_status);
        }

        // ---------------------------------------------------------------- helpers

        private static object SafeGet(object o, string name)
        {
            if (o == null) return null;
            try { return GameBridge.Get(o, name); } catch { return null; }
        }

        private static string SafeText(object o, string name)
        {
            var v = SafeGet(o, name);
            return v == null ? "?" : GameBridge.ToText(v);
        }
    }
}
