using System;
using Core;
using Role.Core;

namespace Controller
{
    /// <summary>
    /// 玩家准星控制器——读取角色聚合后的瞄准事实，并仅在显隐变化或 View 查询时发布 UI 状态。
    /// </summary>
    public sealed class CrosshairController : IDisposable
    {
        private IAimStateProvider _aimStateProvider;
        private EventBus.SubscriptionToken _queryToken;
        private bool _isVisible;
        private bool _hasPublishedState;

        /// <summary> 当前已发布的准星显隐状态。 </summary>
        public bool IsVisible => _isVisible;

        /// <summary> 初始化查询订阅；玩家角色可在稍后通过 SetAimStateProvider 延迟注入。 </summary>
        public void Initialize()
        {
            if (_queryToken != null) return;

            _queryToken = EventBus.Subscribe(EventName.Crosshair_Query, HandleQuery);
            PublishCurrentState(true);
        }

        /// <summary> 注入玩家瞄准状态源；传入 null 时立即回退为隐藏状态。 </summary>
        public void SetAimStateProvider(IAimStateProvider aimStateProvider)
        {
            if (ReferenceEquals(_aimStateProvider, aimStateProvider)) return;

            _aimStateProvider = aimStateProvider;
            PublishCurrentState(false);
        }

        /// <summary> 在角色 Update 结束后同步准星，仅在状态真正变化时广播。 </summary>
        public void Tick()
        {
            PublishCurrentState(false);
        }

        /// <summary> 释放事件订阅并清除状态源。 </summary>
        public void Dispose()
        {
            _queryToken?.Dispose();
            _queryToken = null;
            _aimStateProvider = null;
            _isVisible = false;
            _hasPublishedState = false;
        }

        /// <summary> 响应 View 的状态查询，确保重新启用后立即恢复当前事实。 </summary>
        private void HandleQuery(object[] args)
        {
            PublishCurrentState(true);
        }

        /// <summary> 读取状态源并按需发布；状态源缺失时保持准星隐藏。 </summary>
        private void PublishCurrentState(bool force)
        {
            bool nextVisible = _aimStateProvider != null && _aimStateProvider.IsAiming;
            if (!force && _hasPublishedState && nextVisible == _isVisible) return;

            _isVisible = nextVisible;
            _hasPublishedState = true;
            EventBus.Emit(EventName.Crosshair_Changed, _isVisible);
        }
    }
}
