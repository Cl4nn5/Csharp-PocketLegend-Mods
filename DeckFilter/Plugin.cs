using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PocketLegend.DeckFilter
{
    /// <summary>
    /// "아이템"(덱 보기, PlayerDeckUI) 화면에 태그 필터 패널을 붙인다.
    ///  - 태그 = 덱에 있는 카드들의 키워드(카드에 마우스를 올리면 나오는 보조 설명: 준비, 환상, 내구도, 마석, 마음의 짐 ...)
    ///    ItemParam.GetSubGuide 의 이름을 모아서 만들므로 게임 키워드가 늘어나도 자동으로 따라감
    ///  - 맨 위 줄: [모두(AND)/하나라도(OR)] [가능성], 그 아래 맞는 카드 수 + [해제]
    ///  - 배치는 자동 레이아웃 없이 고정 좌표로 직접 계산 (패널 크기를 바꿔도 칸 높이·위치가 흔들리지 않음, 태그는 칸 안에서 스크롤)
    ///  - 가능성: 강화하면 그 키워드가 붙을 수 있는 카드를 따로 묶어 보여 줌 (예: 일월경 + 준비 강화)
    ///  - 맞는 카드를 위로, 구분선 아래에 나머지. 숨기지 않음
    ///  - 공식 정렬(DeckUI.SortCards)은 그대로 두고, 그 결과 순서 안에서 맞는 카드만 앞으로 옮김
    ///  - 패널: 제목을 끌어 이동, 왼쪽 아래 모서리를 끌어 크기 조절, 제목 더블클릭으로 원래대로. 위치·크기는 기억함
    ///  - Alt(전투 화면 확인 모드와 같은 키·방식·불투명도, InventoryFit 설정을 읽음): 패널 반투명 + 클릭 통과 → 아래 카드 설명이 보임
    ///  - 제목 줄 오른쪽 [－] 버튼: 패널을 제목 줄만 남기고 접음(필터는 그대로 적용, 고른 태그가 있으면 제목이 금색 "태그 필터 (2)"). [＋] 로 다시 펼침. 접힘 상태는 기억함
    ///  - 고른 태그는 기억하지 않음 (새 판/이어하기로 덱이 바뀌면 해제, 게임을 껐다 켜도 해제)
    /// </summary>
    [BepInPlugin(Guid, "Deck Filter", "0.5.3")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.deckfilter";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "덱 보기 필터";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Guide/ShowGuide";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<Vector2> PanelOffset;
        internal static ConfigEntry<Vector2> PanelSize;
        internal static ConfigEntry<bool> ShowGuide;
        internal static ConfigEntry<bool> Collapsed;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            PanelOffset = Config.Bind("UI", "PanelOffset", Vector2.zero, "필터 패널 이동값 (px). 패널 제목을 끌면 바뀜, 제목 더블클릭으로 0");
            PanelSize = Config.Bind("UI", "PanelSize", Vector2.zero, "필터 패널 크기 (px). 0 = 자동. 왼쪽 아래 모서리를 끌면 바뀜");
            Collapsed = Config.Bind("UI", "Collapsed", false, "필터 패널 접힘 (제목 줄 오른쪽 버튼으로 바뀜). 접혀 있어도 고른 태그 필터는 계속 적용");
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "패널 맨 아래에 사용법 한 줄 표시 (제목 끌기: 이동 · 모서리: 크기 · Alt: 투명)");
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "ShowGuide") return null;
            return korean ? "사용법 안내" : "Usage hint";
        }

        // PlayerDeckUI 는 플러그인보다 먼저 만들어질 수 있어 찾아서 붙임
        private DeckUI attached;
        private void Update()
        {
            var owner = Getable.Get<PlayerDeckUI>();
            var deck = owner != null ? owner.deckUI : null;
            if (deck == null || deck == attached) return;
            attached = deck;
            try { FilterPanel.Create(deck); }
            catch (Exception e) { Log.LogError(e); }
        }
    }

    internal static class Patches
    {
        // 공식 정렬이 끝난 뒤 필터 순서를 다시 적용
        [HarmonyPostfix, HarmonyPatch(typeof(DeckUI), "SortCards")]
        private static void DeckUI_SortCards(DeckUI __instance)
        {
            if (!FilterPanel.Sorting) FilterPanel.Of(__instance)?.MarkDirty();
        }

        // 덱이 새로 연결되면(새 판, 이어하기) 고른 태그 해제
        [HarmonyPostfix, HarmonyPatch(typeof(DeckUI), nameof(DeckUI.Apply))]
        private static void DeckUI_Apply(DeckUI __instance) => FilterPanel.Of(__instance)?.ClearSelection();
    }

    /// <summary>끌기 이벤트를 패널로 넘기는 작은 손잡이 (제목 = 이동, 모서리 = 크기)</summary>
    internal class DragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler
    {
        public Action<PointerEventData> OnDragged;
        public Action OnEnded;
        public Action OnDoubleClick;
        public void OnBeginDrag(PointerEventData e) { }
        public void OnDrag(PointerEventData e) => OnDragged?.Invoke(e);
        public void OnEndDrag(PointerEventData e) => OnEnded?.Invoke();
        public void OnPointerClick(PointerEventData e) { if (e.clickCount >= 2) OnDoubleClick?.Invoke(); }
    }

    /// <summary>
    /// 전투 화면 확인 모드(InventoryFit)와 같은 키·방식(Hold/Toggle)·불투명도로 패널을 반투명하게.
    /// InventoryFit 이 없으면 기본값(왼쪽 Alt, 누르는 동안, 25%)
    /// </summary>
    internal static class Peek
    {
        private static ConfigEntry<KeyboardShortcut> key;
        private static ConfigEntry<string> mode;
        private static ConfigEntry<float> alpha;
        private static bool looked, toggled, armed;

        private static void Find()
        {
            if (looked) return;
            looked = true;
            try
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("pocketlegend.inventoryfit", out var info) || info.Instance == null) return;
                var cfg = info.Instance.Config;
                cfg.TryGetEntry("Options", "PeekKey", out key);
                cfg.TryGetEntry("Options", "PeekMode", out mode);
                cfg.TryGetEntry("Options", "PeekAlpha", out alpha);
            }
            catch (Exception e) { Plugin.Log.LogWarning("InventoryFit 설정을 읽지 못해 기본값 사용: " + e.Message); }
        }

        public static float Alpha { get { Find(); return alpha != null ? Mathf.Clamp01(alpha.Value) : 0.25f; } }

        public static void Reset() { toggled = false; armed = false; }

        /// <summary>이번 프레임에 반투명이어야 하는지</summary>
        public static bool Update()
        {
            Find();
            var k = key != null ? key.Value : new KeyboardShortcut(KeyCode.LeftAlt);
            if (mode != null && mode.Value == "Toggle")
            {
                if (Input.GetKeyDown(k.MainKey)) armed = true;
                else if (armed && Input.anyKeyDown) armed = false;   // Alt+Tab 처럼 다른 키와 같이 누른 경우는 전환하지 않음
                if (Input.GetKeyUp(k.MainKey))
                {
                    if (armed && Application.isFocused) toggled = !toggled;
                    armed = false;
                }
                return toggled;
            }
            toggled = false;
            return k.IsPressed();
        }
    }

    /// <summary>안쪽으로 그리는 가는 테두리 선 4개 (Outline 효과처럼 사각형 전체를 겹쳐 그리지 않음)</summary>
    internal class Edges
    {
        private readonly Image[] lines = new Image[4];

        public Edges(RectTransform parent, float thickness, Color color)
        {
            var specs = new[]
            {
                (new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, thickness)),  // 위
                (new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, thickness)),  // 아래
                (new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(thickness, 0f)),  // 왼쪽
                (new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(thickness, 0f)),  // 오른쪽
            };
            for (int i = 0; i < 4; i++)
            {
                var go = new GameObject("Edge", typeof(RectTransform), typeof(Image));
                var rt = (RectTransform)go.transform;
                rt.SetParent(parent, false);
                rt.anchorMin = specs[i].Item1;
                rt.anchorMax = specs[i].Item2;
                rt.pivot = specs[i].Item3;
                rt.sizeDelta = specs[i].Item4;
                rt.anchoredPosition = Vector2.zero;
                lines[i] = go.GetComponent<Image>();
                lines[i].raycastTarget = false;
            }
            Color = color;
        }

        public Color Color { set { foreach (var l in lines) if (l != null) l.color = value; } }
    }

    internal class FilterPanel : MonoBehaviour
    {
        private const string PanelName = "DeckFilter_Panel";
        private const float DefaultWidth = 330f, MinWidth = 230f, MinHeight = 220f;
        private const float Pad = 12f, ButtonH = 36f, Gap = 6f, Margin = 20f, TagMinWidth = 85f, AutoMinWidth = 200f;
        private const float TitleH = 30f, CountH = 30f, FoldW = 30f, CollapsedW = 190f;
        private static readonly Color Back = new Color(0.08f, 0.06f, 0.05f, 0.88f);
        private static readonly Color Gold = new Color(1f, 0.82f, 0.45f, 1f);   // 강조색 하나 (켜진 버튼, 구분선)
        private static readonly Color Dim = new Color(1f, 1f, 1f, 0.15f);
        private static readonly Regex Tags = new Regex(@"<[^>]*>", RegexOptions.Compiled);
        private static readonly Dictionary<DeckUI, FilterPanel> panels = new Dictionary<DeckUI, FilterPanel>();

        private DeckUI deck;
        private TMP_Text font;
        private Image backImage;
        private RectTransform tagArea, tagViewport, titleRt, countRt, gripRt, foldRt;
        private GameObject foldMinus, foldPlus;
        private bool collapsed;
        private TextMeshProUGUI titleText;
        private const float ClearW = 64f, BottomPad = 22f;
        private TextMeshProUGUI countText, hintText;
        private const float HintH = 22f;
        private (Image bg, Edges line, TextMeshProUGUI text) modeButton, possibleButton, clearButton;
        private readonly Dictionary<string, (Image bg, Edges line, TextMeshProUGUI text)> tagButtons = new Dictionary<string, (Image, Edges, TextMeshProUGUI)>();
        private readonly HashSet<string> selected = new HashSet<string>();
        private bool matchAll = true;    // true = 모두(AND), false = 하나라도(OR)
        private bool showPossible;       // 가능성 묶음 보이기
        private bool dirty = true;
        private string tagKey;           // 지금 패널에 만든 태그 목록 (덱이 바뀌면 다시 만듦)
        private float nextTagCheck;
        private readonly List<GameObject> fillers = new List<GameObject>();
        private readonly List<(RectTransform line, CardUI below)> dividers = new List<(RectTransform, CardUI)>();
        private readonly List<(CardUI below, string label)> wantedDividers = new List<(CardUI, string)>();

        // 패널 위치·크기 (끄는 동안은 여기만 바꾸고, 놓을 때 설정 파일에 저장)
        private Vector2 offset, size;

        private static readonly System.Reflection.MethodInfo SortCardsMethod = AccessTools.Method(typeof(DeckUI), "SortCards");
        internal static bool Sorting;   // 우리가 공식 정렬을 부르는 중 (그 뒤처리 패치가 다시 dirty 로 만들지 않게)

        /// <summary>공식 정렬(Option.cardSort 기준)로 되돌림. 필터는 항상 이 순서 위에서 맞는 카드만 앞으로</summary>
        private void OfficialSort()
        {
            if (SortCardsMethod == null) return;
            Sorting = true;
            try { SortCardsMethod.Invoke(deck, null); }
            finally { Sorting = false; }
        }

        public static FilterPanel Of(DeckUI deck) => deck != null && panels.TryGetValue(deck, out var p) && p != null ? p : null;

        public static void Create(DeckUI deck)
        {
            var parent = (RectTransform)deck.transform;
            if (deck.cardParent == parent || parent.Find(PanelName) != null) return;
            var go = new GameObject(PanelName, typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(1f, 1f);   // 오른쪽 위 고정: 카드 목록 옆에 붙어 있고, 크기는 왼쪽·아래로 늘어남
            rt.sizeDelta = new Vector2(DefaultWidth, 300f);
            var back = go.GetComponent<Image>();
            back.color = Back;
            // 테두리는 Outline 효과 대신 가는 선 4개 (Outline 은 사각형 전체를 금색으로 4번 겹쳐 그려 바탕이 누렇게 보임)
            new Edges(rt, 2f, new Color(Gold.r, Gold.g, Gold.b, 0.5f));

            var panel = go.AddComponent<FilterPanel>();
            panel.backImage = back;
            panel.deck = deck;
            panel.font = deck.GetComponentInParent<Canvas>(true)?.GetComponentInChildren<TMP_Text>(true);
            panel.offset = Plugin.PanelOffset.Value;
            panel.size = Plugin.PanelSize.Value;
            panel.collapsed = Plugin.Collapsed.Value;
            panel.Build(rt);
            panels[deck] = panel;
            Plugin.Log.LogInfo("덱 보기 화면에 필터 패널 추가");
        }

        private void Build(RectTransform root)
        {
            // 제목: 끌어서 이동, 더블클릭으로 위치·크기 원래대로
            var titleGo = new GameObject("Title", typeof(RectTransform), typeof(Image), typeof(DragHandle));
            titleRt = (RectTransform)titleGo.transform;
            titleRt.SetParent(root, false);
            titleGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);   // 투명하지만 마우스는 받음
            var title = Label(titleRt, Ko ? "태그 필터" : "Tag filter", 24f);
            titleText = title;
            title.enableAutoSizing = true;   // 접힌 줄에 "(2)" 가 붙어도 칸 안에 (평소엔 24 그대로)
            title.fontSizeMin = 14f;
            title.fontSizeMax = 24f;
            Stretch(title.rectTransform);
            title.alignment = TextAlignmentOptions.MidlineLeft;
            var move = titleGo.GetComponent<DragHandle>();
            move.OnDragged = e => { offset += LocalDelta(e); };
            move.OnEnded = SaveLayout;
            move.OnDoubleClick = () => { offset = Vector2.zero; size = Vector2.zero; SaveLayout(); };

            // 접기/펼치기: 제목 줄 오른쪽 끝. 기호는 글꼴에 없을 수 있어 막대 그림으로 (－ / ＋)
            var fold = Button(root, "", () =>
            {
                collapsed = !collapsed;
                Plugin.Collapsed.Value = collapsed;
                MarkDirty();
            });
            foldRt = (RectTransform)fold.bg.transform;
            foldMinus = Bar(foldRt, 14f, 2f);
            foldPlus = new GameObject("Plus", typeof(RectTransform));
            var plusRt = (RectTransform)foldPlus.transform;
            plusRt.SetParent(foldRt, false);
            Stretch(plusRt);
            Bar(plusRt, 14f, 2f);
            Bar(plusRt, 2f, 14f);

            // [모두(AND)/하나라도(OR)] [가능성]
            modeButton = Button(root, "", () => { matchAll = !matchAll; MarkDirty(); });
            possibleButton = Button(root, Ko ? "가능성" : "Possible", () => { showPossible = !showPossible; tagKey = null; nextTagCheck = 0f; MarkDirty(); });

            // 맞는 카드 수 + [해제]
            // 맨 아래 사용법 한 줄 (모드 관리에서 끌 수 있음)
            hintText = Label(root, Ko ? "제목 끌기: 이동 · 모서리: 크기 · Alt: 투명" : "Drag title: move · Corner: resize · Alt: see-through", 16f);
            hintText.alignment = TextAlignmentOptions.MidlineLeft;
            hintText.enableAutoSizing = true;
            hintText.fontSizeMin = 11f;
            hintText.fontSizeMax = 16f;
            hintText.color = new Color(1f, 1f, 1f, 0.6f);

            countText = Label(root, "", 20f);
            countRt = countText.rectTransform;
            countText.alignment = TextAlignmentOptions.MidlineLeft;
            countText.enableAutoSizing = true;
            countText.fontSizeMin = 12f;
            countText.fontSizeMax = 20f;
            clearButton = Button(root, Ko ? "해제" : "Clear", ClearSelection);

            // 태그 칸: 넘치면 칸 안에서만 휠 스크롤 (밖으로 밀리거나 겹치지 않게 RectMask2D 로 자름)
            var viewGo = new GameObject("TagView", typeof(RectTransform), typeof(RectMask2D), typeof(Image), typeof(ScrollRect));
            tagViewport = (RectTransform)viewGo.transform;
            tagViewport.SetParent(root, false);
            viewGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            var area = new GameObject("Tags", typeof(RectTransform));
            tagArea = (RectTransform)area.transform;
            tagArea.SetParent(tagViewport, false);
            tagArea.anchorMin = new Vector2(0f, 1f);
            tagArea.anchorMax = new Vector2(1f, 1f);
            tagArea.pivot = new Vector2(0.5f, 1f);
            tagArea.sizeDelta = Vector2.zero;
            var scroll = viewGo.GetComponent<ScrollRect>();
            scroll.content = tagArea;
            scroll.viewport = tagViewport;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;

            // 크기 손잡이: 왼쪽 아래 모서리 (패널 아래 여백 안)
            var gripGo = new GameObject("Resize", typeof(RectTransform), typeof(Image), typeof(DragHandle));
            gripRt = (RectTransform)gripGo.transform;
            gripRt.SetParent(root, false);
            gripRt.anchorMin = gripRt.anchorMax = gripRt.pivot = Vector2.zero;
            gripRt.sizeDelta = new Vector2(22f, 22f);
            gripRt.anchoredPosition = Vector2.zero;
            gripGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            var markGo = new GameObject("Mark", typeof(RectTransform), typeof(Image));
            var mark = (RectTransform)markGo.transform;
            mark.SetParent(gripRt, false);
            mark.anchorMin = mark.anchorMax = mark.pivot = Vector2.zero;
            mark.sizeDelta = new Vector2(10f, 10f);
            mark.anchoredPosition = new Vector2(4f, 4f);
            var markImg = markGo.GetComponent<Image>();
            markImg.color = new Color(Gold.r, Gold.g, Gold.b, 0.7f);
            markImg.raycastTarget = false;
            var resize = gripGo.GetComponent<DragHandle>();
            resize.OnDragged = e =>
            {
                var d = LocalDelta(e);
                var rt = (RectTransform)transform;
                if (size.x <= 0f || size.y <= 0f) size = rt.sizeDelta;
                size = new Vector2(size.x - d.x, size.y - d.y);   // 왼쪽으로 끌면 넓어지고, 아래로 끌면 길어짐
                size = new Vector2(Mathf.Max(MinWidth, size.x), Mathf.Max(MinHeight, size.y));
            };
            resize.OnEnded = SaveLayout;
        }

        /// <summary>왼쪽 위 기준 고정 좌표로 놓기 (x, y 는 아래로 갈수록 +)</summary>
        private static void Put(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(Mathf.Max(0f, w), Mathf.Max(0f, h));
        }

        private GameObject Bar(RectTransform parent, float w, float h)
        {
            var go = new GameObject("Bar", typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = Vector2.zero;
            var img = go.GetComponent<Image>();
            img.color = Color.white;
            img.raycastTarget = false;
            return go;
        }

        private float TopHeight => Pad + TitleH + Gap + ButtonH + Gap + CountH + Gap;

        /// <summary>패널 안 모든 칸의 위치·크기를 고정값으로 다시 계산. 칸 높이는 패널 크기와 상관없이 항상 같음</summary>
        private void Layout(float w, float h, int cols)
        {
            float inner = w - Pad * 2f;
            float y = Pad;
            Put(titleRt, Pad, y, inner - FoldW - Gap, TitleH);
            Put(foldRt, Pad + inner - FoldW, y, FoldW, TitleH);
            foldMinus.SetActive(!collapsed);
            foldPlus.SetActive(collapsed);
            // 접힘: 제목 줄만 남기고 나머지는 끔
            foreach (var go in new[] { modeButton.bg.gameObject, possibleButton.bg.gameObject, countRt.gameObject, clearButton.bg.gameObject, tagViewport.gameObject, gripRt.gameObject })
                if (go.activeSelf == collapsed) go.SetActive(!collapsed);
            // 접혀 있어도 필터는 적용 중 → 고른 태그가 있으면 제목을 강조색(켜진 버튼과 같은 금색)으로 + 개수
            bool filtering = collapsed && selected.Count > 0;
            string titleWant = (Ko ? "태그 필터" : "Tag filter") + (filtering ? $" ({selected.Count})" : "");
            if (titleText.text != titleWant) titleText.text = titleWant;
            titleText.color = filtering ? Gold : Color.white;
            if (collapsed) { hintText.gameObject.SetActive(false); return; }
            y += TitleH + Gap;
            float half = (inner - Gap) / 2f;
            Put((RectTransform)modeButton.bg.transform, Pad, y, half, ButtonH);
            Put((RectTransform)possibleButton.bg.transform, Pad + half + Gap, y, half, ButtonH);
            y += ButtonH + Gap;
            Put(countRt, Pad, y, inner - ClearW - Gap, CountH);
            Put((RectTransform)clearButton.bg.transform, Pad + inner - ClearW, y, ClearW, CountH);
            y += CountH + Gap;
            bool hint = Plugin.ShowGuide.Value;
            hintText.gameObject.SetActive(hint);
            hintText.text = Ko ? "제목 끌기: 이동 · 모서리: 크기 · Alt: 투명" : "Drag title: move · Corner: resize · Alt: see-through";
            float hintSpace = hint ? HintH + Gap : 0f;
            Put(tagViewport, Pad, y, inner, h - y - BottomPad - hintSpace);
            if (hint) Put(hintText.rectTransform, Pad + 16f, h - BottomPad - HintH + 2f, inner - 16f, HintH);   // 왼쪽 아래 크기 손잡이 옆

            float cell = (inner - Gap * (cols - 1)) / cols;
            int i = 0;
            foreach (var b in tagButtons.Values)
            {
                Put((RectTransform)b.bg.transform, (i % cols) * (cell + Gap), (i / cols) * (ButtonH + Gap), cell, ButtonH);
                i++;
            }
            int rows = Mathf.CeilToInt(tagButtons.Count / (float)cols);
            tagArea.sizeDelta = new Vector2(0f, Mathf.Max(0f, rows * ButtonH + Mathf.Max(0, rows - 1) * Gap));
            gripRt.SetAsLastSibling();
        }

        private Vector2 LocalDelta(PointerEventData e)
        {
            var parent = (RectTransform)transform.parent;
            var canvas = GetComponentInParent<Canvas>();
            Camera cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, e.position, cam, out var now);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, e.position - e.delta, cam, out var before);
            return now - before;
        }

        private void SaveLayout()
        {
            Plugin.PanelOffset.Value = offset;
            Plugin.PanelSize.Value = size;
        }

        private static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }

        public void MarkDirty() => dirty = true;

        public void ClearSelection()
        {
            selected.Clear();
            MarkDirty();
        }

        private void LateUpdate()
        {
            bool on = Plugin.Enabled.Value && deck != null && deck.isActiveAndEnabled;
            var group = GetComponent<CanvasGroup>();
            if (group == null) group = gameObject.AddComponent<CanvasGroup>(); // Unity 객체는 ?? 대신 == null 비교
            bool peek = on && Peek.Update();
            group.alpha = on ? (peek ? Peek.Alpha : 1f) : 0f;
            if (backImage != null && backImage.enabled == peek) backImage.enabled = !peek;   // Alt 중에는 바탕을 아예 숨김 (아래 카드 글이 보이게)
            group.interactable = group.blocksRaycasts = on && !peek;   // 반투명일 때는 클릭이 아래 카드로 통과
            if (!on)
            {
                Peek.Reset();
                // 모드를 끄면 공식 정렬 순서로 되돌림
                if (deck != null && !Plugin.Enabled.Value && (selected.Count > 0 || fillers.Count > 0)) { selected.Clear(); Apply(); }
                HideDividers();
                return;
            }
            try
            {
                if (Time.unscaledTime >= nextTagCheck) { nextTagCheck = Time.unscaledTime + 0.25f; RebuildTagsIfNeeded(); }
                if (dirty) Apply();
                Reposition();
                PlaceDividers();
            }
            catch (Exception e) { Plugin.Log.LogError(e); enabled = false; }
        }

        // ── 태그 ──

        private static IEnumerable<string> TagsOf(CardData card)
        {
            List<GuideParam> guides;
            try { guides = card.ItemParam.GetSubGuide(true); }
            catch { yield break; }
            foreach (var g in guides)
            {
                string name = null;
                try { name = g?.getName?.Invoke(); } catch { }
                if (string.IsNullOrEmpty(name)) continue;
                name = Tags.Replace(name, "").Trim();
                if (name.Length > 0) yield return name;
            }
        }

        // 가능성 태그 = 아직 할 수 있는 강화를 하나 더 했을 때 새로 붙는 키워드
        //  (강화 미리보기 카드를 만들어 키워드를 비교. isPreview = true 라 게임 기록·씨앗값은 건드리지 않음)
        //  + 강화 설명 글에 덱의 키워드 이름이 나오는 경우
        private readonly Dictionary<CardData, (string key, HashSet<string> tags)> possibleCache = new Dictionary<CardData, (string, HashSet<string>)>();

        private HashSet<string> PossibleOf(CardData card, HashSet<string> actual, ICollection<string> known)
        {
            string key = card.ItemBehavior?.Key + "|" + string.Join(",", card.enhances) + "|" + string.Join(",", known);
            if (possibleCache.TryGetValue(card, out var hit) && hit.key == key) return hit.tags;
            var result = new HashSet<string>();
            try
            {
                if (card.IsPossibleEnhance)
                {
                    foreach (var pair in card.PossibleEnhances)
                    {
                        try
                        {
                            var preview = new CardData(card.ItemBehavior, card.Variable, card.enhances.Concat(new[] { pair.Key }), isPreview: true);
                            result.UnionWith(TagsOf(preview));
                        }
                        catch { }
                        string text = null;
                        try { text = pair.Value?.GetDescript?.Invoke(); } catch { }
                        if (string.IsNullOrEmpty(text)) continue;
                        text = Tags.Replace(text, "");
                        foreach (var name in known) if (text.Contains(name)) result.Add(name);
                    }
                }
            }
            catch { }
            result.ExceptWith(actual);
            possibleCache[card] = (key, result);
            return result;
        }

        private List<CardData> Cards() => deck.CardUIs.Keys.Where(c => c != null).ToList();

        private void RebuildTagsIfNeeded()
        {
            var cards = Cards();
            var actualAll = cards.SelectMany(TagsOf).Distinct().ToList();
            var all = new HashSet<string>(actualAll);
            if (showPossible)
                foreach (var c in cards) all.UnionWith(PossibleOf(c, new HashSet<string>(TagsOf(c)), actualAll));
            var sorted = all.OrderBy(n => n, StringComparer.CurrentCulture).ToList();
            string key = string.Join("|", sorted);
            if (key == tagKey) return;
            tagKey = key;
            foreach (Transform child in tagArea) Destroy(child.gameObject);
            tagButtons.Clear();
            selected.IntersectWith(sorted);
            foreach (var name in sorted)
            {
                string tag = name;
                tagButtons[tag] = Button(tagArea, tag, () =>
                {
                    if (!selected.Remove(tag)) selected.Add(tag);
                    MarkDirty();
                });
            }
            dirty = true;
        }

        private bool Matches(HashSet<string> tags) =>
            matchAll ? selected.All(tags.Contains) : selected.Any(tags.Contains);

        // ── 순서 ──

        private static void Paint((Image bg, Edges line, TextMeshProUGUI text) b, bool on)
        {
            b.text.color = on ? Gold : Color.white;
            b.line.Color = on ? Gold : Dim;
        }

        private void Apply()
        {
            dirty = false;
            modeButton.text.text = matchAll ? (Ko ? "모두 (AND)" : "All (AND)") : (Ko ? "하나라도 (OR)" : "Any (OR)");
            Paint(possibleButton, showPossible);
            foreach (var pair in tagButtons) Paint(pair.Value, selected.Contains(pair.Key));

            foreach (var f in fillers) if (f != null) { f.SetActive(false); Destroy(f); }
            fillers.Clear();
            wantedDividers.Clear();
            OfficialSort();

            // 지금 순서(공식 정렬 결과) 그대로 읽기
            var parent = deck.cardParent;
            var ordered = new List<CardUI>();
            var cardOf = deck.CardUIs.ToDictionary(p => p.Value, p => p.Key);
            for (int i = 0; i < parent.childCount; i++)
            {
                var ui = parent.GetChild(i).GetComponent<CardUI>();
                if (ui != null && cardOf.ContainsKey(ui)) ordered.Add(ui);
            }
            int total = ordered.Count;
            if (selected.Count == 0)
            {
                countText.text = Ko ? $"태그를 고르세요 (전체 {total}장)" : $"Pick tags ({total} cards)";
                return;
            }

            var known = cardOf.Values.Where(c => c != null).SelectMany(TagsOf).Distinct().ToList();
            var matched = new List<CardUI>();
            var possible = new List<CardUI>();
            var rest = new List<CardUI>();
            foreach (var ui in ordered)
            {
                var card = cardOf[ui];
                var tags = new HashSet<string>(TagsOf(card));
                if (Matches(tags)) { matched.Add(ui); continue; }
                if (showPossible)
                {
                    var wider = new HashSet<string>(tags);
                    wider.UnionWith(PossibleOf(card, tags, known));
                    if (Matches(wider)) { possible.Add(ui); continue; }
                }
                rest.Add(ui);
            }
            countText.text = showPossible
                ? (Ko ? $"맞는 {matched.Count} · 가능 {possible.Count} / {total}장" : $"{matched.Count} match · {possible.Count} possible / {total}")
                : (Ko ? $"맞는 카드 {matched.Count} / {total}장" : $"{matched.Count} / {total} cards match");

            int columns = Columns(parent);
            void Group(List<CardUI> list, bool padAfter)
            {
                foreach (var ui in list) ui.transform.SetAsLastSibling();
                if (!padAfter || list.Count == 0) return;
                // 묶음의 마지막 줄을 빈칸으로 채워서, 다음 묶음은 새 줄부터 시작
                int pad = columns > 0 ? (columns - list.Count % columns) % columns : 0;
                for (int i = 0; i < pad; i++)
                {
                    var filler = new GameObject("DeckFilter_Empty", typeof(RectTransform));
                    filler.transform.SetParent(parent, false);
                    filler.transform.SetAsLastSibling();
                    fillers.Add(filler);
                }
            }
            Group(matched, possible.Count + rest.Count > 0);
            Group(possible, rest.Count > 0);
            Group(rest, false);
            if (possible.Count > 0) wantedDividers.Add((possible[0], Ko ? "가능성" : "Possible"));
            if (rest.Count > 0 && matched.Count + possible.Count > 0) wantedDividers.Add((rest[0], Ko ? "나머지" : "Others"));
        }

        private static int Columns(RectTransform parent)
        {
            var grid = parent.GetComponent<GridLayoutGroup>();
            if (grid == null) return 0;
            if (grid.constraint == GridLayoutGroup.Constraint.FixedColumnCount) return grid.constraintCount;
            float width = parent.rect.width - grid.padding.left - grid.padding.right;
            return Mathf.Max(1, Mathf.FloorToInt((width + grid.spacing.x + 0.01f) / (grid.cellSize.x + grid.spacing.x)));
        }

        private void HideDividers()
        {
            foreach (var d in dividers) if (d.line != null) d.line.gameObject.SetActive(false);
        }

        /// <summary>구분선: 묶음 첫 줄 바로 위 (줄 사이 간격 가운데) + 왼쪽 위에 묶음 이름. 배치 계산에서는 빠짐(ignoreLayout)</summary>
        private void PlaceDividers()
        {
            var parent = deck.cardParent;
            // 게임 DeckUI.Initialize(덱을 다시 만들 때)는 cardParent 의 자식을 모두 지움 → 우리 구분선도 지워짐. 지워진 것은 목록에서 빼고 새로 만듦
            dividers.RemoveAll(d => d.line == null);
            while (dividers.Count < wantedDividers.Count) dividers.Add((NewDivider(), null));
            var grid = parent.GetComponent<GridLayoutGroup>();
            float gap = grid != null ? grid.spacing.y : 8f;
            for (int i = 0; i < dividers.Count; i++)
            {
                var line = dividers[i].line;
                if (line == null) continue;
                bool show = i < wantedDividers.Count && wantedDividers[i].below != null && wantedDividers[i].below.gameObject.activeInHierarchy;
                if (line.parent != parent) line.SetParent(parent, false);
                line.gameObject.SetActive(show);
                if (!show) continue;
                var card = (RectTransform)wantedDividers[i].below.transform;
                float top = card.localPosition.y + card.rect.yMax;   // cardParent 기준 카드 윗변
                // 선은 카드 열 너비만 (목록 양 끝 여백·패널 아래로 뻗지 않게)
                float x0 = float.MaxValue, x1 = float.MinValue;
                foreach (var ui in deck.CardUIs.Values)
                {
                    if (ui == null || !ui.gameObject.activeInHierarchy) continue;
                    var r = (RectTransform)ui.transform;
                    x0 = Mathf.Min(x0, r.localPosition.x + r.rect.xMin); x1 = Mathf.Max(x1, r.localPosition.x + r.rect.xMax);
                }
                if (x0 > x1) { x0 = parent.rect.xMin; x1 = parent.rect.xMax; }
                float y = top + gap * 0.5f;
                line.anchorMin = line.anchorMax = new Vector2(0.5f, 0.5f);
                line.pivot = new Vector2(0.5f, 0.5f);
                line.sizeDelta = new Vector2(x1 - x0, 4f);
                line.localPosition = new Vector3((x0 + x1) * 0.5f, y, 0f);
                var label = line.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label != null)
                {
                    label.text = wantedDividers[i].label;
                    // 이름 글자가 패널에 가리면 패널 오른쪽으로 (선 위 글자 줄 높이와 패널이 겹칠 때만)
                    float lx = 4f;
                    if (PanelRectIn(parent, out var pr) && pr.yMin < y + 26f && pr.yMax > y && pr.xMax + 8f > x0 + lx && pr.xMin < x0 + lx + 200f)
                        lx = Mathf.Min(pr.xMax + 8f - x0, Mathf.Max(4f, x1 - x0 - 200f));
                    label.rectTransform.anchoredPosition = new Vector2(lx, 2f);
                }
                line.SetAsLastSibling();
            }
        }

        private RectTransform NewDivider()
        {
            var go = new GameObject("DeckFilter_Divider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var img = go.GetComponent<Image>();
            img.color = Gold;
            img.raycastTarget = false;
            var rt = (RectTransform)go.transform;
            var label = Label(rt, "", 18f);
            label.color = Gold;
            label.alignment = TextAlignmentOptions.BottomLeft;
            var lrt = label.rectTransform;
            lrt.anchorMin = new Vector2(0f, 1f);
            lrt.anchorMax = new Vector2(0f, 1f);
            lrt.pivot = new Vector2(0f, 0f);
            lrt.sizeDelta = new Vector2(200f, 22f);
            lrt.anchoredPosition = new Vector2(4f, 2f);
            return rt;
        }

        /// <summary>카드 목록(스크롤 영역) 왼쪽 바깥, 위쪽 맞춤 + 사용자가 옮긴 만큼. 화면 밖으로 나가면 안쪽으로 당김</summary>
        private void Reposition()
        {
            var rt = (RectTransform)transform;
            var parent = (RectTransform)rt.parent;

            // 크기: 0 이면 자동 (너비 330, 높이는 내용에 맞춤). 화면보다 크지 않게
            float maxH = Mathf.Max(MinHeight, parent.rect.height - 40f);
            // 카드 첫 열 왼쪽 (cardParent 안쪽 여백 기준이라 카드가 커지는 연출에도 흔들리지 않음)
            float cardsLeftX = CardsLeft(parent);
            var canvas = GetComponentInParent<Canvas>()?.rootCanvas;
            float screenLeftX = float.MinValue;
            if (canvas != null)
            {
                var cc0 = new Vector3[4];
                ((RectTransform)canvas.transform).GetWorldCorners(cc0);
                screenLeftX = parent.InverseTransformPoint(cc0[0]).x;
            }
            float width = size.x > 0f ? Mathf.Clamp(size.x, MinWidth, Mathf.Max(MinWidth, parent.rect.width * 0.5f)) : DefaultWidth;
            // 패널 오른쪽 끝(카드 첫 열 왼쪽 - 여백 + 사용자 이동값)부터 화면 왼쪽 끝까지가 쓸 수 있는 너비.
            // 그보다 넓으면 화면 안으로 밀려 카드를 덮으므로 그만큼 좁힘 (사용자가 직접 카드 위로 옮긴 경우는 그대로)
            if (screenLeftX > float.MinValue)
            {
                float free = cardsLeftX - Margin + offset.x - (screenLeftX + 8f);
                width = Mathf.Max(AutoMinWidth, Mathf.Min(width, free));
            }
            if (collapsed) width = Mathf.Min(width, CollapsedW);   // 오른쪽 위 고정이라 접으면 왼쪽·아래가 줄어듦
            float inner = width - Pad * 2f;
            int cols = Mathf.Max(1, Mathf.FloorToInt((inner + Gap) / (TagMinWidth + Gap)));
            float height;
            if (collapsed) height = Pad * 2f + TitleH;
            else if (size.y > 0f) height = Mathf.Clamp(size.y, MinHeight, maxH);
            else
            {
                int rows = Mathf.Max(1, Mathf.CeilToInt(tagButtons.Count / (float)cols));
                height = Mathf.Min(TopHeight + rows * ButtonH + (rows - 1) * Gap + BottomPad + (Plugin.ShowGuide.Value ? HintH + Gap : 0f), maxH);
                height = Mathf.Max(height, MinHeight);
            }
            Layout(width, height, cols);
            rt.sizeDelta = new Vector2(width, height);

            var scroll = deck.GetComponentInChildren<ScrollRect>(true);
            if (scroll != null && scroll.transform.IsChildOf(transform)) scroll = null;
            var target = scroll != null ? (scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform) : deck.cardParent;
            var corners = new Vector3[4];
            target.GetWorldCorners(corners); // 0 왼쪽 아래, 1 왼쪽 위
            Vector2 topLeft = parent.InverseTransformPoint(corners[1]);
            topLeft.x = cardsLeftX;   // 오른쪽 끝을 카드 첫 열 왼쪽에 (목록 영역 왼쪽보다 안쪽 여백만큼 오른쪽)
            Vector2 pos = topLeft - parent.rect.center + new Vector2(-Margin, 0f) + offset;

            // 화면 안으로 (pivot 이 오른쪽 위)
            if (canvas != null)
            {
                var cc = new Vector3[4];
                ((RectTransform)canvas.transform).GetWorldCorners(cc);
                Vector2 min = (Vector2)parent.InverseTransformPoint(cc[0]) - parent.rect.center;
                Vector2 max = (Vector2)parent.InverseTransformPoint(cc[2]) - parent.rect.center;
                pos.x = Mathf.Clamp(pos.x, min.x + width + 8f, max.x - 8f);
                pos.y = Mathf.Clamp(pos.y, min.y + height + 8f, max.y - 8f);
            }
            rt.anchoredPosition = pos;
            rt.SetAsLastSibling();
        }

        /// <summary>카드 첫 열의 왼쪽 x (panel 부모 기준). cardParent 왼쪽 + 그리드 안쪽 여백</summary>
        private float CardsLeft(RectTransform panelParent)
        {
            var cp = deck.cardParent;
            float minX = float.MaxValue;
            foreach (var ui in deck.CardUIs.Values)
            {
                if (ui == null || !ui.gameObject.activeInHierarchy) continue;
                var r = (RectTransform)ui.transform;   // 위치·크기 값만 씀 (마우스 올림 확대 연출에 흔들리지 않음)
                minX = Mathf.Min(minX, r.localPosition.x + r.rect.xMin);
            }
            if (minX == float.MaxValue) minX = cp.rect.xMin;
            return panelParent.InverseTransformPoint(cp.TransformPoint(new Vector3(minX, cp.rect.yMax, 0f))).x;
        }

        /// <summary>패널 사각형 (cardParent 기준). 접힘·이동·크기 조절 모두 반영</summary>
        private bool PanelRectIn(RectTransform space, out Rect r)
        {
            r = default;
            if (!gameObject.activeInHierarchy) return false;
            var cs = new Vector3[4];
            ((RectTransform)transform).GetWorldCorners(cs);
            Vector2 a = space.InverseTransformPoint(cs[0]), b = space.InverseTransformPoint(cs[2]);
            r = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            return true;
        }

        // ── UI 도우미 (2색: 어두운 바탕 + 금색 강조, 글자는 흰색) ──

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private (Image bg, Edges line, TextMeshProUGUI text) Button(RectTransform parent, string label, Action onClick)
        {
            var go = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var bg = go.GetComponent<Image>();
            bg.color = new Color(1f, 1f, 1f, 0.06f);
            var line = new Edges((RectTransform)go.transform, 1.5f, Dim);
            var btn = go.GetComponent<Button>();
            var colors = btn.colors;
            colors.highlightedColor = new Color(1.6f, 1.5f, 1.3f, 1f);
            btn.colors = colors;
            btn.onClick.AddListener(() => onClick());
            var text = Label((RectTransform)go.transform, label, 20f);
            var trt = text.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(4f, 0f);
            trt.offsetMax = new Vector2(-4f, 0f);
            text.enableAutoSizing = true;
            text.fontSizeMin = 12f;
            text.fontSizeMax = 20f;
            return (bg, line, text);
        }

        private TextMeshProUGUI Label(RectTransform parent, string text, float size)
        {
            var go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (font != null && font.font != null)
            {
                tmp.font = font.font;
                tmp.fontSharedMaterial = font.font.material;
            }
            tmp.text = text;
            tmp.fontSize = size;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;   // 글자가 칸 밖으로 넘치지 않게
            tmp.raycastTarget = false;
            return tmp;
        }

        private void OnDestroy()
        {
            if (deck != null) panels.Remove(deck);
        }
    }
}
