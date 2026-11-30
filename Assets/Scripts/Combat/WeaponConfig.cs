using UnityEngine;

namespace Combat
{
    /// <summary>
    /// 武器配置——ScriptableObject，纯数据容器
    /// 回家在 Unity 中通过 Create > Combat > Weapon Config 创建资产（锯子/枪各一份）
    /// 装备控制器只持有引用不存数值，不同武器可复用
    /// </summary>
    [CreateAssetMenu(fileName = "WeaponConfig", menuName = "Combat/Weapon Config", order = 0)]
    public class WeaponConfig : ScriptableObject
    {
        [Header("基础")]
        public string weaponName;
        public WeaponType type;
        public WeaponSlot slot;

        [Header("数值")]
        [Min(0f)] public float damage;
        [Min(0f)] public float range;   // 近战=攻击半径，枪械=射程
        [Min(0.01f)] public float attackInterval = 0.5f; // 两次有效攻击之间的基础间隔（秒）

        [Header("命中")]
        [Tooltip("可被命中的目标层掩码；~0=全部。回家可配置为 Enemy/可破坏物等层以过滤地面/UI")]
        public LayerMask hitMask = ~0;

        [Header("远程武器")]
        [Tooltip("勾选后按住攻击键会按 attackInterval 连续射击；近战武器忽略此项")]
        public bool isAutomatic;

        [Tooltip("会阻挡弹道的环境层；远程武器必须包含墙体、地形和掩体，实际查询会与 hitMask 合并")]
        public LayerMask obstructionMask = ~0;

        [Tooltip("枪口节点相对 modelPrefab 根节点的层级路径，例如 Rifle/Muzzle；远程武器不可留空")]
        public string muzzleNodePath = "Muzzle";

        [Tooltip("枪口与外部阻挡体的安全检测半径；0 表示关闭枪口重叠检测")]
        [Min(0f)] public float muzzleClearanceRadius = 0.03f;

        [Tooltip("没有武器模型或挂点时，相对角色根节点向上的攻击起点高度")]
        [Min(0f)] public float fallbackMuzzleHeight = 1.2f;

        [Header("表现层（回家后填）")]
        public GameObject modelPrefab;  // 武器模型，挂到右手挂点

        [Tooltip("这把武器使用的 Animator 控制器；留空则按 type 回退到 CharacterAnimationController 上的默认集")]
        public RuntimeAnimatorController animatorController;
    }
}
