# ThornSin Tweaks — 开发文档

面向「想自己继续改这个 mod」的人。内容包括：环境怎么搭、每个功能为什么这么实现、
游戏内部的哪些符号是可以依赖的、踩过的坑、以及怎么加新功能。

> 版本：1.0.0
> 适用游戏：ThornSin（Unity 2020.3.27f1c1 + IL2CPP）

---

## 1. 这个 mod 做了什么

| # | 功能 | 触发方式 | 视觉反馈 |
|---|---|---|---|
| 1 | 发情状态下倒地也能起身 | 连按跳跃 N 次（默认 5） | 屏幕下方红色进度条 |
| 2 | 发情状态下被抓进战斗 CG 也能逃脱 | 连按跳跃 N 次（默认 5） | 无 |
| 3 | 剧情 CG 跳过 | 长按「确认」键 N 秒（默认 5） | 左下角环形小圈 |

三个功能本质上是同一件事的三种场合：**发情状态在锁住「按跳跃挣脱」这条通路**。
所以实现手法也统一：**在游戏判断之前把发情数值临时改成 0，让游戏自己的逻辑放行，
结束之后再写回原值**。

这一点很重要，因为它决定了整个设计的走向：

- 我们**不自己调 `PlayerCtrl.Jump()`**。实测那样做只有物理位移、姿势仍是倒地（视觉错乱）。
- 我们**不伪造 CG 结束流程**。实测战斗 CG 的出口只有「逃脱 → `HAi.OnDestroy`」，
  自己重放反而会留下脏状态。

---

## 2. 环境与构建

### 2.1 运行时环境（已就位）

```
C:\Gal\ThornSin\
├── winhttp.dll                 ← BepInEx 的注入器（Unity Doorstop）
├── doorstop_config.ini         ← 指定加载 BepInEx\core\BepInEx.Unity.IL2CPP.dll
├── dotnet\                     ← .NET 6.0.7 运行时（186 个文件）
└── BepInEx\
    ├── core\                   ← BepInEx 6.0.0-be.697 + Il2CppInterop + HarmonyX
    ├── interop\                ← 由 IL2CPP 生成的托管代理程序集（110 个，含 Assembly-CSharp.dll）
    ├── unity-libs\             ← Unity 引擎模块
    ├── config\                 ← 配置（本插件会自动生成 local.thornsin.tweaks.cfg）
    └── plugins\                ← 插件放这里
```

这套框架原本被上一个修改器留在 `ThornSin修改器工具箱_v1.0/payload/` 里，已合并回根目录。
**它不是游戏本体文件**，删掉即可完全还原原版（`winhttp.dll` + `doorstop_config.ini` + `BepInEx/` + `dotnet/`）。

### 2.2 编译

```bash
cd C:\Gal\ThornSin\_mods\ThornSinTweaks
dotnet build -c Release
# 产物：bin\Release\ThornSinTweaks.dll
```

**目标框架必须是 `net6.0`。** 宿主是 .NET 6.0.7，用 net8/net10 编译的 dll 加载会失败。

### 2.3 部署

```bash
copy bin\Release\ThornSinTweaks.dll C:\Gal\ThornSin\BepInEx\plugins\ThornSinTweaks\
```

> 游戏运行时该 dll 被占用，**必须先关游戏**才能覆盖。覆盖不了时（`Device or resource busy`）
> 就换个目录名 + 换个 `BepInPlugin` 的 GUID，让新旧两个插件并存，下次启动生效。

### 2.4 引用清单（缺一个就编译不过）

| 程序集 | 用途 |
|---|---|
| `BepInEx.Core` / `BepInEx.Unity.IL2CPP` | 插件基类、配置、IL2CPP 加载器 |
| `0Harmony` | HarmonyX，用来 patch IL2CPP 方法 |
| `Il2CppInterop.Runtime` | `ClassInjector`、`TryCast` |
| `Il2Cppmscorlib` / `Il2CppSystem` / `Il2CppSystem.Core` | **缺这三个必报 CS0012「类型 Object 在未引用的程序集中定义」** |
| `Assembly-CSharp` | 游戏逻辑（`PlayerCtrl` / `GameManager` / `DialogueEvent` …） |
| `UnityEngine.CoreModule` | `GameObject` / `Time` / `Texture2D` / `Mathf` |
| `UnityEngine.IMGUIModule` | `GUI.DrawTexture` / `GUI.Label` |
| `UnityEngine.UI` / `UnityEngine.UIModule` | `EventSystem`（在 `UnityEngine.UI.dll` 里，不在 UIModule） |
| `Unity.InputSystem` | 新输入系统，读按键 |

