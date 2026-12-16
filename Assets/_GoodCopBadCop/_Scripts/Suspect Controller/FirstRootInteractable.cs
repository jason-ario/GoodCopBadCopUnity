using FIMSpace.FLook;
using UnityEngine;

[RequireComponent(typeof(SuspectWorldDialogue), typeof(SpeakingInteraction), typeof(FLookAnimator))]
public sealed class FirstRootInteractable : Interactable
{
    [SerializeField] private Transform neck;
    [SerializeField] private Transform upperArm;
    [SerializeField] private Transform forearm;
    [SerializeField] private Transform[] fingers;
    [SerializeField] private Transform body;
    [SerializeField] private float noticeDistance = 8f;

    private SuspectWorldDialogue dialogue;
    private FLookAnimator look;
    private Quaternion neckRest, armRest, forearmRest;
    private Quaternion[] fingerRest;
    private float attention;
    private float nextTalk;

    protected override string DefaultInteractVerb => Loc.N("Talk");

    protected override void Awake()
    {
        base.Awake();
        dialogue = GetComponent<SuspectWorldDialogue>();
        look = GetComponent<FLookAnimator>();
        GetComponent<SpeakingInteraction>().SetMutantVoice(true);
        neckRest = neck.localRotation;
        armRest = upperArm.localRotation;
        forearmRest = forearm.localRotation;
        fingerRest = new Quaternion[fingers.Length];
        for (int i = 0; i < fingers.Length; i++) fingerRest[i] = fingers[i].localRotation;
    }

    private void Start()
    {
        GetComponent<HighlightPlus.HighlightEffect>().target = body;
    }

    public override bool ShowsInteractPrompt(PlayerInteractionController player)
        => IsSpawned && Time.time >= nextTalk && dialogue.CanBeginConversation;

    public override void Interact(PlayerInteractionController player)
    {
        if (!ShowsInteractPrompt(player)) return;
        base.Interact(player);
        dialogue.BeginConversation();
    }

    private void Update()
    {
        // World dialogue owns the local camera target until the participant leaves.
        if (dialogue.InConversation)
            nextTalk = Time.time + 1f;
        else
        {
            Camera cam = Camera.main;
            float range = noticeDistance + (look.ObjectToFollow ? 1f : 0f);
            look.ObjectToFollow = cam && (cam.transform.position - neck.position).sqrMagnitude < range * range
                ? cam.transform : null;
        }

        attention = Mathf.MoveTowards(attention, look.ObjectToFollow ? 1f : 0f, Time.deltaTime * 1.5f);
        ApplyPose(Time.time, attention);
    }

    // Only the exposed arm and neck move. The Look Animator has the head to itself.
    private void ApplyPose(float t, float alert)
    {
        float breath = Mathf.Sin(t * 1.65f + 0.4f * Mathf.Sin(t * 0.93f));
        float reach = alert * (0.8f + 0.2f * Mathf.Sin(t * 2.1f));
        float spasm = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(t * 1.13f)), 12f);
        neck.localRotation = neckRest * Quaternion.Euler(3f * breath, 0, 2f * Mathf.Sin(t * 0.75f));
        upperArm.localRotation = armRest * Quaternion.Euler(-2f * breath, 0, 2f * spasm);
        forearm.localRotation = forearmRest * Quaternion.Euler(0, 3f * breath, -12f * reach - 3f * spasm);
        for (int i = 0; i < fingers.Length; i++)
        {
            float curl = 6f + 5f * Mathf.Sin(t * 1.65f - i * 0.4f) + 13f * spasm;
            fingers[i].localRotation = fingerRest[i] * Quaternion.Euler(curl, 0, 0);
        }
    }
}
