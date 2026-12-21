using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpireAdvisor;

/// <summary>
/// A user-saved timing &amp; scan speed template persisted inside <see cref="Config.CustomSpeedPresets"/>.
/// </summary>
public sealed class CustomSpeedPreset
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("scan_interval_ms")] public int ScanIntervalMs { get; set; } = 100;
    [JsonPropertyName("autoplay_delay_combat_card_ms")] public int AutoplayDelayCombatCardMs { get; set; } = 650;
    [JsonPropertyName("autoplay_delay_combat_end_turn_ms")] public int AutoplayDelayCombatEndTurnMs { get; set; } = 800;
    [JsonPropertyName("autoplay_delay_map_ms")] public int AutoplayDelayMapMs { get; set; } = 1500;
    [JsonPropertyName("autoplay_delay_macro_ms")] public int AutoplayDelayMacroMs { get; set; } = 1500;
    [JsonPropertyName("autoplay_delay_card_select_ms")] public int AutoplayDelayCardSelectMs { get; set; } = 900;
    [JsonPropertyName("autoplay_delay_shop_open_ms")] public int AutoplayDelayShopOpenMs { get; set; } = 800;
    [JsonPropertyName("autoplay_delay_auto_proceed_ms")] public int AutoplayDelayAutoProceedMs { get; set; } = 500;
    [JsonPropertyName("autoplay_delay_game_over_ms")] public int AutoplayDelayGameOverMs { get; set; } = 4000;
    [JsonPropertyName("autoplay_delay_menu_start_ms")] public int AutoplayDelayMenuStartMs { get; set; } = 2500;
    [JsonPropertyName("autoplay_hover_clear_ms")] public int AutoplayHoverClearMs { get; set; } = 1000;
    [JsonPropertyName("autoplay_double_click_guard_ms")] public int AutoplayDoubleClickGuardMs { get; set; } = 3500;

    public void Clamp()
    {
        Name = (Name ?? "").Trim();
        if (Name.Length > 24)
        {
            Name = Name.Substring(0, 24).Trim();
        }
        ScanIntervalMs = Math.Clamp(ScanIntervalMs, 30, 2000);
        AutoplayDelayCombatCardMs = Math.Clamp(AutoplayDelayCombatCardMs, 50, 15000);
        AutoplayDelayCombatEndTurnMs = Math.Clamp(AutoplayDelayCombatEndTurnMs, 50, 15000);
        AutoplayDelayMapMs = Math.Clamp(AutoplayDelayMapMs, 50, 30000);
        AutoplayDelayMacroMs = Math.Clamp(AutoplayDelayMacroMs, 50, 30000);
        AutoplayDelayCardSelectMs = Math.Clamp(AutoplayDelayCardSelectMs, 50, 15000);
        AutoplayDelayShopOpenMs = Math.Clamp(AutoplayDelayShopOpenMs, 600, 15000);
        AutoplayDelayAutoProceedMs = Math.Clamp(AutoplayDelayAutoProceedMs, 50, 15000);
        AutoplayDelayGameOverMs = Math.Clamp(AutoplayDelayGameOverMs, 500, 30000);
        AutoplayDelayMenuStartMs = Math.Clamp(AutoplayDelayMenuStartMs, 500, 30000);
        AutoplayHoverClearMs = Math.Clamp(AutoplayHoverClearMs, 0, 10000);
        AutoplayDoubleClickGuardMs = Math.Clamp(AutoplayDoubleClickGuardMs, 500, 15000);
    }
}

/// <summary>
/// User configuration (SpireAdvisor.config.json), auto-generated with safe defaults on first launch.
/// Stored next to SpireAdvisor.dll for local installs, or in %LOCALAPPDATA%\SpireAdvisor (~/Library/Application Support/SpireAdvisor
/// on macOS) when loaded from Steam Workshop so Workshop updates never overwrite user settings.
/// </summary>
public sealed class Config
{
    [JsonPropertyName("server_host")] public string ServerHost { get; set; } = "127.0.0.1";
    [JsonPropertyName("server_port")] public int ServerPort { get; set; } = 47800;
    [JsonPropertyName("auto_manage_server")] public bool AutoManageServer { get; set; } = true;
    [JsonPropertyName("models_dir")] public string ModelsDir { get; set; } = "";
    [JsonPropertyName("selected_model")] public string SelectedModel { get; set; } = "auto";
    [JsonPropertyName("server_device")] public string ServerDevice { get; set; } = "auto";
    [JsonPropertyName("server_python")] public string ServerPython { get; set; } = "";
    [JsonPropertyName("language")] public string Language { get; set; } = "auto";
    [JsonPropertyName("scan_interval_ms")] public int ScanIntervalMs { get; set; } = 100;
    [JsonPropertyName("top_n")] public int TopN { get; set; } = 8;
    [JsonPropertyName("top_p")] public float TopP { get; set; } = 1.0f;
    [JsonPropertyName("show_combat_extra_rows")] public bool ShowCombatExtraRows { get; set; } = true;

