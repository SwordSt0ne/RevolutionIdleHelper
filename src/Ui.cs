using System;
using System.Collections.Generic;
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
        private float _px = 20f, _py = 80f, _ph = 0f; // panel position/height; Rects are only ever built with their constructor
        private Rect PanelRect => new Rect(_px, _py, PanelW, _ph);
        private bool _minimized, _dragging, _uiLoaded;
        private float _dragDx, _dragDy;
        private MelonPreferences_Entry<float> _panelX, _panelY, _uiScale;

        // ---------------------------------------------------------------- theme
        private static readonly Color CBg = Rgba(0.075f, 0.08f, 0.105f, 0.97f);
        private static readonly Color CBorder = Rgba(0.32f, 0.36f, 0.5f, 1f);
        private static readonly Color CTitle = Rgba(0.12f, 0.13f, 0.18f, 1f);
        private static readonly Color CAccent = Rgba(0.36f, 0.78f, 0.95f, 1f);
        private static readonly Color CText = Rgba(0.9f, 0.92f, 0.96f, 1f);
        private static readonly Color CMuted = Rgba(0.58f, 0.62f, 0.72f, 1f);
        private static readonly Color CBtn = Rgba(0.17f, 0.185f, 0.24f, 1f);
        private static readonly Color CGreen = Rgba(0.14f, 0.42f, 0.28f, 1f);
        private static readonly Color CPurple = Rgba(0.36f, 0.22f, 0.55f, 1f);
        private static readonly Color COrange = Rgba(0.58f, 0.33f, 0.12f, 1f);
        private static readonly Color COn = Rgba(0.12f, 0.5f, 0.66f, 1f);
        private static readonly Color CField = Rgba(0.04f, 0.045f, 0.06f, 1f);
        private static readonly Color COk = Rgba(0.45f, 0.9f, 0.55f, 1f);
        private static readonly Color CErr = Rgba(1f, 0.45f, 0.42f, 1f);

        private static readonly Color CWhite = Rgba(1f, 1f, 1f, 1f);

        private enum Tone { Normal, Green, Purple, Orange, On, Title }

        // ================================================================================================
        // IL2CPP games strip Unity methods they never use. If a method that calls a stripped API is run,
        // .NET fails to compile the *whole method* and throws MissingMethodException at the call site,
        // before any try/catch inside it can run. So every Unity call that might be missing lives in its
        // own tiny method below ("U_*"), and callers wrap the call in try/catch and switch that feature off.
        // ================================================================================================

        private bool _stylesReady, _stylesBroken, _noStyledButton, _noStyledLabel, _noStyledField, _noTexture, _noMatrix, _noDrag;
        private readonly HashSet<string> _uiWarned = new HashSet<string>();
        private Texture2D _texBg, _texBorder, _texTitle, _texAccent, _texField, _texOk, _texErr;
        private GUIStyle _sTitle, _sSmall, _sNote, _sHeader, _sStatusOk, _sStatusErr, _sStatusIdle, _sField;
        private readonly GUIStyle[] _sBtn = new GUIStyle[6];

        private void UiWarn(string what, Exception e)
        {
            var msg = (e.InnerException ?? e).Message;
            if (_uiWarned.Add(what + msg)) LoggerInstance.Warning($"{what} unavailable in this game build, using a simpler fallback: {msg}");
        }

        // ---- tiny Unity wrappers (keep each to a single API use)
        private static bool U_Button(Rect r, string t) => GUI.Button(r, t);
        private static bool U_ButtonStyled(Rect r, string t, GUIStyle s) => GUI.Button(r, t, s);
        private static void U_Label(Rect r, string t) => GUI.Label(r, t);
        private static void U_LabelStyled(Rect r, string t, GUIStyle s) => GUI.Label(r, t, s);
        private static string U_Field(Rect r, string t) => GUI.TextField(r, t);
        private static string U_FieldStyled(Rect r, string t, GUIStyle s) => GUI.TextField(r, t, s);
        private static void U_Box(Rect r) => GUI.Box(r, "");
        private static void U_DrawTexture(Rect r, Texture2D t) => GUI.DrawTexture(r, t);
        private static Matrix4x4 U_GetMatrix() => GUI.matrix;
        private static void U_SetMatrix(Matrix4x4 m) => GUI.matrix = m;
        private static Matrix4x4 U_ScaleMatrix(float s) => Matrix4x4.Scale(new Vector3(s, s, 1f));
        private static int U_ScreenW() => Screen.width;
        private static int U_ScreenH() => Screen.height;
        private static GUIStyle U_NewStyle() => new GUIStyle();
        private static GUIStyle U_CopyStyle(GUIStyle other) => new GUIStyle(other);
        private static GUIStyle U_SkinButton() => GUI.skin.button;
        private static GUIStyle U_SkinLabel() => GUI.skin.label;
        private static GUIStyle U_SkinField() => GUI.skin.textField;
        private static void U_HideFlags(Texture2D t) => t.hideFlags = HideFlags.HideAndDontSave;
        private static void U_FontStyle(GUIStyle s, FontStyle f) => s.fontStyle = f;
        private static void U_WordWrap(GUIStyle s, bool w) => s.wordWrap = w;
        private static void U_Clip(GUIStyle s) => s.clipping = TextClipping.Clip;
        private static void U_ZeroBorder(GUIStyle s) { var b = s.border; b.left = 0; b.right = 0; b.top = 0; b.bottom = 0; }
        private static void U_Padding(GUIStyle s, int h, int v) { var p = s.padding; p.left = h; p.right = h; p.top = v; p.bottom = v; }
        private static void U_ZeroMargin(GUIStyle s) { var m = s.margin; m.left = 0; m.right = 0; m.top = 0; m.bottom = 0; }

        private static Texture2D U_Texture(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private static void U_SetBackgrounds(GUIStyle s, Texture2D normal, Texture2D hover, Texture2D active)
        {
            s.normal.background = normal;
            s.hover.background = hover;
            s.active.background = active;
            s.focused.background = normal;
        }

        private static void U_SetTextColors(GUIStyle s, Color normal, Color highlight)
        {
            s.normal.textColor = normal;
            s.hover.textColor = highlight;
            s.active.textColor = highlight;
            s.focused.textColor = normal;
        }

        private static void U_FontAndAlign(GUIStyle s, int size, TextAnchor a)
        {
            s.fontSize = size;
            s.alignment = a;
        }

        /// <summary>Runs an optional style tweak; a missing API just skips it.</summary>
        private void Optional(string what, Action a)
        {
            try { a(); } catch (Exception e) { UiWarn(what, e); }
        }

        // ---- theme construction

        private Texture2D Tex(Color c)
        {
            var t = U_Texture(c);
            Optional("Texture hideFlags", () => U_HideFlags(t)); // keeps the texture alive across scene loads
            return t;
        }

        private static Color Shade(Color c, float k) => Rgba(Clamp01(c.r * k), Clamp01(c.g * k), Clamp01(c.b * k), c.a);

        /// <summary>Builds a Color by setting its fields, so it doesn't depend on Color's constructor existing in the game build.</summary>
        private static Color Rgba(float r, float g, float b, float a)
        {
            Color c = default;
            c.r = r; c.g = g; c.b = b; c.a = a;
            return c;
        }
        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;

        /// <summary>A blank style (no border/padding), or a copy of a skin style if blank styles aren't available.</summary>
        private GUIStyle BaseStyle(Func<GUIStyle> skinStyle)
        {
            try { return U_NewStyle(); }
            catch (Exception e)
            {
                UiWarn("GUIStyle()", e);
                var s = U_CopyStyle(skinStyle());
                Optional("RectOffset setters", () => U_ZeroBorder(s));
                return s;
            }
        }

        private GUIStyle MakeButton(Color baseColor, int fontSize = 12)
        {
            var s = BaseStyle(U_SkinButton);
            U_SetBackgrounds(s, Tex(baseColor), Tex(Shade(baseColor, 1.3f)), Tex(Shade(baseColor, 1.6f)));
            U_SetTextColors(s, CText, CWhite);
            U_FontAndAlign(s, fontSize, TextAnchor.MiddleCenter);
            Optional("GUIStyle.clipping", () => U_Clip(s));
            return s;
        }

        private GUIStyle MakeLabel(int size, Color color, bool bold = false, TextAnchor a = TextAnchor.MiddleLeft, bool wrap = false)
        {
            var s = BaseStyle(U_SkinLabel);
            U_SetTextColors(s, color, color);
            U_FontAndAlign(s, size, a);
            if (bold) Optional("GUIStyle.fontStyle", () => U_FontStyle(s, FontStyle.Bold));
            Optional("GUIStyle.wordWrap", () => U_WordWrap(s, wrap));
            Optional("GUIStyle.clipping", () => U_Clip(s));
            return s;
        }

        private void BuildStyles()
        {
            _texBg = Tex(CBg);
            _texBorder = Tex(CBorder);
            _texTitle = Tex(CTitle);
            _texAccent = Tex(CAccent);
            _texField = Tex(CField);
            _texOk = Tex(COk);
            _texErr = Tex(CErr);

            _sBtn[(int)Tone.Normal] = MakeButton(CBtn);
            _sBtn[(int)Tone.Green] = MakeButton(CGreen);
            _sBtn[(int)Tone.Purple] = MakeButton(CPurple);
            _sBtn[(int)Tone.Orange] = MakeButton(COrange);
            _sBtn[(int)Tone.On] = MakeButton(COn);
            _sBtn[(int)Tone.Title] = MakeButton(CTitle, 14);

            _sTitle = MakeLabel(14, CWhite, bold: true);
            _sSmall = MakeLabel(11, CMuted);
            _sNote = MakeLabel(11, CMuted, a: TextAnchor.MiddleRight);
            _sHeader = MakeLabel(11, CAccent, bold: true);
            _sStatusOk = MakeLabel(12, COk, a: TextAnchor.UpperLeft, wrap: true);
            _sStatusErr = MakeLabel(12, CErr, a: TextAnchor.UpperLeft, wrap: true);
            _sStatusIdle = MakeLabel(12, CMuted, a: TextAnchor.UpperLeft, wrap: true);

            var f = BaseStyle(U_SkinField);
            U_SetBackgrounds(f, _texField, _texField, _texField);
            U_SetTextColors(f, CText, CWhite);
            U_FontAndAlign(f, 12, TextAnchor.MiddleLeft);
            Optional("RectOffset setters", () => U_Padding(f, 6, 3));
            Optional("GUIStyle.clipping", () => U_Clip(f));
            _sField = f;
        }

        /// <summary>Builds the theme once (and again if Unity destroyed its textures). Falls back to the default look.</summary>
        private void EnsureStyles()
        {
            if (_stylesBroken) return;
            if (_stylesReady && _texBg != null) return;
            try
            {
                BuildStyles();
                _stylesReady = true;
            }
            catch (Exception e)
            {
                _stylesBroken = true;
                _stylesReady = false;
                UiWarn("Custom panel theme", e);
            }
        }

        // ---------------------------------------------------------------- drawing helpers (each degrades on its own)

        private bool Button(Rect r, string text, Tone tone = Tone.Normal)
        {
            if (_stylesReady && !_noStyledButton)
            {
                try { return U_ButtonStyled(r, text, _sBtn[(int)tone]); }
                catch (Exception e) { _noStyledButton = true; UiWarn("Styled buttons", e); }
            }
            return U_Button(r, text);
        }

        private void Label(Rect r, string text, GUIStyle style)
        {
            if (_stylesReady && !_noStyledLabel && style != null)
            {
                try { U_LabelStyled(r, text, style); return; }
                catch (Exception e) { _noStyledLabel = true; UiWarn("Styled labels", e); }
            }
            U_Label(r, text);
        }

        /// <summary>Text box. Throws if the game has no text boxes at all; callers then use the config file.</summary>
        private string Field(Rect r, string text)
        {
            text = text ?? "";
            if (_stylesReady && !_noStyledField)
            {
                try { return U_FieldStyled(r, text, _sField); }
                catch (Exception e) { _noStyledField = true; UiWarn("Styled text boxes", e); }
            }
            return U_Field(r, text);
        }

        /// <summary>Draws a solid rectangle. Returns false if it couldn't.</summary>
        private bool Fill(Rect r, Texture2D tex)
        {
            if (!_stylesReady || _noTexture || tex == null) return false;
            try { U_DrawTexture(r, tex); return true; }
            catch (Exception e) { _noTexture = true; UiWarn("GUI.DrawTexture", e); return false; }
        }

        /// <summary>Section header with an accent underline; returns the y below it.</summary>
        private float Header(float x, float y, float w, string text, string note = null)
        {
            Label(new Rect(x, y, w, HeaderH - 4), text.ToUpperInvariant(), _sHeader);
            if (note != null) Label(new Rect(x, y, w, HeaderH - 4), _noStyledLabel || !_stylesReady ? "" : note, _sNote);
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

        private int ScreenH()
        {
            try { return U_ScreenH(); } catch { return 1080; }
        }

        private int ScreenW()
        {
            try { return U_ScreenW(); } catch { return 1920; }
        }

        private float Scale()
        {
            float s = _uiScale != null ? _uiScale.Value : 0f;
            if (s <= 0f) s = Clamp(ScreenH() / 1080f, 0.8f, 2.5f); // auto: match 1080p size on any screen
            return s;
        }

        private void LoadUiPrefs()
        {
            if (_uiLoaded) return;
            _uiLoaded = true;
            _panelX = _prefs.CreateEntry("PanelX", 20f, description: "Panel position (saved when you drag the title bar).");
            _panelY = _prefs.CreateEntry("PanelY", 80f);
            _uiScale = _prefs.CreateEntry("UiScale", 0f, description: "Panel size. 0 = automatic (based on screen height), 1 = 1080p size, 1.5 = 50% bigger.");
            _px = _panelX.Value;
            _py = _panelY.Value;
        }

        public override void OnGUI()
        {
            try
            {
                LoadUiPrefs();
                EnsureStyles();

                float scale = _noMatrix ? 1f : Scale();
                bool scaled = false;
                Matrix4x4 old = default;
                if (!_noMatrix && Math.Abs(scale - 1f) > 0.001f)
                {
                    try { old = U_GetMatrix(); U_SetMatrix(U_ScaleMatrix(scale)); scaled = true; }
                    catch (Exception e) { _noMatrix = true; scale = 1f; UiWarn("GUI scaling", e); }
                }
                try { DrawUi(scale); }
                finally { if (scaled) { try { U_SetMatrix(old); } catch { } } }
            }
            catch (Exception e)
            {
                UiWarn("Panel drawing", e); // logged once, instead of every frame
            }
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
            float maxX = ScreenW() / scale - 60f, maxY = ScreenH() / scale - TitleH;
            _px = Clamp(_px, 60f - PanelW, Math.Max(0f, maxX));
            _py = Clamp(_py, 0f, Math.Max(0f, maxY));

            var minRect = new Rect(_px + PanelW - 62, _py + 3, 28, TitleH - 6);
            var closeRect = new Rect(_px + PanelW - 32, _py + 3, 28, TitleH - 6);
            if (!_noDrag)
            {
                try { HandleDrag(); }
                catch (Exception e) { _noDrag = true; UiWarn("Dragging", e); }
            }

            // ---- frame
            Fill(new Rect(_px - 1, _py - 1, PanelW + 2, _ph + 2), _texBorder);
            if (!Fill(PanelRect, _texBg)) U_Box(PanelRect);
            Fill(new Rect(_px, _py, PanelW, TitleH), _texTitle);
            Fill(new Rect(_px, _py + TitleH - 2, PanelW, 2), _texAccent);

            bool fancy = _stylesReady && !_noStyledLabel;
            Label(new Rect(_px + Pad, _py, 220, TitleH), "Revolution Idle Helper", _sTitle);
            Label(new Rect(_px + Pad + 205, _py, 260, TitleH), fancy ? $"v1.0  ·  {_key} to hide  ·  drag to move" : $"{_key} to hide", _sSmall);
            bool fancyBtn = _stylesReady && !_noStyledButton;
            if (Button(minRect, _minimized ? "+" : (fancyBtn ? "–" : "-"), Tone.Title)) _minimized = !_minimized;
            if (Button(closeRect, fancyBtn ? "×" : "x", Tone.Title)) _showPanel = false;

            if (_minimized)
            {
                _ph = TitleH;
                return;
            }

            float top = _py + TitleH + Pad;
            float left = DrawLeftColumn(_px + Pad, top, colW);
            float right = DrawRightColumn(_px + Pad * 2 + colW, top, colW);
            float y = Math.Max(left, right) + Gap;

            // ---- status bar
            float sx = _px + Pad;
            Fill(new Rect(sx, y, innerW, StatusH), _texField);
            var tag = StatusColorTag();
            Fill(new Rect(sx, y, 3, StatusH), tag == "err" ? _texErr : tag == "ok" ? _texOk : _texBorder);
            Label(new Rect(sx + 10, y + 4, innerW - 14, StatusH - 6), _status,
                  tag == "err" ? _sStatusErr : tag == "ok" ? _sStatusOk : _sStatusIdle);

            _ph = y + StatusH + Pad - _py;
        }

        private void HandleDrag()
        {
            var e = Event.current;
            if (e == null) return;
            var mp = e.mousePosition;
            float mx = mp.x, my = mp.y;
            bool inTitle = mx >= _px && mx <= _px + PanelW - 66 && my >= _py && my <= _py + TitleH; // excludes the – and × buttons

            var type = e.type;
            if (type == EventType.MouseDown && e.button == 0 && inTitle)
            {
                _dragging = true;
                _dragDx = mx - _px;
                _dragDy = my - _py;
                e.Use();
            }
            else if (_dragging && type == EventType.MouseDrag)
            {
                _px = mx - _dragDx;
                _py = my - _dragDy;
                e.Use();
            }
            else if (_dragging && (type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                _dragging = false;
                _panelX.Value = _px;
                _panelY.Value = _py;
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
