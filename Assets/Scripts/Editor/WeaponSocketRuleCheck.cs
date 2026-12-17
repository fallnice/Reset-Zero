#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Text;
using Combat;
using Role.Controllers;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using Object = UnityEngine.Object;
using WeaponModelSocket = Role.Controllers.CharacterAnimationController.WeaponModelSocket;

namespace EditorTools
{
    /// <summary>
    /// 无场景验证武器多插槽、模型常驻生命周期与真实枪口缓存规则。
    /// 覆盖语义：近战双刀常驻不销毁、切枪刀收腰、切近战枪收背、丢弃才销毁枪、死亡统一收纳。
    /// </summary>
    public static class WeaponSocketRuleCheck
    {
        private static readonly string ResultPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "unity_weapon_socket_rule_audit.log");

        /// <summary> 从命令行运行多插槽规则验收并返回进程退出码。 </summary>
        public static void RunFromCommandLine()
        {
            bool passed = Run(out string report);
            System.IO.File.WriteAllText(ResultPath, report, Encoding.UTF8);
            EditorApplication.Exit(passed ? 0 : 1);
        }

        /// <summary> 执行多插槽命令、常驻模型、换装打断、丢弃、死亡恢复与枪口回退验收。 </summary>
        public static bool Run(out string report)
        {
            var builder = new StringBuilder();
            int passCount = 0;
            int failCount = 0;
            var controllerObject = new GameObject("WeaponSocketRuleController");
            var rightHand = new GameObject("Hand_R_Socket");
            var leftHand = new GameObject("Hand_L_Socket");
            var back = new GameObject("Put_Socket_Rifle");
            var waistRight = new GameObject("Waist_R_Socket");
            var waistLeft = new GameObject("Waist_L_Socket");
            var knifeRight = new GameObject("Weapon_Katana_mini_R");
            var knifeLeft = new GameObject("Weapon_Katana_mini_L");
            GameObject riflePrefab = null;
            WeaponConfig rifle = null;
            WeaponConfig melee = null;

            try
            {
                rightHand.transform.position = new Vector3(1f, 1f, 0f);
                leftHand.transform.position = new Vector3(-1f, 1f, 0f);
                back.transform.position = new Vector3(2f, 2f, 0f);
                waistRight.transform.position = new Vector3(3f, 3f, 0f);
                waistLeft.transform.position = new Vector3(-3f, 3f, 0f);
                CharacterAnimationController presentation =
                    controllerObject.AddComponent<CharacterAnimationController>();
                EquipmentController equipment = controllerObject.AddComponent<EquipmentController>();
                SetPrivateField(presentation, "rightHandAttachPoint", rightHand.transform);
                SetPrivateField(presentation, "leftHandAttachPoint", leftHand.transform);
                SetPrivateField(presentation, "backAttachPoint", back.transform);
                SetPrivateField(presentation, "waistRightAttachPoint", waistRight.transform);
                SetPrivateField(presentation, "waistLeftAttachPoint", waistLeft.transform);
                SetPrivateField(presentation, "meleeKnifeRight", knifeRight.transform);
                SetPrivateField(presentation, "meleeKnifeLeft", knifeLeft.transform);
                SetPrivateField(presentation, "_equipment", equipment);

                riflePrefab = CreateModelPrefab("Rifle", true);
                rifle = CreateWeapon("Rifle", WeaponType.Ranged, riflePrefab);
                melee = CreateWeapon("Katana", WeaponType.Melee, null);

                InvokePrivateMethod(presentation, "Awake");
                Assert(knifeRight.gameObject.activeSelf && knifeLeft.gameObject.activeSelf,
                    "角色自带左右刀节点保持激活，不再被关闭", builder, ref passCount, ref failCount);

                // 首次装备枪：直接落到右手，双刀收进左右腰
                InvokePrivateMethod(presentation, "HandleWeaponEquipped", null, rifle);
                GameObject gun = presentation.RangedModel;
                ParentConstraint legacyConstraint = gun.GetComponent<ParentConstraint>();
                Assert(gun != null && gun.transform.parent == rightHand.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.RightHand
                    && !presentation.KnivesInHands
                    && knifeRight.transform.parent == waistRight.transform
                    && knifeLeft.transform.parent == waistLeft.transform,
                    "首次装备枪：枪在右手、双刀收进左右腰", builder, ref passCount, ref failCount);
                Assert(!legacyConstraint.enabled && !legacyConstraint.constraintActive,
                    "枪实例生成时关闭资产包旧 ParentConstraint", builder, ref passCount, ref failCount);

                Transform muzzle = gun.transform.Find("Muzzle");
                bool hasMuzzleOrigin = presentation.TryGetAttackOrigin(rifle, out Vector3 origin);
                Assert(hasMuzzleOrigin && origin == muzzle.position,
                    "枪在右手时使用真实缓存枪口", builder, ref passCount, ref failCount);

                // 动画事件：枪收到背挂
                presentation.SwitchSocketByString("  To_Put_Socket_Rifle , IK_ON_Left_Handle  ");
                bool hasStoredOrigin = presentation.TryGetAttackOrigin(rifle, out origin);
                Assert(gun.transform.parent == back.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.Back
                    && presentation.IsLeftHandIkRequested
                    && hasStoredOrigin && origin == rightHand.transform.position,
                    "复合命令切枪到背挂且收纳时不使用背部枪口", builder, ref passCount, ref failCount);

                // 切回近战：枪常驻保留在背挂，双刀回到左右手
                InvokePrivateMethod(presentation, "HandleUnequipStarted", rifle);
                InvokePrivateMethod(presentation, "HandleWeaponEquipped", rifle, melee);
                Assert(gun == presentation.RangedModel && gun.transform.parent == back.transform
                    && presentation.KnivesInHands
                    && knifeRight.transform.parent == rightHand.transform
                    && knifeLeft.transform.parent == leftHand.transform,
                    "切近战：枪不销毁保留在背挂、双刀回到左右手", builder, ref passCount, ref failCount);

                // 再切回枪：枪从背挂掏出（take 动画事件拉到右手），双刀收腰
                InvokePrivateMethod(presentation, "HandleUnequipStarted", melee);
                InvokePrivateMethod(presentation, "HandleWeaponEquipped", melee, rifle);
                Assert(gun == presentation.RangedModel && gun.transform.parent == back.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.Back
                    && !presentation.KnivesInHands
                    && knifeRight.transform.parent == waistRight.transform,
                    "切回枪：枪从背挂开始掏出、双刀收腰", builder, ref passCount, ref failCount);
                presentation.SwitchSocketByString("To_Hand_R_Socket");
                presentation.TryGetAttackOrigin(rifle, out origin);
                Assert(gun.transform.parent == rightHand.transform
                    && origin == muzzle.position
                    && Quaternion.Angle(gun.transform.localRotation,
                        riflePrefab.transform.localRotation) < 0.001f
                    && gun.transform.localScale == riflePrefab.transform.localScale,
                    "回右手恢复枪口并保持 Prefab 旋转缩放", builder, ref passCount, ref failCount);

                // 换装打断：取消收起后回右手并忽略迟到收纳事件
                InvokePrivateMethod(presentation, "HandleUnequipStarted", rifle);
                presentation.SwitchSocketByString("To_Put_Socket_Rifle");
                InvokePrivateMethod(presentation, "HandleUnequipCancelled", rifle);
                presentation.SwitchSocketByString("To_Put_Socket_Rifle");
                Assert(gun.transform.parent == rightHand.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.RightHand,
                    "取消收起后回右手并忽略迟到的收纳事件", builder, ref passCount, ref failCount);

                // 死亡：双刀收腰、枪收背；死亡期间忽略回右手请求；复活恢复
                InvokePrivateMethod(presentation, "HandleDied");
                presentation.SwitchSocketByString("To_Hand_R_Socket");
                Assert(gun.transform.parent == back.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.Back
                    && !presentation.KnivesInHands
                    && knifeRight.transform.parent == waistRight.transform,
                    "死亡统一收纳双刀收腰、枪收背且忽略回右手请求", builder, ref passCount, ref failCount);
                // 模拟逻辑层：复活时当前武器仍是枪
                SetPrivateField(equipment, "_currentWeapon", rifle);
                InvokePrivateMethod(presentation, "RestoreAliveAnimatorState");
                Assert(gun.transform.parent == rightHand.transform
                    && presentation.RangedModelSocket == WeaponModelSocket.RightHand,
                    "复活恢复当前枪械到右手", builder, ref passCount, ref failCount);

                // 未知命令不改变模型与插槽
                presentation.SwitchSocketByString("Unknown_Command");
                Assert(gun == presentation.RangedModel
                    && presentation.RangedModelSocket == WeaponModelSocket.RightHand,
                    "未知命令不改变模型与插槽", builder, ref passCount, ref failCount);

                // 丢弃枪：销毁常驻实例（切换保留、丢弃销毁）
                InvokePrivateMethod(presentation, "HandleWeaponDropped", rifle);
                Assert(presentation.RangedModel == null,
                    "丢弃枪时销毁常驻模型实例", builder, ref passCount, ref failCount);

                // 重新装备枪后，背挂点缺失时安全回退右手
                InvokePrivateMethod(presentation, "HandleWeaponEquipped", null, rifle);
                SetPrivateField(presentation, "backAttachPoint", null);
                presentation.SwitchSocketByString("To_Put_Socket_Rifle");
                Assert(presentation.RangedModel != null
                    && presentation.RangedModelSocket == WeaponModelSocket.RightHand
                    && presentation.RangedModel.transform.parent == rightHand.transform,
                    "背挂点缺失时安全回退右手", builder, ref passCount, ref failCount);
            }
            catch (Exception exception)
            {
                failCount++;
                builder.AppendLine("[FAIL] 未处理异常: " + exception);
            }
            finally
            {
                Object.DestroyImmediate(rifle);
                Object.DestroyImmediate(melee);
                Object.DestroyImmediate(riflePrefab);
                Object.DestroyImmediate(controllerObject);
                Object.DestroyImmediate(rightHand);
                Object.DestroyImmediate(leftHand);
                Object.DestroyImmediate(back);
                Object.DestroyImmediate(waistRight);
                Object.DestroyImmediate(waistLeft);
                Object.DestroyImmediate(knifeRight);
                Object.DestroyImmediate(knifeLeft);
            }

            builder.AppendLine($"WEAPON_SOCKET_RULE_AUDIT_RESULT: {(failCount == 0 ? "PASS" : "FAIL")}");
            builder.AppendLine($"TOTAL: pass={passCount} fail={failCount}");
            report = builder.ToString();
            return failCount == 0;
        }

