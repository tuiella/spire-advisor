using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireAdvisor.Net;
using SpireAdvisor.Ui;
using SpireHost.Driver;

namespace SpireAdvisor.Advisor;

/// <summary>
/// Per-frame loop (SceneTree.process_frame): scan the game for a decision point, encode the public observation frame,
/// query the local inference server asynchronously, update the HUD + Top-K UI highlights, and optionally drive
/// watchable auto-play (F10). Runs on the main thread and never blocks on network I/O.
/// </summary>
public sealed class AdvisorLoop : IDisposable
{
    private readonly Config _cfg;
    private readonly string _configPath;
    private readonly FrameSource _frames;
    private readonly Node _root;
    private readonly Scanner _scanner;
    private readonly AdvisorClient _client;
    private readonly ManagedServer? _server;
    private Hud _hud = null!;
    private readonly TopBarWinRate _topBarWinRate;
    private SettingsPanel _settings = null!;
    private Highlighter _marks = null!;
    private bool _pendingUiRebuild;
    private readonly AutoPlay _autoPlay;
    private (Key A, Key B) _highlightKey, _toggleKey, _detailKey, _assistKey, _autoplayKey, _settingsKey, _combatOnlyKey, _nonCombatKey, _customKey;
    private bool _customDown;
    private bool _aiActed;
    private int _askedAct, _askedFloor;
    private double _popupLastMs;
    private readonly ChoiceLog _choices = new ChoiceLog();
    private readonly WinRatePopup _winPopup;
    private readonly FeedbackPanel _feedback;
    private bool _lastChoiceDiffered;
    private bool _lastChoiceMine;
    private double? _lastChoiceProb;
    private double? _lastChoiceTopProb;
    private bool _lastChoiceEndTurn;
    private int _lastChoicePassed;
    private DecisionKind _lastChoiceKind;

    /// <summary>
    /// True when the resolved decision was a real choice between things: at least two options, and not just a
    /// confirm / cancel step (those carry no card, relic or other object).
    /// </summary>
    private bool WasRealChoice()
    {
        if (_askedLabels.Count < 2 || _askedKind == DecisionKind.Confirm)
        {
            return false;
        }
        int real = 0;
        foreach (LegalAction a in _asked)
        {
            // outside combat a usable potion is always on offer; it does not turn a single path / reward into a choice
            if (a.Verb == Verb.UsePotion && _askedKind != DecisionKind.Combat)
            {
                continue;
            }
            if (a.Verb != Verb.ConfirmSelection && a.Verb != Verb.Cancel && a.Verb != Verb.DiscardPotion && a.Source.Kind != RefKind.ConfirmChoice)
            {
                real++;
            }
        }
        return real >= 2;
    }

    /// <summary>A sloppy move in combat is called out even when the win rate barely moves.</summary>
    private bool InaccurateCombatMove() =>
        _lastChoiceKind == DecisionKind.Combat && _lastChoiceDiffered && (_lastChoiceProb ?? 0.0) < 0.10;

    /// <summary>Short verdict shown in front of the swing number, based on how the player's pick compares with the AI's.</summary>
    /// <summary>True while the player can see what the advisor recommends (the list or the on-card highlight).</summary>
    private bool AdviceOnScreen() => _hud.Visible || _marks.Enabled;

    private void ApplyVerdictOptions() =>
        SwingVerdict.LuckNote = _cfg.SwingVerdictLuckNote;

    /// <summary>What the advisor wanted done when the player ended the turn instead (nothing for any other move).</summary>
    private int PassedKind(int action, int top)
    {
        if (action < 0 || action >= _asked.Count || top < 0 || top >= _asked.Count || top == action || _asked[action].Verb != Verb.EndTurn)
        {
            return SwingVerdict.PassedNothing;
        }
        return _asked[top].Verb == Verb.UsePotion ? SwingVerdict.PassedPotion
            : _asked[top].Verb == Verb.PlayCard ? SwingVerdict.PassedCard
            : SwingVerdict.PassedNothing;
    }

    private string SwingVerdictText(double deltaPp) =>
        _lastChoicePassed != SwingVerdict.PassedNothing ? SwingVerdict.PassedText(_lastChoicePassed, VerdictLang()) :
        SwingVerdict.Text(_lastChoiceDiffered, _lastChoiceProb, _lastChoiceTopProb, deltaPp,
            VerdictNoun(_lastChoiceKind, _lastChoiceAncient), VerdictLang());

    private static int VerdictLang() =>
        Labels.Chinese ? SwingVerdict.LangZh : Labels.Korean ? SwingVerdict.LangKo : SwingVerdict.LangEn;

    private static int VerdictNoun(DecisionKind kind, bool relicOffer) => kind switch
    {
        DecisionKind.Combat => SwingVerdict.NounCombat,
        DecisionKind.CardReward or DecisionKind.Bundle => SwingVerdict.NounPick,
        DecisionKind.Map => SwingVerdict.NounMap,
        DecisionKind.Reward or DecisionKind.Treasure => SwingVerdict.NounRelic,
        DecisionKind.Event when relicOffer => SwingVerdict.NounRelic,
        _ => SwingVerdict.NounOther,
    };

    /// <summary>Called by AutoPlay right before it clicks, so the choice record only counts the player's own decisions.</summary>
    public void NoteAiAction() => _aiActed = true;

    private void ReloadKeys()
    {
        _highlightKey = ParseKeys(_cfg.HighlightKey, Key.None);
        _detailKey = ParseKeys(_cfg.DetailKey, Key.None);
        _toggleKey = ParseKeys(_cfg.ToggleKey, Key.None);
        _assistKey = ParseKeys(_cfg.AssistKey, Key.None);
        _autoplayKey = ParseKeys(_cfg.AutoplayKey, Key.None);
        _settingsKey = ParseKeys(_cfg.SettingsKey, Key.F11);
        _combatOnlyKey = ParseKeys(_cfg.AutoplayCombatOnlyKey, Key.None);
        _nonCombatKey = ParseKeys(_cfg.AutoplayNonCombatKey, Key.None);
        _customKey = ParseKeys(_cfg.AutoplayCustomKey, Key.None);
        _extraKeys = new[]
        {
            ParseKeys(_cfg.AutoplayOffKey, Key.None),
            ParseKeys(_cfg.FeedbackKey, Key.None),
            ParseKeys(_cfg.SwingToggleKey, Key.None),
            ParseKeys(_cfg.SwingDifferKey, Key.None),
            ParseKeys(_cfg.ChoiceLogKey, Key.None),
            ParseKeys(_cfg.FeedbackPrevKey, Key.None),
            ParseKeys(_cfg.FeedbackNextKey, Key.None),
            ParseKeys(_cfg.MapRouteKey, Key.None),
        };
    }
    private (Key A, Key B)[] _extraKeys = Array.Empty<(Key A, Key B)>();
    private readonly bool[] _extraDown = new bool[8];

    private static bool KeyDown((Key A, Key B) k) =>
        !TextFieldFocused() && (InputKeys.IsDown(k.A) || InputKeys.IsDown(k.B));

