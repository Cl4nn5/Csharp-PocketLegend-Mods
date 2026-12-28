using System;
using System.Collections.Generic;
using System.IO;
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

namespace PocketLegend.CardMark
{
    /// <summary>
    /// 카드마다 표식(잠금 / 폐기)을 달아 실수를 막고 계획을 세우게 한다. 표식이 없는 카드 = 순정
    ///  - Shift+우클릭: 없음 → 잠금 → 폐기 → 없음 (덱 보기, 카드 고르기 화면, 손패의 카드)
    ///  - 표식 모양은 하나로 통일: 카드 오른쪽 위 작은 사각 박스(색 + 테두리) 안에 흰 아이콘
    ///    잠금 = 파란 박스 + 자물쇠, 폐기 = 빨간 박스 + 쓰레기통 (색과 아이콘만 다름)
    ///  - 잠금: 카드 삭제(상점·이벤트·유물의 "삭제할 카드 선택") 전에 확인 창
    ///  - 폐기: 강화(대장간 강화석, 이벤트 강화의 카드 선택) 전에 확인 창
    ///  - 표식은 카드 하나하나(CardData.ID)에 붙고 파일에 저장되어 그 판이 끝날 때까지 유지
    /// </summary>
    [BepInPlugin(Guid, "Card Mark", "0.4.2")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.cardmark";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "카드 표식";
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
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "덱 보기·카드 고르기 화면과 보상 카드 고르기 화면(전투 왼쪽 아래 안내 위)에 'Shift+우클릭: 잠금 / 폐기' 한 줄, 표식에 마우스를 올리면 뜻 표시");
            Marks.Load(Path.Combine(Paths.ConfigPath, Guid + ".marks.txt"));
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private void Update()
        {
            try { Hint.Update(); DeckHint.Update(); BattleHint.Update("ModHint_2_CardMark", 2, Enabled.Value && ShowGuide.Value && !MobileInput.IsMobile && RewardChoiceOpen(), RewardHintText); }
            catch (Exception e) { Log.LogError(e); }
        }

        /// <summary>보상·이벤트 카드 고르기 화면(SelectItemUI)에 카드가 떠 있는가 (표식을 달 수 있는 화면)</summary>
        private static bool RewardChoiceOpen()
        {
            if (!Getable.TryGet<SelectItemUI>(out var ui) || ui == null || !ui.gameObject.activeInHierarchy || ui.itemParent == null) return false;
            for (int i = 0; i < ui.itemParent.childCount; i++)
                if (ui.itemParent.GetChild(i).gameObject.activeInHierarchy) return true;
            return false;
        }

        private static string RewardHintText() => Ko ? "Shift+우클릭: 잠금 / 폐기 표식" : "Shift+Right-click: Lock / To remove mark";