    // ---- Hotkeys (Godot Key enum names) ----
    [JsonPropertyName("highlight_key")] public string HighlightKey { get; set; } = "F6 / Shift";
    [JsonPropertyName("detail_key")] public string DetailKey { get; set; } = "F7";
    [JsonPropertyName("toggle_key")] public string ToggleKey { get; set; } = "F8";
    [JsonPropertyName("assist_key")] public string AssistKey { get; set; } = "F9 / Ctrl";
    [JsonPropertyName("autoplay_key")] public string AutoplayKey { get; set; } = "F10";
    // Scoped auto-play: AI plays only combats (F4) / AI plays everything except combats (F5).
    [JsonPropertyName("autoplay_combat_only_key")] public string AutoplayCombatOnlyKey { get; set; } = "Q";
    [JsonPropertyName("autoplay_non_combat_key")] public string AutoplayNonCombatKey { get; set; } = "";
    // Custom-scope auto-play (F3): AI plays only the categories ticked below.
    [JsonPropertyName("autoplay_custom_key")] public string AutoplayCustomKey { get; set; } = "";
    // Optional hotkeys, unbound until the player assigns them in Settings.
    [JsonPropertyName("autoplay_off_key")] public string AutoplayOffKey { get; set; } = "";
    [JsonPropertyName("feedback_key")] public string FeedbackKey { get; set; } = "Tab";
    [JsonPropertyName("swing_toggle_key")] public string SwingToggleKey { get; set; } = "";
    [JsonPropertyName("swing_differ_key")] public string SwingDifferKey { get; set; } = "";
    [JsonPropertyName("choice_log_key")] public string ChoiceLogKey { get; set; } = "";
    [JsonPropertyName("feedback_prev_key")] public string FeedbackPrevKey { get; set; } = "";
    [JsonPropertyName("feedback_next_key")] public string FeedbackNextKey { get; set; } = "";
    [JsonPropertyName("auto_scope_combat_normal")] public bool AutoCombatNormal { get; set; } = true;
    [JsonPropertyName("auto_scope_combat_elite")] public bool AutoCombatElite { get; set; } = false;
    [JsonPropertyName("auto_scope_combat_boss")] public bool AutoCombatBoss { get; set; } = false;
    [JsonPropertyName("auto_scope_map")] public bool AutoMap { get; set; } = true;
    [JsonPropertyName("auto_scope_card_reward")] public bool AutoCardReward { get; set; } = true;
    [JsonPropertyName("auto_scope_rewards")] public bool AutoRewards { get; set; } = true;
    [JsonPropertyName("auto_scope_shop")] public bool AutoShop { get; set; } = true;
    [JsonPropertyName("auto_scope_event")] public bool AutoEvent { get; set; } = true;
    [JsonPropertyName("auto_scope_rest")] public bool AutoRest { get; set; } = true;

