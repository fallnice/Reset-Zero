#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Text;
using Combat;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EditorTools
{
    /// <summary> 无场景验证第三人称准星选点、枪口复核、遮挡和贴墙阻断规则。 </summary>
    public static class RangedAimRuleCheck
    {
        private static readonly string ResultPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "unity_ranged_aim_rule_audit.log");

        /// <summary> 从命令行运行远程瞄准规则验收并返回进程退出码。 </summary>
        public static void RunFromCommandLine()
        {
            bool passed = Run(out string report);
            System.IO.File.WriteAllText(ResultPath, report, Encoding.UTF8);
            EditorApplication.Exit(passed ? 0 : 1);
        }

        /// <summary> 执行第三人称弹道核心规则验收。 </summary>
        public static bool Run(out string report)
        {
            var builder = new StringBuilder();
            int passCount = 0;
            int failCount = 0;
            var attackerObject = new GameObject("RangedAimRuleAttacker");
            var targetObject = new GameObject("RangedAimRuleTarget");
            WeaponConfig weapon = ScriptableObject.CreateInstance<WeaponConfig>();
            try
            {
                BoxCollider targetCollider = targetObject.AddComponent<BoxCollider>();
                HealthController health = targetObject.AddComponent<HealthController>();
                InvokeAwake(health);
                ConfigureWeapon(weapon);

                VerifyConvergingShot(attackerObject.transform, targetCollider, health, weapon,
                    builder, ref passCount, ref failCount);
                VerifyMuzzleObstacle(attackerObject.transform, targetCollider, health, weapon,
                    builder, ref passCount, ref failCount);
                VerifyMuzzleOverlapBlock(attackerObject.transform, targetCollider, health, weapon,
                    builder, ref passCount, ref failCount);
                VerifyAttackerColliderIsIgnored(attackerObject.transform, targetCollider, health, weapon,
                    builder, ref passCount, ref failCount);
                VerifyMissUsesWeaponRange(attackerObject.transform, health, weapon,
                    builder, ref passCount, ref failCount);
            }
            catch (Exception exception)
            {
                failCount++;
                builder.AppendLine("[FAIL] 未处理异常: " + exception);
            }
            finally
            {
                Object.DestroyImmediate(weapon);
                Object.DestroyImmediate(targetObject);
                Object.DestroyImmediate(attackerObject);
            }

            builder.AppendLine($"RANGED_AIM_RULE_AUDIT_RESULT: {(failCount == 0 ? "PASS" : "FAIL")}");
            builder.AppendLine($"TOTAL: pass={passCount} fail={failCount}");
            report = builder.ToString();
            return failCount == 0;
        }

        /// <summary> 验证偏移枪口仍向准星命中点收敛，并把实际弹道方向写入伤害上下文。 </summary>
        private static void VerifyConvergingShot(
            Transform attacker,
            Collider targetCollider,
            HealthController health,
            WeaponConfig weapon,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            health.ResetHealth();
            Vector3 targetPoint = new Vector3(0f, 1f, 20f);
            var physics = new ScriptedCombatPhysics(targetCollider, targetPoint, false);
            var behavior = new RangedWeaponBehavior(physics);
            Vector3 muzzle = new Vector3(1.5f, 1f, 0f);
            DamageContext captured = default;
            health.DamagedWithContext += context => captured = context;

            var attack = new WeaponAttackContext(
                attacker,
                weapon,
                1f,
                new Ray(new Vector3(0f, 1f, -4f), Vector3.forward),
                muzzle);
            behavior.Attack(in attack);

            Vector3 expected = (targetPoint - muzzle).normalized;
            Assert(health.CurrentHealth < health.maxHealth
                && Vector3.Dot(physics.LastShotRay.direction, expected) > 0.9999f
                && Vector3.Dot(captured.direction, expected) > 0.9999f,
                "偏移枪口弹道收敛到准星目标点且伤害方向一致", builder, ref passCount, ref failCount);
        }

        /// <summary> 验证相机看到目标但枪口前先遇到墙体时，目标不会受伤。 </summary>
        private static void VerifyMuzzleObstacle(
            Transform attacker,
            Collider targetCollider,
            HealthController health,
            WeaponConfig weapon,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            health.ResetHealth();
            var obstacleObject = new GameObject("RangedAimRuleObstacle");
            try
            {
                BoxCollider obstacle = obstacleObject.AddComponent<BoxCollider>();
                var physics = new ScriptedCombatPhysics(
                    targetCollider,
                    new Vector3(0f, 1f, 20f),
                    false,
                    obstacle,
                    new Vector3(0.5f, 1f, 1f));
                var behavior = new RangedWeaponBehavior(physics);
                var attack = new WeaponAttackContext(
                    attacker,
                    weapon,
                    1f,
                    new Ray(new Vector3(0f, 1f, -4f), Vector3.forward),
                    new Vector3(1f, 1f, 0f));
                behavior.Attack(in attack);

                Assert(Mathf.Approximately(health.CurrentHealth, health.maxHealth),
                    "枪口到准星目标之间的墙体优先阻断伤害", builder, ref passCount, ref failCount);
            }
            finally
            {
                Object.DestroyImmediate(obstacleObject);
            }
        }

        /// <summary> 验证枪口已穿入外部碰撞体时直接阻断射击。 </summary>
        private static void VerifyMuzzleOverlapBlock(
            Transform attacker,
            Collider targetCollider,
            HealthController health,
            WeaponConfig weapon,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            health.ResetHealth();
            var physics = new ScriptedCombatPhysics(targetCollider, new Vector3(0f, 1f, 20f), true);
            var behavior = new RangedWeaponBehavior(physics);
            var attack = new WeaponAttackContext(
                attacker,
                weapon,
                1f,
                new Ray(new Vector3(0f, 1f, -4f), Vector3.forward),
                new Vector3(1f, 1f, 0f));
            behavior.Attack(in attack);

            Assert(Mathf.Approximately(health.CurrentHealth, health.maxHealth) && physics.ShotQueryCount == 0,
                "枪口与外部阻挡体重叠时不从墙后起射", builder, ref passCount, ref failCount);
        }

        /// <summary> 验证物理层过滤攻击者自身碰撞体后，弹道仍能命中外部目标。 </summary>
        private static void VerifyAttackerColliderIsIgnored(
            Transform attacker,
            Collider targetCollider,
            HealthController health,
            WeaponConfig weapon,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            health.ResetHealth();
            Collider selfCollider = attacker.GetComponent<Collider>();
            if (selfCollider == null) selfCollider = attacker.gameObject.AddComponent<BoxCollider>();

            var physics = new ScriptedCombatPhysics(
                targetCollider,
                new Vector3(0f, 1f, 20f),
                false,
                targetCollider,
                new Vector3(0f, 1f, 20f),
                selfCollider);
            var behavior = new RangedWeaponBehavior(physics);
            var attack = new WeaponAttackContext(
                attacker,
                weapon,
                1f,
                new Ray(new Vector3(0f, 1f, -4f), Vector3.forward),
                new Vector3(0f, 1f, 0f));
            behavior.Attack(in attack);

            Assert(health.CurrentHealth < health.maxHealth && physics.IgnoredSelfHit,
                "攻击者自身碰撞体被忽略且不会吞掉射击", builder, ref passCount, ref failCount);
        }

        /// <summary> 验证准星未命中时仍从枪口按武器射程发射，不额外获得相机后移距离。 </summary>
        private static void VerifyMissUsesWeaponRange(
            Transform attacker,
            HealthController health,
            WeaponConfig weapon,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            health.ResetHealth();
            var physics = new ScriptedCombatPhysics(null, Vector3.zero, false);
            var behavior = new RangedWeaponBehavior(physics);
            var attack = new WeaponAttackContext(
                attacker,
                weapon,
                1f,
                new Ray(new Vector3(0f, 1f, -5f), Vector3.forward),
                new Vector3(1f, 1f, 0f));
            behavior.Attack(in attack);

            Assert(Mathf.Abs(physics.LastShotDistance - weapon.range) < 0.001f,
                "准星未命中时枪口弹道严格受武器射程限制", builder, ref passCount, ref failCount);
        }

        /// <summary> 配置规则验收使用的远程武器。 </summary>
        private static void ConfigureWeapon(WeaponConfig weapon)
        {
            weapon.type = WeaponType.Ranged;
            weapon.damage = 10f;
            weapon.range = 30f;
            weapon.hitMask = ~0;
            weapon.obstructionMask = ~0;
            weapon.muzzleClearanceRadius = 0.03f;
        }

        /// <summary> 显式初始化临时生命组件。 </summary>
        private static void InvokeAwake(HealthController health)
        {
            MethodInfo awake = typeof(HealthController).GetMethod(
                "Awake", BindingFlags.Instance | BindingFlags.NonPublic);
            if (awake == null) throw new MissingMethodException(nameof(HealthController), "Awake");
            awake.Invoke(health, null);
        }

        /// <summary> 记录单项断言结果。 </summary>
        private static void Assert(
            bool condition,
            string message,
            StringBuilder builder,
            ref int passCount,
            ref int failCount)
        {
            if (condition)
            {
                passCount++;
                builder.AppendLine("[PASS] " + message);
            }
            else
            {
                failCount++;
                builder.AppendLine("[FAIL] " + message);
            }
        }

        /// <summary> 按调用顺序返回相机命中和枪口命中的确定性测试物理实现。 </summary>
        private sealed class ScriptedCombatPhysics : ICombatPhysics
        {
            private readonly Collider _aimCollider;
            private readonly Vector3 _aimPoint;
            private readonly bool _muzzleBlocked;
            private readonly Collider _shotCollider;
            private readonly Vector3 _shotPoint;
            private readonly Collider _selfCollider;
            private int _rayQueryCount;

            /// <summary> 创建相机/枪口命中脚本。 </summary>
            public ScriptedCombatPhysics(
                Collider aimCollider,
                Vector3 aimPoint,
                bool muzzleBlocked,
                Collider shotCollider = null,
                Vector3 shotPoint = default,
                Collider selfCollider = null)
            {
                _aimCollider = aimCollider;
                _aimPoint = aimPoint;
                _muzzleBlocked = muzzleBlocked;
                _shotCollider = shotCollider != null ? shotCollider : aimCollider;
                _shotPoint = shotCollider != null ? shotPoint : aimPoint;
                _selfCollider = selfCollider;
            }

            /// <summary> 最近一次枪口射线。 </summary>
            public Ray LastShotRay { get; private set; }

            /// <summary> 最近一次枪口射线最大距离。 </summary>
            public float LastShotDistance { get; private set; }

            /// <summary> 枪口射线查询次数。 </summary>
            public int ShotQueryCount { get; private set; }

            /// <summary> 是否验证并跳过了攻击者自身碰撞体。 </summary>
            public bool IgnoredSelfHit { get; private set; }

            /// <summary> 第一次调用视为相机查询，后续调用视为枪口查询。 </summary>
            public bool TryGetFirstExternalHit(
                Ray ray,
                float distance,
                int layerMask,
                Transform attacker,
                out CombatHit nearestHit)
            {
                bool isAimQuery = _rayQueryCount++ == 0;
                Collider collider = isAimQuery ? _aimCollider : _shotCollider;
                Vector3 point = isAimQuery ? _aimPoint : _shotPoint;
                if (_selfCollider != null
                    && attacker != null
                    && (_selfCollider.transform == attacker || _selfCollider.transform.IsChildOf(attacker)))
                {
                    IgnoredSelfHit = true;
                }
                if (!isAimQuery)
                {
                    LastShotRay = ray;
                    LastShotDistance = distance;
                    ShotQueryCount++;
                }

                if (collider == null)
                {
                    nearestHit = default;
                    return false;
                }

                nearestHit = new CombatHit(collider, point, Vector3.Distance(ray.origin, point));
                return true;
            }

            /// <summary> 返回脚本配置的枪口重叠结果。 </summary>
            public bool IsMuzzleBlocked(Vector3 origin, float radius, int layerMask, Transform attacker)
            {
                return _muzzleBlocked;
            }
        }
    }
}
#endif
