using System;
using System.Collections.Generic;
using System.Reflection;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: MelonInfo(typeof(RevolutionIdleHelper.Core), "Revolution Idle Helper", "1.0.0", "RevolutionIdleHelper")]
[assembly: MelonColor(255, 120, 200, 255)]

namespace RevolutionIdleHelper
{
    public class Core : MelonMod
    {
        // ---------------------------------------------------------------- preferences
        private MelonPreferences_Category _prefs;
        private MelonPreferences_Entry<string> _toggleKey;
        private MelonPreferences_Entry<double> _soulsAmount;
        private MelonPreferences_Entry<float> _speedMultiplier;
        private MelonPreferences_Entry<string> _ovSouls, _ovSoulsFlag, _ovInfinity, _ovEternity, _ovUnity, _ovAchievements, _ovAnimals, _ovScore, _ovStardust, _ovSoulsValue, _ovIP, _ovEP;

        // ---------------------------------------------------------------- state
        private bool _showPanel = true;
        private bool _speedOn;
        private float _gameTimeScale = 1f;   // what the game itself wants (e.g. Time Flux)
        private float _lastAppliedScale = -1f;
        private KeyCode _key = KeyCode.F8;
        private bool _legacyInputBroken;
        private string _status = "Ready.";
        private readonly Queue<Action> _pending = new Queue<Action>();
        private readonly Dictionary<string, MethodInfo> _cache = new Dictionary<string, MethodInfo>();
        private Rect _panel = new Rect(20, 80, 260, 0);

        public override void OnInitializeMelon()
        {
            GameBridge.Log = LoggerInstance;

            _prefs = MelonPreferences.CreateCategory("RevolutionIdleHelper", "Revolution Idle Helper");
            _toggleKey = _prefs.CreateEntry("ToggleKey", "F8", description: "Key that shows/hides the panel (UnityEngine.KeyCode name).");
            _soulsAmount = _prefs.CreateEntry("SoulsAmount", 500_000_000d, description: "Amount passed to the debug souls function when it takes an amount.");
            _speedMultiplier = _prefs.CreateEntry("SpeedMultiplier", 10f, description: "Multiplier applied on top of the game's own time scale.");

            const string ovHelp = "Optional 'TypeName.MemberName' to use instead of auto-detection. Use the panel's 'Dump game members' button to list candidates.";
            _ovSouls = _prefs.CreateEntry("Override_AddSouls", "", description: ovHelp);
            _ovSoulsFlag = _prefs.CreateEntry("Override_SoulsFlag", "", description: ovHelp + " (a bool field/property)");
            _ovInfinity = _prefs.CreateEntry("Override_Infinity", "", description: ovHelp);
            _ovEternity = _prefs.CreateEntry("Override_Eternity", "", description: ovHelp);
            _ovUnity = _prefs.CreateEntry("Override_Unity", "", description: ovHelp);
            _ovAchievements = _prefs.CreateEntry("Override_UnlockAchievements", "", description: ovHelp);
            _ovAnimals = _prefs.CreateEntry("Override_BuyAllAnimals", "", description: ovHelp);
            _ovSoulsValue = _prefs.CreateEntry("Override_SoulsValue", "", description: ovHelp + " (the field/property holding Souls; used when the debug function has no effect)");
            _ovScore = _prefs.CreateEntry("Override_Score", "", description: ovHelp + " (the field/property holding Score)");
            _ovStardust = _prefs.CreateEntry("Override_Stardust", "", description: ovHelp + " (the field/property holding Stardust)");
            _ovIP = _prefs.CreateEntry("Override_IP", "", description: ovHelp + " (the field/property holding Infinity Points)");
            _ovEP = _prefs.CreateEntry("Override_EP", "", description: ovHelp + " (the field/property holding Eternity Points)");

            if (!Enum.TryParse(_toggleKey.Value, true, out _key)) _key = KeyCode.F8;
            LoggerInstance.Msg($"Loaded. Press {_key} to toggle the panel.");
        }