        /// <summary> 创建带非默认旋转缩放的临时武器模型，远程模型附带枪口和旧约束。 </summary>
        private static GameObject CreateModelPrefab(string name, bool includeMuzzle)
        {
            var model = new GameObject(name);
            model.transform.localRotation = Quaternion.Euler(10f, 20f, 30f);
            model.transform.localScale = Vector3.one * 0.75f;
            if (includeMuzzle)
            {
                var muzzle = new GameObject("Muzzle");
                muzzle.transform.SetParent(model.transform, false);
                muzzle.transform.localPosition = new Vector3(0f, 0f, 0.45f);
                model.AddComponent<ParentConstraint>();
            }
            return model;
        }

        /// <summary> 创建规则验收使用的武器配置。 </summary>
        private static WeaponConfig CreateWeapon(string name, WeaponType type, GameObject modelPrefab)
        {
            WeaponConfig weapon = ScriptableObject.CreateInstance<WeaponConfig>();
            weapon.weaponName = name;
            weapon.type = type;
            weapon.modelPrefab = modelPrefab;
            weapon.muzzleNodePath = "Muzzle";
            return weapon;
        }

        /// <summary> 通过反射设置仅供生产组件维护的私有测试依赖。 </summary>
        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(target.GetType().Name, fieldName);
            field.SetValue(target, value);
        }

        /// <summary> 显式调用私有生命周期或事件处理方法，供无场景编辑器验收使用。 </summary>
        private static void InvokePrivateMethod(object target, string methodName, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(
                methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException(target.GetType().Name, methodName);
            method.Invoke(target, args);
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
    }
}
#endif
