using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PocketLegend.RandomCharacter
{
    /// <summary>
    /// 새로하기 캐릭터 선택 화면(CharacterSelectUI)의 캐릭터 얼굴 줄 끝에 같은 크기의 "?" 칸을 붙인다.
    ///  - 누르면 해금된(시작 가능한) 캐릭터 중 하나를 무작위로 고르고, 선택을 잠가 다른 캐릭터로 바꿀 수 없게 한다.
    ///  - 싱글 협동의 동료 줄 끝에도 "?" 칸: 고를 수 있는 동료 중 무작위 + 잠금 (주 캐릭터와 따로)
    ///  - 잠금 = 다른 캐릭터 얼굴 버튼을 게임의 협동 준비 잠금과 같은 모양(어둡게, 누를 수 없음)으로 + 선택 함수(OnCharacterSelection)를 막음.
    ///  - 뒤로가기는 게임 동작 그대로. 화면을 다시 열면(Show) 잠금이 풀린다.
    ///  - 온라인·싱글 협동에서도 동작. 내 선택에만 적용 (온라인 협동은 게임이 내 선택을 동료에게 보냄, 동료 선택은 건드리지 않음)
    ///  - "?" 칸 = 얼굴 버튼을 복제해 초상을 아주 어둡게 + 가운데 "?" (테두리·크기는 얼굴과 같음). 자동 배치에서 빠져(ignoreLayout) 다른 UI를 밀지 않음
    ///    자리: 마지막 얼굴 오른쪽. 싱글 협동의 '협동 규칙' 패널이 그 자리를 덮으면 마지막 얼굴 위
    ///  - "?" 칸에 마우스를 올리면 "무작위로 고르고 잠근다"는 설명 (화면 안 안내 규칙)
    ///  - 보상: 주 캐릭터를 "?" 로 고른 판은 판이 끝날 때 받는 명성(성장 경험치, GrowthData.Settle)이 ×1.2 (내 몫만).
    ///    고른 판은 시드(seedSource)로 기억 (BepInEx/config/pocketlegend.randomcharacter.runs.txt, 최근 50개). 모드 관리에서 끌 수 있음 (RewardBonus)
    /// </summary>
    [BepInPlugin(Guid, "Random Character", "0.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.randomcharacter";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UX";
        public const string NameKo = "캐릭터 랜덤 선택";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Bonus/RewardBonus";
        public const float BonusRate = 1.2f;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> RewardBonus;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "RewardBonus") return null;
            return korean ? "랜덤 판 보상 ×1.2" : "Random run reward ×1.2";
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            RewardBonus = Config.Bind("Bonus", "RewardBonus", true, "주 캐릭터를 랜덤으로 고른 판은 판이 끝날 때 받는 명성(성장 경험치) ×1.2");
            RandomRuns.Load(System.IO.Path.Combine(Paths.ConfigPath, Guid + ".runs.txt"));
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private void Update()
        {
            try { RandomPick.Sync(); }
            catch (Exception e) { Log.LogError(e); }
        }
    }

    internal static class Patches
    {
        // 화면을 열 때마다 잠금 해제 (게임이 얼굴 버튼 상태를 새로 그림)
        [HarmonyPrefix, HarmonyPatch(typeof(CharacterSelectUI), nameof(CharacterSelectUI.Show))]
        private static void Show_Prefix() { RandomPick.Locked = false; RandomPick.CompanionLocked = false; }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterSelectUI), nameof(CharacterSelectUI.Show))]
        private static void Show_Postfix(CharacterSelectUI __instance)
        {
            try { RandomPick.CreateMain(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        // 잠긴 동안 다른 캐릭터 선택을 막음 (같은 캐릭터 다시 고르기는 게임이 알아서 무시)
        [HarmonyPrefix, HarmonyPatch(typeof(CharacterSelectUI), nameof(CharacterSelectUI.OnCharacterSelection))]
        private static bool OnCharacterSelection_Prefix() => !RandomPick.Locked || RandomPick.Picking;

        // 온라인 협동의 준비 잠금이 풀릴 때 게임이 얼굴 버튼을 다시 켜므로 우리 잠금을 다시 적용
        [HarmonyPostfix, HarmonyPatch(typeof(CharacterSelectUI), nameof(CharacterSelectUI.SetCoopLocked))]
        private static void SetCoopLocked_Postfix(CharacterSelectUI __instance)
        {
            try { if (RandomPick.Locked) RandomPick.ApplyLock(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        // 싱글 협동 동료 줄을 게임이 새로 그릴 때: "?" 칸 만들기·자리 맞추기, 동료 잠금 다시 적용
        [HarmonyPrefix, HarmonyPatch(typeof(CharacterSelectUI), nameof(CharacterSelectUI.GameStart))]
        private static void GameStart_Prefix(CharacterSelectUI __instance)
        {
            try { RandomRuns.OnGameStart(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(PlayData), MethodType.Constructor, new[] { typeof(CharacterType), typeof(string), typeof(int) })]
        private static void PlayData_Ctor(PlayData __instance)
        {
            try { RandomRuns.OnPlayDataCreated(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GrowthData), nameof(GrowthData.Settle))]
        private static void Settle_Postfix()
        {
            try { RandomRuns.AfterSettle(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterSelectUI), "RefreshCompanionSelection")]
        private static void RefreshCompanionSelection_Postfix(CharacterSelectUI __instance)
        {
            try { RandomPick.OnCompanionRefreshed(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    /// <summary>주 캐릭터를 "?" 로 고르고 시작한 판의 시드 목록 + 정산 때 명성 ×1.2</summary>
    internal static class RandomRuns
    {
        private const int Keep = 50;
        private static string file;
        private static readonly List<string> seeds = new List<string>();
        private static bool pending;
        private static CharacterType pendingType;

        public static void Load(string path)
        {
            file = path;
            try { if (System.IO.File.Exists(path)) seeds.AddRange(System.IO.File.ReadAllLines(path).Where(l => l.Trim().Length > 0).Select(l => l.Trim())); }
            catch (Exception e) { Plugin.Log.LogWarning("랜덤 판 목록 읽기 실패: " + e.Message); }
        }

        private static void Add(string seed)
        {
            if (string.IsNullOrEmpty(seed) || seeds.Contains(seed)) return;
            seeds.Add(seed);
            while (seeds.Count > Keep) seeds.RemoveAt(0);
            try { System.IO.File.WriteAllLines(file, seeds); }
            catch (Exception e) { Plugin.Log.LogWarning("랜덤 판 목록 저장 실패: " + e.Message); }
        }

        public static bool IsRandom(string seed) => !string.IsNullOrEmpty(seed) && seeds.Contains(seed);

        /// <summary>시작 버튼을 누른 순간: 주 캐릭터가 "?" 로 잠겨 있으면, 곧 만들어질 판(PlayData)을 기억할 준비</summary>
        public static void OnGameStart(CharacterSelectUI select)
        {
            pending = Plugin.Enabled.Value && RandomPick.Locked && RandomPick.CurrentType(select) is CharacterType t && (pendingType = t) == t;
        }

        public static void OnPlayDataCreated(PlayData play)
        {
            if (!pending || play == null || play.characterType != pendingType) return;
            pending = false;
            Add(play.seedSource);
            Plugin.Log.LogInfo("랜덤 판 기억: " + play.characterType);
        }

        /// <summary>게임 정산이 끝난 뒤: 이 판이 랜덤 판이면 늘어난 명성을 ×1.2 로 (정산 화면은 afterExp - beforeExp 를 보여 줌)</summary>
        public static void AfterSettle()
        {
            var st = GrowthData.LastSettlement;
            if (st == null || !Plugin.Enabled.Value || !Plugin.RewardBonus.Value || !IsRandom(st.seed)) return;
            int gained = st.afterExp - st.beforeExp;
            int bonus = Mathf.RoundToInt(gained * Plugin.BonusRate) - gained;
            if (bonus <= 0) return;
            var exps = AccessTools.Field(typeof(GrowthData), "exps").GetValue(GrowthData.Instance) as Dictionary<CharacterType, int>;
            if (exps == null) return;
            exps[st.character] = GrowthData.Instance.GetExp(st.character) + bonus;
            GrowthData.Save();
            st.total += bonus;
            st.afterExp = GrowthData.Instance.GetExp(st.character);
            seeds.Remove(st.seed);
            try { System.IO.File.WriteAllLines(file, seeds); } catch { }
            Plugin.Log.LogInfo($"랜덤 판 보상: 명성 {gained} → {gained + bonus}");
        }
    }

    internal static class RandomPick
    {
        private const string MainName = "RandomCharacter_Slot";
        private const string CompanionName = "RandomCharacter_CompanionSlot";
        private static readonly Color DarkFace = new Color(0.13f, 0.13f, 0.13f, 1f);   // "?" 칸의 초상 (테두리 모양만 보이게)
        private static readonly Color MarkOn = Color.white;
        private static readonly Color MarkOff = new Color(0.45f, 0.45f, 0.45f, 1f);

        public static bool Locked;            // 주 캐릭터 잠금
        public static bool CompanionLocked;   // 동료 잠금
        public static bool Picking;
        private static CharacterSelectUI ui;
        private static ButtonImageUI mainSlot;
        private static TextUI mainMark;
        private static ButtonUI companionSlot;
        private static TextUI companionMark;
        private static readonly System.Random random = new System.Random();

        public static CharacterType? CurrentType(CharacterSelectUI select) => Current(select)?.characterType;

        private static readonly AccessTools.FieldRef<CharacterSelectUI, CharacterSelectUI.CharacterGroup> Current =
            AccessTools.FieldRefAccess<CharacterSelectUI, CharacterSelectUI.CharacterGroup>("current");
        private static readonly AccessTools.FieldRef<CharacterSelectUI, bool> CoopLocked =
            AccessTools.FieldRefAccess<CharacterSelectUI, bool>("coopLocked");
        private static readonly AccessTools.FieldRef<CharacterSelectUI, bool> IsSingleCoop =
            AccessTools.FieldRefAccess<CharacterSelectUI, bool>("isSingleCoop");
        private static readonly AccessTools.FieldRef<CharacterSelectUI, CharacterType> Companion =
            AccessTools.FieldRefAccess<CharacterSelectUI, CharacterType>("companion");
        private static readonly AccessTools.FieldRef<CharacterSelectUI, RectTransform> CompanionPanel =
            AccessTools.FieldRefAccess<CharacterSelectUI, RectTransform>("companionPanel");
        private static readonly AccessTools.FieldRef<CharacterSelectUI, CoopUI.CharacterSlot[]> CompanionSlots =
            AccessTools.FieldRefAccess<CharacterSelectUI, CoopUI.CharacterSlot[]>("companionSlots");
        private static readonly System.Reflection.MethodInfo RefreshCompanion = AccessTools.Method(typeof(CharacterSelectUI), "RefreshCompanionSelection");
        // 게임의 글자 만들기(CoopUI.NewText, internal): 게임 글꼴 그대로
        private static readonly System.Reflection.MethodInfo NewTextMethod = AccessTools.Method(typeof(CoopUI), "NewText");

        // ───────── 주 캐릭터 "?" 칸 ─────────

        public static void CreateMain(CharacterSelectUI select)
        {
            ui = select;
            var faces = VisibleFaces(select);
            if (faces.Count == 0) return;
            var source = faces[0].selectButton;
            var parent = source.transform.parent;
            var existing = parent.Find(MainName);
            if (existing != null) { mainSlot = existing.GetComponent<ButtonImageUI>(); PlaceMain(select); return; }

            var go = UnityEngine.Object.Instantiate(source.gameObject, parent, false);
            go.name = MainName;
            foreach (var m in go.GetComponents<MenualSelectionUI>()) UnityEngine.Object.DestroyImmediate(m);   // 게임패드 이동 목록에는 넣지 않음
            foreach (Transform child in go.transform) child.gameObject.SetActive(false);   // 복제된 선택 테두리·글자 등은 끔 ("?" 만 새로 붙임)
            mainSlot = go.GetComponent<ButtonImageUI>();
            mainSlot.OnClick = PickMain;
            mainSlot.OnEnter = null;
            mainSlot.OnExit = null;
            mainSlot.OnSetState = null;
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            var size = ((RectTransform)source.transform).rect.size;
            mainMark = Mark(go.transform, size, size.y * 0.55f);
            Tooltip(go, () => Ko ? "랜덤 캐릭터" : "Random character",
                () => (Ko ? "해금된 캐릭터 중 하나를 무작위로 고르고 잠급니다.\n잠그면 이 화면에서는 다른 캐릭터로 바꿀 수 없습니다."
                          : "Picks a random unlocked character and locks it.\nYou can't change the character on this screen afterwards.")
                      + (Plugin.RewardBonus.Value ? (Ko ? "\n이 판은 끝날 때 보상 ×1.2" : "\nThis run's end reward ×1.2") : ""));
            PlaceMain(select);
            Plugin.Log.LogInfo("'?' 칸 추가 (캐릭터)");
        }

        private static List<CharacterSelectUI.CharacterGroup> VisibleFaces(CharacterSelectUI select) =>
            select.characters.Where(c => c?.selectButton != null && c.selectButton.gameObject.activeSelf).ToList();

        /// <summary>
        /// 마지막 얼굴 오른쪽(얼굴 간격만큼) → 막히면 마지막 얼굴 바로 위. 둘 다 다른 패널과 겹치면 false (그동안 칸을 숨김:
        /// 패널 뒤에 깔린 채로 클릭이 통과되지 않게). 피할 패널: 싱글 협동 규칙, 온라인 협동 '동료'(CoopRoomView), 동료 선택, 시작 옵션
        /// </summary>
        private static bool PlaceMain(CharacterSelectUI select)
        {
            if (mainSlot == null) return false;
            var faces = VisibleFaces(select).Select(c => (RectTransform)c.selectButton.transform).OrderBy(r => r.anchoredPosition.x).ToList();
            if (faces.Count == 0) return false;
            var last = faces[faces.Count - 1];
            float step = faces.Count >= 2 ? faces[1].anchoredPosition.x - faces[0].anchoredPosition.x : last.rect.width * 1.5f;
            var rt = (RectTransform)mainSlot.transform;
            rt.anchorMin = last.anchorMin; rt.anchorMax = last.anchorMax; rt.pivot = last.pivot;
            rt.sizeDelta = last.sizeDelta; rt.localScale = last.localScale;
            var panels = Obstacles(select);
            foreach (var pos in new[] { last.anchoredPosition + new Vector2(step, 0f), last.anchoredPosition + new Vector2(0f, last.rect.height + 24f) })
            {
                if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
                if (!panels.Any(p => Overlaps(rt, p))) return true;
            }
            return false;
        }

        private static readonly Type RoomViewType = AccessTools.TypeByName("CoopRoomView");

        private static List<RectTransform> Obstacles(CharacterSelectUI select)
        {
            var list = new List<RectTransform>();
            void Add(Transform t) { if (t is RectTransform r && r.gameObject.activeInHierarchy && !list.Contains(r)) list.Add(r); }
            Add(select.transform.Find("SingleCoopRules"));
            if (RoomViewType != null) foreach (var c in select.GetComponentsInChildren(RoomViewType, false)) Add(c.transform);
            Add(CompanionPanel(select));
            if (select.startOptionUI != null) Add(select.startOptionUI.transform);
            return list;
        }

        private static bool Overlaps(RectTransform a, RectTransform b)
        {
            var ca = new Vector3[4]; var cb = new Vector3[4];
            a.GetWorldCorners(ca); b.GetWorldCorners(cb);
            return ca[0].x < cb[2].x && cb[0].x < ca[2].x && ca[0].y < cb[2].y && cb[0].y < ca[2].y;
        }

        private static List<CharacterSelectUI.CharacterGroup> MainCandidates(CharacterSelectUI select) =>
            VisibleFaces(select).Where(c => (!c.isPossibleUnlock || GameData.Instance.GetUnlock(c.characterType)) && c.isPossibleStart).ToList();

        private static void PickMain()
        {
            try
            {
                if (ui == null || mainSlot == null || mainSlot.IsDisable || Locked || CoopLocked(ui) || !Plugin.Enabled.Value) return;
                var list = MainCandidates(ui);
                if (list.Count == 0) return;
                var chosen = list[random.Next(list.Count)];
                Picking = true;
                try { ui.OnCharacterSelection(chosen); }
                finally { Picking = false; }
                if (Current(ui) != chosen) return;   // 게임이 선택을 받지 않았으면 잠그지 않음
                Locked = true;
                ApplyLock(ui);
                Plugin.Log.LogInfo("랜덤 선택: " + chosen.characterType);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        /// <summary>고른 캐릭터 말고는 얼굴 버튼을 어둡게, 누를 수 없게 (게임의 협동 준비 잠금과 같은 모양)</summary>
        public static void ApplyLock(CharacterSelectUI select)
        {
            var current = Current(select);
            foreach (var c in select.characters)
            {
                if (c?.selectButton == null || c == current) continue;
                c.selectButton.SetDisable(true);
                if (c.selectButton is ButtonImageUI img && img.ImageUI != null) img.ImageUI.color = select.lockedFaceColor;
            }
            SetSlot(mainSlot, mainMark, false);
        }

        // ───────── 동료 "?" 칸 (싱글 협동) ─────────

        public static void OnCompanionRefreshed(CharacterSelectUI select)
        {
            ui = select;
            var panel = CompanionPanel(select);
            var slots = CompanionSlots(select);
            if (panel == null || slots == null || slots.Length == 0) return;
            if (companionSlot == null || companionSlot.transform.parent != panel)
            {
                var existing = panel.Find(CompanionName);
                if (existing != null) companionSlot = existing.GetComponent<ButtonUI>();
                else CreateCompanion(panel, slots[0]);
            }
            // 게임이 동료를 비웠으면(주 캐릭터와 같아짐 등) 동료 잠금도 풂
            if (CompanionLocked && Companion(select) == CharacterType.None) CompanionLocked = false;
            if (CompanionLocked) ApplyCompanionLock(select);
            PlaceCompanion(select);
        }

        private static void CreateCompanion(RectTransform panel, CoopUI.CharacterSlot sample)
        {
            var go = UnityEngine.Object.Instantiate(sample.button.gameObject, panel, false);
            go.name = CompanionName;
            go.SetActive(true);
            companionSlot = go.GetComponent<ButtonUI>();
            companionSlot.OnClick = PickCompanion;
            var frame = go.transform.Find("Selection");
            if (frame != null) frame.GetComponent<Image>().enabled = false;
            var face = go.transform.Find("Face")?.GetComponent<Image>();
            if (face != null)
            {
                CoopUI.SetFace(face, sample.type, DarkFace);
                if (face.sprite == null) { face.enabled = true; face.color = DarkFace; }
            }
            var size = ((RectTransform)go.transform).rect.size;
            companionMark = Mark(go.transform, size, size.y * 0.55f);
            Tooltip(go, () => Ko ? "랜덤 동료" : "Random companion",
                () => Ko ? "고를 수 있는 동료 중 하나를 무작위로 고르고 잠급니다.\n잠그면 이 화면에서는 다른 동료로 바꿀 수 없습니다."
                         : "Picks a random available companion and locks it.\nYou can't change the companion on this screen afterwards.");
            Plugin.Log.LogInfo("'?' 칸 추가 (동료)");
        }

        /// <summary>보이는 동료 칸들 오른쪽, 게임과 같은 간격(108)</summary>
        private static void PlaceCompanion(CharacterSelectUI select)
        {
            if (companionSlot == null) return;
            var shown = CompanionSlots(select).Where(s => s.button != null && s.button.gameObject.activeSelf)
                                              .Select(s => (RectTransform)s.button.transform).OrderBy(r => r.anchoredPosition.x).ToList();
            if (shown.Count == 0) return;
            var last = shown[shown.Count - 1];
            float step = shown.Count >= 2 ? shown[1].anchoredPosition.x - shown[0].anchoredPosition.x : 108f;
            var rt = (RectTransform)companionSlot.transform;
            var pos = last.anchoredPosition + new Vector2(step, 0f);
            if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
        }

        private static List<CharacterType> CompanionCandidates(CharacterSelectUI select)
        {
            var current = Current(select);
            if (current == null || CompanionSlots(select) == null) return new List<CharacterType>();
            return CompanionSlots(select).Where(s => s.button != null && s.button.gameObject.activeSelf && SingleCoop.CanSelect(current.characterType, s.type))
                                         .Select(s => s.type).ToList();
        }

        private static void PickCompanion()
        {
            try
            {
                if (ui == null || companionSlot == null || companionSlot.IsDisable || CompanionLocked || !Plugin.Enabled.Value) return;
                var list = CompanionCandidates(ui);
                if (list.Count == 0) return;
                var chosen = list[random.Next(list.Count)];
                Companion(ui) = chosen;
                CompanionLocked = true;
                RefreshCompanion.Invoke(ui, null);   // 게임이 선택 테두리·미리보기·시작 버튼을 갱신 (postfix 에서 잠금 적용)
                Plugin.Log.LogInfo("랜덤 동료: " + chosen);
            }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        /// <summary>고른 동료 말고는 어둡게, 모든 동료 칸을 누를 수 없게 (고른 칸을 다시 눌러 해제하는 것도 막음)</summary>
        private static void ApplyCompanionLock(CharacterSelectUI select)
        {
            var chosen = Companion(select);
            foreach (var s in CompanionSlots(select))
            {
                if (s?.button == null) continue;
                s.button.SetDisable(true);
                if (s.type != chosen && s.face != null) s.face.color = select.lockedFaceColor;
            }
            SetSlot(companionSlot, companionMark, false);
        }

        // ───────── 공통 ─────────

        /// <summary>매 프레임: 모드가 켜져 있을 때만 보이고, 잠겼거나 고를 후보가 2개 미만이면 누를 수 없음</summary>
        public static void Sync()
        {
            if (ui == null) return;
            bool on = Plugin.Enabled.Value && ui.gameObject.activeInHierarchy;
            if (mainSlot != null)
            {
                bool free = on && PlaceMain(ui);
                if (mainSlot.gameObject.activeSelf != free) mainSlot.gameObject.SetActive(free);
                if (free) SetSlot(mainSlot, mainMark, !(Locked || CoopLocked(ui) || MainCandidates(ui).Count < 2));
            }
            if (companionSlot != null)
            {
                var panel = CompanionPanel(ui);
                bool show = on && IsSingleCoop(ui) && panel != null && panel.gameObject.activeSelf;
                if (companionSlot.gameObject.activeSelf != show) companionSlot.gameObject.SetActive(show);
                if (show) SetSlot(companionSlot, companionMark, !(CompanionLocked || CompanionCandidates(ui).Count < 2));
            }
        }

        private static void SetSlot(ButtonUI slot, TextUI mark, bool usable)
        {
            if (slot == null) return;
            if (slot.IsDisable == usable) slot.SetDisable(!usable);
            var face = slot is ButtonImageUI img ? img.ImageUI : slot.transform.Find("Face")?.GetComponent<Image>();
            if (face != null && face.color != DarkFace) face.color = DarkFace;
            if (mark != null && mark.color != (usable ? MarkOn : MarkOff)) mark.color = usable ? MarkOn : MarkOff;
        }

        /// <summary>칸 가운데 큰 "?" (게임 글꼴)</summary>
        private static TextUI Mark(Transform parent, Vector2 size, float fontSize)
        {
            var text = (TextUI)NewTextMethod.Invoke(null, new object[] { "Mark", parent, "?", fontSize, Vector2.zero, size, MarkOn, TMPro.TextAlignmentOptions.Center });
            text.gameObject.layer = parent.gameObject.layer;
            text.fontStyle = TMPro.FontStyles.Bold;
            return text;
        }

        private static void Tooltip(GameObject go, Func<string> name, Func<string> desc)
        {
            var link = go.GetComponent<FuncLinkUI>() ?? go.AddComponent<FuncLinkUI>();
            link.GuideLinkParam = new GuideLinkParam { getName = name, getDesc = desc, direction = Vector2.up };
        }

        private static bool Ko
        {
            get
            {
                try { return Option.Instance?.languageKey == "KOR"; }
                catch { return Application.systemLanguage == SystemLanguage.Korean; }
            }
        }
    }
}
