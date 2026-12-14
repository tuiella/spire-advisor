using System;
using System.Linq;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using SpireAdvisor.Decisions;
using SpireAdvisor.Net;

namespace SpireAdvisor.Ui;

public readonly struct ModelOption
{
    public readonly string Id;
    public readonly string File;
    public readonly string Character;
    public readonly bool Active;
    public readonly bool Failed;
    public readonly bool IsDread;

    public ModelOption(string file, string character, bool active, bool failed, string? id = null, bool isDread = false)
    {
        Id = string.IsNullOrEmpty(id) ? file : id;
        File = file;
        Character = character;
        Active = active;
        Failed = failed;
        IsDread = isDread;
    }
}

/// <summary>
/// In-game Settings overlay (Layer 95, toggled via HUD header button or F11, closed via Esc/F11).
/// Uses ONLY plain Godot engine nodes (no custom Node subclasses) styled identically to <see cref="Hud"/>.
/// Exposes every timing/delay parameter with slider + step buttons, speed presets, quick toggles,
/// live immediate application, debounced persistence to SpireAdvisor.config.json, and Reset Defaults.
/// </summary>
public sealed class SettingsPanel
{
    private readonly Config _cfg;
    private readonly string _configPath;
    private readonly Func<SpireAdvisor.Game.AutoPlayScope, bool> _getAutoplayEnabled;
    private readonly Action<SpireAdvisor.Game.AutoPlayScope, bool> _setAutoplayEnabled;
    private readonly ManagedServer? _server;

    private readonly CanvasLayer _layer;
    private readonly PanelContainer _panel;
    private readonly ScrollContainer _scroll;
    private readonly Label _statusLabel;
    private readonly Label _modelInfoLabel;
    private readonly Label _modelWarnLabel;
    private readonly Label _modelEmptyLabel;
    private readonly HFlowContainer _modelListBox;
    private readonly VBoxContainer _modelSection;
    private readonly VBoxContainer _modelContent;
    private readonly Button _modelFoldBtn;
    private bool _modelExpanded = true;

    // ---- Category tabs (sticky row under the title) ----
    private readonly List<VBoxContainer> _pages = new List<VBoxContainer>();
    private readonly List<Button> _tabBtns = new List<Button>();
    private int _tabIndex;

    private StyleBoxFlat FolderTabStyle(bool open, bool hover)
    {
        StyleBoxFlat st = new StyleBoxFlat
        {
            BgColor = open ? new Color(0.17f, 0.31f, 0.39f, 1f) : hover ? new Color(0.12f, 0.22f, 0.28f, 1f) : new Color(0.07f, 0.13f, 0.17f, 0.95f),
            BorderColor = open ? Hud.Gold : new Color(Neutral, hover ? 0.80f : 0.35f),
        };
        int w = open ? Math.Max(2, (int)(2 * _scale)) : Math.Max(1, (int)(1 * _scale));
        st.BorderWidthTop = w;
        st.BorderWidthLeft = w;
        st.BorderWidthRight = w;
        st.BorderWidthBottom = 0;
        int r = Math.Max(4, (int)(9 * _scale));
        st.CornerRadiusTopLeft = r;
        st.CornerRadiusTopRight = r;
        st.CornerRadiusBottomLeft = 0;
        st.CornerRadiusBottomRight = 0;
        st.ContentMarginLeft = 8 * _scale;
        st.ContentMarginRight = 8 * _scale;
        st.ContentMarginTop = 6 * _scale;
        st.ContentMarginBottom = 6 * _scale;
        return st;
    }

