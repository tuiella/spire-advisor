using System;
using System.IO;
using System.Text.Json;
using Godot;
using SpireAdvisor.Decisions;

namespace SpireAdvisor.Ui;

/// <summary>
/// One-time notice for players whose progress exists only in the unmodded save.
/// The game keeps modded saves in a separate "modded" folder, so turning mods on can look like a fresh start.
/// This only READS progress.save files to compare play time and points the player at the save rescue site;
/// it never writes to any save file.
/// </summary>
public static class SaveRescueNotice
{
    public const string RescueUrl = "https://sts2-save-rescue.pages.dev/fix";
    /// <summary>Unmodded play time (seconds) below this is not worth a notice.</summary>
    private const double MinVanillaPlaytime = 600;
    /// <summary>A modded profile with this much play time (seconds) is in real use, so no notice.</summary>
    private const double MaxModdedPlaytime = 3600;

    public static void MaybeShow(Node parent, Config cfg, string configPath)
    {
        try
        {
            if (cfg.SaveRescueNoticeDismissed)
            {
                return;
            }
            string root = Path.Combine(OS.GetUserDataDir(), "steam");
            if (!ProgressOnlyInVanilla(root))
            {
                return;
            }
            Log.Info("save rescue notice: unmodded progress found with little or no modded progress");
            Show(parent, cfg, configPath);
        }
        catch (Exception e)
        {
            Log.Warn("save rescue notice skipped: " + e.Message);
        }
    }

