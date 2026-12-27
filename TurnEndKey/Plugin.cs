using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.TurnEndKey
{
    /// <summary>
    /// 키보드 턴 종료 단축키 (기본 F = Finish, 모드 관리에서 변경). 게임 키 배정(InputGroup·Option.inputKey)과 다른 모드에서 F 는 안 씀. 게임 패드 X 버튼과 같은 경로로 '턴 종료' 버튼을 누름(turnEndButtonUI.Click → BattleUI.TurnEnd).
    /// 협동(온라인·싱글)도 버튼을 누른 것과 같음.
    ///
    /// 겹침 방지 (어떤 키든 같은 기준. 특히 E 로 바꾸면): 게임은 PC에서 E 를 마우스 우클릭 대신으로 씀(SwappedMouseInput.IsRightKey). 전투에서 우클릭은
    ///   인벤토리 아이템 위 = 아이템 사용(InventoryBattleUI), 카드 설명이 떠 있을 때 = 상세창(GuideLinkUI), 들고 있는 동안 = 상호작용(PickUI).
    /// 그래서 다음일 때는 턴 종료를 하지 않음 (E 라면 원래 우클릭으로만 동작)
    ///  - 게임이 턴 종료 버튼을 못 누르게 할 때: 버튼 꺼짐, 내 턴 아님, 연출 중, 팝업·대화·옵션·전환 중(GamepadShortcut.IsBlocked),
    ///    상세창·덱·인벤토리 화면·보상·이벤트 창(IsBattleOverlayOpen), 글자 입력 중
    ///  - 마우스가 전투 인벤토리나 손패 위, 설명창(툴팁)이 떠 있음, 카드·아이템을 끌거나 숫자키로 들고 있음, 마우스 버튼을 누르고 있음
    ///  - Shift/Ctrl/Alt 를 누르고 있음 (카드 표식 Shift+우클릭, 인벤토리 맞춤 Alt, 유물 강제 보기 Ctrl+Alt 몫)
    ///  - Steam Deck (게임이 E 를 B 버튼, R 을 턴 종료로 이미 씀)
    /// 안내(ShowGuide): 턴 종료 버튼 안 왼쪽에 키 이름. 지금 누르면 동작하지 않는 상태면 흐리게
    /// </summary>
    [BepInPlugin(Guid, "Turn End Key", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.turnendkey";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "턴 종료 단축키";
        public const bool SingleOnly = false;
        public const string MenuOptions = "General/Key;Guide/ShowGuide";

        // 게임이 쓰지 않는 키만 (WASD=커서 이동, Space=좌클릭, 숫자=손패, Esc, 방향키 제외)
        private static readonly string[] Keys = { "F", "E", "Q", "R", "T", "G", "Tab" };

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> Key;
        internal static ConfigEntry<bool> ShowGuide;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null) return null;
            if (key == "Key") return korean ? "턴 종료 키" : "Turn end key";
            if (key == "ShowGuide") return korean ? "버튼에 키 표시" : "Show key on button";
            return null;
        }

        internal static KeyCode KeyCode
        {
            get { try { return (KeyCode)Enum.Parse(typeof(KeyCode), Key.Value, true); } catch { return KeyCode.F; } }
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            Key = Config.Bind("General", "Key", "F", new ConfigDescription("턴 종료 키 (기본 F = Finish. E 는 게임의 우클릭 대신 키와 같아서, 인벤토리·손패 위나 설명창이 떠 있을 때는 턴 종료하지 않음)",
                new AcceptableValueList<string>(Keys)));
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "전투 중 턴 종료 버튼 안 왼쪽에 키 이름 표시 (지금 누르면 동작하지 않으면 흐리게)");
        }

        private void Update()
        {
            try { TurnKey.Tick(); }
            catch (Exception e) { Log.LogError(e); enabled = false; }
        }
    }

    internal static class TurnKey
    {
        private static readonly AccessTools.FieldRef<BattleUI, InventoryBattleUI> Inventory = AccessTools.FieldRefAccess<BattleUI, InventoryBattleUI>("inventoryBattleUI");
        private static readonly System.Reflection.PropertyInfo GroupProp = AccessTools.Property(typeof(BattleUI), "CanvasGroup");
        private static readonly Color Cream = new Color(1f, 0.96f, 0.86f, 1f);
        private static readonly Color Dim = new Color(1f, 0.96f, 0.86f, 0.35f);
        private static TextMeshProUGUI badge;
        private static System.Reflection.MethodInfo newText;

        public static void Tick()
        {
            var battle = Getable.Get<BattleUI>();
            bool inBattle = Plugin.Enabled.Value && battle != null && battle.isActiveAndEnabled && battle.turnEndButtonUI != null
                && !MobileInput.IsMobile && !GameInput.IsSteamDeck;
            bool ready = inBattle && ButtonReady(battle);
            string why = ready ? Blocked(battle, Input.mousePosition) : "not ready";
            bool can = ready && why == null;

            UpdateBadge(battle, inBattle && ready && Plugin.ShowGuide.Value && !GameInput.IsGamepadActive, can);

            if (can && Input.GetKeyDown(Plugin.KeyCode))
            {
                battle.turnEndButtonUI.Click();
                Plugin.Log.LogInfo("턴 종료 (" + Plugin.Key.Value + ")");
            }
        }

        /// <summary>게임이 패드 X 버튼으로 턴을 끝내는 조건과 같음 (BattleUI.Update)</summary>
        private static bool ButtonReady(BattleUI battle)
        {
            if (battle.turnEndButtonUI.IsDisable) return false;
            var group = GroupProp?.GetValue(battle) as CanvasGroup;
            if (group != null && !group.blocksRaycasts) return false;
            if (AnimationEventManager.Instance != null && AnimationEventManager.Instance.IsBusy) return false;
            return true;
        }

        /// <summary>턴 종료를 하면 안 되는 이유 (없으면 null)</summary>
        internal static string Blocked(BattleUI battle, Vector2 pointer)
        {
            if (SwappedMouseInput.IsTextInputFocused()) return "text";
            if (GamepadShortcut.IsBlocked()) return "blocked";
            if (GamepadShortcut.IsBattleOverlayOpen()) return "overlay";
            if (PickUI.Current != null || HandCardUI.KeyPicking != null) return "pick";
            if (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2)) return "mouse";
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return "modifier";
            var guide = GuideLinkUI.Instance;
            if (guide != null && ((guide.guideTextUI != null && guide.guideTextUI.gameObject.activeInHierarchy) || (guide.cardUI != null && guide.cardUI.gameObject.activeInHierarchy))) return "tooltip";
            var inv = Inventory(battle);
            if (inv != null)
            {
                if (Over(inv.inventoryUI, pointer)) return "inventory";
                if (Over(inv.handUI, pointer)) return "hand";
            }
            return null;
        }

        private static readonly System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult> hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();

        /// <summary>마우스 아래 UI 중에 c(인벤토리·손패)의 자식이 있으면 true (영역 사각형은 화면 전체거나 0 이라 못 씀)</summary>
        private static bool Over(Component c, Vector2 pointer)
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (c == null || es == null || !c.gameObject.activeInHierarchy) return false;
            hits.Clear();
            es.RaycastAll(new UnityEngine.EventSystems.PointerEventData(es) { position = pointer }, hits);
            foreach (var h in hits)
                if (h.gameObject != null && h.gameObject.transform.IsChildOf(c.transform)) return true;
            return false;
        }

        private static void UpdateBadge(BattleUI battle, bool show, bool can)
        {
            if (!show) { if (badge != null && badge.gameObject.activeSelf) badge.gameObject.SetActive(false); return; }
            if (badge == null && !CreateBadge(battle)) return;
            if (!badge.gameObject.activeSelf) badge.gameObject.SetActive(true);
            string label = Plugin.Key.Value;
            if (badge.text != label) badge.text = label;
            var color = can ? Cream : Dim;
            if (badge.color != color) badge.color = color;
        }

        private static bool CreateBadge(BattleUI battle)
        {
            newText = newText ?? AccessTools.Method(typeof(CoopUI), "NewText");
            if (newText == null || !(battle.turnEndButtonUI.transform is RectTransform button)) return false;
            var size = new Vector2(44f, 40f);
            badge = (TextMeshProUGUI)newText.Invoke(null, new object[] { "TurnEndKey_Badge", button, "", 30f, Vector2.zero, size, Cream, TextAlignmentOptions.Center });
            badge.enableWordWrapping = false;
            badge.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var rt = badge.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = BadgeOffset;
            Plugin.Log.LogInfo("턴 종료 버튼에 키 표시 추가");
            return true;
        }

        // 버튼 안 왼쪽 ("턴 종료" 글자 왼쪽 빈 곳, 캔버스 단위)
        private static readonly Vector2 BadgeOffset = new Vector2(40f, 2f);
    }
}
