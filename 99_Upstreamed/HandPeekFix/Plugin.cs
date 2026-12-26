using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace PocketLegend.HandPeekFix
{
    /// <summary>
    /// 공식 "손패 엿보기"(빌드 27595169, 선택 창을 접은 채 손패에 마우스 올리기)에서
    /// 카드가 커졌다 작아졌다를 반복하는 문제 보정.
    ///
    /// 원인: HandUI.FindCard 가 마우스 판정을 cardRectUI(올라가는 애니메이션으로 움직이는 카드 그림)로 한다.
    ///       카드가 올라가면 마우스가 카드 밖으로 빠지고 → 내려가면 다시 걸리고 → 반복.
    ///       이웃 카드가 대신 걸리면 두 장이 번갈아 올라간다.
    /// 방법: 평소 마우스 호버처럼 움직이지 않는 영역 pickupRectUI(카드가 놓인 자리에 고정)로 판정한다.
    ///       FindCard 를 부르는 곳은 SelectDeckUI 의 엿보기 하나뿐이라 다른 동작에는 영향 없음.
    /// 개발사가 고치면 필요 없어지는 임시 보정.
    /// → 2026-12-26 게임 업데이트(빌드 27647331)에서 개발사가 고쳐서 제거. 배포 제외, 소스만 보관
    /// </summary>
    [BepInPlugin(Guid, "Hand Peek Fix", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.handpeekfix";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "손패 엿보기 보정";
        public const bool SingleOnly = false;
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private static readonly AccessTools.FieldRef<HandUI, ObservableList<HandCardUI>> CardsRef =
            AccessTools.FieldRefAccess<HandUI, ObservableList<HandCardUI>>("handCardUIs");

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            if (AccessTools.Method(typeof(HandUI), "FindCard") == null)
            {
                Log.LogWarning("HandUI.FindCard 없음 (게임 버전이 다름) → 보정하지 않음");
                return;
            }
            new Harmony(Guid).PatchAll(typeof(Plugin));
        }

        [HarmonyPrefix, HarmonyPatch(typeof(HandUI), "FindCard")]
        private static bool FindCard_Prefix(HandUI __instance, Vector2 screenPosition, Camera camera, HandCardUI current, ref HandCardUI __result)
        {
            if (!Enabled.Value) return true;
            try
            {
                var cards = CardsRef(__instance);
                if (cards == null) return true;

                // 이미 올라온 카드를 먼저: 마우스가 그 카드의 고정 영역 안이면 유지 (경계에서 이웃 카드로 넘어가지 않게)
                if (current != null && cards.Contains(current) && IsHit(current, screenPosition, camera))
                {
                    __result = current;
                    return false;
                }

                // 나머지는 위에 그려진(형제 순서가 뒤인) 카드부터
                HandCardUI best = null;
                int bestIndex = int.MinValue;
                foreach (var card in cards)
                {
                    if (!IsHit(card, screenPosition, camera)) continue;
                    int index = card.transform.GetSiblingIndex();
                    if (index > bestIndex) { best = card; bestIndex = index; }
                }
                __result = best;
                return false;
            }
            catch (Exception e)
            {
                Log.LogError(e);
                return true; // 문제가 있으면 원래 동작으로
            }
        }

        private static bool IsHit(HandCardUI card, Vector2 screenPosition, Camera camera)
        {
            if (card == null || !card.isActiveAndEnabled) return false;
            RectTransform area = card.pickupRectUI != null ? card.pickupRectUI : card.cardRectUI;
            return RectTransformUtility.RectangleContainsScreenPoint(area, screenPosition, camera);
        }
    }
}
