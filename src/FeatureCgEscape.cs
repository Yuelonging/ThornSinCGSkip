using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// 功能 2：发情状态下被抓进战斗 CG 也能逃脱。
    ///
    /// ── 原理（实测结论） ──────────────────────────────────────────────
    /// 战斗 CG 由场景里的 HAi 组件驱动（不是 CGCtrl，CGCtrl 在多数战斗 CG 里数量为 0）。
    /// 整个流程：HAi.OnEnable → 各阶段（VaginaStart / OrgasmEnd ...）→ HAi.OnDestroy。
    /// 玩家想中途脱离，靠的是「按跳跃 → 起身 → HAi.OnDestroy」，与倒地起身是同一套输入入口
    /// （InputCtrl.GetUpControl），并且同样被发情锁住。
    ///
    /// 实测数据：
    ///   · 发情 > 0 时连按 13 次跳跃，GetUpControl 每帧都被调用，但逃脱没有发生
    ///   · 发情 = 0 时按一次跳跃，同帧 HAi.OnDestroy，CG 立刻结束
    ///   · CG 期间发情数值是「冻结」的（游戏改了时间缩放），所以不可能靠等它自己归零
    ///
    /// 结论：做法与功能 1 相同 —— 临时把发情写成 0，让游戏自己的逃脱逻辑放行，结束后写回。
    ///
    /// ── 与功能 1 的差别 ────────────────────────────────────────────
    ///   · 判定条件是 InH() 而不是 IsDown()
    ///   · 计数必须在「离开 H」时【无条件】清零。曾经只在「压制过」的分支里清零，
    ///     导致「按了几下没逃脱、CG 自己走完」时计数残留到下一次被抓，
    ///     表现为「明明要按 5 下，结果 3 下就逃脱了」。
    /// </summary>
    internal static class FeatureCgEscape
    {
        private static int _pressCount;
        private static bool _suppressing;
        private static float _savedRut;
        private static float _suppressStart;

        private static int Need => Mathf.Max(1, Plugin.EscapePresses.Value);
        private static float Timeout => Plugin.EscapeTimeout.Value;

        /// <summary>在 InputCtrl.GetUpControl 之前执行（且当前处于 H 中）。</summary>
        internal static void OnGetUpControl()
        {
            // 压制中：持续写 0，等游戏完成逃脱
            if (_suppressing)
            {
                GameApi.WriteRut(0f);

                if (Time.time - _suppressStart > Timeout)
                {
                    bool okTimeout = GameApi.WriteRut(_savedRut);
                    Plugin.Trace("[escape] 超时 " + Timeout + "s -> 还原发情="
                                 + _savedRut.ToString("F2") + " writeOk=" + okTimeout);
                    _suppressing = false;
                }
                return;
            }

            float rut = GameApi.RutValue();
            if (rut <= 0f)
            {
                // 没有发情时游戏本来就允许逃脱，我们完全不介入
                _pressCount = 0;
                return;
            }

            if (!InputMap.JumpPressed()) return;

            _pressCount++;
            Plugin.Trace("[escape] 按键 " + _pressCount + "/" + Need + "  rut=" + rut.ToString("F2"));

            if (_pressCount < Need) return;

            _savedRut = rut;
            _suppressing = true;
            _suppressStart = Time.time;
            bool ok = GameApi.WriteRut(0f);
            Plugin.Trace("[escape] 达到阈值 -> 压制发情 (保存=" + rut.ToString("F2") + " writeOk=" + ok + ")");
        }

        /// <summary>
        /// 离开 H 时调用（每帧只要 !InH() 就会调一次）。
        /// 这里【必须无条件清零计数】，否则会残留到下一次被抓。
        /// </summary>
        internal static void OnLeaveH()
        {
            if (_suppressing)
            {
                bool ok = GameApi.WriteRut(_savedRut);
                Plugin.Trace("[escape] H 结束 -> 还原发情=" + _savedRut.ToString("F2")
                             + " writeOk=" + ok
                             + "  压制时长=" + (Time.time - _suppressStart).ToString("F2") + "s");
                _suppressing = false;
            }
            _pressCount = 0;
        }
    }
}