---

## 3. 代码结构

```
ThornSinTweaks/
├── ThornSinTweaks.csproj
├── README.md                     ← 本文件
└── src/
    ├── Plugin.cs                 入口：配置项、ClassInjector、Harmony 分组挂载、日志
    ├── GameApi.cs                游戏 API 薄封装（状态数组、场景、对话事件）
    ├── InputMap.cs               输入（跳跃 / 确认 / 兜底）
    ├── Patches.cs                Harmony 补丁（3 组）
    ├── FeatureGetUp.cs           功能 1：倒地起身
    ├── FeatureCgEscape.cs        功能 2：战斗 CG 逃脱
    ├── FeatureStorySkip.cs       功能 3：剧情 CG 跳过
    └── Overlay.cs                自绘 UI（进度条 + 小圈）
```

数据流：

```
GameManager.Update (postfix)
  └─ Overlay.EnsureCreated()      第一次进入游戏时才创建常驻 UI 对象
  └─ FeatureGetUp.OnFrame()       倒地边界 / 超时还原
  └─ FeatureStorySkip.OnFrame()   长按计时 / 触发跳过

InputCtrl.GetUpControl (prefix)   ← 游戏处理「按跳跃起身/逃脱」的唯一入口
  └─ if InH() → FeatureCgEscape.OnGetUpControl()
  └─ else     → FeatureCgEscape.OnLeaveH() ; FeatureGetUp.OnGetUpControl()
```

---

## 4. 核心原理与证据

以下结论全部来自运行时探针实测（不是从命名猜的）。

### 4.1 状态系统：不是位掩码，是「编号 → 浮点值」

```
CharacterCtrl.PhysicalState        (CharacterState)
  └─ States                        (MainStates)
      └─ _States : float[]         ← 下标 = 状态编号
```

值的两种含义：

- **计时类**：值是「剩余秒数」，每帧按 **1.0/秒** 递减，归零即失效
- **永久类**：恒为 `1.00`（例如 `衣物破損`）

状态总表来自 `GameManager.stateData.States`（共 25 条），每项字段：
`id / name_id / type / duration / is_debuff / hit_to_remove / menu_only / is_show`。

关键项：

| id | 名称 | type | 默认时长 | 备注 |
|---|---|---|---|---|
| 1 | 衣物破損 | 0 | — | 恒 1.00，永久标记 |
| **2** | **發情** | **2** | **10** | 本 mod 的核心 |
| 8 | 拘束 | 2 | 10 | |

`發情` 就是 **编号 2**，判断方式 `_States[2] > 0`。
怪物攻击造成的发情走 `AddStateDelta(2, duration)`（带时间），实测 10 秒整归零；
其它来源用 `AddState(2)`，会一直挂着。

> 游戏里甚至有一句调试命令字面量：`Utilities.GetPlayer().PhysicalState.AddState(2);`

### 4.2 起身 / 逃脱：同一个输入入口，同一个门

`InputCtrl.GetUpControl()` 每帧调用，是「按跳跃挣脱」的唯一入口。它的行为：

| 场合 | 门 | 实测表现 |
|---|---|---|
| 倒地（未发情） | 无 | 按跳跃 → `PlayerCtrl.Jump()` → 正常起身（有动画） |
| 倒地 + 发情 | **`rut > 0` 时拒绝** | 按跳跃无效；`JumpAble()` 全程返回 `true`（所以门不在跳跃能力上） |
| 被抓（战斗 CG） | **`rut > 0` 时拒绝** | 连按 13 次均无效；`rut = 0` 时按一次同帧 `HAi.OnDestroy` |
| 被抓（`H_PictureTrap02` 陷阱） | 与 rut 无关 | 不需要发情也能逃，本 mod 不介入 |

