#if UNITY_EDITOR
using Combat;
using Core;
using Enemy;
using Enemy.Influence;
using Enemy.Navigation;
using Interaction;
using Loot;
using Model;
using Role;
using View;
using Role.Controllers;
using Role.Core;
using Role.Input;
using Role.Interaction;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace EditorTools
{
    /// <summary>
    /// 场景自检工具（P0：AI 自检闭环 · 第 2 项）
    ///
    /// 背景：Unity 工程里「编译通过 ≠ 能跑」。场景/配置类错误（管理器不在场景、
    /// 组件没挂、SerializeField 引用没赋值）藏在 .unity/.prefab 文件里，纯看代码
    /// 发现不了，只能开编辑器人肉检查。本工具让 Unity 无头模式自动完成这些检查，
    /// 结果写文件，AI 读文件形成「盲写代码 → 自检 → 修复 → 再自检」闭环。
    ///
    /// 用法：
    ///   1. 编辑器菜单：Tools/自检/场景自检（当前打开的场景会被覆盖，先保存）
    ///   2. 命令行（推荐，配合 Tools/run_check.ps1）：
    ///      Unity.exe -batchmode -nographics -quit -projectPath <工程> \
    ///               -executeMethod EditorTools.SceneAudit.RunFromCommandLine \
    ///               -logFile <unity自身日志>
    ///
    /// 结果文件：默认 %TEMP%/unity_scene_audit.log
    ///   - 逐场景逐检查项输出 [PASS]/[FAIL]
    ///   - 末尾 SCENE_AUDIT_RESULT: PASS / FAIL（脚本/外部以此判断）
    ///   - 可用环境变量覆盖：SCENE_AUDIT_LOG（日志路径）、SCENE_AUDIT_SCENE（只查指定场景）
    ///
    /// 扩展：新增检查项 = 调用 RegisterChecker(name, fn)（见 RegisterDefaultCheckers 示例）。
    /// </summary>
    public static class SceneAudit
    {
        public const string ResultMarkerPass = "SCENE_AUDIT_RESULT: PASS";
        public const string ResultMarkerFail = "SCENE_AUDIT_RESULT: FAIL";

        private const string DefaultLogFileName = "unity_scene_audit.log";
        private const string SceneEnvVar = "SCENE_AUDIT_SCENE";  // 可选：只自检指定场景
        private const string LogEnvVar = "SCENE_AUDIT_LOG";      // 可选：覆盖结果日志路径

        /// <summary> 结果日志路径（静态构造时解析，支持环境变量覆盖）</summary>
        public static string ResultLogPath { get; private set; }

        // ── 检查器定义 ────────────────────────────────────────────

        public sealed class CheckResult
        {
            public bool Pass;
            public string Message;
            public CheckResult(bool pass, string message) { Pass = pass; Message = message; }
        }

        public delegate CheckResult SceneChecker();

        private sealed class CheckDef
        {
            public string Name;
            public SceneChecker Run;
        }

        private static readonly List<CheckDef> Checkers = new List<CheckDef>();

        static SceneAudit()
        {
            string envLog = Environment.GetEnvironmentVariable(LogEnvVar);
            ResultLogPath = string.IsNullOrEmpty(envLog)
                ? Path.Combine(Path.GetTempPath(), DefaultLogFileName)
                : envLog;

            RegisterDefaultCheckers();
        }

        /// <summary>
        /// 注册自定义检查器（扩展点：新增检查项 = 调用本方法并注册一个返回 CheckResult 的委托）
        /// </summary>
        public static void RegisterChecker(string name, SceneChecker checker)
        {
            if (string.IsNullOrEmpty(name) || checker == null) return;
            Checkers.Add(new CheckDef { Name = name, Run = checker });
        }

        // ── 入口 ──────────────────────────────────────────────────

        [MenuItem("Tools/自检/场景自检", false, 1)]
        public static void RunFromMenu()
        {
            // 菜单模式会切换当前场景，先让用户保存未保存的修改（批处理模式此调用恒返回 true）
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            bool pass = RunAllChecksAndReport();
            Debug.Log(pass
                ? $"[SceneAudit] 自检全部通过，结果文件：{ResultLogPath}"
                : $"[SceneAudit] 存在未通过项，详见：{ResultLogPath}");
        }

        /// <summary>
        /// 命令行入口（-executeMethod）。跑完按结果退出：0=通过，1=存在失败项。
        /// 注意：本方法仅用于批处理，不要在菜单里调用（会直接关闭编辑器）。
        /// </summary>
        public static void RunFromCommandLine()
        {
            bool pass = RunAllChecksAndReport();
            EditorApplication.Exit(pass ? 0 : 1);
        }

        // ── 主流程 ────────────────────────────────────────────────

        private static bool RunAllChecksAndReport()
        {
            var sb = new StringBuilder();
            int totalPass = 0;
            int totalFail = 0;
            List<string> targetScenes = GetTargetScenes();
            if (targetScenes.Count == 0)
            {
                totalFail++;
                sb.AppendLine("[FAIL] 目标场景: 未找到可自检场景（检查 SCENE_AUDIT_SCENE、Build Settings 或 Assets/Scenes）");
            }

            foreach (string scenePath in targetScenes)
            {
                sb.AppendLine($"=== Scene: {scenePath} ===");

                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);

                foreach (CheckDef def in Checkers)
                {
                    CheckResult result;
                    try
                    {
                        result = def.Run();
                    }
                    catch (Exception e)
                    {
                        // 检查器自身异常也记为 FAIL，防止单点异常中断整个自检
                        result = new CheckResult(false, "检查器异常: " + e.Message);
                    }

                    if (result.Pass)
                    {
                        totalPass++;
                        sb.AppendLine($"[PASS] {def.Name}: {result.Message}");
                    }
                    else
                    {
                        totalFail++;
                        sb.AppendLine($"[FAIL] {def.Name}: {result.Message}");
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine($"TOTAL: pass={totalPass} fail={totalFail}");
            sb.AppendLine(totalFail == 0 ? ResultMarkerPass : ResultMarkerFail);

            File.WriteAllText(ResultLogPath, sb.ToString(), Encoding.UTF8);
            Debug.Log($"[SceneAudit] 自检完成 pass={totalPass} fail={totalFail}，结果文件：{ResultLogPath}");
            return totalFail == 0;
        }

        /// <summary>
        /// 目标场景选择：SCENE_AUDIT_SCENE 环境变量 > Build Settings 启用的场景 > Assets/Scenes 兜底
        /// </summary>
        private static List<string> GetTargetScenes()
        {
            var list = new List<string>();

            string envScene = Environment.GetEnvironmentVariable(SceneEnvVar);
            if (!string.IsNullOrEmpty(envScene))
            {
                if (File.Exists(envScene)) list.Add(envScene);
                else Debug.LogError($"[SceneAudit] SCENE_AUDIT_SCENE 指定的场景不存在：{envScene}");
                return list;
            }

            EditorBuildSettingsScene[] buildScenes = EditorBuildSettings.scenes;
            if (buildScenes != null && buildScenes.Length > 0)
            {
                foreach (EditorBuildSettingsScene s in buildScenes)
                {
                    if (s.enabled && File.Exists(s.path)) list.Add(s.path);
                }
            }
            if (list.Count > 0) return list;

            const string sceneRoot = "Assets/Scenes";
            if (Directory.Exists(sceneRoot))
            {
                foreach (string f in Directory.GetFiles(sceneRoot, "*.unity", SearchOption.AllDirectories))
                    list.Add(f.Replace('\\', '/'));
            }
            return list;
        }

        // ── 默认检查器（与当前工程实际配置对齐）──────────────────────
        //
        // 下面每一项对应一个「编译能过但运行必炸/功能缺失」的坑。
        // 新增检查：写一个返回 CheckResult 的方法，然后在 RegisterDefaultCheckers 里
        // RegisterChecker("名字", 方法) 一行注册。

        private static void RegisterDefaultCheckers()
        {
            RegisterChecker("GameRoot 存在", CheckGameRoot);
            RegisterChecker("SqliteManager 存在", CheckSqliteManager);
            RegisterChecker("PlayerInputProvider 存在", CheckPlayerInputProvider);
            RegisterChecker("InteractionDetector 存在", CheckInteractionDetector);
            RegisterChecker("BagView 引用完整", CheckBagViewRefs);
            RegisterChecker("CraftView 引用完整", CheckCraftViewRefs);
            RegisterChecker("ToastView 存在", CheckToastView);
            RegisterChecker("CameraFollow 引用完整", CheckCameraFollow);
            RegisterChecker("准星 MVC 配置", CheckCrosshairMvc);
            RegisterChecker("武器多插槽配置", CheckWeaponSocketConfiguration);
            RegisterChecker("远程瞄准与枪口配置", CheckRangedAimConfiguration);
            RegisterChecker("角色输入与动画桥接", CheckCharacterPresentation);
            RegisterChecker("敌人 AI 组件完整", CheckEnemyAI);
            RegisterChecker("敌人掉落配置", CheckEnemyLoot);
            RegisterChecker("任务系统配置", CheckQuestSystem);
            RegisterChecker("A* 导航网格配置", CheckEnemyNavigationGrid);
            RegisterChecker("敌人性能埋点配置", CheckEnemyProfilerMarkers);
        }

        /// <summary>
        /// 性能埋点（10-14 批次）：`EnemyProfilerMarkers` 的 5 个 marker 名字是给 Profiler 窗口
        /// 搜索用的契约，且必须真的在对应位置用 Auto() 采样。改名或漏埋只能等到你跑 Profiler
        /// 时才发现，这里用源码静态检查提前挡住。
        /// 注意：无头（-batchmode -nographics）下开 Profiler.enabled 会让编辑器 SIGSEGV，
        /// 所以运行期不做采样，只做静态检查。
        /// </summary>
        private static CheckResult CheckEnemyProfilerMarkers()
        {
            string root = Directory.GetParent(Application.dataPath).FullName;

            // marker 名 → 必须使用它 Auto() 采样的文件
            string[,] expected =
            {
                { "Enemy.Brain.Tick", "Assets/Scripts/Enemy/EnemyBrain.cs", "BrainTick" },
                { "Enemy.Navigation.Repath", "Assets/Scripts/Enemy/Navigation/GridAStarNavigation.cs", "PathRebuild" },
                { "Enemy.Avoidance.NeighborQuery", "Assets/Scripts/Enemy/Navigation/ContextSteeringAvoidance.cs", "AvoidanceNeighborQuery" },
                { "Enemy.Avoidance.ObstacleQuery", "Assets/Scripts/Enemy/Navigation/ContextSteeringAvoidance.cs", "AvoidanceObstacleQuery" },
                { "Enemy.Influence.Refresh", "Assets/Scripts/Enemy/Influence/EnemyInfluenceMap.cs", "InfluenceRefresh" }
            };

            string markerSource = ReadProjectFile(root, "Assets/Scripts/Enemy/EnemyProfilerMarkers.cs");
            if (markerSource == null)
                return new CheckResult(false, "找不到 Assets/Scripts/Enemy/EnemyProfilerMarkers.cs（性能埋点缺失）");

            List<string> missing = new List<string>();
            for (int i = 0; i < expected.GetLength(0); i++)
            {
                string markerName = expected[i, 0];
                string file = expected[i, 1];
                string field = expected[i, 2];

                // 1. 埋点声明：名字必须与契约一字不差
                string declaration = "new ProfilerMarker(\"" + markerName + "\")";
                if (!markerSource.Contains(declaration))
                {
                    missing.Add(markerName + "(声明)");
                    continue;
                }

                // 2. 采样点：对应文件里必须有 EnemyProfilerMarkers.<字段>.Auto()
                string source = ReadProjectFile(root, file);
                if (source == null || !source.Contains("EnemyProfilerMarkers." + field + ".Auto()"))
                    missing.Add(markerName + "(未采样于 " + Path.GetFileName(file) + ")");
            }

            return missing.Count == 0
                ? new CheckResult(true, "5 个 EnemyProfilerMarkers 均已声明并采样（Profiler 可按名搜索）")
                : new CheckResult(false, "性能埋点缺失: " + string.Join("，", missing.ToArray()));
        }

        private static string ReadProjectFile(string root, string relativePath)
        {
            try
            {
                string full = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(full) ? File.ReadAllText(full, Encoding.UTF8) : null;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[SceneAudit] 读取源码失败 " + relativePath + ": " + exception.Message);
                return null;
            }
        }

        /// <summary> 启动入口：GameRoot 缺失 = 无任何模块初始化 </summary>
        private static CheckResult CheckGameRoot()
        {
            bool found = UnityEngine.Object.FindObjectOfType<GameRoot>(true) != null;
            return new CheckResult(found, found ? "场景中存在 GameRoot" : "场景中缺少 GameRoot（启动入口缺失，整局不可玩）");
        }

        /// <summary> 数据库：SqliteManager 缺失时 GameRoot 直接 LogError 中止启动 </summary>
        private static CheckResult CheckSqliteManager()
        {
            // 编辑模式下 Awake 未执行，静态单例 Instance 为 null，必须用场景搜索
            bool found = UnityEngine.Object.FindObjectOfType<SqliteManager>(true) != null;
            return new CheckResult(found, found ? "场景中存在 SqliteManager" : "场景中缺少 SqliteManager（数据库无法初始化，GameRoot 中止启动）");
        }

        /// <summary> 输入桥：PlayerInputProvider 缺失 = UI 快捷键与相机旋转全部不可用 </summary>
        private static CheckResult CheckPlayerInputProvider()
        {
            bool found = UnityEngine.Object.FindObjectOfType<PlayerInputProvider>(true) != null;
            return new CheckResult(found, found ? "场景中存在 PlayerInputProvider" : "场景中缺少 PlayerInputProvider（UI 快捷键与相机旋转不可用）");
        }

        /// <summary> 交互检测器：缺失时靠近可交互物无提示、按 E 无反应，且不报错（静默失效） </summary>
        private static CheckResult CheckInteractionDetector()
        {
            bool found = UnityEngine.Object.FindObjectOfType<InteractionDetector>(true) != null;
            return new CheckResult(found, found
                ? "场景中存在 InteractionDetector"
                : "场景中缺少 InteractionDetector（靠近可交互物无提示、按 E 无反应，且不报错，属于静默失效）");
        }

        /// <summary> 背包面板：slotPrefab/gridParent 缺失 = 格子无法生成（LogError） </summary>
        private static CheckResult CheckBagViewRefs()
        {
            BagView bag = UnityEngine.Object.FindObjectOfType<BagView>(true);
            if (bag == null) return new CheckResult(false, "场景中缺少 BagView（背包面板不可用）");

            // capacityText 缺失只影响容量文本显示（代码有判空降级），一并检查方便发现
            string[] required = { "slotPrefab", "gridParent", "capacityText" };
            return CheckSerializedRefs(bag, required, null);
        }

        /// <summary> 制作面板：必填引用缺失 = 对应功能 LogError / 按钮点击无效 </summary>
        private static CheckResult CheckCraftViewRefs()
        {
            CraftView craft = UnityEngine.Object.FindObjectOfType<CraftView>(true);
            if (craft == null) return new CheckResult(false, "场景中缺少 CraftView（制作面板不可用）");

            // 必填：缺失会 LogError 或按钮失效
            string[] required = { "recipeItemPrefab", "recipeListParent", "materialItemPrefab", "materialContainer", "minusBtn", "plusBtn", "craftBtn" };
            // 次要：代码有判空降级，缺失不崩，只影响显示
            string[] optional = { "resultIconImg", "itemNameText", "ownCountText", "descText", "craftCountText" };
            return CheckSerializedRefs(craft, required, optional);
        }

        /// <summary> 全局浮动提示：缺失时业务仍运行，但玩家看不到失败原因 </summary>
        private static CheckResult CheckToastView()
        {
            bool found = UnityEngine.Object.FindObjectOfType<ToastView>(true) != null;
            return new CheckResult(found, found ? "场景中存在 ToastView" : "场景中缺少 ToastView（全局浮动提示不可见）");
        }

        /// <summary> 相机跟随：target 未赋值 = 相机不跟随（代码直接 return） </summary>
        private static CheckResult CheckCameraFollow()
        {
            CameraFollow cam = UnityEngine.Object.FindObjectOfType<CameraFollow>(true);
            if (cam == null) return new CheckResult(false, "场景中缺少 CameraFollow（应挂在主相机上）");

            var so = new SerializedObject(cam);
            if (GetRef(so, "target") == null)
                return new CheckResult(false, "CameraFollow.target 未赋值（相机不跟随角色）");
            return new CheckResult(true, "CameraFollow 存在且 target 已赋值");
        }

        /// <summary> 准星必须唯一、居中、不拦截射线，并与唯一玩家和主相机共享同一目标。 </summary>
        private static CheckResult CheckCrosshairMvc()
        {
            var issues = new List<string>();
            CrosshairView[] views = UnityEngine.Object.FindObjectsOfType<CrosshairView>(true);
            if (views.Length != 1)
            {
                issues.Add($"场景应有且仅有 1 个 CrosshairView，当前={views.Length}");
            }
            else
            {
                CrosshairView view = views[0];
                var viewObject = new SerializedObject(view);
                Graphic graphic = GetRef(viewObject, "crosshairGraphic") as Graphic;
                if (!view.enabled || !view.gameObject.activeInHierarchy)
                    issues.Add($"{view.name}: CrosshairView 未启用");
                if (graphic == null)
                    issues.Add($"{view.name}: crosshairGraphic 未赋值");
                else
                {
                    if (graphic.raycastTarget)
                        issues.Add($"{view.name}: Graphic.raycastTarget 必须关闭，避免准星挡屏幕输入");
                    RectTransform rect = graphic.rectTransform;
                    if (rect.anchorMin != new Vector2(0.5f, 0.5f)
                        || rect.anchorMax != new Vector2(0.5f, 0.5f)
                        || rect.pivot != new Vector2(0.5f, 0.5f)
                        || rect.anchoredPosition.sqrMagnitude > 0.01f)
                    {
                        issues.Add($"{view.name}: 准星 RectTransform 必须锚定屏幕中心且 Anchored Position 为 0");
                    }
                }
                Canvas canvas = view.GetComponentInParent<Canvas>(true);
                if (canvas == null)
                {
                    issues.Add($"{view.name}: 层级中缺少 Canvas");
                }
                else if (canvas.renderMode == RenderMode.ScreenSpaceCamera)
                {
                    if (canvas.worldCamera == null || canvas.worldCamera != Camera.main)
                        issues.Add($"{view.name}: Screen Space Camera Canvas 必须使用主相机");
                }
                else if (canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                {
                    issues.Add($"{view.name}: 准星 Canvas 必须使用 Screen Space Overlay 或 Screen Space Camera");
                }
            }

            CharacterRoot player = FindUniqueActivePlayer(issues);
            if (player != null && player.GetComponentInChildren<EquipmentController>(true) == null)
                issues.Add($"{player.name}: 玩家缺少 EquipmentController，无法判定远程武器瞄准状态");

            Camera mainCamera = Camera.main;
            if (mainCamera == null)
            {
                issues.Add("场景缺少带 MainCamera Tag 的相机");
            }
            else
            {
                CameraFollow follow = mainCamera.GetComponent<CameraFollow>();
                if (follow == null)
                {
                    issues.Add($"{mainCamera.name}: 主相机缺少 CameraFollow");
                }
                else if (player != null)
                {
                    Transform target = GetRef(new SerializedObject(follow), "target") as Transform;
                    CharacterRoot targetRoot = ResolveCharacterRoot(target);
                    if (targetRoot != player)
                        issues.Add($"{mainCamera.name}: CameraFollow.target 未指向唯一玩家 {player.name}");
                }
            }

            return issues.Count == 0
                ? new CheckResult(true, "唯一玩家、主相机与居中准星配置一致，且准星不拦截 UI 射线")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 校验玩家右手/左手/背挂/左右腰五个插槽引用与近战双刀模型引用配置。 </summary>
        private static CheckResult CheckWeaponSocketConfiguration()
        {
            var issues = new List<string>();
            CharacterRoot player = FindUniqueActivePlayer(issues);
            if (player == null)
                return new CheckResult(false, string.Join("；", issues));

            CharacterAnimationController presentation =
                player.GetComponentInChildren<CharacterAnimationController>(true);
            EquipmentController equipment =
                player.GetComponentInChildren<EquipmentController>(true);
            if (presentation == null)
            {
                issues.Add($"{player.name}: 缺少 CharacterAnimationController，无法接管武器插槽");
                return new CheckResult(false, string.Join("；", issues));
            }

            SerializedObject so = new SerializedObject(presentation);
            Transform rightHand = GetRef(so, "rightHandAttachPoint") as Transform;
            Transform leftHand = GetRef(so, "leftHandAttachPoint") as Transform;
            Transform back = GetRef(so, "backAttachPoint") as Transform;
            Transform waistRight = GetRef(so, "waistRightAttachPoint") as Transform;
            Transform waistLeft = GetRef(so, "waistLeftAttachPoint") as Transform;
            Transform knifeRight = GetRef(so, "meleeKnifeRight") as Transform;
            Transform knifeLeft = GetRef(so, "meleeKnifeLeft") as Transform;
            Transform equipmentHand = equipment == null
                ? null
                : GetRef(new SerializedObject(equipment), "rightHandAttachPoint") as Transform;

            if (rightHand == null)
                issues.Add($"{player.name}: 表现层未配置右手插槽");
            if (leftHand == null)
                issues.Add($"{player.name}: 表现层未配置左手插槽");
            if (back == null)
                issues.Add($"{player.name}: 表现层未配置背挂插槽");
            if (waistRight == null)
                issues.Add($"{player.name}: 表现层未配置右腰插槽");
            if (waistLeft == null)
                issues.Add($"{player.name}: 表现层未配置左腰插槽");
            // add_weapon_r/l 会被近战动画驱动，枪械动画集不驱动它们，切枪后刀会留在最后一帧的手部位置
            if (waistRight != null && waistRight.name.StartsWith("add_weapon"))
                issues.Add($"{player.name}: 右腰插槽不能指向动画驱动节点 {waistRight.name}，应使用静态插槽 Waist_R_Socket");
            if (waistLeft != null && waistLeft.name.StartsWith("add_weapon"))
                issues.Add($"{player.name}: 左腰插槽不能指向动画驱动节点 {waistLeft.name}，应使用静态插槽 Waist_L_Socket");
            if (knifeRight == null)
                issues.Add($"{player.name}: 表现层未配置右刀模型引用");
            if (knifeLeft == null)
                issues.Add($"{player.name}: 表现层未配置左刀模型引用");
            if (rightHand != null && equipmentHand != null && rightHand != equipmentHand)
                issues.Add($"{player.name}: 表现层右手插槽与 EquipmentController 右手挂点不一致");

            // 五个插槽必须两两不同，避免刀/枪共用落点互相覆盖
            Transform[] sockets = { rightHand, leftHand, back, waistRight, waistLeft };
            string[] socketNames = { "右手", "左手", "背挂", "右腰", "左腰" };
            for (int i = 0; i < sockets.Length; i++)
            {
                for (int j = i + 1; j < sockets.Length; j++)
                {
                    if (sockets[i] != null && sockets[i] == sockets[j])
                        issues.Add($"{player.name}: {socketNames[i]}插槽与{socketNames[j]}插槽不能指向同一物体");
                }
            }

            return issues.Count == 0
                ? new CheckResult(true, "玩家右手/左手/背挂/左右腰插槽与双刀模型引用配置有效")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 校验玩家瞄准相机、武器挂点和全部远程 WeaponConfig 的枪口/阻挡层配置。 </summary>
        private static CheckResult CheckRangedAimConfiguration()
        {
            var issues = new List<string>();
            Camera mainCamera = Camera.main;
            if (mainCamera == null)
            {
                issues.Add("场景缺少带 MainCamera Tag 的瞄准相机");
            }
            else if (mainCamera.rect != new Rect(0f, 0f, 1f, 1f))
            {
                issues.Add($"{mainCamera.name}: Camera.rect 必须覆盖完整 Viewport，才能与屏幕中心准星一致");
            }

            PlayerInputProvider[] inputProviders =
                UnityEngine.Object.FindObjectsOfType<PlayerInputProvider>(true);
            if (inputProviders.Length != 1)
            {
                issues.Add($"场景应有且仅有 1 个 PlayerInputProvider，当前={inputProviders.Length}");
            }
            else if (mainCamera != null)
            {
                Camera configuredCamera = GetRef(new SerializedObject(inputProviders[0]), "aimCamera") as Camera;
                if (configuredCamera != mainCamera)
                    issues.Add($"{inputProviders[0].name}: Aim Camera 必须显式指向主相机");
            }

            CharacterRoot player = FindUniqueActivePlayer(issues);
            if (player != null)
            {
                CharacterAnimationController presentation =
                    player.GetComponentInChildren<CharacterAnimationController>(true);
                EquipmentController equipment = player.GetComponentInChildren<EquipmentController>(true);
                Transform presentationAttach = presentation == null
                    ? null
                    : GetRef(new SerializedObject(presentation), "rightHandAttachPoint") as Transform;
                Transform equipmentAttach = equipment == null
                    ? null
                    : GetRef(new SerializedObject(equipment), "rightHandAttachPoint") as Transform;
                if (presentation == null)
                    issues.Add($"{player.name}: 缺少 CharacterAnimationController，无法缓存枪口");
                if (presentationAttach == null && equipmentAttach == null)
                    issues.Add($"{player.name}: 武器表现层与 EquipmentController 均未配置右手挂点");
            }

            string[] guids = AssetDatabase.FindAssets("t:WeaponConfig");
            int rangedCount = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                WeaponConfig weapon = AssetDatabase.LoadAssetAtPath<WeaponConfig>(path);
                if (weapon == null || weapon.type != WeaponType.Ranged) continue;

                rangedCount++;
                ValidateRangedWeaponAsset(weapon, path, issues);
            }
            if (rangedCount == 0)
                issues.Add("工程中未找到远程 WeaponConfig，无法验证枪口与弹道配置");

            return issues.Count == 0
                ? new CheckResult(true, $"瞄准相机、玩家武器挂点和 {rangedCount} 个远程武器配置有效")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 校验单个远程武器资产的射程、层掩码、模型和枪口路径。 </summary>
        private static void ValidateRangedWeaponAsset(
            WeaponConfig weapon,
            string assetPath,
            List<string> issues)
        {
            string label = string.IsNullOrEmpty(assetPath) ? weapon.name : assetPath;
            if (weapon.range <= 0f)
                issues.Add($"{label}: range 必须 > 0");
            if (weapon.hitMask.value == 0)
                issues.Add($"{label}: hitMask 为空");
            if (weapon.obstructionMask.value == 0)
                issues.Add($"{label}: obstructionMask 为空，墙体不会阻挡弹道");
            if (weapon.muzzleClearanceRadius <= 0f)
                issues.Add($"{label}: muzzleClearanceRadius 必须 > 0，否则枪口穿墙时仍会开火");
            if (weapon.fallbackMuzzleHeight <= 0f)
                issues.Add($"{label}: fallbackMuzzleHeight 必须 > 0，确保缺失枪口时不会从角色脚底起射");
            if (weapon.modelPrefab == null)
            {
                issues.Add($"{label}: modelPrefab 未配置，无法提供真实枪口");
                return;
            }
            if (string.IsNullOrWhiteSpace(weapon.muzzleNodePath))
            {
                issues.Add($"{label}: muzzleNodePath 为空");
                return;
            }
            if (weapon.modelPrefab.transform.Find(weapon.muzzleNodePath) == null)
                issues.Add($"{label}: 模型中找不到枪口路径 {weapon.muzzleNodePath}");
        }

        /// <summary> 查找唯一启用的玩家角色；编辑模式按序列化身份判定，避免依赖未执行的 Awake。 </summary>
        private static CharacterRoot FindUniqueActivePlayer(List<string> issues)
        {
            CharacterRoot[] roots = UnityEngine.Object.FindObjectsOfType<CharacterRoot>(true);
            CharacterRoot player = null;
            int playerCount = 0;
            for (int i = 0; i < roots.Length; i++)
            {
                CharacterRoot root = roots[i];
                if (root == null || !root.gameObject.activeInHierarchy) continue;

                SerializedProperty controlled = new SerializedObject(root).FindProperty("isPlayerControlled");
                if (controlled == null || !controlled.boolValue) continue;
                if (root.GetComponentInChildren<IAIInputProvider>(true) != null) continue;

                player = root;
                playerCount++;
            }

            if (playerCount != 1)
            {
                issues.Add($"场景应有且仅有 1 个启用的玩家 CharacterRoot，当前={playerCount}");
                return null;
            }

            return player;
        }

        /// <summary> 从相机目标根、父级或子级解析角色根，保持与 CameraFollow 的运行时规则一致。 </summary>
        private static CharacterRoot ResolveCharacterRoot(Transform target)
        {
            if (target == null) return null;
            CharacterRoot root = target.GetComponentInParent<CharacterRoot>();
            return root != null ? root : target.GetComponentInChildren<CharacterRoot>(true);
        }

        /// <summary> 角色必须有唯一输入源；启用表现层时必须能找到 Animator 与角色根 </summary>
        private static CheckResult CheckCharacterPresentation()
        {
            CharacterRoot[] roots = UnityEngine.Object.FindObjectsOfType<CharacterRoot>(true);
            var issues = new List<string>();
            for (int i = 0; i < roots.Length; i++)
            {
                CharacterRoot root = roots[i];
                MonoBehaviour[] components = root.GetComponentsInChildren<MonoBehaviour>(true);
                int inputCount = 0;
                for (int j = 0; j < components.Length; j++)
                {
                    if (components[j] is IInputProvider) inputCount++;
                }

                var rootSo = new SerializedObject(root);
                UnityEngine.Object explicitInput = GetRef(rootSo, "inputProviderSource");
                if (inputCount == 0)
                    issues.Add($"{root.name}: 缺少 IInputProvider");
                else if (inputCount > 1 && explicitInput == null)
                    issues.Add($"{root.name}: 有 {inputCount} 个 IInputProvider，必须显式指定 Input Provider Source");
                else if (explicitInput != null && !(explicitInput is IInputProvider))
                    issues.Add($"{root.name}: Input Provider Source 未实现 IInputProvider");

                CharacterAnimationController presentation =
                    root.GetComponentInChildren<CharacterAnimationController>(true);
                Animator animator = root.GetComponentInChildren<Animator>(true);
                if (presentation == null)
                {
                    issues.Add($"{root.name}: 缺少 CharacterAnimationController");
                }
                else if (animator == null)
                {
                    issues.Add($"{root.name}: 已挂 CharacterAnimationController 但缺少 Animator");
                }
                else
                {
                    ValidateAnimatorContract(root, animator, issues);
                }
            }

            return issues.Count == 0
                ? new CheckResult(true, $"{roots.Length} 个角色的输入源与 Animator 攻击契约有效")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 校验 Animator 的公共攻击参数，以及玩家近战控制器的 Base Layer Attack 状态。 </summary>
        private static void ValidateAnimatorContract(
            CharacterRoot root,
            Animator animator,
            List<string> issues)
        {
            RuntimeAnimatorController runtimeController = animator.runtimeAnimatorController;
            if (runtimeController == null)
            {
                issues.Add($"{root.name}: Animator 未配置 RuntimeAnimatorController");
                return;
            }

            if (!HasAnimatorParameter(animator, "Attack", AnimatorControllerParameterType.Trigger))
                issues.Add($"{root.name}: Animator 缺少 Attack Trigger，攻击动作不会播放");

            SerializedProperty playerControlled = new SerializedObject(root).FindProperty("isPlayerControlled");
            if (playerControlled == null || !playerControlled.boolValue) return;

            CharacterAnimationController presentation =
                root.GetComponentInChildren<CharacterAnimationController>(true);
            RuntimeAnimatorController meleeController = presentation == null
                ? null
                : GetRef(new SerializedObject(presentation), "meleeController") as RuntimeAnimatorController;
            CharacterConfig characterConfig = GetRef(new SerializedObject(root), "config") as CharacterConfig;
            WeaponConfig meleeWeapon = FindInitialMeleeWeapon(characterConfig);
            RuntimeAnimatorController effectiveMeleeController = meleeWeapon != null
                && meleeWeapon.animatorController != null
                ? meleeWeapon.animatorController
                : meleeController;

            if (effectiveMeleeController == null)
            {
                issues.Add($"{root.name}: 玩家未配置近战 Animator Controller，锯子无法播放全身攻击");
                return;
            }

            AnimatorController concreteController = UnwrapAnimatorController(effectiveMeleeController);
            if (concreteController == null)
            {
                issues.Add($"{root.name}: 无法解析近战 Animator Controller 的 Base Layer 契约");
                return;
            }

            AnimatorControllerLayer[] layers = concreteController.layers;
            if (layers == null || layers.Length == 0
                || !StateMachineContainsState(layers[0].stateMachine, "Attack"))
            {
                issues.Add($"{root.name}: 近战 Animator 的 Base Layer 缺少 Attack 状态，锯子全身攻击未接线");
            }
        }

        /// <summary> 查找指定名称和类型的 Animator 参数。 </summary>
        private static bool HasAnimatorParameter(
            Animator animator,
            string parameterName,
            AnimatorControllerParameterType parameterType)
        {
            AnimatorControllerParameter[] parameters = animator.parameters;
            for (int i = 0; i < parameters.Length; i++)
            {
                AnimatorControllerParameter parameter = parameters[i];
                if (parameter.name == parameterName && parameter.type == parameterType)
                    return true;
            }
            return false;
        }

        /// <summary> 从角色初始装备中找首把近战武器，用于确定玩家实际使用的近战动画集。 </summary>
        private static WeaponConfig FindInitialMeleeWeapon(CharacterConfig config)
        {
            if (config == null || config.initialWeapons == null) return null;
            for (int i = 0; i < config.initialWeapons.Length; i++)
            {
                WeaponConfig weapon = config.initialWeapons[i];
                if (weapon != null && weapon.type == WeaponType.Melee)
                    return weapon;
            }
            return null;
        }

        /// <summary> 展开 AnimatorOverrideController，返回可检查状态机结构的基础控制器。 </summary>
        private static AnimatorController UnwrapAnimatorController(RuntimeAnimatorController controller)
        {
            RuntimeAnimatorController current = controller;
            while (current is AnimatorOverrideController overrideController)
                current = overrideController.runtimeAnimatorController;
            return current as AnimatorController;
        }

        /// <summary> 递归检查状态机及其子状态机是否包含指定状态。 </summary>
        private static bool StateMachineContainsState(AnimatorStateMachine stateMachine, string stateName)
        {
            if (stateMachine == null || string.IsNullOrEmpty(stateName)) return false;
            ChildAnimatorState[] states = stateMachine.states;
            for (int i = 0; i < states.Length; i++)
            {
                AnimatorState state = states[i].state;
                if (state != null && state.name == stateName) return true;
            }

            ChildAnimatorStateMachine[] childMachines = stateMachine.stateMachines;
            for (int i = 0; i < childMachines.Length; i++)
            {
                if (StateMachineContainsState(childMachines[i].stateMachine, stateName)) return true;
            }
            return false;
        }

        /// <summary> 敌人 AI：Brain 的角色/输入/配置缺一都会静默失效 </summary>
        private static CheckResult CheckEnemyAI()
        {
            EnemyBrain[] brains = UnityEngine.Object.FindObjectsOfType<EnemyBrain>(true);
            if (brains.Length == 0)
                return new CheckResult(true, "场景未启用敌人 AI，跳过组件检查");

            var issues = new List<string>();
            for (int i = 0; i < brains.Length; i++)
            {
                EnemyBrain brain = brains[i];
                if (brain.GetComponent<CharacterRoot>() == null)
                    issues.Add($"{brain.name}: 缺少 CharacterRoot");
                if (brain.GetComponent<AIInputProvider>() == null)
                    issues.Add($"{brain.name}: 缺少 AIInputProvider");
                if (brain.GetComponent<CharacterController>() == null)
                    issues.Add($"{brain.name}: 缺少 CharacterController");
                if (brain.GetComponentInChildren<Role.Controllers.EquipmentController>(true) == null)
                    issues.Add($"{brain.name}: 缺少 EquipmentController");

                CharacterRoot root = brain.GetComponent<CharacterRoot>();
                if (root != null)
                {
                    var rootSo = new SerializedObject(root);
                    SerializedProperty playerControlled = rootSo.FindProperty("isPlayerControlled");
                    SerializedProperty faction = rootSo.FindProperty("faction");
                    if (playerControlled == null || playerControlled.boolValue)
                        issues.Add($"{brain.name}: CharacterRoot.IsPlayerControlled 必须关闭");
                    if (faction == null || faction.enumValueIndex != (int)Faction.Enemy)
                        issues.Add($"{brain.name}: CharacterRoot.Faction 必须为 Enemy");
                }

                var so = new SerializedObject(brain);
                EnemyConfig config = GetRef(so, "config") as EnemyConfig;
                if (config == null)
                {
                    issues.Add($"{brain.name}: EnemyConfig 未赋值");
                }
                else
                {
                    if (config.navigationStoppingDistance > config.attackRange)
                        issues.Add($"{brain.name}: navigationStoppingDistance 必须 <= attackRange");
                    if (config.attackCommitFallbackSeconds <= 0f)
                        issues.Add($"{brain.name}: attackCommitFallbackSeconds 必须 > 0，才能启用敌人攻击前摇兜底");
                    if (config.hearingRange > 0f && config.hearingClueLifetimeSeconds < 0.1f)
                        issues.Add($"{brain.name}: hearingClueLifetimeSeconds 必须 >= 0.1");
                    if (config.groupAlertEnabled)
                    {
                        if (config.groupAlertRange <= 0f)
                            issues.Add($"{brain.name}: 已启用敌群报警，但 groupAlertRange 必须 > 0");
                        if (config.groupAlertCooldownSeconds < 0.05f)
                            issues.Add($"{brain.name}: groupAlertCooldownSeconds 必须 >= 0.05");
                        if (config.groupAlertLifetimeSeconds < 0.1f)
                            issues.Add($"{brain.name}: groupAlertLifetimeSeconds 必须 >= 0.1");
                    }
                    if (config.localAvoidanceEnabled)
                    {
                        int agentMask = config.avoidanceAgentMask.value;
                        int obstacleMask = config.navigationObstacleMask.value;
                        int agentLayerBit = 1 << brain.gameObject.layer;
                        if (agentMask == 0)
                            issues.Add($"{brain.name}: 已启用局部避障，但 avoidanceAgentMask 为空");
                        else if ((agentMask & agentLayerBit) == 0)
                            issues.Add($"{brain.name}: avoidanceAgentMask 未包含角色所在层 {brain.gameObject.layer}");
                        if (obstacleMask == 0)
                            issues.Add($"{brain.name}: 已启用局部避障，但 navigationObstacleMask 为空");
                        else
                        {
                            Collider[] ownColliders = brain.GetComponentsInChildren<Collider>(true);
                            for (int colliderIndex = 0; colliderIndex < ownColliders.Length; colliderIndex++)
                            {
                                Collider ownCollider = ownColliders[colliderIndex];
                                if ((obstacleMask & (1 << ownCollider.gameObject.layer)) == 0) continue;

                                issues.Add($"{brain.name}: navigationObstacleMask 不应包含自身碰撞体 "
                                    + $"{ownCollider.name} 所在层 {ownCollider.gameObject.layer}");
                                break;
                            }
                        }
                        if (config.avoidanceNeighborRadius <= 0f)
                            issues.Add($"{brain.name}: avoidanceNeighborRadius 必须 > 0");
                        if (config.avoidanceInterestWeight <= 0f)
                            issues.Add($"{brain.name}: avoidanceInterestWeight 必须 > 0");
                        if (config.avoidanceDangerWeight <= 0f)
                            issues.Add($"{brain.name}: avoidanceDangerWeight 必须 > 0");
                        if (config.avoidanceSeparationWeight <= 0f)
                            issues.Add($"{brain.name}: avoidanceSeparationWeight 必须 > 0");
                    }
                    if (config.meleeWeapon == null)
                        issues.Add($"{brain.name}: EnemyConfig.meleeWeapon 未赋值");
                    else if (config.meleeWeapon.type != WeaponType.Melee)
                        issues.Add($"{brain.name}: EnemyConfig.meleeWeapon 必须是 Melee 类型");
                }

                UnityEngine.Object source = GetRef(so, "navigationSource");
                if (source != null && !(source is IEnemyNavigation))
                    issues.Add($"{brain.name}: Navigation Source 未实现 IEnemyNavigation");
            }

            return issues.Count == 0
                ? new CheckResult(true, $"{brains.Length} 个 EnemyBrain 组件与配置完整")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 已启用掉落的敌人必须具备合法掉落表；自定义预制体必须可被交互检测器解析。 </summary>
        private static CheckResult CheckEnemyLoot()
        {
            EnemyLootDrop[] drops = UnityEngine.Object.FindObjectsOfType<EnemyLootDrop>(true);
            if (drops.Length == 0)
                return new CheckResult(true, "场景未启用敌人掉落，跳过掉落配置检查");

            var issues = new List<string>();
            for (int i = 0; i < drops.Length; i++)
            {
                EnemyLootDrop drop = drops[i];
                if (drop.GetComponentInParent<CharacterRoot>() == null)
                    issues.Add($"{drop.name}: 层级中缺少 CharacterRoot");
                if (drop.Table == null)
                {
                    issues.Add($"{drop.name}: LootTable 未赋值");
                    continue;
                }
                if (!drop.Table.HasValidEntry())
                    issues.Add($"{drop.name}: LootTable 没有合法条目");
                if (drop.GroundMask.value == 0)
                    issues.Add($"{drop.name}: 地面层掩码为空");

                IReadOnlyList<LootEntry> entries = drop.Table.Entries;
                for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                {
                    LootEntry entry = entries[entryIndex];
                    if (entry == null || !entry.IsValid)
                        issues.Add($"{drop.name}: LootTable 第 {entryIndex + 1} 项参数非法");
                }

                GameObject prefab = drop.PickupPrefab;
                if (prefab == null) continue;

                PickupItem pickup = prefab.GetComponent<PickupItem>();
                Collider pickupCollider = prefab.GetComponent<Collider>();
                if (pickup == null)
                    issues.Add($"{drop.name}: 拾取预制体根节点缺少 PickupItem");
                else if (!pickup.enabled)
                    issues.Add($"{drop.name}: 拾取预制体 PickupItem 未启用");
                if (pickupCollider == null)
                    issues.Add($"{drop.name}: 拾取预制体根节点缺少 Collider");
                else if (!pickupCollider.enabled)
                    issues.Add($"{drop.name}: 拾取预制体 Collider 未启用");
                if (!prefab.activeSelf)
                    issues.Add($"{drop.name}: 拾取预制体根节点未激活");
            }

            return issues.Count == 0
                ? new CheckResult(true, $"{drops.Length} 个 EnemyLootDrop 配置有效")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> 任务系统必须具备合法定义、唯一发布者、任务 HUD 和可交互碰撞体。 </summary>
        private static CheckResult CheckQuestSystem()
        {
            GameRoot root = UnityEngine.Object.FindObjectOfType<GameRoot>(true);
            if (root == null) return new CheckResult(false, "场景缺少 GameRoot，无法初始化任务系统");

            var rootObject = new SerializedObject(root);
            QuestDefinition definition = rootObject.FindProperty("questDefinition")?.objectReferenceValue
                as QuestDefinition;
            var issues = new List<string>();
            if (definition == null)
                issues.Add("GameRoot.questDefinition 未赋值");
            else if (!definition.IsValid())
                issues.Add($"任务定义 {definition.name} 参数非法");

            QuestGiverInteractable[] givers =
                UnityEngine.Object.FindObjectsOfType<QuestGiverInteractable>(true);
            if (givers.Length != 1)
                issues.Add($"首版单任务应有且仅有 1 个 QuestGiverInteractable，当前={givers.Length}");
            else
            {
                Collider giverCollider = givers[0].GetComponent<Collider>();
                if (giverCollider == null || !giverCollider.enabled)
                    issues.Add($"{givers[0].name}: 根节点缺少已启用的 Collider");
            }

            QuestView[] views = UnityEngine.Object.FindObjectsOfType<QuestView>(true);
            if (views.Length != 1)
                issues.Add($"首版单任务应有且仅有 1 个 QuestView，当前={views.Length}");

            return issues.Count == 0
                ? new CheckResult(true, $"任务 {definition.QuestId} 定义、发布者和 HUD 配置有效")
                : new CheckResult(false, string.Join("；", issues));
        }

        /// <summary> A*：存在 GridAStarNavigation 时必须且只能有一个有效场景网格 </summary>
        private static CheckResult CheckEnemyNavigationGrid()
        {
            GridAStarNavigation[] navigations = UnityEngine.Object.FindObjectsOfType<GridAStarNavigation>(true);
            if (navigations.Length == 0)
                return new CheckResult(true, "场景未启用 GridAStarNavigation，当前使用 DirectNavigation 回退");

            EnemyNavigationGrid[] grids = UnityEngine.Object.FindObjectsOfType<EnemyNavigationGrid>(true);
            if (grids.Length != 1)
                return new CheckResult(false, $"启用 A* 时场景应有且仅有 1 个 EnemyNavigationGrid，当前={grids.Length}");
            if (!grids[0].enabled || !grids[0].gameObject.activeInHierarchy)
                return new CheckResult(false, "EnemyNavigationGrid 未启用");
            if (grids[0].transform.rotation != Quaternion.identity || grids[0].transform.lossyScale != Vector3.one)
                return new CheckResult(false, "EnemyNavigationGrid 必须保持 Rotation=0、Scale=1");

            EnemyBrain[] brains = UnityEngine.Object.FindObjectsOfType<EnemyBrain>(true);
            for (int i = 0; i < brains.Length; i++)
            {
                if (brains[i].GetComponent<GridAStarNavigation>() == null)
                    return new CheckResult(false, $"{brains[i].name}: 缺少 GridAStarNavigation，仍会回退 DirectNavigation");
            }

            var so = new SerializedObject(grids[0]);
            SerializedProperty ground = so.FindProperty("walkableGroundMask");
            SerializedProperty obstacle = so.FindProperty("navigationObstacleMask");
            int groundMask = ground != null ? ground.intValue : 0;
            int obstacleMask = obstacle != null ? obstacle.intValue : 0;
            if (groundMask == 0)
                return new CheckResult(false, "EnemyNavigationGrid.walkableGroundMask 为空");
            if (obstacleMask == 0)
                return new CheckResult(false, "EnemyNavigationGrid.navigationObstacleMask 为空，墙体不会参与寻路");
            if ((groundMask & obstacleMask) != 0)
                return new CheckResult(false, "EnemyNavigationGrid 的 Ground/Obstacle Mask 重叠");

            EnemyInfluenceMap influenceMap = grids[0].GetComponent<EnemyInfluenceMap>();
            if (influenceMap == null)
                return new CheckResult(false, "EnemyNavigationGrid 缺少 EnemyInfluenceMap，动态战术成本未启用");
            if (!influenceMap.enabled || !influenceMap.gameObject.activeInHierarchy)
                return new CheckResult(false, "EnemyInfluenceMap 未启用");
            if (influenceMap.Configuration == null)
                return new CheckResult(false, "EnemyInfluenceMap 未分配 EnemyInfluenceMapConfig");

            EnemyInfluenceMapConfig influenceConfig = influenceMap.Configuration;
            if (influenceConfig.updateInterval < 0.05f)
                return new CheckResult(false, "Influence Map updateInterval 必须 >= 0.05");
            if (influenceConfig.dangerRadius <= 0f || influenceConfig.dangerCost <= 0)
                return new CheckResult(false, "Influence Map 玩家威胁半径和成本必须 > 0");
            if (influenceConfig.congestionRadius <= 0f || influenceConfig.congestionCost <= 0)
                return new CheckResult(false, "Influence Map 敌人拥挤半径和成本必须 > 0");
            if (influenceConfig.maxNodeCost < influenceConfig.dangerCost
                || influenceConfig.maxNodeCost < influenceConfig.congestionCost)
            {
                return new CheckResult(false, "Influence Map maxNodeCost 不得小于任一峰值成本");
            }

            return new CheckResult(true,
                $"A* + Influence Map 配置有效：1 个网格，{navigations.Length} 个导航组件");
        }

        /// <summary>
        /// 通用：用 SerializedObject 检查 MonoBehaviour 的 [SerializeField] 私有字段引用是否已赋值。
        /// required 全空才算 PASS；optional 缺失不判 FAIL，只在 Message 里提示。
        /// </summary>
        private static CheckResult CheckSerializedRefs(MonoBehaviour component, string[] required, string[] optional)
        {
            var so = new SerializedObject(component);

            var missingRequired = new List<string>();
            if (required != null)
            {
                foreach (string field in required)
                    if (GetRef(so, field) == null) missingRequired.Add(field);
            }
            if (missingRequired.Count > 0)
                return new CheckResult(false, $"{component.GetType().Name} 必填引用未赋值: {string.Join(", ", missingRequired)}");

            var missingOptional = new List<string>();
            if (optional != null)
            {
                foreach (string field in optional)
                    if (GetRef(so, field) == null) missingOptional.Add(field);
            }
            return missingOptional.Count == 0
                ? new CheckResult(true, $"{component.GetType().Name} 引用完整")
                : new CheckResult(true, $"{component.GetType().Name} 引用完整（次要引用缺失: {string.Join(", ", missingOptional)}）");
        }

        /// <summary> 读取序列化字段引用，字段不存在返回 null </summary>
        private static UnityEngine.Object GetRef(SerializedObject so, string field)
        {
            SerializedProperty prop = so.FindProperty(field);
            return prop == null ? null : prop.objectReferenceValue;
        }
    }
}
#endif
