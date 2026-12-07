using System;
using HarmonyLib;
using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// Harmony 补丁集合。
    ///
    /// 【重要】每个补丁都单独成组（一个类 = 一组），因为 PatchAll 是按组处理的：
    /// 组内任何一个方法找不到目标（例如游戏版本变化后方法名改了），
    /// 整组都会中断，后面的补丁就挂不上。分组之后，坏一组不影响其它组。
    /// Plugin.Load() 里逐组 try/catch 并打印结果。
    ///
    /// 【补丁目标为什么是这些】
    ///   GameManager.Update            ：全局每帧心跳，用来驱动状态机与 UI。
    ///                                   不用自己造 MonoBehaviour 的原因见 Overlay.cs 顶部注释。
    ///   InputCtrl.GetUpControl        ：游戏处理「按跳跃起身/逃脱」的唯一输入入口。
    ///                                   在它执行【之前】介入（Prefix），我们就能先改发情值，
    ///                                   让游戏自己的判定通过。
    ///   PlayerCtrl.OnStateRemove      ：只用于日志，观察发情是被谁清掉的（调试用）。
    /// </summary>

    /// <summary>全局心跳。</summary>
    [HarmonyPatch(typeof(GameManager), "Update")]
    internal static class Patch_GameManagerUpdate
    {
        [HarmonyPostfix]
        internal static void Postfix()
        {
            try
            {
                Overlay.EnsureCreated();      // 确保 UI 常驻对象已创建（必须在进入游戏之后）
                FeatureGetUp.OnFrame();       // 倒地边界 / 超时还原
                FeatureStorySkip.OnFrame();   // 剧情 CG 长按跳过
            }
            catch (Exception e)
            {
                Plugin.Trace("[tick] " + e.Message, false);
            }
        }
    }

    /// <summary>起身 / 逃脱的输入入口。</summary>
    [HarmonyPatch(typeof(InputCtrl), "GetUpControl")]
    internal static class Patch_InputCtrlGetUp
    {
        [HarmonyPrefix]
        internal static void Prefix()
        {
            try
            {
                if (GameApi.InH())
                {
                    // 被抓状态：走「战斗 CG 逃脱」逻辑
                    FeatureCgEscape.OnGetUpControl();
                    return;
                }

                // 不在被抓状态：结算上一次逃脱（还原发情 + 清空计数），再走「倒地起身」逻辑
                FeatureCgEscape.OnLeaveH();
                FeatureGetUp.OnGetUpControl();
            }
            catch (Exception e)
            {
                Plugin.Trace("[getup] " + e.Message, false);
            }
        }
    }

    /// <summary>只用于日志：发情何时被移除。</summary>
    [HarmonyPatch(typeof(PlayerCtrl), "OnStateRemove")]
    internal static class Patch_StateRemove
    {
        [HarmonyPostfix]
        internal static void Postfix(int id)
        {
            try
            {
                if (id == GameApi.StateRut)
                    Plugin.Trace("[state] 发情被移除 t=" + Time.time.ToString("F2"));
            }
            catch { }
        }
    }
}