**关键证据**：`rut = 0` 那一帧会看到 `PlayerCtrl.Jump` 被调用**两次**——
一次来自游戏自己的 `GetUpControl`，一次来自我们。而 `rut > 0` 时只有我们那一次。
这说明游戏内部确实有一道 `rut` 判断。

> 战斗 CG 期间 `rut` 是**冻结**的（游戏改了时间缩放），所以「等它自己归零」根本等不到。

### 4.3 CG 分两种，出口完全不同

**战斗 CG**：在战斗场景里，由 `HAi` 组件驱动。

```
HAi.OnEnable → [VaginaStart / CheckReturnFlag] → ... → [OrgasmEnd / RestrictEnd / VaginaEnd] → HAi.OnDestroy
```

- 出口就是 `HAi.OnDestroy`，**全程不会调用任何 `GameManager.MoveXxx`**
- 逃脱 = 按跳跃 → `GetUpControl` 放行 → `Jump()` → `HAi.OnDestroy`
- `CGCtrl` / `EnteractCGCtrl` 在这类 CG 里数量通常为 0，别去找它们

**剧情 CG**：**独立的 Addressables 场景**，不在战斗场景里。

```
StreamingAssets/aa/StandaloneWindows64/scenestory_scenes_all.bundle
资源路径：Assets/Scenes/StoryRoom/LvStory000..002.unity
运行时场景名：CG000 / LvStory000 / LvShop201 …
```

场景内容（实测 `CG000`）：

```
HCG  : Transform MeshFilter MeshRenderer Animator Spine.SkeletonMecanim CGCtrlSimple DialogueEvent
DialogueCanvas(Clone) : Canvas CanvasScaler GraphicRaycaster
```

- 画面是 **Spine 骨骼动画**，不是视频
- 场景里**没有玩家对象**，所以不能用 `PlayerCtrl` 的输入
- 驱动流程的是 `DialogueEvent`，出口：

```csharp
public DialogueGraph dialogueGraph;
public UnityEvent onEndEvent;      // ← 每个场景自己接线，这就是「出口分支」
public void StartDialogue();
public void EndDialogue();         // ← 调这个就等于「正常结束」
```

`onEndEvent` 接的内容决定了 CG 类型：

- 「回出生点」型 → 接到 `GameManager.MoveToSettlement`，之后 `Settlement` 场景 → `GM.DeadEnd` → 回 `LvHome`
- 「继续流程」型 → 接它自己的下一步

**所以跳过只需要一个入口：`EndDialogue()`**，两类自动走对，不需要判断类型。

> 注意：`GM.MoveToEndCG` 的名字有迷惑性，它是「**进入**结局 CG」，实测在战斗 CG 刚结束、
> 剧情场景还没加载的瞬间被调用，不是「结束 CG」。

---

## 5. 踩过的坑（每条都是实际付出过代价的）

| 坑 | 现象 | 结论 / 解法 |
|---|---|---|
| 「未发生」当成「不可能」 | 我曾据「发情归零后又躺了 4.7 秒」推断「发情不是原因」 | 那 4.7 秒里没人按跳跃。**没有输入不能证明没有能力**。要用主动注入实验，不要靠观察数据推因果 |
| `PatchAll` 是按组中断的 | 一个补丁方法找不到目标，整组后面的补丁全不生效 | 按目标类拆成多个补丁组，逐组 try/catch |
| `DeadEnd()` 不在 `PlayerCtrl` 上 | 报 `Undefined target method` | 它定义在基类 `CharacterCtrl`，`PlayerCtrl` 只是继承 |
| `Load()` 里创建的 GameObject 会被销毁 | 插件加载了，但 `Update()` 一次都不执行 | `Load()` 在首个场景之前运行。要在游戏跑起来后（`GameManager` 存在）再 `AddComponent` |
| 注入的 MonoBehaviour 必须有 `(IntPtr)` 构造 | `AddComponent` 失败 | 见 `Overlay` 的构造函数 |
| IL2CPP 代理上 `GetType().Name` 返回基类名 | 组件类型全打印成 `Component` | 用 `IL2CPP.il2cpp_object_get_class` + `il2cpp_class_get_name` |
| `PlayerInput` 有两个同名类 | 编译报「未包含 actions 的定义」 | `InputCtrl.controls` 是**游戏自己生成的** `PlayerInput`，取键写法是 `controls.Player.Jump` |
| 计数残留 | 明明设 5 下，实测 3 下就触发 | 计数必须在「离开该状态」时**无条件**清零，不能只在「成功触发」分支里清 |
| `onEndEvent` 的监听是运行时才挂的 | 进场景时 `listener=0`，触发时却有 | 判据不能只看进场景那一帧 |
| 普通房间也有 `DialogueEvent` | `LvAdjoining002` 有挂 14 个监听的事件，长按会全部触发 | 加闸：场景里必须有 `DialogueCanvas*` 对象 |
| `EventSystem` 在 `UnityEngine.UI.dll` | 报「不存在类型或命名空间名 EventSystems」 | 引用 `UnityEngine.UI`，不是 `UnityEngine.UIModule` |
| 剧情 CG 场景没有玩家 | 读不到 `inputCtrl`，取不到跳跃动作 | 用 `EventSystem` 的 UI 动作，或直接读设备 |
| 沙箱内无法启动该游戏 | 进程 0xC0000005 崩溃，`tsbx.dll` 出错 | BepInEx 的 .NET 宿主与沙箱注入冲突。这类游戏必须手动启动，agent 代跑会崩 |