    // ---- Win-rate swing popup & manual-choice record ----
    [JsonPropertyName("winrate_popup_enabled")] public bool WinratePopupEnabled { get; set; } = true;
    [JsonPropertyName("winrate_popup_threshold_pp")] public double WinratePopupMinPp { get; set; } = 0.5;
    // Where the swing number may appear (it never appears anywhere else).
    [JsonPropertyName("winrate_popup_in_combat")] public bool WinratePopupCombat { get; set; } = true;
    [JsonPropertyName("winrate_popup_in_card_select")] public bool WinratePopupCard { get; set; } = true;
    [JsonPropertyName("winrate_popup_in_map")] public bool WinratePopupMap { get; set; } = true;
    [JsonPropertyName("winrate_popup_for_relic")] public bool WinratePopupRelic { get; set; } = false;
    [JsonPropertyName("winrate_popup_for_ancient")] public bool WinratePopupAncient { get; set; } = true;
    [JsonPropertyName("winrate_popup_in_other")] public bool WinratePopupOther { get; set; } = false;
    // the shop used to be part of "other": a config written before the split keeps what "other" said
    [JsonPropertyName("winrate_popup_in_shop")] public bool? WinratePopupShopSaved { get; set; }
    [JsonIgnore] public bool WinratePopupShop { get => WinratePopupShopSaved ?? WinratePopupOther; set => WinratePopupShopSaved = value; }
    // Verdict in front of the swing number. Style: 0 verdict and number, 1 number only, 2 verdict only.
    [JsonPropertyName("swing_verdict_style")] public int SwingVerdictStyle { get; set; } = 0;
    [JsonPropertyName("swing_verdict_luck_note")] public bool SwingVerdictLuckNote { get; set; } = true;
    // Which swings are shown: 0 small ones too (0.5%p), 1 clear ones (2%p), 2 big ones only (5%p); map choices use double.
    [JsonPropertyName("swing_show_level")] public int SwingShowLevel { get; set; } = 1;
    // Hotkey layout version: 2 = Full Auto F3 / Auto Combat F4 / Manual Combat F5 / Custom unbound / Assist F2.
    [JsonPropertyName("key_layout")] public int KeyLayout { get; set; } = 0;
    // Which of the player's decisions are kept for the Feedback window.
    [JsonPropertyName("feedback_in_combat")] public bool FeedbackCombat { get; set; } = true;
    [JsonPropertyName("feedback_in_card_select")] public bool FeedbackCard { get; set; } = true;
    [JsonPropertyName("feedback_in_map")] public bool FeedbackMap { get; set; } = true;
    [JsonPropertyName("feedback_in_relic")] public bool FeedbackRelic { get; set; } = false;
    [JsonPropertyName("opacity_highlight")] public int OpacityHighlight { get; set; } = 100;
    [JsonPropertyName("opacity_map_highlight")] public int OpacityMapHighlight { get; set; } = 100;
    [JsonPropertyName("opacity_hud")] public int OpacityHud { get; set; } = 100;
    [JsonPropertyName("opacity_feedback")] public int OpacityFeedback { get; set; } = 100;
    [JsonPropertyName("feedback_in_ancient")] public bool FeedbackAncient { get; set; } = true;
    [JsonPropertyName("feedback_in_other")] public bool FeedbackOther { get; set; } = false;
    [JsonPropertyName("feedback_in_shop")] public bool? FeedbackShopSaved { get; set; }
    [JsonIgnore] public bool FeedbackShop { get => FeedbackShopSaved ?? FeedbackOther; set => FeedbackShopSaved = value; }
    // Show the swing number only after a decision where the player picked something other than the AI's top choice.
    [JsonPropertyName("winrate_popup_only_if_differ")] public bool WinratePopupOnlyWhenDiffer { get; set; } = true;
    [JsonPropertyName("map_only_recommended")] public bool MapOnlyRecommended { get; set; } = false;
    [JsonPropertyName("map_route_key")] public string MapRouteKey { get; set; } = "N";
    [JsonPropertyName("map_route_enabled")] public bool MapRouteEnabled { get; set; } = false;
    [JsonPropertyName("feedback_history_max")] public int FeedbackHistoryMax { get; set; } = 20;
    [JsonPropertyName("choice_log_enabled")] public bool ChoiceLogEnabled { get; set; } = true;
    [JsonPropertyName("settings_key")] public string SettingsKey { get; set; } = "F11";

    // ---- In-Game Highlight & Single-Step Assist ----
    [JsonPropertyName("highlight_enabled")] public bool HighlightEnabled { get; set; } = true;
    [JsonPropertyName("highlight_top_k")] public int HighlightTopK { get; set; } = 3;
    [JsonPropertyName("assist_click_enabled")] public bool AssistClickEnabled { get; set; } = false;