    private void SelectTab(int index)
    {
        _tabIndex = Math.Clamp(index, 0, Math.Max(0, _pages.Count - 1));
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visible = i == _tabIndex;
        }
        for (int i = 0; i < _tabBtns.Count; i++)
        {
            bool on = i == _tabIndex;
            Button b = _tabBtns[i];
            b.AddThemeColorOverride("font_color", on ? Hud.Gold : SoftText);
            b.AddThemeColorOverride("font_hover_color", on ? Hud.Gold : Colors.White);
            b.CustomMinimumSize = new Vector2(0, (on ? 46 : 38) * _scale);
            StyleBoxFlat st = FolderTabStyle(on, false);
            b.AddThemeStyleboxOverride("normal", st);
            b.AddThemeStyleboxOverride("hover", on ? st : FolderTabStyle(false, true));
            b.AddThemeStyleboxOverride("pressed", st);
        }
        try
        {
            _scroll.ScrollVertical = 0;
        }
        catch
        {
        }
    }
    private readonly List<ModelCard> _modelCards = new List<ModelCard>();
    private readonly Dictionary<string, Texture2D?> _charIcons = new Dictionary<string, Texture2D?>(StringComparer.OrdinalIgnoreCase);

    private sealed class ModelCard
    {
        public TextureRect Icon = null!;
        public Label Glyph = null!;
        public Label Name = null!;
        public Label File = null!;
        public Label State = null!;
    }

    /// <summary>Character-select portrait for a character id such as IRONCLAD (null when it cannot be found).</summary>
    private Texture2D? CharacterIcon(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }
        if (_charIcons.TryGetValue(id, out Texture2D? cached) && cached != null && GodotObject.IsInstanceValid(cached))
        {
            return cached;
        }
        Texture2D? tex = null;
        try
        {
            foreach (MegaCrit.Sts2.Core.Models.AbstractModel m in MegaCrit.Sts2.Core.Models.ModelDb.All)
            {
                if (m is MegaCrit.Sts2.Core.Models.CharacterModel c && string.Equals(c.Id.Entry, id, StringComparison.OrdinalIgnoreCase))
                {
                    // Keep our own copy: the game frees its texture when it leaves the screen that used it.
                    Texture2D? src = c.CharacterSelectIcon;
                    Image? img = src != null && GodotObject.IsInstanceValid(src) ? src.GetImage() : null;
                    tex = img != null ? ImageTexture.CreateFromImage(img) : null;
                    break;
                }
            }
        }
        catch
        {
            tex = null;
        }
        _charIcons[id] = tex;
        return tex;
    }

    // "IRONCLAD-s49r4-h18-v97070-ema.pt" -> "s49r4-h18 v97070": the character is already the card title
    // and the full file name stays in the tooltip.
    private static string ShortModelName(string file)
    {
        if (string.IsNullOrEmpty(file) || !file.EndsWith(".pt", StringComparison.OrdinalIgnoreCase))
        {
            return file ?? "";
        }
        string t = file.Substring(0, file.Length - 3);
        if (t.EndsWith("-ema", StringComparison.OrdinalIgnoreCase))
        {
            t = t.Substring(0, t.Length - 4);
        }
        int dash = t.IndexOf('-');
        if (dash > 0 && dash < t.Length - 1 && t.Substring(0, dash).All(char.IsLetter))
        {
            t = t.Substring(dash + 1);
        }
        int v = t.LastIndexOf("-v", StringComparison.Ordinal);
        if (v > 0)
        {
            t = t.Substring(0, v) + "\n" + t.Substring(v + 1);
        }
        return t;
    }

    private void SyncModelFold()
    {
        _modelExpanded = true;
        _modelFoldBtn.Visible = false;
        _modelContent.Visible = _modelExpanded;
        _modelFoldBtn.Text = (_modelExpanded ? "▾ " : "▸ ") + L3("模型选择（自动 / 手动）", "Model Selection (Auto / Manual)", "모델 선택 (자동 / 수동)")
            + (_modelExpanded ? "" : L3("  — 点击展开", "  — click to expand", "  — 눌러서 펼치기"));
    }
    private readonly List<Button> _modelBtns = new List<Button>();
    private readonly List<string> _modelTargets = new List<string>();
    private string _modelUiSig = "";
    private readonly StyleBoxFlat _modelAutoActiveStyle;
    private readonly StyleBoxFlat _modelManualActiveStyle;
    private readonly StyleBoxFlat _modelMismatchActiveStyle;
    private readonly StyleBoxFlat _modelIdleStyle;
    private readonly StyleBoxFlat _modelHoverStyle;
    private readonly StyleBoxFlat _modelFailedStyle;
    private readonly float _scale;

    private readonly List<Action> _refreshers = new List<Action>();
    private readonly LineEdit _presetNameInput;
    private readonly HFlowContainer _customPresetsFlow;
    private readonly Label _customPresetsStatus;

    // ---- Hotkey re-binding ----
    private readonly List<(Func<string> Name, Func<string> Get, Action<string> Set)> _keyBinds = new List<(Func<string>, Func<string>, Action<string>)>();
    private readonly List<Button> _keyButtons = new List<Button>();
    private int _captureIndex = -1;
    private Key _capturedKey = Key.None;
    private static readonly Key[] CaptureCandidates = BuildCaptureCandidates();

    /// <summary>Invoked after a hotkey was re-bound so the advisor re-reads the key settings.</summary>
    public Action? KeysChanged;
    /// <summary>One-line summary of the manual-choice record for the current run.</summary>
    public Func<string>? ChoiceStats;
    public Func<bool>? AdviceOnScreen;
    private Label? _adviceStateLabel;
    private Action? _verdictPreview;
    private bool? _adviceShownLast;
    public Action? OpenChoiceFolder;

    /// <summary>True while a hotkey is being captured (and until the captured key is released).</summary>
    public bool SuppressHotkeys => _captureIndex >= 0 || (_capturedKey != Key.None && InputKeys.IsDown(_capturedKey));

    // Readability palette for this panel: secondary text bright enough to read on the dark panel,
    // neutral (not gold) outlines for ordinary controls so gold stays reserved for modes and headings.
    private static readonly Color SoftText = new Color(0.80f, 0.79f, 0.74f);
    private static readonly Color Neutral = new Color(0.55f, 0.66f, 0.72f);

    private static string L3(string zh, string en, string ko) => Labels.Chinese ? zh : Labels.Ko(en, ko);

    private static Key[] BuildCaptureCandidates()
    {
        List<Key> keys = new List<Key>();
        for (int i = 0; i < 12; i++) keys.Add((Key)((long)Key.F1 + i));
        for (int i = 0; i < 26; i++) keys.Add((Key)((long)Key.A + i));
        for (int i = 0; i < 10; i++) keys.Add((Key)((long)Key.Key0 + i));
        keys.Add(Key.Insert);
        keys.Add(Key.Home);
        keys.Add(Key.End);
        keys.Add(Key.Pageup);
        keys.Add(Key.Pagedown);
        keys.Add(Key.Delete);
        keys.Add(Key.Tab);
        keys.Add(Key.Space);
        keys.Add(Key.Ctrl);
        keys.Add(Key.Shift);
        keys.Add(Key.Alt);
        // Mouse: wheel click and the two side buttons (left/right stay with the game).
        keys.Add(InputKeys.Mouse4);
        keys.Add(InputKeys.Mouse5);
        keys.Add(InputKeys.MouseMiddle);
        return keys.ToArray();
    }

    private static string KeySlot(string value, int slot)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        string[] parts = value.Split('/');
        return slot < parts.Length ? parts[slot].Trim() : "";
    }

    private static string WithKeySlot(string value, int slot, string key)
    {
        string a = slot == 0 ? key : KeySlot(value, 0);
        string b = slot == 1 ? key : KeySlot(value, 1);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            b = "";
        }
        if (a == "")
        {
            a = b;
            b = "";
        }
        return b == "" ? a : a + " / " + b;
    }

    // Every action has a main key and an optional second key; either one triggers it.
    private void AddKeyBind(Control parent, Func<string> name, Func<string> get, Action<string> set)
    {
        int index = _keyBinds.Count;
        _keyBinds.Add((name, get, set));
        PanelContainer cell = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat cellStyle = new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0.22f) };
        cellStyle.SetCornerRadiusAll(Math.Max(2, (int)(6 * _scale)));
        cellStyle.ContentMarginLeft = 12 * _scale;
        cellStyle.ContentMarginRight = 6 * _scale;
        cellStyle.ContentMarginTop = 6 * _scale;
        cellStyle.ContentMarginBottom = 6 * _scale;
        cell.AddThemeStyleboxOverride("panel", cellStyle);
        parent.AddChild(cell);
        HBoxContainer row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", (int)(6 * _scale));
        cell.AddChild(row);
        Label nameLabel = MakeLabel(row, name(), 13, Hud.Cream);
        nameLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        nameLabel.ClipText = true;
        _keyNameLabels.Add(nameLabel);
        for (int slot = 0; slot < 2; slot++)
        {
            int buttonIndex = index * 2 + slot;
            Button b = MakeButton(row, "", 13, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
            b.CustomMinimumSize = new Vector2((slot == 0 ? 70 : 58) * _scale, 0);
            if (Hud.BoldFont != null)
            {
                b.AddThemeFontOverride("font", Hud.BoldFont);
            }
            _keyButtons.Add(b);
            b.Pressed += () =>
            {
                if (_suppressCallbacks) return;
                _captureIndex = _captureIndex == buttonIndex ? -1 : buttonIndex;
                RefreshKeyButtons();
            };
        }
    }
    private readonly List<Label> _keyNameLabels = new List<Label>();

    private static string KeyCapText(string key) => key switch
    {
        "Space" => L3("空格", "Space", "스페이스"),
        "Pageup" => "PgUp",
        "Pagedown" => "PgDn",
        "Mouse4" => L3("鼠标侧键1", "Mouse 4", "마우스 4"),
        "Mouse5" => L3("鼠标侧键2", "Mouse 5", "마우스 5"),
        "MouseMiddle" => L3("鼠标中键", "Wheel click", "휠 클릭"),
        _ => key.StartsWith("Key", StringComparison.Ordinal) && key.Length == 4 ? key.Substring(3) : key,
    };

    private Label? _keyWarnLabel;
    private string _keyMovedNote = "";

    private static string GameActionName(string action)
    {
        if (action.StartsWith("mega_select_card_", StringComparison.Ordinal))
        {
            return L3("选牌 ", "select card ", "카드 선택 ") + action.Substring("mega_select_card_".Length);
        }
        return action switch
        {
            "ui_end_turn" or "mega_end_turn" => L3("结束回合", "end turn", "턴 종료"),
            "mega_peek" => L3("查看战场", "peek", "엿보기"),
            "mega_view_map" or "mega_map" => L3("地图", "map", "지도"),
            "mega_view_draw_pile" => L3("抽牌堆", "draw pile", "뽑을 카드 더미"),
            "mega_view_discard_pile" => L3("弃牌堆", "discard pile", "버린 카드 더미"),
            "mega_view_exhaust_pile_and_tab_right" => L3("消耗牌堆", "exhaust pile", "소멸 더미"),
            "mega_view_deck_and_tab_left" or "mega_deck_shortcut" => L3("牌组", "deck", "덱 보기"),
            "mega_top_panel" => L3("顶栏", "top panel", "상단 패널"),
            "mega_release_card" => L3("放下卡牌", "release card", "카드 놓기"),
            "mega_pause_and_back" or "ui_cancel" or "mega_cancel" or "mega_back" => L3("返回/暂停", "back / pause", "뒤로·일시정지"),
            "ui_select" or "mega_select" => L3("选择", "select", "선택"),
            "ui_confirm" or "mega_accept" => L3("确认", "confirm", "확인"),
            "ui_up" or "ui_down" or "ui_left" or "ui_right" or "mega_up" or "mega_down" or "mega_left" or "mega_right" => L3("方向", "move", "방향 이동"),
            _ => action,
        };
    }

    /// <summary>Keys the game itself listens to right now (its own input map), by Godot key name.</summary>
    private static Dictionary<string, string> GameKeys()
    {
        Dictionary<string, string> keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (StringName actionName in InputMap.GetActions())
            {
                string action = actionName.ToString();
                bool ours = action.StartsWith("mega_", StringComparison.Ordinal) || action is "ui_end_turn" or "ui_select" or "ui_confirm" or "ui_cancel"
                    or "ui_up" or "ui_down" or "ui_left" or "ui_right";
                if (!ours)
                {
                    continue;
                }
                foreach (InputEvent ev in InputMap.ActionGetEvents(actionName))
                {
                    if (ev is not InputEventKey k || k.CtrlPressed || k.AltPressed || k.ShiftPressed || k.MetaPressed)
                    {
                        continue;
                    }
                    Key code = k.Keycode != Key.None ? k.Keycode : k.PhysicalKeycode;
                    if (code != Key.None && !keys.ContainsKey(code.ToString()))
                    {
                        keys[code.ToString()] = GameActionName(action);
                    }
                }
            }
        }
        catch
        {
        }
        return keys;
    }

    private void RefreshKeyButtons()
    {
        Dictionary<string, string> gameKeys = GameKeys();
        List<string> warnings = new List<string>();
        if (_keyMovedNote != "")
        {
            warnings.Add(_keyMovedNote);
        }
        for (int i = 0; i < _keyButtons.Count; i++)
        {
            int bind = i / 2, slot = i % 2;
            Button b = _keyButtons[i];
            bool capturing = i == _captureIndex;
            string value = _keyBinds[bind].Get();
            string key = KeySlot(value, slot);
            bool bound = key != "";
            if (slot == 0 && bind < _keyNameLabels.Count)
            {
                _keyNameLabels[bind].Text = _keyBinds[bind].Name();
                _keyNameLabels[bind].AddThemeColorOverride("font_color", bound || _captureIndex / 2 == bind && _captureIndex >= 0 ? Hud.Cream : SoftText);
            }
            b.Text = capturing ? L3("请按键…", "press…", "입력…") : bound ? KeyCapText(key) : slot == 0 ? L3("未设置", "none", "없음") : "+";
            b.TooltipText = slot == 0 ? L3("主按键", "Main key", "기본 키") : L3("备用按键（可不设）", "Second key (optional)", "대체 키 (없어도 됨)");
            // Bound = a raised keycap; unbound = an empty slot; capturing = green outline.
            StyleBoxFlat cap = capturing
                ? MakeStyle(new Color(0.16f, 0.42f, 0.24f, 0.95f), Hud.Good, 6, 6, 1)
                : bound
                    ? MakeStyle(new Color(0.24f, 0.38f, 0.46f, 1f), new Color(0.80f, 0.88f, 0.92f, 0.95f), 6, 6, 1)
                    : MakeStyle(new Color(0f, 0f, 0f, 0f), new Color(Neutral, slot == 0 ? 0.30f : 0.18f), 6, 6, 1);
            if (bound || capturing)
            {
                cap.BorderWidthBottom = Math.Max(2, (int)(3 * _scale));
            }
            b.AddThemeStyleboxOverride("normal", cap);
            b.AddThemeStyleboxOverride("hover", MakeStyle(new Color(0.30f, 0.46f, 0.55f, 1f), Colors.White, 6, 6, 1));
            b.AddThemeStyleboxOverride("pressed", cap);
            b.AddThemeColorOverride("font_color", capturing || bound ? Colors.White : new Color(Neutral, slot == 0 ? 0.75f : 0.45f));
            if (bound && !capturing && gameKeys.TryGetValue(key, out string? gameUse))
            {
                // Same key as one of the game's own: both would fire. Mark the keycap and say so below.
                StyleBoxFlat clash = MakeStyle(new Color(0.42f, 0.12f, 0.11f, 1f), Hud.Bad, 6, 6, 1);
                clash.BorderWidthBottom = Math.Max(2, (int)(3 * _scale));
                b.AddThemeStyleboxOverride("normal", clash);
                b.AddThemeStyleboxOverride("pressed", clash);
                b.Text = "⚠ " + KeyCapText(key);
                warnings.Add(L3($"⚠ {KeyCapText(key)}：「{_keyBinds[bind].Name()}」与游戏的「{gameUse}」相同，会同时触发。",
                    $"⚠ {KeyCapText(key)}: \"{_keyBinds[bind].Name()}\" is also the game's \"{gameUse}\" — both will fire.",
                    $"⚠ {KeyCapText(key)}: '{_keyBinds[bind].Name()}' 키가 게임의 '{gameUse}'와 같습니다. 누르면 둘 다 동작합니다."));
            }
        }
        if (_keyWarnLabel != null)
        {
            _keyWarnLabel.Text = string.Join("\n", warnings);
            _keyWarnLabel.Visible = warnings.Count > 0;
        }
    }

    private void ClearCapturedKey()
    {
        int index = _captureIndex;
        _captureIndex = -1;
        int bind = index / 2;
        if (index >= 0 && bind < _keyBinds.Count)
        {
            _keyBinds[bind].Set(WithKeySlot(_keyBinds[bind].Get(), index % 2, ""));
            NotifyChanged(immediateSave: true);
            KeysChanged?.Invoke();
            RefreshFromConfig();
        }
    }

    private void ApplyCapturedKey(Key key)
    {
        int index = _captureIndex;
        _captureIndex = -1;
        _capturedKey = key;
        int bind = index / 2;
        if (index < 0 || bind >= _keyBinds.Count)
        {
            return;
        }
        string name = InputKeys.Name(key);
        _keyMovedNote = "";
        // A key belongs to one action only: taking it here removes it from wherever it was.
        for (int i = 0; i < _keyBinds.Count; i++)
        {
            string v = _keyBinds[i].Get();
            for (int slot = 1; slot >= 0; slot--)
            {
                if ((i != bind || slot != index % 2) && string.Equals(KeySlot(v, slot), name, StringComparison.OrdinalIgnoreCase))
                {
                    v = WithKeySlot(v, slot, "");
                    _keyBinds[i].Set(v);
                    if (i != bind)
                    {
                        _keyMovedNote = L3($"⚠ {KeyCapText(name)} 原属于「{_keyBinds[i].Name()}」，已移到「{_keyBinds[bind].Name()}」。",
                            $"⚠ {KeyCapText(name)} was on \"{_keyBinds[i].Name()}\"; it now belongs to \"{_keyBinds[bind].Name()}\".",
                            $"⚠ {KeyCapText(name)} 키는 '{_keyBinds[i].Name()}'에 쓰이고 있어서 거기서 빼고 '{_keyBinds[bind].Name()}'로 옮겼습니다.");
                    }
                }
            }
        }
        _keyBinds[bind].Set(WithKeySlot(_keyBinds[bind].Get(), index % 2, name));
        NotifyChanged(immediateSave: true);
        KeysChanged?.Invoke();
        RefreshFromConfig();
    }
    private bool _suppressCallbacks;
    private bool _dragging;
    private Vector2 _dragOffset;
    private bool _positionedOnce;
    private readonly Vector2? _initialPosition;

    private bool _saveDirty;
    private double _saveDueMs;
    private double _savedToastUntilMs;
    private double _lastTickMs;

    private readonly Action _onEscPressed;
    private readonly Action _onEscReleased;
    private bool _escPressedBound;
    private bool _escReleasedBound;
    private bool _escBlocking;
    private double _escReleaseMinCleanupMs;
    private double _escReleaseCleanupAtMs;

    /// <summary>Invoked immediately whenever any setting changes so AutoPlay, Highlighter, and BackgroundGuard apply live.</summary>
    public Action? Changed;

    /// <summary>Invoked when the settings overlay closes so the advisor loop can immediately refresh UI highlights.</summary>
    public Action? Closed;

    /// <summary>Invoked when the user clicks "Auto" or a specific .pt model in Settings.</summary>
    public Action<string>? SelectModelRequested;

    /// <summary>Invoked when Settings opens or the user clicks Refresh to hot-scan models/.</summary>
    public Action? RefreshModelsRequested;

    public bool Visible => _layer.Visible;

    /// <summary>Asked when Language or HUD Scale changes and the overlay must be rebuilt live.</summary>
    public Action? UiRebuildRequested;

    /// <summary>Panel position, so a live UI rebuild can reopen settings where they were.</summary>
    public Vector2 PanelPosition => _panel.Position;

    public void Dispose()
    {
        // Save what is pending and give Esc and the input block back to the game before the panel goes away.
        // Game v0.111.1 never drops a blocking screen on its own: leaving one behind kills its keyboard hotkeys.
        try { FlushSaveNow(); } catch { }
        try { UnbindEscAll(); } catch { }
        try
        {
            if (GodotObject.IsInstanceValid(_layer))
            {
                _layer.GetParent()?.RemoveChild(_layer);
                _layer.QueueFree();
            }
        }
        catch { }
    }

    public SettingsPanel(
        Node parent,
        Config cfg,
        string configPath,
        float scale,
        Func<SpireAdvisor.Game.AutoPlayScope, bool> getAutoplayEnabled,
        Action<SpireAdvisor.Game.AutoPlayScope, bool> setAutoplayEnabled,
        ManagedServer? server = null,
        Vector2? initialPosition = null)
    {
        _cfg = cfg;
        _configPath = configPath;
        _scale = Math.Clamp(scale, 0.65f, 1.8f);
        _getAutoplayEnabled = getAutoplayEnabled;
        _setAutoplayEnabled = setAutoplayEnabled;
        _server = server;
        _initialPosition = initialPosition;
        _onEscPressed = () =>
        {
            if (Visible)
            {
                Hide(fromEsc: true);
            }
        };
        _onEscReleased = () =>
        {
            if (!Visible)
            {
                UnbindEscAll();
            }
        };

        bool zh = Labels.Chinese;

        _layer = new CanvasLayer { Layer = 95, Name = "SpireAdvisorSettings", Visible = false };
        parent.AddChild(_layer);

        _panel = new PanelContainer
        {
            Name = "SettingsPanel",
            MouseFilter = Control.MouseFilterEnum.Stop,
            FocusMode = Control.FocusModeEnum.All,
        };
        StyleBoxFlat box = new StyleBoxFlat
        {
            BgColor = new Color(0.050f, 0.062f, 0.082f, 0.95f),
            BorderColor = new Color(Hud.Gold, 0.92f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = (int)(16 * _scale),
        };
        box.SetBorderWidthAll(Math.Max(1, (int)(2 * _scale)));
        box.SetCornerRadiusAll((int)(12 * _scale));
        box.SetContentMarginAll(14 * _scale);
        _panel.AddThemeStyleboxOverride("panel", box);
        _layer.AddChild(_panel);

        VBoxContainer root = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddThemeConstantOverride("separation", (int)(8 * _scale));
        _panel.AddChild(root);

        // ---- Header (draggable handle) ----
        HBoxContainer head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", (int)(8 * _scale));
        root.AddChild(head);

        MakeLabel(head, zh ? "⚙ SpireAdvisor 设置与时长调节" : Labels.Ko("⚙ SpireAdvisor Settings & Timings", "⚙ SpireAdvisor 설정"), 17, Hud.Gold, bold: true);
        Control headSpacer = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddChild(headSpacer);
        Label headKeyLabel = MakeLabel(head, $"{cfg.SettingsKey} / Esc", 12, Hud.GoldDim);
        _refreshers.Add(() => headKeyLabel.Text = $"{_cfg.SettingsKey} / Esc");
        Button closeX = MakeButton(head, "✕", 13, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
        closeX.CustomMinimumSize = new Vector2(28 * _scale, 24 * _scale);
        closeX.Pressed += Hide;

        AddSeparator(root);

        // ---- Speed Presets Bar ----
        HBoxContainer tabRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        tabRow.AddThemeConstantOverride("separation", (int)(3 * _scale));
        VBoxContainer tabWrap = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        tabWrap.AddThemeConstantOverride("separation", 0);
        root.AddChild(tabWrap);
        tabWrap.AddChild(tabRow);
        ColorRect tabLine = new ColorRect
        {
            Color = Hud.Gold,
            CustomMinimumSize = new Vector2(0, Math.Max(2, (int)(2 * _scale))),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        tabWrap.AddChild(tabLine);
        string[] tabNames =
        {
            L3("功能开关", "Features", "기능 켜기/끄기"),
            L3("胜率反馈", "Win-Rate Feedback", "승률 피드백"),
            L3("快捷键", "Hotkeys", "단축키"),
            L3("速度", "Speed", "속도"),
            L3("模型", "Model", "모델"),
        };
        for (int t = 0; t < tabNames.Length; t++)
        {
            int tabIdx = t;
            Button tb = MakeButton(tabRow, tabNames[t], 14, new Color(0f, 0f, 0f, 0.2f), new Color(Neutral, 0.4f), SoftText);
            tb.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            tb.SizeFlagsVertical = Control.SizeFlags.ShrinkEnd;
            if (Hud.BoldFont != null)
            {
                tb.AddThemeFontOverride("font", Hud.BoldFont);
            }
            tb.Pressed += () => SelectTab(tabIdx);
            _tabBtns.Add(tb);
        }

        HBoxContainer presetRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        presetRow.AddThemeConstantOverride("separation", (int)(6 * _scale));

        Label presetTitle = MakeLabel(presetRow, zh ? "节奏预设:" : Labels.Ko("Presets:", "속도 프리셋:"), 13, SoftText, bold: true);
        presetTitle.CustomMinimumSize = new Vector2(76 * _scale, 0);

        AddPresetButton(presetRow, zh ? "极速" : Labels.Ko("Fast", "빠름"),
            combat: 280, endTurn: 350, cardSel: 450, map: 900, macro: 700, shopOpen: 450, autoProc: 250, gameOver: 2500, menuStart: 1500);
        AddPresetButton(presetRow, zh ? "标准 (默认)" : Labels.Ko("Standard", "표준"),
            combat: 650, endTurn: 800, cardSel: 900, map: 1500, macro: 1500, shopOpen: 800, autoProc: 500, gameOver: 4000, menuStart: 2500);
        AddPresetButton(presetRow, zh ? "舒适观赏" : Labels.Ko("Watchable", "관전용"),
            combat: 1000, endTurn: 1200, cardSel: 1400, map: 2400, macro: 2200, shopOpen: 1100, autoProc: 750, gameOver: 5000, menuStart: 3000);
        AddPresetButton(presetRow, zh ? "慢速解说" : Labels.Ko("Slow", "느림"),
            combat: 1500, endTurn: 1800, cardSel: 2000, map: 3500, macro: 3200, shopOpen: 1500, autoProc: 1000, gameOver: 6500, menuStart: 4000);

        // ---- Scrollable Settings Body (prevents overflow on 720p / scaled HUDs) ----
        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        root.AddChild(_scroll);

        VBoxContainer bodyRoot = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _scroll.AddChild(bodyRoot);
        for (int pg = 0; pg < 5; pg++)
        {
            VBoxContainer page = new VBoxContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            page.AddThemeConstantOverride("separation", (int)(12 * _scale));
            bodyRoot.AddChild(page);
            _pages.Add(page);
        }
        VBoxContainer pageFeatures = _pages[0], pageSwing = _pages[1], pageKeys = _pages[2], pageSpeed = _pages[3], pageModel = _pages[4];
        AddSectionHeader(pageSpeed, L3("节奏预设", "Speed Preset", "속도 프리셋"));
        pageSpeed.AddChild(presetRow);
        VBoxContainer body = pageSwing;

        // ---- Section 0: Model Selection (Auto / Manual) ----
        _modelAutoActiveStyle = MakeStyle(new Color(Hud.Good, 0.20f), new Color(Hud.Good, 0.82f), 6, 8, 4);
        _modelManualActiveStyle = MakeStyle(new Color(Hud.Gold, 0.22f), new Color(Hud.Gold, 0.90f), 6, 8, 4);
        _modelMismatchActiveStyle = MakeStyle(new Color(Hud.Bad, 0.20f), new Color(Hud.Bad, 0.85f), 6, 8, 4);
        _modelIdleStyle = MakeStyle(new Color(1f, 1f, 1f, 0.05f), new Color(Hud.GoldDim, 0.40f), 6, 8, 4);
        _modelHoverStyle = MakeStyle(new Color(Hud.Gold, 0.16f), new Color(Hud.Gold, 0.78f), 6, 8, 4);
        _modelFailedStyle = MakeStyle(new Color(Hud.Bad, 0.10f), new Color(Hud.Bad, 0.45f), 6, 8, 4);

        // Model selection is rarely touched (auto-match is the norm): folded by default and placed last.
        _modelSection = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _modelSection.AddThemeConstantOverride("separation", (int)(6 * _scale));
        AddSectionHeader(_modelSection, L3("模型选择", "Model Selection", "모델 선택"));
        _modelFoldBtn = MakeButton(_modelSection, "", 13, new Color(1f, 1f, 1f, 0.05f), new Color(Hud.Gold, 0.45f), Hud.Gold);
        _modelFoldBtn.Alignment = HorizontalAlignment.Left;
        _modelFoldBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (Hud.BoldFont != null)
        {
            _modelFoldBtn.AddThemeFontOverride("font", Hud.BoldFont);
        }
        _modelFoldBtn.Pressed += () =>
        {
            _modelExpanded = !_modelExpanded;
            SyncModelFold();
        };

        HBoxContainer modelHeadRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        modelHeadRow.AddThemeConstantOverride("separation", (int)(6 * _scale));
        _modelSection.AddChild(modelHeadRow);

        _modelInfoLabel = MakeLabel(modelHeadRow, zh ? "当前模型: 读取中…" : Labels.Ko("Active model: loading…", "사용 중인 모델: 불러오는 중…"), 12, Hud.Cream);
        _modelInfoLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _modelInfoLabel.ClipText = true;
        _modelInfoLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        _modelWarnLabel = MakeLabel(_modelSection, "", 12, Hud.Mid, bold: true);
        _modelWarnLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _modelWarnLabel.Visible = false;

        _modelContent = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _modelContent.AddThemeConstantOverride("separation", (int)(6 * _scale));
        _modelSection.AddChild(_modelContent);

        Button refreshModelsBtn = MakeButton(_modelContent, zh ? "刷新列表" : Labels.Ko("Refresh", "새로고침"), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
        refreshModelsBtn.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        refreshModelsBtn.Pressed += () => RefreshModelsRequested?.Invoke();

        _modelListBox = new HFlowContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _modelListBox.AddThemeConstantOverride("h_separation", (int)(8 * _scale));
        _modelListBox.AddThemeConstantOverride("v_separation", (int)(8 * _scale));
        _modelContent.AddChild(_modelListBox);

        _modelEmptyLabel = MakeLabel(_modelContent, zh ? "模型目录暂无 .pt 文件，请放入权重后点击「刷新列表」" : Labels.Ko("No .pt files found; add weights and click Refresh", "모델 폴더에 .pt 파일이 없습니다. 파일을 넣고 새로고침을 누르세요"), 12, SoftText);
        _modelEmptyLabel.Visible = false;
        SyncModelFold();

        // ---- Section 1: Quick Toggles ----
        // ---- Win-rate swing tab: what is shown, a live preview, where it applies, the record file ----
        int vLang = Labels.Chinese ? SwingVerdict.LangZh : Labels.Korean ? SwingVerdict.LangKo : SwingVerdict.LangEn;
        Color fold = new Color(1f, 1f, 1f, 0.06f);

        // name on the left, control on the right
        HBoxContainer SettingRow(Control parent, string name, float controlWidth)
        {
            HBoxContainer row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", (int)(8 * _scale));
            parent.AddChild(row);
            Label l = MakeLabel(row, name, 13, Hud.Cream);
            l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            HBoxContainer slot = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(controlWidth * _scale, 0) };
            row.AddChild(slot);
            return slot;
        }
        void OnOff(Control slot, Func<bool> getter, Action<bool> setter) =>
            AddTogglePill(slot, () => getter() ? L3("开", "On", "켜짐") : L3("关", "Off", "꺼짐"), getter, setter);
        void Selector(Control slot, int count, Func<int> get, Action<int> set, Func<int, string> format)
        {
            AddCycleSelector(slot, "", count, get, set, format);
            if (slot.GetChildCount() > 0 && slot.GetChild(slot.GetChildCount() - 1) is Control wrap && wrap.GetChildCount() > 0 && wrap.GetChild(0) is Control title)
            {
                title.Visible = false;
            }
        }
        Label Help(Control parent, string text)
        {
            Label l = MakeLabel(parent, text, 12, SoftText);
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            return l;
        }
        VBoxContainer Fold(Control parent, string title)
        {
            Button b = MakeButton(parent, "▶ " + title, 12, fold, new Color(Neutral, 0.60f), Hud.Cream);
            b.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
            VBoxContainer box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
            box.AddThemeConstantOverride("separation", (int)(4 * _scale));
            parent.AddChild(box);
            b.Pressed += () =>
            {
                box.Visible = !box.Visible;
                b.Text = (box.Visible ? "▼ " : "▶ ") + title;
            };
            return box;
        }
        GridContainer Grid(Control parent, int columns)
        {
            GridContainer g = new GridContainer { Columns = columns, MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            g.AddThemeConstantOverride("h_separation", (int)(8 * _scale));
            g.AddThemeConstantOverride("v_separation", (int)(4 * _scale));
            parent.AddChild(g);
            return g;
        }

        Label[] pvResult = new Label[5];
        Label levelHelp = null!;
        Label[][] gridCells = new Label[4][];
        Action verdictChanged = () => { };
        void VerdictSet(Action apply)
        {
            apply();
            verdictChanged();
            NotifyChanged(immediateSave: true);
        }

        // -- 1. what is shown --
        AddSectionHeader(body, L3("胜率涨跌提示", "Win-Rate Swing Display", "승률 등락 표시"));
        OnOff(SettingRow(body, L3("胜率涨跌提示", "Show win-rate swings", "승률 등락 표시"), 96),
            () => _cfg.WinratePopupEnabled, v => VerdictSet(() => _cfg.WinratePopupEnabled = v));
        string[] styleNames = { L3("评语和数字", "Verdict and number", "문구와 숫자"), L3("仅数字", "Number only", "숫자만"), L3("仅评语", "Verdict only", "문구만") };
        Selector(SettingRow(body, L3("显示内容", "What to show", "표시 내용"), 300), styleNames.Length,
            () => Math.Clamp(_cfg.SwingVerdictStyle, 0, 2), idx => VerdictSet(() => _cfg.SwingVerdictStyle = idx), idx => styleNames[idx]);
        string[] levelNames =
        {
            L3("小幅涨跌也显示 (0.5%p)", "Small swings too (0.5%p)", "작은 등락에도 (0.5%p)"),
            L3("明显涨跌才显示 (2%p)", "Clear swings (2%p)", "뚜렷한 등락부터 (2%p)"),
            L3("仅大幅涨跌 (5%p)", "Big swings only (5%p)", "큰 등락에만 (5%p)"),
        };
        Selector(SettingRow(body, L3("显示标准", "Show from", "표시 기준"), 300), levelNames.Length,
            () => Math.Clamp(_cfg.SwingShowLevel, 0, 2), idx => VerdictSet(() => _cfg.SwingShowLevel = idx), idx => levelNames[idx]);
        levelHelp = Help(body, "");
        levelHelp.HorizontalAlignment = HorizontalAlignment.Right;
        OnOff(SettingRow(body, L3("首选也显示运气评语", "Luck note on a top pick", "최선의 선택에도 불운 문구 표시"), 96),
            () => _cfg.SwingVerdictLuckNote, v => VerdictSet(() => _cfg.SwingVerdictLuckNote = v));
        Help(body, L3("选了首选但胜率下跌时，显示「最优，运差」之类的评语。",
            "When a top pick is followed by a drop, says something like \"Best, tough break\".",
            "1순위를 골랐는데 승률이 내리면 \"최선, 아쉬운 운\"처럼 표시합니다."));

        // -- 2. preview --
        AddSectionHeader(body, L3("预览", "Preview", "미리보기"));
        _adviceStateLabel = MakeLabel(body, "", 12, SoftText, bold: true);
        _adviceStateLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        GridContainer pvGrid = Grid(body, 2);
        MakeLabel(pvGrid, L3("选择情况", "Decision", "선택 상황"), 12, SoftText).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        MakeLabel(pvGrid, L3("画面上显示", "What appears", "화면에 뜨는 내용"), 12, SoftText).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        // fixed sample decisions: label, place toggle, differed, my %, top %, swing, noun
        (string Name, Func<bool> Where, string WhereName, bool Differ, double Mine, double Top, double Delta, int Noun)[] samples =
        {
            (L3("选牌：AI 明显看低的牌，下跌 3.1%p", "Card reward: a pick the AI rated clearly lower, -3.1%p", "카드 선택: AI가 뚜렷이 낮게 본 카드, 3.1%p 하락"),
                () => _cfg.WinratePopupCard, L3("选牌", "Card Select", "카드 선택"), true, 0.05, 0.90, -3.1, SwingVerdict.NounPick),
            (L3("地图：不是首选的路线，上涨 1.5%p", "Map: not the top route, +1.5%p", "지도: 1순위가 아닌 길, 1.5%p 상승"),
                () => _cfg.WinratePopupMap, L3("地图", "Map", "지도"), true, 0.30, 0.60, 1.5, SwingVerdict.NounMap),
            (L3("战斗：选了首选，下跌 6%p", "Combat: the top pick, -6%p", "전투: 1순위 선택, 6%p 하락"),
                () => _cfg.WinratePopupCombat, L3("战斗", "Combat", "전투"), false, 0.90, 0.90, -6.0, SwingVerdict.NounCombat),
            (L3("战斗：AI 几乎没考虑的出招，下跌 7.2%p", "Combat: a move the AI barely considered, -7.2%p", "전투: AI가 거의 안 본 수, 7.2%p 하락"),
                () => _cfg.WinratePopupCombat, L3("战斗", "Combat", "전투"), true, 0.005, 0.90, -7.2, SwingVerdict.NounCombat),
            (L3("选牌：与首选接近的牌，上涨 5.5%p", "Card reward: a pick close to the top one, +5.5%p", "카드 선택: 1순위와 근소한 차이의 카드, 5.5%p 상승"),
                () => _cfg.WinratePopupCard, L3("选牌", "Card Select", "카드 선택"), true, 0.30, 0.50, 5.5, SwingVerdict.NounPick),
        };
        for (int i = 0; i < samples.Length; i++)
        {
            Label name = MakeLabel(pvGrid, samples[i].Name, 12, Hud.Cream);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            pvResult[i] = MakeLabel(pvGrid, "", 13, Hud.Cream, bold: true);
            pvResult[i].SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            pvResult[i].AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }

        VBoxContainer endTurnBox = Fold(body, L3("结束回合时的规则", "Rules for ending the turn", "턴을 종료할 때의 평가 규칙"));
        GridContainer etGrid = Grid(endTurnBox, 2);
        (string A, string B)[] etRows =
        {
            (L3("AI 推荐的行动", "What the AI advised", "AI가 추천한 행동"), L3("结束回合时", "If you end the turn", "턴을 종료하면")),
            (L3("结束回合", "End turn", "턴 종료"), L3("不显示", "Nothing shown", "표시 안 함")),
            (L3("使用药水", "Use a potion", "포션 사용"), SwingVerdict.PassedText(SwingVerdict.PassedPotion, vLang)),
            (L3("打出卡牌", "Play a card", "카드 사용"), SwingVerdict.PassedText(SwingVerdict.PassedCard, vLang)),
        };
        for (int i = 0; i < etRows.Length; i++)
        {
            MakeLabel(etGrid, etRows[i].A, 12, i == 0 ? SoftText : Hud.Cream).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            MakeLabel(etGrid, etRows[i].B, 12, i == 0 ? SoftText : Hud.Cream).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
        Help(endTurnBox, L3("结束回合后的涨跌来自敌人回合和抽牌，所以不作评价。",
            "What follows an end turn is the enemy turn and the draw, so it is not graded.",
            "턴을 넘긴 뒤의 등락은 적 턴과 뽑는 카드에서 나오므로 평가하지 않습니다."));

        VBoxContainer allBox = Fold(body, L3("查看全部评语", "Every verdict", "평가 문구 전체 보기"));
        Help(allBox, L3("评语取决于与 AI 推荐的差距和胜率变化。示例用词为战斗。",
            "The verdict depends on how far the pick was from the AI's and how the win rate moved. Shown with the combat wording.",
            "AI 추천과 얼마나 달랐는지, 승률이 어떻게 움직였는지에 따라 문구가 달라집니다. 낱말은 전투 기준입니다."));
        string[] colNames =
        {
            L3("大跌", "Big drop", "큰 하락"), L3("下跌", "Drop", "하락"), L3("小跌", "Small drop", "작은 하락"), L3("持平", "Flat", "변화 없음"),
            L3("小涨", "Small rise", "작은 상승"), L3("上涨", "Rise", "상승"), L3("大涨", "Big rise", "큰 상승"),
        };
        string[] rowNames =
        {
            L3("与首选一致", "Same as the top pick", "1순위와 같음"), L3("接近首选", "Close to it", "근소한 차이"),
            L3("明显低于首选", "Clearly below it", "뚜렷이 낮게 본 수"), L3("几乎未考虑", "Barely considered", "거의 안 본 수"),
        };
        Label GridCell(GridContainer g, string text, int size, Color color)
        {
            Label l = MakeLabel(g, text, size, color);
            l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            l.CustomMinimumSize = new Vector2(64 * _scale, 0);
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            l.HorizontalAlignment = HorizontalAlignment.Center;
            return l;
        }
        GridContainer colGrid = Grid(allBox, 7);
        for (int c = 0; c < 7; c++)
        {
            GridCell(colGrid, colNames[c], 11, c < 3 ? new Color(1f, 0.62f, 0.58f) : c > 3 ? new Color(0.62f, 0.92f, 0.64f) : SoftText);
        }
        for (int g = 0; g < 4; g++)
        {
            MakeLabel(allBox, rowNames[g], 12, Hud.Gold, bold: true);
            GridContainer rowGrid = Grid(allBox, 7);
            gridCells[g] = new Label[7];
            for (int c = 0; c < 7; c++)
            {
                gridCells[g][c] = GridCell(rowGrid, "", 12, Hud.Cream);
            }
        }

        verdictChanged = () =>
        {
            SwingVerdict.LuckNote = _cfg.SwingVerdictLuckNote;
            bool advice = AdviceOnScreen?.Invoke() ?? true;
            levelHelp.Text = L3("地图选择从 ", "Map choices show from ", "지도에서는 ")
                + SwingVerdict.ShowFrom(_cfg.SwingShowLevel, true).ToString("0.##") + L3("%p 起显示。", "%p.", "%p부터 표시합니다.");
            for (int i = 0; i < samples.Length; i++)
            {
                var s = samples[i];
                string why = !_cfg.WinratePopupEnabled ? L3("全部关闭", "all off", "전체 꺼짐")
                    : !s.Where() ? s.WhereName + L3(" 关闭", " off", " 꺼짐")
                    : !s.Differ && advice ? L3("首选", "top pick", "1순위")
                    : Math.Abs(s.Delta) < SwingVerdict.ShowFrom(_cfg.SwingShowLevel, s.Noun == SwingVerdict.NounMap) ? L3("低于标准", "below the level", "기준 미만")
                    : "";
                if (why.Length > 0)
                {
                    pvResult[i].Text = L3("不显示", "Not shown", "표시 안 함") + " (" + why + ")";
                    pvResult[i].AddThemeColorOverride("font_color", SoftText);
                    continue;
                }
                string verdict = _cfg.SwingVerdictStyle == 1 ? "" : SwingVerdict.Text(s.Differ, s.Mine, s.Top, s.Delta, s.Noun, vLang);
                string num = (s.Delta < 0 ? "-" : "+") + Math.Abs(s.Delta).ToString("0.0") + "%p";
                pvResult[i].Text = _cfg.SwingVerdictStyle == 2 && verdict.Length > 0 ? verdict : (verdict.Length > 0 ? verdict + " " : "") + num;
                pvResult[i].AddThemeColorOverride("font_color", s.Delta < 0 ? new Color(1f, 0.55f, 0.50f) : new Color(0.60f, 0.92f, 0.62f));
            }
            for (int g = 0; g < 4; g++)
            {
                for (int c = 0; c < 7; c++)
                {
                    gridCells[g][c].Text = g == 0 && c < 3 && !_cfg.SwingVerdictLuckNote ? "—" : SwingVerdict.Cell(g, c, SwingVerdict.NounCombat, vLang);
                }
            }
        };
        _verdictPreview = verdictChanged;
        _adviceShownLast = null;
        RefreshAdviceState();
        verdictChanged();

        // -- 3. where it applies: swing popup and feedback window side by side --
        AddSectionHeader(body, L3("各场合的显示与反馈", "Per Situation: Popup and Feedback", "상황별 표시와 피드백"));
        Help(body, L3("点击顶栏的胜率数字可以打开选择反馈。", "Click the win rate in the top bar to open choice feedback.", "선택 피드백은 승률 숫자를 누르면 볼 수 있습니다."));
        GridContainer whereGrid = Grid(body, 3);
        MakeLabel(whereGrid, L3("选择场合", "Decision", "선택 상황"), 12, SoftText).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        MakeLabel(whereGrid, L3("画面显示", "Show popup", "화면에 표시"), 12, SoftText).CustomMinimumSize = new Vector2(130 * _scale, 0);
        MakeLabel(whereGrid, L3("保留反馈", "Keep feedback", "피드백에 남기기"), 12, SoftText).CustomMinimumSize = new Vector2(130 * _scale, 0);
        void WhereRow(string name, Func<bool> popGet, Action<bool> popSet, Func<bool> fbGet, Action<bool> fbSet)
        {
            MakeLabel(whereGrid, name, 13, Hud.Cream).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            HBoxContainer a = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(96 * _scale, 0) };
            whereGrid.AddChild(a);
            OnOff(a, popGet, v => VerdictSet(() => popSet(v)));
            HBoxContainer b = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(96 * _scale, 0) };
            whereGrid.AddChild(b);
            OnOff(b, fbGet, v => { fbSet(v); NotifyChanged(immediateSave: true); });
        }
        WhereRow(L3("战斗", "Combat", "전투"), () => _cfg.WinratePopupCombat, v => _cfg.WinratePopupCombat = v, () => _cfg.FeedbackCombat, v => _cfg.FeedbackCombat = v);
        WhereRow(L3("选牌", "Card Select", "카드 선택"), () => _cfg.WinratePopupCard, v => _cfg.WinratePopupCard = v, () => _cfg.FeedbackCard, v => _cfg.FeedbackCard = v);
        WhereRow(L3("地图", "Map", "지도"), () => _cfg.WinratePopupMap, v => _cfg.WinratePopupMap = v, () => _cfg.FeedbackMap, v => _cfg.FeedbackMap = v);
        WhereRow(L3("遗物/奖励", "Relics and rewards", "유물과 보상"), () => _cfg.WinratePopupRelic, v => _cfg.WinratePopupRelic = v, () => _cfg.FeedbackRelic, v => _cfg.FeedbackRelic = v);
        WhereRow(L3("古神遗物", "Ancient relics", "고대의 존재 유물"), () => _cfg.WinratePopupAncient, v => _cfg.WinratePopupAncient = v, () => _cfg.FeedbackAncient, v => _cfg.FeedbackAncient = v);
        WhereRow(L3("其他", "Other", "기타"), () => _cfg.WinratePopupOther, v => _cfg.WinratePopupOther = v, () => _cfg.FeedbackOther, v => _cfg.FeedbackOther = v);
        body.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6 * _scale), MouseFilter = Control.MouseFilterEnum.Ignore });
        int[] histSteps = { 5, 10, 20, 30, 50, 100 };
        Selector(SettingRow(body, L3("保留的反馈条数", "Feedback entries kept", "보관할 피드백 수"), 200), histSteps.Length,
            () =>
            {
                int best = 0;
                for (int i = 1; i < histSteps.Length; i++)
                {
                    if (Math.Abs(histSteps[i] - _cfg.FeedbackHistoryMax) < Math.Abs(histSteps[best] - _cfg.FeedbackHistoryMax)) best = i;
                }
                return best;
            },
            idx =>
            {
                _cfg.FeedbackHistoryMax = histSteps[idx];
                NotifyChanged(immediateSave: true);
            },
            idx => L3(histSteps[idx] + " 条", histSteps[idx].ToString(), histSteps[idx] + "개"));

        // -- 4. record file --
        AddSectionHeader(body, L3("选择记录文件", "Choice Record File", "내 선택 기록"));
        OnOff(SettingRow(body, L3("把我的选择保存到文件", "Save my choices to a file", "내 선택을 파일로 저장"), 96),
            () => _cfg.ChoiceLogEnabled, v => { _cfg.ChoiceLogEnabled = v; NotifyChanged(immediateSave: true); });
        HBoxContainer choiceRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        choiceRow.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(choiceRow);
        Label choiceStatsLabel = MakeLabel(choiceRow, "", 12, SoftText);
        choiceStatsLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        choiceStatsLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        Button choiceFolderBtn = MakeButton(choiceRow, L3("打开记录文件夹", "Open Record Folder", "기록 폴더 열기"), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
        choiceFolderBtn.Pressed += () => OpenChoiceFolder?.Invoke();
        _refreshers.Add(() => choiceStatsLabel.Text = ChoiceStats?.Invoke() ?? "");

        // ---- Hotkeys (click a button, then press the new key) ----
        body = pageKeys;
        AddSectionHeader(body, L3("自动模式按键（点击后按下新按键）", "Auto-Mode Keys (click, then press a key or mouse side button)", "자동 모드 키 (버튼을 누른 뒤 새 키나 마우스 옆버튼·휠 클릭 입력)"));
        GridContainer keyGrid = new GridContainer
        {
            Columns = 2,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        keyGrid.AddThemeConstantOverride("h_separation", (int)(8 * _scale));
        keyGrid.AddThemeConstantOverride("v_separation", (int)(10 * _scale));
        body.AddChild(keyGrid);
        AddKeyBind(keyGrid, () => L3("全自动", "Full Auto", "풀 오토"), () => _cfg.AutoplayKey, v => _cfg.AutoplayKey = v);
        AddKeyBind(keyGrid, () => L3("自动战斗", "Auto Combat", "오토전투"), () => _cfg.AutoplayCombatOnlyKey, v => _cfg.AutoplayCombatOnlyKey = v);
        AddKeyBind(keyGrid, () => L3("仅战斗手动", "Manual Combat", "전투만 수동"), () => _cfg.AutoplayNonCombatKey, v => _cfg.AutoplayNonCombatKey = v);
        AddKeyBind(keyGrid, () => L3("自定义", "Custom", "커스텀"), () => _cfg.AutoplayCustomKey, v => _cfg.AutoplayCustomKey = v);
        AddSectionHeader(body, L3("辅助与界面按键", "Assist & Display Keys", "어시스트·화면 키"));
        GridContainer keyGrid2 = new GridContainer
        {
            Columns = 2,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        keyGrid2.AddThemeConstantOverride("h_separation", (int)(8 * _scale));
        keyGrid2.AddThemeConstantOverride("v_separation", (int)(10 * _scale));
        body.AddChild(keyGrid2);
        AddKeyBind(keyGrid2, () => L3("单步辅助", "Assist", "한 수 실행"), () => _cfg.AssistKey, v => _cfg.AssistKey = v);
        AddKeyBind(keyGrid2, () => L3("画面高亮", "Highlights", "추천 강조"), () => _cfg.HighlightKey, v => _cfg.HighlightKey = v);
        AddKeyBind(keyGrid2, () => L3("详情", "Details", "상세 보기"), () => _cfg.DetailKey, v => _cfg.DetailKey = v);
        AddKeyBind(keyGrid2, () => L3("显示/隐藏 HUD", "Show/Hide HUD", "HUD 보이기/숨기기"), () => _cfg.ToggleKey, v => _cfg.ToggleKey = v);
        AddKeyBind(keyGrid2, () => L3("到 Boss 的推荐路线", "Route to Boss", "보스까지 추천 길"), () => _cfg.MapRouteKey, v => _cfg.MapRouteKey = v);
        AddKeyBind(keyGrid2, () => L3("设置", "Settings", "설정창"), () => _cfg.SettingsKey, v => _cfg.SettingsKey = v);

        AddSectionHeader(body, L3("更多按键（默认未设置）", "More Keys (unbound by default)", "추가 단축키 (기본은 지정 안 됨)"));
        GridContainer keyGrid3 = new GridContainer
        {
            Columns = 2,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        keyGrid3.AddThemeConstantOverride("h_separation", (int)(8 * _scale));
        keyGrid3.AddThemeConstantOverride("v_separation", (int)(10 * _scale));
        body.AddChild(keyGrid3);
        AddKeyBind(keyGrid3, () => L3("关闭自动", "Auto Off", "자동 끔"), () => _cfg.AutoplayOffKey, v => _cfg.AutoplayOffKey = v);
        AddKeyBind(keyGrid3, () => L3("选择反馈窗口", "Feedback Window", "선택 피드백 창"), () => _cfg.FeedbackKey, v => _cfg.FeedbackKey = v);
        AddKeyBind(keyGrid3, () => L3("胜率涨跌提示", "Swing Display", "승률 등락 표시"), () => _cfg.SwingToggleKey, v => _cfg.SwingToggleKey = v);
        AddKeyBind(keyGrid3, () => L3("记录手动选择", "Record My Choices", "내 선택 기록"), () => _cfg.ChoiceLogKey, v => _cfg.ChoiceLogKey = v);
        AddKeyBind(keyGrid3, () => L3("上一条反馈", "Previous Feedback", "피드백 이전"), () => _cfg.FeedbackPrevKey, v => _cfg.FeedbackPrevKey = v);
        AddKeyBind(keyGrid3, () => L3("下一条反馈", "Next Feedback", "피드백 다음"), () => _cfg.FeedbackNextKey, v => _cfg.FeedbackNextKey = v);
        MakeLabel(body, L3("每个功能可设两个按键（右侧为备用）。捕获时按 Backspace 清除。", "Each action takes two keys (the right one is optional). While capturing, Backspace clears it.", "기능마다 키를 두 개까지 지정할 수 있습니다 (오른쪽 + 칸이 대체 키). 입력을 기다리는 중에 Backspace를 누르면 지웁니다."), 13, SoftText);
        _keyWarnLabel = MakeLabel(body, "", 14, Hud.Bad, bold: true);
        _keyWarnLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _keyWarnLabel.Visible = false;
        _refreshers.Add(RefreshKeyButtons);

        body = pageFeatures;
        AddSectionHeader(body, L3("AI 自动", "AI Auto", "AI 오토"));
        // The scope pills mirror the active mode; editing one while a fixed mode is on copies that mode's
        // scope into the custom scope and switches to Custom.
        bool FixedMode() => _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.All)
            || _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.CombatOnly)
            || _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.NonCombatOnly);
        bool ScopeShown(bool combat, bool custom) =>
            _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.All) ? true
            : _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.CombatOnly) ? combat
            : _getAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.NonCombatOnly) ? !combat
            : custom;
        void ScopeAdopt()
        {
            if (!FixedMode())
            {
                return;
            }
            bool c = ScopeShown(true, false), o = ScopeShown(false, false);
            _cfg.AutoCombatNormal = _cfg.AutoCombatElite = _cfg.AutoCombatBoss = c;
            _cfg.AutoMap = _cfg.AutoCardReward = _cfg.AutoRewards = _cfg.AutoShop = _cfg.AutoEvent = _cfg.AutoRest = o;
            _setAutoplayEnabled(SpireAdvisor.Game.AutoPlayScope.Custom, true);
            Changed?.Invoke();
        }
        // Auto-play mode: one of four, or none (click the active one again to turn auto-play off).
        HBoxContainer modeRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        modeRow.AddThemeConstantOverride("separation", (int)(6 * _scale));
        body.AddChild(modeRow);
        string WithKey(string name, string key) => string.IsNullOrWhiteSpace(key) ? name : $"{name}\n{key}";
        SpireAdvisor.Game.AutoPlayScope[] allScopes =
        {
            SpireAdvisor.Game.AutoPlayScope.All, SpireAdvisor.Game.AutoPlayScope.CombatOnly,
            SpireAdvisor.Game.AutoPlayScope.NonCombatOnly, SpireAdvisor.Game.AutoPlayScope.Custom,
        };
        AddPresetButton(modeRow, () => WithKey(L3("关闭", "Off", "끔"), _cfg.AutoplayOffKey),
            () => !allScopes.Any(sc => _getAutoplayEnabled(sc)),
            () =>
            {
                foreach (SpireAdvisor.Game.AutoPlayScope sc in allScopes)
                {
                    if (_getAutoplayEnabled(sc))
                    {
                        _setAutoplayEnabled(sc, false);
                    }
                }
                Changed?.Invoke();
                RefreshFromConfig();
            });
        void AddMode(Func<string> label, SpireAdvisor.Game.AutoPlayScope scope) =>
            AddPresetButton(modeRow, label, () => _getAutoplayEnabled(scope),
                () => { _setAutoplayEnabled(scope, !_getAutoplayEnabled(scope)); Changed?.Invoke(); RefreshFromConfig(); });
        AddMode(() => WithKey(L3("全自动", "Full Auto", "풀 오토"), _cfg.AutoplayKey), SpireAdvisor.Game.AutoPlayScope.All);
        AddMode(() => WithKey(L3("自动战斗", "Auto Combat", "오토전투"), _cfg.AutoplayCombatOnlyKey), SpireAdvisor.Game.AutoPlayScope.CombatOnly);
        AddMode(() => WithKey(L3("仅战斗手动", "Manual Combat", "전투만 수동"), _cfg.AutoplayNonCombatKey), SpireAdvisor.Game.AutoPlayScope.NonCombatOnly);
        AddMode(() => WithKey(L3("自定义", "Custom", "커스텀"), _cfg.AutoplayCustomKey), SpireAdvisor.Game.AutoPlayScope.Custom);
        // Detail toggles sit one level below the presets: indented, with a thin guide line and a muted caption.
        MarginContainer scopeIndent = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        scopeIndent.AddThemeConstantOverride("margin_left", (int)(14 * _scale));
        body.AddChild(scopeIndent);
        PanelContainer scopePanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat scopeStyle = new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0.18f), BorderColor = new Color(Hud.GoldDim, 0.55f) };
        scopeStyle.BorderWidthLeft = Math.Max(2, (int)(3 * _scale));
        scopeStyle.ContentMarginLeft = 10 * _scale;
        scopeStyle.ContentMarginRight = 8 * _scale;
        scopeStyle.ContentMarginTop = 6 * _scale;
        scopeStyle.ContentMarginBottom = 6 * _scale;
        scopePanel.AddThemeStyleboxOverride("panel", scopeStyle);
        scopeIndent.AddChild(scopePanel);
        VBoxContainer scopeBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        scopeBox.AddThemeConstantOverride("separation", (int)(5 * _scale));
        scopePanel.AddChild(scopeBox);
        MakeLabel(scopeBox, L3("AI 操作范围（开=由 AI 操作；修改即切换为自定义）", "What the AI plays (editing switches to Custom)", "AI가 진행하는 범위 (켬 = AI · 바꾸면 커스텀으로 전환)"), 11, SoftText);
        HBoxContainer scopeRow1 = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        scopeRow1.AddThemeConstantOverride("separation", (int)(8 * _scale));
        scopeBox.AddChild(scopeRow1);
        AddTogglePill(scopeRow1, L3("普通战斗", "Normal Fights", "일반 전투"), () => ScopeShown(true, _cfg.AutoCombatNormal), v => { ScopeAdopt(); _cfg.AutoCombatNormal = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow1, L3("精英战斗", "Elite Fights", "엘리트 전투"), () => ScopeShown(true, _cfg.AutoCombatElite), v => { ScopeAdopt(); _cfg.AutoCombatElite = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow1, L3("Boss 战斗", "Boss Fights", "보스 전투"), () => ScopeShown(true, _cfg.AutoCombatBoss), v => { ScopeAdopt(); _cfg.AutoCombatBoss = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        HBoxContainer scopeRow2 = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        scopeRow2.AddThemeConstantOverride("separation", (int)(8 * _scale));
        scopeBox.AddChild(scopeRow2);
        AddTogglePill(scopeRow2, L3("地图路线", "Map", "지도"), () => ScopeShown(false, _cfg.AutoMap), v => { ScopeAdopt(); _cfg.AutoMap = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow2, L3("卡牌奖励", "Card Rewards", "카드 보상"), () => ScopeShown(false, _cfg.AutoCardReward), v => { ScopeAdopt(); _cfg.AutoCardReward = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow2, L3("其他奖励/宝箱", "Other Rewards", "기타 보상·보물"), () => ScopeShown(false, _cfg.AutoRewards), v => { ScopeAdopt(); _cfg.AutoRewards = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        HBoxContainer scopeRow3 = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        scopeRow3.AddThemeConstantOverride("separation", (int)(8 * _scale));
        scopeBox.AddChild(scopeRow3);
        AddTogglePill(scopeRow3, L3("商店", "Shop", "상점"), () => ScopeShown(false, _cfg.AutoShop), v => { ScopeAdopt(); _cfg.AutoShop = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow3, L3("事件", "Events", "이벤트"), () => ScopeShown(false, _cfg.AutoEvent), v => { ScopeAdopt(); _cfg.AutoEvent = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });
        AddTogglePill(scopeRow3, L3("火堆", "Rest Sites", "휴식 장소"), () => ScopeShown(false, _cfg.AutoRest), v => { ScopeAdopt(); _cfg.AutoRest = v; NotifyChanged(immediateSave: true); RefreshFromConfig(); });

        AddSectionHeader(body, L3("AI 辅助", "AI Assist", "AI 어시스트"));
        HBoxContainer toggleRow1 = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        toggleRow1.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(toggleRow1);

        AddTogglePill(toggleRow1, () => zh ? $"画面高亮 ({_cfg.HighlightKey})" : Labels.Ko($"Highlights ({_cfg.HighlightKey})", $"추천 강조 ({_cfg.HighlightKey})"),
            () => _cfg.HighlightEnabled,
            v => { _cfg.HighlightEnabled = v; NotifyChanged(immediateSave: true); });

        AddTogglePill(toggleRow1, () => zh ? $"单步辅助 ({_cfg.AssistKey})" : Labels.Ko($"Assist ({_cfg.AssistKey})", $"한 수 실행 ({_cfg.AssistKey})"),
            () => _cfg.AssistClickEnabled,
            v => { _cfg.AssistClickEnabled = v; NotifyChanged(immediateSave: true); });

        HBoxContainer mapRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        mapRow.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(mapRow);
        AddTogglePill(mapRow, L3("地图：只亮推荐的下一格", "Map: Only the Recommended Node", "지도: 추천 칸만 밝게"),
            () => _cfg.MapOnlyRecommended,
            v => { _cfg.MapOnlyRecommended = v; NotifyChanged(immediateSave: true); });
        AddTogglePill(mapRow, () => L3("地图：到 Boss 的推荐路线", "Map: Recommended Route to Boss", "지도: 보스까지 추천 길") + (string.IsNullOrWhiteSpace(_cfg.MapRouteKey) ? "" : $" ({_cfg.MapRouteKey})"),
            () => _cfg.MapRouteEnabled,
            v => { _cfg.MapRouteEnabled = v; NotifyChanged(immediateSave: true); });

        AddSectionHeader(body, L3("其他选项", "Other Options", "기타 옵션"));
        HBoxContainer toggleRow2 = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        toggleRow2.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(toggleRow2);

        AddTogglePill(toggleRow2, L3("结束回合会死时暂停自动", "Pause Before a Lethal End Turn", "죽는 턴 종료 전에 자동 멈춤"),
            () => _cfg.AutoplayLethalGuard,
            v => { _cfg.AutoplayLethalGuard = v; NotifyChanged(immediateSave: true); });
        AddTogglePill(toggleRow2, zh ? "结算后自动开新局" : Labels.Ko("Auto-Restart After Run", "끝나면 새 게임 자동 시작"),
            () => _cfg.AutoplayAutoRestart,
            v => { _cfg.AutoplayAutoRestart = v; NotifyChanged(immediateSave: true); });

        AddTogglePill(toggleRow2, zh ? "自动运行时后台保活" : Labels.Ko("Background Keep-Alive", "자동 중 백그라운드 유지"),
            () => _cfg.BackgroundKeepAlive,
            v => { _cfg.BackgroundKeepAlive = v; NotifyChanged(immediateSave: true); });

        AddTogglePill(toggleRow2, zh ? "顶栏实时胜率" : Labels.Ko("Top-Bar Win Rate", "상단 실시간 승률"),
            () => _cfg.ShowTopbarWinrate,
            v => { _cfg.ShowTopbarWinrate = v; NotifyChanged(immediateSave: true); });

        HBoxContainer? serverRowForModelTab = null;
        if (_server != null)
        {
            HBoxContainer srvRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            srvRow.AddThemeConstantOverride("separation", (int)(6 * _scale));
            serverRowForModelTab = srvRow;

            AddTogglePill(srvRow, zh ? "自动启停本地服务" : Labels.Ko("Auto Server", "서버 자동 실행"),
                () => _cfg.AutoManageServer,
                v =>
                {
                    _cfg.AutoManageServer = v;
                    _server.ApplyAutoManageSetting(v);
                    NotifyChanged(immediateSave: true);
                });

            Button openModels = MakeButton(srvRow, zh ? "模型目录" : Labels.Ko("Models", "모델 폴더"), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
            openModels.Pressed += _server.OpenModelsFolder;

            Button restartSrv = MakeButton(srvRow, zh ? "重启服务" : Labels.Ko("Restart", "서버 재시작"), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
            restartSrv.Pressed += _server.RequestRestart;

            Button dlModels = MakeButton(srvRow, zh ? "下载权重" : Labels.Ko("Weights", "모델 받기"), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
            dlModels.Pressed += _server.OpenDownloadPage;
        }

        // Auto-restart target mode, character & ascension (default: follow last played run)
        HBoxContainer restartModeRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        restartModeRow.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(restartModeRow);

        (string Id, string Zh, string En)[] modeOpts =
        {
            ("AUTO", "跟随上局", "Follow Last"),
            ("STANDARD", "标准", "Standard"),
            ("DREAD", "恐惧", "Dread"),
        };
        AddCycleSelector(restartModeRow, zh ? "重开模式:" : Labels.Ko("Restart Mode:", "새 게임 모드:"), modeOpts.Length,
            () =>
            {
                string cur = Config.NormalizeAutoplayGameMode(_cfg.AutoplayGameMode);
                for (int i = 0; i < modeOpts.Length; i++)
                {
                    if (string.Equals(modeOpts[i].Id, cur, StringComparison.OrdinalIgnoreCase)) return i;
                }
                return 0;
            },
            idx =>
            {
                _cfg.AutoplayGameMode = modeOpts[idx].Id;
                NotifyChanged(immediateSave: true);
            },
            idx => zh ? modeOpts[idx].Zh : Labels.Korean ? (idx == 0 ? "지난 판과 같게" : idx == 1 ? "일반" : "공포") : modeOpts[idx].En);

        HBoxContainer restartRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        restartRow.AddThemeConstantOverride("separation", (int)(8 * _scale));
        body.AddChild(restartRow);

        (string Id, string Zh, string En)[] charOpts =
        {
            ("AUTO", "跟随上局", "Follow Last"),
            ("IRONCLAD", "铁甲战士", "Ironclad"),
            ("SILENT", "静默猎手", "Silent"),
            ("DEFECT", "故障机器人", "Defect"),
            ("FOOL", "愚者", "Fool"),
            ("REGENT", "储君", "Regent"),
            ("NECROBINDER", "亡灵契约师", "Necrobinder"),
        };
        AddCycleSelector(restartRow, zh ? "重开角色:" : Labels.Ko("Restart Char:", "새 게임 캐릭터:"), charOpts.Length,
            () =>
            {
                string cur = (_cfg.AutoplayCharacter ?? "AUTO").Trim().ToUpperInvariant();
                for (int i = 0; i < charOpts.Length; i++)
                {
                    if (string.Equals(charOpts[i].Id, cur, StringComparison.OrdinalIgnoreCase)) return i;
                }
                return 0;
            },
            idx =>
            {
                _cfg.AutoplayCharacter = charOpts[idx].Id;
                NotifyChanged(immediateSave: true);
            },
            idx => zh ? charOpts[idx].Zh : Labels.Korean ? (idx == 0 ? "지난 판과 같게" : Labels.CharacterName(charOpts[idx].Id)) : charOpts[idx].En);

        AddCycleSelector(restartRow, zh ? "重开进阶:" : Labels.Ko("Ascension:", "새 게임 승천:"), 12,
            () => Math.Clamp(_cfg.AutoplayAscension, -1, 10) + 1,
            idx =>
            {
                _cfg.AutoplayAscension = idx - 1;
                NotifyChanged(immediateSave: true);
            },
            idx => idx == 0 ? (zh ? "跟随上局" : Labels.Ko("Follow Last", "지난 판과 같게")) : $"A{idx - 1}");

        AddSectionHeader(body, L3("界面与显示", "Interface & Display", "화면 표시"));
        string[] langCodes = { "auto", "ko", "zh", "en" };
        AddCycleSelector(body, L3("界面语言", "Language", "표시 언어"), langCodes.Length,
            () => Math.Max(0, Array.IndexOf(langCodes, Config.NormalizeLanguage(_cfg.Language))),
            idx =>
            {
                _cfg.Language = langCodes[idx];
                NotifyChanged(immediateSave: true);
                UiRebuildRequested?.Invoke();
            },
            idx => idx switch
            {
                1 => "한국어",
                2 => "简体中文",
                3 => "English",
                _ => L3("跟随游戏", "Follow game", "게임 언어 따라가기"),
            });
        AddCycleSelector(body, L3("显示条数", "Rows shown", "보여 줄 선택지 수"), 16,
            () => Math.Clamp(_cfg.TopN, 1, 16) - 1,
            idx =>
            {
                _cfg.TopN = idx + 1;
                NotifyChanged(immediateSave: false);
            },
            idx => L3($"前 {idx + 1} 项", $"Top {idx + 1}", $"상위 {idx + 1}개"));
        float[] topPs = { 1.0f, 0.95f, 0.9f, 0.8f, 0.7f, 0.6f, 0.5f };
        AddCycleSelector(body, L3("概率截断", "Cumulative cut", "누적 확률 컷"), topPs.Length,
            () =>
            {
                int best = 0;
                for (int i = 1; i < topPs.Length; i++)
                {
                    if (Math.Abs(topPs[i] - _cfg.TopP) < Math.Abs(topPs[best] - _cfg.TopP)) best = i;
                }
                return best;
            },
            idx =>
            {
                _cfg.TopP = topPs[idx];
                NotifyChanged(immediateSave: false);
            },
            idx => idx == 0
                ? L3("关闭", "Off", "끔")
                : L3($"累计 {topPs[idx] * 100:0}% 内", $"within {topPs[idx] * 100:0}%", $"합계 {topPs[idx] * 100:0}%까지"));
        AddTogglePill(body, L3("战斗中附带结束回合与药水行", "Combat: also show End Turn and potion rows", "전투 중 턴 종료·포션 줄도 표시"),
            () => _cfg.ShowCombatExtraRows,
            v =>
            {
                _cfg.ShowCombatExtraRows = v;
                NotifyChanged(immediateSave: false);
            });

        AddSectionHeader(body, L3("界面显示强度", "On-Screen Strength", "화면 표시 진하기"));
        AddTimerRow(body, L3("选项高亮：卡牌、奖励、事件", "Highlights: cards, rewards, events", "선택지 강조: 카드·보상·이벤트"), 10, 100, 100, 5, () => _cfg.OpacityHighlight, v => _cfg.OpacityHighlight = v, null, "%");
        AddTimerRow(body, L3("选项高亮：地图节点", "Highlights: map nodes", "선택지 강조: 지도 갈림길"), 10, 100, 100, 5, () => _cfg.OpacityMapHighlight, v => _cfg.OpacityMapHighlight = v, null, "%");
        AddTimerRow(body, L3("概率窗口", "Probability window", "확률창"), 10, 100, 100, 5, () => _cfg.OpacityHud, v => _cfg.OpacityHud = v, null, "%");
        AddTimerRow(body, L3("选择反馈窗口", "Choice feedback window", "선택 피드백 창"), 10, 100, 100, 5, () => _cfg.OpacityFeedback, v => _cfg.OpacityFeedback = v, null, "%");

        // ---- Section 2: Combat & Action Delays ----
        body = pageSpeed;
        AddSectionHeader(body, L3("自定义速度模板（保存全部 12 项时长）", "Custom Speed Presets (all 12 timers)", "내 속도 템플릿 (아래 12개 시간을 통째로 저장)"));
        HBoxContainer savePresetRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        savePresetRow.AddThemeConstantOverride("separation", (int)(6 * _scale));
        body.AddChild(savePresetRow);
        _presetNameInput = new LineEdit
        {
            PlaceholderText = L3("输入模板名", "Preset name", "템플릿 이름 (예: 방송용 느림)"),
            MaxLength = 24,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ClearButtonEnabled = true,
        };
        if (Hud.BodyFont != null)
        {
            _presetNameInput.AddThemeFontOverride("font", Hud.BodyFont);
        }
        _presetNameInput.AddThemeFontSizeOverride("font_size", Math.Max(10, (int)(12 * _scale)));
        _presetNameInput.AddThemeColorOverride("font_color", Hud.Cream);
        _presetNameInput.AddThemeColorOverride("font_placeholder_color", Hud.Muted);
        _presetNameInput.AddThemeStyleboxOverride("normal", MakeStyle(new Color(1f, 1f, 1f, 0.06f), new Color(Hud.GoldDim, 0.55f), 5, 8, 4));
        _presetNameInput.AddThemeStyleboxOverride("focus", MakeStyle(new Color(1f, 1f, 1f, 0.10f), new Color(Hud.Gold, 0.90f), 5, 8, 4));
        _presetNameInput.TextSubmitted += _ => SaveCurrentAsCustomPreset();
        savePresetRow.AddChild(_presetNameInput);
        Button savePresetBtn = MakeButton(savePresetRow, L3("保存模板", "Save Preset", "지금 값 저장"), 12, new Color(Hud.Gold, 0.16f), new Color(Hud.Gold, 0.72f), Hud.Gold);
        savePresetBtn.TooltipText = L3("同名自动覆盖", "Overwrites a preset with the same name", "같은 이름이 있으면 덮어씁니다");
        savePresetBtn.Pressed += SaveCurrentAsCustomPreset;
        _customPresetsFlow = new HFlowContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _customPresetsFlow.AddThemeConstantOverride("h_separation", (int)(6 * _scale));
        _customPresetsFlow.AddThemeConstantOverride("v_separation", (int)(5 * _scale));
        body.AddChild(_customPresetsFlow);
        _customPresetsStatus = MakeLabel(body, "", 12, Hud.Muted);
        _customPresetsStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        RebuildCustomPresetsUi(null);

        AddSectionHeader(body, zh ? "战斗与操作时长（毫秒 / 秒）" : Labels.Ko("Combat & Action Delays (ms / s)", "전투·행동 지연 (ms / 초)"));

        AddTimerRow(body,
            zh ? "战斗出牌 / 用药间隔" : Labels.Ko("Combat Card / Potion", "전투 카드 / 포션 간격"),
            50, 5000, 15000, 50,
            () => _cfg.AutoplayDelayCombatCardMs,
            v => _cfg.AutoplayDelayCombatCardMs = v);

        AddTimerRow(body,
            zh ? "战斗结束回合延迟" : Labels.Ko("Combat End Turn", "턴 종료 지연"),
            50, 5000, 15000, 50,
            () => _cfg.AutoplayDelayCombatEndTurnMs,
            v => _cfg.AutoplayDelayCombatEndTurnMs = v);

        AddTimerRow(body,
            zh ? "选牌界面每步延迟" : Labels.Ko("Card Select Pick", "카드 선택 지연"),
            50, 5000, 15000, 50,
            () => _cfg.AutoplayDelayCardSelectMs,
            v => _cfg.AutoplayDelayCardSelectMs = v);

        AddTimerRow(body,
            zh ? "选地图路线延迟" : Labels.Ko("Map Node Travel", "지도 이동 지연"),
            50, 10000, 30000, 100,
            () => _cfg.AutoplayDelayMapMs,
            v => _cfg.AutoplayDelayMapMs = v);

        AddTimerRow(body,
            zh ? "商店 / 事件 / 火堆 / 奖励延迟" : Labels.Ko("Shop / Event / Rest / Reward", "상점 / 이벤트 / 휴식 / 보상"),
            50, 10000, 30000, 100,
            () => _cfg.AutoplayDelayMacroMs,
            v => _cfg.AutoplayDelayMacroMs = v);

        AddTimerRow(body,
            zh ? "打开商店货架等待" : Labels.Ko("Shop Inventory Open Wait", "상점 진열대 열기 대기"),
            100, 5000, 15000, 50,
            () => _cfg.AutoplayDelayShopOpenMs,
            v => _cfg.AutoplayDelayShopOpenMs = v);

        AddTimerRow(body,
            zh ? "自动推进 / 拾金币延迟" : Labels.Ko("Auto-Proceed & Gold", "자동 진행 / 골드 줍기"),
            50, 5000, 15000, 50,
            () => _cfg.AutoplayDelayAutoProceedMs,
            v => _cfg.AutoplayDelayAutoProceedMs = v);

        // ---- Section 3: Flow, Scan & Safety Timers ----
        AddSectionHeader(body, zh ? "结算、扫描与保护时长" : Labels.Ko("Flow, Scan & Protection Timers", "진행·스캔·보호 타이머"));

        AddTimerRow(body,
            zh ? "结算界面停留时长" : Labels.Ko("Game Over Summary Pause", "결과 화면 머무는 시간"),
            500, 20000, 30000, 250,
            () => _cfg.AutoplayDelayGameOverMs,
            v => _cfg.AutoplayDelayGameOverMs = v);

        AddTimerRow(body,
            zh ? "主菜单自动开局等待" : Labels.Ko("Main Menu Auto-Start Wait", "메인 메뉴 자동 시작 대기"),
            500, 15000, 30000, 250,
            () => _cfg.AutoplayDelayMenuStartMs,
            v => _cfg.AutoplayDelayMenuStartMs = v);

        AddTimerRow(body,
            zh ? "决策画面扫描间隔" : Labels.Ko("Decision Scan Interval", "화면 스캔 간격"),
            30, 1000, 2000, 10,
            () => _cfg.ScanIntervalMs,
            v => _cfg.ScanIntervalMs = v);

        AddTimerRow(body,
            zh ? "防悬浮窗遮挡延迟 (0=关)" : Labels.Ko("Hover Tooltip Clear (0=Off)", "툴팁 자동 닫기 (0=끔)"),
            0, 5000, 10000, 100,
            () => _cfg.AutoplayHoverClearMs,
            v => _cfg.AutoplayHoverClearMs = v,
            zeroLabel: zh ? "关闭" : Labels.Ko("Off", "끔"));

        AddTimerRow(body,
            zh ? "防连点冷却时长" : Labels.Ko("Anti-Double-Click Guard", "중복 클릭 방지 시간"),
            500, 10000, 15000, 250,
            () => _cfg.AutoplayDoubleClickGuardMs,
            v => _cfg.AutoplayDoubleClickGuardMs = v);

        pageModel.AddChild(_modelSection);
        if (serverRowForModelTab != null)
        {
            AddSectionHeader(pageModel, L3("本地服务与模型文件", "Local Server & Model Files", "서버 · 모델 파일"));
            pageModel.AddChild(serverRowForModelTab);
        }
        SelectTab(0);

        // ---- Footer ----
        AddSeparator(root);
        HBoxContainer foot = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        foot.AddThemeConstantOverride("separation", (int)(8 * _scale));
        root.AddChild(foot);

        _statusLabel = MakeLabel(foot, DefaultStatusText(), 12, SoftText);
        _statusLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        Button resetBtn = MakeButton(foot, zh ? "恢复默认" : Labels.Ko("Reset Defaults", "기본값 복원"), 13, new Color(Hud.Bad, 0.14f), new Color(Hud.Bad, 0.55f), Hud.Cream);
        resetBtn.Pressed += ResetDefaults;

        Button closeBtn = MakeButton(foot, zh ? "关闭" : Labels.Ko("Close", "닫기"), 13, new Color(Hud.Gold, 0.18f), new Color(Hud.Gold, 0.80f), Hud.Gold);
        closeBtn.CustomMinimumSize = new Vector2(76 * _scale, 0);
        closeBtn.Pressed += Hide;

        _panel.GuiInput += OnGuiInput;
        RefreshFromConfig();
    }

    private static string DefaultStatusText() =>
        Labels.Chinese ? "拖动面板顶部可移动 · 所有修改实时生效并自动保存" : Labels.Ko("Drag panel to move · Changes apply live & auto-save", "창을 끌어서 이동 · 변경은 바로 적용·자동 저장");

    private void SaveCurrentAsCustomPreset()
    {
        string name = (_presetNameInput.Text ?? "").Trim();
        if (string.IsNullOrEmpty(name))
        {
            string prefix = L3("模板 ", "Preset ", "템플릿 ");
            int n = (_cfg.CustomSpeedPresets?.Count ?? 0) + 1;
            while (_cfg.CustomSpeedPresets != null && _cfg.CustomSpeedPresets.Exists(p => string.Equals(p.Name, prefix + n, StringComparison.OrdinalIgnoreCase)))
            {
                n++;
            }
            name = prefix + n;
        }
        bool existed = _cfg.CustomSpeedPresets != null && _cfg.CustomSpeedPresets.Exists(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        CustomSpeedPreset saved = _cfg.SaveOrUpdateCustomPreset(name);
        _presetNameInput.Text = saved.Name;
        _presetNameInput.ReleaseFocus();
        NotifyChanged(immediateSave: true);
        RebuildCustomPresetsUi(existed
            ? L3($"已覆盖「{saved.Name}」", $"Updated '{saved.Name}'", $"덮어썼습니다: {saved.Name}")
            : L3($"已保存「{saved.Name}」", $"Saved '{saved.Name}'", $"저장했습니다: {saved.Name}"));
    }

    private void RebuildCustomPresetsUi(string? message)
    {
        foreach (Node child in _customPresetsFlow.GetChildren())
        {
            _customPresetsFlow.RemoveChild(child);
            child.QueueFree();
        }
        List<CustomSpeedPreset> list = _cfg.CustomSpeedPresets ?? new List<CustomSpeedPreset>();
        _customPresetsFlow.Visible = list.Count > 0;
        _customPresetsStatus.Text = message
            ?? (list.Count == 0
                ? L3("暂无自定义模板：调好下方时长后输入名称保存", "No presets yet: tune the timers below, name them and save", "저장한 템플릿이 없습니다. 아래 시간을 맞춘 뒤 이름을 넣고 저장하세요")
                : L3("点击名称应用，✕ 删除", "Click a name to apply, ✕ to delete", "이름을 누르면 적용, ✕는 삭제"));
        foreach (CustomSpeedPreset preset in list)
        {
            HBoxContainer chip = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            chip.AddThemeConstantOverride("separation", Math.Max(1, (int)(2 * _scale)));
            _customPresetsFlow.AddChild(chip);
            Button applyBtn = MakeButton(chip, preset.Name, 12, new Color(Hud.Gold, 0.12f), new Color(Hud.Gold, 0.55f), Hud.Cream);
            applyBtn.TooltipText = L3(
                $"出牌 {preset.AutoplayDelayCombatCardMs}ms · 结束 {preset.AutoplayDelayCombatEndTurnMs}ms · 地图 {preset.AutoplayDelayMapMs}ms",
                $"Card {preset.AutoplayDelayCombatCardMs}ms · End turn {preset.AutoplayDelayCombatEndTurnMs}ms · Map {preset.AutoplayDelayMapMs}ms",
                $"카드 {preset.AutoplayDelayCombatCardMs}ms · 턴 종료 {preset.AutoplayDelayCombatEndTurnMs}ms · 지도 {preset.AutoplayDelayMapMs}ms");
            CustomSpeedPreset p = preset;
            applyBtn.Pressed += () =>
            {
                _cfg.ApplyCustomSpeedPreset(p);
                _presetNameInput.Text = p.Name;
                RefreshFromConfig();
                NotifyChanged(immediateSave: true);
                _customPresetsStatus.Text = L3($"已应用「{p.Name}」", $"Applied '{p.Name}'", $"적용했습니다: {p.Name}");
            };
            Button delBtn = MakeButton(chip, "✕", 11, new Color(Hud.Bad, 0.12f), new Color(Hud.Bad, 0.50f), Hud.Muted);
            delBtn.CustomMinimumSize = new Vector2(22 * _scale, 0);
            string delName = preset.Name;
            delBtn.Pressed += () =>
            {
                if (_cfg.DeleteCustomSpeedPreset(delName))
                {
                    NotifyChanged(immediateSave: true);
                    RebuildCustomPresetsUi(L3($"已删除「{delName}」", $"Deleted '{delName}'", $"지웠습니다: {delName}"));
                }
            };
        }
    }

    public void Toggle()
    {
        if (Visible) Hide();
        else Show();
    }

    public void Show()
    {
        RefreshFromConfig();
        RefreshModelsRequested?.Invoke();
        FitToViewport();
        _layer.Visible = true;
        BindEsc();
        _panel.GrabFocus();
    }

    public void SetModelState(
        IReadOnlyList<ModelOption> models,
        string selectionMode,
        string selectedModel,
        string activeModelFile,
        string activeModelChar,
        string runChar,
        bool switching,
        string? warningText,
        bool warningSevere,
        int activeModelVersion = 0,
        string? protocolTag = null)
    {
        bool zh = Labels.Chinese;
        bool isAuto = !string.Equals(selectionMode, "manual", StringComparison.OrdinalIgnoreCase);

        if (switching)
        {
            _modelInfoLabel.Text = zh ? "⏳ 正在切换并加载模型，请稍候…" : Labels.Ko("⏳ Switching & loading model…", "⏳ 모델 전환·불러오는 중…");
            _modelInfoLabel.AddThemeColorOverride("font_color", Hud.Mid);
        }
        else if (!string.IsNullOrEmpty(activeModelFile))
        {
            string charTag = string.IsNullOrEmpty(activeModelChar)
                ? (zh ? "未识别角色" : Labels.Ko("Unknown role", "알 수 없는 캐릭터"))
                : Labels.CharacterName(activeModelChar);
            string modeTag = isAuto ? (zh ? "自动匹配" : Labels.Ko("Auto", "자동")) : (zh ? "手动固定" : Labels.Ko("Manual", "수동"));
            _modelInfoLabel.Text = zh
                ? $"当前: {Labels.FormatModelVersion(activeModelFile, activeModelVersion, protocolTag)} [{charTag}] · {modeTag}"
                : Labels.Ko($"Active: {Labels.FormatModelVersion(activeModelFile, activeModelVersion, protocolTag)} [{charTag}] · {modeTag}", $"사용 중: {Labels.FormatModelVersion(activeModelFile, activeModelVersion, protocolTag)} [{charTag}] · {modeTag}");
            _modelInfoLabel.AddThemeColorOverride("font_color", isAuto ? Hud.Good : Hud.Gold);
        }
        else
        {
            _modelInfoLabel.Text = zh ? "当前: 未连接推理服务" : Labels.Ko("Active: server not connected", "사용 중: 서버 연결 안 됨");
            _modelInfoLabel.AddThemeColorOverride("font_color", SoftText);
        }

        bool hasWarn = !string.IsNullOrEmpty(warningText);
        _modelWarnLabel.Visible = hasWarn;
        if (hasWarn)
        {
            _modelWarnLabel.Text = warningText!;
            _modelWarnLabel.AddThemeColorOverride("font_color", warningSevere ? Hud.Bad : Hud.Mid);
        }

        System.Text.StringBuilder sig = new System.Text.StringBuilder(256);
        sig.Append(isAuto ? 'A' : 'M').Append('|').Append(selectedModel).Append('|').Append(activeModelFile).Append('|').Append(activeModelVersion).Append('|').Append(protocolTag ?? "").Append('|').Append(runChar).Append('|').Append(switching ? '1' : '0');
        for (int i = 0; i < models.Count; i++)
        {
            sig.Append('|').Append(models[i].Id).Append(':').Append(models[i].File).Append(':').Append(models[i].Character).Append(':').Append(models[i].Active ? '1' : '0').Append(models[i].Failed ? 'F' : 'O').Append(models[i].IsDread ? 'D' : 'S');
        }
        string sigStr = sig.ToString();
        if (sigStr == _modelUiSig)
        {
            return;
        }
        _modelUiSig = sigStr;

        int totalRows = 1 + models.Count;
        while (_modelBtns.Count < totalRows)
        {
            int idx = _modelBtns.Count;
            Button b = MakeButton(_modelListBox, "", 12, new Color(1f, 1f, 1f, 0.05f), new Color(Hud.GoldDim, 0.40f), Hud.Cream);
            b.CustomMinimumSize = new Vector2(128 * _scale, 176 * _scale);
            b.ClipContents = true;
            b.Pressed += () =>
            {
                if (_suppressCallbacks || idx < 0 || idx >= _modelTargets.Count) return;
                string target = _modelTargets[idx];
                _cfg.SelectedModel = target;
                NotifyChanged(immediateSave: true);
                SelectModelRequested?.Invoke(target);
            };
            // Card layout: picture, character name, model file, state - one per line.
            MarginContainer pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            pad.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            foreach (string side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            {
                pad.AddThemeConstantOverride(side, (int)(6 * _scale));
            }
            b.AddChild(pad);
            VBoxContainer col = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            col.AddThemeConstantOverride("separation", (int)(2 * _scale));
            pad.AddChild(col);
            ModelCard card = new ModelCard();
            card.Icon = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(0, 72 * _scale),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            col.AddChild(card.Icon);
            card.Glyph = MakeLabel(col, "", 34, Hud.Gold, bold: true);
            card.Glyph.HorizontalAlignment = HorizontalAlignment.Center;
            card.Glyph.VerticalAlignment = VerticalAlignment.Center;
            card.Glyph.CustomMinimumSize = new Vector2(0, 72 * _scale);
            card.Name = MakeLabel(col, "", 13, Hud.Cream, bold: true);
            card.Name.HorizontalAlignment = HorizontalAlignment.Center;
            card.Name.ClipText = true;
            card.File = MakeLabel(col, "", 10, SoftText);
            card.File.HorizontalAlignment = HorizontalAlignment.Center;
            card.File.AutowrapMode = TextServer.AutowrapMode.Arbitrary;
            card.File.MaxLinesVisible = 2;
            card.File.CustomMinimumSize = new Vector2(0, 30 * _scale);
            card.State = MakeLabel(col, "", 11, Hud.Good, bold: true);
            card.State.HorizontalAlignment = HorizontalAlignment.Center;
            _modelBtns.Add(b);
            _modelCards.Add(card);
        }
        _modelTargets.Clear();

        void Paint(int slot, Texture2D? icon, string glyph, string name, string file, string state, Color color, StyleBoxFlat style)
        {
            ModelCard c = _modelCards[slot];
            try
            {
                if (icon != null && !GodotObject.IsInstanceValid(icon))
                {
                    icon = null;
                }
                c.Icon.Texture = icon;
            }
            catch
            {
                icon = null;
                try { c.Icon.Texture = null; } catch { }
            }
            c.Icon.Visible = icon != null;
            c.Glyph.Text = glyph;
            c.Glyph.Visible = icon == null;
            c.Name.Text = name;
            c.File.Text = ShortModelName(file);
            c.State.Text = state;
            c.Name.AddThemeColorOverride("font_color", color);
            c.State.AddThemeColorOverride("font_color", color);
            Button btn = _modelBtns[slot];
            btn.TooltipText = file;
            btn.AddThemeStyleboxOverride("normal", style);
            btn.AddThemeStyleboxOverride("hover", _modelHoverStyle);
            btn.AddThemeStyleboxOverride("pressed", _modelHoverStyle);
        }

        // Card 0: Auto mode
        Button autoBtn = _modelBtns[0];
        autoBtn.Visible = true;
        autoBtn.Disabled = switching;
        _modelTargets.Add("auto");
        Paint(0, null, isAuto ? "★" : "☆",
            L3("自动", "Auto", "자동"),
            L3("按角色自动匹配", "Match the character", "캐릭터에 맞춰 선택"),
            isAuto ? L3("自动已开启", "Auto is on", "자동 켜짐") : "",
            isAuto ? Hud.Good : Hud.Cream,
            isAuto ? _modelAutoActiveStyle : _modelIdleStyle);

        // Cards 1..N: individual .pt checkpoints
        for (int i = 0; i < models.Count; i++)
        {
            ModelOption m = models[i];
            Button btn = _modelBtns[i + 1];
            btn.Visible = true;
            btn.Disabled = switching;
            _modelTargets.Add(m.Id);

            bool isPinnedHere = !isAuto && (string.Equals(selectedModel, m.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(selectedModel, m.File, StringComparison.OrdinalIgnoreCase));
            bool isMismatchActive = m.Active && !string.IsNullOrEmpty(runChar) && !string.IsNullOrEmpty(m.Character)
                && !string.Equals(runChar, m.Character, StringComparison.OrdinalIgnoreCase);

            string charName = string.IsNullOrEmpty(m.Character)
                ? L3("未识别", "Unknown", "알 수 없음")
                : Labels.CharacterName(m.Character);
            string state = m.Failed
                ? L3("加载失败", "Failed", "실패")
                : isPinnedHere
                    ? L3("● 已手动固定", "● Pinned", "● 고정")
                    : m.Active
                        ? L3("● 当前运行", "● Active", "● 사용 중")
                        : "";
            string displayName = string.Equals(m.Id, m.File, StringComparison.Ordinal) ? m.File : m.Id;
            bool mentionsDread = displayName.Contains("dread", StringComparison.OrdinalIgnoreCase) || displayName.Contains("恐惧") || displayName.Contains("공포");
            if (m.IsDread && !mentionsDread)
            {
                displayName += L3(" [恐惧]", " [Dread]", " [공포]");
            }
            Color color = m.Failed || isMismatchActive ? Hud.Bad : isPinnedHere ? Hud.Gold : m.Active ? Hud.Good : Hud.Cream;
            StyleBoxFlat style = m.Failed ? _modelFailedStyle
                : isMismatchActive ? _modelMismatchActiveStyle
                : isPinnedHere ? _modelManualActiveStyle
                : m.Active ? _modelAutoActiveStyle
                : _modelIdleStyle;
            Paint(i + 1, CharacterIcon(m.Character), "?", charName, displayName, state, color, style);
        }

        for (int i = totalRows; i < _modelBtns.Count; i++)
        {
            _modelBtns[i].Visible = false;
        }
        _modelEmptyLabel.Visible = models.Count == 0;
    }

    public void Hide() => Hide(fromEsc: false);

    private void Hide(bool fromEsc)
    {
        bool wasVisible = _layer.Visible;
        FlushSaveNow();
        _layer.Visible = false;
        _dragging = false;
        if (_panel.HasFocus())
        {
            _panel.ReleaseFocus();
        }
        UnbindEscPressed();
        if (fromEsc)
        {
            // Keep one-shot released handler and blocking screen bound until Esc key-up
            // so releasing Esc never opens STS2's Pause Menu. _layer is a CanvasLayer (not CanvasItem),
            // so NHotkeyManager.CanFire(_layer, _layer) still returns true while _layer.Visible == false.
            double now = _lastTickMs > 0 ? _lastTickMs : Time.GetTicksMsec();
            _escReleaseMinCleanupMs = now + 250;
            _escReleaseCleanupAtMs = now + 1500;
        }
        else
        {
            UnbindEscAll();
        }
        if (wasVisible)
        {
            Closed?.Invoke();
        }
    }

    private void BindEsc()
    {
        NHotkeyManager? hm = NHotkeyManager.Instance;
        if (hm == null)
        {
            return;
        }
        _escReleaseMinCleanupMs = 0;
        _escReleaseCleanupAtMs = 0;
        // Re-add _layer at the top of _blockingScreens so SettingsPanel beats any modal/capstone underneath.
        hm.RemoveBlockingScreen(_layer);
        hm.AddBlockingScreen(_layer);
        _escBlocking = true;
        if (_escPressedBound)
        {
            hm.RemoveHotkeyPressedBinding(MegaInput.pauseAndBack, _layer, _onEscPressed);
        }
        hm.PushHotkeyPressedBinding(MegaInput.pauseAndBack, _layer, _onEscPressed);
        _escPressedBound = true;
        if (_escReleasedBound)
        {
            hm.RemoveHotkeyReleasedBinding(MegaInput.pauseAndBack, _layer, _onEscReleased);
        }
        hm.PushHotkeyReleasedBinding(MegaInput.pauseAndBack, _layer, _onEscReleased);
        _escReleasedBound = true;
    }

    private void UnbindEscPressed()
    {
        if (!_escPressedBound)
        {
            return;
        }
        _escPressedBound = false;
        NHotkeyManager.Instance?.RemoveHotkeyPressedBinding(MegaInput.pauseAndBack, _layer, _onEscPressed);
    }

    private void UnbindEscAll()
    {
        _escReleaseMinCleanupMs = 0;
        _escReleaseCleanupAtMs = 0;
        UnbindEscPressed();
        if (_escReleasedBound)
        {
            _escReleasedBound = false;
            NHotkeyManager.Instance?.RemoveHotkeyReleasedBinding(MegaInput.pauseAndBack, _layer, _onEscReleased);
        }
        if (_escBlocking)
        {
            _escBlocking = false;
            NHotkeyManager.Instance?.RemoveBlockingScreen(_layer);
        }
    }

    public void RefreshFromConfig()
    {
        _suppressCallbacks = true;
        try
        {
            foreach (Action refresh in _refreshers)
            {
                refresh();
            }
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }

    public void Tick(double nowMs)
    {
        _lastTickMs = nowMs;
        if (Visible)
        {
            RefreshAdviceState();
        }
        if (_captureIndex >= 0)
        {
            if (!Visible)
            {
                _captureIndex = -1;
                RefreshKeyButtons();
            }
            else
            {
                if (Input.IsKeyPressed(Key.Backspace))
                {
                    ClearCapturedKey();
                }
                else foreach (Key k in CaptureCandidates)
                {
                    if (InputKeys.IsDown(k))
                    {
                        ApplyCapturedKey(k);
                        break;
                    }
                }
            }
        }
        if (_capturedKey != Key.None && !InputKeys.IsDown(_capturedKey))
        {
            _capturedKey = Key.None;
        }
        if ((_escReleasedBound || _escBlocking) && !Visible && _escReleaseCleanupAtMs > 0
            && (nowMs >= _escReleaseCleanupAtMs || (nowMs >= _escReleaseMinCleanupMs && !Input.IsKeyPressed(Key.Escape))))
        {
            UnbindEscAll();
        }
        if (_saveDirty && nowMs >= _saveDueMs)
        {
            FlushSaveNow();
        }
        if (_savedToastUntilMs > 0 && nowMs >= _savedToastUntilMs)
        {
            _savedToastUntilMs = 0;
            _statusLabel.Text = DefaultStatusText();
            _statusLabel.AddThemeColorOverride("font_color", SoftText);
        }
    }

    private void FitToViewport()
    {
        Vector2 vp = _panel.GetViewportRect().Size;
        if (vp.X <= 0 || vp.Y <= 0)
        {
            vp = new Vector2(1920, 1080);
        }
        float panelW = Math.Clamp(640f * _scale, 460f, Math.Max(460f, vp.X - 32f));
        float scrollH = Math.Clamp(vp.Y * 0.80f - 170f * _scale, 240f, 650f * _scale);
        _panel.CustomMinimumSize = new Vector2(panelW, 0);
        _scroll.CustomMinimumSize = new Vector2(panelW - 32f * _scale, scrollH);
        _panel.ResetSize();

        Vector2 size = _panel.Size;
        if (size.X < panelW) size.X = panelW;
        if (!_positionedOnce && _initialPosition is Vector2 initPos)
        {
            _positionedOnce = true;
            _panel.Position = new Vector2(
                Math.Clamp(initPos.X, 0, Math.Max(0, vp.X - size.X)),
                Math.Clamp(initPos.Y, 0, Math.Max(0, vp.Y - 60)));
        }
        else if (!_positionedOnce)
        {
            _positionedOnce = true;
            _panel.Position = new Vector2(
                Math.Max(16f, (vp.X - size.X) * 0.5f),
                Math.Max(16f, (vp.Y - size.Y) * 0.5f));
        }
        else
        {
            Vector2 p = _panel.Position;
            p.X = Math.Clamp(p.X, 0, Math.Max(0, vp.X - size.X));
            p.Y = Math.Clamp(p.Y, 0, Math.Max(0, vp.Y - 60));
            _panel.Position = p;
        }
    }

    private void AddPresetButton(
        Control parent,
        string label,
        int combat,
        int endTurn,
        int cardSel,
        int map,
        int macro,
        int shopOpen,
        int autoProc,
        int gameOver,
        int menuStart)
    {
        Button b = MakeButton(parent, label, 12, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.60f), Hud.Cream);
        b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        b.Pressed += () =>
        {
            _cfg.AutoplayDelayCombatCardMs = combat;
            _cfg.AutoplayDelayCombatEndTurnMs = endTurn;
            _cfg.AutoplayDelayCardSelectMs = cardSel;
            _cfg.AutoplayDelayMapMs = map;
            _cfg.AutoplayDelayMacroMs = macro;
            _cfg.AutoplayDelayShopOpenMs = shopOpen;
            _cfg.AutoplayDelayAutoProceedMs = autoProc;
            _cfg.AutoplayDelayGameOverMs = gameOver;
            _cfg.AutoplayDelayMenuStartMs = menuStart;
            _cfg.ClampTimings();
            RefreshFromConfig();
            NotifyChanged(immediateSave: true);
        };
    }

    /// <summary>Large radio-style preset button (visually a level above the toggle pills).</summary>
    private void AddPresetButton(Control parent, Func<string> label, Func<bool> isActive, Action apply)
    {
        Button b = MakeButton(parent, label(), 14, new Color(1f, 1f, 1f, 0.06f), new Color(Hud.Gold, 0.45f), Hud.Cream);
        b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        b.CustomMinimumSize = new Vector2(0, 62 * _scale);
        if (Hud.BoldFont != null)
        {
            b.AddThemeFontOverride("font", Hud.BoldFont);
        }
        StyleBoxFlat onStyle = MakeStyle(new Color(0.83f, 0.66f, 0.30f, 1f), new Color(1f, 0.90f, 0.62f), 8, 10, 6);
        onStyle.SetBorderWidthAll(Math.Max(2, (int)(2 * _scale)));
        StyleBoxFlat offStyle = MakeStyle(new Color(0.11f, 0.20f, 0.26f, 0.95f), new Color(Hud.GoldDim, 0.70f), 8, 10, 6);
        StyleBoxFlat offHover = MakeStyle(new Color(Hud.Gold, 0.14f), new Color(Hud.Gold, 0.85f), 8, 10, 6);
        void Sync()
        {
            bool on = isActive();
            b.Text = label();
            Color ink = new Color(0.13f, 0.09f, 0.03f);
            b.AddThemeColorOverride("font_color", on ? ink : Hud.Cream);
            b.AddThemeColorOverride("font_hover_color", on ? ink : Colors.White);
            b.AddThemeColorOverride("font_pressed_color", ink);
            b.AddThemeColorOverride("font_outline_color", on ? new Color(1f, 1f, 1f, 0f) : new Color(0f, 0f, 0f, 0.85f));
            b.AddThemeStyleboxOverride("normal", on ? onStyle : offStyle);
            b.AddThemeStyleboxOverride("hover", on ? onStyle : offHover);
            b.AddThemeStyleboxOverride("pressed", onStyle);
        }
        b.Pressed += () =>
        {
            if (_suppressCallbacks) return;
            apply();
            Sync();
        };
        _refreshers.Add(Sync);
    }

    private void AddTogglePill(Control parent, string label, Func<bool> getter, Action<bool> setter) =>
        AddTogglePill(parent, () => label, getter, setter);

    private void AddTogglePill(Control parent, Func<string> label, Func<bool> getter, Action<bool> setter)
    {
        Button b = MakeButton(parent, label(), 12, new Color(1f, 1f, 1f, 0.06f), new Color(Hud.Gold, 0.35f), Hud.Cream);
        b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        b.CustomMinimumSize = new Vector2(0, 34 * _scale);

        StyleBoxFlat onNormal = MakeStyle(new Color(0.16f, 0.42f, 0.24f, 0.95f), Hud.Good, 6, 8, 5);
        StyleBoxFlat onHover = MakeStyle(new Color(0.20f, 0.50f, 0.29f, 1f), Hud.Good, 6, 8, 5);
        StyleBoxFlat offNormal = MakeStyle(new Color(0f, 0f, 0f, 0.22f), new Color(Neutral, 0.45f), 6, 8, 5);
        StyleBoxFlat offHover = MakeStyle(new Color(1f, 1f, 1f, 0.10f), new Color(Neutral, 0.90f), 6, 8, 5);
        onNormal.SetBorderWidthAll(Math.Max(1, (int)(2 * _scale)));
        onHover.SetBorderWidthAll(Math.Max(1, (int)(2 * _scale)));

        void Sync()
        {
            bool on = getter();
            b.Text = label();
            b.AddThemeColorOverride("font_color", on ? Colors.White : SoftText);
            b.AddThemeColorOverride("font_hover_color", Colors.White);
            b.AddThemeStyleboxOverride("normal", on ? onNormal : offNormal);
            b.AddThemeStyleboxOverride("hover", on ? onHover : offHover);
            b.AddThemeStyleboxOverride("pressed", on ? onHover : offHover);
        }

        b.Pressed += () =>
        {
            if (_suppressCallbacks) return;
            setter(!getter());
            Sync();
        };
        _refreshers.Add(Sync);
    }

    private void AddCycleSelector(
        Control parent,
        string label,
        int count,
        Func<int> getIndex,
        Action<int> setIndex,
        Func<int, string> formatIndex)
    {
        HBoxContainer wrap = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        wrap.AddThemeConstantOverride("separation", (int)(4 * _scale));
        parent.AddChild(wrap);

        Label title = MakeLabel(wrap, label, 12, SoftText);
        title.CustomMinimumSize = new Vector2(68 * _scale, 0);

        Button prev = MakeButton(wrap, "◀", 11, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.55f), Hud.Cream);
        prev.CustomMinimumSize = new Vector2(24 * _scale, 24 * _scale);

        Button valBtn = MakeButton(wrap, "", 12, new Color(0f, 0f, 0f, 0.30f), new Color(Neutral, 0.60f), Hud.Cream);
        valBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        Button next = MakeButton(wrap, "▶", 11, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.55f), Hud.Cream);
        next.CustomMinimumSize = new Vector2(24 * _scale, 24 * _scale);

        void Sync()
        {
            int idx = ((getIndex() % count) + count) % count;
            valBtn.Text = formatIndex(idx);
            valBtn.AddThemeColorOverride("font_color", Hud.Cream);
        }

        void Step(int delta)
        {
            if (_suppressCallbacks) return;
            int idx = (((getIndex() + delta) % count) + count) % count;
            setIndex(idx);
            Sync();
        }

        prev.Pressed += () => Step(-1);
        next.Pressed += () => Step(1);
        valBtn.Pressed += () => Step(1);
        _refreshers.Add(Sync);
    }

    private void AddTimerRow(
        Control parent,
        string label,
        int minMs,
        int sliderMaxMs,
        int hardMaxMs,
        int stepMs,
        Func<int> getter,
        Action<int> setter,
        string? zeroLabel = null,
        string? unit = null)
    {
        HBoxContainer row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", (int)(6 * _scale));
        parent.AddChild(row);

        Label name = MakeLabel(row, label, 13, Hud.Cream);
        name.CustomMinimumSize = new Vector2(215 * _scale, 0);
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        Button minus = MakeButton(row, "−", 13, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.55f), Hud.Cream);
        minus.CustomMinimumSize = new Vector2(26 * _scale, 24 * _scale);

        HSlider slider = new HSlider
        {
            MinValue = minMs,
            MaxValue = sliderMaxMs,
            Step = stepMs,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        StyleBoxFlat track = new StyleBoxFlat { BgColor = new Color(1f, 1f, 1f, 0.14f) };
        track.SetCornerRadiusAll(Math.Max(2, (int)(3 * _scale)));
        track.ContentMarginTop = 3 * _scale;
        track.ContentMarginBottom = 3 * _scale;
        StyleBoxFlat fill = new StyleBoxFlat { BgColor = new Color(Neutral, 0.90f) };
        fill.SetCornerRadiusAll(Math.Max(2, (int)(3 * _scale)));
        fill.ContentMarginTop = 3 * _scale;
        fill.ContentMarginBottom = 3 * _scale;
        slider.AddThemeStyleboxOverride("slider", track);
        slider.AddThemeStyleboxOverride("grabber_area", fill);
        slider.AddThemeStyleboxOverride("grabber_area_highlight", fill);
        row.AddChild(slider);

        Button plus = MakeButton(row, "+", 13, new Color(1f, 1f, 1f, 0.06f), new Color(Neutral, 0.55f), Hud.Cream);
        plus.CustomMinimumSize = new Vector2(26 * _scale, 24 * _scale);

        Label valLbl = MakeLabel(row, "", 13, Hud.Cream);
        valLbl.CustomMinimumSize = new Vector2(106 * _scale, 0);
        valLbl.HorizontalAlignment = HorizontalAlignment.Right;

        void UpdateVisual(int v)
        {
            if (v > slider.MaxValue)
            {
                slider.MaxValue = Math.Min(hardMaxMs, v);
            }
            slider.Value = v;
            valLbl.Text = unit != null ? v + unit : FormatMs(v, zeroLabel);
            valLbl.AddThemeColorOverride("font_color", v == 0 && zeroLabel != null ? SoftText : Hud.Cream);
        }

        void Apply(int next, bool immediateSave)
        {
            int clamped = Math.Clamp(next, minMs, hardMaxMs);
            setter(clamped);
            _suppressCallbacks = true;
            try
            {
                UpdateVisual(clamped);
            }
            finally
            {
                _suppressCallbacks = false;
            }
            NotifyChanged(immediateSave);
        }

        slider.ValueChanged += (double raw) =>
        {
            if (_suppressCallbacks) return;
            Apply((int)Math.Round(raw), immediateSave: false);
        };
        slider.DragEnded += (bool changed) =>
        {
            if (changed)
            {
                FlushSaveNow();
            }
        };
        minus.Pressed += () => Apply(getter() - stepMs, immediateSave: true);
        plus.Pressed += () => Apply(getter() + stepMs, immediateSave: true);

        _refreshers.Add(() =>
        {
            int v = Math.Clamp(getter(), minMs, hardMaxMs);
            slider.MaxValue = Math.Max(sliderMaxMs, v);
            UpdateVisual(v);
        });
    }

    private static string FormatMs(int ms, string? zeroLabel)
    {
        if (ms == 0 && zeroLabel != null)
        {
            return zeroLabel;
        }
        if (ms >= 1000)
        {
            double sec = ms / 1000.0;
            return $"{ms} ms ({sec:0.##}s)";
        }
        return $"{ms} ms";
    }

    private void ResetDefaults()
    {
        _cfg.ResetSettingsToDefaults();
        RefreshFromConfig();
        NotifyChanged(immediateSave: true);
        SelectModelRequested?.Invoke(_cfg.SelectedModel);
        _statusLabel.Text = Labels.Chinese ? "✓ 已恢复默认设置并保存" : Labels.Ko("✓ Defaults restored & saved", "✓ 기본값 복원·저장됨");
        _statusLabel.AddThemeColorOverride("font_color", Hud.Good);
        _savedToastUntilMs = _lastTickMs + 2400;
    }

    /// <summary>Tells the player whether a top pick is graded right now (it is only while the advice is hidden).</summary>
    private void RefreshAdviceState()
    {
        if (_adviceStateLabel == null || !GodotObject.IsInstanceValid(_adviceStateLabel))
        {
            return;
        }
        bool shown = AdviceOnScreen?.Invoke() ?? true;
        if (_adviceShownLast == shown)
        {
            return;
        }
        _adviceShownLast = shown;
        _adviceStateLabel.Text = shown
            ? L3("AI 推荐显示中：选了首选不显示评语。", "AI advice on screen: its top pick is not graded.", "AI 추천 표시 중: 1순위를 고르면 평가가 뜨지 않습니다.")
            : L3("AI 推荐已隐藏：自己选中首选也会显示评语。", "AI advice hidden: finding its top pick yourself is graded too.", "AI 추천 숨김: 스스로 1순위를 찾아도 평가가 뜹니다.");
        _adviceStateLabel.AddThemeColorOverride("font_color", shown ? Hud.Gold : Hud.Good);
        _verdictPreview?.Invoke();
    }

    private void NotifyChanged(bool immediateSave)
    {
        Changed?.Invoke();
        if (immediateSave)
        {
            _saveDirty = true;
            FlushSaveNow();
        }
        else
        {
            _saveDirty = true;
            _saveDueMs = _lastTickMs + 250;
        }
    }

    private void FlushSaveNow()
    {
        if (!_saveDirty)
        {
            return;
        }
        _saveDirty = false;
        try
        {
            _cfg.ClampTimings();
            _cfg.Save(_configPath);
            _statusLabel.Text = Labels.Chinese ? "✓ 设置已实时生效并保存" : Labels.Ko("✓ Settings applied & saved", "✓ 설정 적용·저장됨");
            _statusLabel.AddThemeColorOverride("font_color", Hud.Good);
            _savedToastUntilMs = _lastTickMs + 2000;
        }
        catch (Exception e)
        {
            Log.Warn("settings save failed: " + e.Message);
            _statusLabel.Text = (Labels.Chinese ? "保存失败: " : Labels.Ko("Save failed: ", "저장 실패: ")) + e.Message;
            _statusLabel.AddThemeColorOverride("font_color", Hud.Bad);
        }
    }

    private void AddSectionHeader(Control parent, string text)
    {
        Control gap = new Control { CustomMinimumSize = new Vector2(0, 10 * _scale), MouseFilter = Control.MouseFilterEnum.Ignore };
        parent.AddChild(gap);
        PanelContainer bar = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        StyleBoxFlat sb = new StyleBoxFlat { BgColor = new Color(0.12f, 0.22f, 0.28f, 0.95f), BorderColor = Hud.Gold };
        sb.BorderWidthLeft = Math.Max(3, (int)(4 * _scale));
        sb.ContentMarginLeft = 10 * _scale;
        sb.ContentMarginRight = 8 * _scale;
        sb.ContentMarginTop = 8 * _scale;
        sb.ContentMarginBottom = 8 * _scale;
        bar.AddThemeStyleboxOverride("panel", sb);
        parent.AddChild(bar);
        MakeLabel(bar, text, 15, Hud.Cream, bold: true);
    }

    private void AddSeparator(Control parent)
    {
        HSeparator sep = new HSeparator { MouseFilter = Control.MouseFilterEnum.Ignore };
        sep.AddThemeStyleboxOverride("separator", new StyleBoxLine { Color = new Color(Hud.Gold, 0.35f), Thickness = Math.Max(1, (int)_scale) });
        parent.AddChild(sep);
    }

    private Label MakeLabel(Control parent, string text, int size, Color color, bool bold = false)
    {
        Label l = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Center };
        Font? font = bold ? Hud.BoldFont ?? Hud.BodyFont : Hud.BodyFont;
        if (font != null)
        {
            l.AddThemeFontOverride("font", font);
        }
        l.AddThemeFontSizeOverride("font_size", Math.Max(10, (int)(Math.Max(size, 13) * _scale)));
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.85f));
        l.AddThemeConstantOverride("outline_size", Math.Max(1, (int)(2 * _scale)));
        parent.AddChild(l);
        return l;
    }

    private StyleBoxFlat MakeStyle(Color bg, Color border, int radius, float padH, float padV)
    {
        StyleBoxFlat sb = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        sb.SetBorderWidthAll(Math.Max(1, (int)(1 * _scale)));
        sb.SetCornerRadiusAll(Math.Max(2, (int)(radius * _scale)));
        sb.ContentMarginLeft = padH * _scale;
        sb.ContentMarginRight = padH * _scale;
        sb.ContentMarginTop = (padV + 4) * _scale;
        sb.ContentMarginBottom = (padV + 4) * _scale;
        return sb;
    }

    private Button MakeButton(Control parent, string text, int size, Color bg, Color border, Color textColor)
    {
        Button b = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        if (Hud.BodyFont != null)
        {
            b.AddThemeFontOverride("font", Hud.BodyFont);
        }
        b.AddThemeFontSizeOverride("font_size", Math.Max(10, (int)(Math.Max(size, 13) * _scale)));
        b.AddThemeColorOverride("font_color", textColor);
        b.AddThemeColorOverride("font_hover_color", Hud.Cream);
        b.AddThemeColorOverride("font_pressed_color", Hud.Gold);
        b.AddThemeStyleboxOverride("normal", MakeStyle(bg, border, 5, 7, 3));
        b.AddThemeStyleboxOverride("hover", MakeStyle(new Color(border, 0.28f), new Color(border, 0.95f), 5, 7, 3));
        b.AddThemeStyleboxOverride("pressed", MakeStyle(new Color(border, 0.40f), border, 5, 7, 3));
        parent.AddChild(b);
        return b;
    }

    private void OnGuiInput(InputEvent e)
    {
        if (e is InputEventKey key && key.Keycode == Key.Escape)
        {
            if (Visible && key.Pressed && !key.Echo)
            {
                Hide(fromEsc: true);
            }
            _panel.AcceptEvent();
            _panel.GetViewport()?.SetInputAsHandled();
            return;
        }
        if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _dragging = true;
                _dragOffset = mb.GlobalPosition - _panel.Position;
            }
            else if (_dragging)
            {
                _dragging = false;
            }
            _panel.AcceptEvent();
        }
        else if (e is InputEventMouseMotion mm && _dragging)
        {
            Vector2 vp = _panel.GetViewportRect().Size;
            Vector2 p = mm.GlobalPosition - _dragOffset;
            p.X = Math.Clamp(p.X, 0, Math.Max(0, vp.X - _panel.Size.X));
            p.Y = Math.Clamp(p.Y, 0, Math.Max(0, vp.Y - 60));
            _panel.Position = p;
            _panel.AcceptEvent();
        }
    }
}