        internal static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        internal static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }
    }

    internal enum Mark { None = 0, Lock = 1, Discard = 2 }

    /// <summary>카드 ID → 표식. 한 줄에 "ID\t번호"</summary>
    internal static class Marks
    {
        private static readonly Dictionary<string, Mark> map = new Dictionary<string, Mark>();
        private static string file;
        public static int Version;   // 바뀔 때마다 올림 (표식 그림이 다시 그리도록)

        public static void Load(string path)
        {
            file = path;
            try
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path))
                {
                    var parts = line.Split('\t');
                    if (parts.Length == 2 && int.TryParse(parts[1], out int m) && m > 0 && m <= 2) map[parts[0]] = (Mark)m;
                }
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        private static void Save()
        {
            try { File.WriteAllLines(file, map.Select(p => p.Key + "\t" + (int)p.Value)); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        public static Mark Of(CardData card)
        {
            if (card == null || string.IsNullOrEmpty(card.ID)) return Mark.None;
            return map.TryGetValue(card.ID, out var m) ? m : Mark.None;
        }

        public static void Cycle(CardData card)
        {
            if (card == null || string.IsNullOrEmpty(card.ID)) return;
            var next = (Mark)(((int)Of(card) + 1) % 3);
            if (next == Mark.None) map.Remove(card.ID); else map[card.ID] = next;
            Version++;
            Save();
        }

        public static string Name(Mark m)
        {
            bool ko = Plugin.Ko;
            switch (m)
            {
                case Mark.Lock: return ko ? "잠금" : "Lock";
                case Mark.Discard: return ko ? "폐기" : "Discard";
                default: return "";
            }
        }
    }

    internal static class Patches
    {
        private static readonly Func<CardUI, ItemParam> ParamOf =
            AccessTools.MethodDelegate<Func<CardUI, ItemParam>>(AccessTools.PropertyGetter(typeof(CardUI), "ItemParameter"));

        internal static CardData CardOf(CardUI ui)
        {
            try { return ui != null ? ParamOf(ui)?.CardData : null; }
            catch { return null; }
        }

        private static int lastFrame = -1;

        private static bool TryCycle(CardData card, PointerEventData e)
        {
            if (!Plugin.Enabled.Value || e == null || e.button != PointerEventData.InputButton.Right || !Plugin.Shift || card == null) return false;
            if (lastFrame != Time.frameCount)   // 손패처럼 두 곳에서 같은 클릭을 받아도 한 번만
            {
                lastFrame = Time.frameCount;
                Marks.Cycle(card);
            }
            return true;
        }

        // Shift+우클릭: 표식 바꾸기 (공식 우클릭 = 상세보기는 이때만 건너뜀)
        [HarmonyPrefix, HarmonyPatch(typeof(CardUI), nameof(CardUI.OnPointerClick))]
        private static bool CardUI_OnPointerClick(CardUI __instance, PointerEventData eventData)
        {
            try { return !TryCycle(CardOf(__instance), eventData); }
            catch (Exception e) { Plugin.Log.LogError(e); return true; }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(HandCardUI), nameof(HandCardUI.OnPointerClick))]
        private static bool HandCardUI_OnPointerClick(HandCardUI __instance, PointerEventData eventData)
        {
            try { return !TryCycle(__instance.Parameter?.CardData ?? CardOf(__instance.cardUI), eventData); }
            catch (Exception e) { Plugin.Log.LogError(e); return true; }
        }

        // 카드 그림이 만들어지면 표식 칸을 붙임
        [HarmonyPostfix, HarmonyPatch(typeof(CardUI), nameof(CardUI.Apply))]
        private static void CardUI_Apply(CardUI __instance)
        {
            try { Badge.Attach(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        // 카드 고르기 화면: 삭제(잠금 카드) / 강화(폐기 카드)면 고른 뒤 확인 창
        [HarmonyPrefix, HarmonyPatch(typeof(SelectDeckUI), nameof(SelectDeckUI.Open))]
        private static void SelectDeckUI_Open(ref Action<CardData, CardUI> selectEvent, string text)
        {
            try
            {
                if (selectEvent == null) return;
                var msg = Option.Instance;
                if (msg == null) return;
                Mark guard;
                if (text == msg.GetMessageText("SelectDeck_Remove")) guard = Mark.Lock;
                else if (text == msg.GetMessageText("SelectDeck_Enhance"))
                {
                    // 대장간(강화석)은 카드를 고른 뒤 "강화" 버튼에서 확인 (아래 EnhanceUI 패치)
                    if (Getable.TryGet<EnhanceUI>(out var smith) && smith != null && smith.gameObject.activeInHierarchy) return;
                    guard = Mark.Discard;
                }
                else return;
                var original = selectEvent;
                selectEvent = (card, ui) =>
                {
                    if (!Plugin.Enabled.Value || Marks.Of(card) != guard) { original(card, ui); return; }
                    Confirm.Ask(card, guard, () => original(card, ui));
                };
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        // 대장간: 강화석으로 강화하는 "강화" 버튼
        [HarmonyPostfix, HarmonyPatch(typeof(EnhanceUI), nameof(EnhanceUI.Select))]
        private static void EnhanceUI_Select(EnhanceUI __instance, CardData cardData)
        {
            try
            {
                var button = __instance.applyButtonUI;
                var original = button?.OnClick;
                if (original == null) return;
                button.OnClick = () =>
                {
                    if (!Plugin.Enabled.Value || Marks.Of(cardData) != Mark.Discard) { original(); return; }
                    Confirm.Ask(cardData, Mark.Discard, original);
                };
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    internal static class Confirm
    {
        private static readonly Regex Tags = new Regex(@"<[^>]*>", RegexOptions.Compiled);

        public static void Ask(CardData card, Mark mark, Action proceed)
        {
            var popup = Getable.Get<PopupUI>();
            if (popup == null) { proceed(); return; }
            popup.Open(() => Text(card, mark), proceed);
        }

        private static string Text(CardData card, Mark mark)
        {
            string name = "";
            try { name = Tags.Replace(card.ItemBehavior?.Name ?? "", "").Trim(); } catch { }
            if (!Plugin.Ko)
                return mark == Mark.Lock
                    ? $"{name} is a locked card. Really remove it?"
                    : $"{name} is marked for discard. Really enhance it?";
            string topic = name + Josa(name);
            return mark == Mark.Lock
                ? $"{topic} 잠금 카드입니다. 정말 삭제하겠습니까?"
                : $"{topic} 폐기 예정 카드입니다. 정말 강화하시겠습니까?";
        }

        // 받침이 있으면 "은", 없으면 "는"
        private static string Josa(string word)
        {
            if (string.IsNullOrEmpty(word)) return "은(는)";
            char c = word[word.Length - 1];
            if (c < 0xAC00 || c > 0xD7A3) return "은(는)";
            return (c - 0xAC00) % 28 != 0 ? "은" : "는";
        }
    }

    /// <summary>
    /// 카드 표식 그림. 오른쪽 위 같은 크기 사각 박스: 잠금 = 파란 박스 + 흰 자물쇠, 폐기 = 빨간 박스 + 흰 쓰레기통.
    /// 아이콘은 게임 그림을 쓰지 않고 시작할 때 64x64 그림을 직접 그려 만듦 (흰 모양 → Image.color 로 색칠).
    /// 배치 계산에서 빠지게(ignoreLayout) 카드 RectTransform 에 고정 좌표로 붙여 카드 배치를 밀지 않음
    /// </summary>
    internal class Badge : MonoBehaviour
    {
        private static readonly Color Blue = new Color(0.25f, 0.6f, 1f, 1f);
        private static readonly Color Red = new Color(1f, 0.3f, 0.3f, 1f);
        private static readonly Color Back = new Color(0.05f, 0.05f, 0.08f, 0.85f);
        private const float IconSize = 46f, Inset = 8f, Border = 5f;

        internal static readonly HashSet<Badge> All = new HashSet<Badge>();
        private CardUI card;
        internal GameObject iconBox;
        internal Mark shown;
        private Image icon, boxImage;
        private int seenVersion = -1;
        private CardData seenCard;
        private bool seenEnabled;

        public static void Attach(CardUI ui)
        {
            if (ui == null || ui.GetComponent<Badge>() != null) return;
            ui.gameObject.AddComponent<Badge>().card = ui;
        }

        private void OnEnable() => All.Add(this);
        private void OnDisable() => All.Remove(this);

        private static GameObject Child(string name, Transform parent, params Type[] types)
        {
            var list = new List<Type> { typeof(RectTransform), typeof(LayoutElement) };
            list.AddRange(types);
            var go = new GameObject(name, list.ToArray());
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            go.transform.SetParent(parent, false);
            return go;
        }

        private static Image Fill(GameObject go, Color color)
        {
            var img = go.GetComponent<Image>();
            if (img == null) img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private void Build()
        {
            // 오른쪽 위 사각 박스 (표식 색으로 칠함) + 밝은 테두리 + 흰 아이콘
            iconBox = Child("CardMark_Icon", card.transform);
            var brt = (RectTransform)iconBox.transform;
            brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(1f, 1f);
            brt.sizeDelta = new Vector2(IconSize, IconSize);
            brt.anchoredPosition = new Vector2(-Inset, -Inset);
            boxImage = Fill(iconBox, Blue);
            var outline = iconBox.AddComponent<Outline>();
            outline.effectColor = new Color(1f, 1f, 1f, 0.9f);
            outline.effectDistance = new Vector2(2f, -2f);
            var ig = Child("Glyph", iconBox.transform);
            var irt = (RectTransform)ig.transform;
            irt.anchorMin = Vector2.zero;
            irt.anchorMax = Vector2.one;
            irt.offsetMin = new Vector2(5f, 5f);
            irt.offsetMax = new Vector2(-5f, -5f);
            icon = Fill(ig, Color.white);
            icon.preserveAspect = true;
        }

        private void LateUpdate()
        {
            var data = Patches.CardOf(card);
            bool on = Plugin.Enabled.Value;
            if (seenVersion == Marks.Version && seenCard == data && seenEnabled == on) return;
            seenVersion = Marks.Version;
            seenCard = data;
            seenEnabled = on;
            var mark = on ? Marks.Of(data) : Mark.None;
            shown = mark;
            if (mark == Mark.None)
            {
                if (iconBox != null) iconBox.SetActive(false);
                return;
            }
            if (iconBox == null) Build();
            bool locked = mark == Mark.Lock;
            icon.sprite = locked ? Icons.Lock : Icons.Trash;
            icon.color = Color.white;
            boxImage.color = locked ? Blue : Red;
            iconBox.SetActive(true);
            iconBox.transform.SetAsLastSibling();
        }
    }

    /// <summary>
    /// 덱 보기·카드 고르기 화면(DeckUI)의 정렬 버튼 줄 오른쪽 빈 공간에 "Shift+우클릭: 잠금 / 폐기" 한 줄.
    /// 게임 UI 는 건드리지 않고(레이아웃 무시) 자리가 좁으면 숨김. 1색: 흰 글자(반투명)
    /// </summary>
    internal static class DeckHint
    {
        private const string Name = "CardMark_DeckHint";
        private static readonly AccessTools.FieldRef<DeckUI, Array> sortButtonsRef = AccessTools.FieldRefAccess<DeckUI, Array>("sortButtons");
        private static readonly Vector3[] corners = new Vector3[4];
        private static float timer;

        public static void Update()
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.2f;
            foreach (var deck in new[] { Getable.Get<PlayerDeckUI>()?.deckUI, Getable.Get<SelectDeckUI>()?.deckUI })
                if (deck != null && deck.isActiveAndEnabled) Follow(deck);
        }

        private static void Follow(DeckUI deck)
        {
            var root = (RectTransform)deck.transform;
            var label = root.Find(Name)?.GetComponent<TextMeshProUGUI>();
            bool want = Plugin.Enabled.Value && Plugin.ShowGuide.Value;
            // 정렬 버튼 줄의 아래쪽 (deck 기준 로컬 좌표)
            float rowBottom = float.MaxValue, left = float.MaxValue, right = float.MinValue;
            var arr = sortButtonsRef(deck);
            if (arr != null)
                foreach (var sb in arr)
                {
                    var btn = Traverse.Create(sb).Field("button").GetValue<ButtonImageUI>();
                    if (btn == null || !btn.gameObject.activeInHierarchy) continue;
                    ((RectTransform)btn.transform).GetWorldCorners(corners);
                    foreach (var w in corners)
                    {
                        Vector2 p = root.InverseTransformPoint(w);
                        rowBottom = Mathf.Min(rowBottom, p.y); left = Mathf.Min(left, p.x); right = Mathf.Max(right, p.x);
                    }
                }
            // 정렬 버튼 오른쪽 빈 공간 (오른쪽 위 설정 버튼 자리는 비움)
            float rowTop = float.MinValue;
            if (arr != null)
                foreach (var sb in arr)
                {
                    var btn = Traverse.Create(sb).Field("button").GetValue<ButtonImageUI>();
                    if (btn == null || !btn.gameObject.activeInHierarchy) continue;
                    ((RectTransform)btn.transform).GetWorldCorners(corners);
                    foreach (var w in corners) rowTop = Mathf.Max(rowTop, root.InverseTransformPoint(w).y);
                }
            const float H = 30f, Gap = 24f, RightPad = 160f, MinW = 160f;
            float x0 = right + Gap, x1 = root.rect.xMax - RightPad;
            bool found = rowBottom != float.MaxValue;
            if (found)
            {
                // 오른쪽 위 '유형별 개수' 표(Item Type Count 모드) 등 같은 높이에 있는 것과 겹치지 않게 그 왼쪽까지만
                var box = GameObject.Find("ItemCountBox")?.transform as RectTransform;   // 켜져 있는 것만 찾힘
                if (box != null && Band(root, box, out float bl, out float br, out float bb, out float bt) && bt > rowBottom && bb < rowTop && br > x0)
                    x1 = Mathf.Min(x1, bl - Gap);
                // 오른쪽이 좁으면 제목과 정렬 버튼 사이 빈 곳
                if (x1 - x0 < MinW)
                {
                    float titleRight = root.rect.xMin + 20f;
                    foreach (var t in root.GetComponentsInChildren<TMP_Text>(false))
                    {
                        if (t.name == Name || t.transform.IsChildOf(deck.cardParent) || string.IsNullOrEmpty(t.text)) continue;
                        var b3 = t.textBounds;
                        if (b3.size.x <= 0f) continue;
                        Vector2 lo = root.InverseTransformPoint(t.transform.TransformPoint(b3.min));
                        Vector2 hi = root.InverseTransformPoint(t.transform.TransformPoint(b3.max));
                        if (hi.y < rowBottom || lo.y > rowTop || hi.x > left) continue;   // 같은 줄, 정렬 버튼 왼쪽에 있는 글(제목)만
                        titleRight = Mathf.Max(titleRight, hi.x);
                    }
                    x0 = titleRight + Gap; x1 = left - Gap;
                }
            }
            bool fits = found && x1 - x0 >= MinW;
            // 줄에 자리가 없으면 (카드 제거 화면처럼 제목이 김): 제목 줄 아래, 카드 첫 열 왼쪽 빈 곳에 두 줄로
            bool gutter = false;
            float gx0 = 0f, gx1 = 0f, gTop = 0f;
            if (found && !fits)
            {
                float cardsLeft = float.MaxValue, cardsTop = float.MinValue;
                foreach (var ui in deck.CardUIs.Values)
                {
                    if (ui == null || !ui.gameObject.activeInHierarchy) continue;
                    var r = (RectTransform)ui.transform;   // 위치·크기 값만 (확대 연출 무시)
                    Vector2 lt = root.InverseTransformPoint(r.parent.TransformPoint(new Vector3(r.localPosition.x + r.rect.xMin, r.localPosition.y + r.rect.yMax, 0f)));
                    cardsLeft = Mathf.Min(cardsLeft, lt.x); cardsTop = Mathf.Max(cardsTop, lt.y);
                }
                float screenLeft = root.rect.xMin;
                var rc = root.GetComponentInParent<Canvas>()?.rootCanvas;
                if (rc != null) { ((RectTransform)rc.transform).GetWorldCorners(corners); screenLeft = Mathf.Max(screenLeft, root.InverseTransformPoint(corners[0]).x); }
                gx0 = screenLeft + 24f; gx1 = cardsLeft - Gap; gTop = rowBottom - 12f;
                gutter = cardsLeft != float.MaxValue && gx1 - gx0 >= 120f;
            }
            if (!want || !(fits || gutter))
            {
                if (label != null && label.gameObject.activeSelf) label.gameObject.SetActive(false);
                return;
            }
            if (label == null) label = Create(root);
            if (label == null) return;
            var rt = label.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            if (fits)
            {
                label.text = Plugin.Ko ? "Shift+우클릭: 잠금 / 폐기" : "Shift+Right-click: Lock / To remove";
                label.alignment = TextAlignmentOptions.MidlineLeft;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(Mathf.Min(420f, x1 - x0), H);
                rt.localPosition = new Vector3(x0 + rt.sizeDelta.x * 0.5f, (rowBottom + rowTop) * 0.5f, 0f);
            }
            else
            {
                label.text = Plugin.Ko ? "Shift+우클릭:\n잠금 / 폐기" : "Shift+Right-click:\nLock / To remove";
                label.alignment = TextAlignmentOptions.TopLeft;
                rt.pivot = new Vector2(0f, 1f);
                rt.sizeDelta = new Vector2(Mathf.Min(260f, gx1 - gx0), H * 2f + 4f);
                rt.localPosition = new Vector3(gx0, gTop, 0f);
            }
            if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
            rt.SetAsLastSibling();
        }

        /// <summary>다른 UI 의 사각형을 root 로컬 좌표로 (다른 캔버스여도 화면 좌표를 거쳐 변환)</summary>
        private static bool Band(RectTransform root, RectTransform other, out float l, out float r, out float b, out float t)
        {
            l = r = b = t = 0f;
            var oc = other.GetComponentInParent<Canvas>()?.rootCanvas; var rc = root.GetComponentInParent<Canvas>()?.rootCanvas;
            if (oc == null || rc == null) return false;
            Camera ocam = oc.renderMode == RenderMode.ScreenSpaceOverlay ? null : oc.worldCamera;
            Camera rcam = rc.renderMode == RenderMode.ScreenSpaceOverlay ? null : rc.worldCamera;
            other.GetWorldCorners(corners);
            l = b = float.MaxValue; r = t = float.MinValue;
            foreach (var w in corners)
            {
                var sp = RectTransformUtility.WorldToScreenPoint(ocam, w);
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(root, sp, rcam, out var p)) return false;
                l = Mathf.Min(l, p.x); r = Mathf.Max(r, p.x); b = Mathf.Min(b, p.y); t = Mathf.Max(t, p.y);
            }
            return true;
        }

        private static TextMeshProUGUI Create(RectTransform root)
        {
            var sample = root.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null);
            if (sample == null) return null;
            var go = new GameObject(Name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            go.transform.SetParent(root, false);
            var t = go.GetComponent<TextMeshProUGUI>();
            t.font = sample.font;
            t.fontSharedMaterial = sample.font.material;
            t.fontSize = 20f;
            t.enableAutoSizing = true;
            t.fontSizeMin = 12f;
            t.fontSizeMax = 20f;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.enableWordWrapping = false;
            t.alignment = TextAlignmentOptions.MidlineLeft;
            t.color = new Color(1f, 1f, 1f, 0.8f);
            t.raycastTarget = false;
            return t;
        }
    }

    /// <summary>
    /// 안내: 표식 박스에 마우스를 올리면 아래에 뜻("잠금: 삭제 전에 확인" 등).
    /// 맨 위 전용 캔버스에 그리고 마우스를 올린 동안만 보이므로 게임 UI 를 가리거나 밀지 않음 (2색: 어두운 바탕 + 흰 글자)
    /// </summary>
    internal static class Hint
    {
        private static Canvas canvas;
        private static RectTransform box;
        private static TextMeshProUGUI text;
        private static readonly Vector3[] corners = new Vector3[4];

        internal static Badge DebugTarget;   // 스크린샷 확인용 (마우스 없이 띄움)

        public static void Update()
        {
            Badge target = DebugTarget;
            if (Plugin.Enabled.Value && Plugin.ShowGuide.Value)
                foreach (var b in Badge.All)
                {
                    if (b == null || b.shown == Mark.None || b.iconBox == null || !b.iconBox.activeInHierarchy) continue;
                    var rt = (RectTransform)b.iconBox.transform;
                    var root = rt.GetComponentInParent<Canvas>()?.rootCanvas;
                    Camera c = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
                    if (RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, c)) { target = b; break; }
                }
            if (target == null) { if (box != null && box.gameObject.activeSelf) box.gameObject.SetActive(false); return; }
            if (box == null && !Build()) return;
            bool ko = Plugin.Ko, locked = target.shown == Mark.Lock;
            text.text = locked ? (ko ? "잠금: 삭제 전에 확인" : "Locked: confirm before removing")
                               : (ko ? "폐기 예정: 강화 전에 확인" : "To remove: confirm before upgrading");
            Place((RectTransform)target.iconBox.transform);
        }

        private static bool Build()
        {
            var font = UnityEngine.Object.FindObjectsOfType<TMP_Text>().FirstOrDefault(t => t.font != null);
            if (font == null) return false;
            var cgo = new GameObject("CardMark_HintCanvas", typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(cgo);
            canvas = cgo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var go = new GameObject("Hint", typeof(RectTransform), typeof(Image));
            box = (RectTransform)go.transform;
            box.SetParent(cgo.transform, false);
            box.anchorMin = box.anchorMax = Vector2.zero;
            box.pivot = new Vector2(0.5f, 1f);
            var img = go.GetComponent<Image>();
            img.color = new Color(0.05f, 0.05f, 0.08f, 0.92f);
            img.raycastTarget = false;
            var tgo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            var trt = (RectTransform)tgo.transform;
            trt.SetParent(box, false);
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = trt.offsetMax = Vector2.zero;
            text = tgo.GetComponent<TextMeshProUGUI>();
            text.font = font.font;
            text.fontSharedMaterial = font.font.material;
            text.fontSize = 20f;
            text.color = Color.white;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            return true;
        }

        private static void Place(RectTransform target)
        {
            var root = target.GetComponentInParent<Canvas>()?.rootCanvas;
            Camera c = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            target.GetWorldCorners(corners);
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            foreach (var w in corners)
            {
                var sp = RectTransformUtility.WorldToScreenPoint(c, w);
                minX = Mathf.Min(minX, sp.x); maxX = Mathf.Max(maxX, sp.x);
                minY = Mathf.Min(minY, sp.y); maxY = Mathf.Max(maxY, sp.y);
            }
            float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            var size = new Vector2(text.preferredWidth + 16f, 30f);
            box.sizeDelta = size;
            var pos = new Vector2((minX + maxX) * 0.5f, minY - 4f) / scale;
            if (pos.y - size.y < 0f) pos.y = maxY / scale + 4f + size.y;
            pos.x = Mathf.Clamp(pos.x, size.x * 0.5f, Screen.width / scale - size.x * 0.5f);
            box.anchoredPosition = pos;
            if (!box.gameObject.activeSelf) box.gameObject.SetActive(true);
        }
    }

    /// <summary>64x64 흰 모양 아이콘을 픽셀로 직접 그림 (y = 0 이 아래)</summary>
    internal static class Icons
    {
        private static Sprite lockSprite, trashSprite;
        public static Sprite Lock => lockSprite != null ? lockSprite : (lockSprite = Make(LockPixel));
        public static Sprite Trash => trashSprite != null ? trashSprite : (trashSprite = Make(TrashPixel));

        private static Sprite Make(Func<float, float, bool> inside)
        {
            const int N = 64;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    // 2x2 표본으로 가장자리를 부드럽게
                    int hit = 0;
                    for (int sy = 0; sy < 2; sy++)
                        for (int sx = 0; sx < 2; sx++)
                            if (inside(x + 0.25f + sx * 0.5f, y + 0.25f + sy * 0.5f)) hit++;
                    px[y * N + x] = new Color32(255, 255, 255, (byte)(hit * 255 / 4));
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
        }

        private static bool Box(float x, float y, float x0, float y0, float x1, float y1) => x >= x0 && x <= x1 && y >= y0 && y <= y1;

        private static bool LockPixel(float x, float y)
        {
            // 몸통 (둥근 모서리 사각형) - 열쇠 구멍
            bool body = Box(x, y, 10, 4, 54, 34) && !(CornerOut(x, y, 10, 4, 54, 34, 5));
            bool hole = (x - 32) * (x - 32) + (y - 22) * (y - 22) <= 25 || Box(x, y, 30, 11, 34, 22);
            if (body) return !hole;
            // 고리: 위쪽 반원 띠 + 몸통까지 내려오는 다리
            float dx = x - 32, dy = y - 40;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            if (y >= 40 && r >= 11 && r <= 18) return true;
            if (y >= 33 && y < 40 && ((x >= 14 && x <= 21) || (x >= 43 && x <= 50))) return true;
            return false;
        }

        private static bool CornerOut(float x, float y, float x0, float y0, float x1, float y1, float rad)
        {
            float cx = x < x0 + rad ? x0 + rad : (x > x1 - rad ? x1 - rad : x);
            float cy = y < y0 + rad ? y0 + rad : (y > y1 - rad ? y1 - rad : y);
            return (x - cx) * (x - cx) + (y - cy) * (y - cy) > rad * rad;
        }

        private static bool TrashPixel(float x, float y)
        {
            if (Box(x, y, 8, 45, 56, 51)) return true;                                   // 뚜껑
            if (Box(x, y, 24, 51, 40, 58) && !Box(x, y, 28, 51, 36, 55)) return true;    // 손잡이
            if (y >= 4 && y <= 42)
            {
                float t = (y - 4) / 38f;                                                  // 아래가 조금 좁은 통
                float left = Mathf.Lerp(16, 12, t), right = Mathf.Lerp(48, 52, t);
                if (x < left || x > right) return false;
                bool slit = y >= 10 && y <= 36 && (Box(x, y, 22, 10, 26, 36) || Box(x, y, 30, 10, 34, 36) || Box(x, y, 38, 10, 42, 36));
                return !slit;
            }
            return false;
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
}