    /// <summary>Hotkeys are polled, so typing in a text field (e.g. a speed-template name) must not fire Q / N / Tab.</summary>
    private static bool TextFieldFocused()
    {
        try
        {
            return (Engine.GetMainLoop() as SceneTree)?.Root?.GuiGetFocusOwner() is LineEdit or TextEdit;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>"F10 / W" -> (F10, W). An empty first slot falls back to <paramref name="fallback"/>.</summary>
    private static (Key A, Key B) ParseKeys(string? text, Key fallback)
    {
        Key a = Key.None, b = Key.None;
        if (!string.IsNullOrWhiteSpace(text))
        {
            string[] parts = text.Split('/');
            a = ParseKeyOrDefault(parts[0].Trim(), Key.None);
            if (parts.Length > 1)
            {
                b = ParseKeyOrDefault(parts[1].Trim(), Key.None);
            }
        }
        if (a == Key.None && b != Key.None)
        {
            a = b;
            b = Key.None;
        }
        if (a == Key.None)
        {
            a = fallback;
        }
        return (a, b);
    }

    private void RunExtraKey(int i)
    {
        switch (i)
        {
            case 0:
                if (_autoPlay.Enabled)
                {
                    ToggleAutoPlayScope(_autoPlay.Scope);
                }
                break;
            case 1:
                _feedback.Toggle();
                break;
            case 2:
                _cfg.WinratePopupEnabled = !_cfg.WinratePopupEnabled;
                break;
            case 3:
                // retired: whether a top pick is graded now follows whether the advice is on screen
                break;
            case 4:
                _cfg.ChoiceLogEnabled = !_cfg.ChoiceLogEnabled;
                break;
            case 5:
                _feedback.StepHistory(-1);
                break;
            case 6:
                _feedback.StepHistory(1);
                break;
            case 7:
                _cfg.MapRouteEnabled = !_cfg.MapRouteEnabled;
                break;
        }
        if ((i >= 2 && i <= 4) || i == 7)
        {
            _cfg.Save(_configPath);
            _settings.RefreshFromConfig();
        }
    }
    private bool _combatOnlyDown, _nonCombatDown;
    private bool _lastWaitingForPlayer;
    private bool _highlightDown, _toggleDown, _detailDown, _assistDown, _autoplayDown, _settingsDown;
    private int _seenConnectGen = -1;
    private string _liveModelName = "";
    private string _liveModelFile = "";
    private int _liveModelVersion;
    private string _liveModelCharacter = "";
    private bool? _liveModelIsDread;
    private string _liveFrameCharacter = "";
    private string _liveSelectionMode = "auto";
    private string _liveSelectedModel = "auto";
    private string _autoSwitchError = "";
    private string _modelSwitchError = "";
    private readonly List<ModelOption> _availableModels = new List<ModelOption>();
    private long _controlSerial;
    private long _pendingSelectSerial;
    private bool _modelSwitching;
    private bool _autoPlayMismatchPaused;
    private int _rfMismatchStreak;
    private int _lastMismatchRf;
    private double _lastFrameMs;
    private CardSelectKind _shownSelKind;
    private readonly List<CardModel> _shownPicked = new List<CardModel>();
    private CardSelectBuilder? _shownSelection;
    private int _shownAutoIndex = -1;
    private readonly string _session = Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _nextScan;

    // ---- the decision point on screen ----
    private ulong _lastHash;
    private int _lastEpisode = -1;
    private int _step;
    private int _autoSteps;
    private bool _skipNextStepIncrement;
    private long _serial;
    private long _shownSerial = -1;
    private readonly List<LegalAction> _shownActions = new List<LegalAction>();
    private readonly List<string> _shownLabels = new List<string>();
    private DecisionKind _shownKind;
    private ScanState _shownState;
    private bool _shownIsMultiplayer;
    private int _shownPlayerCount = 1;
    private string _contextLine = "";
    private JsonObject? _reply;
    private double? _runPwin;
    private double _encodeMs;

    // ---- the previous ASKED decision, until the action taken there is known ----
    private readonly List<LegalAction> _asked = new List<LegalAction>();
    private readonly List<string> _askedLabels = new List<string>();
    private DecisionKind _askedKind;
    private CardSelectBuilder? _askedSelection;
    private int[] _askedPicked = Array.Empty<int>();
    private bool _askedOpen;
    private ulong _askedHash;
    private int _askedStep = -1;
    private int _prevAction = -1;
    private int _prevStepId = -1;
    private bool _shownMapPeek;
    private JsonObject? _askedReply;

    private string _lastError = "";
    private string _serverError = "";
    private string _autoPlayWarning = "";

    /// <summary>The current ASK decision with its reply, for assist / auto-play (null otherwise).</summary>
    public Decision? AskDecision { get; private set; }

    public JsonObject? AskReply => _shownState == ScanState.Ask && _shownSerial == _serial ? _reply : null;

    public ScanResult? LastScan { get; private set; }

    /// <summary>Incremented on every scanner Step() so AutoPlay never double-fires on a stale LastScan.</summary>
    public long ScanGeneration { get; private set; }

    /// <summary>Active run context for read-only Harmony trackers (e.g. DrawKnowledgeTracker).</summary>
    public RunContext? CurrentRunContext => _scanner.EnsureRunContext();

    /// <summary>Active run context queried inside Harmony draw-knowledge hooks (never wipes in-flight _op.Value).</summary>
    public RunContext? CurrentRunContextFromHook => _scanner.EnsureRunContext(fromHook: true);

    /// <summary>Content hash of the most recently encoded decision frame (changes on every distinct game state).</summary>
    public ulong DecisionHash => _lastHash;

    public void RequestImmediateScan() => _nextScan = 0;

    public AdvisorLoop(Config cfg, string configPath, FrameSource frames, Node root, ManagedServer? server = null)
    {
        _cfg = cfg;
        _configPath = configPath;
        _frames = frames;
        _root = root;
        _server = server;
        _scanner = new Scanner(frames);
        _autoPlay = new AutoPlay(cfg);
        RefreshBackgroundGuard();
        _client = new AdvisorClient(cfg.ServerHost, server != null && cfg.AutoManageServer ? server.EffectivePort : cfg.ServerPort);
        if (server != null)
        {
            server.EffectivePortChanged += port => _client.SetPort(port);
            server.ServerReady += () => _client.WakeReconnect();
        }
        ReloadKeys();
        ApplyVerdictOptions();
        _topBarWinRate = new TopBarWinRate(cfg.ShowTopbarWinrate);
        _winPopup = new WinRatePopup(root, cfg.HudScale);
        _feedback = new FeedbackPanel(root, cfg.HudScale);
        _feedback.MaxHistoryProvider = () => _cfg.FeedbackHistoryMax;
        _topBarWinRate.Clicked = () => _feedback.Toggle();
        ChoiceLog.Prune(14);
        _autoPlay.OnAutoPaused = msg =>
        {
            _autoPlayWarning = msg;
            RefreshBackgroundGuard();
            _settings.RefreshFromConfig();
            ConnectionStatus(null);
            Render();
        };
        BuildUi(
            hudPos: new Vector2(cfg.HudX, cfg.HudY),
            hudVisible: cfg.StartVisible,
            hudDetailed: cfg.StartDetailed,
            settingsPos: null,
            reopenSettings: false);
    }

    private void BuildUi(
        Vector2 hudPos,
        bool hudVisible,
        bool hudDetailed,
        Vector2? settingsPos,
        bool reopenSettings)
    {
        _hud = new Hud(_root, _cfg.HudScale, hudPos, hudVisible, hudDetailed);
        _hud.SetKeysHint(_cfg.DetailKey, _cfg.ToggleKey, _cfg.SettingsKey);
        _marks = new Highlighter(_root, _cfg.HudScale) { Enabled = _cfg.HighlightEnabled };
        _settings = new SettingsPanel(
            _root,
            _cfg,
            _configPath,
            _cfg.HudScale,
            scope => _autoPlay.Enabled && _autoPlay.Scope == scope,
            (scope, en) =>
            {
                if (en && IsInMultiplayerRun())
                {
                    _autoPlay.Enabled = false;
                    _autoPlay.ResetPending();
                    _autoPlayWarning = Labels.Chinese ? "多人对局已禁用自动爬塔" : Labels.Ko("Auto-Play is disabled in multiplayer", "멀티플레이에서는 자동 플레이를 쓸 수 없습니다");
                    RefreshBackgroundGuard();
                    _settings?.RefreshFromConfig();
                    ConnectionStatus(null);
                    Render();
                    return;
                }
                bool cur = _autoPlay.Enabled && _autoPlay.Scope == scope;
                if (cur != en)
                {
                    _autoPlay.Enabled = en;
                    if (en)
                    {
                        _autoPlay.Scope = scope;
                    }
                    _autoPlay.ResetPending();
                    _autoPlayWarning = "";
                    _autoPlayMismatchPaused = en && IsSevereCharacterMismatch();
                    RefreshBackgroundGuard();
                    Log.Info("settings auto-play -> " + (en ? "ON [" + scope + "]" : "OFF") + (_autoPlayMismatchPaused ? " (paused: mismatch)" : ""));
                    UpdateHeaderModel();
                    UpdateMismatchWarning();
                    ConnectionStatus(null);
                }
            },
            _server,
            initialPosition: settingsPos);
        _settings.Changed = () =>
        {
            _autoPlay.ApplyConfig(_cfg);
            _marks.Enabled = _cfg.HighlightEnabled;
            _topBarWinRate.Enabled = _cfg.ShowTopbarWinrate;
            _topBarWinRate.Sync(IsInActiveRun());
            _lastMarked = -1;
            RefreshBackgroundGuard();
            Render();
        };
        _settings.UiRebuildRequested = () => _pendingUiRebuild = true;
        _settings.Closed = () =>
        {
            _lastMarked = -1;
            _nextScan = 0;
        };
        _settings.SelectModelRequested = RequestSelectModel;
        _settings.KeysChanged = () =>
        {
            ReloadKeys();
            _hud.SetKeysHint(_cfg.DetailKey, _cfg.ToggleKey, _cfg.SettingsKey);
            Render();
        };
        _settings.ChoiceStats = () => _choices.StatsText();
        _settings.AdviceOnScreen = AdviceOnScreen;
        _settings.OpenChoiceFolder = () =>
        {
            try
            {
                Directory.CreateDirectory(ChoiceLog.Dir);
                OS.ShellOpen(ChoiceLog.Dir);
            }
            catch (Exception e)
            {
                Log.Warn("open choice folder failed: " + e.Message);
            }
        };
        _settings.RefreshModelsRequested = () => RequestListModels(refresh: true);
        _hud.OpenSettings = () => _settings.Toggle();
        _hud.FeedbackRequested = () => _feedback.Toggle();
        _hud.SetMode(_cfg.HudMode);
        _hud.SetZoom(_cfg.HudZoom);
        _hud.Zoomed = z =>
        {
            _cfg.HudZoom = z;
            _cfg.Save(_configPath);
        };
        _hud.ModeRequested = mode =>
        {
            _hud.SetMode(mode);
            _cfg.HudMode = _hud.Mode;
            _cfg.Save(_configPath);
            Render();
        };
        _hud.DetailRequested = () =>
        {
            _hud.ToggleDetail();
            _cfg.HudMode = _hud.Mode;
            _cfg.Save(_configPath);
            Render();
        };
        _hud.HideRequested = () =>
        {
            _hud.Toggle();
            Render();
        };
        _hud.Moved = p =>
        {
            _cfg.HudX = p.X;
            _cfg.HudY = p.Y;
            try { _cfg.Save(_configPath); } catch { }
        };
        SyncSettingsModelState();
        if (reopenSettings)
        {
            _settings.Show();
        }
    }

    private void RebuildUiNow()
    {
        _pendingUiRebuild = false;
        bool wasSettingsOpen = _settings.Visible;
        Vector2 settingsPos = _settings.PanelPosition;
        Vector2 hudPos = _hud.Position;
        bool hudVisible = _hud.Visible;
        bool hudDetailed = _hud.Detailed;

        Labels.Detect(_cfg.Language);
        Entry.EnsureFontsForCurrentLanguage();

        try { _settings.Dispose(); } catch { }
        try { _hud.Dispose(); } catch { }
        try { _marks.Dispose(); } catch { }

        BuildUi(hudPos, hudVisible, hudDetailed, settingsPos, wasSettingsOpen);

        if (AskDecision != null && LastScan != null)
        {
            _shownLabels.Clear();
            for (int i = 0; i < AskDecision.Actions.Count; i++)
            {
                _shownLabels.Add(Labels.Of(AskDecision, i));
            }
            _contextLine = ContextLine(AskDecision, LastScan);
        }
        _lastMarked = -1;
        _topBarWinRate.Sync(IsInActiveRun());
        UpdateHeaderModel();
        UpdateMismatchWarning();
        if (_shownState is ScanState.NoRun or ScanState.Multiplayer)
        {
            if (_shownState == ScanState.Multiplayer)
            {
                _hud.SetStatus(Labels.Chinese ? "多人对局：暂不支持" : Labels.Ko("multiplayer run: not supported", "멀티플레이는 지원하지 않습니다"));
            }
            else if (!_client.Connected)
            {
                ConnectionStatus(null);
            }
            else
            {
                string readyText = Labels.Chinese ? "本地 AI 已就绪 · 等待对局开始" : Labels.Ko("AI server ready · waiting for a run", "AI 서버 준비됨 · 게임 시작 대기 중");
                _hud.SetStatus(!string.IsNullOrEmpty(_autoPlayWarning) ? _autoPlayWarning : readyText);
            }
            _hud.SetMetrics(null, null, null, null, null);
        }
        else
        {
            ConnectionStatus(null);
            Render();
        }
    }

    public void Dispose()
    {
        try { _settings.Dispose(); } catch { }
        try { _hud.Dispose(); } catch { }
        try { _marks.Dispose(); } catch { }
        try { _topBarWinRate.Dispose(); } catch { }
        try { _client.Dispose(); } catch { }
    }

    private bool IsInActiveRun()
    {
        RunManager? rm = RunManager.Instance;
        if (rm == null || !rm.IsInProgress)
        {
            return false;
        }
        RunState? state = rm.DebugOnlyGetState();
        return state != null && state.Players.Count >= 1;
    }

    private bool IsInMultiplayerRun()
    {
        RunManager? rm = RunManager.Instance;
        if (rm == null || !rm.IsInProgress)
        {
            return false;
        }
        RunState? state = rm.DebugOnlyGetState();
        return state != null && state.Players.Count > 1;
    }

    private void RefreshBackgroundGuard()
    {
        BackgroundGuard.SetActive(_cfg.BackgroundKeepAlive && _autoPlay.Enabled);
    }

    private static Key ParseKeyOrDefault(string? name, Key fallback) =>
        InputKeys.Parse(name, fallback);

    /// <summary>Applies one recommended action through the game's UI entry points.</summary>
    public Action<Decision, int>? Assist;

    private bool _firstFrame = true;

    public void OnFrame()
    {
        bool didStep = false;
        try
        {
            if (_firstFrame)
            {
                _firstFrame = false;
                Log.Info("first frame");
            }
            if (_pendingUiRebuild)
            {
                RebuildUiNow();
            }
            double now = _clock.Elapsed.TotalMilliseconds;
            Keys();
            CheckReconnect();
            PollControlReplies();
            PollReply();
            if (!_client.Connected && _runPwin.HasValue)
            {
                _runPwin = null;
                _topBarWinRate.SetWinRate(null);
            }
            if (IsInMultiplayerRun() && _autoPlay.Enabled)
            {
                _autoPlay.Enabled = false;
                _autoPlay.ResetPending();
                RefreshBackgroundGuard();
                _settings.RefreshFromConfig();
                UpdateHeaderModel();
            }
            _topBarWinRate.Sync(IsInActiveRun());
            if (now >= _nextScan)
            {
                _nextScan = now + _cfg.ScanIntervalMs;
                Step(now);
                didStep = true;
            }
            if (_settings.Visible)
            {
                if (_lastMarked >= 0)
                {
                    _marks.Clear();
                    _lastMarked = -1;
                }
            }
            else
            {
                RefreshMarks(now);
                UpdateMapFocus(now);
                _marks.Update((now - _lastFrameMs) / 1000.0);
            }
            _lastFrameMs = now;
            _settings.Tick(now);
            double popupDt = (now - _popupLastMs) / 1000.0;
            _popupLastMs = now;
            _marks.Strength = _cfg.OpacityHighlight / 100f;
            _marks.MapStrength = _cfg.OpacityMapHighlight / 100f;
            _hud.SetOpacity(_cfg.OpacityHud / 100f);
            _feedback.SetOpacity(_cfg.OpacityFeedback / 100f);
            _winPopup.Update(popupDt);
            _topBarWinRate.UpdateFlash(popupDt);
            bool mismatchPaused = _autoPlay.Enabled && IsSevereCharacterMismatch();
            if (mismatchPaused != _autoPlayMismatchPaused)
            {
                _autoPlayMismatchPaused = mismatchPaused;
                if (mismatchPaused)
                {
                    Log.Warn($"autoplay paused due to character/model mismatch (run={CurrentRunCharacterId()}, model={_liveModelCharacter}, file={_liveModelFile})");
                }
                else if (_autoPlay.Enabled)
                {
                    Log.Info($"autoplay resumed after character/model match (run={CurrentRunCharacterId()}, model={_liveModelCharacter}, file={_liveModelFile})");
                }
                UpdateHeaderModel();
                UpdateMismatchWarning();
                ConnectionStatus(null);
            }
            _autoPlay.Tick(this, now, paused: _settings.Visible || mismatchPaused || _modelSwitching);
            if (_autoPlay.WaitingForPlayer != _lastWaitingForPlayer)
            {
                _lastWaitingForPlayer = _autoPlay.WaitingForPlayer;
                UpdateHeaderModel();
            }
            if (didStep)
            {
                _lastError = "";
            }
        }
        catch (Exception e)
        {
            string msg = e.GetType().Name + ": " + e.Message;
            if (msg != _lastError)
            {
                _lastError = msg;
                Log.Error("advisor loop: " + e);
            }
            _hud.SetStatus((Labels.Chinese ? "内部错误（已记录日志）: " : Labels.Ko("internal error (logged): ", "내부 오류 (로그 기록됨): ")) + msg);
        }
    }

    private bool ApplyResetFlags(int flags)
    {
        if (!_frames.SetResetFlags(flags))
        {
            return false;
        }
        _lastHash = 0;
        _reply = null;
        _askedOpen = false;
        _askedHash = 0;
        _askedStep = -1;
        _prevAction = -1;
        _prevStepId = -1;
        _shownMapPeek = false;
        _nextScan = 0;
        Log.Info($"encoder reset_flags -> {flags} (known_draw={_frames.Encoder.Options.KnownDrawPositions}, structured_refs={_frames.Encoder.Options.StructuredRefs}, public_inputs_v2={_frames.Encoder.Options.PublicInputsV2}, calc3_bits=0x{((flags >> 14) & 0x3FF):X3}, calc4={_frames.Encoder.Options.Calc4Truth}, calc5={_frames.Encoder.Options.Calc5Truth}, calc6={_frames.Encoder.Options.Calc6Truth}, calc6r5={_frames.Encoder.Options.UseCalc6r5}, calc6r6={_frames.Encoder.Options.Calc6r6Truth})");
        return true;
    }

    private void CheckReconnect()
    {
        if (!_client.Connected)
        {
            return;
        }
        int cgen = _client.ConnectGeneration;
        if (cgen == _seenConnectGen)
        {
            return;
        }
        _seenConnectGen = cgen;
        _rfMismatchStreak = 0;
        _lastMismatchRf = 0;
        _modelSwitching = false;
        _modelSwitchError = "";
        _liveModelName = "";
        _liveModelFile = "";
        _liveModelVersion = 0;
        _liveModelCharacter = "";
        _liveModelIsDread = null;
        _liveFrameCharacter = "";
        _autoSwitchError = "";
        if (_client.Hello != null)
        {
            ApplyModelMetaFromReply(_client.Hello, isFullHello: true);
        }
        if (_client.Hello?["model"]?["tokenizer"]?["reset_flags"] is JsonValue hrf && hrf.TryGetValue(out int helloRf))
        {
            ApplyResetFlags(helloRf);
        }
        // Force immediate re-query of the current decision point after a fresh connection or server restart
        // without double-incrementing _step for the same decision.
        bool hadAskDecision = _shownState == ScanState.Ask && (_lastHash != 0 || _step > 0);
        if (hadAskDecision)
        {
            _skipNextStepIncrement = true;
        }
        _lastHash = 0;
        _reply = null;
        _serverError = "";
        _askedOpen = false;
        _askedHash = 0;
        _askedStep = -1;
        _prevAction = -1;
        _prevStepId = -1;
        _shownMapPeek = false;
        _nextScan = 0;

        // Re-apply persisted manual model selection automatically on fresh server connection.
        string wanted = (_cfg.SelectedModel ?? "auto").Trim();
        if (!string.IsNullOrEmpty(wanted)
            && !string.Equals(wanted, "auto", StringComparison.OrdinalIgnoreCase)
            && (!string.Equals(_liveSelectionMode, "manual", StringComparison.OrdinalIgnoreCase)
                || (!string.Equals(_liveModelFile, wanted, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(_liveSelectedModel, wanted, StringComparison.OrdinalIgnoreCase))))
        {
            RequestSelectModel(wanted);
        }
        else
        {
            SyncSettingsModelState();
            UpdateHeaderModel();
            UpdateMismatchWarning();
        }
    }

    private string CurrentRunCharacterId()
    {
        if (_shownState is ScanState.NoRun or ScanState.Multiplayer)
        {
            return "";
        }
        try
        {
            Player? target = LastScan?.TargetPlayer;
            if (target?.Character?.Id != null)
            {
                return Labels.NormalizeCharacterId(target.Character.Id.Entry);
            }
            RunState? run = RunManager.Instance?.DebugOnlyGetState();
            if (run != null && run.Players.Count > 0)
            {
                Player me = LocalContext.GetMe(run) ?? run.Players[0];
                if (me?.Character?.Id != null)
                {
                    return Labels.NormalizeCharacterId(me.Character.Id.Entry);
                }
            }
        }
        catch { }
        return _liveFrameCharacter;
    }

    private GameMode CurrentRunGameModeEnum()
    {
        if (_shownState == ScanState.Multiplayer)
        {
            return GameMode.None;
        }
        try
        {
            RunManager? rm = RunManager.Instance;
            if (rm == null || !rm.IsInProgress || rm.HasRunEnded)
            {
                return GameMode.None;
            }
            RunState? run = rm.DebugOnlyGetState();
            if (run != null && run.Players.Count >= 1)
            {
                return run.GameMode;
            }
        }
        catch { }
        return GameMode.None;
    }

    private string CurrentRunGameMode()
    {
        GameMode gm = CurrentRunGameModeEnum();
        return gm == GameMode.None ? "" : gm.ToString();
    }

    private void RequestListModels(bool refresh)
    {
        if (!_client.Connected)
        {
            PopulateLocalFallbackModels();
            SyncSettingsModelState();
            return;
        }
        Request req = new Request { Serial = ++_controlSerial };
        req.Header["op"] = "list_models";
        req.Header["refresh"] = refresh;
        _client.PostControl(req);
    }

    private void RequestSelectModel(string target)
    {
        string normalized = string.IsNullOrWhiteSpace(target) ? "auto" : target.Trim();
        _cfg.SelectedModel = normalized;
        _modelSwitchError = "";
        if (!_client.Connected)
        {
            SyncSettingsModelState();
            return;
        }
        _modelSwitching = true;
        Request req = new Request { Serial = ++_controlSerial };
        _pendingSelectSerial = req.Serial;
        req.Header["op"] = "select_model";
        req.Header["model"] = normalized;
        if (string.Equals(normalized, "auto", StringComparison.OrdinalIgnoreCase))
        {
            string runChar = CurrentRunCharacterId();
            if (!string.IsNullOrEmpty(runChar))
            {
                req.Header["character"] = runChar;
            }
            string runMode = CurrentRunGameMode();
            if (!string.IsNullOrEmpty(runMode))
            {
                req.Header["game_mode"] = runMode;
            }
        }
        _client.PostControl(req);
        Log.Info($"requesting model switch -> {normalized}");
        SyncSettingsModelState();
        UpdateMismatchWarning();
        ConnectionStatus(null);
        Render();
    }

    private void PopulateLocalFallbackModels()
    {
        if (_server == null)
        {
            return;
        }
        List<string> files = _server.ScanLocalModelFiles();
        _availableModels.Clear();
        for (int i = 0; i < files.Count; i++)
        {
            string f = files[i];
            bool active = !string.IsNullOrEmpty(_liveModelFile) && string.Equals(f, _liveModelFile, StringComparison.OrdinalIgnoreCase);
            _availableModels.Add(new ModelOption(f, GuessCharFromFileName(f), active, false, isDread: GuessIsDreadFromFileName(f)));
        }
    }

    private static bool GuessIsDreadFromFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Contains("恐惧")) return true;
        string stem = Path.GetFileNameWithoutExtension(name);
        return Regex.IsMatch(stem, "(?<![a-z])dread(?![a-z])", RegexOptions.IgnoreCase);
    }

    private static string GuessCharFromFileName(string name)
    {
        string low = (name ?? "").ToLowerInvariant();
        if (low.Contains("defect") || low.Contains("robot") || low.Contains("故障") || low.Contains("机器人")) return "DEFECT";
        if (low.Contains("ironclad") || low.Contains("warrior") || low.Contains("铁甲") || low.Contains("战士")) return "IRONCLAD";
        if (low.Contains("fool") || low.Contains("愚者")) return "FOOL";
        if (low.Contains("regent") || low.Contains("储君")) return "REGENT";
        if (low.Contains("necrobinder") || low.Contains("necro") || low.Contains("亡灵") || low.Contains("契约师")) return "NECROBINDER";
        if (low.Contains("silent") || low.Contains("静默") || low.Contains("猎手")) return "SILENT";
        return "";
    }

    private void ApplyModelMetaFromReply(JsonObject reply, bool isFullHello)
    {
        if (reply["model"] is JsonObject mo)
        {
            string? name = (string?)mo["name"];
            if (!string.IsNullOrEmpty(name)) _liveModelName = name;
            string? file = (string?)mo["file"];
            if (!string.IsNullOrEmpty(file)) _liveModelFile = file;
            string? ch = (string?)mo["character"];
            if (!string.IsNullOrEmpty(ch)) _liveModelCharacter = Labels.NormalizeCharacterId(ch);
            else if (isFullHello) _liveModelCharacter = "";
            if (mo["version"] is JsonValue mv && mv.TryGetValue(out int mvi))
            {
                _liveModelVersion = mvi;
            }
            if (mo["is_dread"] is JsonValue mid && mid.TryGetValue(out bool midVal))
            {
                _liveModelIsDread = midVal;
            }
            else if (isFullHello)
            {
                _liveModelIsDread = null;
            }
        }
        else if (reply["model"] is JsonValue rmn && rmn.TryGetValue(out string? rmName) && !string.IsNullOrEmpty(rmName))
        {
            _liveModelName = rmName;
        }
        if (reply["version"] is JsonValue rmv && rmv.TryGetValue(out int rmVer))
        {
            _liveModelVersion = rmVer;
        }
        if (reply["model_file"] is JsonValue mf && mf.TryGetValue(out string? mfStr) && !string.IsNullOrEmpty(mfStr))
        {
            _liveModelFile = mfStr;
        }
        if (reply.ContainsKey("model_character"))
        {
            string? mc = reply["model_character"] is JsonValue mcv && mcv.TryGetValue(out string? mcs) ? mcs : null;
            _liveModelCharacter = string.IsNullOrEmpty(mc) ? "" : Labels.NormalizeCharacterId(mc);
        }
        if (reply.ContainsKey("model_is_dread"))
        {
            _liveModelIsDread = reply["model_is_dread"] is JsonValue mdv && mdv.TryGetValue(out bool mdVal) ? mdVal : null;
        }
        if (reply.ContainsKey("frame_character"))
        {
            string? fc = reply["frame_character"] is JsonValue fcv && fcv.TryGetValue(out string? fcs) ? fcs : null;
            if (!string.IsNullOrEmpty(fc))
            {
                _liveFrameCharacter = Labels.NormalizeCharacterId(fc);
            }
        }
        if (reply["selection_mode"] is JsonValue smv && smv.TryGetValue(out string? smStr) && !string.IsNullOrEmpty(smStr))
        {
            _liveSelectionMode = smStr;
        }
        if (reply["selected_model"] is JsonValue selV && selV.TryGetValue(out string? selStr) && !string.IsNullOrEmpty(selStr))
        {
            _liveSelectedModel = selStr;
        }
        if (reply.ContainsKey("auto_switch_error"))
        {
            string? err = reply["auto_switch_error"] is JsonValue ev && ev.TryGetValue(out string? es) ? es : null;
            _autoSwitchError = err ?? "";
        }
        if (reply["available_models"] is JsonArray arr)
        {
            _availableModels.Clear();
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject item) continue;
                string file = (string?)item["file"] ?? "";
                if (string.IsNullOrEmpty(file)) continue;
                string id = (string?)item["id"] ?? file;
                string ch = item["character"] is JsonValue cv && cv.TryGetValue(out string? cs) && !string.IsNullOrEmpty(cs)
                    ? Labels.NormalizeCharacterId(cs)
                    : "";
                bool active = item["active"]?.GetValue<bool>() == true;
                bool failed = item["failed"]?.GetValue<bool>() == true;
                bool isDread = item["is_dread"] is JsonValue idv && idv.TryGetValue(out bool idb) && idb;
                _availableModels.Add(new ModelOption(file, ch, active, failed, id, isDread));
            }
        }
        else if (!string.IsNullOrEmpty(_liveModelFile) && _availableModels.Count > 0)
        {
            // Keep Active indicator synced after infer auto-switches even before list_models runs.
            for (int i = 0; i < _availableModels.Count; i++)
            {
                ModelOption cur = _availableModels[i];
                bool act = string.Equals(cur.File, _liveModelFile, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cur.Id, _liveSelectedModel, StringComparison.OrdinalIgnoreCase);
                if (cur.Active != act)
                {
                    _availableModels[i] = new ModelOption(cur.File, cur.Character, act, cur.Failed, cur.Id, cur.IsDread);
                }
            }
        }
    }

    private void PollControlReplies()
    {
        while (true)
        {
            JsonObject? reply = _client.TakeControlReply(out long cserial);
            if (reply == null)
            {
                return;
            }
            if (reply["ok"]?.GetValue<bool>() != true)
            {
                string err = (string?)reply["error"] ?? "unknown error";
                Log.Warn($"control request #{cserial} failed: {err}");
                if (cserial == _pendingSelectSerial)
                {
                    _modelSwitching = false;
                    _modelSwitchError = err;
                }
                else if (_availableModels.Count == 0)
                {
                    PopulateLocalFallbackModels();
                }
                SyncSettingsModelState();
                UpdateMismatchWarning();
                ConnectionStatus(null);
                continue;
            }
            string op = (string?)reply["op"] ?? "";
            ApplyModelMetaFromReply(reply, isFullHello: op == "select_model");
            if (op == "select_model" || cserial == _pendingSelectSerial)
            {
                _modelSwitching = false;
                _modelSwitchError = "";
                _serverError = "";
                _rfMismatchStreak = 0;
                _lastMismatchRf = 0;
                if (reply["reset_flags"] is JsonValue rfv && rfv.TryGetValue(out int rf))
                {
                    ApplyResetFlags(rf);
                }
                else if (reply["model"]?["tokenizer"]?["reset_flags"] is JsonValue mrf && mrf.TryGetValue(out int mrfVal))
                {
                    ApplyResetFlags(mrfVal);
                }
                if (_shownState == ScanState.Ask && (_lastHash != 0 || _step > 0))
                {
                    _skipNextStepIncrement = true;
                }
                _lastHash = 0;
                _reply = null;
                _runPwin = null;
                _topBarWinRate.SetWinRate(null);
                _askedOpen = false;
                _askedHash = 0;
                _askedStep = -1;
                _prevAction = -1;
                _prevStepId = -1;
                _shownMapPeek = false;
                _nextScan = 0;
                Log.Info($"model switched -> file={_liveModelFile} char={_liveModelCharacter} mode={_liveSelectionMode} rf={_frames.CurrentResetFlags}");
            }
            SyncSettingsModelState();
            UpdateHeaderModel();
            UpdateMismatchWarning();
            ConnectionStatus(null);
            Render();
        }
    }

    private bool IsSevereCharacterMismatch()
    {
        if (!string.IsNullOrEmpty(_modelSwitchError))
        {
            return true;
        }
        if (!_client.Connected)
        {
            return false;
        }
        string runChar = CurrentRunCharacterId();
        string modelChar = _liveModelCharacter;
        return !string.IsNullOrEmpty(runChar)
            && !string.IsNullOrEmpty(modelChar)
            && !string.Equals(runChar, modelChar, StringComparison.OrdinalIgnoreCase);
    }

    private string? BuildMismatchWarning(out bool severe)
    {
        severe = false;
        bool zh = Labels.Chinese;
        string pausedNote = _autoPlay.Enabled
            ? (zh ? "（自动爬塔已暂停）" : Labels.Ko(" (Auto-Play paused)", " (자동 플레이 일시정지)"))
            : "";
        if (!string.IsNullOrEmpty(_modelSwitchError))
        {
            severe = true;
            return (zh ? $"⚠ 切换模型失败：{_modelSwitchError}" : Labels.Ko($"⚠ Model switch failed: {_modelSwitchError}", $"⚠ 모델 전환 실패: {_modelSwitchError}")) + pausedNote;
        }
        if (!_client.Connected)
        {
            return null;
        }
        string runChar = CurrentRunCharacterId();
        string modelChar = _liveModelCharacter;
        if (!string.IsNullOrEmpty(runChar) && !string.IsNullOrEmpty(modelChar)
            && !string.Equals(runChar, modelChar, StringComparison.OrdinalIgnoreCase))
        {
            severe = true;
            string runName = Labels.CharacterName(runChar);
            string modelName = Labels.CharacterName(modelChar);
            string fileNote = string.IsNullOrEmpty(_liveModelFile) ? _liveModelName : _liveModelFile;
            if (string.Equals(_liveSelectionMode, "manual", StringComparison.OrdinalIgnoreCase))
            {
                return (zh
                    ? $"⚠ 角色与模型不匹配：当前【{runName}】，已手动固定【{modelName}】模型（{fileNote}）— 请按 {_cfg.SettingsKey} 切回自动或更换模型"
                    : Labels.Ko($"⚠ Character/model mismatch: playing [{runName}] with pinned [{modelName}] model ({fileNote}) — press {_cfg.SettingsKey} to switch or restore Auto", $"⚠ 캐릭터와 모델 불일치: 현재 [{runName}], 수동 고정된 [{modelName}] 모델 ({fileNote}) — {_cfg.SettingsKey}로 모델을 바꾸거나 자동으로 되돌리세요")) + pausedNote;
            }
            if (!string.IsNullOrEmpty(_autoSwitchError))
            {
                return (zh
                    ? $"⚠ 自动切换【{runName}】模型失败：{_autoSwitchError}（当前仍使用【{modelName}】模型）"
                    : Labels.Ko($"⚠ Auto-switch for [{runName}] failed: {_autoSwitchError} (still using [{modelName}] model)", $"⚠ [{runName}] 모델 자동 전환 실패: {_autoSwitchError} (아직 [{modelName}] 모델 사용 중)")) + pausedNote;
            }
            return (zh
                ? $"⚠ 角色与模型不匹配：当前【{runName}】，模型目录未找到对应权重，当前使用【{modelName}】模型 — 请放入对应 .pt 或按 {_cfg.SettingsKey} 手动切换"
                : Labels.Ko($"⚠ Character/model mismatch: playing [{runName}], no matching .pt in models/ (using [{modelName}] model) — add {runName} .pt or press {_cfg.SettingsKey}", $"⚠ 캐릭터와 모델 불일치: 현재 [{runName}], 모델 폴더에 맞는 .pt 없음 ([{modelName}] 모델 사용 중) — {runName} .pt를 넣거나 {_cfg.SettingsKey}를 누르세요")) + pausedNote;
        }
        if (!string.IsNullOrEmpty(_autoSwitchError) && !string.IsNullOrEmpty(runChar))
        {
            severe = false;
            return zh
                ? $"⚠ 自动切换模型异常：{_autoSwitchError}"
                : Labels.Ko($"⚠ Auto-switch warning: {_autoSwitchError}", $"⚠ 모델 자동 전환 경고: {_autoSwitchError}");
        }
        if (_liveModelIsDread.HasValue
            && string.Equals(_liveSelectionMode, "manual", StringComparison.OrdinalIgnoreCase))
        {
            GameMode runMode = CurrentRunGameModeEnum();
            string fileNote = string.IsNullOrEmpty(_liveModelFile) ? _liveModelName : _liveModelFile;
            if (runMode == GameMode.Standard && _liveModelIsDread.Value)
            {
                severe = false;
                return zh
                    ? $"ℹ 当前为标准模式，已手动固定【恐惧】模型（{fileNote}）— 可按 {_cfg.SettingsKey} 切回自动匹配"
                    : Labels.Ko($"ℹ Standard run with pinned [Dread] model ({fileNote}) — press {_cfg.SettingsKey} to restore Auto", $"ℹ 일반 모드인데 공포용 모델을 고정해 둠 ({fileNote}): {_cfg.SettingsKey} 설정창에서 자동으로 되돌릴 수 있습니다");
            }
            if (runMode == GameMode.Dread && !_liveModelIsDread.Value)
            {
                severe = false;
                return zh
                    ? $"ℹ 当前为恐惧模式，已手动固定【标准】模型（{fileNote}）— 可按 {_cfg.SettingsKey} 切回自动匹配"
                    : Labels.Ko($"ℹ Dread run with pinned [Standard] model ({fileNote}) — press {_cfg.SettingsKey} to restore Auto", $"ℹ 공포 모드인데 일반용 모델을 고정해 둠 ({fileNote}): {_cfg.SettingsKey} 설정창에서 자동으로 되돌릴 수 있습니다");
            }
        }
        return null;
    }

    private void UpdateMismatchWarning()
    {
        string? warn = BuildMismatchWarning(out bool severe);
        _hud.SetWarning(warn, severe);
        SyncSettingsModelState(warn, severe);
    }

    private void SyncSettingsModelState()
    {
        string? warn = BuildMismatchWarning(out bool severe);
        SyncSettingsModelState(warn, severe);
    }

    private string CurrentProtocolTag()
    {
        SpireHost.Obs.Encoding.EncoderOptions o = _frames.Encoder.Options;
        if (o.Calc6r6Truth) return "Calc6r6";
        if (o.UseCalc6r5) return "Calc6r5";
        if (o.Calc6Truth) return "Calc6r4";
        if (o.Calc5Truth) return "Calc5";
        if (o.Calc4Truth) return "Calc4";
        if (o.PublicInputsV2 && o.Calc) return "Calc3";
        if (o.PublicInputsV2) return "PubV2";
        return o.Calc ? "Calc" : "";
    }

    private void SyncSettingsModelState(string? warn, bool severe)
    {
        if (!_client.Connected && _availableModels.Count == 0)
        {
            PopulateLocalFallbackModels();
        }
        string mode = _client.Connected
            ? _liveSelectionMode
            : (string.Equals(_cfg.SelectedModel, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : "manual");
        string selected = _client.Connected ? _liveSelectedModel : (_cfg.SelectedModel ?? "auto");
        _settings.SetModelState(
            _availableModels,
            mode,
            selected,
            _client.Connected ? (string.IsNullOrEmpty(_liveModelFile) ? _liveModelName : _liveModelFile) : "",
            _liveModelCharacter,
            CurrentRunCharacterId(),
            _modelSwitching,
            warn,
            severe,
            _liveModelVersion,
            _client.Connected ? CurrentProtocolTag() : null);
    }

    /// <summary>
    /// Each auto-play hotkey toggles its own scope: pressing it while that scope is active turns auto-play OFF,
    /// otherwise auto-play turns ON in (or switches to) that scope.
    /// </summary>
    private void ToggleAutoPlayScope(AutoPlayScope scope)
    {
        if (IsInMultiplayerRun())
        {
            _autoPlay.Enabled = false;
            _autoPlay.ResetPending();
            _autoPlayWarning = Labels.Chinese ? "多人对局已禁用自动爬塔" : Labels.Ko("Auto-Play is disabled in multiplayer", "멀티플레이에서는 자동 플레이를 쓸 수 없습니다");
            RefreshBackgroundGuard();
            _settings.RefreshFromConfig();
            ConnectionStatus(null);
            Render();
            return;
        }
        if (_autoPlay.Enabled && _autoPlay.Scope == scope)
        {
            _autoPlay.Enabled = false;
        }
        else
        {
            _autoPlay.Enabled = true;
            _autoPlay.Scope = scope;
        }
        _autoPlay.ResetPending();
        _autoPlayWarning = "";
        _autoPlayMismatchPaused = _autoPlay.Enabled && IsSevereCharacterMismatch();
        RefreshBackgroundGuard();
        Log.Info("hotkey auto-play -> " + (_autoPlay.Enabled ? "ON [" + _autoPlay.Scope + "]" : "OFF") + (_autoPlayMismatchPaused ? " (paused: mismatch)" : ""));
        _settings.RefreshFromConfig();
        ConnectionStatus(null);
        Render();
    }

    private string AutoBadgeText()
    {
        bool zh = Labels.Chinese;
        switch (_autoPlay.Scope)
        {
            case AutoPlayScope.CombatOnly:
                return _autoPlay.WaitingForPlayer
                    ? (zh ? "仅战斗自动(等待玩家)" : Labels.Ko("AUTO: COMBAT ONLY (your turn)", "자동: 전투만 (내 차례)"))
                    : (zh ? "仅战斗自动" : Labels.Ko("AUTO: COMBAT ONLY", "자동: 전투만"));
            case AutoPlayScope.NonCombatOnly:
                return _autoPlay.WaitingForPlayer
                    ? (zh ? "战斗手动(等待玩家)" : Labels.Ko("AUTO: NO COMBAT (your fight)", "자동: 전투 제외 (직접 전투)"))
                    : (zh ? "战斗手动" : Labels.Ko("AUTO: NO COMBAT", "자동: 전투 제외"));
            case AutoPlayScope.Custom:
                return _autoPlay.WaitingForPlayer
                    ? (zh ? "自定义自动(等待玩家)" : Labels.Ko("AUTO: CUSTOM (your turn)", "자동: 커스텀 (내 차례)"))
                    : (zh ? "自定义自动" : Labels.Ko("AUTO: CUSTOM", "자동: 커스텀"));
            default:
                return zh ? "自动运行" : Labels.Ko("AUTO", "자동 플레이");
        }
    }

    private void Keys()
    {
        bool h = KeyDown(_highlightKey);
        bool d = KeyDown(_detailKey);
        bool t = KeyDown(_toggleKey);
        bool a = KeyDown(_assistKey);
        bool ap = KeyDown(_autoplayKey);
        bool st = KeyDown(_settingsKey);
        bool co = KeyDown(_combatOnlyKey);
        bool nc = KeyDown(_nonCombatKey);
        bool cu = KeyDown(_customKey);

        // While a hotkey is being re-bound in Settings, key presses must not trigger any action.
        if (!_settings.SuppressHotkeys)
        {
            if (h && !_highlightDown)
            {
                _marks.Enabled = !_marks.Enabled;
                _cfg.HighlightEnabled = _marks.Enabled;
                _cfg.Save(_configPath);
                _lastMarked = -1;
                _settings.RefreshFromConfig();
                Render();
            }
            if (t && !_toggleDown)
            {
                _hud.Toggle();
                Render();
            }
            if (d && !_detailDown)
            {
                _hud.ToggleDetail();
                _cfg.HudMode = _hud.Mode;
                _cfg.Save(_configPath);
                Render();
            }
            if (a && !_assistDown && _cfg.AssistClickEnabled)
            {
                AssistTop();
            }
            if (ap && !_autoplayDown)
            {
                ToggleAutoPlayScope(AutoPlayScope.All);
            }
            if (co && !_combatOnlyDown)
            {
                ToggleAutoPlayScope(AutoPlayScope.CombatOnly);
            }
            if (nc && !_nonCombatDown)
            {
                ToggleAutoPlayScope(AutoPlayScope.NonCombatOnly);
            }
            if (cu && !_customDown)
            {
                ToggleAutoPlayScope(AutoPlayScope.Custom);
            }
            if (st && !_settingsDown)
            {
                _settings.Toggle();
            }
            for (int i = 0; i < _extraKeys.Length && i < _extraDown.Length; i++)
            {
                if (KeyDown(_extraKeys[i]) && !_extraDown[i])
                {
                    RunExtraKey(i);
                }
            }
        }
        for (int i = 0; i < _extraKeys.Length && i < _extraDown.Length; i++)
        {
            _extraDown[i] = KeyDown(_extraKeys[i]);
        }

        _highlightDown = h;
        _detailDown = d;
        _toggleDown = t;
        _assistDown = a;
        _autoplayDown = ap;
        _settingsDown = st;
        _combatOnlyDown = co;
        _nonCombatDown = nc;
        _customDown = cu;
    }

    public bool AssistTop()
    {
        JsonObject? reply = AskReply;
        Decision? d = AskDecision;
        if (reply == null || d == null || Assist == null)
        {
            return false;
        }
        if (reply["actions"] is not JsonArray acts || acts.Count == 0 || acts[0]?["row"] is not JsonValue rv || !rv.TryGetValue(out int row))
        {
            return false;
        }
        if (row < 0 || row >= d.Actions.Count)
        {
            return false;
        }
        _aiActed = true;
        Assist(d, row);
        return true;
    }

    private void ResetRunState()
    {
        AskDecision = null;
        _lastHash = 0;
        _shownSerial = -1;
        _reply = null;
        _runPwin = null;
        _choices.ResetRun();
        _feedback.Clear();
        _aiActed = false;
        _topBarWinRate.SetWinRate(null);
        _shownActions.Clear();
        _shownLabels.Clear();
        _shownPicked.Clear();
        _shownSelection = null;
        _shownAutoIndex = -1;
        _shownIsMultiplayer = false;
        _shownPlayerCount = 1;
        _ranked.Clear();
        _lastMarked = -1;
        _asked.Clear();
        _askedLabels.Clear();
        _askedOpen = false;
        _askedHash = 0;
        _askedStep = -1;
        _askedSelection = null;
        _askedReply = null;
        _prevAction = -1;
        _prevStepId = -1;
        _shownMapPeek = false;
        _step = 0;
        _autoSteps = 0;
        _skipNextStepIncrement = false;
        _serverError = "";
        _liveFrameCharacter = "";
        _rfMismatchStreak = 0;
        _lastMismatchRf = 0;
        InputLog.Events.Clear();
    }

    private void Step(double nowMs)
    {
        ScanGeneration++;
        ScanResult r = _scanner.Scan();
        LastScan = r;
        if (r.State is ScanState.NoRun or ScanState.Multiplayer)
        {
            ResetRunState();
            _shownState = r.State;
            if (r.State == ScanState.Multiplayer)
            {
                _hud.SetStatus(Labels.Chinese ? "多人对局：暂不支持" : Labels.Ko("multiplayer run: not supported", "멀티플레이는 지원하지 않습니다"));
                _hud.SetQuickActions(null);
            }
            else if (!_client.Connected)
            {
                ConnectionStatus(null);
            }
            else
            {
                UpdateHeaderModel();
                string readyText = Labels.Chinese ? "本地 AI 已就绪 · 等待对局开始" : Labels.Ko("AI server ready · waiting for a run", "AI 서버 준비됨 · 게임 시작 대기 중");
                _hud.SetStatus(!string.IsNullOrEmpty(_autoPlayWarning) ? _autoPlayWarning : readyText);
                _hud.SetQuickActions(null);
            }
            _hud.SetContext("");
            _hud.ClearRows();
            _hud.SetMetrics(null, null, null, null, null);
            _marks.Clear();
            UpdateMismatchWarning();
            return;
        }
        if (r.State == ScanState.Busy)
        {
            AskDecision = null;
            _marks.Clear();
            _lastMarked = -1;
            ConnectionStatus(Labels.Chinese ? "等待中 · " + BusyText(r.Note) : Labels.Korean ? "대기 중 · " + BusyTextKo(r.Note) : "waiting · " + r.Note);
            UpdateMismatchWarning();
            return;
        }
        Decision d = r.Decision;
        int episode = _scanner.Episode;
        if (episode != _lastEpisode)
        {
            _lastEpisode = episode;
            ResetRunState();
            _autoPlayWarning = "";
        }
        bool isMapPeek = r.State == ScanState.Ask
            && d.Kind == DecisionKind.Map
            && (r.MapPeek || (_askedOpen && _askedKind != DecisionKind.Map && InputLog.Events.Count == 0));
        long t0 = Stopwatch.GetTimestamp();
        int encodedStep = (_skipNextStepIncrement && r.State == ScanState.Ask && !isMapPeek && _step > 0) ? _step : _step + 1;
        Player? soloPlayer = r.IsMultiplayer ? r.TargetPlayer : null;
        byte[] frame = _frames.Encode(d, episode, encodedStep, _autoSteps, soloPlayer);
        _encodeMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        ulong hash = FrameSource.ContentHash(frame);
        AskDecision = r.State == ScanState.Ask ? d : null;
        if (hash == _lastHash)
        {
            if (_askedOpen && _shownState == ScanState.Ask && !_shownMapPeek && InputLog.Events.Count > 0)
            {
                InputLog.PruneUnmatched(_asked);
            }
            ConnectionStatus(null);
            UpdateMismatchWarning();
            if (!_settings.Visible && _lastMarked < 0 && ((_shownSerial == _serial && _reply != null) || _shownState == ScanState.Auto))
            {
                Render();
            }
            return;
        }
        bool uiConfirmHold = r.State == ScanState.Auto && r.UiOnly;
        bool returnToAsked = r.State == ScanState.Ask && !isMapPeek && _askedOpen && hash == _askedHash && InputLog.Events.Count == 0;
        bool holdAsked = uiConfirmHold || isMapPeek || returnToAsked;
        if (returnToAsked && _askedStep > 0 && encodedStep != _askedStep)
        {
            frame = _frames.Encode(d, episode, _askedStep, _autoSteps);
        }
        _lastHash = hash;
        _serverError = "";
        if (!holdAsked)
        {
            ResolvePrevious(r);
        }
        _shownState = r.State;
        _shownKind = d.Kind;
        _shownMapPeek = isMapPeek;
        _shownIsMultiplayer = r.IsMultiplayer;
        _shownPlayerCount = r.PlayerCount;
        _shownActions.Clear();
        _shownActions.AddRange(d.Actions);
        _shownAutoIndex = r.AutoIndex;
        _shownSelection = d.Kind == DecisionKind.CardSelect ? r.Selection : null;
        _shownSelKind = d.Context is CardSelectContext scx ? scx.Kind : CardSelectKind.Unknown;
        _shownPicked.Clear();
        if (d.Context is CardSelectContext scx2)
        {
            _shownPicked.AddRange(scx2.Picked);
        }
        _lastMarked = -1;
        _shownLabels.Clear();
        for (int i = 0; i < d.Actions.Count; i++)
        {
            _shownLabels.Add(Labels.Of(d, i));
        }
        _contextLine = ContextLine(d, r);
        _reply = null;
        Request req = new Request { Serial = ++_serial, Frame = frame };
        req.Header["op"] = "infer";
        req.Header["id"] = _serial;
        req.Header["game"] = r.IsMultiplayer && r.TargetPlayer != null
            ? _session + "-" + episode + "-p" + r.TargetPlayer.NetId
            : _session + "-" + episode;
        req.Header["reset_flags"] = _frames.CurrentResetFlags;
        string runGameMode = CurrentRunGameMode();
        if (!string.IsNullOrEmpty(runGameMode))
        {
            req.Header["game_mode"] = runGameMode;
        }
        bool advanceAsk = r.State == ScanState.Ask && !isMapPeek && !returnToAsked;
        int loggedPrev = advanceAsk ? _prevAction : -1;
        if (advanceAsk)
        {
            if (_skipNextStepIncrement && _step > 0)
            {
                _skipNextStepIncrement = false;
            }
            else
            {
                _step++;
                _skipNextStepIncrement = false;
            }
            req.Header["prev_action"] = _prevAction;
            if (_prevStepId >= 0)
            {
                req.Header["prev_step_id"] = _prevStepId;
            }
            req.Header["peek"] = false;
            _autoSteps = 0;
            _asked.Clear();
            _asked.AddRange(d.Actions);
            _askedLabels.Clear();
            _askedLabels.AddRange(_shownLabels);
            _askedKind = d.Kind;
            _askedSelection = r.Selection;
            _askedPicked = r.Selection != null ? (int[])r.Selection.Context.OptionPicked.Clone() : Array.Empty<int>();
            _askedHash = hash;
            _askedStep = _step;
            _askedOpen = true;
            _askedReply = null;
            _prevAction = -1;
            _aiActed = false;
            RunState? askedRun = RunManager.Instance.DebugOnlyGetState();
            _askedAct = askedRun == null ? 0 : askedRun.CurrentActIndex + 1;
            _askedFloor = askedRun == null ? 0 : askedRun.TotalFloor;
            _prevStepId = -1;
        }
        else
        {
            if (r.State == ScanState.Auto && !r.UiOnly)
            {
                _autoSteps++;
            }
            req.Header["prev_action"] = -1;
            req.Header["peek"] = true;
        }
        if (_cfg.DumpFrames)
        {
            string dir = Path.Combine(Log.Dir, "frames", _session + "-" + episode);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{_serial:D5}-{d.Kind}{(r.State == ScanState.Auto ? "-auto" : "")}.bin"), frame);
        }
        _client.Post(req);
        Log.Info($"decision #{_serial} {r.State} {d.Kind} actions={d.Actions.Count} prev={loggedPrev} peek={!advanceAsk} encode={_encodeMs:0.00}ms bytes={frame.Length}");
        ConnectionStatus(null);
        Render();
        _ = nowMs;
    }

    private void ResolvePrevious(ScanResult now)
    {
        if (!_askedOpen)
        {
            InputLog.Events.Clear();
            return;
        }
        int resolvedStep = _askedStep;
        _askedOpen = false;
        _askedHash = 0;
        _askedStep = -1;
        int action = _askedKind == DecisionKind.CardSelect && _askedSelection != null
            ? SelectionStep(now)
            : InputLog.Match(_asked, InputLog.Events);
        InputLog.Events.Clear();
        _prevAction = action;
        _lastChoiceDiffered = false;
        _lastChoiceMine = false;
        _lastChoiceProb = null;
        _lastChoiceTopProb = null;
        _lastChoicePassed = SwingVerdict.PassedNothing;
        try
        {
            if (!_aiActed && WasRealChoice() && action >= 0 && action < _askedLabels.Count && _askedReply?["actions"] is JsonArray topActs && topActs.Count > 0)
            {
                _lastChoiceMine = true;
                _lastChoiceKind = _askedKind;
                _lastChoiceEndTurn = action < _asked.Count && _asked[action].Verb == Verb.EndTurn;
                _lastChoiceAncient = _askedKind == DecisionKind.Event && AskedRelicOffer();
                foreach (JsonNode? n in topActs)
                {
                    if (n != null && (int)n["row"]! == action)
                    {
                        _lastChoiceProb = Num(n["prob"]);
                        break;
                    }
                }
                int top = (int)topActs[0]!["row"]!;
                _lastChoiceTopProb = Num(topActs[0]!["prob"]);
                _lastChoicePassed = PassedKind(action, top);
                _lastChoiceDiffered = top >= 0 && top < _askedLabels.Count && top != action
                    && !string.Equals(_askedLabels[top], _askedLabels[action], StringComparison.Ordinal);
            }
            RecordManualChoice(action);
            RecordFeedback(action);
        }
        catch (Exception e)
        {
            Log.Warn("choice record failed: " + e.Message);
        }
        _prevStepId = action >= 0 ? resolvedStep : -1;
        if (_cfg.LogDecisions)
        {
            DecisionLog(action);
        }
    }

    /// <summary>Picture for a feedback card: card art or relic icon when the option is one, else null.</summary>
    private static readonly Dictionary<string, Texture2D?> IconCache = new Dictionary<string, Texture2D?>(StringComparer.Ordinal);

    private static Texture2D? LoadIcon(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        if (IconCache.TryGetValue(path, out Texture2D? cached) && (cached == null || GodotObject.IsInstanceValid(cached)))
        {
            return cached;
        }
        Texture2D? tex = null;
        try
        {
            tex = ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null;
        }
        catch
        {
            tex = null;
        }
        IconCache[path] = tex;
        return tex;
    }

    /// <summary>The room-type icon the map itself draws for this node (taken from the open map screen).</summary>
    private static Texture2D? MapPointIcon(MegaCrit.Sts2.Core.Map.MapPoint mp)
    {
        MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen? map = MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.Instance;
        if (map == null || !GodotObject.IsInstanceValid(map))
        {
            return null;
        }
        foreach (MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint n in SpireAdvisor.Game.Assist.FindAll<MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint>(map))
        {
            if (!GodotObject.IsInstanceValid(n) || n.Point != mp)
            {
                continue;
            }
            TextureRect? rect = n switch
            {
                MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint nn => nn._icon,
                MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint an => an._icon,
                MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint bn => bn._placeholderImage,
                _ => null,
            };
            return rect != null && GodotObject.IsInstanceValid(rect) ? rect.Texture : null;
        }
        return null;
    }

    private static Texture2D? OptionImage(List<LegalAction>? d, int row)
    {
        try
        {
            if (d == null || row < 0 || row >= d.Count)
            {
                return null;
            }
            GameRef src = d[row].Source;
            switch (src.Kind)
            {
                case RefKind.Card:
                    return src.Card.Portrait;
                case RefKind.TreasureRelic:
                    return src.Relic.Icon;
                case RefKind.Bundle:
                    return src.Object is IReadOnlyList<CardModel> cards && cards.Count > 0 ? cards[0].Portrait : null;
                case RefKind.Reward:
                    if (src.Object is MegaCrit.Sts2.Core.Rewards.PotionReward pr && pr.Potion != null)
                    {
                        return pr.Potion.Image;
                    }
                    if (src.Object is MegaCrit.Sts2.Core.Rewards.RelicReward rr && rr.Relic != null)
                    {
                        return rr.Relic.Icon;
                    }
                    // Gold, card reward, card removal / upgrade: the icon the rewards screen itself shows.
                    return src.Object is MegaCrit.Sts2.Core.Rewards.Reward rw ? LoadIcon(rw.IconPath) : null;
                case RefKind.RestOption:
                    return src.RestOption.Icon;
                case RefKind.EventOption:
                    return src.EventOption.Relic?.Icon;
                case RefKind.ShopEntry:
                    return src.Object switch
                    {
                        MegaCrit.Sts2.Core.Entities.Merchant.MerchantCardEntry ce when ce.CreationResult != null => ce.CreationResult.Card.Portrait,
                        MegaCrit.Sts2.Core.Entities.Merchant.MerchantRelicEntry re when re.Model != null => re.Model.Icon,
                        MegaCrit.Sts2.Core.Entities.Merchant.MerchantPotionEntry pe when pe.Model != null => pe.Model.Image,
                        _ => null,
                    };
                case RefKind.MapPoint:
                    return MapPointIcon(src.MapPoint);
                case RefKind.PotionSlot:
                {
                    IReadOnlyList<PotionModel?> slots = src.PotionOwner.PotionSlots;
                    return src.Index >= 0 && src.Index < slots.Count ? slots[src.Index]?.Image : null;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    /// <summary>Stores the resolved decision (options, percentages, what was picked) for the Feedback window.</summary>
    /// <summary>An event screen where the options are relics to pick from (an Ancient's offer).</summary>
    private bool _lastChoiceAncient;

    private bool AskedRelicOffer()
    {
        int relics = 0;
        foreach (LegalAction a in _asked)
        {
            try
            {
                if (a.Source.Kind == RefKind.EventOption && a.Source.EventOption.Relic != null)
                {
                    relics++;
                }
            }
            catch
            {
            }
        }
        return relics >= 2;
    }

    private void RecordFeedback(int action)
    {
        // Only the player's own decisions are worth reviewing; anything the AI clicked is left out.
        if (_aiActed || !WasRealChoice() || action < 0 || action >= _askedLabels.Count || _askedReply?["actions"] is not JsonArray acts || acts.Count == 0)
        {
            return;
        }
        bool wanted = _askedKind switch
        {
            DecisionKind.Combat => _cfg.FeedbackCombat,
            DecisionKind.Map => _cfg.FeedbackMap,
            DecisionKind.CardReward or DecisionKind.CardSelect or DecisionKind.Bundle => _cfg.FeedbackCard,
            DecisionKind.Reward or DecisionKind.Treasure => _cfg.FeedbackRelic,
            DecisionKind.Event when AskedRelicOffer() => _cfg.FeedbackAncient || _cfg.FeedbackOther,
            DecisionKind.Shop => _cfg.FeedbackShop,
            _ => _cfg.FeedbackOther,
        };
        if (!wanted)
        {
            return;
        }
        FeedbackEntry entry = new FeedbackEntry
        {
            Kind = Labels.Kind(_askedKind),
            VerdictNoun = VerdictNoun(_askedKind, _askedKind == DecisionKind.Event && AskedRelicOffer()),
            EndTurn = action < _asked.Count && _asked[action].Verb == Verb.EndTurn,
            AdviceShown = AdviceOnScreen(),
            Passed = PassedKind(action, (int)acts[0]!["row"]!),
            Act = _askedAct,
            Floor = _askedFloor,
            ByAi = _aiActed,
            PwinBefore = Num(_askedReply["pwin"]),
        };
        bool first = true, sawChosen = false;
        foreach (JsonNode? n in acts)
        {
            if (n == null)
            {
                continue;
            }
            int row = (int)n["row"]!;
            if (row < 0 || row >= _askedLabels.Count)
            {
                continue;
            }
            entry.Options.Add(new FeedbackOption
            {
                Label = _askedLabels[row],
                Prob = Num(n["prob"]),
                Image = OptionImage(_asked, row),
                Chosen = row == action,
                AiTop = first,
            });
            sawChosen |= row == action;
            first = false;
        }
        if (!sawChosen)
        {
            entry.Options.Add(new FeedbackOption { Label = _askedLabels[action], Image = OptionImage(_asked, action), Chosen = true });
        }
        _feedback.Add(entry);
    }

    /// <summary>Compares a decision the player made by hand with the advisor's top recommendation.</summary>
    private void RecordManualChoice(int action)
    {
        if (!_cfg.ChoiceLogEnabled || _aiActed || action < 0 || action >= _askedLabels.Count)
        {
            return;
        }
        if (_askedReply?["actions"] is not JsonArray acts || acts.Count == 0)
        {
            return;
        }
        int topRow = (int)acts[0]!["row"]!;
        if (topRow < 0 || topRow >= _askedLabels.Count)
        {
            return;
        }
        double? aiProb = Num(acts[0]!["prob"]);
        double? myProb = null;
        foreach (JsonNode? n in acts)
        {
            if (n != null && (int)n["row"]! == action)
            {
                myProb = Num(n["prob"]);
                break;
            }
        }
        string mine = _askedLabels[action];
        string ai = _askedLabels[topRow];
        // Duplicate cards are separate rows with the same label: picking either copy agrees with the AI.
        bool agree = action == topRow || string.Equals(mine, ai, StringComparison.Ordinal);
        _choices.Record(_session + "-" + _lastEpisode, _askedAct, _askedFloor, Labels.Kind(_askedKind), mine, ai, agree,
            myProb, aiProb, Num(_askedReply["pwin"]));
    }

    private int SelectionStep(ScanResult now)
    {
        CardSelectBuilder sel = _askedSelection!;
        if (now.Selection != null && ReferenceEquals(now.Selection.Prompt, sel.Prompt))
        {
            int[] picked = now.Selection.Context.OptionPicked;
            int changed = -1;
            for (int i = 0; i < picked.Length; i++)
            {
                int diff = picked[i] - _askedPicked[i];
                if (diff == 0)
                {
                    continue;
                }
                if (diff != 1 || changed >= 0)
                {
                    return -1;
                }
                changed = i;
            }
            return changed < 0 ? -1 : FindAsked(Verb.SelectCard, changed);
        }
        if (sel.Prompt.Task == null || !sel.Prompt.Task.IsCompletedSuccessfully)
        {
            return -1;
        }
        int before = 0;
        foreach (int c in _askedPicked)
        {
            before += c;
        }
        object? result = sel.Prompt.Task.GetType().GetProperty("Result")!.GetValue(sel.Prompt.Task);
        List<CardModel> final = result switch
        {
            CardModel one => new List<CardModel> { one },
            IEnumerable<CardModel> many => new List<CardModel>(many),
            _ => new List<CardModel>(),
        };
        if (final.Count == 0)
        {
            int skip = FindAsked(Verb.Skip, -1);
            return skip >= 0 ? skip : FindAsked(Verb.Cancel, -1);
        }
        if (final.Count == before)
        {
            return FindAsked(Verb.ConfirmSelection, -1);
        }
        if (final.Count == before + 1)
        {
            foreach (CardModel c in final)
            {
                int o = sel.OrdinalOf(c);
                if (o >= 0 && _askedPicked[o] < CountIn(final, sel, o))
                {
                    return FindAsked(Verb.SelectCard, o);
                }
            }
        }
        return -1;
    }

    private static int CountIn(List<CardModel> cards, CardSelectBuilder sel, int ordinal)
    {
        int n = 0;
        foreach (CardModel c in cards)
        {
            if (sel.OrdinalOf(c) == ordinal)
            {
                n++;
            }
        }
        return n;
    }

    private int FindAsked(Verb verb, int sourceIndex)
    {
        for (int i = 0; i < _asked.Count; i++)
        {
            if (_asked[i].Verb == verb && (sourceIndex < 0 || _asked[i].Source.Index == sourceIndex))
            {
                return i;
            }
        }
        return -1;
    }

    private void DecisionLog(int action)
    {
        JsonObject? reply = _askedReply;
        JsonArray top = new JsonArray();
        if (reply?["actions"] is JsonArray acts)
        {
            for (int i = 0; i < Math.Min(3, acts.Count); i++)
            {
                int row = (int)acts[i]!["row"]!;
                top.Add(new JsonObject { ["row"] = row, ["label"] = row < _askedLabels.Count ? _askedLabels[row] : "?", ["prob"] = (double)acts[i]!["prob"]! });
            }
        }
        JsonObject line = new JsonObject
        {
            ["t"] = DateTime.Now.ToString("o"),
            ["game"] = _session + "-" + _lastEpisode,
            ["step"] = _step,
            ["kind"] = _askedKind.ToString(),
            ["pwin"] = reply?["pwin"]?.DeepClone(),
            ["ux_guard_event"] = reply?["ux_guard_event"]?.DeepClone(),
            ["top3"] = top,
            ["chosen"] = action,
            ["chosen_label"] = action >= 0 && action < _askedLabels.Count ? _askedLabels[action] : null,
            ["agrees"] = top.Count > 0 && action >= 0 && (int)top[0]!["row"]! == action,
        };
        File.AppendAllText(Path.Combine(Log.Dir, "decisions-" + DateTime.Now.ToString("yyyyMMdd") + ".jsonl"), line.ToJsonString() + "\n");
    }

    // ---- Map focus: keep only the recommended next node / the recommended route to the boss bright ----
    private readonly MapFocus _mapFocus = new MapFocus();
    private readonly List<MapPoint> _route = new List<MapPoint>();
    private List<MapPoint> _routeChildren = new List<MapPoint>();
    private long _routeSerial = 1_000_000_000;
    private long _routePending;
    private long _focusSig = -1;
    private double _routeSentMs;
    private bool _routeDone;
    private bool _routeDirty;

    private static List<MapPoint> NextMapPoints(ActMap map, MapPoint from)
    {
        List<MapPoint> next = new List<MapPoint>();
        if (map.SecondBossMapPoint != null && ReferenceEquals(from, map.SecondBossMapPoint))
        {
            return next;
        }
        if (ReferenceEquals(from, map.BossMapPoint))
        {
            if (map.SecondBossMapPoint != null)
            {
                next.Add(map.SecondBossMapPoint);
            }
            return next;
        }
        if (from.coord.row >= map.GetRowCount() - 1)
        {
            next.Add(map.BossMapPoint);
            return next;
        }
        foreach (MapPoint c in from.Children)
        {
            next.Add(c);
        }
        next.Sort(static (a, b) => a.coord.row != b.coord.row ? a.coord.row.CompareTo(b.coord.row) : a.coord.col.CompareTo(b.coord.col));
        return next;
    }

    private void UpdateMapFocus(double now)
    {
        try
        {
            Decision? d = AskDecision;
            // the route look-ahead encodes plain single-seat frames; in multiplayer only the next node is shown
            bool routeOn = _cfg.MapRouteEnabled && !IsInMultiplayerRun();
            bool wanted = _cfg.MapOnlyRecommended || _cfg.MapRouteEnabled;
            MapPoint? top = null;
            if (wanted && d != null && d.Kind == DecisionKind.Map && d.Context is MapContext && _shownSerial == _serial
                && _reply?["actions"] is JsonArray acts && acts.Count > 0 && acts[0]?["row"] is JsonValue rv
                && rv.TryGetValue(out int row) && row >= 0 && row < d.Actions.Count)
            {
                top = d.Actions[row].Source.MapPoint;
            }
            if (top == null || d == null || d.Context is not MapContext mc)
            {
                _focusSig = -1;
                _routePending = 0;
                _mapFocus.Set(null);
                _mapFocus.Update(now);
                return;
            }
            long sig = _serial * 4 + (_cfg.MapOnlyRecommended ? 1 : 0) + (routeOn ? 2 : 0);
            if (sig != _focusSig)
            {
                _focusSig = sig;
                _route.Clear();
                _route.Add(top);
                _routePending = 0;
                _routeDone = !routeOn;
                _routeDirty = true;
            }
            if (!_routeDone)
            {
                AdvanceRoute(now, d, mc.Map);
            }
            if (_routeDirty)
            {
                _routeDirty = false;
                HashSet<MapPoint> dim = new HashSet<MapPoint>();
                foreach (MapPoint t in mc.Travelable)
                {
                    if (!ReferenceEquals(t, _route[0]))
                    {
                        dim.Add(t);
                    }
                }
                if (routeOn && _route.Count > 1)
                {
                    int firstRow = _route[0].coord.row;
                    int lastRow = _route[_route.Count - 1].coord.row;
                    HashSet<MapPoint> keep = new HashSet<MapPoint>(_route);
                    foreach (MapPoint p in mc.Map.GetAllMapPoints())
                    {
                        if (p.coord.row > firstRow && p.coord.row <= lastRow && !keep.Contains(p))
                        {
                            dim.Add(p);
                        }
                    }
                }
                _mapFocus.Set(dim);
            }
            _mapFocus.Update(now);
        }
        catch (Exception e)
        {
            Log.Warn("map focus skipped: " + e.Message);
            _routeDone = true;
            _routePending = 0;
            _mapFocus.Set(null);
        }
    }

    private void AdvanceRoute(double now, Decision live, ActMap map)
    {
        if (_routePending != 0)
        {
            if (now - _routeSentMs < 3000)
            {
                return;
            }
            _routePending = 0;
        }
        for (int guard = 0; guard < 64; guard++)
        {
            List<MapPoint> next = NextMapPoints(map, _route[_route.Count - 1]);
            if (next.Count == 0)
            {
                _routeDone = true;
                _routeDirty = true;
                Log.Info("map route: " + _route.Count + " nodes to the boss");
                return;
            }
            if (next.Count == 1)
            {
                _route.Add(next[0]);
                _routeDirty = true;
                continue;
            }
            // Ask the model, without touching its game state (peek), what it would pick standing on that node.
            // The run state in the frame (deck, HP, gold, floor) is today's, so later rows are only a rough guide.
            if (!_client.Connected || _reply == null || _shownSerial != _serial)
            {
                return;
            }
            MapContext ctx = new MapContext { Map = map, SimVisited = new List<MapCoord>() };
            foreach (MapPoint r in _route)
            {
                ctx.SimVisited.Add(r.coord);
            }
            ctx.Travelable.AddRange(next);
            Decision fd = new Decision();
            fd.Reset(DecisionKind.Map, null, actingSeat: 0, context: ctx);
            fd.Episode = live.Episode;
            foreach (MapPoint c in next)
            {
                fd.Add(Verb.Travel, 0, GameRef.OfMapPoint(c));
            }
            int episode = _scanner.Episode;
            byte[] frame = _frames.Encode(fd, episode, _step + 1, 0);
            Request req = new Request { Serial = ++_routeSerial, Frame = frame };
            req.Header["op"] = "infer";
            req.Header["id"] = req.Serial;
            req.Header["game"] = _session + "-" + episode;
            req.Header["reset_flags"] = _frames.CurrentResetFlags;
            string routeGameMode = CurrentRunGameMode();
            if (!string.IsNullOrEmpty(routeGameMode))
            {
                req.Header["game_mode"] = routeGameMode;
            }
            req.Header["prev_action"] = -1;
            req.Header["peek"] = true;
            _routeChildren = next;
            _routePending = req.Serial;
            _routeSentMs = now;
            _client.Post(req);
            return;
        }
        _routeDone = true;
    }

    private void OnRouteReply(JsonObject reply)
    {
        _routePending = 0;
        if (_routeDone || _route.Count == 0)
        {
            return;
        }
        if (reply["ok"]?.GetValue<bool>() == true && reply["actions"] is JsonArray acts && acts.Count > 0
            && acts[0]?["row"] is JsonValue rv && rv.TryGetValue(out int row) && row >= 0 && row < _routeChildren.Count)
        {
            _route.Add(_routeChildren[row]);
            _routeDirty = true;
        }
        else
        {
            _routeDone = true;
            Log.Info("map route stopped: " + ((string?)reply["error"] ?? "no usable reply"));
        }
    }

    private void PollReply()
    {
        JsonObject? reply = _client.TakeReply(out long serial);
        if (reply == null)
        {
            return;
        }
        // Always sync model metadata and reset_flags even if a newer scan superseded this serial,
        // so a slow auto-switch / reset_flags_mismatch negotiation is never dropped.
        ApplyModelMetaFromReply(reply, isFullHello: false);
        if (reply["reset_flags"] is JsonValue rfv && rfv.TryGetValue(out int rf))
        {
            bool changed = ApplyResetFlags(rf);
            if (reply["ok"]?.GetValue<bool>() != true && string.Equals((string?)reply["error"], "reset_flags_mismatch", StringComparison.Ordinal))
            {
                if (changed)
                {
                    _rfMismatchStreak = 0;
                    _lastMismatchRf = rf;
                }
                else
                {
                    if (_lastMismatchRf == rf)
                    {
                        _rfMismatchStreak++;
                    }
                    else
                    {
                        _lastMismatchRf = rf;
                        _rfMismatchStreak = 1;
                    }
                    if (_rfMismatchStreak >= 2)
                    {
                        _shownSerial = serial;
                        _reply = null;
                        _serverError = Labels.Chinese
                            ? $"观测协议不匹配 (reset_flags={rf})：请确认 SpireAdvisor Mod 与本地推理服务已同步更新到同一版本"
                            : Labels.Ko($"Frame schema mismatch (reset_flags={rf}): ensure SpireAdvisor mod and inference server are updated to the same version", $"프레임 형식 불일치 (reset_flags={rf}): SpireAdvisor 모드와 추론 서버를 같은 버전으로 맞추세요");
                        UpdateHeaderModel();
                        UpdateMismatchWarning();
                        ConnectionStatus(null);
                        Render();
                        return;
                    }
                    _lastHash = 0;
                    _reply = null;
                    _askedOpen = false;
                    _askedHash = 0;
                    _askedStep = -1;
                    _prevAction = -1;
                    _prevStepId = -1;
                    _shownMapPeek = false;
                }
                _serverError = "";
                if (_shownState == ScanState.Ask && _step > 0)
                {
                    _skipNextStepIncrement = true;
                }
                _nextScan = 0;
                UpdateHeaderModel();
                UpdateMismatchWarning();
                return;
            }
        }
        if (_routePending != 0 && serial == _routePending)
        {
            OnRouteReply(reply);
            return;
        }
        if (serial != _serial)
        {
            return;
        }
        if (reply["ok"]?.GetValue<bool>() != true)
        {
            _shownSerial = serial;
            _reply = null;
            _serverError = (Labels.Chinese ? "推理服务报错: " : Labels.Ko("server error: ", "서버 오류: ")) + (string?)reply["error"];
            UpdateHeaderModel();
            UpdateMismatchWarning();
            ConnectionStatus(null);
            Render();
            return;
        }
        _rfMismatchStreak = 0;
        _lastMismatchRf = 0;
        _serverError = "";
        _shownSerial = serial;
        _reply = reply;
        if (_shownState == ScanState.Ask && !_shownMapPeek)
        {
            _askedReply = reply;
        }
        ConnectionStatus(null);
        Render();
    }

    private void ConnectionStatus(string? busy)
    {
        if (_client.Connected)
        {
            _hud.SetQuickActions(null);
            string? status = busy;
            if (string.IsNullOrEmpty(status))
            {
                bool waitingInfer = _shownState is ScanState.Ask or ScanState.Auto && (_shownSerial != _serial || _reply == null);
                status = !string.IsNullOrEmpty(_serverError) ? _serverError
                    : _modelSwitching ? (Labels.Chinese ? "⏳ 正在切换并加载模型…" : Labels.Ko("⏳ Switching & loading model…", "⏳ 모델 전환·불러오는 중…"))
                    : waitingInfer ? (Labels.Chinese ? "⏳ 正在推理 / 切换模型…" : Labels.Ko("⏳ Thinking / switching model…", "⏳ 계산 중 / 모델 전환 중…"))
                    : _autoPlayMismatchPaused ? (Labels.Chinese ? "⏸ 自动爬塔已暂停：角色与模型不匹配（切换匹配模型后自动恢复）" : Labels.Ko("⏸ Auto-Play paused: character/model mismatch (resumes once matched)", "⏸ 자동 플레이 일시정지: 캐릭터와 모델 불일치 (맞는 모델이 되면 재개)"))
                    : !string.IsNullOrEmpty(_autoPlayWarning) ? _autoPlayWarning
                    : null;
            }
            _hud.SetStatus(status);
            return;
        }

        bool zh = Labels.Chinese;
        ManagedServer? srv = _server;
        if (srv == null)
        {
            _hud.SetQuickActions(null);
            _hud.SetStatus((zh ? "未连接推理服务（自动重连中）" : Labels.Ko("inference server not connected (retrying) ", "아직 AI와 연결되지 않았습니다. 자동으로 계속 시도하고 있습니다. 연결 주소: ")) + _cfg.ServerHost + ":" + _client.Port);
            return;
        }

        switch (srv.State)
        {
            case ManagedServerState.WaitingForModels:
                _hud.SetStatus(zh
                    ? "未找到模型权重 (.pt)：请从 GitHub 下载角色权重放入 models 目录（放好后几秒内自动启动，无需重启游戏）"
                    : Labels.Ko("No .pt model weights found: download weights from GitHub into the models folder (auto-starts in seconds, no restart needed)", "AI가 추천을 만드는 데 필요한 모델 파일(.pt)이 없습니다. '모델 내려받기'를 눌러 파일을 받은 뒤, '모델 폴더 열기'로 연 폴더에 넣어 주세요. 게임을 다시 켜지 않아도 몇 초 안에 AI가 시작됩니다."));
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "📂 打开模型目录" : Labels.Ko("📂 Open Models Folder", "📂 모델 폴더 열기"), srv.OpenModelsFolder),
                    (zh ? "🌐 下载模型" : Labels.Ko("🌐 Download Models", "🌐 모델 내려받기"), srv.OpenDownloadPage),
                });
                break;

            case ManagedServerState.InstallingPython:
                _hud.SetStatus(zh
                    ? "首次启动：未检测到本机 Python，正在自动下载绿色便携版 Python 3.11（仅约 11 MB，免安装不改系统）…"
                    : Labels.Ko("First-time setup: downloading portable Python 3.11 (~11 MB, isolated, no system install)…", "AI를 실행하는 데 필요한 Python을 내려받고 있습니다(약 11MB). 처음 한 번만 모드 전용 폴더에 저장하고, 컴퓨터에 따로 설치하지 않습니다. 기다리는 동안 게임을 계속하셔도 됩니다."));
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "📄 查看进度日志" : Labels.Ko("📄 View Setup Log", "📄 준비 기록 보기"), srv.OpenLogFile),
                });
                break;

            case ManagedServerState.CreatingVenv:
                _hud.SetStatus(zh
                    ? "首次启动：正在自动创建独立 Python 虚拟环境，请稍候…"
                    : Labels.Ko("First-time setup: creating isolated Python environment…", "이 모드만 쓰는 전용 공간을 만들고 있습니다. 처음 한 번만 하는 작업이니 잠시만 기다려 주세요."));
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "📄 查看进度日志" : Labels.Ko("📄 View Setup Log", "📄 준비 기록 보기"), srv.OpenLogFile),
                });
                break;

            case ManagedServerState.InstallingDeps:
                {
                    // The bootstrap script reports progress in Chinese: show that line only in the Chinese UI.
                    string prog = zh || !HasHan(srv.Detail) ? srv.Detail : "";
                    _hud.SetStatus(string.IsNullOrEmpty(prog)
                        ? (zh
                            ? "首次启动：正在安装 PyTorch / NumPy（自动测速选源，仅首次需 1~3 分钟）…"
                            : Labels.Ko("First-time setup: installing PyTorch / NumPy (auto-selecting fastest mirror)…", "AI 계산에 필요한 PyTorch를 내려받고 있습니다. 처음 한 번만 받는 큰 파일이라 인터넷 속도에 따라 몇 분 걸려도 정상입니다. 게임을 계속하다 보면 준비가 끝나고 추천이 자동으로 나타납니다."))
                        : (zh
                            ? $"首次启动：{prog}"
                            : Labels.Ko($"First-time setup: {prog}", $"처음 한 번만 하는 준비 중입니다: {prog}")));
                    _hud.SetQuickActions(new (string, Action)[]
                    {
                        (zh ? "📄 查看进度日志" : Labels.Ko("📄 View Setup Log", "📄 준비 기록 보기"), srv.OpenLogFile),
                    });
                    break;
                }

            case ManagedServerState.Starting:
            case ManagedServerState.Idle:
                _hud.SetStatus(zh
                    ? "正在自动启动本地 AI 推理服务并加载模型…"
                    : Labels.Ko("Starting local AI inference server & loading model…", "AI를 켜고 있습니다. 몇 초만 기다리면 추천이 나타납니다."));
                _hud.SetQuickActions(null);
                break;

            case ManagedServerState.Running:
                _client.WakeReconnect();
                _hud.SetStatus(zh
                    ? "本地 AI 推理服务已就绪，正在连接…"
                    : Labels.Ko("Local AI inference server ready, connecting…", "AI가 켜져서 연결하고 있습니다. 1~2초만 기다려 주세요."));
                _hud.SetQuickActions(null);
                break;

            case ManagedServerState.NeedVcRedist:
                _hud.SetStatus(zh
                    ? "PyTorch 无法加载：缺少 Microsoft Visual C++ 2015-2022 运行库 (x64)。安装后点击重试"
                    : Labels.Ko("PyTorch cannot load: the Microsoft Visual C++ 2015-2022 runtime (x64) is missing. Install it, then click Retry", "AI 계산에 쓰는 PyTorch를 실행하려면 Windows에 추가 프로그램(Microsoft Visual C++)이 필요합니다. 'Visual C++ 받기'를 누르면 설치 파일이 바로 내려받아집니다. 그 파일을 실행해 설치한 뒤 '재시도'를 눌러 주세요."));
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "🌐 下载运行库" : Labels.Ko("🌐 Get VC++ Runtime", "🌐 Visual C++ 받기"), srv.OpenVcRedistDownload),
                    (zh ? "🔄 重试" : Labels.Ko("🔄 Retry", "🔄 재시도"), srv.RequestRestart),
                    (zh ? "📄 日志" : Labels.Ko("📄 Log", "📄 로그 보기"), srv.OpenLogFile),
                });
                break;

            case ManagedServerState.NoPython:
                _hud.SetStatus(zh
                    ? "未检测到 Python 3.10+：请安装 Python 3.11/3.12（务必勾选 Add python.exe to PATH）后点击重试"
                    : Labels.Ko("Python 3.10+ not found: install Python 3.11/3.12 (check 'Add to PATH') then click Retry", "AI 실행에 필요한 Python을 자동으로 받지 못해 직접 설치해야 합니다. 'Python 받기'를 누르면 설치 파일이 바로 내려받아집니다. 그 파일을 실행하고 첫 화면에서 'Add python.exe to PATH'에 꼭 체크해 설치한 뒤 '재시도'를 눌러 주세요."));
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "🌐 下载 Python" : Labels.Ko("🌐 Get Python", "🌐 Python 받기"), srv.OpenPythonDownloadPage),
                    (zh ? "🔄 重试" : Labels.Ko("🔄 Retry", "🔄 재시도"), srv.RequestRestart),
                    (zh ? "📄 日志" : Labels.Ko("📄 Log", "📄 로그 보기"), srv.OpenLogFile),
                });
                break;

            case ManagedServerState.InstallFailed:
            case ManagedServerState.Failed:
                string err = string.IsNullOrEmpty(srv.Detail) || (!zh && HasHan(srv.Detail)) ? "" : $" ({srv.Detail})";
                _hud.SetStatus((zh ? "本地推理服务启动失败" : Labels.Ko("Local inference server failed", "AI를 시작하지 못했습니다. 먼저 '재시도'를 눌러 주세요. 계속 안 되면 '로그 보기'를 눌러 나온 기록을 모드 배포처에 알려 주세요.")) + err);
                _hud.SetQuickActions(new (string, Action)[]
                {
                    (zh ? "🔄 重试" : Labels.Ko("🔄 Retry", "🔄 재시도"), srv.RequestRestart),
                    (zh ? "📂 模型目录" : Labels.Ko("📂 Models", "📂 모델 폴더"), srv.OpenModelsFolder),
                    (zh ? "📄 查看日志" : Labels.Ko("📄 View Log", "📄 로그 보기"), srv.OpenLogFile),
                });
                break;

            case ManagedServerState.NoServerFiles:
                _hud.SetStatus(zh
                    ? "未找到内置推理服务文件 (server/)，请手动启动推理服务或重新订阅最新工坊版本"
                    : Labels.Ko("Bundled server/ files not found; start inference server manually or re-subscribe Workshop", "모드에 필요한 server 폴더가 빠져 있습니다. 받은 압축 파일에서 SpireAdvisor 폴더를 통째로 다시 넣어 주세요."));
                _hud.SetQuickActions(null);
                break;

            default:
                _hud.SetQuickActions(null);
                _hud.SetStatus((zh ? "未连接推理服务（自动重连中）" : Labels.Ko("inference server not connected (retrying) ", "아직 AI와 연결되지 않았습니다. 자동으로 계속 시도하고 있습니다. 연결 주소: ")) + _cfg.ServerHost + ":" + _client.Port);
                break;
        }
    }

    private static bool HasHan(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (char c in text)
        {
            if (c >= 0x4E00 && c <= 0x9FFF)
            {
                return true;
            }
        }
        return false;
    }

    private void UpdateHeaderModel()
    {
        JsonObject? hello = _client.Hello;
        string modelLabel = string.IsNullOrEmpty(_liveModelFile) ? _liveModelName : Path.GetFileNameWithoutExtension(_liveModelFile);
        int modelVer = _liveModelVersion;
        if (string.IsNullOrEmpty(modelLabel) && hello?["model"] is JsonObject m)
        {
            modelLabel = (string?)m["name"] ?? "";
            if (m["version"] is JsonValue hv && hv.TryGetValue(out int hvi))
            {
                modelVer = hvi;
            }
        }
        string modePrefix = string.Equals(_liveSelectionMode, "manual", StringComparison.OrdinalIgnoreCase)
            ? (Labels.Chinese ? "[手动] " : Labels.Ko("[Pin] ", "[고정] "))
            : "";
        string autoBadge = !_autoPlay.Enabled
            ? ""
            : _autoPlayMismatchPaused
                ? (Labels.Chinese ? " · 自动暂停(不匹配)" : Labels.Ko(" · AUTO PAUSED", " · 자동 일시정지"))
                : " · " + AutoBadgeText();
        string proto = _client.Connected ? CurrentProtocolTag() : "";
        string portNote = _server != null && _cfg.AutoManageServer && _server.EffectivePort != _cfg.ServerPort
            ? $" · :{_server.EffectivePort}"
            : "";
        if (!string.IsNullOrEmpty(modelLabel))
        {
            string formatted = Labels.FormatModelVersion(modelLabel, modelVer, proto);
            string fullTooltip = Labels.FormatModelVersion(string.IsNullOrEmpty(_liveModelFile) ? modelLabel : _liveModelFile, modelVer, proto);
            _hud.SetModel(modePrefix + formatted + autoBadge + portNote, fullTooltip);
        }
        else if (_autoPlay.Enabled)
        {
            string txt = _autoPlayMismatchPaused
                ? (Labels.Chinese ? "自动暂停(不匹配)" : Labels.Ko("AUTO PAUSED", "자동 일시정지"))
                : AutoBadgeText();
            _hud.SetModel(txt + portNote, txt + portNote);
        }
        else
        {
            _hud.SetModel("", "");
        }
    }

    private void Render()
    {
        UpdateHeaderModel();
        UpdateMismatchWarning();
        if (_shownState is ScanState.NoRun or ScanState.Multiplayer)
        {
            return;
        }
        string kind = Labels.Kind(_shownKind);
        JsonObject? reply = _shownSerial == _serial ? _reply : null;
        string? uxEv = reply?["ux_guard_event"]?.GetValue<string>();
        string? uxReason = reply?["ux_guard_reason"]?.GetValue<string>();
        string uxNote = uxEv switch
        {
            "poison_lethal" => Labels.Chinese ? " · [UXGuard 毒杀收尾]" : Labels.Ko(" · [UXGuard poison lethal]", " · [UXGuard 독 킬각]"),
            "reward_reopen" => Labels.Chinese ? " · [UXGuard 防重开]" : Labels.Ko(" · [UXGuard no-reopen]", " · [UXGuard 보상 다시 열지 않음]"),
            "pointless_potion_discard" => Labels.Chinese ? " · [UXGuard 防弃药]" : Labels.Ko(" · [UXGuard keep potion]", " · [UXGuard 포션 보존]"),
            "trial_double_down" => Labels.Chinese ? " · [UXGuard 拦截审判弃局]" : Labels.Ko(" · [UXGuard blocked Trial abandon]", " · [UXGuard 재판 포기 차단]"),
            "dollys_mirror_curse" => Labels.Chinese ? " · [UXGuard 禁复制诅咒]" : Labels.Ko(" · [UXGuard no Curse copy]", " · [UXGuard 저주 복사 금지]"),
            "fiddle_gambling_chip" => Labels.Chinese ? " · [UXGuard 提琴禁弃牌]" : Labels.Ko(" · [UXGuard Fiddle keep hand]", " · [UXGuard 바이올린 손패 유지]"),
            "reward_relic_order" or "relic_before_card" =>
                (string.Equals(uxReason, "BOWLER_HAT", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(uxReason, "DRAGON_FRUIT", StringComparison.OrdinalIgnoreCase))
                    ? (Labels.Chinese ? " · [UXGuard 先领遗物再领金币]" : Labels.Ko(" · [UXGuard claim relic before gold]", " · [UXGuard 골드보다 유물 먼저]"))
                    : (Labels.Chinese ? " · [UXGuard 先领遗物再选牌]" : Labels.Ko(" · [UXGuard claim relic before card]", " · [UXGuard 유물 먼저 획득]")),
            _ => "",
        };
        string mpPrefix = _shownIsMultiplayer
            ? (Labels.Chinese ? $"[联机{_shownPlayerCount}P] " : Labels.Ko($"[Co-op {_shownPlayerCount}P] ", $"[멀티 {_shownPlayerCount}인] "))
            : "";
        _hud.SetContext(mpPrefix + (_shownState == ScanState.Auto
            ? kind + (Labels.Chinese ? " · 自动推进（训练时不询问模型）" : Labels.Ko(" · auto-advanced (not asked in training)", " · 자동 진행 (모델에 묻지 않는 단계)"))
            : kind + _contextLine) + uxNote);
        if (reply == null)
        {
            List<HudRow> pending = new List<HudRow>();
            for (int i = 0; i < Math.Min(_shownLabels.Count, _cfg.TopN); i++)
            {
                pending.Add(new HudRow { Text = _shownLabels[i], Prob = 0, DeltaLogit = 0, Pending = true, Image = OptionImage(_shownActions, i) });
            }
            string waitFooter = _modelSwitching
                ? (Labels.Chinese ? "切换模型中…" : Labels.Ko("switching model…", "모델 전환 중…"))
                : (Labels.Chinese ? "推理中…" : Labels.Ko("thinking…", "계산 중…"));
            _hud.SetRows(pending, Array.Empty<HudRow>(), "", waitFooter);
            if (_shownState == ScanState.Auto && !_settings.Visible && _shownAutoIndex >= 0 && _shownAutoIndex < _shownActions.Count)
            {
                MarkOnGameUi(Array.Empty<(HudRow, int, int, int)>());
            }
            return;
        }
        bool inCombat = reply["hp_pred"] != null && reply["hp_pred"]!.GetValueKind() != System.Text.Json.JsonValueKind.Null;
        double? pwin = Num(reply["pwin"]);
        if (pwin.HasValue)
        {
            // Judge the decision that was just made (not the screen that is showing now), once, on the first
            // estimate that follows it.
            if (_lastChoiceMine)
            {
                _lastChoiceMine = false;
                bool popupHere = _lastChoiceKind switch
                {
                    DecisionKind.Combat => _cfg.WinratePopupCombat,
                    DecisionKind.Map => _cfg.WinratePopupMap,
                    DecisionKind.CardReward or DecisionKind.CardSelect or DecisionKind.Bundle => _cfg.WinratePopupCard,
                    DecisionKind.Reward or DecisionKind.Treasure => _cfg.WinratePopupRelic,
                    DecisionKind.Event when _lastChoiceAncient => _cfg.WinratePopupAncient || _cfg.WinratePopupOther,
                    DecisionKind.Shop => _cfg.WinratePopupShop,
                    _ => _cfg.WinratePopupOther,
                };
                // Ending the turn as advised is not a pick to grade: what moves the estimate next is the enemy turn and the draw.
                // While the advice is on screen, following its top pick is nothing to grade; with it hidden the player
                // found that pick alone, which is worth telling them.
                bool gradable = _lastChoiceDiffered || (!_lastChoiceEndTurn && !AdviceOnScreen());
                if (_runPwin.HasValue && _cfg.WinratePopupEnabled && popupHere && gradable)
                {
                    double deltaPp = (pwin.Value - _runPwin.Value) * 100.0;
                    // A sloppy combat move is called out on a tiny swing only at the most talkative level.
                    double showFrom = SwingVerdict.ShowFrom(_cfg.SwingShowLevel, _lastChoiceKind == DecisionKind.Map);
                    if (Math.Abs(deltaPp) >= showFrom || (_cfg.SwingShowLevel == 0 && InaccurateCombatMove()))
                    {
                        _winPopup.Show(deltaPp, _topBarWinRate.PopupAnchor, _cfg.SwingVerdictStyle == 1 ? "" : SwingVerdictText(deltaPp), _cfg.SwingVerdictStyle != 2);
                        _topBarWinRate.Flash(deltaPp < 0);
                    }
                }
            }
            _choices.OnPwin(pwin.Value);
            _feedback.OnPwin(pwin.Value);
            _runPwin = pwin;
            _topBarWinRate.SetWinRate(_runPwin);
        }
        _hud.SetMetrics(pwin, Num(reply["value"]), inCombat ? Num(reply["hp_pred"]) : null, Num(reply["floors_pred"]),
            Num(reply["infer_ms"]) + _encodeMs);
        JsonArray acts = (JsonArray)reply["actions"]!;
        // Collapse identical actions (e.g. duplicate cards in hand) while STRICTLY preserving the server's
        // single-action policy order (firstOrder) so HUD Top-1, gold highlight, F9 AssistTop, and F10 AutoPlay
        // ALWAYS agree on the exact same action.
        List<(HudRow row, int count, int first, int firstOrder)> merged = new List<(HudRow, int, int, int)>();
        for (int i = 0; i < acts.Count; i++)
        {
            JsonObject a = (JsonObject)acts[i]!;
            int row = (int)a["row"]!;
            string text = row < _shownLabels.Count ? _shownLabels[row] : "#" + row;
            double prob = (double)a["prob"]!, delta = (double)a["delta_logit"]!;
            bool banned = a["banned"]?.GetValue<bool>() == true;
            int k = merged.FindIndex(m => m.row.Text == text && m.row.Banned == banned && Math.Abs(m.row.DeltaLogit - delta) < 1e-5);
            if (k >= 0)
            {
                HudRow r0 = merged[k].row;
                r0.Prob += prob;
                merged[k] = (r0, merged[k].count + 1, merged[k].first, merged[k].firstOrder);
                continue;
            }
            merged.Add((new HudRow { Text = text, Prob = prob, DeltaLogit = delta, Banned = banned, Image = OptionImage(_shownActions, row) }, 1, row, i));
        }
        merged.Sort((x, y) =>
            x.row.Banned != y.row.Banned ? x.row.Banned.CompareTo(y.row.Banned) :
            x.firstOrder.CompareTo(y.firstOrder));
        List<HudRow> rows = new List<HudRow>();
        List<HudRow> extra = new List<HudRow>();
        bool useTopP = _cfg.TopP < 0.999f;
        double cumProb = 0.0;
        for (int i = 0; i < merged.Count; i++)
        {
            HudRow h = merged[i].row;
            if (merged[i].count > 1)
            {
                h.Text += Labels.Chinese ? $"（同牌{merged[i].count}张）" : Labels.Ko($" ({merged[i].count} copies)", $" ({merged[i].count}장)");
            }
            h.Best = i == 0 && _shownState == ScanState.Ask;
            int first = merged[i].first;
            bool withinTopP = !useTopP || i == 0 || (!h.Banned && cumProb < _cfg.TopP);
            if (rows.Count < _cfg.TopN && withinTopP)
            {
                rows.Add(h);
                if (!h.Banned)
                {
                    cumProb += h.Prob;
                }
            }
            else if (_cfg.ShowCombatExtraRows && _shownKind == DecisionKind.Combat && first < _shownActions.Count
                     && _shownActions[first].Verb is Verb.EndTurn or Verb.UsePotion)
            {
                extra.Add(h);
            }
        }
        string modelFooter = string.IsNullOrEmpty(_liveModelFile)
            ? ""
            : " · " + Labels.FormatModelVersion(_liveModelFile, _liveModelVersion, CurrentProtocolTag());
        string footer = (Labels.Chinese
            ? $"熵 {Num(reply["entropy"]):0.00} (归一 {Num(reply["entropy_norm"]):0.00}) · 合法动作 {acts.Count} · 步 {_step} · 编码 {_encodeMs:0.0} ms"
            : Labels.Korean
                ? $"엔트로피 {Num(reply["entropy"]):0.00} (정규화 {Num(reply["entropy_norm"]):0.00}) · 가능한 행동 {acts.Count} · 스텝 {_step} · 인코딩 {_encodeMs:0.0} ms"
                : $"entropy {Num(reply["entropy"]):0.00} (norm {Num(reply["entropy_norm"]):0.00}) · {acts.Count} legal · step {_step} · encode {_encodeMs:0.0} ms")
            + modelFooter;
        _hud.SetRows(rows, extra, "", footer);
        MarkOnGameUi(merged);
    }

    private long _lastMarked = -1;
    private readonly List<(int row, double prob)> _ranked = new List<(int, double)>();
    private double _nextResolve;

    private void RefreshMarks(double now)
    {
        if (now < _nextResolve || _lastMarked < 0 || _lastMarked != _serial || _ranked.Count == 0)
        {
            return;
        }
        _nextResolve = now + 400;
        _marks.Set(_shownKind, _shownActions, _shownSelKind, _shownPicked, _shownSelection, _ranked, _shownState == ScanState.Auto);
    }

    private void MarkOnGameUi(IReadOnlyList<(HudRow row, int count, int first, int firstOrder)> merged)
    {
        if (_settings.Visible || _lastMarked == _serial)
        {
            return;
        }
        _lastMarked = _serial;
        List<(int row, double prob)> ranked = _ranked;
        ranked.Clear();
        if (_shownState == ScanState.Auto)
        {
            if (_shownAutoIndex >= 0 && _shownAutoIndex < _shownActions.Count)
            {
                ranked.Add((_shownAutoIndex, 1.0));
            }
        }
        else
        {
            int maxMarks = _cfg.HighlightTopK;
            for (int i = 0; i < merged.Count && ranked.Count < maxMarks; i++)
            {
                if (!merged[i].row.Banned)
                {
                    ranked.Add((merged[i].first, merged[i].row.Prob));
                }
            }
        }
        _marks.Set(_shownKind, _shownActions, _shownSelKind, _shownPicked, _shownSelection, ranked, _shownState == ScanState.Auto);
    }

    private static double? Num(JsonNode? n) => n == null || n.GetValueKind() == System.Text.Json.JsonValueKind.Null ? null : (double)n;

    private static string ContextLine(Decision d, ScanResult r)
    {
        bool zh = Labels.Chinese;
        RunState? run = d.Episode?.Run;
        string floor = run == null ? "" : (zh ? $" · 第{run.CurrentActIndex + 1}幕 {run.TotalFloor}层" : Labels.Ko($" · act {run.CurrentActIndex + 1} floor {run.TotalFloor}", $" · {run.CurrentActIndex + 1}막 {run.TotalFloor}층"));
        if (d.Context is CombatContext cc && cc.State != null)
        {
            Player? target = r.TargetPlayer ?? (run != null && run.Players.Count > 0 ? (LocalContext.GetMe(run) ?? run.Players[0]) : null);
            var pcs = target?.PlayerCombatState;
            return floor + (zh ? $" · 回合 {cc.State.RoundNumber}" : Labels.Ko($" · turn {cc.State.RoundNumber}", $" · {cc.State.RoundNumber}턴")) + (pcs != null ? (zh ? $" · 能量 {pcs.Energy}" : Labels.Ko($" · energy {pcs.Energy}", $" · 에너지 {pcs.Energy}")) : "");
        }
        if (d.Context is CardSelectContext sc)
        {
            return floor + (zh ? $" · 已选 {sc.Picked.Count}/{sc.MaxSelect}" : Labels.Ko($" · picked {sc.Picked.Count}/{sc.MaxSelect}", $" · 선택 {sc.Picked.Count}/{sc.MaxSelect}"));
        }
        return floor;
    }

    private static string BusyTextKo(string note) => note switch
    {
        "EnemySide" => "적 턴",
        "ExecutorRunning" or "QueueNotEmpty" or "busy" => "행동 처리 중",
        "EndingPlayerTurn" => "턴 종료 중",
        "room change" => "방 이동 중",
        "popup" => "팝업",
        "paused" => "일시정지",
        "overlay" => "화면 열려 있음",
        "event loading" => "이벤트 불러오는 중",
        "rest" => "휴식 장소 연출 중",
        "card select" => "카드 선택 준비 중",
        "card reward" => "카드 보상 준비 중",
        "crystal sphere" => "수정구 연출 중",
        "selection screen opening" => "선택 화면 여는 중",
        "reviving" => "부활 중",
        "game over" => "게임 종료",
        "hand selection" => "손패 선택 중",
        _ => note,
    };

    private static string BusyText(string note) => note switch
    {
        "EnemySide" => "敌方回合",
        "ExecutorRunning" or "QueueNotEmpty" or "busy" => "动作执行中",
        "EndingPlayerTurn" => "回合结束中",
        "ReadyToEndTurn" => "回合已结束，等待队友",
        "Dead" => "当前阵亡，等待队友",
        "map voted" => "已投地图路线，等待队友",
        "treasure voted" => "已选宝箱遗物，等待队友",
        "event voted" => "已投事件选项，等待队友",
        "rest done" => "火堆已操作，等待队友",
        "room change" => "切换房间",
        "popup" => "弹窗",
        "paused" => "已暂停",
        "overlay" => "界面打开中",
        "event loading" => "事件加载中",
        "rest" => "火堆动画中",
        "card select" => "选牌准备中",
        "card reward" => "卡牌奖励准备中",
        "crystal sphere" => "水晶球动画中",
        "selection screen opening" => "选择界面打开中",
        "reviving" => "复活中",
        "game over" => "对局结束",
        _ => note,
    };
}
