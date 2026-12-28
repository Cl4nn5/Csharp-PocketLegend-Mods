using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PocketLegend.CardRightClick
{
    /// <summary>
    /// 우클릭으로 카드 상세보기 창(공식 CardDetailUI, 덱 보기/인벤토리 우클릭과 같은 창)을 연다.
    ///  - 손에 든 카드 (HandCardUI): 공식은 우클릭에 아무 동작이 없음
    ///  - 적 카드 / 보상 화면 카드: 설명창에 카드가 함께 뜨는 칸(FuncLinkUI 의 GuideLinkParam.card)
    ///    예) 적의 공격 의도(IntentUI)가 넣는 방해 카드, 보상 줄(RewardElementUI)의 카드
    ///  - 인벤토리 아이템(ItemUI): 우클릭은 공식 동작(사용) 그대로. Shift+우클릭(Shift+E 포함)이면 사용하지 않고 상세보기
    ///    (공식은 Shift 를 보지 않고 바로 사용하므로, Shift 일 때만 ItemUI.OnPointerDown 을 가로챔. CardMark 는 아이템을 쓰지 않음)
    ///  - 창을 닫는 방법은 공식 그대로 (창 모양·내용은 바꾸지 않음)
    ///  - 카드(손패·덱·적·보상)의 Shift+우클릭은 카드 표식(CardMark 모드)용이라 여기서는 무시
    /// </summary>
    [BepInPlugin(Guid, "Card Right Click", "0.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.cardrightclick";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "우클릭 상세보기";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Guide/ShowGuide";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowGuide;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "ShowGuide") return null;
            return korean ? "사용법 안내" : "Usage hint";
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "전투 화면 왼쪽 아래(게임 조작 안내 위)에 '우클릭: 상세설명' 한 줄 표시");
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        // 게임 낱말 "상세설명"(CardDetail_Title) + 게임의 오른쪽 마우스 그림
        private static string HintText()
        {
            string word = null;
            try { word = Option.Instance?.GetMessageText("CardDetail_Title"); } catch { }
            if (string.IsNullOrEmpty(word) || word == "CardDetail_Title") word = "Details";
            return "<sprite name=MouseR> " + word;
        }

        internal static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        private readonly List<RaycastResult> hits = new List<RaycastResult>();

        // 적 카드 / 보상 카드: 마우스 아래 설명 칸에 카드가 있으면 우클릭으로 열기
        private void Update()
        {
            try { BattleHint.Update("ModHint_0_CardRightClick", 0, Enabled.Value && ShowGuide.Value && !MobileInput.IsMobile, HintText); }
            catch (Exception e) { Log.LogError(e); }
            if (!Enabled.Value || MobileInput.IsMobile || !Input.GetMouseButtonDown(1) || EventSystem.current == null || Shift) return;
            try
            {
                if (Detail.IsOpen) return; // 이미 열려 있으면 공식 닫기 방식에 맡김
                hits.Clear();
                EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = Input.mousePosition }, hits);
                if (hits.Count == 0 || hits[0].gameObject == null) return;
                var top = hits[0].gameObject;
                if (top.GetComponentInParent<HandCardUI>() != null) return; // 손패는 아래 패치에서 처리
                var link = top.GetComponentInParent<FuncLinkUI>();
                if (link == null || link is ItemUI) return;                 // 인벤토리 아이템 우클릭은 공식 동작(사용)
                var card = link.GuideLinkParam?.card;
                if (card != null) Detail.Open(card);
            }
            catch (Exception e) { Log.LogError(e); }
        }
    }

    /// <summary>
    /// 전투 화면 왼쪽 아래 게임 조작 안내(BattleUI.guideDefaultKeyUI, "잡기 / 사용") 바로 위에 한 줄.
    /// 여러 모드의 줄은 이름(ModHint_순번_모드)의 순번대로 아래에서 위로 쌓임.
    /// 게임 UI 는 옮기지 않고(레이아웃 무시), 인벤토리와 겹치면 숨김. 게임 안내와 같은 글꼴·색
    /// </summary>
    internal static class BattleHint
    {
        private static readonly Vector3[] corners = new Vector3[4];
        private static float timer;

        public static void Update(string name, int slot, bool want, Func<string> text)
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.2f;
            var battle = Getable.Get<BattleUI>();
            var guide = battle != null ? battle.guideDefaultKeyUI : null;
            if (guide == null || guide.parent == null) return;
            var parent = (RectTransform)guide.parent;
            var label = parent.Find(name)?.GetComponent<TextMeshProUGUI>();
            if (!want || !guide.gameObject.activeInHierarchy)
            {
                if (label != null && label.gameObject.activeSelf) label.gameObject.SetActive(false);
                return;
            }
            var sample = guide.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null);
            if (sample == null) return;
            if (label == null) label = Create(parent, name, sample);
            label.fontSizeMax = sample.fontSize * 0.8f;
            label.text = text();
            // 게임 안내의 위쪽 왼쪽 (부모 기준)
            // 실제로 그려진 글자 범위 기준 (게임 안내 글자는 칸 밖으로 넘쳐 그려짐)
            float top = float.MinValue, left = float.MaxValue;
            foreach (var t in guide.GetComponentsInChildren<TMP_Text>(false))
            {
                if (t == label) continue;
                var b = t.textBounds;
                if (b.size.x <= 0f) continue;
                Vector2 hi = parent.InverseTransformPoint(t.transform.TransformPoint(b.max));
                Vector2 lo = parent.InverseTransformPoint(t.transform.TransformPoint(b.min));
                top = Mathf.Max(top, Mathf.Max(hi.y, lo.y)); left = Mathf.Min(left, Mathf.Min(hi.x, lo.x));
            }
            guide.GetWorldCorners(corners);
            foreach (var w in corners) { Vector2 p = parent.InverseTransformPoint(w); top = Mathf.Max(top, p.y); if (left == float.MaxValue) left = p.x; }
            float size = sample.fontSize * 0.8f, line = size * 1.2f;   // 게임 안내보다 조금 작게 (모드 안내임을 구분, 인벤토리와 거리 확보)
            int index = 0;   // 켜져 있는 다른 모드 줄 가운데 순번이 더 작은 것의 개수
            for (int i = 0; i < parent.childCount; i++)
            {
                var c = parent.GetChild(i);
                if (c == label.transform || !c.gameObject.activeSelf || !c.name.StartsWith("ModHint_")) continue;
                var parts = c.name.Split('_');
                if (parts.Length > 1 && int.TryParse(parts[1], out var other) && other < slot) index++;
            }
            var rt = label.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0f);
            rt.sizeDelta = new Vector2(340f, line);
            rt.localPosition = new Vector3(left, top + 4f + index * line, 0f);
            // 인벤토리와 겹치면 숨김 (가리지 않기)
            bool overlap = false;
            var inv = Getable.Get<InventoryBattleUI>();
            if (inv != null && inv.inventoryUI != null)
                {
                var r = WorldRect(rt);
                float m = r.height * 0.25f;   // 테두리에 붙지 않게 여유
                overlap = Rect.MinMaxRect(r.xMin, r.yMin, r.xMax, r.yMax + m).Overlaps(WorldRect((RectTransform)inv.inventoryUI.transform));
            }
            if (label.gameObject.activeSelf == overlap) label.gameObject.SetActive(!overlap);
        }

        private static Rect WorldRect(RectTransform rt)
        {
            rt.GetWorldCorners(corners);
            float x0 = Mathf.Min(corners[0].x, corners[2].x), x1 = Mathf.Max(corners[0].x, corners[2].x);
            float y0 = Mathf.Min(corners[0].y, corners[2].y), y1 = Mathf.Max(corners[0].y, corners[2].y);
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        private static TextMeshProUGUI Create(RectTransform parent, string name, TMP_Text sample)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<TextMeshProUGUI>();
            t.font = sample.font;
            t.fontSharedMaterial = sample.fontSharedMaterial;
            t.spriteAsset = sample.spriteAsset;
            t.fontSize = sample.fontSize;
            t.enableAutoSizing = true;
            t.fontSizeMin = Mathf.Max(10f, sample.fontSize * 0.6f);
            t.fontSizeMax = sample.fontSize;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.enableWordWrapping = false;
            t.alignment = TextAlignmentOptions.BottomLeft;
            t.color = sample.color;
            t.raycastTarget = false;
            return t;
        }
    }

    internal static class Patches
    {
        // 인벤토리 아이템 Shift+우클릭 → 상세보기 (공식 우클릭 = 사용은 막음)
        [HarmonyPrefix, HarmonyPatch(typeof(ItemUI), nameof(ItemUI.OnPointerDown))]
        private static bool ItemUI_OnPointerDown(ItemUI __instance, PointerEventData eventData)
        {
            try
            {
                if (!Plugin.Enabled.Value || MobileInput.IsMobile || eventData.button != PointerEventData.InputButton.Right || !Plugin.Shift) return true;
                if (PickUI.Current != null || __instance.ItemParam == null) return true; // 끌고 있는 중에는 공식 동작
                Detail.Open(__instance.ItemParam);
                return false;
            }
            catch (Exception e) { Plugin.Log.LogError(e); return true; }
        }

        // 손패 카드 우클릭 (공식 HandCardUI.OnPointerClick 은 모바일 탭만 처리)
        [HarmonyPostfix, HarmonyPatch(typeof(HandCardUI), nameof(HandCardUI.OnPointerClick))]
        private static void HandCardUI_OnPointerClick(HandCardUI __instance, PointerEventData eventData)
        {
            try
            {
                if (!Plugin.Enabled.Value || MobileInput.IsMobile || eventData.button != PointerEventData.InputButton.Right || Plugin.Shift) return;
                if (PickUI.Current != null) return; // 카드를 끌고 있는 중에는 열지 않음
                var card = __instance.Parameter?.CardData;
                if (card != null) Detail.Open(card.ItemParam);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    internal static class Detail
    {
        public static bool IsOpen
        {
            get
            {
                var ui = Getable.Get<CardDetailUI>();
                return ui != null && ui.gameObject.activeInHierarchy;
            }
        }

        public static void Open(ItemParam card)
        {
            var ui = Getable.Get<CardDetailUI>();
            if (ui == null) return;
            ui.Open(card);
        }
    }
}
