using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ThornSinTweaks
{
    /// <summary>
    /// 对游戏内部 API 的薄封装。所有「猜测」都集中在这里，方便以后游戏更新时只改这一个文件。
    ///
    /// 下面这些结论都是用运行时探针实测出来的，不是从命名猜的，改动前请先看 README 的「证据」一节。
    /// </summary>
    internal static class GameApi
    {
        // ===================== 状态系统 =====================
        //
        // 游戏的状态不是位掩码，而是「编号 -> 浮点值」的数组：
        //     CharacterCtrl.PhysicalState (CharacterState)
        //         .States (MainStates)
        //             ._States (float[])      下标就是状态编号
        //
        // 值有两种含义（实测）：
        //   计时类状态：值是「剩余秒数」，每帧按 1.0/秒 递减，归零即失效
        //   永久类状态：恒为 1.0，例如「衣物破損」
        //
        // 实测 cp. 挂表（GameManager.stateData.States，共 25 条）：
        //   0  空
        //   1  衣物破損   type=0  恒 1.00
        //   2  發情       type=2  dur=10   ← 本插件关心的就是这个
        //   3  中毒 ...
        //
        // 所以「发情」= 状态编号 2，判断方式是 _States[2] > 0。
        internal const int StateRut = 2;

        /// <summary>当前玩家。剧情 CG 等场景里没有玩家，会返回 null，调用方必须判空。</summary>
        internal static PlayerCtrl Player()
        {
            try { return Utilities.GetPlayer(); } catch { return null; }
        }

        /// <summary>读取发情剩余秒数；读不到返回 0。</summary>
        internal static float RutValue()
        {
            try
            {
                var p = Player();
                if (p == null) return 0f;
                var arr = p.PhysicalState.States._States;
                if (arr == null || arr.Length <= StateRut) return 0f;
                return arr[StateRut];
            }
            catch { return 0f; }
        }

        /// <summary>
        /// 直接写发情数值。
        ///
        /// 为什么用「写数组」而不是 RemoveState(2)：
        ///   RemoveState 会触发 OnStateRemove 回调，可能连带 UI 刷新、HRecord 统计等副作用；
        ///   而我们只需要「让游戏以为现在是 0」，之后要原样写回，所以直接改数值最干净。
        ///
        /// 实测有效：日志里 writeOk=True，并且游戏自己的起身判定立刻通过。
        /// </summary>
        internal static bool WriteRut(float value)
        {
            try
            {
                var p = Player();
                if (p == null) return false;
                var arr = p.PhysicalState.States._States;
                if (arr == null || arr.Length <= StateRut) return false;
                arr[StateRut] = value;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Trace("[api] 写发情失败: " + e.Message);
                return false;
            }
        }

        /// <summary>是否处于「倒地」。（PlayerCtrl.IsInDown）</summary>
        internal static bool IsDown()
        {
            try { var p = Player(); return p != null && p.IsInDown(); } catch { return false; }
        }

        /// <summary>是否处于「被抓 / H 流程」中。（PlayerCtrl.IsInH）</summary>
        internal static bool InH()
        {
            try { var p = Player(); return p != null && p.IsInH(); } catch { return false; }
        }

        // ===================== 场景与对话 =====================

        /// <summary>当前活动场景名，例如 LvHome001 / CG000 / LvShop201。</summary>
        internal static string SceneName()
        {
            try { return SceneManager.GetActiveScene().name; } catch { return "?"; }
        }

        /// <summary>场景里所有对话事件。</summary>
        internal static DialogueEvent[] AllDialogueEvents()
        {
            try { return UnityEngine.Object.FindObjectsOfType<DialogueEvent>(); }
            catch { return null; }
        }

        // 缓存：每个场景只扫一次「有没有 DialogueCanvas」。
        // 因为 FindObjectsOfType<Transform> 会返回成千上万个对象，不能每帧做。
        private static string _canvasSceneCache;
        private static bool _canvasResult;

        /// <summary>
        /// 场景里是否存在名为 DialogueCanvas* 的对象。
        ///
        /// 用途：剧情 CG 的跳过只在有对话界面的场景生效，
        ///       避免在普通房间（例如挂了 14 个监听事件的 LvAdjoining002）里长按误触发。
        /// </summary>
        internal static bool HasDialogueCanvas()
        {
            try
            {
                var scene = SceneName();
                if (scene == _canvasSceneCache) return _canvasResult;

                _canvasSceneCache = scene;
                _canvasResult = false;

                var all = UnityEngine.Object.FindObjectsOfType<Transform>();
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        var t = all[i];
                        if (t == null) continue;
                        string nm = null;
                        try { nm = t.name; } catch { }
                        if (nm != null && nm.StartsWith("DialogueCanvas"))
                        {
                            _canvasResult = true;
                            break;
                        }
                    }
                }

                Plugin.Trace("[api] 场景 " + scene + " hasDialogueCanvas=" + _canvasResult);
                return _canvasResult;
            }
            catch { return false; }
        }

        /// <summary>
        /// 挑出「可以安全结束」的对话事件。
        ///
        /// 判据是 onEndEvent 上挂了监听（GetPersistentEventCount > 0）：
        ///   - 剧情 CG 里的 DialogueEvent，结束时会把流程交给它自己的 onEndEvent
        ///     （「回出生点」型接的就是 MoveToSettlement，「继续流程」型接别的）
        ///   - 出生点 / 商店里的 DialogueEvent 往往是 0 个监听，属于纯展示
        ///
        /// 注意：监听可能是运行时才动态挂上的。实测 LvShop201 进场景时是 0，
        ///       但长按触发时已经有监听且成功跳过。所以这里只用来「优先选择」，
        ///       如果全都为 0，调用方仍然会对全部事件调用 EndDialogue。
        /// </summary>
        internal static List<DialogueEvent> SelectEndable(DialogueEvent[] all)
        {
            var result = new List<DialogueEvent>();
            if (all == null) return result;

            for (int i = 0; i < all.Length; i++)
            {
                var d = all[i];
                if (d == null) continue;
                try
                {
                    if (d.onEndEvent != null && d.onEndEvent.GetPersistentEventCount() > 0)
                        result.Add(d);
                }
                catch { }
            }
            return result;
        }

        /// <summary>把 onEndEvent 的接线打成可读字符串，仅用于日志。</summary>
        internal static string DescribeEndWiring(DialogueEvent d)
        {
            try
            {
                int c = 0;
                try { c = d.onEndEvent.GetPersistentEventCount(); } catch { }

                string s = c + " listener(s)";
                for (int k = 0; k < c; k++)
                {
                    string tgt = "?";
                    string mth = "?";
                    // 实测：IL2CPP 这侧拿不到 target / methodName，会返回 null 或抛异常，
                    // 只能拿到「监听数量」。所以日志里会看到 [?.?]，这是预期现象。
                    try { var t = d.onEndEvent.GetPersistentTarget(k); tgt = t == null ? "null" : t.name; } catch { }
                    try { mth = d.onEndEvent.GetPersistentMethodName(k); } catch { }
                    s += "[" + tgt + "." + mth + "]";
                }
                return s;
            }
            catch { return "?"; }
        }
    }
}
