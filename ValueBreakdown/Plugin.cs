using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace PocketLegend.ValueBreakdown
{
    /// <summary>
    /// 추가분이 합쳐서 보이는 수치를 "합계(기본+추가)"로 나눠 보여 준다. 설명 문구(InvenBehavior.Descript)를 고치므로
    /// 마우스를 올린 설명창과 상세보기(CardDetailUI) 모두 같음.
    ///  - 풍신기(Weapon_PercentByEmpty): 기본 = 아이템 값(GetValue), 추가 = 빈 칸 수 × 칸당 % (게임 GetHpPercent 의 합계 - 기본)
    ///    한국어: 끝 줄 "(위 수치에 포함)" → "(위 수치 = 5%+11%)"
    ///      (합계 옆 "16%(5%+11%)(3) 피해" 로 넣으면 설명창에서 "피해"가 다음 줄로 밀려 6줄이 됨. 끝 줄은 짧아서 큰 수도 5줄 유지)
    ///    영어: 첫 줄 "Deal 16%(5%+11%) of ..." 괄호만 80% 크기 (합계 100% 이상이면 줄이 넘쳐서 넣지 않음)
    ///    그 밖의 언어는 그대로
    ///  - 덱 보기처럼 인벤토리가 없는 원래 수치(isOrigin)나 추가분이 0 이면 그대로
    ///  - 비슷한 문구의 고고 무기(Weapon_DurabilityPercentDamage, 남은 내구도마다)는 기본값이 없이 전부 내구도 × % 라서 나눌 것이 없음
    /// </summary>
    [BepInPlugin(Guid, "Value Breakdown", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.valuebreakdown";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "수치 분해 표시";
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

    [HarmonyPatch(typeof(Weapon_PercentByEmpty), nameof(Weapon_PercentByEmpty.Descript))]
    internal static class PercentByEmptyPatch
    {
        private static readonly Func<Weapon_PercentByEmpty, ItemParam, bool, float> HpPercent =
            AccessTools.MethodDelegate<Func<Weapon_PercentByEmpty, ItemParam, bool, float>>(AccessTools.Method(typeof(Weapon_PercentByEmpty), "GetHpPercent"));

        private static void Postfix(Weapon_PercentByEmpty __instance, ItemParam itemParameter, bool isOrigin, ref string __result)
        {
            try
            {
                if (!Plugin.Enabled.Value || isOrigin || itemParameter == null || string.IsNullOrEmpty(__result)) return;
                float total = HpPercent(__instance, itemParameter, false);
                float baseValue = itemParameter.GetValue(false);
                float extra = total - baseValue;
                if (extra <= 0.001f) return;
                string part = baseValue.ToString("0.##") + "%+" + extra.ToString("0.##") + "%";
                string lang = Option.Instance?.languageKey;
                if (lang == "KOR")
                {
                    const string Included = "(위 수치에 포함)";
                    if (__result.Contains(Included)) __result = __result.Replace(Included, "(위 수치 = " + part + ")");
                }
                else if (lang == "ENG" && total < 100f)
                {
                    string key = total.ToString("0.##") + "%";
                    int at = __result.IndexOf(key, StringComparison.Ordinal);   // 문구의 첫 수치({0})가 합계
                    if (at >= 0) __result = __result.Insert(at + key.Length, "<size=80%>(" + part + ")</size>");
                }
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}
