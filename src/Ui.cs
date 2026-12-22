using System;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

namespace RevolutionIdleHelper
{
    /// <summary>The on-screen panel (Unity IMGUI), drawn with a custom dark theme.</summary>
    public partial class Core
    {
        // ---------------------------------------------------------------- layout constants (unscaled pixels)
        private const float PanelW = 580f, TitleH = 30f, Pad = 10f, Gap = 5f, RowH = 28f, HeaderH = 22f, StatusH = 40f;

        // ---------------------------------------------------------------- state
        private Rect _panel = new Rect(20, 80, PanelW, 0);
        private bool _minimized, _dragging, _uiLoaded;
        private float _dragDx, _dragDy;
        private MelonPreferences_Entry<float> _panelX, _panelY, _uiScale;

        // ---------------------------------------------------------------- theme
        private static readonly Color CBg = new Color(0.075f, 0.08f, 0.105f, 0.97f);
        private static readonly Color CBorder = new Color(0.32f, 0.36f, 0.5f, 1f);
        private static readonly Color CTitle = new Color(0.12f, 0.13f, 0.18f, 1f);
        private static readonly Color CAccent = new Color(0.36f, 0.78f, 0.95f, 1f);
        private static readonly Color CText = new Color(0.9f, 0.92f, 0.96f, 1f);
        private static readonly Color CMuted = new Color(0.58f, 0.62f, 0.72f, 1f);
        private static readonly Color CBtn = new Color(0.17f, 0.185f, 0.24f, 1f);
        private static readonly Color CGreen = new Color(0.14f, 0.42f, 0.28f, 1f);
        private static readonly Color CPurple = new Color(0.36f, 0.22f, 0.55f, 1f);
        private static readonly Color COrange = new Color(0.58f, 0.33f, 0.12f, 1f);
        private static readonly Color COn = new Color(0.12f, 0.5f, 0.66f, 1f);
        private static readonly Color CField = new Color(0.04f, 0.045f, 0.06f, 1f);
        private static readonly Color COk = new Color(0.45f, 0.9f, 0.55f, 1f);
        private static readonly Color CErr = new Color(1f, 0.45f, 0.42f, 1f);

        private enum Tone { Normal, Green, Purple, Orange, On }

        private bool _stylesReady, _stylesBroken;
        private Texture2D _texBg, _texBorder, _texTitle, _texAccent, _texField;
        private GUIStyle _sTitle, _sSmall, _sHeader, _sStatus, _sField, _sTitleBtn;
        private readonly GUIStyle[] _sBtn = new GUIStyle[5];

