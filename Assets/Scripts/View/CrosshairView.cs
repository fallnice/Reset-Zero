using Core;
using UnityEngine;
using UnityEngine.UI;

namespace View
{
    /// <summary> 玩家准星视图——只渲染控制器发布的显隐状态，不读取输入、装备或角色状态。 </summary>
    public sealed class CrosshairView : MonoBehaviour
    {
        [SerializeField] private Graphic crosshairGraphic;

        private EventBus.SubscriptionToken _changedToken;
        private bool _hasWarnedMissingGraphic;

        /// <summary> 返回准星图形当前是否可见，供验收与其他表现层只读查询。 </summary>
        public bool IsVisible => crosshairGraphic != null && crosshairGraphic.enabled;

        private void Awake()
        {
            ResolveGraphic();
            if (crosshairGraphic == null) return;

            crosshairGraphic.raycastTarget = false;
            SetVisible(false);
        }

        private void OnEnable()
        {
            ResolveGraphic();
            _changedToken?.Dispose();
            _changedToken = EventBus.Subscribe(EventName.Crosshair_Changed, HandleVisibilityChanged);
            EventBus.Emit(EventName.Crosshair_Query);
        }

        private void OnDisable()
        {
            _changedToken?.Dispose();
            _changedToken = null;
            SetVisible(false);
        }

        /// <summary> 应用准星显隐；只禁用 Graphic，避免关闭自身后无法接收重新显示事件。 </summary>
        public void SetVisible(bool isVisible)
        {
            if (crosshairGraphic == null) return;
            crosshairGraphic.enabled = isVisible;
        }

        /// <summary> 从事件参数读取合法显隐状态并渲染。 </summary>
        private void HandleVisibilityChanged(object[] args)
        {
            if (args == null || args.Length == 0 || !(args[0] is bool isVisible)) return;
            SetVisible(isVisible);
        }

        /// <summary> 解析同物体 Graphic；缺失时只警告一次并保持降级。 </summary>
        private void ResolveGraphic()
        {
            if (crosshairGraphic != null) return;
            if (TryGetComponent(out crosshairGraphic)) return;
            if (_hasWarnedMissingGraphic) return;

            _hasWarnedMissingGraphic = true;
            Debug.LogWarning("[CrosshairView] 未配置 Graphic，玩家准星无法渲染", this);
        }

        private void OnValidate()
        {
            if (crosshairGraphic == null)
                TryGetComponent(out crosshairGraphic);
            if (crosshairGraphic != null)
                crosshairGraphic.raycastTarget = false;
        }
    }
}
