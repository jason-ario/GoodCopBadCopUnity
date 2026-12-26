using UnityEngine;

namespace GoodCopBadCop.EnvironmentSystem
{
    public sealed class CheckpointWeather : MonoBehaviour
    {
        [SerializeField] private ParticleSystem snow;
        [SerializeField] private ParticleSystem ash;
        [SerializeField] private TowerSweep[] towers;

        private float baseRate, baseSize;
        private int baseCapacity;
        private float appliedSnowfall = 1f;
        private float snowHeight;

        private void Awake()
        {
            baseRate = snow.emission.rateOverTimeMultiplier;
            baseSize = snow.main.startSizeMultiplier;
            baseCapacity = snow.main.maxParticles;
            snowHeight = snow.transform.position.y;
            // Move the source, leaving falling flakes fixed in the world.
            var main = snow.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            // Keep snow visible through windows while excluding sheltered rooms.
            var trigger = snow.trigger;
            foreach (var room in FindObjectsByType<BoothBoundaryTrigger>())
                if (room.TryGetComponent<BoxCollider>(out var box)) trigger.AddCollider(box);
            foreach (var zone in FindObjectsByType<BunkerFogZone>())
                foreach (var volume in zone.GetComponents<BoxCollider>()) trigger.AddCollider(volume);
            trigger.inside = ParticleSystemOverlapAction.Kill;
            trigger.enabled = true;
        }

        public void Apply(AirborneWeather weather, float snowfallMultiplier = 1f)
        {
            if (weather == AirborneWeather.Snow && !Mathf.Approximately(appliedSnowfall, snowfallMultiplier))
            {
                // Restart the prewarmed emitter only when switching snow intensities.
                snow.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = snow.main;
                var emission = snow.emission;
                main.maxParticles = Mathf.CeilToInt(baseCapacity * snowfallMultiplier);
                main.startSizeMultiplier = baseSize * Mathf.Sqrt(snowfallMultiplier);
                emission.rateOverTimeMultiplier = baseRate * snowfallMultiplier;
                appliedSnowfall = snowfallMultiplier;
            }

            if (weather == AirborneWeather.Snow) FollowSnow();
            SetEmission(snow, weather == AirborneWeather.Snow);
            SetEmission(ash, weather == AirborneWeather.Ash);
        }

        private static void SetEmission(ParticleSystem particles, bool active)
        {
            if (active && !particles.isPlaying)
                particles.Play();
            else if (!active && particles.isPlaying)
                particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        private void Start()
        {
            foreach (var tower in towers)
                tower.Bind();
        }

        private void LateUpdate()
        {
            if (snow.isPlaying) FollowSnow();
            foreach (var tower in towers)
                tower.Sweep(Time.time);
        }

        private void FollowSnow()
        {
            var player = PlayerInstance.Instance;
            if (!player) return;
            var center = player.transform.position;
            center.y = Mathf.Max(snowHeight, center.y + 7f);
            // Prewarm again after a spawn or teleport outside the emitter footprint.
            var delta = center - snow.transform.position;
            var size = snow.shape.scale;
            bool restart = snow.isPlaying &&
                (Mathf.Abs(delta.x) > size.x * .5f || Mathf.Abs(delta.z) > size.z * .5f || Mathf.Abs(delta.y) > 6f);
            if (restart) snow.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            snow.transform.position = center;
            if (restart) snow.Play();
        }

        private void OnDestroy()
        {
            foreach (var tower in towers)
                tower.Restore();
        }

        [System.Serializable]
        private sealed class TowerSweep
        {
            public string towerName;
            public Transform swivel;
            public float centerYaw;
            public float arc;
            public float period;
            public float phase;

            private Transform head;
            private Vector3 restPosition;
            private Quaternion restRotation;
            private Quaternion swivelRest;

            public void Bind()
            {
                // The imported barrel's origin is at the foot of the tower. Rotate it
                // around the authored lamp spindle without changing the FBX hierarchy.
                var tower = GameObject.Find(towerName);
                if (tower != null)
                    head = tower.transform.Find("Collada visual scene group/Fllodlight_Cylinder/defaultMaterial.002");
                if (head == null)
                {
                    swivel.gameObject.SetActive(false);
                    return;
                }

                restPosition = head.position;
                restRotation = head.rotation;
                swivelRest = swivel.rotation;
            }

            public void Sweep(float time)
            {
                if (head == null) return;
                float yaw = centerYaw + arc * Mathf.Sin(phase + time * (2f * Mathf.PI / period));
                Quaternion turn = Quaternion.AngleAxis(yaw, Vector3.up);
                swivel.rotation = turn * swivelRest;
                head.SetPositionAndRotation(swivel.position + turn * (restPosition - swivel.position), turn * restRotation);
            }

            public void Restore()
            {
                if (head != null)
                    head.SetPositionAndRotation(restPosition, restRotation);
            }
        }
    }
}
