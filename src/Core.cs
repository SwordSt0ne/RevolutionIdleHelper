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
    public partial class Core : MelonMod
    {
        // ---------------------------------------------------------------- preferences
        private MelonPreferences_Category _prefs;
        private MelonPreferences_Entry<string> _toggleKey;
        private MelonPreferences_Entry<double> _soulsAmount;
        private MelonPreferences_Entry<float> _speedMultiplier;
        private MelonPreferences_Entry<float> _autoInterval;
        private MelonPreferences_Entry<string> _editorMember, _editorValue, _customMultiplier;
        private MelonPreferences_Entry<string> _ovCanInfinity, _ovCanEternity, _ovCanUnity;
        private MelonPreferences_Entry<string> _ovSouls, _ovInfinity, _ovEternity, _ovUnity, _ovAchievements, _ovAnimals, _ovScore, _ovStardust, _ovSoulsValue, _ovIP, _ovEP;

        // ---------------------------------------------------------------- state
        private bool _showPanel = true;
        private bool _speedOn;
        private float _gameTimeScale = 1f;   // what the game itself wants (e.g. Time Flux)
        private float _lastAppliedScale = -1f;
        private KeyCode _key = KeyCode.F8;
        private bool _legacyInputBroken, _speedBroken;
        private string _status = "Ready.";
        private readonly Queue<Action> _pending = new Queue<Action>();
        private readonly Dictionary<string, MethodInfo> _cache = new Dictionary<string, MethodInfo>();

        // auto-prestige
        private readonly string[] _layers = { "Infinity", "Eternity", "Unity" };
        private readonly bool[] _auto = new bool[3];
        private readonly System.Diagnostics.Stopwatch _autoClock = new System.Diagnostics.Stopwatch();
        private readonly Dictionary<string, Func<bool>> _checks = new Dictionary<string, Func<bool>>();
        private readonly HashSet<string> _checkSearched = new HashSet<string>();

        // value editor
        private string _editMember = "", _editValue = "", _multText = "";
        private bool _textFieldBroken;

        public override void OnInitializeMelon()
        {
            GameBridge.Log = LoggerInstance;

            _prefs = MelonPreferences.CreateCategory("RevolutionIdleHelper", "Revolution Idle Helper");
            _toggleKey = _prefs.CreateEntry("ToggleKey", "F8", description: "Key that shows/hides the panel (UnityEngine.KeyCode name).");
            _soulsAmount = _prefs.CreateEntry("SoulsAmount", 500_000_000d, description: "Amount passed to the debug souls function when it takes an amount.");
            _speedMultiplier = _prefs.CreateEntry("SpeedMultiplier", 10f, description: "Multiplier applied on top of the game's own time scale.");

            const string ovHelp = "Optional 'TypeName.MemberName' to use instead of auto-detection. Use the panel's 'Dump game members' button to list candidates.";
            _ovSouls = _prefs.CreateEntry("Override_AddSouls", "", description: ovHelp);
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

            _autoInterval = _prefs.CreateEntry("AutoPrestigeInterval", 5f, description: "Seconds between auto-prestige attempts.");
            _ovCanInfinity = _prefs.CreateEntry("Override_CanInfinity", "", description: "Optional 'TypeName.Member' bool check used by Auto Infinity to see if an Infinity is available.");
            _ovCanEternity = _prefs.CreateEntry("Override_CanEternity", "", description: "Optional 'TypeName.Member' bool check used by Auto Eternity.");
            _ovCanUnity = _prefs.CreateEntry("Override_CanUnity", "", description: "Optional 'TypeName.Member' bool check used by Auto Unity.");
            _editorMember = _prefs.CreateEntry("EditorMember", "", description: "Value editor: the 'TypeName.MemberName' last used (also used if the game can't show text boxes).");
            _editorValue = _prefs.CreateEntry("EditorValue", "", description: "Value editor: the value to set (used if the game can't show text boxes).");
            _customMultiplier = _prefs.CreateEntry("CustomMultiplier", "", description: "Factor for the Score/Stardust/IP/EP buttons, e.g. 1e6. Blank = defaults (x1,000 Score, x10 the rest).");
            _multText = _customMultiplier.Value;
            _editMember = _editorMember.Value;
            _editValue = _editorValue.Value;

            if (!Enum.TryParse(_toggleKey.Value, true, out _key)) _key = KeyCode.F8;
            LoggerInstance.Msg($"Loaded. Press {_key} to toggle the panel.");
        }

        // ---------------------------------------------------------------- update loop

        public override void OnUpdate()
        {
            if (!_legacyInputBroken)
            {
                try { if (U_KeyDown(_key)) _showPanel = !_showPanel; }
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

            if (!_speedBroken)
            {
                try { ApplySpeed(); }
                catch (Exception e) { _speedBroken = true; _speedOn = false; _status = "Error: speed control unavailable (" + e.Message + ")"; LoggerInstance.Error(e.ToString()); }
            }
            try { AutoPrestige(); }
            catch (Exception e) { Array.Clear(_auto, 0, _auto.Length); _status = "Error: auto prestige stopped (" + e.Message + ")"; LoggerInstance.Error(e.ToString()); }
        }

        // ---------------------------------------------------------------- auto-prestige

        private void AutoPrestige()
        {
            if (!_auto[0] && !_auto[1] && !_auto[2]) { _autoClock.Reset(); return; }
            // Real seconds, unaffected by the speed-up (a Stopwatch needs no Unity API).
            if (!_autoClock.IsRunning) _autoClock.Start();
            if (_autoClock.Elapsed.TotalSeconds < Math.Max(0.5f, _autoInterval.Value)) return;
            _autoClock.Restart();

            // Highest layer first: an Eternity also covers what an Infinity would have done.
            for (int i = _layers.Length - 1; i >= 0; i--)
            {
                if (!_auto[i]) continue;
                var layer = _layers[i];
                try
                {
                    var check = GetCheck(layer);
                    if (check != null && !check()) continue; // not available yet
                    RunReset(layer, ResetOverride(layer));
                    _status = $"Auto {layer}: reset done" + (check == null ? " (no availability check found; resetting on the timer)." : ".");
                    return; // one reset per tick
                }
                catch (Exception e)
                {
                    var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                    _auto[i] = false;
                    _status = $"Auto {layer} turned off: {inner.Message}";
                    LoggerInstance.Error(inner.ToString());
                }
            }
        }

        private string ResetOverride(string layer) =>
            layer == "Infinity" ? _ovInfinity.Value : layer == "Eternity" ? _ovEternity.Value : _ovUnity.Value;

        private Func<bool> GetCheck(string layer)
        {
            if (_checkSearched.Contains(layer)) return _checks.TryGetValue(layer, out var c) ? c : null;
            _checkSearched.Add(layer);
            var ov = layer == "Infinity" ? _ovCanInfinity.Value : layer == "Eternity" ? _ovCanEternity.Value : _ovCanUnity.Value;
            var names = new[]
            {
                "Can" + layer, "Can" + layer + "Reset", "CanReset" + layer, "CanDo" + layer, "CanReach" + layer, "CanPerform" + layer,
                "CanGo" + layer, "Can" + layer + "Now", layer + "Available", "Is" + layer + "Available", "Is" + layer + "Ready",
                layer + "Ready", "Can" + layer + "Prestige", "CanPrestige" + layer,
            };
            var check = GameBridge.FindBoolCheck(ov, names, new[] { layer, "Prestige", "Reset", "Manager" });
            if (check == null) LoggerInstance.Warning($"Auto {layer}: no availability check found, so it will reset every {_autoInterval.Value:0.#}s. Set Override_Can{layer} to fix.");
            if (check != null) _checks[layer] = check;
            return check;
        }

        // Unity calls kept in their own methods (see the note in Ui.cs about stripped IL2CPP methods).
        private static bool U_KeyDown(KeyCode k) => Input.GetKeyDown(k);
        private static float U_GetTimeScale() => Time.timeScale;
        private static void U_SetTimeScale(float v) => Time.timeScale = v;

        private void ApplySpeed()
        {
            float current = U_GetTimeScale();
            // If the game changed timeScale since we last touched it (e.g. Time Flux, pause), remember its value.
            if (Math.Abs(current - _lastAppliedScale) > 0.0001f) _gameTimeScale = current;

            if (_speedOn)
            {
                float target = _gameTimeScale * Math.Max(0.01f, _speedMultiplier.Value);
                if (Math.Abs(current - target) > 0.0001f) U_SetTimeScale(target);
                _lastAppliedScale = target;
            }
            else if (_lastAppliedScale >= 0f)
            {
                U_SetTimeScale(_gameTimeScale); // hand control back to the game
                _lastAppliedScale = -1f;
            }
        }

        // ---------------------------------------------------------------- GUI

        // ---------------------------------------------------------------- custom multiplier

        /// <summary>The typed multiplier if it is a valid positive number, otherwise the button's default.</summary>
        private double Factor(double fallback)
        {
            var text = (_textFieldBroken ? _customMultiplier.Value : _multText) ?? "";
            text = text.Trim().TrimStart('x', 'X').Replace(",", "").Replace("_", "");
            return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f)
                   && f > 0 && !double.IsInfinity(f) ? f : fallback;
        }

        private static string FormatFactor(double f) =>
            f >= 1e6 ? f.ToString("0.##e0", System.Globalization.CultureInfo.InvariantCulture)
                     : f.ToString("#,0.###", System.Globalization.CultureInfo.InvariantCulture);

        // ---------------------------------------------------------------- value editor

        private void SyncEditor()
        {
            if (_textFieldBroken)
            {
                MelonPreferences.Load(); // pick up edits made to the cfg file while the game runs
                _customMultiplier = _prefs.CreateEntry("CustomMultiplier", "", description: "Factor for the Score/Stardust/IP/EP buttons, e.g. 1e6. Blank = defaults (x1,000 Score, x10 the rest).");
            _multText = _customMultiplier.Value;
            _editMember = _editorMember.Value;
                _editValue = _editorValue.Value;
            }
            else if (_editorMember.Value != _editMember)
            {
                _editorMember.Value = _editMember; // remember the member for next time
                MelonPreferences.Save();
            }
        }

        private void EditorRead()
        {
            SyncEditor();
            var v = GameBridge.ReadMember(_editMember);
            if (!_textFieldBroken) _editValue = v;
            _status = $"{_editMember} = {v}";
        }

        private void EditorSet()
        {
            SyncEditor();
            var r = GameBridge.WriteMember(_editMember, _editValue);
            _status = "Set " + r;
            LoggerInstance.Msg("Value editor: " + r);
        }

        // ---------------------------------------------------------------- actions

        private MethodInfo Resolve(string key, string ov, GameBridge.Search search)
        {
            var cacheKey = key + "|" + ov;
            if (_cache.TryGetValue(cacheKey, out var m)) return m;
            m = GameBridge.FindMethod(ov, search, out var desc);
            if (m == null) throw new MissingMethodException($"{key}: no matching game method found. Use 'Dump game members' and send the file, or set Override_{key} in MelonPreferences.cfg.");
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

        // ---- Where things live in Revolution Idle (v1.098, from the member dump). Used unless an Override_ is set;
        // if a game update renames one, the mod falls back to searching by name.
        private const string GameSouls = "InventoryData.soul";          // ObscuredInt (anti-cheat int), max ~2.1 billion
        private const string GameScore = "GameData.score";              // BigDouble
        private const string GameStardust = "InfinityData.stardust";    // BigDouble
        private const string GameIP = "InfinityData.IP";                // BigDouble
        private const string GameEP = "EternityData.EP";                // BigDouble
        private const string GameInfinity = "InfinityController.ResetInfinity";
        private const string GameEternity = "EternityController.ResetEternity";

        private static string Pick(string pref, string builtIn) => string.IsNullOrEmpty(pref) ? builtIn : pref;

        private static readonly string[] SoulNames = { "souls", "soul", "currentSouls", "soulsAmount", "soulAmount", "soulCount", "soulsValue" };

        /// <summary>Changes a value at its known location, or (if the game changed and no override is set) one found by name.</summary>
        private string ModifyKnown(string pref, string builtIn, string keyword, string[] names, GameBridge.Op op, double amount)
        {
            var result = GameBridge.ModifyResource(Pick(pref, builtIn), keyword, names, ResourceTypeHints, op, amount);
            if (result == null && string.IsNullOrEmpty(pref))
            {
                LoggerInstance.Warning($"{builtIn} not found (game updated?); searching by name instead.");
                result = GameBridge.ModifyResource("", keyword, names, ResourceTypeHints, op, amount);
            }
            return result;
        }

        private void AddSouls()
        {
            double amount = _soulsAmount.Value;

            // Only if you've pointed Override_AddSouls at a game function; this game build has no debug souls function.
            if (!string.IsNullOrEmpty(_ovSouls.Value))
            {
                var m = GameBridge.FindMethod(_ovSouls.Value, new GameBridge.Search(), out var desc)
                        ?? throw new MissingMethodException($"Override_AddSouls '{_ovSouls.Value}' not found.");
                GameBridge.Invoke(m, amount);
                _status = $"Called {desc}.";
                LoggerInstance.Msg("Add Souls via " + desc);
                return;
            }

            var result = ModifyKnown(_ovSoulsValue.Value, GameSouls, "soul", SoulNames, GameBridge.Op.Add, amount)
                         ?? throw new MissingFieldException("Add Souls: souls value not found (is a save loaded?). Set Override_SoulsValue.");
            _status = $"Added {FormatSouls(amount)} souls.";
            LoggerInstance.Msg("Souls added: " + result);
        }

        private const string NeedsFullDump =
            " isn't wired up yet for this game version: it needs game objects the mod can't safely make up. " +
            "Click 'Dump game members' (it now lists the key classes in full) and send the new file.";

        private void RunReset(string layer, string ov)
        {
            if (layer == "Unity" && string.IsNullOrEmpty(ov))
                // The real Unity prestige is UnityController.Unite(UnityZodiac zodiac): it needs the zodiac you pick.
                throw new NotSupportedException("Reach Unity" + NeedsFullDump);

            var builtIn = layer == "Infinity" ? GameInfinity : layer == "Eternity" ? GameEternity : "";
            var search = new GameBridge.Search
            {
                ExactNames = new[] { "Reset" + layer, layer + "Reset", "Do" + layer, "Perform" + layer, "Reach" + layer, "Trigger" + layer },
                MustContainAll = new[] { layer },
                MustContainAny = new[] { "Reset", "Do", "Perform", "Reach", "Trigger", "Prestige" },
                Prefer = new[] { "Reset", "Do", "Perform" },
                TypeHints = new[] { layer, "Controller", "Prestige" },
            };
            Call(layer, Pick(ov, builtIn), search, $"{layer} reset triggered.");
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
            if (string.IsNullOrEmpty(_ovAchievements.Value) && GameBridge.FindMethod("", search, out _) == null)
                // GameData.UnlockAchievement(int id) exists, but the list of achievement ids isn't in the first dump.
                throw new NotSupportedException("Unlock All Achievements" + NeedsFullDump);
            Call("UnlockAchievements", _ovAchievements.Value, search, "All achievements unlocked.");
        }

        private static readonly string[] ResourceTypeHints = { "Player", "Save", "Data", "Game", "Manager", "Currency", "Resource", "Stats" };

        private void Multiply(string label, string ov, string keyword, string[] exactNames, double factor)
        {
            var builtIn = label == "Score" ? GameScore : label == "Stardust" ? GameStardust : label == "IP" ? GameIP : label == "EP" ? GameEP : "";
            var result = ModifyKnown(ov, builtIn, keyword, exactNames, GameBridge.Op.Multiply, factor);
            if (result == null)
                throw new MissingFieldException($"{label}: no matching value found (is a save loaded?). Use 'Dump game members' and set Override_{label}.");
            _status = $"{label} x{FormatFactor(factor)}.";
            LoggerInstance.Msg($"{label} x{FormatFactor(factor)}: {result}");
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
            if (string.IsNullOrEmpty(_ovAnimals.Value) && GameBridge.FindMethod("", search, out _) == null)
                // EternityData.BuyAnimal(int[] ids) exists, but it needs the animal ids.
                throw new NotSupportedException("Buy All Animals" + NeedsFullDump);
            Call("BuyAllAnimals", _ovAnimals.Value, search, "Bought all animals.");
        }
    }
}
