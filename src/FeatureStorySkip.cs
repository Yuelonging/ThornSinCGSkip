using System;
using System.Collections.Generic;
using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// 功能 3：剧情 CG 跳过（长按确认键）。
    ///
    /// ── 剧情 CG 是什么（实测 + 资源清单） ─────────────────────────────
    /// 它不是战斗场景里实时渲染的东西，而是 Addressables 里的【独立场景】：
    ///   StreamingAssets/aa/StandaloneWindows64/scenestory_scenes_all.bundle
    ///   资源路径：Assets/Scenes/StoryRoom/LvStory000..002.unity
    ///   运行时场景名：CG000 / LvStory000 / LvShop201 等
    ///
    /// 场景里没有 HAi / CGCtrl / EnteractCGCtrl（所以按这些类型去找永远找不到），
    /// 而是：
    ///   HCG  : Transform MeshFilter MeshRenderer Animator Spine.SkeletonMecanim CGCtrlSimple DialogueEvent
    ///   DialogueCanvas(Clone) : Canvas ...
    ///
    /// 画面是 Spine 骨骼动画，不是视频。
    ///
    /// ── 出口在哪（关键） ────────────────────────────────────────────
    /// 驱动流程的是 DialogueEvent，它有一根 UnityEvent：
    ///   public UnityEvent onEndEvent;
    /// 这根线【每个场景自己接线】：
    ///   · 「回出生点」型：接到 GameManager.MoveToSettlement（之后结算 → GM.DeadEnd → 回 LvHome）
    ///   · 「继续流程」型：接它自己的下一步
    ///
    /// 所以只要调用 DialogueEvent.EndDialogue()，就会触发该场景配好的后续，
    /// 一个入口覆盖两类，不需要我们判断类型、也不需要自己决定跳过后去哪。
    ///
    /// ── 防误触 ────────────────────────────────────────────────────
    /// 普通房间里也有 DialogueEvent（实测 LvAdjoining002 里有挂着 14 个监听的事件），
    /// 长按会一次性触发全部。所以加了两道闸：
    ///   1. 场景里必须存在名为 DialogueCanvas* 的对象（剧情 CG 都有，普通房间没有）
    ///   2. 优先只对 onEndEvent 有监听的对话调用
    /// </summary>
    internal static class FeatureStorySkip
    {
        private static float _holdStart = -1f;
        private static bool _triggered;
        private static float _nextBeatLog;
        private static bool _presentLogged;

        private static float HoldSeconds => Plugin.StorySkipHold.Value;
        private static bool NeedCanvas => Plugin.StorySkipNeedCanvas.Value;

        /// <summary>长按是否进行中（UI 小圈据此显示）。</summary>
        internal static bool Holding => _holdStart >= 0f && !_triggered;

        /// <summary>长按进度 0..1。</summary>
        internal static float HoldProgress
        {
            get
            {
                if (_holdStart < 0f) return 0f;
                float s = Mathf.Max(0.1f, HoldSeconds);
                return Mathf.Clamp01((Time.time - _holdStart) / s);
            }
        }

        /// <summary>每帧心跳（由 GameManager.Update 的补丁驱动）。</summary>
        internal static void OnFrame()
        {
            try
            {
                var all = GameApi.AllDialogueEvents();
                int n = all == null ? 0 : all.Length;

                if (n == 0)
                {
                    if (_presentLogged)
                    {
                        Plugin.Trace("[story] DialogueEvent 消失");
                        _presentLogged = false;
                    }
                    Reset();
                    return;
                }

                if (!_presentLogged)
                {
                    _presentLogged = true;
                    Plugin.Trace("[story] 场景 " + GameApi.SceneName() + " 有 DialogueEvent x" + n);
                    for (int i = 0; i < n; i++)
                    {
                        try
                        {
                            var d = all[i];
                            Plugin.Trace("[story]   [" + i + "] playOnStart=" + d.playOnStart
                                         + " onEnd=" + GameApi.DescribeEndWiring(d));
                        }
                        catch { }
                    }
                }

                // 闸 1：必须有 DialogueCanvas
                if (NeedCanvas && !GameApi.HasDialogueCanvas())
                {
                    Reset();
                    return;
                }

                // 闸 2：未按住 → 重置
                if (!InputMap.ConfirmHeld())
                {
                    if (_holdStart >= 0f && !_triggered && Time.time - _holdStart > 0.3f)
                        Plugin.Trace("[story] 松手于 " + (Time.time - _holdStart).ToString("F1") + "s");
                    Reset();
                    return;
                }

                if (_holdStart < 0f)
                {
                    _holdStart = Time.time;
                    _nextBeatLog = Time.time + 1f;
                    Plugin.Trace("[story] 开始长按（需要 " + HoldSeconds + "s）");
                    return;
                }

                float held = Time.time - _holdStart;

                if (held >= _nextBeatLog && !_triggered)
                {
                    _nextBeatLog = Time.time + 1f;
                    Plugin.Trace("[story] 长按 " + held.ToString("F1") + "s / " + HoldSeconds + "s");
                }

                if (held < HoldSeconds || _triggered) return;

                _triggered = true;
                DoSkip(all);
            }
            catch { }
        }

        /// <summary>真正执行跳过：调用 EndDialogue，让它触发场景自己的 onEndEvent。</summary>
        private static void DoSkip(DialogueEvent[] all)
        {
            var targets = GameApi.SelectEndable(all);
            if (targets.Count == 0)
            {
                // 全都还没接线（可能是运行时才挂），那就对全部调用
                targets = new List<DialogueEvent>(all);
            }

            Plugin.Trace("[story] SKIP -> EndDialogue() x" + targets.Count + " in " + GameApi.SceneName());

            for (int i = 0; i < targets.Count; i++)
            {
                try
                {
                    if (targets[i] != null) targets[i].EndDialogue();
                }
                catch (Exception e)
                {
                    Plugin.Trace("[story]   EndDialogue 抛异常: " + e.Message);
                }
            }
        }

        private static void Reset()
        {
            _holdStart = -1f;
            _triggered = false;
        }
    }
}
