using UnityEngine;

namespace Combat
{
    /// <summary>
    /// 近战行为——OverlapSphere 范围判定，命中范围内所有可受伤目标
    /// </summary>
    public class MeleeWeaponBehavior : IWeaponBehavior
    {
        public WeaponType Type => WeaponType.Melee;

        // 每个行为实例独占缓冲区，连续攻击零分配且避免嵌套伤害回调污染其他角色的去重状态。
        private readonly Collider[] _hitBuffer = new Collider[32];
        private readonly IDamageable[] _damagedBuffer = new IDamageable[32];

        /// <summary> 执行一次无分配的近战范围攻击。 </summary>
        public void Attack(in WeaponAttackContext context)
        {
            Transform attacker = context.Attacker;
            WeaponConfig weapon = context.Weapon;
            if (attacker == null || weapon == null) return;

            float damage = weapon.damage * context.AttackMultiplier;
            Faction sourceFaction = DamageContext.ResolveFaction(attacker);

            // 以角色前方为圆心扫一个球形范围（半径 = 攻击范围）
            Vector3 center = attacker.position + attacker.forward * (weapon.range * 0.5f);
            float radius = weapon.range;

            int count = Physics.OverlapSphereNonAlloc(center, radius, _hitBuffer, weapon.hitMask);
            int damagedCount = 0;

            // 同一目标只扣一次血；固定缓冲区线性去重，避免每次攻击 new HashSet。
            for (int i = 0; i < count; i++)
            {
                Collider hit = _hitBuffer[i];
                if (hit == null) continue;

                // 过滤攻击者自身：角色身上的碰撞体不会误伤自己。
                if (hit.transform.IsChildOf(attacker)) continue;

                IDamageable target = hit.GetComponentInParent<IDamageable>();
                if (target == null || ContainsTarget(target, damagedCount)) continue;
                if (damagedCount >= _damagedBuffer.Length) continue;
                _damagedBuffer[damagedCount++] = target;

                Vector3 dir = hit.transform.position - attacker.position;
                if (dir.sqrMagnitude < 0.0001f) dir = attacker.forward;
                else dir.Normalize();

                target.TakeDamage(new DamageContext
                {
                    amount = damage,
                    attacker = attacker.gameObject,
                    sourceFaction = sourceFaction,
                    hitPoint = hit.transform.position,
                    direction = dir,
                });
            }

            for (int i = 0; i < damagedCount; i++)
                _damagedBuffer[i] = null;
        }

        /// <summary> 检查固定目标缓冲区中是否已有同一伤害对象。 </summary>
        private bool ContainsTarget(IDamageable target, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(_damagedBuffer[i], target)) return true;
            }
            return false;
        }
    }
}
