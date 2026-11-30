using UnityEngine;

namespace Combat
{
    /// <summary> 一次武器攻击的不可变快照，统一承载攻击者、配置、倍率、瞄准射线与实际起点。 </summary>
    public readonly struct WeaponAttackContext
    {
        /// <summary> 创建一次攻击快照。 </summary>
        public WeaponAttackContext(
            Transform attacker,
            WeaponConfig weapon,
            float attackMultiplier,
            Ray aimRay,
            Vector3 attackOrigin)
        {
            Attacker = attacker;
            Weapon = weapon;
            AttackMultiplier = attackMultiplier;
            AimRay = aimRay;
            AttackOrigin = attackOrigin;
        }

        /// <summary> 发起攻击的角色根节点。 </summary>
        public Transform Attacker { get; }

        /// <summary> 本次锁定的武器配置。 </summary>
        public WeaponConfig Weapon { get; }

        /// <summary> 本次锁定的攻击倍率。 </summary>
        public float AttackMultiplier { get; }

        /// <summary> 攻击提交时锁定的世界空间准星射线。 </summary>
        public Ray AimRay { get; }

        /// <summary> 动画命中帧读取的实际武器攻击起点。 </summary>
        public Vector3 AttackOrigin { get; }
    }

    /// <summary> 当前武器模型的攻击起点提供者；由表现层缓存枪口，战斗层只消费位置。 </summary>
    public interface IAttackOriginProvider
    {
        /// <summary> 尝试返回指定武器当前实例的世界空间攻击起点。 </summary>
        bool TryGetAttackOrigin(WeaponConfig weapon, out Vector3 origin);
    }

    /// <summary> 弹道查询命中快照，避免测试依赖 Unity 内部只读的 RaycastHit 字段。 </summary>
    public readonly struct CombatHit
    {
        /// <summary> 创建弹道命中快照。 </summary>
        public CombatHit(Collider collider, Vector3 point, float distance)
        {
            Collider = collider;
            Point = point;
            Distance = distance;
        }

        /// <summary> 命中的碰撞体。 </summary>
        public Collider Collider { get; }

        /// <summary> 世界空间命中点。 </summary>
        public Vector3 Point { get; }

        /// <summary> 从查询起点到命中点的距离。 </summary>
        public float Distance { get; }
    }

    /// <summary> 弹道物理查询抽象，允许无场景验收注入确定性的命中结果。 </summary>
    public interface ICombatPhysics
    {
        /// <summary> 查找射线中最近的非攻击者命中。 </summary>
        bool TryGetFirstExternalHit(
            Ray ray,
            float distance,
            int layerMask,
            Transform attacker,
            out CombatHit nearestHit);

        /// <summary> 检查枪口是否与攻击者以外的碰撞体重叠。 </summary>
        bool IsMuzzleBlocked(Vector3 origin, float radius, int layerMask, Transform attacker);
    }

    /// <summary>
    /// 武器行为策略——近战/枪械各实现一套攻击逻辑，保持 Combat → Role 单向依赖。
    /// </summary>
    public interface IWeaponBehavior
    {
        /// <summary> 武器行为类型。 </summary>
        WeaponType Type { get; }

        /// <summary> 执行一次攻击：命中判定并造成伤害。 </summary>
        void Attack(in WeaponAttackContext context);
    }
}