        // ---------------------------------------------------------------- update loop

        public override void OnUpdate()
        {
            if (!_legacyInputBroken)
            {
                try { if (Input.GetKeyDown(_key)) _showPanel = !_showPanel; }
                catch (Exception) { _legacyInputBroken = true; } // game uses only the new Input System; use the on-screen button instead
            }

            // Run button actions here rather than inside OnGUI.
            while (_pending.Count > 0)
            {
                var a = _pending.Dequeue();
                try { a(); }
                catch (Exception e)
                {
                    var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                    _status = "Error: " + inner.Message;
                    LoggerInstance.Error(inner.ToString());
                }
            }

            ApplySpeed();
        }

        private void ApplySpeed()
        {
            float current = Time.timeScale;
            // If the game changed timeScale since we last touched it (e.g. Time Flux, pause), remember its value.
            if (Math.Abs(current - _lastAppliedScale) > 0.0001f) _gameTimeScale = current;

            if (_speedOn)
            {
                float target = _gameTimeScale * Mathf.Max(0.01f, _speedMultiplier.Value);
                if (Math.Abs(current - target) > 0.0001f) Time.timeScale = target;
                _lastAppliedScale = target;
            }
            else if (_lastAppliedScale >= 0f)
            {
                Time.timeScale = _gameTimeScale; // hand control back to the game
                _lastAppliedScale = -1f;
            }
        }

        // ---------------------------------------------------------------- GUI

        public override void OnGUI()
        {
            if (!_showPanel)
            {
                if (GUI.Button(new Rect(10, 10, 60, 24), "RI+")) _showPanel = true;
                return;
            }

            const float pad = 8f, bh = 26f, gap = 4f;
            float w = _panel.width - pad * 2;
            int buttons = 15;
            _panel.height = 28 + buttons * (bh + gap) + 50;

            GUI.Box(_panel, "Revolution Idle Helper");
            float x = _panel.x + pad, y = _panel.y + 24;

            bool Btn(string label)
            {
                var r = new Rect(x, y, w, bh);
                y += bh + gap;
                return GUI.Button(r, label);
            }

            if (Btn("Add 500M Souls")) _pending.Enqueue(AddSouls);
            if (Btn("Reset Souls Flag")) _pending.Enqueue(ResetSoulsFlag);
            if (Btn("Reach Infinity")) _pending.Enqueue(() => RunReset("Infinity", _ovInfinity.Value));
            if (Btn("Reach Eternity")) _pending.Enqueue(() => RunReset("Eternity", _ovEternity.Value));
            if (Btn("Reach Unity")) _pending.Enqueue(() => RunReset("Unity", _ovUnity.Value));
            if (Btn("Unlock All Achievements")) _pending.Enqueue(UnlockAchievements);
            if (Btn("Buy All Animals")) _pending.Enqueue(BuyAllAnimals);
            if (Btn("x1,000 Score")) _pending.Enqueue(() => Multiply("Score", _ovScore.Value, "score",
                new[] { "score", "currentScore", "playerScore", "scoreAmount", "scoreValue" }, 1000d));
            if (Btn("x10 Stardust")) _pending.Enqueue(() => Multiply("Stardust", _ovStardust.Value, "stardust",
                new[] { "stardust", "currentStardust", "stardustAmount", "stardustValue", "starDust" }, 10d));
            if (Btn("x10 IP")) _pending.Enqueue(() => Multiply("IP", _ovIP.Value, "infinityPoint",
                new[] { "infinityPoints", "infinityPoint", "ip", "currentIP", "currentInfinityPoints", "infPoints", "infinityPts" }, 10d));
            if (Btn("x10 EP")) _pending.Enqueue(() => Multiply("EP", _ovEP.Value, "eternityPoint",
                new[] { "eternityPoints", "eternityPoint", "ep", "currentEP", "currentEternityPoints", "eterPoints", "eternityPts" }, 10d));
            if (Btn(_speedOn ? $"Speed x{_speedMultiplier.Value:0.##}: ON" : $"Speed x{_speedMultiplier.Value:0.##}: OFF"))
            {
                _speedOn = !_speedOn;
                _status = _speedOn ? $"Speed x{_speedMultiplier.Value:0.##} on (stacks with Time Flux)." : "Speed back to normal.";
            }
            if (Btn("Dump game members")) _pending.Enqueue(() => _status = "Wrote " + GameBridge.Dump(MelonEnvironment.UserDataDirectory));
            if (Btn("Hide panel (" + _key + ")")) _showPanel = false;

            y += gap;
            GUI.Label(new Rect(x, y, w, 46), _status);
        }

