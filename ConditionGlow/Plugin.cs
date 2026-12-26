using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PocketLegend.ConditionGlow
{
    /// <summary>
    /// "~이면" 조건이 붙은 카드가 지금 조건을 만족하면 노란 테두리를 띄운다. (만족하지 않으면 아무것도 안 함)
    ///  - 전투 중 손패 카드 (HandCardUI) + 인벤토리에 놓인 아이템 (ItemUI)
    ///  - "나의 인벤토리" 배치 화면의 아이템 (ItemUI)
    ///
    /// 게임에는 조건을 판정하는 공통 함수가 없어서, 아이템 종류(InvenBehavior 클래스 이름)마다 판정을 연결한다 (Conditions 참고).
    /// 판정은 게임 코드와 같은 식을 쓰고, 게임의 private 함수(GetRequiredEmpty 등)가 있으면 리플렉션으로 그대로 불러
    /// 강화로 바뀐 기준값까지 같게 맞춘다.
    ///
    /// 테두리 모양:
    ///  - 인벤토리 아이템: 게임이 "영향받는 아이템"에 쓰는 강조 테두리(ItemUI.highlightParent, 아이템 모양 그대로)를 복제해 노랗게
    ///  - 손패 카드: 카드 강조 빛(HandCardUI.glowUI)을 복제해 노랗게
    ///
    /// 0.1.0 (1단계): 놓인 상태 기준. 옮기거나 카드를 내서 조건이 바뀌면 바로 켜지고 꺼진다.
    /// 0.2.0 (2단계): 끌어서 옮기는 동안 마우스 위치에 놓았다고 치고 판정 (Preview / Board).
    ///                끌고 있는 아이템과, 그 때문에 조건이 바뀌는 다른 아이템의 테두리가 미리 바뀐다.
    /// </summary>
    [BepInPlugin(Guid, "Condition Glow", "0.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.conditionglow";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "조건 카드 테두리";
        public const bool SingleOnly = false;
        public const string MenuOptions = "Guide/ShowGuide";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowGuide;

        /// <summary>모드 관리의 세부 옵션 줄에 보일 문구 (value 가 null 이면 항목 이름)</summary>
        public static string MenuText(string key, string value, bool korean)
        {
            if (value != null || key != "ShowGuide") return null;
            return korean ? "'조건 충족' 안내" : "'Condition met' hint";
        }

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            ShowGuide = Config.Bind("Guide", "ShowGuide", true, "노란 테두리 카드에 마우스를 올리면 위에 '조건 충족' 작은 표시");
            Conditions.CheckNames();
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private float timer;

        // 0.1초마다 화면의 아이템/손패 테두리를 갱신 (조건은 버프·배치·적 상태 등 여러 곳에서 바뀌므로 이벤트 대신 주기적으로 확인)
        private void Update()
        {
            try { HoverHint.Update(); }
            catch (Exception e) { Log.LogError(e); }
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.1f;
            try { Glows.Refresh(); }
            catch (Exception e) { Log.LogError(e); timer = 5f; }
        }
    }

    internal static class Patches
    {
        // 화면에 만들어지는 아이템/손패 UI 를 기억 (매번 씬 전체를 뒤지지 않도록)
        [HarmonyPostfix, HarmonyPatch(typeof(ItemUI), nameof(ItemUI.Setup))]
        private static void ItemUI_Setup(ItemUI __instance) => Glows.Track(__instance);

        [HarmonyPostfix, HarmonyPatch(typeof(HandCardUI), nameof(HandCardUI.Apply))]
        private static void HandCardUI_Apply(HandCardUI __instance) => Glows.Track(__instance);
    }


    /// <summary>테두리 표시/숨김</summary>
    internal static class Glows
    {
        private const string ItemGlowName = "ConditionGlow_Item";
        private const string CardGlowName = "ConditionGlow_Card";
        internal static readonly Color Yellow = new Color(1f, 0.86f, 0.25f, 1f);

        private static readonly HashSet<ItemUI> items = new HashSet<ItemUI>();
        private static readonly HashSet<HandCardUI> cards = new HashSet<HandCardUI>();
        // 테두리를 만들 때의 아이템 모양 (모양이 바뀌면 다시 만듦)
        private static readonly Dictionary<ItemUI, string> shapes = new Dictionary<ItemUI, string>();
        private static bool scanned;

        public static void Track(ItemUI ui) { if (ui != null) items.Add(ui); }
        public static void Track(HandCardUI ui) { if (ui != null) cards.Add(ui); }

        public static void Refresh()
        {
            if (!scanned)
            {
                // 플러그인보다 먼저 만들어진 UI 도 한 번은 찾아 둠
                scanned = true;
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<ItemUI>()) Track(ui);
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<HandCardUI>()) Track(ui);
            }
            bool on = Plugin.Enabled.Value;

            // 2단계: 끌고 있는 아이템이 있으면 "마우스 위치에 놓았다고 친" 판 위에서 판정
            var dragged = PickUI.Current;
            var preview = on ? Preview.Create(dragged) : null;

            items.RemoveWhere(ui => ui == null);
            foreach (var key in shapes.Keys.Where(k => k == null).ToList()) shapes.Remove(key);
            foreach (var ui in items)
            {
                bool glow = false;
                if (on && ui.isActiveAndEnabled)
                {
                    if (dragged != null && ui == dragged)
                        glow = preview != null ? preview.IsMet(preview.Ghost) : Conditions.IsMet(ui.ItemParam, null, null);
                    else if (IsPlacedItem(ui))
                    {
                        var data = ui.ItemParam.ItemData;
                        // 옮기는 중인 아이템의 원래 자리 그림은 표시하지 않음 (끌고 있는 쪽에 표시)
                        if (preview != null && data == preview.Moving) glow = false;
                        else glow = preview != null ? preview.IsMet(preview.Board.PieceOf(data)) : Conditions.IsMet(ui.ItemParam, null, null);
                    }
                }
                SetItemGlow(ui, glow);
            }

            cards.RemoveWhere(ui => ui == null);
            foreach (var ui in cards)
            {
                var card = ui.Parameter?.CardData;
                bool glow = on && ui.isActiveAndEnabled && card != null && IsInHand(card) && Conditions.IsMet(card.ItemParam, null, null);
                SetCardGlow(ui, glow);
            }
        }

        /// <summary>인벤토리에 놓인 아이템만 (끌고 있는 미리보기, 아직 갖지 않은 카드 제외)</summary>
        private static bool IsPlacedItem(ItemUI ui)
        {
            var param = ui.ItemParam;
            if (param?.ItemData == null || param.ItemData.Inventory == null) return false;
            // (전투 인벤토리의 아이템은 모두 PickUI 를 가짐 → 끌고 있는 것은 위에서 따로 처리하므로 여기서 거르지 않음)
            return true;
        }

        private static bool IsInHand(CardData card)
        {
            var party = PlayData.Instance.Value?.partyData?.Value;
            return party != null && party.IsBattle && party.hand.Contains(card);
        }

        private static void SetItemGlow(ItemUI ui, bool glow)
        {
            var source = ui.highlightParent;
            if (source == null) return;
            var existing = source.parent.Find(ItemGlowName);
            if (!glow)
            {
                if (existing != null && existing.gameObject.activeSelf) existing.gameObject.SetActive(false);
                return;
            }
            // 아이템 모양(회전 전 칸 목록)이 바뀌었으면 다시 복제
            string shape = string.Join(";", ui.ItemParam.Positions(RotationType.Up).Select(p => p.x + "," + p.y).OrderBy(s => s));
            if (existing != null && (!shapes.TryGetValue(ui, out var old) || old != shape))
            {
                UnityEngine.Object.Destroy(existing.gameObject);
                existing = null;
            }
            if (existing == null)
            {
                existing = CloneHighlight(source);
                shapes[ui] = shape;
            }
            if (!existing.gameObject.activeSelf) existing.gameObject.SetActive(true);
        }

        /// <summary>게임의 강조 테두리(칸마다 FrameUI)를 복제. 움직이는 꼬리 효과 같은 다른 자식은 지우고 노랗게 칠함</summary>
        private static Transform CloneHighlight(Transform source)
        {
            var copy = UnityEngine.Object.Instantiate(source.gameObject, source.parent, false);
            copy.name = ItemGlowName;
            for (int i = copy.transform.childCount - 1; i >= 0; i--)
            {
                var child = copy.transform.GetChild(i);
                if (child.GetComponent<FrameUI>() == null || !source.GetChild(i).gameObject.activeSelf)
                    UnityEngine.Object.Destroy(child.gameObject);
            }
            foreach (var g in copy.GetComponentsInChildren<Graphic>(true))
            {
                g.color = Yellow;
                g.raycastTarget = false;
            }
            copy.transform.SetSiblingIndex(source.GetSiblingIndex()); // 원래 강조 테두리 바로 아래 (게임 강조가 뜨면 그쪽이 위)
            return copy.transform;
        }

        private static void SetCardGlow(HandCardUI ui, bool glow)
        {
            var source = ui.glowUI;
            if (source == null) return;
            var existing = source.transform.parent.Find(CardGlowName);
            if (!glow)
            {
                if (existing != null && existing.gameObject.activeSelf) existing.gameObject.SetActive(false);
                return;
            }
            if (existing == null)
            {
                var copy = UnityEngine.Object.Instantiate(source, source.transform.parent, false);
                copy.name = CardGlowName;
                foreach (var g in copy.GetComponentsInChildren<Graphic>(true))
                {
                    g.color = Yellow;
                    g.raycastTarget = false;
                }
                copy.transform.SetSiblingIndex(source.transform.GetSiblingIndex());
                existing = copy.transform;
            }
            if (!existing.gameObject.activeSelf) existing.gameObject.SetActive(true);
        }
    }

    /// <summary>판 위의 아이템 하나 (실제로 놓인 아이템, 또는 끌고 있는 아이템을 마우스 위치에 놓았다고 친 "유령")</summary>
    /// <summary>
    /// 노란 테두리가 켜진 아이템·손패에 마우스를 올리면 그 위에 "조건 충족" 작은 표시.
    /// 맨 위 전용 캔버스에 그리고 마우스를 올린 동안만 보이므로 게임 UI 를 밀지 않음 (2색: 어두운 바탕 + 노란 글자)
    /// </summary>
    internal static class HoverHint
    {
        private static Canvas canvas;
        private static RectTransform box;
        private static TextMeshProUGUI text;
        private static readonly List<RaycastResult> hits = new List<RaycastResult>();
        private static PointerEventData pointer;
        private static EventSystem lastEs;
        private static readonly Vector3[] corners = new Vector3[4];

        internal static Transform DebugTarget;   // 스크린샷 확인용 (마우스 없이 띄움)

        public static void Update()
        {
            var target = DebugTarget ?? (Plugin.Enabled.Value && Plugin.ShowGuide.Value ? GlowingUnderMouse() : null);
            if (target == null) { if (box != null && box.gameObject.activeSelf) box.gameObject.SetActive(false); return; }
            if (box == null && !Build()) return;
            Place(target);
        }

        /// <summary>마우스 아래에서 노란 테두리가 켜진 것 (없으면 null)</summary>
        private static Transform GlowingUnderMouse()
        {
            var es = EventSystem.current;
            if (es == null || PickUI.Current != null) return null;
            if (pointer == null || lastEs != es) { pointer = new PointerEventData(es); lastEs = es; }
            pointer.position = Input.mousePosition;
            hits.Clear();
            es.RaycastAll(pointer, hits);
            foreach (var hit in hits)
            {
                if (hit.gameObject == null) continue;
                var item = hit.gameObject.GetComponentInParent<ItemUI>();
                if (item != null && item.highlightParent != null)
                {
                    var glow = item.highlightParent.parent.Find("ConditionGlow_Item");
                    return glow != null && glow.gameObject.activeInHierarchy ? glow : null;
                }
                var card = hit.gameObject.GetComponentInParent<HandCardUI>();
                if (card != null && card.glowUI != null)
                {
                    var glow = card.glowUI.transform.parent.Find("ConditionGlow_Card");
                    return glow != null && glow.gameObject.activeInHierarchy ? (Transform)card.cardUI.transform : null;
                }
                return null;   // 맨 위에 있는 것만 봄
            }
            return null;
        }

        private static bool Build()
        {
            var font = UnityEngine.Object.FindObjectsOfType<TMP_Text>().FirstOrDefault(t => t.font != null);
            if (font == null) return false;
            var cgo = new GameObject("ConditionGlow_HintCanvas", typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(cgo);
            canvas = cgo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var go = new GameObject("Hint", typeof(RectTransform), typeof(Image));
            box = (RectTransform)go.transform;
            box.SetParent(cgo.transform, false);
            box.anchorMin = box.anchorMax = Vector2.zero;
            box.pivot = new Vector2(0.5f, 0f);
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
            text.color = Glows.Yellow;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            return true;
        }

        private static void Place(Transform target)
        {
            // 대상(테두리 칸들 또는 카드)의 화면상 위쪽 가운데
            var cam = target.GetComponentInParent<Canvas>()?.rootCanvas;
            Camera c = cam == null || cam.renderMode == RenderMode.ScreenSpaceOverlay ? null : cam.worldCamera;
            float minX = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, minY = float.MaxValue;
            foreach (var rt in target.GetComponentsInChildren<RectTransform>())
            {
                if (target.name == "ConditionGlow_Item" && rt == target) continue;
                rt.GetWorldCorners(corners);
                foreach (var w in corners)
                {
                    var sp = RectTransformUtility.WorldToScreenPoint(c, w);
                    minX = Mathf.Min(minX, sp.x); maxX = Mathf.Max(maxX, sp.x);
                    minY = Mathf.Min(minY, sp.y); maxY = Mathf.Max(maxY, sp.y);
                }
                if (target.name != "ConditionGlow_Item") break;   // 카드는 카드 자신의 사각형만
            }
            if (minX == float.MaxValue) return;
            text.text = Ko ? "조건 충족" : "Condition met";
            float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            var size = new Vector2(text.preferredWidth + 16f, 30f);
            box.sizeDelta = size;
            var pos = new Vector2((minX + maxX) * 0.5f, maxY + 4f) / scale;
            float sw = Screen.width / scale, sh = Screen.height / scale;
            if (pos.y + size.y > sh) pos.y = minY / scale - 4f - size.y;   // 위가 화면 밖이면 아래에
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

    internal class Piece
    {
        public ItemParam Param;
        public ItemData Data;           // 유령이면 원래 아이템(옮기는 중) 또는 null(손패에서 끌어온 카드)
        public Vector2Int Position;
        public RotationType Rotation;
        public HashSet<Vector2Int> Cells;
        public bool IsGhost;
        public bool IsEmptyType;        // "환상" = 빈 칸 취급
    }

    /// <summary>
    /// 인벤토리 판. 실제 배치 그대로이거나, 끌고 있는 아이템 하나를 옮겨 놓은 가상의 배치.
    /// 게임의 ItemData.NearPositionList / Inventory.Get / LuchSystem.GazeTarget 같은 계산을 이 판 기준으로 다시 한다.
    /// (실제 인벤토리를 잠깐 바꿔 보는 방식은 손패 수 귀속 등의 효과가 실제로 발동할 수 있어 쓰지 않음)
    /// </summary>
    internal class Board
    {
        public readonly Inventory Inventory;
        public readonly ItemData Moving;  // 원래 자리에서 빠지는 아이템 (없으면 null)
        public readonly Piece Ghost;      // 새 자리에 놓였다고 치는 아이템 (없으면 null)
        private readonly Dictionary<ItemData, Piece> pieces = new Dictionary<ItemData, Piece>();

        public Board(Inventory inventory, ItemData moving = null, Piece ghost = null)
        {
            Inventory = inventory; Moving = moving; Ghost = ghost;
        }

        public Piece PieceOf(ItemData data)
        {
            if (data == null) return null;
            if (!pieces.TryGetValue(data, out var piece))
            {
                piece = new Piece
                {
                    Param = data.ItemParam, Data = data, Position = data.Position, Rotation = data.Rotation,
                    Cells = data.AllPositions, IsEmptyType = data.attributes.Contains(AttributeType.EmptyType)
                };
                pieces[data] = piece;
            }
            return piece;
        }

        public Piece At(Vector2Int pos)
        {
            if (Ghost != null && Ghost.Cells.Contains(pos)) return Ghost;
            var data = Inventory.Get(pos);
            if (data == null || data == Moving) return null;
            return PieceOf(data);
        }

        public IEnumerable<Piece> All()
        {
            foreach (var data in Inventory.list)
                if (data != null && data != Moving) yield return PieceOf(data);
            if (Ghost != null) yield return Ghost;
        }

        public bool IsEmpty(Vector2Int pos)
        {
            var piece = At(pos);
            return piece == null || piece.IsEmptyType;
        }

        /// <summary>인접한 칸 (ItemData.GetPositionList(TargetNear) 와 같은 식)</summary>
        public HashSet<Vector2Int> Near(Piece piece)
        {
            var result = new HashSet<Vector2Int>();
            foreach (var cell in piece.Cells)
                foreach (var dir in ItemBehavior.TargetNear)
                {
                    var n = cell + new Vector2Int(dir.x, -dir.y);
                    if (Inventory.IsExist(n) && !piece.Cells.Contains(n)) result.Add(n);
                }
            return result;
        }

        public int NearEmpty(Piece piece) => Near(piece).Count(IsEmpty);

        public int EmptyCount() => Inventory.element.Count(IsEmpty);

        // ── 루치: 바라보기 (LuchSystem 과 같은 식) ──
        private static bool HasGaze(Piece piece) => piece.Param.ItemBehavior is LuchBehavior luch && luch.HasGaze;

        private static Vector2Int GazeCell(Piece piece)
        {
            var dir = LuchSystem.Direction(piece.Rotation);
            var pos = piece.Position;
            for (int i = 0; i < 16; i++)
            {
                pos += dir;
                if (!piece.Cells.Contains(pos)) return pos;
            }
            return pos;
        }

        public Piece GazeTarget(Piece piece)
        {
            if (piece == null || !HasGaze(piece)) return null;
            var target = At(GazeCell(piece));
            return target == piece ? null : target;
        }

        public bool IsWatchingOut(Piece piece) => piece != null && HasGaze(piece) && !Inventory.IsExist(GazeCell(piece));

        public int FocusCount(Piece target)
        {
            if (target == null) return 0;
            int count = All().Where(p => p != target && GazeTarget(p) == target).Sum(GazeWeight);
            var party = PlayData.Instance.Value?.partyData?.Value;
            if (party != null && target.Data != null && !target.IsGhost) count += party.LuchFocusBonus.TryGetValue(target.Data, out var bonus) ? bonus : 0;
            return count;
        }

        private static int GazeWeight(Piece watcher)
        {
            if (!(watcher.Param.ItemBehavior is LuchBehavior luch)) return 1;
            if (watcher.Data != null && !watcher.IsGhost) return luch.GazeWeightOf(watcher.Data);
            // 손패에서 끌어온 유령은 ItemData 가 없음: 주시 2배 아이템(Binding_LuchWatchCandle)만 같은 식으로 계산
            return luch.Key == "Binding_LuchWatchCandle" ? 2 + LuchBehavior.EffectCount(watcher.Param) : 1;
        }
    }

    /// <summary>끌고 있는 아이템을 마우스 위치에 놓았다고 친 판</summary>
    internal class Preview
    {
        public Board Board;
        public Piece Ghost;
        public ItemData Moving;

        private static readonly Dictionary<Inventory, InventoryUI> uiCache = new Dictionary<Inventory, InventoryUI>();

        public static Preview Create(ItemUI dragged)
        {
            if (dragged == null) return null;
            var pick = dragged.GetComponent<PickUI>();
            var param = dragged.ItemParam;
            if (pick == null || param == null) return null;
            // 스킬은 판에 놓이지 않고 대상 위에 쓰는 카드라 배치 미리보기 없음
            if (param.ItemBehavior is SkillBehavior) return null;

            var moving = param.ItemData;
            var inventory = moving?.Inventory ?? PlayData.Instance.Value?.partyData?.Value?.inventory;
            if (inventory == null) return null;
            var inventoryUI = FindUI(inventory);
            if (inventoryUI == null) return null;

            var pos = pick.GetPosition(out var result, inventoryUI);
            if (result != PickResult.Success) return null; // 놓을 수 없는 자리면 미리보기 없음
            var rotation = pick.CurrentRotation;
            var ghost = new Piece
            {
                Param = param, Data = moving, Position = pos, Rotation = rotation, IsGhost = true,
                Cells = param.Positions(rotation).Select(p => pos + p).ToHashSet(),
                IsEmptyType = param.Attributes.Contains(AttributeType.EmptyType)
            };
            return new Preview { Board = new Board(inventory, moving, ghost), Ghost = ghost, Moving = moving };
        }

        private static InventoryUI FindUI(Inventory inventory)
        {
            if (uiCache.TryGetValue(inventory, out var cached) && cached != null && cached.isActiveAndEnabled) return cached;
            var ui = UnityEngine.Object.FindObjectsOfType<InventoryUI>().FirstOrDefault(x => x.Inventory == inventory);
            uiCache[inventory] = ui;
            return ui;
        }

        public bool IsMet(Piece piece) => piece != null && Conditions.IsMet(piece.Param, Board, piece);
    }

    /// <summary>
    /// 아이템 종류별 "지금 조건을 만족하는가". 게임 코드의 같은 판정을 옮긴 것 (주석은 카드 설명).
    /// 배치에 따른 조건은 Board(판)와 Piece(그 판 위의 이 아이템)로 판정하고, 둘 다 없으면 실제 배치를 씀.
    /// 손패 카드는 아직 놓이지 않아 배치 조건은 항상 불만족 — 게임도 놓기 전에는 보너스를 계산하지 않음.
    /// </summary>
    internal static class Conditions
    {
        private delegate bool Check(ItemParam p, Board b, Piece me);

        private static readonly Dictionary<string, Check> Table = new Dictionary<string, Check>
        {
            // ── 빈 칸 / 배치 ──
            { "Weapon_ValueByAllNearEmpty", (p, b, me) => me != null && b.Near(me).All(b.IsEmpty) },                   // 인접한 칸이 모두 빈 칸이면 (여의보주)
            { "Weapon_AllAttackByNearEmpty", (p, b, me) => me != null && b.NearEmpty(me) >= Call<int>(p, "GetRequiredEmpty") }, // 인접한 빈 칸이 N개 이상이면
            { "Weapon_HighValueByNearEmpty", (p, b, me) => me != null && b.NearEmpty(me) >= 1 },                      // 빈 칸이 인접해 있으면
            { "Armor_ValueByNearEmpty", (p, b, me) => me != null && b.NearEmpty(me) >= 1 },                           // 빈 칸이 인접해 있으면
            { "Binding_DefenseByEmpty", (p, b, me) => me != null && b.EmptyCount() >= Call<int>(p, "GetRequiredEmpty") },   // 빈 칸이 N칸 이상이면
            { "Binding_DefenseByUseItem", (p, b, me) => me != null && b.EmptyCount() >= Call<int>(p, "GetRequiredEmpty") }, // 빈 칸이 N칸 이상이면
            // ── 내 상태 ──
            { "Weapon_ValueByWeak", (p, b, me) => p.GetUseLimit(false) is int left && left <= 1 },                  // 내구도가 1 이하인 경우
            { "Weapon_ValueBySunThreshold", (p, b, me) => Battle() != null && Call<int>(p, "GetRequiredSun") <= Buff("Buff_Sun") }, // 태양 N 이상이면
            // 손패 수 귀속: 놓여 있으면 게임이 조건 만족 시 cardData.Variable 에 늘린 손패 수를 적어 둠 (= 실제 적용 중)
            // 끌어서 새로 놓는 중이면 같은 기준(치명/달 버프 값)으로 미리 판정
            { "Binding_HandCountByCritical", (p, b, me) => HandCountBinding(p, me, "GetRequiredCritical", "Buff_Critical") }, // 치명 N% 이상이면
            { "Binding_HandCountByMoon", (p, b, me) => HandCountBinding(p, me, "GetRequiredMoon", "Buff_Moon") },             // 달 N 이상이면
            // ── 대상 적 ──
            { "Weapon_ValueBySunTargetHp", (p, b, me) => Target(p) is CharacterData t && (long)t.HpMax * Call<int>(p, "GetRequiredHpPercent") <= (long)t.Hp * 100L }, // 대상 체력 N% 이상이면
            { "Weapon_LuchHarpoon", (p, b, me) => Target(p) is CharacterData t && Call<int>(p, "Need") <= LuchSystem.MarkOf(t) }, // 대상 표식이 N 이상이면
            { "Weapon_CoopFollowUp", (p, b, me) => Target(p) is CharacterData t && CoopItems.WasHitByPartnerLastTurn(t) },        // 지난 턴에 동료가 공격한 적이라면
            { "Weapon_CoopMurasame", (p, b, me) => Target(p) is CharacterData t && CoopItems.WasHitByBothLastTurn(t) },           // 지난 턴에 나와 동료가 모두 공격한 적이면
            { "Skill_CoopTaunt", (p, b, me) => Battle() is PartyData party && party.enemyDatas.Any(e => !e.CharacterData.IsDeath && e.Intents != null
                                       && e.Intents.Any(i => i.IntentType == IntentType.Attack) && CoopItems.WasHitByPartnerLastTurn(e.CharacterData)) }, // 지난 턴에 동료가 공격한 적이면
            // ── 루치: 바라보기 ──
            { "Armor_LuchBirchEyes", (p, b, me) => b?.GazeTarget(me) != null },                                    // 아이템을 바라보고 있으면
            { "Weapon_LuchSentinelEye", (p, b, me) => me != null && Call<int>(p, "Need") <= b.FocusCount(b.GazeTarget(me)) }, // 바라보는 아이템의 주시가 N 이상이면
            { "Binding_LuchPeephole", (p, b, me) => me != null && b.FocusCount(b.GazeTarget(me)) >= 2 },          // 바라보는 아이템의 주시가 2 이상이면
            { "Weapon_LuchPerunAxe", WatchingOut },        // 인벤토리 바깥을 보고 있으면 (이하 같음)
            { "Weapon_LuchIlyaBow", WatchingOut },
            { "Weapon_LuchAttilaSword", WatchingOut },
            { "Binding_LuchTurulFeather", WatchingOut },
            { "Armor_LuchWatchtowerShield", WatchingOut },
            { "Weapon_LuchSling", WatchingOut },
            { "Binding_LuchBorderPost", WatchingOut },
            { "Weapon_LuchThunderJavelin", WatchingOut },
            { "Armor_LuchHawkHelm", WatchingOut },
            // ── 루치: 이번 턴 발동 기록 (발동하면 기록에 먼저 추가된 뒤 판정됨) ──
            { "Weapon_LuchShapka", FirstThisTurn },        // 이번 턴 첫 발동이면
            { "Armor_LuchBabaYagaMortar", FirstThisTurn },
            { "Skill_LuchHoldBreath", FirstThisTurn },
            { "Weapon_LuchSmithHammer", (p, b, me) => Battle() is PartyData party && party.LuchLog.Count > 0               // 연속 수가 3 이상이면
                                             && party.LuchLog[party.LuchLog.Count - 1] == p.ItemBehavior.ItemType && LuchSystem.Streak(party) >= 2 },
            { "Binding_LuchLedger", (p, b, me) => me != null && Battle() is PartyData party && party.LuchMaxCross >= 3 }, // 이번 턴 최고 교차 수가 3 이상이면
        };

        /// <summary>board/me 가 null 이면 실제 배치 기준 (ItemData 가 있으면 그 인벤토리)</summary>
        public static bool IsMet(ItemParam param, Board board, Piece me)
        {
            var behavior = param?.ItemBehavior;
            if (behavior == null || !Table.TryGetValue(behavior.Key, out var check)) return false;
            var data = param.ItemData;
            if (board == null && data != null && data.Inventory != null)
            {
                board = new Board(data.Inventory);
                me = board.PieceOf(data);
            }
            // 이미 사용해서 비활성화된(회색) 아이템은 표시하지 않음 (끌어서 새로 놓는 중인 것은 제외)
            if (me != null && !me.IsGhost && data != null && data.InvenBehavior != null && !data.InvenBehavior.IsInteraction(data)) return false;
            try { return check(param, board, me); }
            catch { return false; }
        }

        /// <summary>게임 업데이트로 이름이 바뀐 아이템이 있으면 로그에 남김</summary>
        public static void CheckNames()
        {
            var asm = typeof(ItemBehavior).Assembly;
            foreach (var key in Table.Keys)
                if (asm.GetType(key) == null) Plugin.Log.LogWarning("Could not find item " + key);
        }

        // ── 도우미 ──

        private static PartyData Battle()
        {
            var party = PlayData.Instance.Value?.partyData?.Value;
            return party != null && party.IsBattle ? party : null;
        }

        private static int Buff(string key)
        {
            var player = PlayData.Instance.Value?.playerData;
            var buff = Behavior<ItemBehavior>.Get(key);
            return player != null && buff != null ? player.GetBuffValue(buff) : 0;
        }

        private static bool WatchingOut(ItemParam p, Board b, Piece me) => b != null && b.IsWatchingOut(me);

        private static bool FirstThisTurn(ItemParam p, Board b, Piece me) => Battle() is PartyData party && LuchSystem.Count(party) == 0;

        private static bool HandCountBinding(ItemParam p, Piece me, string required, string buff)
        {
            if (me == null || Battle() == null) return false;
            if (!me.IsGhost) return p.CardData != null && p.CardData.Variable > 0;
            return Call<int>(p, required) <= Buff(buff);
        }

        /// <summary>공격 대상 적: 가까운 적 = 살아 있는 맨 앞, 먼 적 = 맨 뒤 (InvenBehavior.GetTargets 와 같은 규칙)</summary>
        private static CharacterData Target(ItemParam p)
        {
            var party = Battle();
            if (party == null || !(p.ItemBehavior is InvenBehavior inven)) return null;
            var alive = party.enemyDatas.Select(e => e.CharacterData).Where(c => c != null && !c.IsDeath).ToList();
            if (alive.Count == 0) return null;
            var type = p.ItemData?.UseTarget ?? inven.Target(p);
            return type == TargetType.Near ? alive.First() : type == TargetType.Far ? alive.Last() : null;
        }

        private static readonly Dictionary<string, MethodInfo> methods = new Dictionary<string, MethodInfo>();

        /// <summary>아이템 클래스의 private 함수(ItemParam 하나를 받는)를 불러 게임과 같은 기준값을 얻음 (강화로 바뀐 값 포함)</summary>
        private static T Call<T>(ItemParam p, string name)
        {
            var behavior = p.ItemBehavior;
            string id = behavior.GetType().FullName + "." + name;
            if (!methods.TryGetValue(id, out var method))
            {
                method = AccessTools.Method(behavior.GetType(), name, new[] { typeof(ItemParam) });
                if (method == null) Plugin.Log.LogWarning("Could not find method " + id);
                methods[id] = method;
            }
            if (method == null) throw new MissingMethodException(id);
            return (T)method.Invoke(behavior, new object[] { p });
        }
    }
}
