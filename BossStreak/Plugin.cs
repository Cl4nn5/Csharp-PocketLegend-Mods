using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.BossStreak
{
    /// <summary>
    /// 7스테이지 보스 연승과 엑스칼리버(최종 보스) 연승을 센다. 타이틀 "모험가 길드" 화면(GrowthUI) 패널 아래에 표로 표시.
    ///          연승                         | 연승(vs 엑스칼리버)
    ///  싱글     블리츠 5 (최고 9) · 전체 7 (최고 9) | ...
    ///  싱글 협동 ...
    ///
    /// 세는 규칙 (판이 끝날 때 = 게임이 도전기록을 남기는 RecordData.Add 시점)
    ///  - 왼쪽(7스테이지 보스 연승, 모든 시련): 7스테이지 보스 승리 → +1, 그 전에 쓰러지거나 포기 → 0
    ///  - 오른쪽(엑스칼리버 연승, 시련 7 판만): 엑스칼리버 승리(엔딩 도달, level 8) → +1,
    ///    엑스칼리버 전에 쓰러지거나 포기, 엑스칼리버 패배 → 0 ("기회조차 못 받음 = 패배"). 시련 0~6 판은 오른쪽에 영향 없음
    ///  - 엑스칼리버(Enemy_LastBoss)는 7스테이지 보스를 이기면 같은 level 7 에서 바로 이어짐(RewardUI). 시련 7 미만(제단 잠김)에서는
    ///    게임이 연출로 지게 만들고 "승리"로 기록함(BattleUI.LastBossFail: isVictory = !IsAltarUnlocked) → 이길 수 있는 건 시련 7 판뿐
    ///  - 싱글 / 싱글 협동 따로. 전체 + 캐릭터별(싱글 협동은 두 캐릭터 모두). 온라인 협동·시드 입력 판·튜토리얼은 세지 않음
    ///  - 현재 연승 + 최고 기록
    /// 설치 전 기록: 처음 한 번 게임 도전기록(RecordData.runs, 싱글 최근 100판)으로 역산. 싱글 협동은 게임이 기록하지 않아 설치 후부터
    ///  - level >= 8 = 엑스칼리버 승리, level 7 + 마지막 적 Enemy_LastBoss = 7스테이지 보스 승리 후 엑스칼리버전
    /// 저장: BepInEx/config/pocketlegend.bossstreak.txt (모드를 꺼도 기록은 계속 셈, 표시만 끔)
    /// </summary>
    [BepInPlugin(Guid, "Boss Streak", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.bossstreak";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "보스 연승 기록";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Guide/ShowGuide";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowGuide;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "ShowGuide") return null;
            return korean ? "세는 규칙 안내" : "Rule hint";
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능). 꺼도 연승은 계속 셈");
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "연승 표에 마우스를 올리면 세는 규칙 표시");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }
    }

    internal enum Outcome { Early, Boss, Both }   // 7스테이지 보스 전에 끝 / 7스테이지 보스 승리 / 엑스칼리버 승리

    /// <summary>연승 수 저장소. 키 = "모드|누구|종류" (Single/Coop | Total/캐릭터 | Boss/Excal)</summary>
    internal static class Streaks
    {
        public const string Single = "Single", Coop = "Coop", Total = "Total", Boss = "Boss", Excal = "Excal";
        private static string FilePath => Path.Combine(Paths.ConfigPath, "pocketlegend.bossstreak.txt");
        private static Dictionary<string, int[]> map;
        private static bool backfilled;

        private static void Load()
        {
            if (map != null) return;
            map = new Dictionary<string, int[]>();
            if (!File.Exists(FilePath)) return;
            foreach (var line in File.ReadAllLines(FilePath))
            {
                if (line == "backfill=1") { backfilled = true; continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var v = line.Substring(eq + 1).Split(',');
                if (v.Length == 2 && int.TryParse(v[0], out var cur) && int.TryParse(v[1], out var best)) map[line.Substring(0, eq)] = new[] { cur, best };
            }
        }

        private static void Save()
        {
            var lines = new List<string>();
            if (backfilled) lines.Add("backfill=1");
            lines.AddRange(map.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value[0] + "," + p.Value[1]));
            File.WriteAllLines(FilePath, lines);
        }

        public static (int cur, int best) Get(string mode, string who, string kind)
        {
            Load();
            return map.TryGetValue(mode + "|" + who + "|" + kind, out var v) ? (v[0], v[1]) : (0, 0);
        }

        private static void Step(string key, bool? win)
        {
            if (win == null) return;
            if (!map.TryGetValue(key, out var v)) map[key] = v = new int[2];
            v[0] = win.Value ? v[0] + 1 : 0;
            v[1] = Math.Max(v[1], v[0]);
        }

        /// <summary>오른쪽(엑스칼리버) 연승을 세는 시련. 이 미만 판은 오른쪽을 건드리지 않음 (규칙을 바꾸려면 여기만)</summary>
        private const int ExcalTrial = 7;

        private static void Apply(string mode, IEnumerable<string> whos, Outcome o, int trial)
        {
            bool boss = o != Outcome.Early;
            bool? excal = trial >= ExcalTrial ? o == Outcome.Both : (bool?)null;
            foreach (var who in whos)
            {
                Step(mode + "|" + who + "|" + Boss, boss);
                Step(mode + "|" + who + "|" + Excal, excal);
            }
        }

        /// <summary>끝난 판의 결과. level 8 = 엔딩(엑스칼리버 승리), 마지막 적이 엑스칼리버면 7스테이지 보스는 이긴 것</summary>
        public static Outcome Classify(int level, IList<string> lastEnemies, int trial)
        {
            if (level >= MapState.EndingLevel) return Outcome.Both;
            if (lastEnemies != null && lastEnemies.Contains("Enemy_LastBoss")) return Outcome.Boss;
            return Outcome.Early;
        }

        /// <summary>처음 한 번: 게임 도전기록(싱글 최근 100판)으로 지난 연승 역산</summary>
        public static void EnsureBackfill()
        {
            Load();
            if (backfilled) return;
            backfilled = true;
            var runs = RecordData.Instance?.Runs;
            int n = 0;
            if (runs != null)
                foreach (var r in runs.Reverse())   // 오래된 판부터
                {
                    if (r == null) continue;
                    Apply(Single, new[] { Total, r.characterType.ToString() }, Classify(r.level, r.lastEnemies, r.trial), r.trial);
                    n++;
                }
            Save();
            Plugin.Log.LogInfo("지난 도전기록 " + n + "판으로 연승 역산");
        }

        public static void Record(PlayData play, RunResult result)
        {
            EnsureBackfill();
            if (play == null || CoopSession.IsRun) return;                       // 온라인 협동 제외
            if (play.isConsole && !Application.isEditor) return;               // 시드 입력 판 (게임 도전기록과 같은 기준)
            if (play.partyData.Value?.IsTutorial ?? false) return;
            var rec = RunRecord.Create(play, result);
            var sub = SingleCoop.SubOf(play);
            var whos = new List<string> { Total, play.characterType.ToString() };
            if (sub != CharacterType.None && sub != play.characterType) whos.Add(sub.ToString());
            var o = Classify(rec.level, rec.lastEnemies, rec.trial);
            Apply(sub == CharacterType.None ? Single : Coop, whos, o, rec.trial);
            Save();
            Plugin.Log.LogInfo("판 끝: " + (sub == CharacterType.None ? Single : Coop) + " " + string.Join("/", whos) + " " + result + " level " + rec.level + " → " + o);
        }
    }

    /// <summary>게임이 판 결과를 도전기록에 남기는 곳(승리·패배·포기, 이어하기 버리기 포함). 싱글 협동은 게임이 안에서 빼지만 여기서는 셈</summary>
    [HarmonyPatch(typeof(RecordData), nameof(RecordData.Add), new[] { typeof(PlayData), typeof(RunResult) })]
    internal static class RecordAddPatch
    {
        private static void Prefix(PlayData playData, RunResult result)
        {
            try { Streaks.Record(playData, result); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(GrowthUI), "Refresh")]
    internal static class GrowthRefreshPatch
    {
        private static void Postfix(GrowthUI __instance)
        {
            try { Plate.Refresh(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>모험가 길드 패널 아래 연승 표. 크기·자리 고정, 자동 배치에서 빠짐(ignoreLayout). 글자색 2가지(게임 길드 화면과 같은 크림/흐린 색)</summary>
    internal static class Plate
    {
        private const string Name = "BossStreak_Plate";
        private static readonly Vector2 Size = new Vector2(980f, 104f);
        private const float PanelGap = 10f, XFromPanel = -120f;   // 패널 아래 10, NPC 말풍선·닫기 버튼과 겹치지 않는 가운데
        private static readonly Color Cream = new Color(1f, 0.96f, 0.86f, 1f);   // GrowthUI.Cream
        private static readonly Color Sub = new Color(0.72f, 0.68f, 0.62f, 1f);  // GrowthUI.NextColor
        private static readonly AccessTools.FieldRef<GrowthUI, CharacterType> Selected = AccessTools.FieldRefAccess<GrowthUI, CharacterType>("selected");
        private static System.Reflection.MethodInfo newText;

        private static GameObject root;
        private static TextMeshProUGUI head1, head2, single1, single2, coop1, coop2, singleLabel, coopLabel;

        public static void Refresh(GrowthUI ui)
        {
            var panel = ui.transform.Find("Panel") as RectTransform;
            if (panel == null) return;
            if (root == null && !Build(panel)) return;
            root.SetActive(Plugin.Enabled.Value);
            if (!Plugin.Enabled.Value) return;
            root.GetComponent<Image>().raycastTarget = Plugin.ShowGuide.Value;

            Streaks.EnsureBackfill();
            bool ko = Korean;
            var who = Selected(ui);
            head1.text = ko ? "연승" : "Win streak";
            head2.text = (ko ? "연승(vs " : "Streak (vs ") + Msg("Enemy_LastBoss_Name") + ")";
            singleLabel.text = ko ? "싱글" : "Solo";
            coopLabel.text = Msg("Coop_MenuSingle").Replace("모드", "").Trim();   // "싱글 협동" / "Solo Co-op"
            single1.text = Cell(Streaks.Single, who, Streaks.Boss, ko);
            single2.text = Cell(Streaks.Single, who, Streaks.Excal, ko);
            coop1.text = Cell(Streaks.Coop, who, Streaks.Boss, ko);
            coop2.text = Cell(Streaks.Coop, who, Streaks.Excal, ko);
        }

        /// <summary>"블리츠 5 (최고 9) · 전체 7 (최고 9)"</summary>
        private static string Cell(string mode, CharacterType who, string kind, bool ko)
        {
            string best = ko ? "최고" : "best";
            var c = Streaks.Get(mode, who.ToString(), kind);
            var t = Streaks.Get(mode, Streaks.Total, kind);
            return Msg("Character_" + who + "_Name") + " " + c.cur + " <size=80%>(" + best + " " + c.best + ")</size>   ·   "
                 + Msg("Collection_Filter_All") + " " + t.cur + " <size=80%>(" + best + " " + t.best + ")</size>";
        }

        private static bool Build(RectTransform panel)
        {
            var sprite = AssetManager.GetSprite("UI_Guild_Board");
            newText = newText ?? AccessTools.Method(typeof(CoopUI), "NewText");
            if (newText == null) return false;
            root = new GameObject(Name, typeof(RectTransform), typeof(Image), typeof(LayoutElement), typeof(FuncLinkUI));
            root.layer = panel.gameObject.layer;
            root.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)root.transform;
            rt.SetParent(panel, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = Size;
            rt.anchoredPosition = new Vector2(XFromPanel, -panel.sizeDelta.y * 0.5f - PanelGap - Size.y * 0.5f);
            var img = root.GetComponent<Image>();
            if (sprite != null) { img.sprite = sprite; img.type = Image.Type.Sliced; img.pixelsPerUnitMultiplier = 1.5f; }
            else img.color = new Color(0f, 0f, 0f, 0.6f);

            const float row = 31f, labelX = -365f, labelW = 150f, col1X = -110f, col2X = 280f, colW = 380f;
            head1 = Text("Head1", rt, 19f, new Vector2(col1X, row), colW, Sub, TextAlignmentOptions.Center);
            head2 = Text("Head2", rt, 19f, new Vector2(col2X, row), colW, Sub, TextAlignmentOptions.Center);
            singleLabel = Text("SingleLabel", rt, 21f, new Vector2(labelX, 0f), labelW, Sub, TextAlignmentOptions.Left);
            single1 = Text("Single1", rt, 21f, new Vector2(col1X, 0f), colW, Cream, TextAlignmentOptions.Center);
            single2 = Text("Single2", rt, 21f, new Vector2(col2X, 0f), colW, Cream, TextAlignmentOptions.Center);
            coopLabel = Text("CoopLabel", rt, 21f, new Vector2(labelX, -row), labelW, Sub, TextAlignmentOptions.Left);
            coop1 = Text("Coop1", rt, 21f, new Vector2(col1X, -row), colW, Cream, TextAlignmentOptions.Center);
            coop2 = Text("Coop2", rt, 21f, new Vector2(col2X, -row), colW, Cream, TextAlignmentOptions.Center);

            root.GetComponent<FuncLinkUI>().GuideLinkParam = new GuideLinkParam { getName = () => Korean ? "보스 연승" : "Boss streak", getDesc = Rules, direction = Vector2.up };
            Plugin.Log.LogInfo("모험가 길드 연승 표 추가");
            return true;
        }

        private static TextMeshProUGUI Text(string name, Transform parent, float size, Vector2 pos, float width, Color color, TextAlignmentOptions align)
        {
            var t = (TextMeshProUGUI)newText.Invoke(null, new object[] { name, parent, "", size, pos, new Vector2(width, 30f), color, align });
            t.enableWordWrapping = false;
            return t;
        }

        private static string Rules()
        {
            string boss = Msg("Record_Level", 7);
            string ex = Msg("Enemy_LastBoss_Name");
            string t7 = Msg("Coop_Trial", 7);
            return Korean
                ? "• 왼쪽: " + boss + " 보스를 이기면 +1, 그 전에 쓰러지거나 포기하면 0 (모든 시련)\n"
                  + "• 오른쪽: " + t7 + " 판만. " + ex + "를 이기면 +1, 그 전에 쓰러지거나 포기하거나 " + ex + "에 지면 0\n"
                  + "• " + t7 + " 미만 판은 오른쪽을 바꾸지 않음\n"
                  + "• 싱글 협동은 두 캐릭터 모두에 셈. 온라인 협동은 세지 않음\n"
                  + "• 모드 설치 전 싱글 판은 게임 도전기록(최근 100판)으로 셈"
                : "• Left: beat the " + boss + " boss: +1. Falling or giving up before it: 0 (any Ascension)\n"
                  + "• Right: " + t7 + " runs only. Beat " + ex + ": +1. Falling, giving up or losing before winning: 0\n"
                  + "• Runs below " + t7 + " leave the right unchanged\n"
                  + "• Solo Co-op counts for both characters. Online co-op is not counted\n"
                  + "• Solo runs before install are counted from the game's records (last 100)";
        }

        private static bool Korean
        {
            get { try { return Option.Instance?.languageKey == "KOR"; } catch { return false; } }
        }

        private static string Msg(string key, params object[] args)
        {
            try { return Option.Instance?.GetMessageText(key, args) ?? key; } catch { return key; }
        }
    }
}
