#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Text;
using Controller;
using Core;
using Role.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using View;
using Object = UnityEngine.Object;

namespace EditorTools
{
    /// <summary> 无场景验证准星控制器去重发布、状态查询与 View 生命周期。 </summary>
    public static class CrosshairRuleCheck
    {
        private static readonly string ResultPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "unity_crosshair_rule_audit.log");

        /// <summary> 从命令行运行准星规则验收并返回进程退出码。 </summary>
        public static void RunFromCommandLine()
        {
            bool passed = Run(out string report);
            System.IO.File.WriteAllText(ResultPath, report, Encoding.UTF8);
            EditorApplication.Exit(passed ? 0 : 1);
        }

        /// <summary> 执行准星状态流与视图生命周期验收。 </summary>
        public static bool Run(out string report)
        {
            var builder = new StringBuilder();
            int passCount = 0;
            int failCount = 0;
            var source = new MutableAimStateProvider();
            var controller = new CrosshairController();
            EventBus.SubscriptionToken observer = null;
            int publishCount = 0;
            bool lastPublishedState = true;
            var viewObject = new GameObject("CrosshairRuleView", typeof(RectTransform));
            try
            {
                observer = EventBus.Subscribe(EventName.Crosshair_Changed, args =>
                {
                    if (args == null || args.Length == 0 || !(args[0] is bool visible)) return;
                    publishCount++;
                    lastPublishedState = visible;
                });

                controller.Initialize();
                Assert(publishCount == 1 && !lastPublishedState,
                    "控制器初始化时发布一次隐藏状态", builder, ref passCount, ref failCount);

                controller.SetAimStateProvider(source);
                int countAfterInjection = publishCount;
                controller.Tick();
                Assert(publishCount == countAfterInjection && !lastPublishedState,
                    "状态源注入后相同状态不重复广播", builder, ref passCount, ref failCount);

                source.IsAiming = true;
                controller.Tick();
                controller.Tick();
                Assert(lastPublishedState && publishCount == countAfterInjection + 1,
                    "进入瞄准只广播一次显示状态", builder, ref passCount, ref failCount);

                Image image = viewObject.AddComponent<Image>();
                image.enabled = false;
                CrosshairView view = viewObject.AddComponent<CrosshairView>();
                SetPrivateField(view, "crosshairGraphic", image);
                InvokePrivateMethod(view, "Awake");
                InvokePrivateMethod(view, "OnEnable");
                Assert(view.IsVisible && !image.raycastTarget,
                    "View 启用后查询并恢复显示且不拦截射线", builder, ref passCount, ref failCount);

                InvokePrivateMethod(view, "OnDisable");
                source.IsAiming = false;
                controller.Tick();
                Assert(!view.IsVisible,
                    "View 禁用时隐藏并退订变化事件", builder, ref passCount, ref failCount);

                source.IsAiming = true;
                controller.Tick();
                InvokePrivateMethod(view, "OnEnable");
                Assert(view.IsVisible,
                    "View 重新启用后通过查询恢复当前状态", builder, ref passCount, ref failCount);
                InvokePrivateMethod(view, "OnDisable");

                int countBeforeDispose = publishCount;
                controller.Dispose();
                EventBus.Emit(EventName.Crosshair_Query);
                Assert(publishCount == countBeforeDispose,
                    "控制器释放后不再响应状态查询", builder, ref passCount, ref failCount);
            }
            catch (Exception exception)
            {
                failCount++;
                builder.AppendLine("[FAIL] 未处理异常: " + exception);
            }
            finally
            {
                controller.Dispose();
                observer?.Dispose();
                Object.DestroyImmediate(viewObject);
            }

            builder.AppendLine($"CROSSHAIR_RULE_AUDIT_RESULT: {(failCount == 0 ? "PASS" : "FAIL")}");
            builder.AppendLine($"TOTAL: pass={passCount} fail={failCount}");
            report = builder.ToString();
            return failCount == 0;
        }

        /// <summary> 通过反射设置仅供生产组件维护的私有测试依赖。 </summary>
        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(target.GetType().Name, fieldName);
            field.SetValue(target, value);
        }

        /// <summary> 显式调用 Unity 私有生命周期方法，供无场景编辑器验收使用。 </summary>
        private static void InvokePrivateMethod(object target, string methodName)
        {
            MethodInfo method = target.GetType().GetMethod(
                methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException(target.GetType().Name, methodName);
            method.Invoke(target, null);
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

        /// <summary> 可变的测试瞄准状态源。 </summary>
        private sealed class MutableAimStateProvider : IAimStateProvider
        {
            /// <summary> 测试控制的当前瞄准状态。 </summary>
            public bool IsAiming { get; set; }
        }
    }
}
#endif
