using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace PocketLegend.FakeArmorMark
{
    /// <summary>
    /// 방어량이 없는 방어구('가짜 방어구')를 구분해 보여 준다. 응환성갑처럼 "방어구 방어량 n 증가" 효과는 이런 방어구에 적용되지 않는다.
    /// - 판단은 게임 그대로: 방어구(ItemType.Armor) 이면서 InvenBehavior.IsValue(ItemParam) == false. 목록을 따로 두지 않음.
    ///   (헬스코르·키비시스처럼 늘 false 인 것, 사지소·오한처럼 특정 강화가 붙어야 true 가 되는 것 모두 자동)
    /// - 설명창: 게임의 키워드 설명 상자(ItemParam.GetSubGuide) 끝에 "방어량 없음" 상자 하나.
    ///   남은 강화 중 붙으면 IsValue 가 true 가 되는 강화가 있으면 그 강화 문구도 안내(게임이 강화 미리보기에 쓰는 방식으로 미리보기 카드를 만들어 IsValue 를 물어봄)
    /// - 표식: 방패 아이콘(게임의 방어 의도 그림)에 빨간 사선. 인벤토리 아이템은 그림 왼쪽 아래(Item Progress 의 1/3 은 오른쪽 아래),
    ///   카드는 그림 왼쪽 아래(Card Mark 표식은 오른쪽 위). 강화로 방어량이 생기면 표식도 사라짐
    /// </summary>
    [BepInPlugin(Guid, "Fake Armor Mark", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.fakearmormark";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "방어량 없는 방어구 표시";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }

        internal static bool Korean => Option.Instance == null || Option.Instance.languageKey == "KOR";

        /// <summary>방어량 없는 방어구인가 (게임 IsValue 그대로)</summary>
        public static bool IsFake(ItemParam p)
        {
            if (p == null || !(p.ItemBehavior is InvenBehavior inv) || inv.ItemType != ItemType.Armor) return false;
            return !inv.IsValue(p);
        }

        /// <summary>붙으면 방어량이 생기는 남은 강화의 문구. 없으면 null</summary>
        public static string RealEnhance(ItemParam p)
        {
            if (!(p.ItemBehavior is InvenBehavior inv)) return null;
            var possible = inv.PossibleEnhances;
            if (possible == null) return null;
            var have = p.CardData != null ? p.CardData.enhances.ToList() : new List<int>();
            if (have.Count >= 3) return null;   // CardData 는 강화를 3개까지만 가짐
            int variable = p.CardData != null ? p.CardData.Variable : 0;
            for (int k = 0; k < possible.Count; k++)
            {
                if (have.Contains(k) || possible[k] == null) continue;
                var preview = new CardData(inv, variable, new List<int>(have) { k }, isPreview: true);
                if (inv.IsValue(preview.ItemParam))
                    return possible[k].GetDescript?.Invoke()?.Replace('\n', ' ');
            }
            return null;
        }
    }

    [HarmonyPatch(typeof(ItemParam), nameof(ItemParam.GetSubGuide))]
    internal static class SubGuidePatch
    {
        internal static string GuideName => Plugin.Korean ? "방어량 없음" : "No DEF";
        private static void Postfix(ItemParam __instance, List<GuideParam> __result)
        {
            try
            {
                if (!Plugin.Enabled.Value || __result == null || !Plugin.IsFake(__instance)) return;
                var p = __instance;
                __result.Add(new GuideParam
                {
                    getName = () => GuideName.SetColor(ColorType.Attribute),
                    getDesc = () =>
                    {
                        string s = Plugin.Korean ? "방어량 증가 효과 대상 아님" : "DEF increase effects do not apply";
                        string en = Plugin.RealEnhance(p);
                        if (!string.IsNullOrEmpty(en)) s += Plugin.Korean ? "\n강화 '" + en + "' 시 방어량 생김" : "\nGains DEF with enhancement '" + en + "'";
                        return s.SetColor(ColorType.Normal);
                    }
                });
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>
    /// 게임 설명 상자 줄(SubGuideUI)은 화면 안으로 옮겨 주지 않음. 상자가 많은 방어구(예: 새 혼천릉, 1280x720 손패)는 우리 상자를 더하면 화면 밖으로 나감
    /// → 상자 줄이 화면을 벗어나면 우리 상자만 숨김(위치는 옮기지 않음). 카드 그림의 표식은 그대로 보임
    /// </summary>
    [HarmonyPatch(typeof(SubGuideUI), nameof(SubGuideUI.Apply))]
    internal static class SubGuideFitPatch
    {
        private static void Postfix(SubGuideUI __instance)
        {
            try { if (__instance.GetComponent<FitGuard>() == null) __instance.gameObject.AddComponent<FitGuard>(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    internal class FitGuard : MonoBehaviour
    {
        private static readonly Vector3[] corners = new Vector3[4];
        private CanvasGroup hidden;   // 우리가 투명하게 만든 상자 (게임이 다른 설명에 다시 쓰면 되돌림)

        private void LateUpdate()
        {
            try
            {
                GameObject mine = null;
                var name = SubGuidePatch.GuideName;
                for (int i = 0; i < transform.childCount && mine == null; i++)
                {
                    var c = transform.GetChild(i).gameObject;
                    if (!c.activeSelf) continue;
                    foreach (var t in c.GetComponentsInChildren<TMP_Text>(false))
                        if (t.text != null && t.text.Contains(name)) { mine = c; break; }
                }
                if (hidden != null && (mine == null || hidden.gameObject != mine)) { hidden.alpha = 1f; hidden = null; }
                if (mine == null) return;
                var root = mine.GetComponentInParent<Canvas>()?.rootCanvas;
                if (root == null) return;
                var cam = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
                ((RectTransform)mine.transform).GetWorldCorners(corners);
                float minY = float.MaxValue, maxY = float.MinValue;
                foreach (var w in corners) { var p = RectTransformUtility.WorldToScreenPoint(cam, w); minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
                bool outside = minY < 0f || maxY > Screen.height;
                if (outside)
                {
                    var cg = mine.GetComponent<CanvasGroup>();
                    if (cg == null) cg = mine.AddComponent<CanvasGroup>();
                    cg.alpha = 0f; hidden = cg;
                }
                else if (hidden != null) { hidden.alpha = 1f; hidden = null; }
            }
            catch (Exception e) { Plugin.Log.LogError(e); enabled = false; }
        }
    }

    /// <summary>방패 + 빨간 사선 표식</summary>
    internal static class Mark
    {
        internal const string Name = "FakeArmorMark";
        internal static readonly Color Red = new Color(1f, 0.25f, 0.25f, 1f);
        private static Sprite shield;
        private static readonly Vector3[] corners = new Vector3[4];

        private static Sprite Shield => shield != null ? shield : (shield = AssetManager.GetSprite("Intent_Defense"));

        internal static RectTransform Get(Transform parent, bool create)
        {
            var t = parent.Find(Name);
            if (t != null || !create) return (RectTransform)t;
            var go = new GameObject(Name, typeof(RectTransform), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.sprite = Shield;
            img.preserveAspect = true;
            img.raycastTarget = false;   // 게임 설명창·클릭을 막지 않도록
            var slash = new GameObject("Slash", typeof(RectTransform));
            var srt = (RectTransform)slash.transform;
            srt.SetParent(rt, false);
            srt.anchorMin = srt.anchorMax = new Vector2(0.5f, 0.5f);
            srt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            var simg = slash.AddComponent<Image>();
            simg.color = Red;
            simg.raycastTarget = false;
            var outline = slash.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.8f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);
            return rt;
        }

        /// <summary>source 그림의 화면 기준 왼쪽 아래 모서리에 size 크기로 놓음 (회전한 아이템도 화면 기준)</summary>
        internal static void Place(RectTransform mark, RectTransform root, RectTransform source, float size, float inset)
        {
            source.GetWorldCorners(corners);
            float minX = float.MaxValue, minY = float.MaxValue;
            foreach (var w in corners)
            {
                Vector2 p = root.InverseTransformPoint(w);
                minX = Mathf.Min(minX, p.x);
                minY = Mathf.Min(minY, p.y);
            }
            mark.SetAsLastSibling();
            mark.localRotation = Quaternion.identity;
            mark.localScale = Vector3.one;
            mark.anchorMin = mark.anchorMax = new Vector2(0.5f, 0.5f);
            mark.pivot = Vector2.zero;
            mark.sizeDelta = new Vector2(size, size);
            mark.localPosition = new Vector3(minX + inset, minY + inset, 0f);
            var slash = (RectTransform)mark.Find("Slash");
            slash.sizeDelta = new Vector2(size * 1.15f, Mathf.Max(3f, size * 0.13f));
        }

        internal static void Hide(Transform parent)
        {
            var m = Get(parent, false);
            if (m != null) m.gameObject.SetActive(false);
        }
    }

    [HarmonyPatch(typeof(ItemUI), nameof(ItemUI.Apply), new[] { typeof(ItemParam), typeof(RotationType) })]
    internal static class ItemUIPatch
    {
        private static void Postfix(ItemUI __instance, ItemParam itemParam)
        {
            try
            {
                if (!Plugin.Enabled.Value || !Plugin.IsFake(itemParam)) { Mark.Hide(__instance.transform); return; }
                var root = (RectTransform)__instance.transform;
                var source = __instance.image != null && __instance.image.enabled ? __instance.image.rectTransform : root;
                var m = Mark.Get(__instance.transform, true);
                m.gameObject.SetActive(true);
                Mark.Place(m, root, source, 40f, 3f);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>게임은 아이템 상태(SetState)마다 아래 모든 Image 색을 흰색/회색으로 덮어씀 → 사선만 빨강(회색 상태면 같은 비율로 어둡게)으로 다시 칠함</summary>
    [HarmonyPatch(typeof(ItemUI), nameof(ItemUI.SetState))]
    internal static class ItemStatePatch
    {
        private static void Postfix(ItemUI __instance, ItemUI.State state)
        {
            try
            {
                var m = Mark.Get(__instance.transform, false);
                var slash = m != null ? m.Find("Slash") : null;
                if (slash == null) return;
                bool dim = state == ItemUI.State.Disable || state == ItemUI.State.Remove;
                slash.GetComponent<Image>().color = dim ? new Color(Mark.Red.r * 0.3f, Mark.Red.g * 0.3f, Mark.Red.b * 0.3f, 1f) : Mark.Red;
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(CardUI), nameof(CardUI.Apply))]
    internal static class CardUIPatch
    {
        private static void Postfix(CardUI __instance, ItemParam itemParameter)
        {
            try
            {
                if (!Plugin.Enabled.Value || !Plugin.IsFake(itemParameter) || __instance.spriteUI == null) { Mark.Hide(__instance.transform); return; }
                var root = (RectTransform)__instance.transform;
                var art = __instance.spriteUI.rectTransform;
                var m = Mark.Get(__instance.transform, true);
                m.gameObject.SetActive(true);
                float size = Mathf.Clamp(root.rect.width * 0.17f, 24f, 96f);
                Mark.Place(m, root, art, size, size * 0.12f);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}
