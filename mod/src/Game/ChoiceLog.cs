using System;
using System.Globalization;
using System.IO;
using System.Text;
using SpireAdvisor.Decisions;

namespace SpireAdvisor.Game;

/// <summary>
/// Records every decision the PLAYER made by hand next to the advisor's top recommendation
/// (choices-YYYYMMDD.csv under the log folder) and keeps per-run agreement statistics.
/// Read-only bookkeeping: never touches the game.
/// </summary>
public sealed class ChoiceLog
{
    private sealed class Entry
    {
        public string Time = "", Game = "", Kind = "", Mine = "", Ai = "";
        public int Act, Floor;
        public bool Agree;
        public double? MyProb, AiProb, PwinBefore;
    }

    private Entry? _pending;

    public int Total { get; private set; }
    public int Agreed { get; private set; }
    public double WorstDropPp { get; private set; }
    public string WorstLabel { get; private set; } = "";

    public static string Dir => Path.Combine(Log.Dir, "choices");

    public void Record(string game, int act, int floor, string kind, string mine, string ai, bool agree,
        double? myProb, double? aiProb, double? pwinBefore)
    {
        Flush(null);
        Total++;
        if (agree)
        {
            Agreed++;
        }
        _pending = new Entry
        {
            Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Game = game, Act = act, Floor = floor, Kind = kind, Mine = mine, Ai = ai, Agree = agree,
            MyProb = myProb, AiProb = aiProb, PwinBefore = pwinBefore,
        };
    }

    /// <summary>The first win-rate estimate after a recorded choice closes that record.</summary>
    public void OnPwin(double pwin)
    {
        if (_pending != null)
        {
            Flush(pwin);
        }
    }

    public void ResetRun()
    {
        if (_pending == null && Total == 0)
        {
            return;
        }
        Flush(null);
        Total = 0;
        Agreed = 0;
        WorstDropPp = 0;
        WorstLabel = "";
    }

    private void Flush(double? pwinAfter)
    {
        Entry? e = _pending;
        _pending = null;
        if (e == null)
        {
            return;
        }
        double? delta = pwinAfter.HasValue && e.PwinBefore.HasValue ? (pwinAfter.Value - e.PwinBefore.Value) * 100.0 : null;
        if (!e.Agree && delta.HasValue && delta.Value < WorstDropPp)
        {
            WorstDropPp = delta.Value;
            WorstLabel = e.Mine;
        }
        try
        {
            Directory.CreateDirectory(Dir);
            string path = Path.Combine(Dir, "choices-" + DateTime.Now.ToString("yyyyMMdd") + ".csv");
            bool fresh = !File.Exists(path);
            StringBuilder sb = new StringBuilder();
            if (fresh)
            {
                sb.Append(Labels.Korean
                    ? "시각,게임,막,층,종류,내 선택,AI 추천,일치,내 선택 확률(%),AI 추천 확률(%),선택 전 승률(%),선택 후 승률(%),승률 변화(%p)\n"
                    : "time,game,act,floor,kind,my_choice,ai_choice,agree,my_prob_pct,ai_prob_pct,winrate_before_pct,winrate_after_pct,winrate_delta_pp\n");
            }
            sb.Append(Csv(e.Time)).Append(',').Append(Csv(e.Game)).Append(',').Append(e.Act).Append(',').Append(e.Floor).Append(',')
                .Append(Csv(e.Kind)).Append(',').Append(Csv(e.Mine)).Append(',').Append(Csv(e.Ai)).Append(',')
                .Append(e.Agree ? "O" : "X").Append(',')
                .Append(Pct(e.MyProb)).Append(',').Append(Pct(e.AiProb)).Append(',')
                .Append(Pct(e.PwinBefore)).Append(',').Append(Pct(pwinAfter)).Append(',')
                .Append(delta.HasValue ? delta.Value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) : "").Append('\n');
            if (fresh)
            {
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            }
            else
            {
                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("choice log write failed: " + ex.Message);
        }
    }

    private static string Pct(double? p) => p.HasValue ? (p.Value * 100.0).ToString("0.0", CultureInfo.InvariantCulture) : "";

    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";

    public string StatsText()
    {
        if (Total == 0)
        {
            return Labels.Chinese ? "本局尚无手动选择记录" : Labels.Ko("No manual choices recorded this run yet", "이번 판에 기록된 직접 선택이 아직 없습니다");
        }
        int diff = Total - Agreed;
        double rate = Agreed * 100.0 / Total;
        string worst = WorstDropPp < 0
            ? (Labels.Chinese ? $" · 最大跌幅 {WorstDropPp:0.0}%p（{WorstLabel}）" : Labels.Ko($" · worst swing {WorstDropPp:0.0}%p ({WorstLabel})", $" · 가장 큰 하락 {WorstDropPp:0.0}%p ({WorstLabel})"))
            : "";
        return Labels.Chinese
            ? $"本局：手动 {Total} 次 · 与 AI 一致 {Agreed} 次 ({rate:0}%) · 不同 {diff} 次{worst}"
            : Labels.Ko($"This run: {Total} manual choices · {Agreed} matched AI ({rate:0}%) · {diff} differed{worst}",
                $"이번 판: 직접 선택 {Total}번 · AI와 일치 {Agreed}번 ({rate:0}%) · 다른 선택 {diff}번{worst}");
    }

    /// <summary>Deletes record files older than the given number of days so the folder does not grow forever.</summary>
    public static void Prune(int keepDays)
    {
        try
        {
            if (!System.IO.Directory.Exists(Dir))
            {
                return;
            }
            DateTime limit = DateTime.Now.AddDays(-keepDays);
            foreach (string f in System.IO.Directory.GetFiles(Dir, "choices-*.csv"))
            {
                if (System.IO.File.GetLastWriteTime(f) < limit)
                {
                    System.IO.File.Delete(f);
                }
            }
        }
        catch
        {
        }
    }
}
