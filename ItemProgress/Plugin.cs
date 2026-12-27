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

namespace PocketLegend.ItemProgress
{
    /// <summary>
    /// 전투 중 인벤토리에 놓인 아이템 가운데 "턴당 N회" 처럼 발동 횟수 제한이 있는 아이템의 진행도를
    /// 아이템 오른쪽 아래에 "1/3" 으로 표시 (유물 수치 표시와 같은 모양: 흰 숫자 + 어두운 테두리).
    ///  - 값은 게임이 실제로 세는 상태에서만 읽음 (추측하지 않음). 지금 대상:
    ///    도깨비 방망이(Binding_HandCountByMirage): 이번 턴 꺼낸 횟수 cardData.useCountTurn / 턴당 최대 GetEffectValue
    ///    두더지 그물(Binding_LuchMoleNet): 이번 턴 발동했는지 PartyData.LuchTurnFlags / 턴당 1회
    ///  - 마우스를 올리면 아이템 아래에 "이번 턴 발동 1/3" 작은 설명 (모드 관리에서 끌 수 있음)
    /// </summary>
    [BepInPlugin(Guid, "Item Progress", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.itemprogress";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "아이템 진행도";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Guide/ShowGuide";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowGuide;

        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "ShowGuide") return null;
            return korean ? "마우스 올리면 설명" : "Hover hint";
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "진행도 숫자가 있는 아이템에 마우스를 올리면 아래에 '이번 턴 발동 1/3' 표시");
            Counters.Check();
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private float timer;
        private void Update()
        {
            try { Hover.Update(); } catch (Exception e) { Log.LogError(e); }
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.1f;
            try { Badges.Refresh(); }
            catch (Exception e) { Log.LogError(e); timer = 5f; }
        }
    }

    internal static class Patches
    {
        [HarmonyPostfix, HarmonyPatch(typeof(ItemUI), nameof(ItemUI.Setup))]
        private static void ItemUI_Setup(ItemUI __instance) => Badges.Track(__instance);
    }

    /// <summary>아이템별 (지금 횟수, 최대 횟수). 게임 상태에서 바로 읽음</summary>
    internal static class Counters
    {
        private delegate (int used, int max)? Read(ItemData item, PartyData party);

        private static readonly System.Reflection.MethodInfo MirageMax =
            AccessTools.Method(typeof(Binding_HandCountByMirage), "GetEffectValue", new[] { typeof(ItemParam) });

        private static readonly Dictionary<string, Read> Table = new Dictionary<string, Read>
        {
            ["Binding_HandCountByMirage"] = (item, party) =>
            {
                if (MirageMax == null) return null;
                int max = (int)MirageMax.Invoke(item.cardData.ItemBehavior, new object[] { item.ItemParam });
                return (Mathf.Min((int)item.cardData.useCountTurn, max), max);
            },
            ["Binding_LuchMoleNet"] = (item, party) =>
                (party.LuchTurnFlags.Contains(item.cardData.ItemBehavior.Key + item.ID) ? 1 : 0, 1),
        };

        public static void Check()
        {
            foreach (var key in Table.Keys)
                if (Behavior<ItemBehavior>.Get(key) == null) Plugin.Log.LogWarning("Could not find item " + key);
            if (MirageMax == null) Plugin.Log.LogWarning("Could not find Binding_HandCountByMirage.GetEffectValue");
        }

        public static (int used, int max)? Get(ItemData item, PartyData party)
        {
            var key = item?.cardData?.ItemBehavior?.Key;
            if (key == null || party == null || !Table.TryGetValue(key, out var read)) return null;
            try { return read(item, party); }
            catch { return null; }
        }
    }

    /// <summary>아이템 오른쪽 아래 "1/3" (흰 숫자 + 어두운 테두리, 유물 수치 표시와 같은 모양)</summary>
    internal static class Badges
    {
        internal const string LabelName = "ItemProgress_Label";
        private static readonly HashSet<ItemUI> items = new HashSet<ItemUI>();
        private static bool scanned;
        private static readonly Vector3[] corners = new Vector3[4];
        internal static readonly Dictionary<ItemUI, (int used, int max)> Shown = new Dictionary<ItemUI, (int, int)>();

        public static void Track(ItemUI ui) { if (ui != null) items.Add(ui); }

        public static void Refresh()
        {
            if (!scanned)
            {
                scanned = true;
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<ItemUI>()) Track(ui);
            }
            items.RemoveWhere(ui => ui == null);
            Shown.Clear();
            var party = PlayData.Instance.Value?.partyData?.Value;
            bool battle = Plugin.Enabled.Value && party != null && party.IsBattle;
            foreach (var ui in items)
            {
                (int used, int max)? value = null;
                var data = ui.ItemParam?.ItemData;
                if (battle && ui.isActiveAndEnabled && data != null && data.Inventory != null && PickUI.Current != ui)
                    value = Counters.Get(data, party);
                var label = ui.transform.Find(LabelName);
                if (value == null)
                {
                    if (label != null && label.gameObject.activeSelf) label.gameObject.SetActive(false);
                    continue;
                }
                Shown[ui] = value.Value;
                var tmp = label != null ? label.GetComponent<TextMeshProUGUI>() : Create(ui);
                if (tmp == null) continue;
                string text = $"{value.Value.used}/{value.Value.max}";
                if (tmp.text != text) tmp.text = text;
                Place(ui, (RectTransform)tmp.transform);
                if (!tmp.gameObject.activeSelf) tmp.gameObject.SetActive(true);
                tmp.transform.SetAsLastSibling();
            }
        }

        /// <summary>아이템 그림의 오른쪽 아래 (회전해도 화면 기준 오른쪽 아래)</summary>
        private static void Place(ItemUI ui, RectTransform label)
        {
            var root = (RectTransform)ui.transform;
            var source = ui.image != null && ui.image.enabled ? ui.image.rectTransform : root;
            source.GetWorldCorners(corners);
            float maxX = float.MinValue, minY = float.MaxValue;
            foreach (var w in corners)
            {
                Vector2 p = root.InverseTransformPoint(w);
                maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y);
            }
            label.localRotation = Quaternion.identity;
            label.anchorMin = label.anchorMax = new Vector2(0.5f, 0.5f);
            label.pivot = new Vector2(1f, 0f);
            label.localPosition = new Vector3(maxX - 2f, minY + 2f, 0f);
        }

        private static TextMeshProUGUI Create(ItemUI ui)
        {
            var sample = ui.GetComponentInParent<Canvas>()?.rootCanvas.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.font != null);
            var go = new GameObject(LabelName, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)go.transform;
            rt.SetParent(ui.transform, false);
            rt.sizeDelta = new Vector2(90f, 34f);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (sample != null) { tmp.font = sample.font; tmp.fontSharedMaterial = sample.font.material; }
            tmp.fontSize = 28f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.BottomRight;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false;   // 마우스를 올렸을 때 게임 설명창을 막지 않도록
            tmp.color = Color.white;
            tmp.outlineColor = new Color32(20, 16, 12, 255);
            tmp.outlineWidth = 0.3f;
            return tmp;
        }
    }

    /// <summary>진행도 숫자가 있는 아이템에 마우스를 올리면 아이템 아래에 "이번 턴 발동 1/3" (맨 위 전용 캔버스, 마우스를 올린 동안만)</summary>
    internal static class Hover
    {
        private static Canvas canvas;
        private static RectTransform box;
        private static TextMeshProUGUI text;
        private static readonly List<RaycastResult> hits = new List<RaycastResult>();
        private static PointerEventData pointer;
        private static EventSystem lastEs;
        private static readonly Vector3[] corners = new Vector3[4];

        internal static ItemUI DebugTarget;   // 스크린샷 확인용 (마우스 없이 띄움)

        public static void Update()
        {
            ItemUI target = DebugTarget;
            if (target == null && Plugin.Enabled.Value && Plugin.ShowGuide.Value && PickUI.Current == null) target = UnderMouse();
            if (target == null || !Badges.Shown.TryGetValue(target, out var value))
            {
                if (box != null && box.gameObject.activeSelf) box.gameObject.SetActive(false);
                return;
            }
            if (box == null && !Build()) return;
            text.text = Ko ? $"이번 턴 발동 {value.used}/{value.max}" : $"Triggered this turn {value.used}/{value.max}";
            Place(target);
        }

        private static ItemUI UnderMouse()
        {
            var es = EventSystem.current;
            if (es == null) return null;
            if (pointer == null || lastEs != es) { pointer = new PointerEventData(es); lastEs = es; }
            pointer.position = Input.mousePosition;
            hits.Clear();
            es.RaycastAll(pointer, hits);
            foreach (var hit in hits)
                if (hit.gameObject != null) return hit.gameObject.GetComponentInParent<ItemUI>();   // 맨 위에 있는 것만
            return null;
        }

        private static bool Build()
        {
            var font = UnityEngine.Object.FindObjectsOfType<TMP_Text>().FirstOrDefault(t => t.font != null);
            if (font == null) return false;
            var cgo = new GameObject("ItemProgress_HintCanvas", typeof(Canvas));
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
            img.color = new Color(0.08f, 0.06f, 0.05f, 0.92f);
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

        private static void Place(ItemUI target)
        {
            var root = target.GetComponentInParent<Canvas>()?.rootCanvas;
            Camera c = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            var source = target.image != null && target.image.enabled ? target.image.rectTransform : (RectTransform)target.transform;
            source.GetWorldCorners(corners);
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
            var pos = new Vector2((minX + maxX) * 0.5f, minY - 4f) / scale;   // 아이템 아래 (조건 충족 표시는 위)
            float sw = Screen.width / scale;
            if (pos.y - size.y < 0f) pos.y = maxY / scale + 4f + size.y;      // 아래가 화면 밖이면 위로
            pos.x = Mathf.Clamp(pos.x, size.x * 0.5f, sw - size.x * 0.5f);
            box.anchoredPosition = pos;
            if (!box.gameObject.activeSelf) box.gameObject.SetActive(true);
        }

        private static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return false; }
            }
        }
    }
}