    // ---- Watchable Auto-Play (ALL OFF by default; press F10 in-game to toggle) ----
    [JsonPropertyName("autoplay_enabled")] public bool AutoplayEnabled { get; set; } = false;
    [JsonPropertyName("autoplay_lethal_guard")] public bool AutoplayLethalGuard { get; set; } = true;
    [JsonPropertyName("autoplay_auto_restart")] public bool AutoplayAutoRestart { get; set; } = false;
    [JsonPropertyName("autoplay_game_mode")] public string AutoplayGameMode { get; set; } = "AUTO";
    [JsonPropertyName("autoplay_character")] public string AutoplayCharacter { get; set; } = "AUTO";
    [JsonPropertyName("autoplay_ascension")] public int AutoplayAscension { get; set; } = -1;
    [JsonPropertyName("autoplay_delay_combat_card_ms")] public int AutoplayDelayCombatCardMs { get; set; } = 650;
    [JsonPropertyName("autoplay_delay_combat_end_turn_ms")] public int AutoplayDelayCombatEndTurnMs { get; set; } = 800;
    [JsonPropertyName("autoplay_delay_map_ms")] public int AutoplayDelayMapMs { get; set; } = 1500;
    [JsonPropertyName("autoplay_delay_macro_ms")] public int AutoplayDelayMacroMs { get; set; } = 1500;
    [JsonPropertyName("autoplay_delay_card_select_ms")] public int AutoplayDelayCardSelectMs { get; set; } = 900;
    [JsonPropertyName("autoplay_delay_shop_open_ms")] public int AutoplayDelayShopOpenMs { get; set; } = 800;
    [JsonPropertyName("autoplay_delay_auto_proceed_ms")] public int AutoplayDelayAutoProceedMs { get; set; } = 500;
    [JsonPropertyName("autoplay_delay_game_over_ms")] public int AutoplayDelayGameOverMs { get; set; } = 4000;
    [JsonPropertyName("autoplay_delay_menu_start_ms")] public int AutoplayDelayMenuStartMs { get; set; } = 2500;
    [JsonPropertyName("autoplay_hover_clear_ms")] public int AutoplayHoverClearMs { get; set; } = 1000;
    [JsonPropertyName("autoplay_double_click_guard_ms")] public int AutoplayDoubleClickGuardMs { get; set; } = 3500;
    [JsonPropertyName("custom_speed_presets")] public List<CustomSpeedPreset> CustomSpeedPresets { get; set; } = new List<CustomSpeedPreset>();

    // Keep full FPS & background audio only while Auto-Play is active (never mutates game save prefs).
    [JsonPropertyName("background_keep_alive")] public bool BackgroundKeepAlive { get; set; } = true;

    // ---- Diagnostics & HUD Appearance ----
    [JsonPropertyName("log_decisions")] public bool LogDecisions { get; set; } = false;
    [JsonPropertyName("dump_frames")] public bool DumpFrames { get; set; } = false;
    // 0 = basic (up to four option cards in a row), 1 = detailed (metrics + full list), 2 = compact (small cards, no art)
    [JsonPropertyName("hud_zoom")] public float HudZoom { get; set; } = 1.0f;
    [JsonPropertyName("hud_mode")] public int HudMode { get; set; } = 0;
    [JsonPropertyName("hud_scale")] public float HudScale { get; set; } = 1.0f;
    [JsonPropertyName("hud_x")] public float HudX { get; set; } = -1;
    [JsonPropertyName("hud_y")] public float HudY { get; set; } = 132;
    [JsonPropertyName("start_visible")] public bool StartVisible { get; set; } = true;
    [JsonPropertyName("start_detailed")] public bool StartDetailed { get; set; } = false;
    [JsonPropertyName("hud_collapsed")] public bool HudCollapsed { get; set; } = false;
    [JsonPropertyName("show_topbar_winrate")] public bool ShowTopbarWinrate { get; set; } = true;
    /// <summary>Set when the player chose "don't show again" on the save rescue notice (see Ui/SaveRescueNotice).</summary>
    [JsonPropertyName("save_rescue_notice_dismissed")] public bool SaveRescueNoticeDismissed { get; set; } = false;

    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