    /// <summary>True when some profile has real play time unmodded but the modded copy is missing or under a quarter of it.</summary>
    public static bool ProgressOnlyInVanilla(string saveRoot)
    {
        if (!Directory.Exists(saveRoot))
        {
            return false;
        }
        foreach (string acct in Directory.GetDirectories(saveRoot))
        {
            for (int n = 1; n <= 3; n++)
            {
                string rel = Path.Combine("profile" + n, "saves", "progress.save");
                double vanilla = ReadPlaytime(Path.Combine(acct, rel));
                double modded = ReadPlaytime(Path.Combine(acct, "modded", rel));
                if (vanilla >= MinVanillaPlaytime && modded < MaxModdedPlaytime && modded < vanilla)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static double ReadPlaytime(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return 0;
            }
            using FileStream fs = new FileStream(file, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("total_playtime", out JsonElement v)
                && v.ValueKind == JsonValueKind.Number)
            {
                return v.GetDouble();
            }
        }
        catch
        {
            // Unreadable or half-written file: treat as no progress.
        }
        return 0;
    }

    private static void Show(Node parent, Config cfg, string configPath)
    {
        bool zh = Labels.Chinese;
        bool ko = Labels.Korean;
        string title = zh ? "原有记录仍然保留" : ko ? "기존 기록은 그대로 있습니다" : "Your earlier progress is still there";
        string body = zh
            ? "开启模组后，游戏会把存档分开管理。现在看起来像是第一次游玩，但未开模组时的记录并没有被删除。可以在恢复网站把那些记录导入到这个档案。导入前请先关闭游戏。"
            : ko
                ? "모드를 켜면 게임이 세이브를 따로 관리합니다. 지금은 처음 하는 것처럼 보이지만, 모드 없이 하던 기록은 지워지지 않았습니다. 복구 사이트에서 그 기록을 이 프로필로 가져올 수 있습니다. 가져올 때는 게임을 먼저 꺼 주세요."
                : "With mods on, the game keeps saves separately. It looks like a fresh start now, but the progress you made without mods has not been deleted. The rescue site can bring it into this profile. Close the game before you do.";
        string open = zh ? "打开恢复网站" : ko ? "복구 사이트 열기" : "Open the rescue site";
        string later = zh ? "以后再说" : ko ? "나중에" : "Later";
        string never = zh ? "不再显示" : ko ? "다시 보지 않기" : "Don't show again";

        float s = Math.Clamp(cfg.HudScale <= 0 ? 1f : cfg.HudScale, 0.8f, 1.6f);
        CanvasLayer layer = new CanvasLayer { Layer = 96, Name = "SpireAdvisorSaveRescue" };
        parent.AddChild(layer);

        CenterContainer center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(center);

        PanelContainer panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        StyleBoxFlat box = new StyleBoxFlat
        {
            BgColor = new Color(0.050f, 0.062f, 0.082f, 0.97f),
            BorderColor = new Color(Hud.Gold, 0.92f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = (int)(16 * s),
        };
        box.SetBorderWidthAll(Math.Max(1, (int)(2 * s)));
        box.SetCornerRadiusAll((int)(12 * s));
        box.SetContentMarginAll(18 * s);
        panel.AddThemeStyleboxOverride("panel", box);
        center.AddChild(panel);

        VBoxContainer col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", (int)(12 * s));
        panel.AddChild(col);

        Label titleLabel = new Label { Text = title };
        titleLabel.AddThemeColorOverride("font_color", Hud.Gold);
        titleLabel.AddThemeFontSizeOverride("font_size", (int)(20 * s));
        if (Hud.BoldFont != null) titleLabel.AddThemeFontOverride("font", Hud.BoldFont);
        col.AddChild(titleLabel);

        Label bodyLabel = new Label
        {
            Text = body,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(520 * s, 0),
        };
        bodyLabel.AddThemeColorOverride("font_color", Hud.Cream);
        bodyLabel.AddThemeFontSizeOverride("font_size", (int)(15 * s));
        bodyLabel.AddThemeConstantOverride("line_spacing", (int)(5 * s));
        if (Hud.BodyFont != null) bodyLabel.AddThemeFontOverride("font", Hud.BodyFont);
        col.AddChild(bodyLabel);

        Label urlLabel = new Label { Text = RescueUrl };
        urlLabel.AddThemeColorOverride("font_color", Hud.Muted);
        urlLabel.AddThemeFontSizeOverride("font_size", (int)(12 * s));
        col.AddChild(urlLabel);

        HBoxContainer row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        row.AddThemeConstantOverride("separation", (int)(8 * s));
        col.AddChild(row);

        void Close()
        {
            try { layer.QueueFree(); } catch { }
        }

        Button neverBtn = MakeButton(row, never, s, primary: false);
        neverBtn.Pressed += () =>
        {
            cfg.SaveRescueNoticeDismissed = true;
            try { cfg.Save(configPath); } catch (Exception e) { Log.Warn("save rescue notice: config save failed: " + e.Message); }
            Close();
        };
        Button laterBtn = MakeButton(row, later, s, primary: false);
        laterBtn.Pressed += Close;
        Button openBtn = MakeButton(row, open, s, primary: true);
        openBtn.Pressed += () =>
        {
            try { OS.ShellOpen(RescueUrl); } catch (Exception e) { Log.Warn("save rescue notice: open failed: " + e.Message); }
            Close();
        };
    }

    private static Button MakeButton(Control parent, string text, float s, bool primary)
    {
        Button b = new Button { Text = text, FocusMode = Control.FocusModeEnum.None };
        Color bg = primary ? new Color(0.83f, 0.66f, 0.30f, 1f) : new Color(0.11f, 0.20f, 0.26f, 0.95f);
        Color bgHover = primary ? new Color(0.93f, 0.76f, 0.40f, 1f) : new Color(0.16f, 0.27f, 0.34f, 1f);
        Color border = primary ? new Color(1f, 0.90f, 0.62f) : new Color(Hud.GoldDim, 0.70f);
        Color fg = primary ? new Color(0.10f, 0.08f, 0.04f) : Hud.Cream;
        b.AddThemeStyleboxOverride("normal", Style(bg, border, s));
        b.AddThemeStyleboxOverride("hover", Style(bgHover, border, s));
        b.AddThemeStyleboxOverride("pressed", Style(bgHover, border, s));
        foreach (string c in new[] { "font_color", "font_hover_color", "font_pressed_color" })
        {
            b.AddThemeColorOverride(c, fg);
        }
        b.AddThemeFontSizeOverride("font_size", (int)(14 * s));
        if (Hud.BodyFont != null) b.AddThemeFontOverride("font", Hud.BodyFont);
        parent.AddChild(b);
        return b;
    }

    private static StyleBoxFlat Style(Color bg, Color border, float s)
    {
        StyleBoxFlat sb = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        sb.SetBorderWidthAll(Math.Max(1, (int)(1 * s)));
        sb.SetCornerRadiusAll(Math.Max(2, (int)(8 * s)));
        sb.ContentMarginLeft = 14 * s;
        sb.ContentMarginRight = 14 * s;
        sb.ContentMarginTop = 8 * s;
        sb.ContentMarginBottom = 8 * s;
        return sb;
    }
}