        // ---------------------------------------------------------------- actions

        private MethodInfo Resolve(string key, string ov, GameBridge.Search search)
        {
            var cacheKey = key + "|" + ov;
            if (_cache.TryGetValue(cacheKey, out var m)) return m;
            m = GameBridge.FindMethod(ov, search, out var desc);
            if (m == null) throw new MissingMethodException($"{key}: no matching game method found. Use 'Dump game members' and set Override_{key} in MelonPreferences.cfg.");
            LoggerInstance.Msg($"{key} -> {desc}");
            _cache[cacheKey] = m;
            return m;
        }

        private void Call(string key, string ov, GameBridge.Search search, string done, double amount = 0)
        {
            var m = Resolve(key, ov, search);
            GameBridge.Invoke(m, amount);
            _status = done;
            LoggerInstance.Msg(done + " via " + GameBridge.Describe(m));
        }

        private static readonly GameBridge.Search SoulsSearch = new GameBridge.Search
        {
            ExactNames = new[] { "DebugAddSouls", "Debug_AddSouls", "DebugSouls", "AddDebugSouls", "DebugGiveSouls", "CheatSouls", "AddSoulsDebug" },
            MustContainAll = new[] { "Soul" },
            MustContainAny = new[] { "Debug", "Cheat", "Add", "Give", "Grant" },
            Prefer = new[] { "Debug", "Cheat", "Add" },
            TypeHints = new[] { "Debug", "Cheat", "Soul" },
            SkipUiTypes = true,
        };

        private static readonly string[] SoulNames = { "souls", "soul", "currentSouls", "soulsAmount", "soulAmount", "soulCount", "soulsValue" };

        private void AddSouls()
        {
            double amount = _soulsAmount.Value;
            const GameBridge.Op add = GameBridge.Op.Add;
            string before = GameBridge.ReadResource(_ovSoulsValue.Value, "soul", SoulNames, ResourceTypeHints, add);

            // 1. The game's own debug function.
            MethodInfo debug = null;
            Exception debugError = null;
            try
            {
                debug = Resolve("AddSouls", _ovSouls.Value, SoulsSearch);
                GameBridge.Invoke(debug, amount);
            }
            catch (Exception e)
            {
                debugError = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                LoggerInstance.Warning("Debug souls function failed: " + debugError.Message);
            }

            string after = GameBridge.ReadResource(_ovSoulsValue.Value, "soul", SoulNames, ResourceTypeHints, add);
            if (debugError == null && before != null && after != null && before != after)
            {
                _status = "Added souls via the debug function.";
                LoggerInstance.Msg($"Souls {before} -> {after} via {GameBridge.Describe(debug)}");
                return;
            }
            if (debugError == null && before == null)
            {
                _status = "Called the debug function, but could not find the souls value to confirm it. Set Override_SoulsValue.";
                LoggerInstance.Msg("Called " + GameBridge.Describe(debug));
                return;
            }

            // 2. Debug function missing, failed, or had no effect (e.g. its one-time flag is set): add to souls directly.
            if (debugError == null) LoggerInstance.Msg("Debug function ran but souls did not change; adding directly.");
            var result = GameBridge.ModifyResource(_ovSoulsValue.Value, "soul", SoulNames, ResourceTypeHints, add, amount);
            if (result == null)
                throw new MissingFieldException("Add Souls: debug function " + (debugError != null ? "failed (" + debugError.Message + ")" : "had no effect") +
                                                " and no souls value was found. Use 'Dump game members' and set Override_AddSouls or Override_SoulsValue.");
            _status = $"Added {amount:0,0} souls directly.";
            LoggerInstance.Msg("Souls added directly: " + result);
        }

