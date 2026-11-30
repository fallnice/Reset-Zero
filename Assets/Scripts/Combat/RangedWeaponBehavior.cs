using UnityEngine;

namespace Combat
{
    /// <summary>
    /// 枪械行为——先以准星射线确定目标点，再从真实枪口复核弹道，确保近距离掩体能正确阻挡射击。
    /// </summary>
    public class RangedWeaponBehavior : IWeaponBehavior
    {
        private const float MIN_DIRECTION_SQR_MAGNITUDE = 0.0001f;
        private const float MIN_DIRECTION_MAGNITUDE = 0.01f;

        private readonly ICombatPhysics _combatPhysics;

        /// <summary> 创建使用 Unity 物理查询的生产远程行为。 </summary>
        public RangedWeaponBehavior() : this(new UnityCombatPhysics()) { }

        /// <summary> 创建使用指定物理查询实现的远程行为，供确定性规则验收。 </summary>
        public RangedWeaponBehavior(ICombatPhysics combatPhysics)
        {
            _combatPhysics = combatPhysics;
        }

        /// <summary> 当前行为对应远程武器。 </summary>
        public WeaponType Type => WeaponType.Ranged;

        /// <summary> 执行相机选点与枪口复核组成的第三人称射击。 </summary>
        public void Attack(in WeaponAttackContext context)
        {
            Transform attacker = context.Attacker;
            WeaponConfig weapon = context.Weapon;
            if (attacker == null || weapon == null || weapon.range <= 0f || _combatPhysics == null) return;

            Ray aimRay = NormalizeAimRay(context.AimRay, attacker);
            Vector3 origin = context.AttackOrigin;
            int trajectoryMask = weapon.hitMask.value | weapon.obstructionMask.value;
            if (trajectoryMask == 0) return;

            float cameraProbeDistance = weapon.range + Vector3.Distance(aimRay.origin, origin);
            Vector3 aimPoint = aimRay.origin + aimRay.direction * cameraProbeDistance;
            if (_combatPhysics.TryGetFirstExternalHit(
                    aimRay,
                    cameraProbeDistance,
                    trajectoryMask,
                    attacker,
                    out CombatHit aimHit))
            {
                aimPoint = aimHit.Point;
            }

            Vector3 toAimPoint = aimPoint - origin;
            float distanceToAimPoint = toAimPoint.magnitude;
            Vector3 shotDirection = distanceToAimPoint > MIN_DIRECTION_MAGNITUDE
                ? toAimPoint / distanceToAimPoint
                : aimRay.direction;
            float shotDistance = Mathf.Min(weapon.range, distanceToAimPoint);
            if (shotDistance <= 0f) return;

            if (_combatPhysics.IsMuzzleBlocked(
                    origin,
                    weapon.muzzleClearanceRadius,
                    trajectoryMask,
                    attacker))
            {
                return;
            }

            var shotRay = new Ray(origin, shotDirection);
            if (!_combatPhysics.TryGetFirstExternalHit(
                    shotRay,
                    shotDistance,
                    trajectoryMask,
                    attacker,
                    out CombatHit shotHit))
            {
                return;
            }

            // 第一个外部碰撞体必定阻挡弹道；只有位于 hitMask 且实现 IDamageable 才造成伤害。
            if (shotHit.Collider == null) return;
            int hitLayerBit = 1 << shotHit.Collider.gameObject.layer;
            if ((weapon.hitMask.value & hitLayerBit) == 0) return;

            IDamageable target = shotHit.Collider.GetComponentInParent<IDamageable>();
            if (target == null) return;

            target.TakeDamage(new DamageContext
            {
                amount = weapon.damage * context.AttackMultiplier,
                attacker = attacker.gameObject,
                sourceFaction = DamageContext.ResolveFaction(attacker),
                hitPoint = shotHit.Point,
                direction = shotDirection,
            });
        }

