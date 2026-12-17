using Combat;
using Role.Core;
using Role.StateMachine;
using UnityEngine;
using UnityEngine.Animations;

namespace Role.Controllers
{
    /// <summary>
    /// 角色动画表现层——把逻辑层事件翻译成 Animator 调用，并负责武器模型挂载。
    ///
    /// 设计意图：玩法逻辑（装备切换、攻击冷却、伤害结算）与表现完全解耦。
    /// 本组件只做「事件/语义 → Animator 参数」的映射，不含任何玩法判断；
    /// 缺失动画或 Animator 时逻辑层照常运行（所有调用均判空）。
    ///
    /// 武器模型采用「常驻、不销毁」策略：
    ///   - 近战双刀（Weapon_Katana_mini_R/L）是角色自带的常驻模型，切枪时收进左右腰侧的静态挂点
    ///     （Waist_R_Socket / Waist_L_Socket，位于 root 下，姿态取 TK_Put 收刀末帧的 add_weapon_r/l），
    ///     切回近战时移回左右手，全程不销毁、不关闭。
    ///     注意：不能把 add_weapon_r/l 当收纳点——那两个节点会被近战动画驱动，枪械动画集不驱动它们，
    ///     切枪后会停在近战动画最后一帧的位置；T 字绑定姿态也不是收刀后的腰侧姿态。
    ///   - 枪械是懒加载的唯一常驻实例，切近战时收进背部（Put_Socket_Rifle），切回远程时移到右手，
    ///     丢弃时才真正销毁。
    ///
    /// 上半身语义由 UpperBodyStateMachine 驱动：本组件实现 IUpperBodyAnimationSink，
    /// 被 CharacterRoot.Awake 通过 GetComponentInChildren 自动发现并注入。
    ///
    /// 需要的 Animator 参数：
    ///   Attack (Trigger)      攻击（近战集表现挥砍，枪械集表现射击）
    ///   Die (Trigger)         死亡
    ///   Hit (Trigger)         受击
    ///   MoveX / MoveY (Float) 仅枪械动画集需要：本地空间移动方向，驱动八方向 2D Blend Tree。
    ///                         近战集沿用 FullBody 状态机已有的 Speed / IsGrounded，本组件不写。
    ///   IsAiming (Bool)       仅枪械动画集需要：true = 瞄准套（按住瞄准键，或远程开火后的自动保持期）。
    ///
    /// 动画集分三层：近战 / 枪械未瞄准 / 枪械瞄准。
    /// 「近战 ↔ 枪械」用两个独立 RuntimeAnimatorController 整体切换（Blend Tree 维度不同，结构不兼容）；
    /// 「枪械未瞄准 ↔ 枪械瞄准」**必须在同一个枪械 controller 内部用 IsAiming 切子状态机**——
    /// 整体替换 runtimeAnimatorController 会重置状态机，按住/松开瞄准键时会把攻击、受击动画打断。
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class CharacterAnimationController : MonoBehaviour, IUpperBodyAnimationSink, IAttackOriginProvider
    {
        /// <summary> 武器模型插槽：双刀有左右手/左右腰四个落点，枪只有右手/背两个落点。 </summary>
        public enum WeaponModelSocket
        {
            RightHand,   // 右手（枪 / 右刀）
            LeftHand,    // 左手（左刀）
            Back,        // 背挂（枪收纳）
            WaistRight,  // 右腰（右刀收纳）
            WaistLeft    // 左腰（左刀收纳）
        }

        [Header("动画")]
        [SerializeField] private Animator animator;           // 留空则取 CharacterRoot.Animator

        [Header("默认动画控制器（按武器类型回退；留空则不切换）")]
        [Tooltip("武器自身的 WeaponConfig.animatorController 优先，这里只是没配时的兜底")]
        [SerializeField] private RuntimeAnimatorController meleeController;  // 近战：1D Blend Tree（Speed）
        [SerializeField] private RuntimeAnimatorController rangedController; // 枪械：2D 八方向（MoveX/MoveY）

        [Header("武器挂点")]
        [Tooltip("右手挂点（Hand_R_Socket），枪与右刀共用；留空则用 EquipmentController 的右手挂点")]
        [SerializeField] private Transform rightHandAttachPoint;
        [Tooltip("左手挂点（Hand_L_Socket），左刀持刀用")]
        [SerializeField] private Transform leftHandAttachPoint;
        [Tooltip("背挂点（Put_Socket_Rifle），枪收纳用")]
        [SerializeField] private Transform backAttachPoint;
        [Tooltip("右腰挂点（静态节点 Waist_R_Socket，不要用动画驱动的 add_weapon_r），右刀收纳用")]
        [SerializeField] private Transform waistRightAttachPoint;
        [Tooltip("左腰挂点（静态节点 Waist_L_Socket，不要用动画驱动的 add_weapon_l），左刀收纳用")]
        [SerializeField] private Transform waistLeftAttachPoint;

        [Header("近战双刀（角色自带，常驻不销毁）")]
        [Tooltip("右刀模型（Weapon_Katana_mini_R），常驻，切枪时收进右腰")]
        [SerializeField] private Transform meleeKnifeRight;
        [Tooltip("左刀模型（Weapon_Katana_mini_L），常驻，切枪时收进左腰")]
        [SerializeField] private Transform meleeKnifeLeft;

        // Animator 参数名哈希（避免每帧字符串查找）
        private static readonly int HashAttack = Animator.StringToHash("Attack");
        private static readonly int HashDie = Animator.StringToHash("Die");
        private static readonly int HashHit = Animator.StringToHash("Hit");
        private static readonly int HashMoveX = Animator.StringToHash("MoveX");
        private static readonly int HashMoveY = Animator.StringToHash("MoveY");
        private static readonly int HashIsAiming = Animator.StringToHash("IsAiming");
        private static readonly int HashPutWeapon = Animator.StringToHash("PutWeapon");
        private static readonly int HashTakeWeapon = Animator.StringToHash("TakeWeapon");
        private static readonly int HashEquipSpeed = Animator.StringToHash("EquipSpeed");
        private static readonly int HashSpeed = Animator.StringToHash("Speed");
        private static readonly int HashIsGrounded = Animator.StringToHash("IsGrounded");

        // 换装剪辑的匹配关键字：两套动画集命名不同（近战 TK_Take / 枪械 TakeGun），只能按关键字找
        private const string TakeClipKeyword = "Take";
        private const string PutClipKeyword = "Put";

        // 换装动画的播放速度区间：剪辑长度异常时兜底，避免动作被拉到鬼畜或几乎不动
        private const float MIN_EQUIP_SPEED = 0.5f;
        private const float MAX_EQUIP_SPEED = 6f;

        /// <summary>
        /// 最近一次下发的上半身姿态。换 controller 会把 Animator 参数重置回默认值，
        /// 故切完动画集必须重发一次，否则「持枪瞄准中切武器」会丢掉瞄准套。
        /// </summary>
        private UpperBodyMode _currentMode = UpperBodyMode.Inactive;

        private CharacterRoot _character;
        private EquipmentController _equipment;
        private HealthController _health;

        // 枪械：远程武器的唯一常驻实例（懒加载，丢弃时才销毁）
        private GameObject _rangedModel;
        private WeaponConfig _rangedWeapon;
        private Transform _rangedMuzzle;
        private Quaternion _rangedModelLocalRotation = Quaternion.identity;
        private Vector3 _rangedModelLocalScale = Vector3.one;
        private WeaponModelSocket _rangedSocket = WeaponModelSocket.RightHand;

        // 双刀：角色自带常驻模型，当前是否在手上；以及各自 Prefab 自带的局部旋转/缩放
        private bool _knivesInHands = true;
        private Quaternion _knifeRightLocalRotation = Quaternion.identity;
        private Vector3 _knifeRightLocalScale = Vector3.one;
        private Quaternion _knifeLeftLocalRotation = Quaternion.identity;
        private Vector3 _knifeLeftLocalScale = Vector3.one;

        private readonly System.Collections.Generic.HashSet<int> _warnedMissingMuzzleWeaponIds =
            new System.Collections.Generic.HashSet<int>();
        private readonly System.Collections.Generic.HashSet<int> _warnedMissingSocketIds =
            new System.Collections.Generic.HashSet<int>();
        private bool _isUnequipInProgress;
        private bool _ignoreStorageSocketCommands;
        private bool _isDeadPresentation;
        private bool _isSubscribed;
        private bool _started;

        /// <summary> 远程武器（枪）的常驻模型实例；未装备过枪时为 null。供场景诊断与自动验收查询。 </summary>
        public GameObject RangedModel => _rangedModel;

        /// <summary> 枪当前实际所在插槽；缺右挂点时回退为右手。 </summary>
        public WeaponModelSocket RangedModelSocket => _rangedSocket;

        /// <summary> 右刀模型引用（角色自带，常驻）。 </summary>
        public Transform MeleeKnifeRight => meleeKnifeRight;

        /// <summary> 左刀模型引用（角色自带，常驻）。 </summary>
        public Transform MeleeKnifeLeft => meleeKnifeLeft;

        /// <summary> 双刀当前是否在手上（false = 已收进腰侧）。 </summary>
        public bool KnivesInHands => _knivesInHands;

        // 当前 Animator Controller 的参数能力；仅在 controller 变化时扫描一次，热路径只读 bool。
        private bool _hasAttackParameter;
        private bool _hasDieParameter;
        private bool _hasHitParameter;
        private bool _hasMoveParameters;
        private bool _hasAimParameter;
        private bool _hasEquipParameters;
        private bool _hasLocomotionParameters;

        private void Awake()
        {
            // 表现组件既可挂角色根节点，也可挂 Animator 子模型；统一向父级解析角色根。
            _character = GetComponentInParent<CharacterRoot>();
            if (animator == null)
                animator = GetComponent<Animator>();
            CacheKnifeTransforms();
        }

        /// <summary> 缓存双刀 Prefab 自带的局部旋转与缩放；重挂后据此恢复，插槽朝向负责姿态差异。 </summary>
        private void CacheKnifeTransforms()
        {
            if (meleeKnifeRight != null)
            {
                _knifeRightLocalRotation = meleeKnifeRight.localRotation;
                _knifeRightLocalScale = meleeKnifeRight.localScale;
            }
            if (meleeKnifeLeft != null)
            {
                _knifeLeftLocalRotation = meleeKnifeLeft.localRotation;
                _knifeLeftLocalScale = meleeKnifeLeft.localScale;
            }
        }

        // 依赖在 Start 获取：确保所有 Awake 完成（EquipmentController.Init 由 CharacterRoot.Awake 调用），
        // 避免脚本 Awake 顺序不确定导致拿到 null
        private void Start()
        {
            if (_character == null) return;

            _equipment = _character.Equipment;
            _health = _character.Health;

            if (animator == null) animator = _character.Animator;
            if (rightHandAttachPoint == null && _equipment != null)
                rightHandAttachPoint = _equipment.RightHandAttachPoint;

            RefreshAnimatorParameterCapabilities();

            // Start 执行顺序不确定：CharacterRoot 可能已下发过姿态，这里补一次保证参数与缓存一致
            WriteAimParameter();

            _started = true;
            SubscribeEvents();
            SynchronizePresentationState();
        }

        /// <summary>
        /// 枪械动画集用 2D 八方向 Blend Tree，需每帧写入本地空间移动方向。
        /// 近战动画集走 1D（Speed / IsGrounded，由 FullBody 状态机写入），此处不写，
        /// 避免对不存在的参数调用 SetFloat 产生告警。
        /// </summary>
        private void Update()
        {
            if (animator == null || _equipment == null) return;

            WeaponConfig weapon = _equipment.CurrentWeapon;
            if (weapon == null || weapon.type != WeaponType.Ranged || !_hasMoveParameters) return;

            IInputProvider input = _character != null ? _character.inputProvider : null;
            Vector3 worldDir = input != null ? input.MoveDirection : Vector3.zero;

            // 世界方向转角色本地空间：x = 左右，z = 前后，对应 2D Blend Tree 的 MoveX / MoveY
            Vector3 localDir = _character.transform.InverseTransformDirection(worldDir);
            animator.SetFloat(HashMoveX, localDir.x);
            animator.SetFloat(HashMoveY, localDir.z);
        }

        /// <summary> FullBody 状态写入基础移动参数；当前 Controller 不满足契约时安全跳过 </summary>
        public void SetLocomotion(float speed, bool isGrounded)
        {
            if (animator == null || !_hasLocomotionParameters) return;
            animator.SetFloat(HashSpeed, speed);
            animator.SetBool(HashIsGrounded, isGrounded);
        }

        /// <summary> 跳跃/下落只更新落地状态 </summary>
        public void SetGrounded(bool isGrounded)
        {
            if (animator == null || !_hasLocomotionParameters) return;
            animator.SetBool(HashIsGrounded, isGrounded);
        }

        private void OnEnable()
        {
            // 首次 OnEnable 早于 Start，依赖尚未解析时会安全跳过；Start 会再次调用。
            SubscribeEvents();
            if (_started)
                SynchronizePresentationState();
        }

        private void OnDisable()
        {
            UnsubscribeEvents();
            _isLeftHandIkRequested = false;
        }

        private void OnDestroy()
        {
            UnsubscribeEvents();
        }

        private void SubscribeEvents()
        {
            if (_isSubscribed) return;

            if (_equipment != null)
            {
                _equipment.WeaponEquipped += HandleWeaponEquipped;
                _equipment.AttackCommitted += HandleAttackCommitted;
                _equipment.UnequipStarted += HandleUnequipStarted;
                _equipment.UnequipCancelled += HandleUnequipCancelled;
                _equipment.WeaponDropped += HandleWeaponDropped;
            }
            if (_health != null)
            {
                _health.Damaged += HandleDamaged;
                _health.Died += HandleDied;
                _health.HealthReset += HandleHealthReset;
            }
            _isSubscribed = _equipment != null || _health != null;
        }

        private void UnsubscribeEvents()
        {
            if (!_isSubscribed) return;

            if (_equipment != null)
            {
                _equipment.WeaponEquipped -= HandleWeaponEquipped;
                _equipment.AttackCommitted -= HandleAttackCommitted;
                _equipment.UnequipStarted -= HandleUnequipStarted;
                _equipment.UnequipCancelled -= HandleUnequipCancelled;
                _equipment.WeaponDropped -= HandleWeaponDropped;
            }
            if (_health != null)
            {
                _health.Damaged -= HandleDamaged;
                _health.Died -= HandleDied;
                _health.HealthReset -= HandleHealthReset;
            }
            _isSubscribed = false;
        }

        /// <summary> 重新启用后从逻辑事实重建表现，补偿禁用期间错过的装备/死亡事件 </summary>
        private void SynchronizePresentationState()
        {
            WeaponConfig weapon = _equipment != null ? _equipment.CurrentWeapon : null;
            _isUnequipInProgress = false;
            _ignoreStorageSocketCommands = false;
            _isDeadPresentation = _health != null && _health.IsDead;
            ApplyAnimationSet(weapon);
            ApplyFinalWeaponPose(weapon);
            SynchronizeLocomotionState();
            WriteAimParameter();
            if (_health != null)
            {
                if (_health.IsDead)
                    HandleDied();
                else
                    RestoreAliveAnimatorState();
            }
        }

        private void SynchronizeLocomotionState()
        {
            if (_character == null || _character.fullBodySM == null) return;

            float speed = 0f;
            if (_character.fullBodySM.GetCurrentState<Role.States.FullBody.RunState>() != null)
                speed = 1f;
            else if (_character.fullBodySM.GetCurrentState<Role.States.FullBody.WalkState>() != null)
                speed = 0.5f;

            bool grounded = _character.fullBodySM.GetCurrentState<Role.States.FullBody.JumpState>() == null
                && _character.fullBodySM.GetCurrentState<Role.States.FullBody.FallState>() == null;
            SetLocomotion(speed, grounded);
        }

        // ===== 逻辑事件 → 动画 =====

        /// <summary>
        /// 换装第一段：逻辑层开始收起旧武器（此时动画集还没换）。
        /// 表现层在**旧**动画集上播「收武器」，等逻辑层的 putDuration 走完才落位。
        /// </summary>
        private void HandleUnequipStarted(WeaponConfig oldWeapon)
        {
            if (oldWeapon == null || _equipment == null) return;
            _isUnequipInProgress = true;
            _ignoreStorageSocketCommands = false;
            PlayEquipAnimation(HashPutWeapon, PutClipKeyword, _equipment.PutDuration);
        }

        /// <summary> 收起流程被取消时立即恢复当前武器到正确姿态，并忽略旧 Put 剪辑迟到的收纳事件。 </summary>
        private void HandleUnequipCancelled(WeaponConfig oldWeapon)
        {
            if (oldWeapon == null) return;
            _isUnequipInProgress = false;
            _ignoreStorageSocketCommands = true;
            if (_isDeadPresentation) return;
            // 取消时被收起的武器仍是当前武器（逻辑层此时尚未切换），直接用它恢复姿态即可。
            ApplyFinalWeaponPose(oldWeapon);
        }

        /// <summary>
        /// 武器切换完成：切换动画集 + 把所有武器模型放到最终正确姿态 + 播换装第二段（掏出新武器）。
        /// 双刀/枪均为常驻模型，此处只重挂插槽、不销毁。
        /// </summary>
        private void HandleWeaponEquipped(WeaponConfig oldWeapon, WeaponConfig newWeapon)
        {
            // 正常 Put→Take 时，枪从背挂点开始「掏出」（take 动画再把枪拉到手上）；
            // 首次装备、丢弃接替等硬切则直接在右手生成。
            bool wasUnequipping = _isUnequipInProgress;
            _isUnequipInProgress = false;
            _ignoreStorageSocketCommands = false;
            ApplyAnimationSet(newWeapon);

            if (newWeapon != null && newWeapon.type == WeaponType.Ranged)
            {
                EnsureRangedModel(newWeapon);
                ApplyRangedSocket(wasUnequipping ? WeaponModelSocket.Back : WeaponModelSocket.RightHand);
                ApplyKnifeSocket(false);
            }
            else
            {
                ApplyKnifeSocket(true);
                ApplyRangedSocket(WeaponModelSocket.Back);
            }

            // 必须在 ApplyAnimationSet 之后触发：换 runtimeAnimatorController 会重置 Animator 参数，
            // 先设的 Trigger 会被清掉。空手（三槽全空）时没有武器可掏，直接跳过。
            if (newWeapon != null && _equipment != null && _equipment.TakeDuration > 0f)
                PlayEquipAnimation(HashTakeWeapon, TakeClipKeyword, _equipment.TakeDuration);
        }

        /// <summary> 丢弃武器：枪被丢弃时销毁其常驻模型（与切换不同，丢弃不再保留）；近战双刀是角色自带，不受影响。 </summary>
        private void HandleWeaponDropped(WeaponConfig dropped)
        {
            if (dropped == null || dropped.type != WeaponType.Ranged || dropped != _rangedWeapon) return;
            DestroyRangedModel();
        }

        // ===== 换装动画 =====

        /// <summary>
        /// 播一次换装动画（收武器 / 掏出武器）。
        ///
        /// 播放速度按「剪辑时长 ÷ 逻辑时长」对齐：动画恰好演完时逻辑层才解锁攻击。
        /// 不对齐的话会出现两种错帧——动画还没演完就能开枪，或者攻击 Trigger 在 Take 状态里
        /// 排队（Take 没有 Attack 转出），等回到待机才突然挥一刀。
        /// 目标时长为 0 或找不到剪辑时不改速度，退回动画集内置的 1 倍速。
        /// </summary>
        private void PlayEquipAnimation(int triggerHash, string clipKeyword, float targetDuration)
        {
            if (animator == null || !_hasEquipParameters) return;

            float speed = 1f;
            if (targetDuration > 0f)
            {
                float clipLength = FindClipLength(clipKeyword);
                if (clipLength > 0f)
                    speed = Mathf.Clamp(clipLength / targetDuration, MIN_EQUIP_SPEED, MAX_EQUIP_SPEED);
            }

            animator.SetFloat(HashEquipSpeed, speed);
            animator.SetTrigger(triggerHash);
        }

        /// <summary> 在当前动画集里按关键字找换装剪辑时长；找不到返回 0（调用方退回 1 倍速） </summary>
        private float FindClipLength(string clipKeyword)
        {
            RuntimeAnimatorController controller = animator.runtimeAnimatorController;
            if (controller == null) return 0f;

            AnimationClip[] clips = controller.animationClips;
            if (clips == null) return 0f;

            for (int i = 0; i < clips.Length; i++)
            {
                AnimationClip clip = clips[i];
                if (clip == null) continue;
                if (clip.name.IndexOf(clipKeyword, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return clip.length;
            }

            return 0f;
        }

        /// <summary>
        /// 扫描当前 Controller 的参数契约。animator.parameters 会分配数组，因此只在 Start/换 Controller 时调用；
        /// 后续 Update 与事件路径只读缓存 bool，既避免 GC，也避免向不存在/类型错误的参数写值。
        /// </summary>
        private void RefreshAnimatorParameterCapabilities()
        {
            _hasAttackParameter = false;
            _hasDieParameter = false;
            _hasHitParameter = false;
            _hasMoveParameters = false;
            _hasAimParameter = false;
            _hasEquipParameters = false;
            _hasLocomotionParameters = false;
            if (animator == null) return;

            AnimatorControllerParameter[] parameters = animator.parameters;
            if (parameters == null) return;

            bool hasMoveX = false;
            bool hasMoveY = false;
            bool hasPut = false;
            bool hasTake = false;
            bool hasEquipSpeed = false;
            bool hasSpeed = false;
            bool hasGrounded = false;

            for (int i = 0; i < parameters.Length; i++)
            {
                AnimatorControllerParameter parameter = parameters[i];
                int hash = parameter.nameHash;
                AnimatorControllerParameterType type = parameter.type;

                if (hash == HashAttack) _hasAttackParameter = type == AnimatorControllerParameterType.Trigger;
                else if (hash == HashDie) _hasDieParameter = type == AnimatorControllerParameterType.Trigger;
                else if (hash == HashHit) _hasHitParameter = type == AnimatorControllerParameterType.Trigger;
                else if (hash == HashMoveX) hasMoveX = type == AnimatorControllerParameterType.Float;
                else if (hash == HashMoveY) hasMoveY = type == AnimatorControllerParameterType.Float;
                else if (hash == HashIsAiming) _hasAimParameter = type == AnimatorControllerParameterType.Bool;
                else if (hash == HashPutWeapon) hasPut = type == AnimatorControllerParameterType.Trigger;
                else if (hash == HashTakeWeapon) hasTake = type == AnimatorControllerParameterType.Trigger;
                else if (hash == HashEquipSpeed) hasEquipSpeed = type == AnimatorControllerParameterType.Float;
                else if (hash == HashSpeed) hasSpeed = type == AnimatorControllerParameterType.Float;
                else if (hash == HashIsGrounded) hasGrounded = type == AnimatorControllerParameterType.Bool;
            }

            _hasMoveParameters = hasMoveX && hasMoveY;
            _hasEquipParameters = hasPut && hasTake && hasEquipSpeed;
            _hasLocomotionParameters = hasSpeed && hasGrounded;

            bool isRanged = _equipment != null
                && _equipment.CurrentWeapon != null
                && _equipment.CurrentWeapon.type == WeaponType.Ranged;
            if (!_hasAttackParameter || !_hasDieParameter || !_hasHitParameter || !_hasLocomotionParameters
                || (isRanged && (!_hasMoveParameters || !_hasAimParameter)))
            {
                Debug.LogWarning(
                    "[CharacterAnimationController] 当前 Animator Controller 参数契约不完整，" +
                    "请检查 Attack/Hit/Die/Speed/IsGrounded，以及枪械的 MoveX/MoveY/IsAiming 类型",
                    this);
            }
        }

        /// <summary>
        /// 按武器类型整体切换动画集（近战一套 / 枪械一套）。
        /// 两者共用同一套状态机结构与参数名，只替换 clip，因此切换后 Attack/Fire/Die/Hit 等调用不受影响。
        /// 注意：切换 runtimeAnimatorController 会重置状态机，故仅在目标不同时才切，避免无谓重置。
        /// </summary>
        private void ApplyAnimationSet(WeaponConfig weapon)
        {
            if (animator == null) return;

            _isLeftHandIkRequested = false;
            RuntimeAnimatorController target = ResolveController(weapon);

            // 未配置对应的动画集时保持现状，兼容只做了一套动画的情况；
            // 目标相同时不切，避免无谓的状态机重置
            if (target != null && animator.runtimeAnimatorController != target)
                animator.runtimeAnimatorController = target;

            // 参数构成随 controller 变，重新探测一次能力，后续热路径只读 bool
            RefreshAnimatorParameterCapabilities();

            // 换 controller 会重置 Animator 参数，故切完重发一次瞄准参数
            WriteAimParameter();
        }

        /// <summary>
        /// 决定一把武器用哪套动画集：武器自身配置优先（同一类型可有多把武器各配一套），
        /// 未配置时按 type 回退到 Inspector 上的默认集。
        ///
        /// 空手（未装备 / 刚丢弃）回退到近战集，而不是返回 null——返回 null 会被上层当作
        /// 「没配置动画集，保持现状」，于是丢枪后一直停在枪械集上，空手也播持枪动作。
        /// </summary>
        private RuntimeAnimatorController ResolveController(WeaponConfig weapon)
        {
            if (weapon == null) return meleeController;
            if (weapon.animatorController != null) return weapon.animatorController;

            return weapon.type == WeaponType.Ranged ? rangedController : meleeController;
        }

        /// <summary>
        /// 攻击提交：近战与远程统一走 Attack 状态。
        /// 具体播什么由动画集决定——近战集把 Attack 映射为挥砍，枪械集映射为射击，
        /// 因此无需为远程单独建 Fire 状态。
        /// </summary>
        private void HandleAttackCommitted(WeaponConfig weapon)
        {
            if (weapon == null || animator == null || !_hasAttackParameter) return;
            animator.SetTrigger(HashAttack);
        }

        private void HandleDamaged(float remainingHealth)
        {
            // 致命伤紧接着会触发 Died；不再同栈叠加 Hit 与 Die 两个 Trigger。
            if (remainingHealth <= 0f || animator == null || !_hasHitParameter) return;
            animator.SetTrigger(HashHit);
        }

        private void HandleDied()
        {
            _isLeftHandIkRequested = false;
            _isDeadPresentation = true;
            _isUnequipInProgress = false;
            // 死亡统一收纳：双刀收腰、枪收背，常驻模型都不销毁。
            ApplyKnifeSocket(false);
            ApplyRangedSocket(WeaponModelSocket.Back);
            if (animator == null || !_hasDieParameter) return;

            if (_hasHitParameter) animator.ResetTrigger(HashHit);
            if (_hasAttackParameter) animator.ResetTrigger(HashAttack);
            if (_hasEquipParameters)
            {
                animator.ResetTrigger(HashPutWeapon);
                animator.ResetTrigger(HashTakeWeapon);
            }
            animator.SetTrigger(HashDie);
        }

        private void HandleHealthReset()
        {
            RestoreAliveAnimatorState();
        }

        private void RestoreAliveAnimatorState()
        {
            _isLeftHandIkRequested = false;
            _isDeadPresentation = false;
            _isUnequipInProgress = false;
            _ignoreStorageSocketCommands = false;
            ApplyFinalWeaponPose(_equipment != null ? _equipment.CurrentWeapon : null);
            if (animator == null) return;

            // 复活/重新启用是低频显式操作，允许 Rebind 清理死亡状态与残留 Trigger。
            animator.Rebind();
            animator.Update(0f);
            RefreshAnimatorParameterCapabilities();
            SynchronizeLocomotionState();
            WriteAimParameter();
        }

        // ===== 武器模型（常驻，不销毁）=====

        /// <summary> 把所有武器模型摆到与当前装备武器一致的最终姿态；双刀与枪只重挂插槽，不销毁。 </summary>
        private void ApplyFinalWeaponPose(WeaponConfig weapon)
        {
            if (weapon != null && weapon.type == WeaponType.Ranged)
            {
                EnsureRangedModel(weapon);
                ApplyRangedSocket(WeaponModelSocket.RightHand);
                ApplyKnifeSocket(false);
            }
            else
            {
                ApplyKnifeSocket(true);
                ApplyRangedSocket(WeaponModelSocket.Back);
            }
        }

        /// <summary> 懒加载枪械唯一常驻实例；已生成或未配置模型/挂点时安全跳过。 </summary>
        private void EnsureRangedModel(WeaponConfig weapon)
        {
            if (_rangedModel != null) return;
            if (weapon == null || weapon.modelPrefab == null)
            {
                WarnMissingMuzzleOnce(weapon);
                return;
            }

            _rangedModel = Instantiate(weapon.modelPrefab);
            Transform modelTransform = _rangedModel.transform;
            _rangedModelLocalRotation = modelTransform.localRotation;
            _rangedModelLocalScale = modelTransform.localScale;
            DisableLegacyParentConstraints(_rangedModel);
            _rangedWeapon = weapon;
            CacheRangedMuzzle(weapon);
        }

        /// <summary> 销毁枪械常驻实例；仅在丢弃远程武器时调用（切换不销毁）。 </summary>
        private void DestroyRangedModel()
        {
            GameObject oldModel = _rangedModel;
            _rangedModel = null;
            _rangedMuzzle = null;
            _rangedWeapon = null;
            _rangedSocket = WeaponModelSocket.RightHand;
            if (oldModel == null) return;

            if (Application.isPlaying)
                Destroy(oldModel);
            else
                DestroyImmediate(oldModel);
        }

        /// <summary> 旧资产用 ParentConstraint 切插槽；运行时实例改由直接父子挂载统一管理。 </summary>
        private static void DisableLegacyParentConstraints(GameObject model)
        {
            ParentConstraint[] constraints = model.GetComponentsInChildren<ParentConstraint>(true);
            for (int i = 0; i < constraints.Length; i++)
            {
                constraints[i].constraintActive = false;
                constraints[i].enabled = false;
            }
        }

        /// <summary> 把枪械常驻实例重挂到目标插槽，并恢复 Prefab 自带的旋转与缩放。 </summary>
        private void ApplyRangedSocket(WeaponModelSocket requestedSocket)
        {
            WeaponModelSocket actualSocket = requestedSocket;
            Transform target = GetSocketTransform(actualSocket);
            if (target == null && actualSocket != WeaponModelSocket.RightHand)
            {
                WarnMissingSocketOnce(actualSocket);
                actualSocket = WeaponModelSocket.RightHand;
                target = GetSocketTransform(actualSocket);
            }

            _rangedSocket = actualSocket;
            if (target == null)
            {
                WarnMissingSocketOnce(actualSocket);
                return;
            }
            if (_rangedModel == null) return;

            Transform modelTransform = _rangedModel.transform;
            modelTransform.SetParent(target, false);
            modelTransform.localPosition = Vector3.zero;
            modelTransform.localRotation = _rangedModelLocalRotation;
            modelTransform.localScale = _rangedModelLocalScale;
        }

        /// <summary> 把双刀统一摆到「手上」或「腰侧」；插槽朝向负责姿态差异，刀只保持 Prefab 自带旋转。 </summary>
        private void ApplyKnifeSocket(bool inHands)
        {
            _knivesInHands = inHands;
            if (meleeKnifeRight != null)
            {
                Transform target = inHands ? rightHandAttachPoint : waistRightAttachPoint;
                WeaponModelSocket socket = inHands ? WeaponModelSocket.RightHand : WeaponModelSocket.WaistRight;
                ReparentKnife(meleeKnifeRight, target, socket, _knifeRightLocalRotation, _knifeRightLocalScale);
            }
            if (meleeKnifeLeft != null)
            {
                Transform target = inHands ? leftHandAttachPoint : waistLeftAttachPoint;
                WeaponModelSocket socket = inHands ? WeaponModelSocket.LeftHand : WeaponModelSocket.WaistLeft;
                ReparentKnife(meleeKnifeLeft, target, socket, _knifeLeftLocalRotation, _knifeLeftLocalScale);
            }
        }

        /// <summary> 重挂单把刀到目标插槽；缺挂点时降级到右手，找不到任何可用挂点则告警并保留原位。 </summary>
        private void ReparentKnife(
            Transform knife,
            Transform target,
            WeaponModelSocket socket,
            Quaternion localRotation,
            Vector3 localScale)
        {
            if (target == null && socket != WeaponModelSocket.RightHand)
            {
                WarnMissingSocketOnce(socket);
                target = rightHandAttachPoint;
            }
            if (target == null)
            {
                WarnMissingSocketOnce(socket);
                return;
            }

            knife.SetParent(target, false);
            knife.localPosition = Vector3.zero;
            knife.localRotation = localRotation;
            knife.localScale = localScale;
        }

        /// <summary> 获取插槽引用；只读缓存，不在动画事件或攻击热路径查找层级。 </summary>
        private Transform GetSocketTransform(WeaponModelSocket socket)
        {
            switch (socket)
            {
                case WeaponModelSocket.LeftHand:
                    return leftHandAttachPoint;
                case WeaponModelSocket.Back:
                    return backAttachPoint;
                case WeaponModelSocket.WaistRight:
                    return waistRightAttachPoint;
                case WeaponModelSocket.WaistLeft:
                    return waistLeftAttachPoint;
                case WeaponModelSocket.RightHand:
                default:
                    return rightHandAttachPoint != null
                        ? rightHandAttachPoint
                        : _equipment != null ? _equipment.RightHandAttachPoint : null;
            }
        }

        /// <summary> 缓存枪械实例的枪口；只在武器实例生成时查找一次层级。 </summary>
        private void CacheRangedMuzzle(WeaponConfig weapon)
        {
            _rangedMuzzle = null;
            if (weapon == null || weapon.type != WeaponType.Ranged || _rangedModel == null) return;
            if (!string.IsNullOrWhiteSpace(weapon.muzzleNodePath))
                _rangedMuzzle = _rangedModel.transform.Find(weapon.muzzleNodePath);
            if (_rangedMuzzle == null)
                WarnMissingMuzzleOnce(weapon);
        }

        /// <summary> 缺失插槽每类只警告一次，避免循环剪辑的动画事件刷屏。 </summary>
        private void WarnMissingSocketOnce(WeaponModelSocket socket)
        {
            if (!_warnedMissingSocketIds.Add((int)socket)) return;
            Debug.LogWarning(
                "[CharacterAnimationController] 缺少武器插槽 " + socket + "，模型将回退到可用挂点",
                this);
        }

        /// <summary> 返回当前枪械缓存的枪口；缺失时回退右手挂点，不在攻击热路径查找节点。 </summary>
        public bool TryGetAttackOrigin(WeaponConfig weapon, out Vector3 origin)
        {
            if (weapon != null && weapon == _rangedWeapon && _rangedMuzzle != null
                && _rangedSocket == WeaponModelSocket.RightHand && !_isDeadPresentation)
            {
                origin = _rangedMuzzle.position;
                return true;
            }

            Transform fallback = rightHandAttachPoint;
            if (fallback == null && _equipment != null)
                fallback = _equipment.RightHandAttachPoint;
            if (fallback != null)
            {
                origin = fallback.position;
                WarnMissingMuzzleOnce(weapon);
                return true;
            }

            origin = default;
            WarnMissingMuzzleOnce(weapon);
            return false;
        }

        /// <summary> 每把远程武器每次运行只警告一次枪口配置缺失，避免连续射击刷屏。 </summary>
        private void WarnMissingMuzzleOnce(WeaponConfig weapon)
        {
            if (weapon == null || weapon.type != WeaponType.Ranged) return;
            if (!_warnedMissingMuzzleWeaponIds.Add(weapon.GetInstanceID())) return;

            Debug.LogWarning(
                "[CharacterAnimationController] 远程武器缺少模型、挂点或枪口路径，将回退到可用挂点/角色高度："
                + weapon.name,
                this);
        }

        // ===== IUpperBodyAnimationSink =====

        /// <summary>
        /// 上半身持续姿态 → Animator 参数。
        /// 持刀 / 持枪（未瞄准）之间的区别由整套动画集切换表现，不需要参数；
        /// 只有「枪械瞄准套 ↔ 未瞄准套」这一层要在枪械 controller 内部用 IsAiming 切子状态机。
        /// </summary>
        public void SetUpperBodyMode(UpperBodyMode mode)
        {
            _currentMode = mode;
            WriteAimParameter();
        }

        /// <summary> 写入瞄准参数；切动画集后也要调用——参数会随 controller 切换被重置 </summary>
        private void WriteAimParameter()
        {
            if (animator == null || !_hasAimParameter) return;
            animator.SetBool(HashIsAiming, _currentMode == UpperBodyMode.RangedAiming);
        }

        /// <summary>
        /// 开火同样由动画集的 Attack 状态表现（枪械集已把 Attack 映射为射击动画），
        /// 此处不单独触发 Fire，避免与 Attack 重复触发。
        /// </summary>
        public void PlayUpperBodyAction(UpperBodyAction action) { }

        // ===== 资产包动画事件 =====

        /// <summary> 左手 IK 扶枪请求——由瞄准类剪辑的动画事件置位，供手部 IK 层消费 </summary>
        public bool IsLeftHandIkRequested => _isLeftHandIkRequested;

        // 命令字面量来自 CombatGirls 资产包剪辑内的动画事件参数，不能改名，故集中在此
        private const string CommandToRightHand = "To_Hand_R_Socket";         // 枪切到右手插槽
        private const string CommandToBack = "To_Put_Socket_Rifle";           // 枪切到背挂插槽
        private const string CommandIkOnLeftHandle = "IK_ON_Left_Handle";     // 左手 IK 扶枪：开
        private const string CommandIkOffLeftHandle = "IK_OFF_Left_Handle";   // 左手 IK 扶枪：关

        private bool _isLeftHandIkRequested;

        /// <summary>
        /// 字符串命令入口。Animator 所在物体的 CharacterAnimatorEventRelay 接收 Animation Event 后转发到这里，
        /// 因此本组件可安全挂在角色根节点或模型子节点，不再受 Unity 动画事件同物体限制。
        /// 注意：这些命令只作用于枪械（枪在右手/背挂之间切换）；双刀由控制器按装备状态直接驱动。
        /// </summary>
        public void SwitchSocketByString(string commands)
        {
            if (string.IsNullOrEmpty(commands)) return;

            // 手写拆分而不用 string.Split：瞄准移动时多个剪辑同时在跑，事件会随剪辑循环反复触发，
            // Split 每次都分配数组与子串，按项目零 GC 红线要求避开
            int cursor = 0;
            while (cursor <= commands.Length)
            {
                int comma = commands.IndexOf(',', cursor);
                int end = comma < 0 ? commands.Length : comma;

                DispatchSocketCommand(commands, cursor, end);

                if (comma < 0) break;
                cursor = comma + 1;
            }
        }

        /// <summary>
        /// 单条命令分发。直接父子挂载替代资产包 ParentConstraint 的权重切换，
        /// 保留原始命令与免分配解析，未知命令继续安全忽略。
        /// </summary>
        private void DispatchSocketCommand(string source, int start, int end)
        {
            // 资产包的事件参数带多余空格（YAML 里就写成了 'To_Hand_R_Socket, IK_ON_Left_Handle  '），
            // 先掐掉首尾空白再比对，避免为此分配一个 trim 后的新字符串
            while (start < end && char.IsWhiteSpace(source[start])) start++;
            while (end > start && char.IsWhiteSpace(source[end - 1])) end--;
            if (end <= start) return;

            if (CommandEquals(source, start, end, CommandIkOnLeftHandle))
            {
                _isLeftHandIkRequested = true;
                return;
            }

            if (CommandEquals(source, start, end, CommandIkOffLeftHandle))
            {
                _isLeftHandIkRequested = false;
                return;
            }

            if (CommandEquals(source, start, end, CommandToRightHand))
            {
                if (_isDeadPresentation) return;
                _ignoreStorageSocketCommands = false;
                ApplyRangedSocket(WeaponModelSocket.RightHand);
                return;
            }

            if (_ignoreStorageSocketCommands) return;
            if (CommandEquals(source, start, end, CommandToBack))
                ApplyRangedSocket(WeaponModelSocket.Back);
        }

        /// <summary> 区间子串与期望命令的免分配、忽略大小写比较 </summary>
        private static bool CommandEquals(string source, int start, int end, string expected)
        {
            int length = end - start;
            if (length != expected.Length) return false;
            return string.Compare(source, start, expected, 0, length, System.StringComparison.OrdinalIgnoreCase) == 0;
        }
    }
}