---

## 6. 怎么调试

### 6.1 日志

三处：

| 位置 | 内容 |
|---|---|
| `BepInEx\LogOutput.log` | BepInEx 自己的加载日志 + 插件的 `Trace()`（同时输出） |
| `ThornSinTweaks.log`（游戏根目录） | 插件完整流水（含高频细节） |
| `local.thornsin.tweaks.cfg` | `BepInEx\config\` 下，改参数不用重新编译 |

启动后先确认这两行：

```
[BOOT] patch group OK: Patch_GameManagerUpdate
[BOOT] patched(3): GameManager.Update, InputCtrl.GetUpControl, PlayerCtrl.OnStateRemove
```

`patched(N)` 少了就说明补丁没挂上，看前面的 `patch group FAILED`。

### 6.2 用探针抓数据（推荐做法）

改这个 mod 最有效的方法不是读反编译，而是**写探针打日志**。仓库外的
`_mods\ThornSinCG2` 就是一个只读记录器示例：它 patch 了 24 个方法，把每次调用
连同现场（`hai`/`cgc`/`ent` 数量、`inH`、`Hobject`、`hDoneEnemy`）打出来。

新建探针的套路：

1. 从 `Assembly-CSharp` 里找候选方法（先用 Il2CppDumper 生成 `dump.cs`）
2. `[HarmonyPrefix]` 里打印 `Time.time` + 你关心的字段
3. 高频方法要节流（同一个 tag 0.1~1 秒一次），否则日志会爆
4. 让玩家复现一次，读日志

### 6.3 调试记录器（可选，默认不加载）

`_mods\ThornSinCG2\` 是一个**独立的只读记录器**，不属于本 mod 的功能，用于排障。

- 源码：`_mods\ThornSinCG2\CgRecorder.cs`、`CgScene.cs`
- 产物：`_mods\ThornSinCG2\deploy\ThornSinCG2.dll`
- **默认不启用**：它现在不在 `BepInEx\plugins\` 里

它 patch 了 24 个方法，输出包括：

| 前缀 | 内容 |
|---|---|
| `[cg]` | `HAi` 生命周期、各阶段、`GM.*` 出口调用、`CGCtrl`/`EnteractCGCtrl` 数量变化、2 秒一次心跳 |
| `[cg] GETUP in H` | H 中按下跳跃的现场（含 `rut` 值），用来定位输入被拦在哪一层 |
| `[scene] ACTIVE` | 场景切换，附带根对象与**真实组件类名**（走 `il2cpp_class_get_name`，不是 `GetType()`） |

**启用方式**：把 `deploy\ThornSinCG2.dll` 拷进 `BepInEx\plugins\` 下任意子目录，重启游戏，日志写到游戏根目录 `ThornSinCG2.log`。

**停用**：删掉那个目录即可。

> 注意它有每帧 `FindObjectsOfType` 轮询开销，**不建议长期挂着**。

### 6.4 生成符号表（dump.cs）

```bash
# Il2CppDumper 6.7.46，只需要两个输入文件
Il2CppDumper.exe GameAssembly.dll ThornSin_Data\il2cpp_data\Metadata\global-metadata.dat <输出目录>
```

产出 `dump.cs`（约 18MB）：类名、字段偏移、方法列表、RVA。
本游戏 metadata 版本 27（转储时识别为 27.1）。

> 快速查符号的土办法：`global-metadata.dat` 里标识符是连续拼接的文本，
> 用 `grep -a -o` 加上下文即可粗略搜索，适合先定位再精确转储。

---

## 7. 自己加新功能

### 7.1 模板

```csharp
internal static class FeatureXxx
{
    internal static void OnFrame() { /* 由 GameManager.Update 补丁驱动 */ }

