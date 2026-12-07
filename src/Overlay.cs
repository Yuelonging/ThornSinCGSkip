using System;
using UnityEngine;

namespace ThornSinTweaks
{
    /// <summary>
    /// 自绘 UI（IMGUI），两种元素：
    ///   1. 屏幕下方居中：倒地起身进度条（红色），只在「倒地 + 发情」时出现
    ///   2. 屏幕左下角：长按跳过的进度小圈（20 个点顺时针点亮），只在长按时出现
    ///
    /// 【为什么用 IMGUI 而不是 uGUI】
    ///   不需要任何资源、不需要 Canvas 层级、不需要处理分辨率适配，代码量最小。
    ///   代价是不跟随游戏 UI 风格，如果以后要做得更精致，可以换成运行时创建 uGUI 对象。
    ///
    /// 【为什么不能直接在 Load() 里创建这个对象】
    ///   BepInEx 的 Load() 在「第一个场景加载之前」执行，那时创建的 GameObject
    ///   会在首个场景载入时被销毁，DontDestroyOnLoad 也救不回来。
    ///   所以必须等游戏真正跑起来（GameManager 存在）再创建，见 EnsureCreated()。
    ///
    /// 【为什么这个类需要 (IntPtr) 构造函数】
    ///   IL2CPP 里托管类型要被 Unity 认作 MonoBehaviour，必须通过 ClassInjector 注入，
    ///   注入类型的实例同时由 il2cpp 和托管两侧持有，构造时需要一个原生指针参数。
    ///   少了这个构造函数，AddComponent 会直接失败。
    /// </summary>
    public class Overlay : MonoBehaviour
    {
        public Overlay(IntPtr ptr) : base(ptr) { }

        private static bool _created;

        private static Texture2D _barBg;
        private static Texture2D _barFill;
        private static Texture2D _dot;

        /// <summary>在游戏已进入场景后创建常驻 UI 对象（幂等）。</summary>
        internal static void EnsureCreated()
        {
            if (_created) return;
            try
            {
                if (GameManager.Instance == null) return;   // 还没进游戏，下一帧再试

                var go = new GameObject("ThornSinTweaksOverlay");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<Overlay>();

                _created = true;
                Plugin.Trace("[ui] Overlay 已创建");
            }
            catch (Exception e)
            {
                _created = true;   // 失败也只尝试一次，避免刷屏
                Plugin.Trace("[ui] Overlay 创建失败: " + e.Message);
            }
        }

        // ---------------- 纹理生成（都在首次使用时惰性创建） ----------------

        /// <summary>1x1 纯色纹理，拉伸成任意矩形用。</summary>
        private static Texture2D MakeSolid(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>圆形软点，用于画环形进度。边缘做了平方衰减，看起来不会太硬。</summary>
        private static Texture2D MakeDot(int size)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float r = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - r + 0.5f;
                    float dy = y - r + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) / r;
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a;
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            t.Apply();
            return t;
        }

        // ---------------- 两种元素 ----------------

        private static void DrawStruggleBar()
        {
            if (_barBg == null) _barBg = MakeSolid(new Color(0f, 0f, 0f, 0.65f));
            if (_barFill == null) _barFill = MakeSolid(new Color(0.95f, 0.25f, 0.35f, 0.95f));

            const float w = 220f, h = 14f;
            float x = (Screen.width - w) * 0.5f;
            float y = Screen.height * 0.72f;

            GUI.DrawTexture(new Rect(x, y, w, h), _barBg);

            float progress = FeatureGetUp.Suppressing
                ? 1f
                : Mathf.Clamp01((float)FeatureGetUp.PressCount / Mathf.Max(1, Plugin.GetUpPresses.Value));

            GUI.DrawTexture(new Rect(x + 1f, y + 1f, (w - 2f) * progress, h - 2f), _barFill);

            string label = "PRESS JUMP  " + (FeatureGetUp.Suppressing ? "OK" : FeatureGetUp.PressCount + "/" + Mathf.Max(1, Plugin.GetUpPresses.Value));
            GUI.Label(new Rect(x, y - 20f, w, 18f), label);
        }

        private static void DrawHoldRing()
        {
            if (_dot == null) _dot = MakeDot(16);

            const int dots = 20;
            const float radius = 26f;
            const float cx = 64f;
            float cy = Screen.height - 64f;
            float progress = FeatureStorySkip.HoldProgress;

            var dim = new Color(1f, 1f, 1f, 0.14f);
            var lit = new Color(1f, 0.46f, 0.36f, 0.95f);

            for (int i = 0; i < dots; i++)
            {
                // 从 12 点方向开始，顺时针排布
                float ang = -Mathf.PI * 0.5f + i * (Mathf.PI * 2f / dots);
                float x = cx + Mathf.Cos(ang) * radius;
                float y = cy + Mathf.Sin(ang) * radius;

                bool on = (i + 1f) / dots <= progress;
                float size = on ? 8.5f : 6.5f;

                GUI.color = on ? lit : dim;
                GUI.DrawTexture(new Rect(x - size * 0.5f, y - size * 0.5f, size, size), _dot);
            }
            GUI.color = Color.white;
        }

        private void OnGUI()
        {
            try
            {
                if (FeatureGetUp.ShouldShowBar()) DrawStruggleBar();
                if (FeatureStorySkip.Holding) DrawHoldRing();
            }
            catch { }
        }
    }
}
