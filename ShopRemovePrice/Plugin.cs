using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace PocketLegend.ShopRemovePrice
{
    /// <summary>
    /// 상점 "카드 제거" 설명창에 다음 제거 가격을 한 줄 더한다.
    ///  - 가격은 게임 공식 그대로 계산: ShopUI.GetCardRemovePrice (제거 횟수 +1 로 계산) → PlayData.ShopCalc (할인 유물 등)
    ///  - 설명창이 열릴 때마다 다시 계산하므로 유물이 바뀌어도 맞음
    /// </summary>
    [BepInPlugin(Guid, "Shop Remove Price", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.shopremoveprice";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "다음 제거 가격";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Patches));
        }
    }

    internal static class Patches
    {
        private static readonly Func<ShopUI, PlayData, int> BasePrice =
            AccessTools.MethodDelegate<Func<ShopUI, PlayData, int>>(AccessTools.Method(typeof(ShopUI), "GetCardRemovePrice"));
        private static readonly Func<ShopUI, ProductUI> GetRemoveProduct =
            AccessTools.MethodDelegate<Func<ShopUI, ProductUI>>(AccessTools.PropertyGetter(typeof(ShopUI), "CardRemoveProduct"));

        // 상점 특수 상품(카드 제거)이 설정된 뒤 설명 글에 한 줄 덧붙임
        [HarmonyPostfix, HarmonyPatch(typeof(ShopUI), "SetupSpecialProducts")]
        private static void ShopUI_SetupSpecialProducts(ShopUI __instance, PlayData playData)
        {
            try
            {
                var product = GetRemoveProduct(__instance);
                var guide = product != null && product.relicUI != null ? product.relicUI.GuideLinkParam : null;
                if (guide == null || guide.getDesc == null) return;
                var original = guide.getDesc;
                var shop = __instance;
                guide.getDesc = () =>
                {
                    string text = original();
                    if (!Plugin.Enabled.Value) return text;
                    int? next = NextPrice(shop, playData);
                    if (next == null) return text;
                    string line = Ko ? $"다음 제거 가격: <sprite name=Gold> {next}" : $"Next removal: <sprite name=Gold> {next}";
                    return text + "\n" + line;
                };
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        /// <summary>한 번 더 제거한 뒤의 가격. 게임 공식을 제거 횟수만 +1 해서 부르고 바로 되돌림</summary>
        private static int? NextPrice(ShopUI shop, PlayData playData)
        {
            if (shop == null || playData == null) return null;
            int saved = playData.shopCardRemoveCount;
            int price;
            try
            {
                playData.shopCardRemoveCount = saved + 1;
                price = BasePrice(shop, playData);
            }
            catch { return null; }
            finally { playData.shopCardRemoveCount = saved; }
            return playData.ShopCalc.InvokeAll(price);
        }

        private static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return true; }
            }
        }
    }
}
