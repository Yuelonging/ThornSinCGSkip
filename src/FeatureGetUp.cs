using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// 功能 1：发情状态下倒地也能起身。
    ///
    /// ── 原理（实测结论） ──────────────────────────────────────────────
    /// 游戏的起身输入只有一条路：InputCtrl.GetUpControl()（每帧调用）。
    /// 它内部会判断「是否倒地 + 是否按下跳跃」，但它额外要求「发情 == 0」：
    ///   · 发情 > 0 时，即使按跳跃，PlayerCtrl.Jump() 也不会被调用，人躺在地上不动
    ///   · 发情 = 0 时，按一下跳跃，游戏自己会调 Jump() 并正常起身（有完整动画）
    ///
    /// 所以本功能的做法【不是】自己去调 Jump() —— 那样只有物理位移、姿势仍是倒地，
    /// 而是「在游戏判断之前，把发情临时改成 0」，让游戏自己的逻辑放行。
    /// 起身完成后，再把原来的发情剩余秒数写回去。
    ///
    /// ── 时序 ────────────────────────────────────────────────────────
    ///   每帧在 GetUpControl 执行前（Harmony Prefix）：
    ///     发情 > 0 且按下跳跃 → 计数 +1
    ///     计数达到阈值        → 保存发情值，写入 0，进入「压制」状态
    ///   压制期间每帧：
    ///     继续写 0，直到 IsInDown() 变 false（起身成功）
    ///   起身成功 / 超时：
    ///     把保存的值写回
    /// </summary>
    internal static class FeatureGetUp
    {
        private static int _pressCount;
        private static bool _suppressing;
        private static float _savedRut;
        private static float _suppressStart;
        private static bool _wasDown;

        internal static int PressCount => _pressCount;
        internal static bool Suppressing => _suppressing;

        private static int Need => Mathf.Max(1, Plugin.GetUpPresses.Value);
        private static float Timeout => Plugin.GetUpTimeout.Value;

        /// <summary>进度条是否该显示：倒地 + 不在 H 中 + （有发情 或 正在压制）。</summary>
        internal static bool ShouldShowBar()
        {
            try
            {
                return GameApi.IsDown() && !GameApi.InH()
                       && (GameApi.RutValue() > 0f || _suppressing);
            }
            catch { return false; }
        }

        /// <summary>每帧心跳（由 GameManager.Update 的补丁驱动），只负责状态边界与超时保护。</summary>
        internal static void OnFrame()
        {
            try
            {
                bool down = GameApi.IsDown();

                if (down && !_wasDown)
                {
                    _pressCount = 0;
                    _suppressing = false;
                    Plugin.Trace("[getup] 进入倒地  rut=" + GameApi.RutValue().ToString("F2")
                                 + " inH=" + GameApi.InH());
                }

                if (!down && _wasDown)
                {
                    if (_suppressing) Restore("离开倒地");
                    else Plugin.Trace("[getup] 离开倒地");
                    _pressCount = 0;
                }
                _wasDown = down;

                // 超时保护：压制后迟迟没起身（例如敌人抢先抓走），必须还原，否则发情会被卡在 0
                if (_suppressing && Time.time - _suppressStart > Timeout)
                    Restore("超时 " + Timeout + "s");
            }
            catch { }
        }

        /// <summary>在 InputCtrl.GetUpControl 之前执行，处理「连按跳跃」。</summary>
        internal static void OnGetUpControl()
        {
            if (!GameApi.IsDown())
            {
                if (_suppressing) Restore("倒地已结束");
                _pressCount = 0;
                return;
            }

            // 压制中：每帧保持 0，等游戏自己把倒地状态解除
            if (_suppressing)
            {
                GameApi.WriteRut(0f);
                return;
            }

            float rut = GameApi.RutValue();
            if (rut <= 0f) return;                  // 没有发情，交给游戏原生处理，不要干预

            if (!InputMap.JumpPressed()) return;     // 边沿触发：一次按下只算一次

            _pressCount++;
            Plugin.Trace("[getup] 按键 " + _pressCount + "/" + Need + "  rut=" + rut.ToString("F2"));

            if (_pressCount < Need) return;

            _savedRut = rut;
            _suppressing = true;
            _suppressStart = Time.time;
            bool ok = GameApi.WriteRut(0f);
            Plugin.Trace("[getup] 达到阈值 -> 压制发情 (保存=" + rut.ToString("F2") + " writeOk=" + ok + ")");
        }

        private static void Restore(string reason)
        {
            bool ok = GameApi.WriteRut(_savedRut);
            Plugin.Trace("[getup] 还原发情 (" + reason + ") -> " + _savedRut.ToString("F2") + " writeOk=" + ok);
            _suppressing = false;
        }
    }
}
