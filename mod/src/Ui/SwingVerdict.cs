using System;

namespace SpireAdvisor.Ui;

/// <summary>
/// One-line verdict on a decision the player just made, shown in front of the win-rate swing. Two axes pick the
/// cell: how far the pick was from the advisor's top choice, and how the estimated win rate moved right after.
/// The noun follows the kind of decision, and a short note is added for clear swings in a lopsided run.
/// Pure text logic (no engine types) so it can be exercised outside the game.
/// </summary>
public static class SwingVerdict
{
    public const int NounCombat = 0, NounPick = 1, NounMap = 2, NounRelic = 3, NounOther = 4;
    public const int LangZh = 0, LangEn = 1, LangKo = 2;

    // Options from settings; one shared copy so the popup, the feedback window and the settings preview agree.
    public static int Sensitivity = 1;
    public static bool KindNoun = true, RunNote = true, LuckNote = true;

    public static void Apply(int sensitivity, bool kindNoun, bool runNote, bool luckNote)
    {
        Sensitivity = Math.Clamp(sensitivity, 0, 2);
        KindNoun = kindNoun;
        RunNote = runNote;
        LuckNote = luckNote;
    }

    // swing steps in percentage points per sensitivity: lenient, normal, strict (map choices use double)
    private static readonly double[][] Steps = { new[] { 1.0, 3.0, 8.0 }, new[] { 0.5, 2.0, 5.0 }, new[] { 0.3, 1.0, 3.0 } };

    public static double[] StepsFor(bool map)
    {
        double[] s = Steps[Math.Clamp(Sensitivity, 0, 2)];
        return map ? new[] { s[0] * 2, s[1] * 2, s[2] * 2 } : s;
    }

    /// <summary>0 same as the top pick, 1 close to it, 2 clearly below it, 3 barely considered.</summary>
    public static int Gap(bool differed, double? myProb, double? topProb)
    {
        if (!differed)
        {
            return 0;
        }
        double mine = myProb ?? 0.0, top = topProb ?? 0.0;
        double ratio = top > 1e-9 ? mine / top : mine;
        // Cut points come from ~1000 logged decisions: the advisor usually puts 90%+ on its top pick, so a different
        // pick at a tenth of that is still a live alternative, and one below a hundredth was barely considered.
        return ratio >= 0.10 ? 1 : ratio >= 0.01 ? 2 : 3;
    }

    /// <summary>0..6 = big drop, drop, small drop, flat, small rise, rise, big rise (percentage points).</summary>
    /// <remarks>Map choices move the estimate about twice as much as other decisions, so they get wider steps.</remarks>
    public static int Swing(double deltaPp, bool map = false)
    {
        double a = Math.Abs(deltaPp);
        double[] s = StepsFor(map);
        int step = a >= s[2] ? 3 : a >= s[1] ? 2 : a >= s[0] ? 1 : 0;
        return 3 + (deltaPp < 0 ? -step : step);
    }

    public static string Text(bool differed, double? myProb, double? topProb, double deltaPp, int noun, double? pwinBefore, int lang)
    {
        lang = Math.Clamp(lang, 0, 2);
        int swing = Swing(deltaPp, noun == NounMap);
        int gap = Gap(differed, myProb, topProb);
        if (gap == 0 && swing < 3 && !LuckNote)
        {
            return "";
        }
        string text = Cells[gap][swing][lang].Replace("{n}", Nouns[KindNoun ? Math.Clamp(noun, 0, Nouns.Length - 1) : NounOther][lang]);
        if (RunNote && pwinBefore.HasValue && (swing <= 1 || swing >= 5))
        {
            bool up = swing >= 5;
            int ctx = pwinBefore.Value < 0.15 ? (up ? 0 : 1) : pwinBefore.Value > 0.95 ? (up ? 2 : 3) : -1;
            if (ctx >= 0)
            {
                text += " (" + Context[ctx][lang] + ")";
            }
        }
        return text;
    }

