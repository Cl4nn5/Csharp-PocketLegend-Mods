using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace PocketLegend.AltarLeaveConfirm
{
    /// <summary>
    /// 제단에서 바칠 양을 골라 놓고(수량 1 이상) '확인'을 누르지 않은 채 '나가기'를 누르면 게임 확인창(PopupUI)으로 한 번 묻는다.
    ///   "투입하지 않은 강화석 3이 있습니다.\n정말 나가겠습니까?" (남은 칸만, 제단 화면 왼쪽부터, 낱말은 게임 번역 Resources_X_Name)
    /// - 판단: AltarUI.slots 중 투입 완료(playData.altar)가 아니고 pending > 0 인 칸. 아무것도 안 골랐으면 그대로 나감
    /// - 나가기 버튼의 Click(ButtonUI.Click) 앞에서 막음 → 마우스·패드 같은 경로. 확인하면 원래 나가기(OnClick: 협동 대기 포함)를 그대로 부름
    /// - 골라 둔 양은 손대지 않음 (취소하면 그대로 남아 이어서 확인 가능)
    /// </summary>
    [BepInPlugin(Guid, "Altar Leave Confirm", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.altarleaveconfirm";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "제단 나가기 확인";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }
    }

    [HarmonyPatch(typeof(ButtonUI), nameof(ButtonUI.Click))]
    internal static class ExitPatch
    {
        private static bool passing;   // 확인창에서 '확인' → 원래 나가기 그대로

        private static bool Prefix(ButtonUI __instance)
        {
            if (passing) return true;
            try
            {
                if (!Plugin.Enabled.Value) return true;
                var altar = Getable.Get<AltarUI>();
                if (altar == null || !altar.isActiveAndEnabled || !ReferenceEquals(__instance, altar.exitButtonUI)) return true;
                var play = PlayData.Instance?.Value;
                if (play == null || altar.slots == null) return true;
                // 제단 화면 왼쪽부터 (slots 배열 순서는 화면 순서와 다름: 강화석·음식·체력·골드 / 화면은 체력·골드·강화석·음식)
                var left = altar.slots.Where(s => s != null && s.pending > 0 && !play.altar.Contains(s.altarType))
                    .OrderBy(s => s.buttonUI != null ? s.buttonUI.transform.position.x : 0f).ToList();
                if (left.Count == 0) return true;
                var popup = Getable.Get<PopupUI>();
                if (popup == null) return true;
                if (popup.IsOpen) return false;
                var button = __instance;
                popup.Open(() => Message(left), () =>
                {
                    passing = true;
                    try { button.Click(); } finally { passing = false; }
                });
                Plugin.Log.LogInfo("제단 나가기 확인: 투입 안 함 " + string.Join(", ", left.Select(s => s.altarType + " " + s.pending)));
                return false;
            }
            catch (Exception e) { Plugin.Log.LogError(e); return true; }
        }

        private static string Message(List<AltarUI.SlotUI> left)
        {
            string list = string.Join(", ", left.Select(s => Msg("Resources_" + Key(s.altarType) + "_Name") + " " + s.pending));
            if (Korean) return "투입하지 않은 " + list + Josa(left[left.Count - 1].pending) + " 있습니다.\n정말 나가겠습니까?";
            return "You have not inserted " + list + " yet.\nLeave anyway?";
        }

        private static string Key(AltarType t)
            => t == AltarType.Hp ? "HP" : t == AltarType.Gold ? "Money" : t == AltarType.Food ? "Food" : t == AltarType.EnhanceCoin ? "EnhanceCoin" : t.ToString();

        /// <summary>숫자 읽는 소리의 끝 받침: 0영 1일 3삼 6육 7칠 8팔 (10 단위는 십·백 → 받침) → "이", 2이 4사 5오 9구 → "가"</summary>
        private static string Josa(int n)
        {
            int d = n % 10;
            if (d == 0) return "이";
            return d == 2 || d == 4 || d == 5 || d == 9 ? "가" : "이";
        }

        private static bool Korean
        {
            get { try { return Option.Instance?.languageKey == "KOR"; } catch { return false; } }
        }

        private static string Msg(string key)
        {
            try { return Option.Instance?.GetMessageText(key) ?? key; } catch { return key; }
        }
    }
}
