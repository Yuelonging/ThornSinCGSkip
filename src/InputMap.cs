using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

namespace ThornSinTweaks
{
    /// <summary>
    /// 输入读取。
    ///
    /// 这个游戏用的是 Unity 新版 Input System，而且有两套「玩家输入对象」：
    ///
    ///   A) 游戏为玩家生成的那套：PlayerCtrl.inputCtrl.controls
    ///      类型是【游戏自己生成的 PlayerInput】（实现 IInputActionCollection2），
    ///      不是 UnityEngine.InputSystem.PlayerInput —— 这一点很容易搞错。
    ///      取跳跃键的正确写法：controls.Player.Jump（Player 是 PlayerActions 结构体，Jump 是 InputAction）
    ///
    ///   B) UI 那套：场景里 EventSystem 的 InputSystemUIInputModule
    ///      它持有 submit / cancel 等 UI 动作引用，【跟随玩家的按键重绑定】。
    ///
    /// 关键约束：剧情 CG 是独立场景（CG000 / LvStory000 / LvShop201 ...），
    /// 里面【没有玩家对象】，所以 A 拿不到；必须用 B 或直接读设备。
    /// </summary>
    internal static class InputMap
    {
        // ===================== 跳跃（玩家动作） =====================

        private static InputAction _jump;

        /// <summary>尝试解析跳跃动作。玩家不存在时返回 false。</summary>
        private static void EnsureJump()
        {
            if (_jump != null) return;
            try
            {
                var p = GameApi.Player();
                if (p == null || p.inputCtrl == null || p.inputCtrl.controls == null) return;

                var playerActions = p.inputCtrl.controls.Player; // 结构体，内含各 InputAction
                _jump = playerActions.Jump;
                Plugin.Trace("[input] jump action = " + (_jump == null ? "NULL" : _jump.name), false);
            }
            catch { }
        }

        /// <summary>本帧是否按下了跳跃（边沿触发，一次按下只算一帧）。</summary>
        internal static bool JumpPressed()
        {
            try
            {
                EnsureJump();
                return _jump != null && _jump.WasPressedThisFrame();
            }
            catch { return false; }
        }

        /// <summary>跳跃键是否处于按住状态。</summary>
        internal static bool JumpHeld()
        {
            try
            {
                EnsureJump();
                return _jump != null && _jump.IsPressed();
            }
            catch { return false; }
        }

        // ===================== 确认（UI 动作） =====================

        private static InputAction _confirm;
        private static bool _confirmLogged;
        private static bool _fallbackLogged;

        /// <summary>
        /// 解析「确认」动作。
        ///
        /// 为什么先用 ui.submit：
        ///   它是游戏的 UI 提交动作，玩家在设置里改键后会跟着变，
        ///   所以不会出现「写死手柄 B 键，换手柄就失效」的问题。
        ///
        /// 两级兜底：
        ///   1. ui.submit.action                （标准配置）
        ///   2. actionsAsset.FindAction("Submit")（模块用资产模式时）
        /// </summary>
        private static InputAction ResolveConfirm()
        {
            try
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es == null) return null;

                var module = es.currentInputModule;
                if (module == null) return null;

                // currentInputModule 返回基类 BaseInputModule，需要向下转型。
                // IL2CPP 的托管代理不能直接用 C# 的 as / 强制转换，要用 Il2CppInterop 的 TryCast。
                var ui = module.TryCast<InputSystemUIInputModule>();
                if (ui == null) return null;

                try
                {
                    if (ui.submit != null && ui.submit.action != null)
                    {
                        Plugin.Trace("[input] confirm 来自 ui.submit", false);
                        return ui.submit.action;
                    }
                }
                catch { }

                try
                {
                    var asset = ui.actionsAsset;
                    if (asset != null)
                    {
                        var a = asset.FindAction("Submit", false);
                        if (a != null)
                        {
                            Plugin.Trace("[input] confirm 来自 asset: Submit", false);
                            return a;
                        }
                    }
                }
                catch { }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 确认键是否处于按住状态（用于剧情 CG 的长按跳过）。
        ///
        /// 三层来源，优先级从「最跟随玩家配置」到「最兜底」：
        ///   1. ui.submit.action          跟随重绑定，最理想
        ///   2. 玩家身上的跳跃动作        有玩家对象时可用
        ///   3. 键盘 空格 / 回车           都没有时的最后防线
        /// </summary>
        internal static bool ConfirmHeld()
        {
            try
            {
                if (_confirm == null) _confirm = ResolveConfirm();

                if (_confirm == null)
                {
                    if (JumpHeld()) return true;

                    if (!_fallbackLogged)
                    {
                        _fallbackLogged = true;
                        Plugin.Trace("[input] ui.submit 解析失败 -> 退回玩家动作 / 键盘", false);
                    }

                    try
                    {
                        var kb = Keyboard.current;
                        if (kb != null && (kb.spaceKey.isPressed || kb.enterKey.isPressed)) return true;
                    }
                    catch { }
                    return false;
                }

                if (!_confirmLogged)
                {
                    _confirmLogged = true;
                    Plugin.Trace("[input] 使用 confirm action = " + _confirm.name, false);
                }
                return _confirm.IsPressed();
            }
            catch { return false; }
        }
    }
}
