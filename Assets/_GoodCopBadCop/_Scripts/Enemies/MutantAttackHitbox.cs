using GoodCopBadCop.Effects;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Performs an OverlapSphere at the melee hit moment to detect and damage players.
/// Attach to an AttackPoint child of the mutant prefab.
/// Call <see cref="PerformHitScan"/> from the server at the animation's melee frame
/// (via a timed delay in MutantEnemy).
/// </summary>
public class MutantAttackHitbox : MonoBehaviour
{

    // Configuration

    [Tooltip("Radius of the overlap sphere used to detect players on attack.")]
    [SerializeField] private float sphereRadius = 0.8f;

    [Tooltip("Tag used to identify player GameObjects. Must match the Player prefab's tag.")]
    [SerializeField] private string playerTag = "Player";

    [Tooltip("Damage dealt per successful melee hit. Overrides MutantEnemyData when set > 0; otherwise MutantEnemy passes the data value.")]
    [SerializeField] private float damageOverride = 0f;


    // Internal

    private MutantEnemy _owner;

    private static readonly Collider[] OverlapBuffer = new Collider[8];
    private static readonly Collider[] ContactBuffer = new Collider[48];

    private void Awake()
    {
        _owner = GetComponentInParent<MutantEnemy>();
    }


    // Public API

    /// <summary>
    /// Runs an OverlapSphere from this transform and damages any player found.
    /// Must only be called on the server.
    /// </summary>
    /// <param name="damageAmount">Damage to apply; ignored when damageOverride > 0.</param>
    public void PerformHitScan(float damageAmount)
    {
        if (_owner != null && !_owner.IsServer)
        {
            Debug.LogWarning("[MutantAttackHitbox] PerformHitScan called on a non-server instance.", this);
            return;
        }

        float damage = damageOverride > 0f ? damageOverride : damageAmount;

        int hitCount = Physics.OverlapSphereNonAlloc(
            transform.position,
            sphereRadius,
            OverlapBuffer,
            Physics.AllLayers,
            QueryTriggerInteraction.Ignore);

        Debug.Log($"[MutantAttackHitbox] PerformHitScan at {transform.position} radius={sphereRadius} - {hitCount} colliders overlapped.", this);

        DamageFirstTarget(OverlapBuffer, hitCount, damage, null, default);
    }

    // The attack point can be inactive on a suspect. Use the server's actual root pose
    // after NavMesh movement, independent of the client's animated hand transforms.
    public bool PerformContact(MutantEnemy owner, GoodCopBadCop.Enemies.FullMutantAttack attack, float damage, float step = 0f, float startOffset = 0f)
    {
        if (!owner.IsServer || !attack.Enabled || attack.Sweeps) return false;

        Transform origin = owner.transform;
        // Sweep the entire step, including a long frame, before advancing the agent.
        float depth = attack.Reach + step;
        Vector3 centre = origin.position + Vector3.up + origin.forward * (startOffset + depth * 0.5f)
                         + origin.right * attack.LateralCenter;
        int count = Physics.OverlapBoxNonAlloc(centre,
            new Vector3(attack.HalfWidth, 0.85f, depth * 0.5f), ContactBuffer,
            origin.rotation, Physics.AllLayers, QueryTriggerInteraction.Ignore);
        if (attack.Charges)
        {
            // OverlapBox returns colliders in arbitrary order. Resolve the nearest valid root first.
            for (int i = 1; i < count; i++)
            {
                Collider next = ContactBuffer[i];
                float distance = Vector3.Dot(next.transform.root.position - origin.position, origin.forward);
                int j = i;
                while (j > 0 && Vector3.Dot(ContactBuffer[j - 1].transform.root.position - origin.position,
                           origin.forward) > distance)
                {
                    ContactBuffer[j] = ContactBuffer[j - 1];
                    j--;
                }
                ContactBuffer[j] = next;
            }
        }
        return DamageFirstTarget(ContactBuffer, count, damageOverride > 0f ? damageOverride : damage, owner, attack, step, startOffset);
    }

