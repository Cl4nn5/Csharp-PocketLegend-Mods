using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.AltarProgress
{
    /// <summary>
    /// 제단이 나오는 판(시련 7 이상, PlayData.IsAltarUnlocked)에서 화면 오른쪽 위(시드 글자 아래)에 맵의 제단 아이콘(Map_Altar)을 띄운다.
    ///  - 마우스를 올리면 제단 진행도 4가지를 게임 제단 화면에 보이는 순서(슬롯의 화면 x 좌표, 왼쪽부터)로: "체력 0 / 15" … (모두 게임 낱말)
    ///    (AltarUI.slots 배열 순서는 화면 순서와 다름. 제단 화면을 못 읽으면 실제 화면 순서인 체력·골드·강화석·음식)
    ///  - 다 바친 자원은 같은 줄을 흐리게. 4가지 모두 바치면 아이콘도 흐리게
    ///  - 자동 배치에서 빠져(ignoreLayout) 다른 UI 를 밀지 않음. 크기·자리 고정
    /// </summary>
    [BepInPlugin(Guid, "Altar Progress", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.altarprogress";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "제단 진행도";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
        }

        private void LateUpdate()
        {
            try { AltarIcon.Tick(); }
            catch (Exception e) { Log.LogError(e); enabled = false; }
        }
    }

    internal static class AltarIcon
    {
        private const string Name = "AltarProgress_Icon";
        private const float Size = 56f;
        // 시드 글자(ResourceUI/Seed, 오른쪽 위 기준점) 에서 아이콘 가운데까지 (캔버스 단위)
        private static readonly Vector2 FromSeed = new Vector2(-34f, -48f);
        private static readonly Color Done = new Color(1f, 1f, 1f, 0.45f);
        private static Image icon;
        private static bool complete;

        private static readonly AltarType[] FallbackOrder = { AltarType.Hp, AltarType.Gold, AltarType.EnhanceCoin, AltarType.Food };
        private static AltarType[] screenOrder;

        public static void Tick()
        {
            var play = PlayData.Instance?.Value;
            var playUI = Getable.Get<PlayUI>();
            bool want = Plugin.Enabled.Value && play != null && play.IsAltarUnlocked && playUI != null && playUI.isActiveAndEnabled;
            if (!want) { if (icon != null && icon.gameObject.activeSelf) icon.gameObject.SetActive(false); return; }
            if (icon == null && !Create(playUI)) return;
            if (!icon.gameObject.activeSelf) icon.gameObject.SetActive(true);
            bool all = play.IsAltarComplete;
            if (all != complete) { complete = all; icon.color = all ? Done : Color.white; }
        }

        private static bool Create(PlayUI playUI)
        {
            var seed = playUI.transform.Find("ResourceUI/Seed") as RectTransform;
            var sprite = AssetManager.GetSprite("Map_Altar");
            if (seed == null || sprite == null) return false;
            var go = new GameObject(Name, typeof(RectTransform), typeof(Image), typeof(LayoutElement), typeof(FuncLinkUI));
            go.layer = seed.gameObject.layer;
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)go.transform;
            rt.SetParent(seed.parent, false);
            rt.anchorMin = seed.anchorMin; rt.anchorMax = seed.anchorMax;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(Size, Size);
            rt.anchoredPosition = seed.anchoredPosition + FromSeed;
            icon = go.GetComponent<Image>();
            icon.sprite = sprite;
            icon.preserveAspect = true;
            icon.raycastTarget = true;
            complete = false;
            go.GetComponent<FuncLinkUI>().GuideLinkParam = new GuideLinkParam { getName = () => Msg("MapType_Altar_Name"), getDesc = Desc, direction = Vector2.down };
            Plugin.Log.LogInfo("제단 아이콘 추가");
            return true;
        }

        /// <summary>제단 화면과 같은 순서로 "자원 바친 수 / 필요 수" 4줄. 다 바친 줄은 흐리게</summary>
        private static string Desc()
        {
            var play = PlayData.Instance?.Value;
            if (play == null) return "";
            var order = Order();
            return string.Join("\n", order.Select(t =>
            {
                int cost = Cost(t);
                int got = play.altar.Contains(t) ? cost : Mathf.Min(cost, play.altarOffer.TryGetValue(t, out var v) ? v : 0);
                string line = Msg("Resources_" + Key(t) + "_Name") + " " + got + " / " + cost;
                return got >= cost ? "<alpha=#77>" + System.Text.RegularExpressions.Regex.Replace(line, "</?color[^>]*>", "") + "<alpha=#FF>" : line;
            }));
        }

        /// <summary>제단 화면의 슬롯을 왼쪽부터 (화면 x 좌표). 한 번 읽으면 기억</summary>
        private static AltarType[] Order()
        {
            if (screenOrder != null) return screenOrder;
            var alt = Getable.Get<AltarUI>();
            if (alt?.slots == null || alt.slots.Length != FallbackOrder.Length || alt.slots.Any(s => s?.buttonUI == null)) return FallbackOrder;
            var xs = alt.slots.Select(s => (s.altarType, x: ((RectTransform)s.buttonUI.transform).position.x)).ToList();
            if (xs.Select(v => Mathf.Round(v.x * 100f)).Distinct().Count() != xs.Count) return FallbackOrder;   // 아직 배치 전
            screenOrder = xs.OrderBy(v => v.x).Select(v => v.altarType).ToArray();
            Plugin.Log.LogInfo("제단 화면 순서: " + string.Join(", ", screenOrder));
            return screenOrder;
        }

        // 게임 AltarUI.GetCost / GetResourceKey 와 같은 값 (private 이라 옮겨 둠)
        private static int Cost(AltarType t) => t switch { AltarType.EnhanceCoin => 3, AltarType.Food => 5, AltarType.Hp => 15, AltarType.Gold => 30, _ => 0 };
        private static string Key(AltarType t) => t switch { AltarType.Hp => "HP", AltarType.Gold => "Money", AltarType.Food => "Food", AltarType.EnhanceCoin => "EnhanceCoin", _ => t.ToString() };

        private static string Msg(string key)
        {
            try { return Option.Instance?.GetMessageText(key) ?? key; } catch { return key; }
        }
    }
}
