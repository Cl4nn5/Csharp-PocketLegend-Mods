using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PocketLegend.EnemyFront
{
    /// <summary>
    /// 전투에서 적에게 마우스를 올리면 그 적을 맨 앞에 그려 체력바·버프·의도가 다른 적 몸에 가리지 않게 한다. 마우스를 떼면 원래대로.
    /// - 적은 모두 BattleCanvas(월드 캔버스, 정렬 0) 하나에 그려지고, 몸(Spine MeshRenderer)은 정렬 0/1 이 번갈아 있어
    ///   앞줄 적(정렬 1)의 몸이 뒷줄 적의 체력바(캔버스 정렬 0)를 덮는다.
    /// - 올린 적만: 몸 정렬 = 같은 파티 적 중 가장 큰 값 + 1, 그 적의 UI(Battle_Chacater)에 정렬을 덮어쓰는 Canvas(+1) 와
    ///   GraphicRaycaster 를 잠깐 붙임(버프·의도 설명창이 그대로 뜨게). 떼면 붙인 것을 지우고 몸 정렬을 되돌림.
    /// - 위치·크기·형제 순서(게임이 GetChild(Index) 로 적을 찾음)는 바꾸지 않음. 판정은 올린 적이 화면에서 맨 앞인 만큼만 달라짐.
    /// </summary>
    [BepInPlugin(Guid, "Enemy Front", "0.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pocketlegend.enemyfront";
        // 모드 관리(Mod Switch)가 리플렉션으로 읽는 표시 정보: 분류(UX=조작 편의, UI=정보 표시, BAL=밸런스 변경) / 한국어 이름 / 협동 플레이 미적용
        public const string ModCategory = "UI";
        public const string NameKo = "가려진 적 앞으로";
        public const bool SingleOnly = false;

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;

        private void Awake()
        {
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "모드 사용 여부 (타이틀 화면의 모드 관리에서도 변경 가능)");
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        }
    }

    /// <summary>올린 적에 붙어 원래 상태를 기억하고, 꺼지거나 없어질 때도 되돌린다.</summary>
    internal class Front : MonoBehaviour
    {
        internal static Front Current;
        private MeshRenderer mesh;
        private int origOrder;
        private Canvas canvas;
        private GraphicRaycaster raycaster;
        private GameObject uiObject;

        internal static void Bring(EnemyUI e)
        {
            if (Current != null && Current.gameObject != e.gameObject) Current.Restore();
            var ui = e.characterUI;
            if (ui == null || ui.SkeletonAnimation == null) return;
            var f = e.GetComponent<Front>();
            if (f == null) f = e.gameObject.AddComponent<Front>();
            if (f.canvas != null) { Current = f; return; }
            f.mesh = ui.SkeletonAnimation.GetComponent<MeshRenderer>();
            if (f.mesh == null) return;
            var root = ui.GetComponentInParent<Canvas>();
            if (root == null) return;
            int top = 0;
            var party = e.transform.parent;
            if (party != null)
                foreach (var other in party.GetComponentsInChildren<EnemyUI>(false))
                {
                    var sa = other.characterUI != null ? other.characterUI.SkeletonAnimation : null;
                    var m = sa != null ? sa.GetComponent<MeshRenderer>() : null;
                    if (m != null) top = Mathf.Max(top, m.sortingOrder);
                }
            top = Mathf.Max(top, root.sortingOrder);
            f.origOrder = f.mesh.sortingOrder;
            f.mesh.sortingOrder = top + 1;
            f.canvas = ui.gameObject.AddComponent<Canvas>();
            f.canvas.overrideSorting = true;
            f.canvas.sortingLayerID = root.sortingLayerID;
            f.canvas.sortingOrder = top + 2;
            f.raycaster = ui.gameObject.AddComponent<GraphicRaycaster>();
            f.uiObject = ui.gameObject;
            RefreshText(f.uiObject);
            Current = f;
        }

        internal void Restore()
        {
            if (raycaster != null) DestroyImmediate(raycaster);
            if (canvas != null) DestroyImmediate(canvas);
            raycaster = null; canvas = null;
            if (uiObject != null) RefreshText(uiObject);
            uiObject = null;
            if (mesh != null) mesh.sortingOrder = origOrder;
            mesh = null;
            if (Current == this) Current = null;
        }

        /// <summary>
        /// 캔버스를 붙이거나 뗀 글자는, 나중에 게임 글꼴 아틀라스에 새 글자가 추가될 때 일부 글자(예: 이름의 '요')가 빠져 보일 수 있다.
        /// 붙이고 뗄 때마다 그 아래 글자를 모두 다시 만들게 표시한다.
        /// </summary>
        private static void RefreshText(GameObject go)
        {
            foreach (var t in go.GetComponentsInChildren<TMPro.TMP_Text>(true)) { t.havePropertiesChanged = true; t.SetAllDirty(); }
        }

        private void OnDisable() { try { Restore(); } catch (Exception ex) { Plugin.Log.LogError(ex); } }
    }

    [HarmonyPatch(typeof(EnemyUI), nameof(EnemyUI.OnPointerEnter))]
    internal static class EnterPatch
    {
        private static void Postfix(EnemyUI __instance)
        {
            try { if (Plugin.Enabled.Value) Front.Bring(__instance); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }

    [HarmonyPatch(typeof(EnemyUI), nameof(EnemyUI.OnPointerExit))]
    internal static class ExitPatch
    {
        private static void Postfix(EnemyUI __instance)
        {
            try { var f = __instance.GetComponent<Front>(); if (f != null) f.Restore(); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}
