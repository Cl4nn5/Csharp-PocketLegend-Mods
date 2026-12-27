using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PocketLegend.RelicPeek
{
    /// <summary>
    /// 카드 선택 창처럼 화면을 어둡게 덮는 창이 떠서 왼쪽 위 유물 줄을 볼 수도, 마우스를 올려 설명을 볼 수도 없을 때,
    /// Ctrl+Alt 를 누르고 있는 동안 유물 줄을 그 창 위로 올려 보이게 하고 마우스를 올리면 설명도 뜨게 한다.
    ///  - 보상 화면(카드 선택 SelectItemUI / 전투 보상 RewardUI)이 떠 있을 때만 동작
    ///  - 방법: 누르는 동안만 유물 줄(PlayerRelicUI)에 Canvas(정렬 순서 덮어쓰기) + GraphicRaycaster + CanvasGroup(alpha 1) 를 붙여
    ///    지금 떠 있는 맨 위 창보다 한 칸 위로 올림. 설명창 캔버스가 그보다 아래면 그동안만 한 칸 더 위로.
    ///    떼면 붙인 것을 모두 없앰 (남겨 두면 평소에 유물에 마우스가 닿지 않아 설명이 안 뜸)
    ///  - 화면 안 안내: 보상 화면에서 유물 줄이 가려진 동안 유물 줄 오른쪽 옆에 "Ctrl+Alt: 유물" 한 줄
    ///    (유물 아래는 설명창이 뜨는 자리라 피함). '유물' 은 게임 번역(Collection_Tab_Relic). 모드 관리에서 끌 수 있음 (ShowGuide)
    ///  - 유물 줄의 위치·크기는 건드리지 않음
    /// </summary>
    [BepInPlugin(Guid, "Relic Peek", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.relicpeek";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "유물 강제 보기";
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
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "보상 화면에서 유물 줄이 가려졌을 때 유물 줄 오른쪽에 'Ctrl+Alt: 유물' 한 줄 표시");
        }

        private void LateUpdate()
        {
            try { Peek.Tick(); }
            catch (Exception e)
            {
                Log.LogError(e);
                Peek.Restore();
                enabled = false;   // 매 프레임 오류가 쌓이지 않게 멈춤
            }
        }
    }

    internal static class Peek
    {
        private const string HintName = "RelicPeek_Hint";
        private static PlayerRelicUI relicUI;
        private static Canvas canvas;
        private static GraphicRaycaster raycaster;
        private static TextMeshProUGUI hint;
        private static bool raised;
        private static CanvasGroup group;
        private static bool ownCanvas, ownGroup;   // 우리가 붙인 것만 없앰 (원래 있던 것은 값만 되돌림)
        private static float groupAlpha;
        private static bool groupIgnore, canvasOverride;
        private static int canvasLayer, canvasOrder;
        private static Canvas raisedGuide;
        private static int guideOrder;
        private static float timer;
        private static bool blocked;
        private static int hintOrder;
        private static bool hintOrderDirty = true;
        private static readonly List<RaycastResult> hits = new List<RaycastResult>();

        public static bool Held =>
            Application.isFocused
            && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));

        public static void Tick()
        {
            var ui = Getable.Get<PlayerRelicUI>();
            if (ui != relicUI) { Restore(); relicUI = ui; canvas = null; raycaster = null; hint = null; }
            bool active = Plugin.Enabled.Value && ui != null && ui.isActiveAndEnabled && ui.elementParent != null && ui.elementParent.childCount > 0
                && RewardOpen();
            if (!active) { Restore(); SetHint(false); return; }

            bool held = Held;
            if (held && !raised) Raise();
            else if (!held && raised) Restore();

            // 가려졌는지는 0.2초마다만 검사
            timer -= Time.unscaledDeltaTime;
            if (timer <= 0f) { timer = 0.2f; blocked = !raised && IsBlocked(); hintOrderDirty = true; }
            SetHint(Plugin.ShowGuide.Value && !raised && blocked);
        }

        /// <summary>보상 화면(카드 선택 / 전투 보상)이 떠 있는지</summary>
        private static bool RewardOpen()
        {
            var sel = Getable.Get<SelectItemUI>();
            if (sel != null && sel.isActiveAndEnabled) return true;
            var rew = Getable.Get<RewardUI>();
            return rew != null && rew.isActiveAndEnabled;
        }

        private static void Raise()
        {
            var go = relicUI.gameObject;
            canvas = go.GetComponent<Canvas>();
            ownCanvas = canvas == null;
            if (ownCanvas) canvas = go.AddComponent<Canvas>();
            else { canvasOverride = canvas.overrideSorting; canvasLayer = canvas.sortingLayerID; canvasOrder = canvas.sortingOrder; }
            raycaster = go.GetComponent<GraphicRaycaster>() == null ? go.AddComponent<GraphicRaycaster>() : null;
            var guideCanvas = GuideCanvas();
            var root = Host();
            int top = TopOrder(canvas);
            canvas.overrideSorting = true;
            canvas.sortingLayerID = root.sortingLayerID;
            canvas.sortingOrder = top + 1;
            // 완전히 불투명하게: 위쪽 반투명 효과(다른 모드의 화면 확인 모드 등)를 무시하고 alpha 1
            group = go.GetComponent<CanvasGroup>();
            ownGroup = group == null;
            if (ownGroup) group = go.AddComponent<CanvasGroup>();
            groupAlpha = group.alpha; groupIgnore = group.ignoreParentGroups;
            group.alpha = 1f; group.ignoreParentGroups = true;
            if (guideCanvas != null && guideCanvas.sortingLayerID == canvas.sortingLayerID && guideCanvas.sortingOrder <= canvas.sortingOrder)
            {
                raisedGuide = guideCanvas;
                guideOrder = guideCanvas.sortingOrder;
                guideCanvas.sortingOrder = canvas.sortingOrder + 1;
            }
            raised = true;
        }

        /// <summary>설명창이 그려지는 캔버스 (GuideLinkUI 의 가장 가까운 캔버스, 없으면 CommonUI)</summary>
        private static Canvas GuideCanvas()
        {
            var g = GuideLinkUI.Instance;
            return g != null ? g.GetComponentInParent<Canvas>() : Getable.Get<CommonUI>()?.GetComponent<Canvas>();
        }

        /// <summary>유물 줄을 담고 있는 게임 캔버스 (SceneCanvas/SafeArea/UI, 정렬 층 OverUI). 덮는 창도 이 안에 있음</summary>
        private static Canvas Host() => relicUI.transform.parent.GetComponentInParent<Canvas>();

        /// <summary>지금 떠 있는 맨 위 창의 정렬 순서 (설명창 캔버스, 우리 캔버스 제외)</summary>
        private static int TopOrder(Canvas self)
        {
            var guideCanvas = GuideCanvas();
            var host = Host();
            int layer = host.sortingLayerID, top = host.sortingOrder;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>())
            {
                if (c == null || c == canvas || c == guideCanvas || !c.isActiveAndEnabled) continue;
                if (hint != null && c.gameObject == hint.gameObject) continue;
                if (!c.isRootCanvas && !c.overrideSorting) continue;
                if (c.sortingLayerID != layer) continue;
                top = Mathf.Max(top, c.sortingOrder);
            }
            return top;
        }

        public static void Restore()
        {
            if (!raised) return;
            raised = false;
            // 붙인 것을 모두 없앰 (GraphicRaycaster 가 Canvas 에 의존하므로 먼저)
            if (raycaster != null) UnityEngine.Object.DestroyImmediate(raycaster);
            if (group != null)
            {
                if (ownGroup) UnityEngine.Object.DestroyImmediate(group);
                else { group.alpha = groupAlpha; group.ignoreParentGroups = groupIgnore; }
            }
            if (canvas != null)
            {
                if (ownCanvas) UnityEngine.Object.DestroyImmediate(canvas);
                else { canvas.overrideSorting = canvasOverride; canvas.sortingLayerID = canvasLayer; canvas.sortingOrder = canvasOrder; }
            }
            raycaster = null; group = null; canvas = null;
            if (raisedGuide != null) raisedGuide.sortingOrder = guideOrder;
            raisedGuide = null;
        }

        /// <summary>첫 유물 가운데에서 클릭이 유물 줄보다 다른 창에 먼저 닿으면 가려진 것</summary>
        private static bool IsBlocked()
        {
            var es = EventSystem.current;
            if (es == null) return false;
            var first = relicUI.elementParent.GetChild(0) as RectTransform;
            if (first == null || !first.gameObject.activeInHierarchy) return false;
            var cam = relicUI.GetComponentInParent<Canvas>()?.rootCanvas;
            Camera eventCam = cam != null && cam.renderMode != RenderMode.ScreenSpaceOverlay ? cam.worldCamera : null;
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(eventCam, first.TransformPoint(first.rect.center));
            hits.Clear();
            es.RaycastAll(new PointerEventData(es) { position = screen }, hits);
            if (hits.Count == 0 || hits[0].gameObject == null) return false;
            return !hits[0].gameObject.transform.IsChildOf(relicUI.transform);
        }

        /// <summary>유물 줄 오른쪽 옆에 한 줄 (안내 자신의 캔버스로 덮는 창 위에 보임)</summary>
        private static void SetHint(bool want)
        {
            if (!want)
            {
                if (hint != null && hint.gameObject.activeSelf) hint.gameObject.SetActive(false);
                return;
            }
            if (hint == null) hint = Create();
            if (hint == null) return;
            // 안내만 덮는 창 위로 보이게: 안내 자신의 캔버스 정렬만 올림 (유물 줄은 누르기 전까지 그대로 가려져 있음, 클릭도 받지 않음)
            var hc = hint.GetComponent<Canvas>();
            hc.overrideSorting = true;
            hc.sortingLayerID = Host().sortingLayerID;
            if (hintOrderDirty) { hintOrder = TopOrder(hc) + 1; hintOrderDirty = false; }   // 0.2초마다만 다시 셈
            int order = hintOrder;
            if (hc.sortingOrder != order) hc.sortingOrder = order;
            hint.text = "Ctrl+Alt: " + RelicWord();
            Place();
            if (!hint.gameObject.activeSelf) hint.gameObject.SetActive(true);
        }

        private static void Place()
        {
            var parent = (RectTransform)relicUI.transform;
            float right = float.MinValue, top = float.MinValue, bottom = float.MaxValue;
            var corners = new Vector3[4];
            foreach (RectTransform child in relicUI.elementParent)
            {
                if (!child.gameObject.activeInHierarchy) continue;
                child.GetWorldCorners(corners);
                foreach (var w in corners)
                {
                    Vector2 p = parent.InverseTransformPoint(w);
                    right = Mathf.Max(right, p.x); top = Mathf.Max(top, p.y); bottom = Mathf.Min(bottom, p.y);
                }
            }
            if (right == float.MinValue) return;
            var rt = hint.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = new Vector2(260f, 30f);
            var pos = new Vector3(right + 12f, (top + bottom) * 0.5f, 0f);
            if (rt.localPosition != pos) rt.localPosition = pos;
        }

        private static TextMeshProUGUI Create()
        {
            // 글꼴·색은 전투 화면 왼쪽 아래 게임 조작 안내와 같게
            var guide = Getable.Get<BattleUI>()?.guideDefaultKeyUI;
            var sample = guide != null ? guide.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null) : null;
            if (sample == null) sample = relicUI.GetComponentInParent<Canvas>()?.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null);
            if (sample == null) return null;
            var go = new GameObject(HintName, typeof(RectTransform), typeof(Canvas), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            go.layer = relicUI.gameObject.layer;
            go.transform.SetParent(relicUI.transform, false);
            var t = go.GetComponent<TextMeshProUGUI>();
            t.font = sample.font;
            t.fontSharedMaterial = sample.fontSharedMaterial;
            t.spriteAsset = sample.spriteAsset;
            t.enableAutoSizing = true;
            t.fontSizeMax = sample.fontSize * 0.8f;
            t.fontSizeMin = Mathf.Max(10f, sample.fontSize * 0.5f);
            t.fontSize = t.fontSizeMax;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.enableWordWrapping = false;
            t.alignment = TextAlignmentOptions.MidlineLeft;
            t.color = sample.color;
            t.raycastTarget = false;
            return t;
        }

        // 게임 낱말 "유물"(Collection_Tab_Relic). 못 읽으면 한국어·영어
        private static string RelicWord()
        {
            string word = null;
            try { word = Option.Instance?.GetMessageText("Collection_Tab_Relic"); } catch { }
            if (string.IsNullOrEmpty(word) || word == "Collection_Tab_Relic")
            {
                bool ko = false;
                try { ko = Option.Instance?.languageKey == "KOR"; } catch { }
                word = ko ? "유물" : "Relics";
            }
            return word;
        }
    }
}