        private static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1);
            t.hideFlags = HideFlags.HideAndDontSave; // survive scene loads
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static Color Shade(Color c, float k) => new Color(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), c.a);

        private GUIStyle MakeButton(Color baseColor, int fontSize = 12)
        {
            var s = new GUIStyle(GUI.skin.button);
            s.normal.background = Tex(baseColor);
            s.hover.background = Tex(Shade(baseColor, 1.3f));
            s.active.background = Tex(Shade(baseColor, 1.6f));
            s.focused.background = s.normal.background;
            s.normal.textColor = CText;
            s.hover.textColor = Color.white;
            s.active.textColor = Color.white;
            s.focused.textColor = CText;
            s.fontSize = fontSize;
            s.alignment = TextAnchor.MiddleCenter;
            s.border = new RectOffset(0, 0, 0, 0);
            s.padding = new RectOffset(6, 6, 3, 3);
            return s;
        }

        private static GUIStyle MakeLabel(int size, Color color, FontStyle fs = FontStyle.Normal, TextAnchor a = TextAnchor.MiddleLeft)
        {
            var s = new GUIStyle(GUI.skin.label);
            s.fontSize = size;
            s.fontStyle = fs;
            s.alignment = a;
            s.normal.textColor = color;
            s.wordWrap = false;
            s.clipping = TextClipping.Clip;
            return s;
        }

        /// <summary>Builds the theme. Some IL2CPP builds strip parts of IMGUI; then the default look is used.</summary>
        private void EnsureStyles()
        {
            if (_stylesBroken) return;
            if (_stylesReady && _texBg != null) return; // textures can be destroyed; rebuild if so
            try
            {
                _texBg = Tex(CBg);
                _texBorder = Tex(CBorder);
                _texTitle = Tex(CTitle);
                _texAccent = Tex(CAccent);
                _texField = Tex(CField);

                _sBtn[(int)Tone.Normal] = MakeButton(CBtn);
                _sBtn[(int)Tone.Green] = MakeButton(CGreen);
                _sBtn[(int)Tone.Purple] = MakeButton(CPurple);
                _sBtn[(int)Tone.Orange] = MakeButton(COrange);
                _sBtn[(int)Tone.On] = MakeButton(COn);
                _sTitleBtn = MakeButton(CTitle, 14);

                _sTitle = MakeLabel(14, Color.white, FontStyle.Bold);
                _sSmall = MakeLabel(11, CMuted);
                _sHeader = MakeLabel(11, CAccent, FontStyle.Bold);
                _sStatus = MakeLabel(12, CText);
                _sStatus.wordWrap = true;
                _sStatus.alignment = TextAnchor.UpperLeft;

                _sField = new GUIStyle(GUI.skin.textField);
                _sField.normal.background = _texField;
                _sField.hover.background = _texField;
                _sField.focused.background = _texField;
                _sField.normal.textColor = CText;
                _sField.hover.textColor = CText;
                _sField.focused.textColor = Color.white;
                _sField.fontSize = 12;
                _sField.alignment = TextAnchor.MiddleLeft;
                _sField.padding = new RectOffset(6, 6, 3, 3);
                _sField.border = new RectOffset(0, 0, 0, 0);

                _stylesReady = true;
            }
            catch (Exception e)
            {
                _stylesBroken = true;
                LoggerInstance.Warning("Custom panel theme unavailable, using Unity's default look: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- drawing helpers (fall back to plain IMGUI)

        private bool Button(Rect r, string text, Tone tone = Tone.Normal) =>
            _stylesReady ? GUI.Button(r, text, _sBtn[(int)tone]) : GUI.Button(r, text);

        private void Label(Rect r, string text, GUIStyle style)
        {
            if (_stylesReady) GUI.Label(r, text, style); else GUI.Label(r, text);
        }

        private string Field(Rect r, string text) =>
            _stylesReady ? GUI.TextField(r, text ?? "", _sField) : GUI.TextField(r, text ?? "");

        private void Fill(Rect r, Texture2D tex)
        {
            if (_stylesReady && tex != null) GUI.DrawTexture(r, tex);
        }

        /// <summary>Section header with an accent underline; returns the y below it.</summary>
        private float Header(float x, float y, float w, string text, string note = null)
        {
            Label(new Rect(x, y, w, HeaderH - 4), text.ToUpperInvariant(), _sHeader);
            if (note != null)
            {
                if (_stylesReady) _sSmall.alignment = TextAnchor.MiddleRight;
                Label(new Rect(x, y, w, HeaderH - 4), note, _sSmall);
                if (_stylesReady) _sSmall.alignment = TextAnchor.MiddleLeft;
            }
            Fill(new Rect(x, y + HeaderH - 5, w, 1), _texBorder);
            return y + HeaderH;
        }

        /// <summary>Splits a row into n equal cells.</summary>
        private static Rect Cell(float x, float y, float w, int n, int i)
        {
            float cw = (w - Gap * (n - 1)) / n;
            return new Rect(x + i * (cw + Gap), y, cw, RowH);
        }

        private string StatusColorTag()
        {
            var s = _status ?? "";
            if (s.StartsWith("Error") || s.Contains("turned off") || s.Contains("not found") || s.Contains("no matching") || s.Contains("failed"))
                return "err";
            return s == "Ready." ? "idle" : "ok";
        }

        // ---------------------------------------------------------------- panel

        private float Scale()
        {
            float s = _uiScale != null ? _uiScale.Value : 0f;
            if (s <= 0f) s = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.5f); // auto: match 1080p size on any screen
            return s;
        }

        private void LoadUiPrefs()
        {
            if (_uiLoaded) return;
            _uiLoaded = true;
            _panelX = _prefs.CreateEntry("PanelX", 20f, description: "Panel position (saved when you drag the title bar).");
            _panelY = _prefs.CreateEntry("PanelY", 80f);
            _uiScale = _prefs.CreateEntry("UiScale", 0f, description: "Panel size. 0 = automatic (based on screen height), 1 = 1080p size, 1.5 = 50% bigger.");
            _panel.x = _panelX.Value;
            _panel.y = _panelY.Value;
        }

        public override void OnGUI()
        {
            LoadUiPrefs();
            EnsureStyles();

            float scale = Scale();
            var oldMatrix = GUI.matrix;
            try { GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f)); } catch { scale = 1f; }
            try { DrawUi(scale); }
            finally { GUI.matrix = oldMatrix; }
        }

        private void DrawUi(float scale)
        {
            if (!_showPanel)
            {
                if (Button(new Rect(10, 10, 74, 26), "RI Helper", Tone.On)) _showPanel = true;
                return;
            }

            float innerW = PanelW - Pad * 2;
            float colW = (innerW - Pad) / 2f;

            // Keep the panel on screen (in unscaled units).
            float maxX = Screen.width / scale - 60f, maxY = Screen.height / scale - TitleH;
            _panel.x = Mathf.Clamp(_panel.x, 60f - PanelW, Mathf.Max(0f, maxX));
            _panel.y = Mathf.Clamp(_panel.y, 0f, Mathf.Max(0f, maxY));

            var titleRect = new Rect(_panel.x, _panel.y, PanelW, TitleH);
            var minRect = new Rect(_panel.x + PanelW - 62, _panel.y + 3, 28, TitleH - 6);
            var closeRect = new Rect(_panel.x + PanelW - 32, _panel.y + 3, 28, TitleH - 6);
            HandleDrag(titleRect, minRect, closeRect);

            // ---- frame
            Fill(new Rect(_panel.x - 1, _panel.y - 1, PanelW + 2, _panel.height + 2), _texBorder);
            if (_stylesReady) Fill(_panel, _texBg); else GUI.Box(_panel, "");
            Fill(titleRect, _texTitle);
            Fill(new Rect(_panel.x, _panel.y + TitleH - 2, PanelW, 2), _texAccent);

            Label(new Rect(_panel.x + Pad, _panel.y, 220, TitleH), "Revolution Idle Helper", _sTitle);
            Label(new Rect(_panel.x + Pad + 205, _panel.y, 260, TitleH), $"v1.0  ·  {_key} to hide  ·  drag to move", _sSmall);
            if (_stylesReady ? GUI.Button(minRect, _minimized ? "+" : "–", _sTitleBtn) : GUI.Button(minRect, _minimized ? "+" : "-"))
                _minimized = !_minimized;
            if (_stylesReady ? GUI.Button(closeRect, "×", _sTitleBtn) : GUI.Button(closeRect, "x"))
                _showPanel = false;

            if (_minimized)
            {
                _panel.height = TitleH;
                return;
            }

            float top = _panel.y + TitleH + Pad;
            float left = DrawLeftColumn(_panel.x + Pad, top, colW);
            float right = DrawRightColumn(_panel.x + Pad * 2 + colW, top, colW);
            float y = Mathf.Max(left, right) + Gap;

            // ---- status bar
            var statusRect = new Rect(_panel.x + Pad, y, innerW, StatusH);
            Fill(statusRect, _texField);
            var tag = StatusColorTag();
            if (_stylesReady)
            {
                Fill(new Rect(statusRect.x, statusRect.y, 3, statusRect.height), tag == "err" ? Tex1(CErr) : tag == "ok" ? Tex1(COk) : _texBorder);
                _sStatus.normal.textColor = tag == "err" ? CErr : tag == "ok" ? COk : CMuted;
            }
            Label(new Rect(statusRect.x + 10, statusRect.y + 4, statusRect.width - 14, statusRect.height - 6), _status, _sStatus);

            _panel.height = y + StatusH + Pad - _panel.y;
        }

        // Cached solid-colour textures for the status strip.
        private Texture2D _texOk, _texErr;
        private Texture2D Tex1(Color c)
        {
            if (c == COk) return _texOk != null ? _texOk : (_texOk = Tex(c));
            return _texErr != null ? _texErr : (_texErr = Tex(c));
        }

        private void HandleDrag(Rect title, Rect minBtn, Rect closeBtn)
        {
            Event e;
            try { e = Event.current; } catch { return; }
            if (e == null) return;
            var mp = e.mousePosition;

            if (e.type == EventType.MouseDown && e.button == 0 && title.Contains(mp) && !minBtn.Contains(mp) && !closeBtn.Contains(mp))
            {
                _dragging = true;
                _dragDx = mp.x - _panel.x;
                _dragDy = mp.y - _panel.y;
                e.Use();
            }
            else if (_dragging && e.type == EventType.MouseDrag)
            {
                _panel.x = mp.x - _dragDx;
                _panel.y = mp.y - _dragDy;
                e.Use();
            }
            else if (_dragging && (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                _dragging = false;
                _panelX.Value = _panel.x;
                _panelY.Value = _panel.y;
                MelonPreferences.Save();
            }
        }

        // ---------------------------------------------------------------- columns

        private float DrawLeftColumn(float x, float y, float w)
        {
            y = Header(x, y, w, "Souls");
            if (Button(Cell(x, y, w, 2, 0), $"Add {FormatSouls(_soulsAmount.Value)} Souls", Tone.Green)) _pending.Enqueue(AddSouls);
            if (Button(Cell(x, y, w, 2, 1), "Reset Souls Flag")) _pending.Enqueue(ResetSoulsFlag);
            y += RowH + Pad;

            y = Header(x, y, w, "Resources");
            float labelW = w * 0.48f;
            Label(new Rect(x, y, labelW, RowH), "Multiplier (blank = default)", _sSmall);
            if (!_textFieldBroken)
            {
                try
                {
                    var t = Field(new Rect(x + labelW, y + 2, w - labelW, RowH - 4), _multText);
                    if (t != _multText) { _multText = t; _customMultiplier.Value = t; }
                }
                catch (Exception) { _textFieldBroken = true; }
            }
            else Label(new Rect(x + labelW, y, w - labelW, RowH), (_customMultiplier.Value == "" ? "default" : _customMultiplier.Value) + "  (edit in cfg)", _sSmall);
            y += RowH + Gap;

            double fScore = Factor(1000d), fOther = Factor(10d);
            if (Button(Cell(x, y, w, 2, 0), $"x{FormatFactor(fScore)} Score", Tone.Green))
                _pending.Enqueue(() => Multiply("Score", _ovScore.Value, "score",
                    new[] { "score", "currentScore", "playerScore", "scoreAmount", "scoreValue" }, fScore));
            if (Button(Cell(x, y, w, 2, 1), $"x{FormatFactor(fOther)} Stardust", Tone.Green))
                _pending.Enqueue(() => Multiply("Stardust", _ovStardust.Value, "stardust",
                    new[] { "stardust", "currentStardust", "stardustAmount", "stardustValue", "starDust" }, fOther));
            y += RowH + Gap;
            if (Button(Cell(x, y, w, 2, 0), $"x{FormatFactor(fOther)} IP", Tone.Green))
                _pending.Enqueue(() => Multiply("IP", _ovIP.Value, "infinityPoint",
                    new[] { "infinityPoints", "infinityPoint", "ip", "currentIP", "currentInfinityPoints", "infPoints", "infinityPts" }, fOther));
            if (Button(Cell(x, y, w, 2, 1), $"x{FormatFactor(fOther)} EP", Tone.Green))
                _pending.Enqueue(() => Multiply("EP", _ovEP.Value, "eternityPoint",
                    new[] { "eternityPoints", "eternityPoint", "ep", "currentEP", "currentEternityPoints", "eterPoints", "eternityPts" }, fOther));
            y += RowH + Pad;

            y = Header(x, y, w, "Prestige now");
            if (Button(Cell(x, y, w, 3, 0), "Infinity", Tone.Purple)) _pending.Enqueue(() => RunReset("Infinity", _ovInfinity.Value));
            if (Button(Cell(x, y, w, 3, 1), "Eternity", Tone.Purple)) _pending.Enqueue(() => RunReset("Eternity", _ovEternity.Value));
            if (Button(Cell(x, y, w, 3, 2), "Unity", Tone.Purple)) _pending.Enqueue(() => RunReset("Unity", _ovUnity.Value));
            y += RowH + Pad;

            y = Header(x, y, w, "Unlocks");
            if (Button(Cell(x, y, w, 2, 0), "All Achievements")) _pending.Enqueue(UnlockAchievements);
            if (Button(Cell(x, y, w, 2, 1), "Buy All Animals")) _pending.Enqueue(BuyAllAnimals);
            y += RowH;
            return y;
        }

        private float DrawRightColumn(float x, float y, float w)
        {
            y = Header(x, y, w, "Game speed");
            string sp = $"x{_speedMultiplier.Value:0.##}";
            if (Button(new Rect(x, y, w, RowH), _speedOn ? $"Speed {sp}  ·  ON" : $"Speed {sp}  ·  OFF", _speedOn ? Tone.On : Tone.Normal))
            {
                _speedOn = !_speedOn;
                _status = _speedOn ? $"Speed {sp} on (stacks with Time Flux)." : "Speed back to normal.";
            }
            y += RowH + Pad;

            y = Header(x, y, w, "Auto prestige", $"every {_autoInterval.Value:0.#}s");
            for (int i = 0; i < _layers.Length; i++)
            {
                if (Button(Cell(x, y, w, 3, i), _layers[i] + (_auto[i] ? "  ON" : ""), _auto[i] ? Tone.On : Tone.Normal))
                {
                    _auto[i] = !_auto[i];
                    _status = $"Auto {_layers[i]} " + (_auto[i] ? "on." : "off.");
                }
            }
            y += RowH + Pad;

            y = Header(x, y, w, "Value editor");
            float lw = 56f;
            Label(new Rect(x, y, lw, RowH), "Member", _sSmall);
            Label(new Rect(x, y + RowH + Gap, lw, RowH), "Value", _sSmall);
            if (!_textFieldBroken)
            {
                try
                {
                    _editMember = Field(new Rect(x + lw, y + 2, w - lw, RowH - 4), _editMember);
                    _editValue = Field(new Rect(x + lw, y + RowH + Gap + 2, w - lw, RowH - 4), _editValue);
                }
                catch (Exception e)
                {
                    // Some IL2CPP builds strip IMGUI text fields; fall back to the config file.
                    _textFieldBroken = true;
                    LoggerInstance.Warning("Text boxes unavailable (" + e.Message + "); the value editor will use EditorMember/EditorValue from MelonPreferences.cfg.");
                }
            }
            if (_textFieldBroken)
            {
                Label(new Rect(x + lw, y, w - lw, RowH), _editorMember.Value == "" ? "(set EditorMember in cfg)" : _editorMember.Value, _sSmall);
                Label(new Rect(x + lw, y + RowH + Gap, w - lw, RowH), _editorValue.Value == "" ? "(set EditorValue in cfg)" : _editorValue.Value, _sSmall);
            }
            y += (RowH + Gap) * 2;
            if (Button(Cell(x, y, w, 2, 0), "Read")) _pending.Enqueue(EditorRead);
            if (Button(Cell(x, y, w, 2, 1), "Set", Tone.Orange)) _pending.Enqueue(EditorSet);
            y += RowH + Pad;

            y = Header(x, y, w, "Tools");
            var last = GameBridge.LastChange;
            var undoText = last == null ? "Undo  (nothing yet)" : "Undo  " + Shorten(last.Name, 26);
            if (Button(new Rect(x, y, w, RowH), undoText, last == null ? Tone.Normal : Tone.Orange))
                _pending.Enqueue(() => { var r = GameBridge.Undo(); _status = "Undone: " + r; LoggerInstance.Msg("Undo " + r); });
            y += RowH + Gap;
            if (Button(new Rect(x, y, w, RowH), "Dump game members to file"))
                _pending.Enqueue(() => _status = "Wrote " + GameBridge.Dump(MelonEnvironment.UserDataDirectory));
            y += RowH;
            return y;
        }

        private static string Shorten(string s, int max) => s.Length <= max ? s : "…" + s.Substring(s.Length - max + 1);

        private static string FormatSouls(double v) =>
            v >= 1e12 ? (v / 1e12).ToString("0.##") + "T" :
            v >= 1e9 ? (v / 1e9).ToString("0.##") + "B" :
            v >= 1e6 ? (v / 1e6).ToString("0.##") + "M" :
            v >= 1e3 ? (v / 1e3).ToString("0.##") + "K" : v.ToString("0");
    }
}