    public static string NormalizeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            return "auto";
        }
        string low = lang.Trim().ToLowerInvariant();
        if (low is "zh" or "zhs" or "zht" or "zh-cn" or "zh_cn" or "zh-tw" or "zh_tw" or "chinese")
        {
            return "zh";
        }
        if (low is "en" or "eng" or "en-us" or "en_us" or "en-gb" or "en_gb" or "english")
        {
            return "en";
        }
        if (low is "ko" or "kor" or "ko-kr" or "ko_kr" or "korean")
        {
            return "ko";
        }
        return "auto";
    }

    public static string NormalizeAutoplayGameMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "AUTO";
        }
        return mode.Trim().ToUpperInvariant() switch
        {
            "AUTO" => "AUTO",
            "STANDARD" => "STANDARD",
            "DREAD" => "DREAD",
            _ => "AUTO",
        };
    }

    public CustomSpeedPreset SaveOrUpdateCustomPreset(string name)
    {
        ClampTimings();
        string clean = (name ?? "").Trim();
        if (clean.Length > 24)
        {
            clean = clean.Substring(0, 24).Trim();
        }
        CustomSpeedPreset preset = new CustomSpeedPreset
        {
            Name = clean,
            ScanIntervalMs = ScanIntervalMs,
            AutoplayDelayCombatCardMs = AutoplayDelayCombatCardMs,
            AutoplayDelayCombatEndTurnMs = AutoplayDelayCombatEndTurnMs,
            AutoplayDelayMapMs = AutoplayDelayMapMs,
            AutoplayDelayMacroMs = AutoplayDelayMacroMs,
            AutoplayDelayCardSelectMs = AutoplayDelayCardSelectMs,
            AutoplayDelayShopOpenMs = AutoplayDelayShopOpenMs,
            AutoplayDelayAutoProceedMs = AutoplayDelayAutoProceedMs,
            AutoplayDelayGameOverMs = AutoplayDelayGameOverMs,
            AutoplayDelayMenuStartMs = AutoplayDelayMenuStartMs,
            AutoplayHoverClearMs = AutoplayHoverClearMs,
            AutoplayDoubleClickGuardMs = AutoplayDoubleClickGuardMs,
        };
        preset.Clamp();
        CustomSpeedPresets ??= new List<CustomSpeedPreset>();
        int idx = CustomSpeedPresets.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            CustomSpeedPresets[idx] = preset;
        }
        else
        {
            if (CustomSpeedPresets.Count >= 12)
            {
                CustomSpeedPresets.RemoveAt(0);
            }
            CustomSpeedPresets.Add(preset);
        }
        return preset;
    }

    public void ApplyCustomSpeedPreset(CustomSpeedPreset p)
    {
        if (p == null)
        {
            return;
        }
        p.Clamp();
        ScanIntervalMs = p.ScanIntervalMs;
        AutoplayDelayCombatCardMs = p.AutoplayDelayCombatCardMs;
        AutoplayDelayCombatEndTurnMs = p.AutoplayDelayCombatEndTurnMs;
        AutoplayDelayMapMs = p.AutoplayDelayMapMs;
        AutoplayDelayMacroMs = p.AutoplayDelayMacroMs;
        AutoplayDelayCardSelectMs = p.AutoplayDelayCardSelectMs;
        AutoplayDelayShopOpenMs = p.AutoplayDelayShopOpenMs;
        AutoplayDelayAutoProceedMs = p.AutoplayDelayAutoProceedMs;
        AutoplayDelayGameOverMs = p.AutoplayDelayGameOverMs;
        AutoplayDelayMenuStartMs = p.AutoplayDelayMenuStartMs;
        AutoplayHoverClearMs = p.AutoplayHoverClearMs;
        AutoplayDoubleClickGuardMs = p.AutoplayDoubleClickGuardMs;
        ClampTimings();
    }

    public bool DeleteCustomSpeedPreset(string name)
    {
        if (CustomSpeedPresets == null || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        int removed = CustomSpeedPresets.RemoveAll(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        return removed > 0;
    }

    public void ClampTimings()
    {
        ServerHost = string.IsNullOrWhiteSpace(ServerHost) ? "127.0.0.1" : ServerHost.Trim();
        ServerPort = ServerPort is >= 1 and <= 65535 ? ServerPort : 47800;
        SelectedModel = string.IsNullOrWhiteSpace(SelectedModel) ? "auto" : SelectedModel.Trim();
        Language = NormalizeLanguage(Language);
        HudScale = float.IsFinite(HudScale) ? Math.Clamp(HudScale, 0.65f, 1.8f) : 1.0f;
        TopN = Math.Clamp(TopN, 1, 16);
        WinratePopupMinPp = double.IsFinite(WinratePopupMinPp) ? Math.Clamp(WinratePopupMinPp, 0.1, 20.0) : 0.5;
        SwingVerdictStyle = Math.Clamp(SwingVerdictStyle, 0, 2);
        SwingShowLevel = Math.Clamp(SwingShowLevel, 0, 2);
        WinratePopupShopSaved ??= WinratePopupOther;
        FeedbackShopSaved ??= FeedbackOther;
        TopP = float.IsFinite(TopP) ? Math.Clamp(TopP, 0.50f, 1.0f) : 1.0f;
        if (TopP >= 0.999f)
        {
            TopP = 1.0f;
        }
        HighlightTopK = Math.Clamp(HighlightTopK, 0, 16);
        OpacityHighlight = Math.Clamp(OpacityHighlight, 10, 100);
        OpacityMapHighlight = Math.Clamp(OpacityMapHighlight, 10, 100);
        OpacityHud = Math.Clamp(OpacityHud, 10, 100);
        OpacityFeedback = Math.Clamp(OpacityFeedback, 10, 100);
        AutoplayGameMode = NormalizeAutoplayGameMode(AutoplayGameMode);
        AutoplayCharacter = string.IsNullOrWhiteSpace(AutoplayCharacter) ? "AUTO" : AutoplayCharacter.Trim().ToUpperInvariant();
        AutoplayAscension = Math.Clamp(AutoplayAscension, -1, 10);
        ScanIntervalMs = Math.Clamp(ScanIntervalMs, 30, 2000);
        AutoplayDelayCombatCardMs = Math.Clamp(AutoplayDelayCombatCardMs, 50, 15000);
        AutoplayDelayCombatEndTurnMs = Math.Clamp(AutoplayDelayCombatEndTurnMs, 50, 15000);
        AutoplayDelayMapMs = Math.Clamp(AutoplayDelayMapMs, 50, 30000);
        AutoplayDelayMacroMs = Math.Clamp(AutoplayDelayMacroMs, 50, 30000);
        AutoplayDelayCardSelectMs = Math.Clamp(AutoplayDelayCardSelectMs, 50, 15000);
        // NMerchantCard.DoRelicFlash runs a 0.4s tween after opening the shop; clamp >= 600ms to prevent NRE.
        AutoplayDelayShopOpenMs = Math.Clamp(AutoplayDelayShopOpenMs, 600, 15000);
        AutoplayDelayAutoProceedMs = Math.Clamp(AutoplayDelayAutoProceedMs, 50, 15000);
        AutoplayDelayGameOverMs = Math.Clamp(AutoplayDelayGameOverMs, 500, 30000);
        AutoplayDelayMenuStartMs = Math.Clamp(AutoplayDelayMenuStartMs, 500, 30000);
        AutoplayHoverClearMs = Math.Clamp(AutoplayHoverClearMs, 0, 10000);
        AutoplayDoubleClickGuardMs = Math.Clamp(AutoplayDoubleClickGuardMs, 500, 15000);
        CustomSpeedPresets ??= new List<CustomSpeedPreset>();
        List<CustomSpeedPreset> clean = new List<CustomSpeedPreset>(Math.Min(CustomSpeedPresets.Count, 12));
        for (int i = 0; i < CustomSpeedPresets.Count; i++)
        {
            CustomSpeedPreset? p = CustomSpeedPresets[i];
            if (p == null) continue;
            p.Clamp();
            if (string.IsNullOrEmpty(p.Name)) continue;
            int dup = clean.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (dup >= 0) clean[dup] = p;
            else if (clean.Count < 12) clean.Add(p);
        }
        CustomSpeedPresets = clean;
    }

    public void ResetSettingsToDefaults()
    {
        Config d = new Config();
        SelectedModel = d.SelectedModel;
        Language = d.Language;
        HudScale = d.HudScale;
        TopN = d.TopN;
        TopP = d.TopP;
        ShowCombatExtraRows = d.ShowCombatExtraRows;
        HudCollapsed = d.HudCollapsed;
        ScanIntervalMs = d.ScanIntervalMs;
        HighlightEnabled = d.HighlightEnabled;
        HighlightTopK = d.HighlightTopK;
        AssistClickEnabled = d.AssistClickEnabled;
        ShowTopbarWinrate = d.ShowTopbarWinrate;
        AutoplayAutoRestart = d.AutoplayAutoRestart;
        AutoplayLethalGuard = d.AutoplayLethalGuard;
        AutoplayGameMode = d.AutoplayGameMode;
        OpacityHighlight = d.OpacityHighlight;
        OpacityMapHighlight = d.OpacityMapHighlight;
        OpacityHud = d.OpacityHud;
        OpacityFeedback = d.OpacityFeedback;
        AutoplayCharacter = d.AutoplayCharacter;
        AutoplayAscension = d.AutoplayAscension;
        BackgroundKeepAlive = d.BackgroundKeepAlive;
        AutoplayDelayCombatCardMs = d.AutoplayDelayCombatCardMs;
        AutoplayDelayCombatEndTurnMs = d.AutoplayDelayCombatEndTurnMs;
        AutoplayDelayMapMs = d.AutoplayDelayMapMs;
        AutoplayDelayMacroMs = d.AutoplayDelayMacroMs;
        AutoplayDelayCardSelectMs = d.AutoplayDelayCardSelectMs;
        AutoplayDelayShopOpenMs = d.AutoplayDelayShopOpenMs;
        AutoplayDelayAutoProceedMs = d.AutoplayDelayAutoProceedMs;
        AutoplayDelayGameOverMs = d.AutoplayDelayGameOverMs;
        AutoplayDelayMenuStartMs = d.AutoplayDelayMenuStartMs;
        AutoplayHoverClearMs = d.AutoplayHoverClearMs;
        AutoplayDoubleClickGuardMs = d.AutoplayDoubleClickGuardMs;
        // Note: CustomSpeedPresets is intentionally preserved on Reset Defaults (users manage them individually).
    }

    public static Config Load(string path)
    {
        if (!File.Exists(path))
        {
            Config c = new Config { KeyLayout = 9 };
            c.Save(path);
            return c;
        }
        Config loaded = JsonSerializer.Deserialize<Config>(File.ReadAllText(path)) ?? throw new InvalidDataException("empty config " + path);
        loaded.ClampTimings();
        loaded.FeedbackHistoryMax = Math.Clamp(loaded.FeedbackHistoryMax, 1, 200);
        if (loaded.KeyLayout < 4)
        {
            // One-time move to the letter-key layout: Q W E R T = off / full auto / auto combat / manual combat / custom,
            // Tab = play one move, Space = highlights. Any other action that held one of these keys is unbound.
            bool firstLetterLayout = loaded.KeyLayout < 3;
            loaded.KeyLayout = 4;
            string[] taken = { "F10", "Q", "Ctrl", "Shift" };
            string Free(string k) => taken.Any(t => string.Equals(t, k, StringComparison.OrdinalIgnoreCase)) ? "" : k;
            loaded.DetailKey = Free(loaded.DetailKey);
            loaded.ToggleKey = Free(loaded.ToggleKey);
            loaded.SettingsKey = Free(loaded.SettingsKey);
            if (loaded.SettingsKey == "") loaded.SettingsKey = "F11";
            loaded.FeedbackKey = Free(loaded.FeedbackKey);
            loaded.SwingToggleKey = Free(loaded.SwingToggleKey);
            loaded.SwingDifferKey = Free(loaded.SwingDifferKey);
            loaded.ChoiceLogKey = Free(loaded.ChoiceLogKey);
            loaded.FeedbackPrevKey = Free(loaded.FeedbackPrevKey);
            loaded.FeedbackNextKey = Free(loaded.FeedbackNextKey);
            loaded.MapRouteKey = Free(loaded.MapRouteKey);
            // F10 = full auto (where the original mod had it), Q = auto combat, Ctrl = play one move, Shift = highlights.
            // Manual-combat, custom and off have no key: pick them in Settings, or press a mode's key again to turn it off.
            loaded.AutoplayOffKey = "";
            loaded.AutoplayKey = "F10";
            loaded.AutoplayCombatOnlyKey = "Q";
            loaded.AutoplayNonCombatKey = "";
            loaded.AutoplayCustomKey = "";
            loaded.AssistKey = "Ctrl";
            loaded.HighlightKey = "Shift";
            if (firstLetterLayout)
            {
                loaded.WinratePopupOnlyWhenDiffer = true;
            }
            try { loaded.Save(path); } catch { }
        }
        if (loaded.KeyLayout < 6)
        {
            // Feedback window on Tab, settings panel back on F11; anything else holding either key is unbound.
            loaded.KeyLayout = 6;
            static string NotTab(string k) => string.Equals(k, "Tab", StringComparison.OrdinalIgnoreCase) || string.Equals(k, "F11", StringComparison.OrdinalIgnoreCase) ? "" : k;
            loaded.HighlightKey = NotTab(loaded.HighlightKey);
            loaded.DetailKey = NotTab(loaded.DetailKey);
            loaded.ToggleKey = NotTab(loaded.ToggleKey);
            loaded.AssistKey = NotTab(loaded.AssistKey);
            loaded.AutoplayKey = NotTab(loaded.AutoplayKey);
            loaded.AutoplayCombatOnlyKey = NotTab(loaded.AutoplayCombatOnlyKey);
            loaded.AutoplayNonCombatKey = NotTab(loaded.AutoplayNonCombatKey);
            loaded.AutoplayCustomKey = NotTab(loaded.AutoplayCustomKey);
            loaded.AutoplayOffKey = NotTab(loaded.AutoplayOffKey);
            loaded.MapRouteKey = NotTab(loaded.MapRouteKey);
            loaded.SwingToggleKey = NotTab(loaded.SwingToggleKey);
            loaded.SwingDifferKey = NotTab(loaded.SwingDifferKey);
            loaded.ChoiceLogKey = NotTab(loaded.ChoiceLogKey);
            loaded.FeedbackPrevKey = NotTab(loaded.FeedbackPrevKey);
            loaded.FeedbackNextKey = NotTab(loaded.FeedbackNextKey);
            loaded.FeedbackKey = "Tab";
            loaded.SettingsKey = "F11";
            try { loaded.Save(path); } catch { }
        }
        if (loaded.KeyLayout < 7)
        {
            // The original mod's keys stay usable as second keys: F6 highlights, F9 play one move
            // (F7 / F8 / F10 / F11 are already the main keys of their actions).
            loaded.KeyLayout = 7;
            string all = string.Join(" / ", loaded.HighlightKey, loaded.DetailKey, loaded.ToggleKey, loaded.AssistKey, loaded.AutoplayKey,
                loaded.AutoplayCombatOnlyKey, loaded.AutoplayNonCombatKey, loaded.AutoplayCustomKey, loaded.AutoplayOffKey, loaded.FeedbackKey,
                loaded.SwingToggleKey, loaded.SwingDifferKey, loaded.ChoiceLogKey, loaded.FeedbackPrevKey, loaded.FeedbackNextKey,
                loaded.MapRouteKey, loaded.SettingsKey);
            bool Used(string k) => all.Split('/').Any(x => string.Equals(x.Trim(), k, StringComparison.OrdinalIgnoreCase));
            string AddSecond(string value, string key) =>
                string.IsNullOrWhiteSpace(value) ? key : value.Contains('/') || Used(key) ? value : value.Trim() + " / " + key;
            loaded.HighlightKey = AddSecond(loaded.HighlightKey, "F6");
            loaded.AssistKey = AddSecond(loaded.AssistKey, "F9");
            try { loaded.Save(path); } catch { }
        }
        if (loaded.KeyLayout < 9)
        {
            // Map choices are shown by default in both the swing display and the feedback window (one-time switch-on).
            bool from8 = loaded.KeyLayout == 8;
            loaded.WinratePopupMap = true;
            loaded.FeedbackMap = true;
            if (from8)
            {
                loaded.KeyLayout = 9;
                try { loaded.Save(path); } catch { }
            }
        }
        if (loaded.KeyLayout < 8)
        {
            // The function keys are the main keys; Shift / Ctrl are the second keys.
            loaded.KeyLayout = 9;
            if (string.Equals(loaded.HighlightKey, "Shift / F6", StringComparison.OrdinalIgnoreCase)) loaded.HighlightKey = "F6 / Shift";
            if (string.Equals(loaded.AssistKey, "Ctrl / F9", StringComparison.OrdinalIgnoreCase)) loaded.AssistKey = "F9 / Ctrl";
            try { loaded.Save(path); } catch { }
        }
        if (loaded.KeyLayout < 2)
        {
            // One-time move of existing installs to the new default layout.
            loaded.KeyLayout = 2;
            loaded.AutoplayKey = "F3";
            loaded.AutoplayCombatOnlyKey = "F4";
            loaded.AutoplayNonCombatKey = "F5";
            loaded.AutoplayCustomKey = "";
            loaded.AssistKey = "F2";
            foreach (string taken in new[] { "F2", "F3", "F4", "F5" })
            {
                if (string.Equals(loaded.HighlightKey, taken, StringComparison.OrdinalIgnoreCase)) loaded.HighlightKey = "F6";
                if (string.Equals(loaded.DetailKey, taken, StringComparison.OrdinalIgnoreCase)) loaded.DetailKey = "F7";
                if (string.Equals(loaded.ToggleKey, taken, StringComparison.OrdinalIgnoreCase)) loaded.ToggleKey = "F8";
                if (string.Equals(loaded.SettingsKey, taken, StringComparison.OrdinalIgnoreCase)) loaded.SettingsKey = "F11";
            }
            try { loaded.Save(path); } catch { }
        }
        return loaded;
    }

    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
