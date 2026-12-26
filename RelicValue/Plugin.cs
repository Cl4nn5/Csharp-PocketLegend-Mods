using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace PocketLegend.RelicValue
{
    /// <summary>
    /// 가지고 있는 유물 아이콘(화면 위 유물 줄)의 오른쪽 아래 모서리에 현재 값을 숫자로 표시한다.
    ///
    /// 값을 고르는 순서 (값이 여러 개면 하나만):
    ///  1) 설명 괄호 안의 숫자 — 예: 중력 무시 장갑 "(최대 피해 : 19)" → 19.
    ///     설명창과 같은 문구(RelicBehavior.Descript)를 그대로 읽으므로 항상 설명창과 같다.
    ///  2) 남은 턴 — "두번째/세번째 턴에 ..." 유물. 전투 중, 발동 턴 전까지만 (PartyData.turnCount 는 첫 턴이 0)
    ///  3) 남은 횟수 — 전투마다 플레이어에게 붙는 숨은 카운터 버프 값 (예: 아이템 10개 사용 시 → 10, 9, 8 ...)
    ///  값이 없는 유물에는 아무것도 표시하지 않는다.
    ///
    /// 게임 구조:
    ///  - 유물 줄: PlayerRelicUI.elementParent 아래 RelicUI 들 (Refresh 때 i 번째 칸 = PlayData.Relics[i])
    ///  - PlayerRelicUI 는 플러그인보다 먼저 만들어질 수 있어 Update 에서 찾아 붙인다
    /// </summary>
    [BepInPlugin(Guid, "Relic Value", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.relicvalue";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "유물 수치 표시";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            RelicValues.LogMissing();
            new Harmony(Guid).PatchAll(typeof(RelicUseFix));
        }

        private PlayerRelicUI attached;

        private void Update()
        {
            var ui = Getable.Get<PlayerRelicUI>();
            if (ui == null || ui == attached) return;
            attached = ui;
            if (ui.GetComponent<RelicValueLabels>() == null) ui.gameObject.AddComponent<RelicValueLabels>();
        }
    }

    /// <summary>
    /// 게임 버그 방지 (모드 켜기/끄기와 상관없이 항상 적용):
    ///  타이틀에서 "이어하기"로 바로 상점에 들어가면 유물 줄 아이콘이 아직 한 번도 켜진 적이 없어 Awake 가 안 돌았고,
    ///  RelicUI.Animator 가 비어 있음. 이때 상점 할인 유물(Relic_RerollSale)이 RelicUI.OnUse 를 부르면
    ///  NullReferenceException 으로 상점 준비(ShopUI.Setup)가 중간에 멈춰 상품이 NAME/TEXT_EMPTY 로 깨짐.
    ///  → OnUse 전에 Animator 를 직접 채우고, 그래도 없으면 반짝임 연출만 건너뜀
    /// </summary>
    internal static class RelicUseFix
    {
        private static readonly AccessTools.FieldRef<RelicUI, Animator> AnimatorField =
            AccessTools.FieldRefAccess<RelicUI, Animator>("<Animator>k__BackingField");
        private static bool logged;

        [HarmonyPrefix, HarmonyPatch(typeof(RelicUI), nameof(RelicUI.OnUse))]
        private static bool RelicUI_OnUse(RelicUI __instance)
        {
            try
            {
                if (__instance == null) return false;
                ref var animator = ref AnimatorField(__instance);
                if (animator == null) animator = __instance.GetComponent<Animator>();
                if (animator != null && __instance.fx != null) return true;
                if (!logged) { logged = true; Plugin.Log.LogWarning("유물 아이콘이 아직 준비되지 않아 사용 연출을 건너뜀 (게임 버그 방지)"); }
                return false;
            }
            catch (Exception e) { Plugin.Log.LogError(e); return false; }
        }
    }

    /// <summary>유물마다 "지금 표시할 값"을 구함 (없으면 null)</summary>
    internal static class RelicValues
    {
        // 남은 턴: 유물 → 발동하는 턴 번호 (turnCount 기준, 첫 턴 = 0). 그 턴이 오기 전까지 "발동 턴 - 현재 턴"
        private static readonly Dictionary<string, int> TurnRelics = new Dictionary<string, int>
        {
            { "Relic_StartDefense2", 1 },        // 두번째 턴에 방어 획득
            { "Relic_StartAddInventory", 1 },    // 두번째 턴에 인벤토리 획득
            { "Relic_StartDefense3", 2 },        // 세번째 턴에 방어 획득
            { "Relic_HandCountByTurn", 2 },      // 세번째 턴에 손패 수 증가
            { "Relic_HandCountByUntilTurn", 2 }, // 세번째 턴 까지 손패 수 증가 (끝나는 턴)
        };

        // 남은 횟수: 유물 → 전투마다 플레이어에게 붙는 카운터 버프 (버프 값 = 남은 횟수, 0 이 되면 발동)
        private static readonly Dictionary<string, string> CounterRelics = new Dictionary<string, string>
        {
            { "Relic_HandCountByUsed", "Buff_RelicHandCountByUsed" },           // 아이템 10개 사용 시
            { "Relic_HandCountByDiscard", "Buff_RelicHandCountByDiscard" },     // 아이템 3개 버릴 시
            { "Relic_HandCountByExtintion", "Buff_RelicHandCountByExtintion" }, // 최초로 소멸 시 (1회)
            { "Relic_HandCountByUnused", "Buff_RelicHandCountByUnused" },       // 사용 안 한 아이템 3개 이상으로 턴 종료 시 (1회)
            { "Relic_HandCountByShuffle", "Buff_RelicHandCountByShuffle" },     // 묶음을 섞으면 (1회)
            { "Relic_HandResetByUse", "Buff_HandResetByUse" },                  // 5개 사용할 때마다 (5 → 1, 다시 5)
            { "Relic_IgnoreObstruction", "Buff_IgnoreObstruction" },            // 방해 아이템 무시 남은 횟수
        };

        // 괄호 안 마지막 숫자. 예: "(최대 피해 : 19)" → 19
        private static readonly Regex Paren = new Regex(@"\(([^()]*?)(-?\d+)\s*\)", RegexOptions.Compiled);
        private static readonly Regex Tags = new Regex(@"<[^>]*>", RegexOptions.Compiled);

        public static string Get(RelicBehavior relic)
        {
            if (relic == null) return null;

            // 1) 설명 괄호 안 값
            string desc = null;
            try { desc = relic.Descript; } catch { }
            if (!string.IsNullOrEmpty(desc))
            {
                var matches = Paren.Matches(Tags.Replace(desc, ""));
                if (matches.Count > 0) return matches[matches.Count - 1].Groups[2].Value;
            }

            var play = PlayData.Instance.Value;
            var party = play?.partyData?.Value;
            if (play == null || party == null || !party.IsBattle) return null;

            // 2) 남은 턴
            if (TurnRelics.TryGetValue(relic.Key, out int turn))
            {
                int left = turn - party.turnCount;
                return left > 0 ? left.ToString() : null;
            }

            // 3) 남은 횟수
            if (CounterRelics.TryGetValue(relic.Key, out string buffKey))
            {
                var buff = Behavior<ItemBehavior>.Get(buffKey);
                if (buff == null || play.playerData == null) return null;
                int count = play.playerData.GetBuffValue(buff);
                return count > 0 ? count.ToString() : null;
            }
            return null;
        }

        /// <summary>게임 업데이트로 이름이 바뀐 유물/버프가 있으면 로그에 남김 ("Could not find" 와 같은 용도)</summary>
        public static void LogMissing()
        {
            var asm = typeof(RelicBehavior).Assembly;
            foreach (var key in TurnRelics.Keys)
                if (asm.GetType(key) == null) Plugin.Log.LogWarning("Could not find relic " + key);
            foreach (var pair in CounterRelics)
            {
                if (asm.GetType(pair.Key) == null) Plugin.Log.LogWarning("Could not find relic " + pair.Key);
                if (asm.GetType(pair.Value) == null) Plugin.Log.LogWarning("Could not find buff " + pair.Value);
            }
        }
    }

    /// <summary>PlayerRelicUI 에 붙어서 유물 아이콘마다 숫자를 갱신</summary>
    internal class RelicValueLabels : MonoBehaviour
    {
        private const string LabelName = "RelicValue_Label";
        private const float Interval = 0.1f; // 0.1초마다 갱신 (매 프레임 설명 문구를 만들 필요는 없음)

        private static readonly Func<RelicUI, RelicBehavior> GetRelic = CreateGetter();

        private static Func<RelicUI, RelicBehavior> CreateGetter()
        {
            // RelicUI.RelicBehavior 는 private 속성이라 리플렉션으로 읽음
            var getter = AccessTools.PropertyGetter(typeof(RelicUI), "RelicBehavior");
            if (getter == null) { Plugin.Log.LogWarning("Could not find RelicUI.RelicBehavior"); return _ => null; }
            return (Func<RelicUI, RelicBehavior>)Delegate.CreateDelegate(typeof(Func<RelicUI, RelicBehavior>), getter);
        }

        private PlayerRelicUI ui;
        private float timer;
        private TMP_FontAsset font;
        private float fontSize = 30f;

        private void Awake()
        {
            ui = GetComponent<PlayerRelicUI>();
            // 글꼴과 크기: 오른쪽 위 자원 표시(덱 아이콘 옆 숫자)와 같게
            var resource = Getable.Get<ResourceUI>();
            var sample = resource != null ? resource.GetComponentInChildren<TMP_Text>(true) : null;
            if (sample != null)
            {
                font = sample.font;
                fontSize = Mathf.Clamp(sample.fontSize, 22f, 40f);
            }
        }

        private void Update()
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = Interval;
            try { Refresh(); }
            catch (Exception e) { Plugin.Log.LogError(e); enabled = false; }
        }

        private void Refresh()
        {
            var parent = ui != null ? ui.elementParent : null;
            if (parent == null) return;
            bool on = Plugin.Enabled.Value;
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                var relicUI = child.GetComponent<RelicUI>();
                if (relicUI == null) continue;
                string value = on && child.gameObject.activeSelf ? RelicValues.Get(GetRelic(relicUI)) : null;
                var label = child.Find(LabelName);
                if (value == null)
                {
                    if (label != null) label.gameObject.SetActive(false);
                    continue;
                }
                var tmp = label != null ? label.GetComponent<TextMeshProUGUI>() : Create(child);
                if (!tmp.gameObject.activeSelf) tmp.gameObject.SetActive(true);
                if (tmp.text != value) tmp.text = value;
                tmp.transform.SetAsLastSibling(); // 아이콘 그림보다 위에
            }
        }

        private TextMeshProUGUI Create(Transform icon)
        {
            var go = new GameObject(LabelName, typeof(RectTransform), typeof(TextMeshProUGUI));
            var rt = (RectTransform)go.transform;
            rt.SetParent(icon, false);
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f); // 아이콘 오른쪽 아래 모서리
            rt.pivot = new Vector2(1f, 0f);
            rt.sizeDelta = new Vector2(80f, fontSize + 6f);
            rt.anchoredPosition = new Vector2(2f, -2f);

            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (font != null)
            {
                tmp.font = font;
                tmp.fontSharedMaterial = font.material;
            }
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.BottomRight;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false; // 마우스를 올렸을 때 설명창이 뜨는 것을 막지 않도록
            // 2색: 흰 숫자 + 어두운 테두리 (재질 인스턴스에만 적용되어 다른 글자에는 영향 없음)
            tmp.color = Color.white;
            tmp.outlineColor = new Color32(20, 16, 12, 255);
            tmp.outlineWidth = 0.3f;
            return tmp;
        }
    }
}