        /// <summary> 规范化准星射线；缺失或非法方向时回退攻击者前方。 </summary>
        private static Ray NormalizeAimRay(Ray aimRay, Transform attacker)
        {
            Vector3 direction = aimRay.direction;
            if (direction.sqrMagnitude < MIN_DIRECTION_SQR_MAGNITUDE)
                direction = attacker.forward;
            else
                direction.Normalize();

            Vector3 origin = aimRay.direction.sqrMagnitude < MIN_DIRECTION_SQR_MAGNITUDE
                ? attacker.position
                : aimRay.origin;
            return new Ray(origin, direction);
        }

        /// <summary> Unity 生产物理实现：所有查询使用预分配缓冲区并过滤攻击者自身。 </summary>
        private sealed class UnityCombatPhysics : ICombatPhysics
        {
            private const int RAYCAST_BUFFER_SIZE = 32;
            private const int OVERLAP_BUFFER_SIZE = 16;

            private readonly RaycastHit[] _raycastHits = new RaycastHit[RAYCAST_BUFFER_SIZE];
            private readonly Collider[] _overlapHits = new Collider[OVERLAP_BUFFER_SIZE];
            private bool _hasWarnedRaycastOverflow;
            private bool _hasWarnedOverlapOverflow;

            /// <summary> 找出射线中最近的非攻击者命中；NonAlloc 返回顺序不稳定，必须比较距离。 </summary>
            public bool TryGetFirstExternalHit(
                Ray ray,
                float distance,
                int layerMask,
                Transform attacker,
                out CombatHit nearestHit)
            {
                nearestHit = default;
                int count = Physics.RaycastNonAlloc(
                    ray,
                    _raycastHits,
                    distance,
                    layerMask,
                    QueryTriggerInteraction.Ignore);
                WarnRaycastOverflow(count);

                bool found = false;
                float nearestDistance = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    RaycastHit candidate = _raycastHits[i];
                    if (candidate.collider == null || candidate.distance >= nearestDistance) continue;
                    if (IsOwnedByAttacker(candidate.transform, attacker)) continue;

                    nearestDistance = candidate.distance;
                    nearestHit = new CombatHit(candidate.collider, candidate.point, candidate.distance);
                    found = true;
                }
                return found;
            }

            /// <summary> 检查枪口是否已与外部墙体或目标重叠。 </summary>
            public bool IsMuzzleBlocked(
                Vector3 origin,
                float radius,
                int layerMask,
                Transform attacker)
            {
                if (radius <= 0f) return false;

                int count = Physics.OverlapSphereNonAlloc(
                    origin,
                    radius,
                    _overlapHits,
                    layerMask,
                    QueryTriggerInteraction.Ignore);
                WarnOverlapOverflow(count);

                for (int i = 0; i < count; i++)
                {
                    Collider candidate = _overlapHits[i];
                    if (candidate == null || IsOwnedByAttacker(candidate.transform, attacker)) continue;
                    return true;
                }
                return false;
            }

            /// <summary> 判断碰撞节点是否属于攻击者层级。 </summary>
            private static bool IsOwnedByAttacker(Transform candidate, Transform attacker)
            {
                if (candidate == null || attacker == null) return false;
                return candidate == attacker || candidate.IsChildOf(attacker);
            }

            /// <summary> 射线缓冲区满时只警告一次。 </summary>
            private void WarnRaycastOverflow(int count)
            {
                if (count < _raycastHits.Length || _hasWarnedRaycastOverflow) return;
                _hasWarnedRaycastOverflow = true;
                Debug.LogWarning("[RangedWeaponBehavior] 射线命中缓冲区已满，请收紧弹道 LayerMask");
            }

            /// <summary> 枪口重叠缓冲区满时只警告一次。 </summary>
            private void WarnOverlapOverflow(int count)
            {
                if (count < _overlapHits.Length || _hasWarnedOverlapOverflow) return;
                _hasWarnedOverlapOverflow = true;
                Debug.LogWarning("[RangedWeaponBehavior] 枪口重叠缓冲区已满，请收紧弹道 LayerMask");
            }
        }
    }
}