    internal static void OnGetUpControl() { /* 由 InputCtrl.GetUpControl 前缀驱动 */ }
}
```

然后在 `Patches.cs` 的对应 postfix/prefix 里加一行调用，并在 `README` 的功能表里补一行。

### 7.2 该往哪儿挂

| 需求类型 | 挂载点 |
|---|---|
| 需要每帧跑 | `GameManager.Update` 的 postfix |
| 输入相关（跳跃/挣脱） | `InputCtrl.GetUpControl` 的 prefix |
| 战斗 CG 相关 | `HAi` 的 `OnEnable` / `OnDestroy` / 各阶段方法 |
| 剧情 CG 相关 | `DialogueEvent.endDialogue` / `onEndEvent` |
| 状态变化 | `PlayerCtrl.OnStateAdd` / `OnStateRemove`（参数是状态 id） |
| 场景变化 | `GameManager.Update` 里轮询 `SceneManager.GetActiveScene().name` |

### 7.3 状态读写

```csharp
GameApi.RutValue();               // 读发情剩余秒数
GameApi.WriteRut(0f);             // 直接写（不会触发 OnStateRemove，副作用最小）
GameApi.IsDown();                 // 倒地
GameApi.InH();                    // 被抓 / H 流程中
```

要加新状态，把 `GameApi.StateRut` 换成对应 id 即可；id 从 `stateData.States` 里按名称查。

### 7.4 加参数

在 `Plugin.Load()` 里 `Cfg.Bind(...)` 一个 `ConfigEntry<T>`，功能代码里读 `.Value`。
配置会自动出现在 `BepInEx\config\local.thornsin.tweaks.cfg`，改完重启游戏生效。

---

## 8. 已知限制

1. **发情在压制期间会「暂停」流逝**（值被写成 0，游戏不再递减），起身/逃脱后写回的是按下最后一击那一刻的值。
   等价于「挣扎期间不吃发情时间」。如果想改成按真实时间扣除，在 `Restore()` 里按 `Time.time - _suppressStart` 减一下即可。
2. **`onEndEvent` 的具体接线看不到**。IL2CPP 这侧 `GetPersistentTarget/MethodName` 拿不到，
   日志里显示 `[?.?]`，只能拿到监听数量。
3. **`H_PictureTrap02` 这类陷阱型 CG 没有专门处理**：它不需要发情也能逃，本 mod 不介入。
4. **剧情 CG 的跳过依赖 `DialogueCanvas` 命名**。如果某类 CG 不用这个 prefab，跳过会失效——
   届时把 `GameApi.HasDialogueCanvas()` 改成按 `DialogueUI` 组件判断即可。
5. **没有做游戏内 UI 设置界面**，参数只能改 cfg 文件。

---

## 9. 版本记录

| 版本 | 内容 |
|---|---|
| 1.0.0 | 三个功能定型；参数配置化；代码模块化 + 注释；开发文档 |
| 0.8.x | 剧情 CG 跳过（`EndDialogue`）、长按 5 秒、确认键、`DialogueCanvas` 闸、左下角小圈 |
| 0.7.x | 战斗 CG 逃脱（压制 rut）、5 连按、计数残留修复 |
| 0.6.0 | 倒地起身正式版（压制 rut + 写回、进度条） |
| 0.1–0.5 | 探针阶段：状态表、倒地窗口、CG 生命周期、输入路径定位 |
