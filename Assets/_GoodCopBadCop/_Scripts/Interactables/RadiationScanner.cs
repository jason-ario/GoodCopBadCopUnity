using GoodCopBadCop.Ambient;
using System.Collections;
using UnityEngine;

[RequireComponent(typeof(InternalBattery))]
public class RadiationScanner : PickableObject
{
    /// <summary>Seconds the scanner must stay on a suspect before a reaction stimulus is reported.</summary>
    private const float ReactionReportAimSeconds = 1f;

    private Coroutine readingCoroutine;

    [SerializeField] private float maxDistance = 3f;
    [SerializeField] private GeigerNeedle geigerNeedle;

    [Header("Reading Behavior")]
    [SerializeField] private float baselineRadiation = 5f;
    [SerializeField] private float rampUpSpeed = 90f;
    [SerializeField] private float falloffSpeed = 180f;
    [SerializeField] private float rereadInterval = 0.05f;
    [SerializeField] private float readingJitter = 4f;

    [Header("Radiation Zone Chaos")]
    [Tooltip("Radiation gain rate at which the scanner goes haywire.")]
    [SerializeField] private float chaosRadiationRateThreshold = 0.3f;
    [Tooltip("Random target readings while in chaos mode are rolled between these bounds.")]
    [SerializeField] private float chaosMinReading = 90f;
    [SerializeField] private float chaosMaxReading = 170f;
    [Tooltip("Extra jitter layered on top of each chaotic target reading.")]
    [SerializeField] private float chaosJitter = 25f;
    [Tooltip("How fast the needle chases each chaotic target reading (higher = snappier spikes).")]
    [SerializeField] private float chaosRampSpeed = 600f;
    [Tooltip("How often a new chaotic target reading is rolled while in danger.")]
    [SerializeField] private float chaosRerollInterval = 0.06f;

    InternalBattery internalBattery;
    private PlayerRadiation wielderRadiation;

    private float currentReading;
    public float Reading => currentReading;
    public bool HasTarget { get; private set; }
    private float chaosTargetReading;
    private float chaosRerollTimer;

    protected override void Awake()
    {
        base.Awake();
        internalBattery = GetComponent<InternalBattery>();
    }

    /// <summary>LMB (held) scans radiation levels.</summary>
    public override string GetHeldUseVerb() => Loc.N("Scan");

    public override void OnStartUse()
    {
        if (isUsing || internalBattery.IsBatteryEmpty()) return;
        base.OnStartUse();

        isUsing = true;
        playerPickupController.PlayerAnimationController.SetAnimBool("UsingTool", true);

        wielderRadiation = playerPickupController.GetComponent<PlayerRadiation>();

        if (readingCoroutine != null)
            StopCoroutine(readingCoroutine);

        readingCoroutine = StartCoroutine(PerformReading());
    }
    
    private void Update()
    {
        if (isUsing)
        {
            internalBattery.DrainBattery();
            if (internalBattery.IsBatteryEmpty())
            {
                OnStopUse();
            }
        }
    }

    void ShutOff()
    {
        if (readingCoroutine != null)
        {
            StopCoroutine(readingCoroutine);
            readingCoroutine = null;
        }

        HasTarget = false;
        currentReading = baselineRadiation;
        geigerNeedle.SetRadiationValue(currentReading);
    }

    public override void OnStopUse()
    {
        base.OnStopUse();

        isUsing = false;
        if (playerPickupController) playerPickupController.PlayerAnimationController.SetAnimBool("UsingTool", false);
        
        ShutOff();
    }