        private void ResetSoulsFlag()
        {
            Type owner = null;
            try { owner = Resolve("AddSouls", _ovSouls.Value, SoulsSearch).DeclaringType; } catch { }

            var changed = GameBridge.SetBoolFlags(_ovSoulsFlag.Value, owner,
                mustContainAll: new[] { "Soul" },
                mustContainAny: new[] { "Debug", "Added", "Used", "Given", "Claimed", "Got", "Received", "Cheat", "Flag", "Once" },
                value: false);

            if (changed.Count == 0)
                throw new MissingFieldException("Souls flag: no matching bool found. Use 'Dump game members' and set Override_SoulsFlag.");
            _status = "Souls flag reset - you can add souls again.";
            foreach (var c in changed) LoggerInstance.Msg("Reset flag " + c);
        }

        private void RunReset(string layer, string ov)
        {
            var search = new GameBridge.Search
            {
                ExactNames = new[] { layer, "Do" + layer, layer + "Reset", "Reset" + layer, "Perform" + layer, "Reach" + layer, "Go" + layer, "Trigger" + layer, "On" + layer + "Click", "On" + layer + "Button", layer + "Button", "Debug" + layer },
                MustContainAll = new[] { layer },
                MustContainAny = new[] { "Reset", "Do", "Perform", "Reach", "Trigger", "Go", "Prestige", "Click", "Button", "Debug", "Force" },
                Prefer = new[] { "Do", "Reset", "Perform", "Force", "Debug" },
                TypeHints = new[] { layer, "Prestige", "Reset", "Manager" },
            };
            Call(layer, ov, search, $"{layer} reset triggered.");
        }

        private void UnlockAchievements()
        {
            var search = new GameBridge.Search
            {
                ExactNames = new[] { "UnlockAllAchievements", "DebugUnlockAllAchievements", "CompleteAllAchievements", "UnlockAll", "CompleteAll", "GiveAllAchievements" },
                MustContainAll = new[] { "Achievement" },
                MustContainAny = new[] { "UnlockAll", "CompleteAll", "GiveAll", "AllAchievement" },
                Prefer = new[] { "Unlock", "All", "Debug" },
                TypeHints = new[] { "Achievement" },
            };
            Call("UnlockAchievements", _ovAchievements.Value, search, "All achievements unlocked.");
        }

        private static readonly string[] ResourceTypeHints = { "Player", "Save", "Data", "Game", "Manager", "Currency", "Resource", "Stats" };

        private void Multiply(string label, string ov, string keyword, string[] exactNames, double factor)
        {
            var result = GameBridge.MultiplyResource(ov, keyword, exactNames, ResourceTypeHints, factor);
            if (result == null)
                throw new MissingFieldException($"{label}: no matching value found (is a save loaded?). Use 'Dump game members' and set Override_{label}.");
            _status = $"{label} x{factor:#,0}.";
            LoggerInstance.Msg($"{label} x{factor:#,0}: {result}");
        }

        private void BuyAllAnimals()
        {
            var search = new GameBridge.Search
            {
                ExactNames = new[] { "BuyAllAnimals", "BuyAllAnimal", "DebugBuyAllAnimals", "UnlockAllAnimals", "BuyAll", "BuyMaxAll" },
                MustContainAll = new[] { "Animal" },
                MustContainAny = new[] { "Buy", "Purchase", "Unlock" },
                Prefer = new[] { "All", "Buy", "Max" },
                TypeHints = new[] { "Animal" },
            };
            Call("BuyAllAnimals", _ovAnimals.Value, search, "Bought all animals.");
        }
    }
}