    /// <summary>The seven verdicts of one row (big drop .. big rise), for the settings preview.</summary>
    public static string Cell(int gap, int swing, int noun, int lang) =>
        Cells[Math.Clamp(gap, 0, 3)][Math.Clamp(swing, 0, 6)][Math.Clamp(lang, 0, 2)]
            .Replace("{n}", Nouns[KindNoun ? Math.Clamp(noun, 0, Nouns.Length - 1) : NounOther][Math.Clamp(lang, 0, 2)]);

    // each entry: zh, en, ko
    private static readonly string[][] Nouns =
    {
        new[] { "出招", "play", "수" }, // combat
        new[] { "选牌", "pick", "카드" }, // pick
        new[] { "路线", "route", "경로" }, // map
        new[] { "选择", "pick", "보상" }, // relic
        new[] { "选择", "choice", "선택" }, // other
    };

    // [gap][swing]: swing runs from big drop to big rise
    private static readonly string[][][] Cells =
    {
        new[] // same
        {
            new[] { "最优，大不运", "Best, brutal luck", "최선, 지독한 불운" }, // down3
            new[] { "最优，运差", "Best, tough break", "최선, 아쉬운 운" }, // down2
            new[] { "最优，欠运", "Best, slightly unlucky", "최선, 살짝 불운" }, // down1
            new[] { "最优{n}", "Best {n}", "최선의 {n}" }, // flat
            new[] { "不错的{n}！", "Good {n}!", "좋은 {n}!" }, // up1
            new[] { "绝佳{n}！", "Excellent {n}!", "탁월한 {n}!" }, // up2
            new[] { "完美{n}！", "Perfect {n}!", "완벽한 {n}!" }, // up3
        },
        new[] // close
        {
            new[] { "代价不小？", "Costly alternative?", "꽤 아쉬운 {n}?" }, // down3
            new[] { "稍有偏差？", "Small misstep?", "조금 아쉬운 {n}?" }, // down2
            new[] { "略有遗憾？", "Slight setback?", "살짝 아쉬운 결과?" }, // down1
            new[] { "不分伯仲", "Equally viable", "대등한 {n}" }, // flat
            new[] { "好{n}！", "Nice {n}!", "괜찮은 {n}!" }, // up1
            new[] { "漂亮的{n}！", "Great {n}!", "멋진 {n}!" }, // up2
            new[] { "精彩绝伦！", "Brilliant {n}!", "눈부신 {n}!" }, // up3
        },
        new[] // apart
        {
            new[] { "重大失误？", "Costly mistake?", "뼈아픈 실수?" }, // down3
            new[] { "有些冒进？", "Risky {n}?", "무리한 {n}?" }, // down2
            new[] { "不够精准？", "Inaccurate {n}?", "부정확한 {n}?" }, // down1
            new[] { "另辟蹊径", "Unusual {n}", "색다른 {n}" }, // flat
            new[] { "意外小赚！", "Surprise gain!", "의외의 소득!" }, // up1
            new[] { "奇招奏效！", "Unexpected success!", "의외의 한 수 적중!" }, // up2
            new[] { "出奇制胜！", "Stunning surprise!", "예상을 뒤엎은 묘수!" }, // up3
        },
        new[] // against
        {
            new[] { "致命失误？", "Major blunder?", "치명적인 실수?" }, // down3
            new[] { "冒险过头？", "Reckless gamble?", "지나친 모험?" }, // down2
            new[] { "过于冒险？", "Dubious {n}?", "위태로운 {n}?" }, // down1
            new[] { "大胆一搏", "Bold gamble", "과감한 모험" }, // flat
            new[] { "AI漏算了！", "AI missed that!", "AI도 놓친 이득!" }, // up1
            new[] { "胜过AI！", "Outplayed the AI!", "AI를 앞선 묘수!" }, // up2
            new[] { "神之一手！", "Genius! AI stumped!", "AI도 놓친 신의 수!" }, // up3
        },
    };

    // low win rate and rising, low and falling, high and rising, high and falling
    private static readonly string[][] Context =
    {
        new[] { "有望扳回", "Comeback possible", "반격의 기회" },
        new[] { "局势更难", "Tougher odds", "더 험난한 판세" },
        new[] { "优势扩大", "Lead extended", "우세 확대" },
        new[] { "仍有余地", "Still ahead", "아직 여유" },
    };
}