    private IEnumerator PerformReading()
    {
        HasTarget = false;
        currentReading = baselineRadiation;
        geigerNeedle.SetRadiationValue(currentReading);
        chaosRerollTimer = 0f;
        float aimedAtSuspectSeconds = 0f;
        bool reportedReaction = false;

        FarmSite lastSite = FarmSite.None;
        float aimedAtSiteSeconds = 0f;
        // The thermometer also scans past booth glass. Keep the first solid hit for farm samples.
        var hits = new RaycastHit[32];
        var wait = new WaitForSeconds(rereadInterval);
        float previous = Time.time;
        SuspectCharacter lastSubject = null;
        while (isUsing)
        {
            var farm = FarmerEvacuation.Instance;
            var ray = Camera.main.ViewportPointToRay(new Vector3(.5f, .5f, 0));
            float elapsed = Time.time - previous;
            previous = Time.time;
            bool hasHit = Physics.Raycast(ray, out var hit, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            SuspectCharacter suspect = null;
            float nearest = float.PositiveInfinity;
            int count = Physics.SphereCastNonAlloc(ray, .075f, hits, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                if (hits[i].distance >= nearest) continue;
                var candidate = hits[i].collider.GetComponentInParent<SuspectCharacter>();
                if (!candidate) continue;
                nearest = hits[i].distance;
                suspect = candidate;
            }
            if (suspect != lastSubject)
            {
                aimedAtSuspectSeconds = 0;
                lastSubject = suspect;
            }
            FarmSite site = FarmSite.None;
            float reading = 0f;
            if (farm && hasHit && !suspect) farm.TryRead(hit.point, out site, out reading);
            HasTarget = suspect != null || site != FarmSite.None;
            if (lastSite != site) aimedAtSiteSeconds = 0;
            lastSite = site;

            if (site != FarmSite.None)
            {
                aimedAtSuspectSeconds = 0;
                currentReading = Mathf.MoveTowards(currentReading, reading + Random.Range(-readingJitter, readingJitter),
                    rampUpSpeed * elapsed * 2f);
                aimedAtSiteSeconds += elapsed;
                if (aimedAtSiteSeconds >= 1f && farm.NeedsSample(site) && !internalBattery.IsBatteryEmpty())
                {
                    farm.SampleRpc(NetworkObject, hit.point);
                    aimedAtSiteSeconds = 0;
                }
            }
            else if (IsWielderInRadiationDanger())
            {
                UpdateChaosReading(elapsed);
            }
            else
            {
                if (suspect != null)
                {
                    float targetReading = suspect.radiationAmount + Random.Range(-readingJitter, readingJitter);
                    targetReading = Mathf.Max(baselineRadiation, targetReading);

                    currentReading = Mathf.MoveTowards(
                        currentReading,
                        targetReading,
                        rampUpSpeed * elapsed
                    );

                    // Report once per use, after the needle has had time to settle on the suspect.
                    aimedAtSuspectSeconds += elapsed;
                    if (!reportedReaction && aimedAtSuspectSeconds >= ReactionReportAimSeconds)
                    {
                        reportedReaction = true;
                        SuspectReactionController.Report(suspect, SuspectStimulus.RadiationScanned);
                    }
                }
                else
                {
                    aimedAtSuspectSeconds = 0f;
                    currentReading = Mathf.MoveTowards(
                        currentReading,
                        baselineRadiation,
                        falloffSpeed * elapsed
                    );
                }
            }

            geigerNeedle.SetRadiationValue(currentReading);

            yield return wait;
        }

        readingCoroutine = null;
    }

    private bool IsWielderInRadiationDanger() =>
        wielderRadiation && wielderRadiation.RadiationRate >= chaosRadiationRateThreshold;

    /// <summary>
    /// Drives the needle with rapidly-rerolled, jittery random readings to simulate the
    /// scanner going haywire while the wielder is exposed to radiation.
    /// </summary>
    private void UpdateChaosReading(float elapsed)
    {
        chaosRerollTimer -= elapsed;
        if (chaosRerollTimer <= 0f)
        {
            chaosTargetReading = Random.Range(chaosMinReading, chaosMaxReading);
            chaosRerollTimer = chaosRerollInterval;
        }

        float jitteredTarget = chaosTargetReading + Random.Range(-chaosJitter, chaosJitter);

        currentReading = Mathf.MoveTowards(
            currentReading,
            jitteredTarget,
            chaosRampSpeed * elapsed
        );
    }
}