    internal bool SweepContact(MutantEnemy owner, Transform rig, GoodCopBadCop.Enemies.FullMutantAttack attack,
        float previous, float elapsed, float damage)
    {
        if (!owner.IsServer || !attack.Sweeps || previous > attack.SweepEnd || elapsed < attack.ContactTime)
            return false;

        float swingDamage = damageOverride > 0f ? damageOverride : damage;
        if (attack.Snips)
        {
            // Query each closing pair independently. The first valid contact ends the attack.
            for (int side = 0; side < 2; side++)
            {
                GoodCopBadCop.Enemies.FullMutantAttack.ShearSegment(side == 0, out var hinge, out var tip);
                int contacts = Physics.OverlapCapsuleNonAlloc(rig.TransformPoint(hinge), rig.TransformPoint(tip),
                    attack.HalfWidth, ContactBuffer, Physics.AllLayers, QueryTriggerInteraction.Ignore);
                if (DamageFirstTarget(ContactBuffer, contacts, swingDamage, owner, attack)) return true;
            }
            return false;
        }
        swingDamage /= attack.SwipeCount;
        // Subdivide on slow ticks so a chord across the circle cannot hit the safe inside lane.
        float end = Mathf.Min(elapsed, attack.SweepEnd);
        Vector3 from = owner.SweepWorld(rig, attack, previous);
        do
        {
            previous = Mathf.Min(previous + 1f / 30f, end);
            Vector3 to = owner.SweepWorld(rig, attack, previous);
            int count = Physics.OverlapCapsuleNonAlloc(from, to, attack.HalfWidth, ContactBuffer,
                Physics.AllLayers, QueryTriggerInteraction.Ignore);
            if (DamageFirstTarget(ContactBuffer, count, swingDamage, owner, attack))
            {
                if (attack.Lashes) owner.RecoilLash(previous);
                return true;
            }
            from = to;
        } while (previous < end);
        return false;
    }

    private bool DamageFirstTarget(Collider[] contacts, int hitCount, float damage, MutantEnemy owner,
        GoodCopBadCop.Enemies.FullMutantAttack attack, float step = 0f, float startOffset = 0f)
    {
        for (int i = 0; i < hitCount; i++)
        {
            Collider col = contacts[i];
            if (col == null) continue;

            // Walk up to the root to find a tagged player object.
            Transform root = col.transform.root;

            if (owner != null && (root == owner.transform.root ||
                (!attack.Sweeps && !attack.Contains(root.position - owner.transform.position -
                    owner.transform.forward * startOffset, owner.transform.forward, step)) ||
                !owner.HasClearMeleePath(root)))
                continue;

            if (root.CompareTag(playerTag))
            {
                PlayerHealth playerHealth = root.GetComponentInChildren<PlayerHealth>();
                if (playerHealth == null || playerHealth.IsDead)
                    continue;

                // Do not damage players who entered a cutscene after the attack was committed
                // (guards DelayedHitScan coroutines that were already in-flight when the player
                // entered dialogue mode — the attack animation fires but the hit is suppressed).
                PlayerInstance playerInstance = root.GetComponent<PlayerInstance>();
                if (playerInstance != null && playerInstance.IsProtectedFromHarm)
                    continue;

                playerHealth.TakeDamage(damage, EffectKeys.MutantMeleeDamage);
                Debug.Log($"[MutantAttackHitbox] Hit player '{root.name}' via collider '{col.name}' for {damage} damage.", this);

                // Only damage once per swing even if multiple colliders on same player.
                return true;
            }

            // Not a tagged player — check for a guard soldier target instead, so mutants can
            // melee down soldiers exactly like players.
            SoldierMutantResponder soldier = root.GetComponentInChildren<SoldierMutantResponder>();
            if (soldier != null && soldier.IsAlive)
            {
                soldier.TakeDamage(damage, col.ClosestPoint(transform.position));
                Debug.Log($"[MutantAttackHitbox] Hit soldier '{root.name}' via collider '{col.name}' for {damage} damage.", this);

                // Only damage once per swing even if multiple colliders on same soldier.
                return true;
            }

            // Registered extra targets (e.g. Day 5's escorted procession villagers).
            IMutantTarget extraTarget = root.GetComponentInChildren<IMutantTarget>();
            if (extraTarget != null && extraTarget.IsMutantTargetAlive)
            {
                extraTarget.TakeMutantHit(damage, col.ClosestPoint(transform.position));
                Debug.Log($"[MutantAttackHitbox] Hit mutant target '{root.name}' via collider '{col.name}' for {damage} damage.", this);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Performs an OverlapSphere from this transform (identical sphere to <see cref="PerformHitScan"/>)
    /// and applies <paramref name="damage"/> to <paramref name="fenceTarget"/> if any of its
    /// colliders fall inside the sphere. Must only be called on the server.
    /// </summary>
    /// <returns>True when the fence was hit.</returns>
    public bool PerformFenceHitScan(float damage, PerimiterFence fenceTarget)
    {
        if (fenceTarget == null) return false;

        int hitCount = Physics.OverlapSphereNonAlloc(
            transform.position,
            sphereRadius,
            OverlapBuffer,
            Physics.AllLayers,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            if (OverlapBuffer[i].GetComponentInParent<PerimiterFence>() == fenceTarget)
            {
                Vector3 hitPosition = OverlapBuffer[i].ClosestPoint(transform.position);
                fenceTarget.TakeMutantHitServer(damage, hitPosition);
                Debug.Log($"[MutantAttackHitbox] PerformFenceHitScan hit fence '{fenceTarget.name}' for {damage} damage.", this);
                return true;
            }
        }

        return false;
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.5f);
        Gizmos.DrawWireSphere(transform.position, sphereRadius);
    }
#endif
}
