using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.CollectionMark
{
    /// <summary>
    /// 얻을지 고르는 화면(보상·이벤트 카드 고르기, 상점, 유물 고르기)에서 아직 도감에 없는 카드·유물에 '도감 미등록' 표시.
    /// - 판단은 게임 그대로: 카드 = CollectionData.IsCollectionCard && !HasCard, 유물 = !HasRelic (도감 대상이 아닌 카드는 표시 안 함)
    /// - 도감 데이터는 읽기만 함
    /// - 표시: 카드 위쪽 가운데(유물은 아이콘 위쪽 가운데)에 작은 이름표(어두운 바탕 + 게임 도감 'NEW' 색 글자).
    ///   왼쪽 위 종류 표시, 오른쪽 위 카드 표식, 왼쪽 아래 방어구 표식, 이름 옆 강화 순서와 겹치지 않음. 레이아웃 무시·클릭 통과
    /// - 손패·인벤토리·덱 보기·도감 화면에는 붙이지 않음
    /// - 전투 보상 줄(RewardElementUI)의 유물, 이벤트 선택지(EventElementUI)의 유물·카드 아이콘에도 작은 '미등록'
    ///   (게임이 그 줄에 유물을 직접 넘기지 않으므로 줄 아이콘 그림 이름 = 유물 키로 찾음. 내 것을 내주는 선택지는 이미 도감에 있으므로 표시 안 됨)
    /// </summary>
    [BepInPlugin(Guid, "Collection Mark", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.collectionmark";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "도감 미등록 표시";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }

        internal static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }

        /// <summary>얻을지 고르는 화면인가 (보상·이벤트 카드 고르기 / 상점 / 유물 고르기)</summary>
        internal static bool IsChoice(Component c)
            => c.GetComponentInParent<SelectItemUI>(true) != null || c.GetComponentInParent<ProductUI>(true) != null || c.GetComponentInParent<SelectRelicUI>(true) != null;
    }

    /// <summary>카드·유물에 붙는 이름표. 매 프레임 게임 도감을 읽어 보이기만 바꿈 (모드 끔, 얻은 뒤 바로 반영)</summary>
    internal class Tag : MonoBehaviour
    {
        internal ItemBehavior card;
        internal RelicBehavior relic;
        private GameObject box;
        private TextMeshProUGUI text;
        private RectTransform rt;
        private RectTransform host;
        private bool isRelic;

        private static readonly Color Back = new Color(0.07f, 0.06f, 0.05f, 0.9f);
        private static readonly Color Gold = new Color(1f, 0.8f, 0.345f);   // 게임 도감 NEW 색 #FFCC58

        internal static Tag Get(Component c, RectTransform host, TMP_Text fontFrom, bool relic)
        {
            var t = c.GetComponent<Tag>();
            if (t == null) t = c.gameObject.AddComponent<Tag>();
            if (t.box == null) { t.RemoveCopies(host); t.Build(host, fontFrom, relic); }   // 게임이 Instantiate 로 복제한 카드는 Tag 만 오고 참조는 비어 있음
            t.enabled = true;
            return t;
        }

        /// <summary>복제되어 따라온 이름표 오브젝트(참조 없음)를 지움</summary>
        private void RemoveCopies(Transform parent)
        {
            if (parent == null) return;
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var ch = parent.GetChild(i);
                if (ch.name == "CollectionMark" && ch.gameObject != box) { ch.gameObject.SetActive(false); Destroy(ch.gameObject); }
            }
        }

        private void Build(RectTransform h, TMP_Text fontFrom, bool relic)
        {
            host = h; isRelic = relic;
            box = new GameObject("CollectionMark", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            box.GetComponent<LayoutElement>().ignoreLayout = true;
            rt = (RectTransform)box.transform;
            rt.SetParent(host, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            var img = box.GetComponent<Image>();
            img.color = Back;
            img.raycastTarget = false;
            var tgo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            var trt = (RectTransform)tgo.transform;
            trt.SetParent(rt, false);
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
            trt.offsetMin = trt.offsetMax = Vector2.zero;
            text = tgo.GetComponent<TextMeshProUGUI>();
            if (fontFrom != null) { text.font = fontFrom.font; text.fontSharedMaterial = fontFrom.font.material; }
            text.color = Gold;
            text.fontStyle = FontStyles.Bold;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            box.SetActive(false);
        }

        internal static bool Uncollected(ItemBehavior card, RelicBehavior relic)
        {
            var col = CollectionData.Instance;
            if (col == null) return false;
            if (card != null) return CollectionData.IsCollectionCard(card) && !col.HasCard(card.Key);
            if (relic != null) return !col.HasRelic(relic.Key);
            return false;
        }

        private void LateUpdate()
        {
            if (box == null || text == null || rt == null || host == null)
            {
                // 복제본(Apply 전) 또는 이름표가 지워짐: 따라온 이름표를 지우고 쉼. 다시 Apply 되면 Get 이 새로 만듦
                RemoveCopies(transform);
                box = null; enabled = false;
                return;
            }
            bool show = false;
            try { show = Plugin.Enabled.Value && (card != null || relic != null) && Uncollected(card, relic); }
            catch (Exception e) { Plugin.Log.LogError(e); card = null; relic = null; }
            if (box.activeSelf != show) box.SetActive(show);
            if (!show) return;
            bool ko = Plugin.Ko;
            string s = isRelic ? (ko ? "미등록" : "New") : (ko ? "도감 미등록" : "Uncollected");
            if (text.text != s) text.text = s;
            var size = host.rect.size;
            float h = isRelic ? Mathf.Max(24f, size.y * 0.28f) : Mathf.Max(18f, size.y * 0.06f);
            text.fontSize = h * 0.72f;
            float w = text.GetPreferredValues(s).x + h * 0.6f;
            rt.sizeDelta = new Vector2(Mathf.Min(w, size.x * (isRelic ? 1.2f : 0.6f)), h);
            text.enableAutoSizing = true; text.fontSizeMax = h * 0.72f; text.fontSizeMin = h * 0.4f;
            rt.anchoredPosition = new Vector2(0f, isRelic ? 0f : -h * 0.15f);
            if (rt.GetSiblingIndex() != host.childCount - 1) rt.SetAsLastSibling();
        }

        private void OnDisable() { if (box != null) box.SetActive(false); }
    }

    [HarmonyPatch(typeof(CardUI), nameof(CardUI.Apply))]
    internal static class CardPatch
    {
        private static void Postfix(CardUI __instance, ItemParam itemParameter)
        {
            try
            {
                bool choice = Plugin.IsChoice(__instance);
                var tag = __instance.GetComponent<Tag>();
                if (!choice) { if (tag != null) { tag.card = null; tag.relic = null; } return; }
                tag = Tag.Get(__instance, (RectTransform)__instance.transform, __instance.nameUI, false);
                tag.card = itemParameter?.ItemBehavior; tag.relic = null;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    internal static class Find
    {
        /// <summary>아이콘 그림의 유물. 게임은 유물 그림을 아틀라스에서 꺼낼 때마다 복제("키(Clone)")하므로 그림 이름 = 유물 키로 찾음</summary>
        internal static RelicBehavior RelicBySprite(Sprite sprite)
        {
            if (sprite == null) return null;
            string key = sprite.name.Replace("(Clone)", "").Trim();
            foreach (var r in AssetManager.RelicBehaviors)
                if (r != null && r.Key == key) return r;
            return null;
        }
        internal static TMP_Text AnyFont() => UnityEngine.Object.FindObjectOfType<TextUI>();
    }

    [HarmonyPatch(typeof(RewardElementUI), nameof(RewardElementUI.Apply))]
    internal static class RewardRowPatch
    {
        private static void Postfix(RewardElementUI __instance, Reward reward)
        {
            try
            {
                if (__instance.iconUI == null) return;
                var relic = Find.RelicBySprite(reward?.Icon);
                var tag = __instance.iconUI.GetComponent<Tag>();
                if (relic == null) { if (tag != null) { tag.card = null; tag.relic = null; } return; }
                tag = Tag.Get(__instance.iconUI, __instance.iconUI.rectTransform, __instance.textUI, true);
                tag.relic = relic; tag.card = null;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(EventElementUI), nameof(EventElementUI.Apply))]
    internal static class EventRowPatch
    {
        private static void Postfix(EventElementUI __instance, EventSelect eventSelect)
        {
            try
            {
                if (__instance.symbol == null) return;
                var card = eventSelect?.GuideLinkParam?.card?.ItemBehavior;
                var relic = card == null ? Find.RelicBySprite(eventSelect?.Symbol) : null;
                var tag = __instance.symbol.GetComponent<Tag>();
                if (card == null && relic == null) { if (tag != null) { tag.card = null; tag.relic = null; } return; }
                tag = Tag.Get(__instance.symbol, __instance.symbol.rectTransform, __instance.textUI, true);
                tag.card = card; tag.relic = relic;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(RelicUI), nameof(RelicUI.Apply))]
    internal static class RelicPatch
    {
        private static void Postfix(RelicUI __instance, RelicBehavior relicBehavior)
        {
            try
            {
                bool choice = Plugin.IsChoice(__instance);
                var tag = __instance.GetComponent<Tag>();
                if (!choice) { if (tag != null) { tag.card = null; tag.relic = null; } return; }
                var font = UnityEngine.Object.FindObjectOfType<TextUI>();
                tag = Tag.Get(__instance, (RectTransform)__instance.transform, font, true);
                tag.relic = relicBehavior; tag.card = null;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}
