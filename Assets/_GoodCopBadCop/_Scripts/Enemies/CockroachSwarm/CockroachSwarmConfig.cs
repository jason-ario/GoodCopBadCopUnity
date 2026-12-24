using UnityEngine;

namespace GoodCopBadCop.CockroachSwarm
{
    /// <summary>
    /// Authored tuning for the cockroach swarm. Pure data - no runtime state lives here.
    /// </summary>
    [CreateAssetMenu(fileName = "CockroachSwarmConfig", menuName = "Good Cop Bad Cop/Cockroach Swarm Config")]
    public class CockroachSwarmConfig : ScriptableObject
    {
        [Header("Rendering")]
        [Tooltip("Material using the GoodCopBadCop/CockroachInstanced shader.")]
        public Material material;
        [Tooltip("Optional mesh override. Must carry the leg/antenna UV encoding of CockroachMeshBuilder. Leave empty to use the procedural roach.")]
        public Mesh meshOverride;
        public bool castShadows = true;

        [Header("Population")]
        [Min(1)] public int maxRoaches = 2000;
        [Tooltip("Body length in metres.")]
        public float roachLength = 0.14f;
        [Range(0f, 0.8f)] public float sizeVariance = 0.3f;

        [Header("Spawning")]
        [Tooltip("Roaches pour out over this many seconds instead of all popping in at once.")]
        public float emergeStagger = 2f;
        public float emergeDuration = 0.35f;

        [Header("Movement")]
        public float moveSpeed = 3.4f;
        [Range(0f, 0.9f)] public float speedVariance = 0.35f;
        public float acceleration = 7f;
        public float turnRate = 12f;
        [Tooltip("Players further than this are ignored; roaches wander instead.")]
        public float aggroRange = 70f;
        [Tooltip("Roaches further than this from every living player are removed.")]
        public float despawnDistance = 130f;
        [Tooltip("Lateral spread of the swarm while chasing from far away.")]
        public float chaseSpread = 5f;
        [Tooltip("Radius of the carpet roaches form around a reached player. Each roach picks a slot uniformly inside this disc, so large swarms spread out instead of piling up at the feet.")]
        public float surroundRadius = 2.5f;
        public float separationRadius = 0.12f;
        public float separationStrength = 2.5f;
        [Tooltip("Degrees of erratic zig-zag on top of steering.")]
        public float wiggleAngle = 40f;
        public float wiggleFrequency = 3f;

        [Header("Walk Cycle")]
        [Tooltip("Metres travelled per full tripod gait cycle, for a 1 m roach (scaled by size).")]
        public float strideLengthPerMetre = 0.45f;
        [Tooltip("Gait frequency cap in Hz so fast roaches do not alias.")]
        public float maxGaitHz = 16f;

        [Header("Death")]
        [Tooltip("Seconds the flattened shell and splatter remain on the ground.")]
        public float corpseDuration = 6f;

        [Header("Ground")]
        [Tooltip("Layers roaches walk on. Leave as Nothing to use everything except player/character/UI layers.")]
        public LayerMask groundMask;
        public float groundProbeHeight = 0.6f;
        public float groundProbeDistance = 1.8f;

        [Header("Biting (local player)")]
        public float biteRadius = 0.7f;
        public int minRoachesToBite = 3;
        public float biteInterval = 0.5f;
        public float damagePerRoachPerSecond = 0.5f;
        public float maxBiteDamagePerSecond = 10f;

        [Header("Kills")]
        public float bulletRayRadius = 0.08f;
        public float bulletImpactRadius = 0.3f;
        public float meleeRadius = 0.7f;
        [Tooltip("How far below the melee hit point the swing still reaches roaches on the ground.")]
        public float meleeReachDown = 2.2f;
        public float stompStride = 0.7f;
        public float stompRadius = 0.22f;
        public float landingStompRadius = 1.1f;
        public float landingMinAirTime = 0.35f;
        public float flameExtraRadius = 0.3f;
        public float flameGroundRadius = 1.1f;

        [Header("Audio (optional)")]
        public AudioClip skitterLoop;
        [Range(0f, 1f)] public float skitterMaxVolume = 0.8f;
        [Tooltip("Roaches within this distance of the listener drive the skitter volume.")]
        public float skitterRadius = 12f;
        public int skitterFullVolumeCount = 40;
        public AudioClip[] crunchClips;
        public float crunchVolume = 0.6f;
    }
}
