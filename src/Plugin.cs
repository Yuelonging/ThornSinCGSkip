using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// 插件入口。
    ///
    /// 职责只有三件事，不要往这里加业务逻辑：
    ///   1. 注册运行时类型（Overlay 这个 MonoBehaviour 必须注册进 IL2CPP 才能在 AddComponent 时被识别）
    ///   2. 应用 Harmony 补丁
    ///   3. 提供带缓冲的日志出口
    ///
    /// 生命周期：BepInEx 会在「第一个场景加载之前」调用 Load()。
    /// 所以这里【不能】创建 GameObject —— 那时创建的物体会在首个场景载入时被销毁，
    /// DontDestroyOnLoad 也救不回来。需要常驻对象时，要在游戏已进入场景之后再创建
    /// （本插件是在 Overlay.EnsureCreated() 里做的，由 GameManager.Update 的补丁触发）。
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BasePlugin
    {
        public const string PluginGuid = "local.thornsin.tweaks";
        public const string PluginName = "ThornSin Tweaks";
        public const string PluginVersion = "1.0.0";

        internal static Plugin Instance;
        internal static ConfigFile Cfg;

        // ---- 可调参数（都写进 BepInEx/config/local.thornsin.tweaks.cfg，改完重启游戏生效）----

        /// <summary>倒地起身需要连按跳跃的次数。</summary>
        internal static ConfigEntry<int> GetUpPresses;

        /// <summary>倒地起身：压制发情后的最长等待秒数，超时则放弃并还原发情。</summary>
        internal static ConfigEntry<float> GetUpTimeout;

        /// <summary>战斗 CG 逃脱需要连按跳跃的次数。</summary>
        internal static ConfigEntry<int> EscapePresses;

        /// <summary>战斗 CG 逃脱：压制发情后的最长等待秒数。</summary>
        internal static ConfigEntry<float> EscapeTimeout;

        /// <summary>剧情 CG 跳过需要长按确认键的秒数。</summary>
        internal static ConfigEntry<float> StorySkipHold;

        /// <summary>剧情 CG 跳过是否要求场景里存在 DialogueCanvas（推荐 true，防止在普通房间里误触发）。</summary>
        internal static ConfigEntry<bool> StorySkipNeedCanvas;

        /// <summary>是否同时把日志写进游戏根目录的文本文件（排障用）。</summary>
        internal static ConfigEntry<bool> WriteLogFile;

        private static string _logPath;
        private static bool _logBroken;

        public override void Load()
        {
            Instance = this;

            Cfg = Config;
            GetUpPresses = Cfg.Bind("01-倒地起身", "PressesRequired", 5,
                "连按跳跃几次可以起身。");
            GetUpTimeout = Cfg.Bind("01-倒地起身", "SuppressTimeoutSeconds", 2.5f,
                "压制发情后等待起身的最长秒数，超时还原。");
            EscapePresses = Cfg.Bind("02-战斗CG逃脱", "PressesRequired", 5,
                "被抓进战斗 CG 后连按跳跃几次可以逃脱。");
            EscapeTimeout = Cfg.Bind("02-战斗CG逃脱", "SuppressTimeoutSeconds", 6f,
                "压制发情后等待逃脱的最长秒数，超时还原。");
            StorySkipHold = Cfg.Bind("03-剧情CG跳过", "HoldSeconds", 5f,
                "长按确认键多少秒触发跳过。");
            StorySkipNeedCanvas = Cfg.Bind("03-剧情CG跳过", "RequireDialogueCanvas", true,
                "true = 只有场景里存在 DialogueCanvas 时才允许跳过（避免普通房间误触）。");
            WriteLogFile = Cfg.Bind("99-调试", "WriteLogFile", true,
                "把同样内容写入游戏根目录 ThornSinTweaks.log。");

            Trace("[BOOT] " + PluginName + " " + PluginVersion, false);

            // 1) 注册 UI 用的 MonoBehaviour。
            //    IL2CPP 里字符串/类都是原生的，托管侧定义的类型必须先注入，
            //    AddComponent 才能找到对应的 il2cpp class。
            //    另外该类必须有一个 (IntPtr) 构造函数，见 Overlay.cs。
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<Overlay>();
                Trace("[BOOT] Overlay registered", false);
            }
            catch (Exception e)
            {
                Trace("[BOOT] Overlay 注册失败: " + e, false);
            }

            // 2) 打补丁。
            //    注意：PatchAll 是一组一起处理，任何一个方法找不到目标都会抛异常并中断后面的。
            //    所以这里按「目标类」拆成多个补丁组，逐组 try/catch，单组失败不影响其它组。
            var harmony = new Harmony(PluginGuid);
            var groups = new[]
            {
                typeof(Patch_GameManagerUpdate),   // 每帧心跳（UI 创建 + 各功能 Tick）
                typeof(Patch_InputCtrlGetUp),      // 起身/逃脱的输入入口
                typeof(Patch_StateRemove)          // 仅用于日志：发情被谁清掉
            };

            var patched = new List<string>();
            foreach (var g in groups)
            {
                try
                {
                    harmony.PatchAll(g);
                    Trace("[BOOT] patch group OK: " + g.Name, false);
                }
                catch (Exception e)
                {
                    Trace("[BOOT] patch group FAILED: " + g.Name + " -> " + e.Message, false);
                }
            }

            foreach (var m in harmony.GetPatchedMethods())
            {
                try { patched.Add(m.DeclaringType.Name + "." + m.Name); } catch { }
            }
            Trace("[BOOT] patched(" + patched.Count + "): " + string.Join(", ", patched), false);
        }

        /// <summary>
        /// 统一日志出口。
        /// 一次写两处：BepInEx 控制台（LogOutput.log）和我们自己的文本文件。
        /// toFile=false 用于高频日志，避免把磁盘写爆。
        /// </summary>
        internal static void Trace(string s, bool toFile = true)
        {
            try { Instance?.Log.LogInfo(s); } catch { }

            if (!toFile) return;
            if (WriteLogFile != null && !WriteLogFile.Value) return;
            if (_logBroken) return;

            try
            {
                if (_logPath == null)
                {
                    // Application.dataPath 形如 C:\Gal\ThornSin\ThornSin_Data，取上一级就是游戏根目录
                    _logPath = Path.Combine(Path.GetDirectoryName(Application.dataPath), "ThornSinTweaks.log");
                    File.AppendAllText(_logPath,
                        "=== ThornSinTweaks " + PluginVersion + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==="
                        + Environment.NewLine, Encoding.UTF8);
                }
                File.AppendAllText(_logPath, s + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception e)
            {
                _logBroken = true;
                try { Instance?.Log.LogError("日志文件写入失败，后续只写控制台: " + e.Message); } catch { }
            }
        }
    }
}
