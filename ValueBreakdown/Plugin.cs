using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace PocketLegend.ValueBreakdown
{
    /// <summary>
    /// 추가분이 합쳐서 보이는 수치를 "합계(기본+추가)"로 나눠 보여 준다. 예) "방어 5(3+2) 획득", "16%(5+11)".
    /// 마우스를 올린 설명창에 보임 (상세보기 CardDetailUI 는 게임이 원래 수치로 그려서 그대로).
    /// 0.3.0: 배고픔(음식 0)일 때 지도 칸 설명창의 "♥-30%" 뒤에 실제로 잃을 체력 "(11)" (옵션 HungerHp).
    ///        게임 계산식 PlayerData.Food_OnChanged: Hp -= Mathf.RoundToInt(Hp * 0.3f) — 유물 보정 없음, 같은 식으로 계산
    ///  - 풍신기(Weapon_PercentByEmpty): 기본 = 아이템 값(GetValue), 추가 = 빈 칸 수 × 칸당 % (게임 GetHpPercent 의 합계 - 기본)
    ///    모든 언어: 첫 수치 "16%" 뒤에 "(5+11)" (괄호는 80% 크기). 끝 줄 "(위 수치에 포함)" 은 게임 원문 그대로
    ///    (설명창이 5→6줄로 늘 수 있음 — 사용자 결정으로 다른 아이템과 같은 형식으로 통일)
    ///  - 덱 보기처럼 인벤토리가 없는 원래 수치(isOrigin)나 추가분이 0 이면 그대로
    ///  - 비슷한 문구의 고고 무기(Weapon_DurabilityPercentDamage, 남은 내구도마다)는 기본값이 없이 전부 내구도 × % 라서 나눌 것이 없음
    /// </summary>
    [BepInPlugin(Guid, "Value Breakdown", "0.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.valuebreakdown";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "수치 분해 표시";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Options/HungerHp";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> HungerHp;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (key == "HungerHp") return value == null ? (korean ? "배고픔 체력 손실 표시" : "Hunger HP loss") : null;
            return null;
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            HungerHp = Config.Bind("Options", "HungerHp", true, "배고픔일 때 지도 칸 설명창의 '♥-30%' 뒤에 실제로 잃을 체력 표시");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }
    }

    /// <summary>
    /// 스택·누적으로 달라지는 수치 전반: 게임은 InvenBehavior.GetValueDescription 에서 GetValue(isOrigin:false)
    /// (= 기본 + 아이템 고유 누적 + 유물·버프 등 보정)를 숫자 하나로 만든다. 여기에 "(기본±증가)"를 작게 붙인다.
    ///  예) 팔괘자의: "방어 5(3+2) 획득"  — 기본 = GetValue(isOrigin:true) (강화까지 포함한 원래 수치)
    ///  - 원래 수치를 보여 주는 곳(isOrigin), 차이가 0, 기본이 0 이면 그대로
    ///  - "{0}%" 문구는 "15%(5+10)" 가 되도록 % 를 앞으로 옮김(Option.GetMessageText 후처리)
    /// </summary>
    [HarmonyPatch(typeof(InvenBehavior), nameof(InvenBehavior.GetValueDescription))]
    internal static class ValueDescriptionPatch
    {
        internal const string Open = "<size=80%>(";
        internal const string Close = ")</size>";

        private static void Postfix(InvenBehavior __instance, ItemParam itemParameter, bool isOrigin, ref string __result)
        {
            try
            {
                if (!Plugin.Enabled.Value || isOrigin || itemParameter == null || string.IsNullOrEmpty(__result)) return;
                int total = itemParameter.GetValue(false) + CoopItems.PendingWeaponBonus(__instance);
                int baseValue = itemParameter.GetValue(true);
                int extra = total - baseValue;
                if (extra == 0 || baseValue == 0) return;
                __result += Open + baseValue + (extra > 0 ? "+" : "-") + Math.Abs(extra) + Close;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(Option), nameof(Option.GetMessageText))]
    internal static class PercentOrderPatch
    {
        private static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || !__result.Contains(ValueDescriptionPatch.Close + "%")) return;
            __result = System.Text.RegularExpressions.Regex.Replace(__result,
                @"(<size=80%>\([^)<]*\)</size>)%", "%$1");
        }
    }

    /// <summary>배고픔: 지도 칸 설명창(와 이동 연출 문구)의 "♥-30%" → "♥-30%(11)"</summary>
    [HarmonyPatch(typeof(MapPointUI), nameof(MapPointUI.GetMoveCostText))]
    internal static class HungerCostPatch
    {
        private const string Key = "<sprite name=HP>-30%";

        private static void Postfix(ref string __result)
        {
            try
            {
                if (!Plugin.Enabled.Value || !Plugin.HungerHp.Value || string.IsNullOrEmpty(__result)) return;
                int at = __result.IndexOf(Key, StringComparison.Ordinal);
                var player = PlayData.Instance?.Value?.playerData;
                if (at < 0 || player == null) return;
                int loss = UnityEngine.Mathf.RoundToInt(player.Hp * 0.3f);
                __result = __result.Insert(at + Key.Length, ValueDescriptionPatch.Open + loss + ValueDescriptionPatch.Close);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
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
                string part = baseValue.ToString("0.##") + "+" + extra.ToString("0.##");
                string key = total.ToString("0.##") + "%";
                int at = __result.IndexOf(key, StringComparison.Ordinal);   // 문구의 첫 수치({0})가 합계
                if (at >= 0) __result = __result.Insert(at + key.Length, ValueDescriptionPatch.Open + part + ValueDescriptionPatch.Close);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}
