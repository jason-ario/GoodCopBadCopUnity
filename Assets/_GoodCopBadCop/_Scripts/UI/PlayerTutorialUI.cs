using System;
using System.Collections;
using UnityEngine;

public class PlayerTutorialUI : MonoBehaviour
{
    public static PlayerTutorialUI Instance { get; private set; }

    private static readonly int BlackBarsOn = Animator.StringToHash("BlackBarsOn");

    [SerializeField] private TMPTextReveal textReveal;
    [SerializeField] private float defaultHoldDuration = 3f;

    [Tooltip("Seconds after the intro cinematic ends and the screen fades in before 'Go to the booth' appears.")]
    [SerializeField] private float boothMessageDelay = 4f;

    [Tooltip("Max seconds (unscaled) to wait for the typewriter reveal before snapping the text and continuing, so a stalled reveal can never strand the black bars on screen.")]
    [SerializeField] private float revealTimeout = 10f;

    private Animator _animator;
    private Coroutine _sequenceCoroutine;
    private Coroutine _introPromptCoroutine;
    private Action _onCloseCallback;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        _animator = GetComponent<Animator>();

        if (textReveal == null)
            Debug.LogError("[PlayerTutorialUI] textReveal is not assigned. Assign the Text (TMP) child in the Inspector.", this);

        // Fire when the local player first spawns — works across all start paths
        // (normal lobby, debug skip, autoStart) without needing OnGameStart.
        PlayerInstance.OnLocalPlayerSpawned += OnLocalPlayerSpawned;
    }

    private void Start()
    {
        gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        PlayerInstance.OnLocalPlayerSpawned -= OnLocalPlayerSpawned;
    }

    /// <summary>
    /// Fires once when the local player's NetworkObject spawns. Shows the movement tutorial
    /// on Day 1 only, and only the first time this save slot ever reaches Day 1 — one-shot so
    /// respawns and Day 1 reloads/resumes never re-trigger it (a returning player already knows
    /// how to move, even if they haven't finished the tutorial with Vlad yet).
    /// </summary>
    private void OnLocalPlayerSpawned()
    {
        PlayerInstance.OnLocalPlayerSpawned -= OnLocalPlayerSpawned;

        if (DebugConsole.Instance != null && DebugConsole.Instance.skipToBoothReady) return;
        if (CampaignManager.Instance == null || CampaignManager.Instance.CurrentDay != 1) return;

        // Late joiner on a non-host client: the host has already been shown the booth prompt and
        // movement tutorial, so the session is past onboarding. (Clients have no active save slot,
        // so the HasSeenIntroTutorial check below can't catch this.)
        if (IsHostIntroPromptAlreadyShown()) return;

        if (SaveDataManager.Instance != null)
        {
            if (SaveDataManager.Instance.HasSeenIntroTutorial) return;
            SaveDataManager.Instance.HasSeenIntroTutorial = true;
        }

        gameObject.SetActive(true);
        _introPromptCoroutine = StartCoroutine(DelayedShowBoothMessage(boothMessageDelay));
    }

    private static bool IsLocalServer =>
        Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsServer;

    private static bool IsHostIntroPromptAlreadyShown() =>
        !IsLocalServer && GameManager.Instance != null && GameManager.Instance.HasShownIntroBoothPrompt;

    /// <summary>
    /// Called on a late-joining client once the server's late-join bootstrap arrives. If the host
    /// has already shown the Day 1 booth prompt, the pending prompt (and its follow-up movement
    /// tutorial) is cancelled. This backs up the spawn-time check in case the replicated flag
    /// wasn't up to date yet when the local player spawned.
    /// </summary>
    public void CancelIntroPromptIfHostAlreadyShown()
    {
        if (_introPromptCoroutine == null || !IsHostIntroPromptAlreadyShown()) return;

        StopCoroutine(_introPromptCoroutine);
        _introPromptCoroutine = null;
        if (_sequenceCoroutine == null)
            gameObject.SetActive(false);
    }

    private IEnumerator DelayedShowBoothMessage(float delay)
    {
        // Players spawn before the intro story cinematic, so wait until this player has finished
        // it and the screen has faded back in — then give them a few seconds to look around.
        while ((IntroCinematicController.Instance != null && IntroCinematicController.Instance.IsPlaying)
               || (GameManager.Instance != null && GameManager.Instance.IsLocalLobbyRevealPending))
            yield return null;

        yield return new WaitForSeconds(delay);

        _introPromptCoroutine = null;
        // A day jump or resume can finish while the initial spawn prompt is delayed.
        if (CampaignManager.Instance?.CurrentDay != 1) yield break;
        ShowBoothMessage();
    }

    private void ShowBoothMessage()
    {
        // Host: replicate that the session has moved past the booth prompt so late joiners skip it.
        if (IsLocalServer && GameManager.Instance != null)
            GameManager.Instance.MarkIntroBoothPromptShownServer();

        Show(Loc.T("Go to the booth to start your shift."), -1f, ShowMovementTutorial);
    }

    private void ShowMovementTutorial()
    {
        if (CampaignManager.Instance?.CurrentDay == 1 && TutorialOverlay.Instance != null)
            TutorialOverlay.Instance.ShowMovementTutorial();
    }

    /// <summary>Shows the cinematic black bars without any text. Holds for the specified duration then dismisses. Interrupts any running sequence.</summary>
    public void ShowBarsOnly(float holdDuration = -1f)
    {
        gameObject.SetActive(true);
        float duration = holdDuration < 0f ? defaultHoldDuration : holdDuration;
        StopSequence();
        _onCloseCallback = null;
        _sequenceCoroutine = StartCoroutine(BarsOnlySequenceCoroutine(duration));
    }

    private IEnumerator BarsOnlySequenceCoroutine(float holdDuration)
    {
        SetPlayerUIActive(false);
        _animator.SetBool(BlackBarsOn, true);

        yield return new WaitForSeconds(holdDuration);

        Dismiss();
    }

    /// <summary>Shows the tutorial bars with the given message, holds for the specified duration, then hides. Interrupts any running sequence.</summary>
    public void Show(string message, float holdDuration = -1f, Action onComplete = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            Debug.LogWarning("[PlayerTutorialUI] Show called with a null or empty message. Ignoring.", this);
            return;
        }

        gameObject.SetActive(true);
        float duration = holdDuration < 0f ? defaultHoldDuration : holdDuration;

        StopSequence();
        _onCloseCallback = onComplete;
        _sequenceCoroutine = StartCoroutine(SequenceCoroutine(message, duration));
    }

    /// <summary>
    /// Shows the message as a text reveal without the black bar animation or player UI toggling.
    /// Use this for lightweight notifications that should not interrupt gameplay visuals.
    /// </summary>
    public void ShowTextOnly(string message, float holdDuration = -1f)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            Debug.LogWarning("[PlayerTutorialUI] ShowTextOnly called with a null or empty message. Ignoring.", this);
            return;
        }

        gameObject.SetActive(true);
        float duration = holdDuration < 0f ? defaultHoldDuration : holdDuration;

        StopSequence();
        _onCloseCallback = null;
        _sequenceCoroutine = StartCoroutine(TextOnlySequenceCoroutine(message, duration));
    }

    /// <summary>Immediately dismisses the current tutorial sequence and slides the bars out.</summary>
    public void Dismiss()
    {
        StopSequence();
        textReveal.Clear();
        textReveal.gameObject.SetActive(false);
        _animator.SetBool(BlackBarsOn, false);
        SetPlayerUIActive(true);
        gameObject.SetActive(false);

        Action callback = _onCloseCallback;
        _onCloseCallback = null;
        callback?.Invoke();
    }

    private void SetPlayerUIActive(bool active)
    {
        // Route through UIController rather than touching PlayerUI.Instance.gameObject
        // directly. UIController.ShowPlayerUI()/ClosePlayerUI() are the single authoritative
        // choke point for HUD visibility and already guard against revealing the HUD while a
        // scripted cutscene, dialogue session, or any open diegetic view (bunker door wheel,
        // tool locker, mini fridge, etc. — see DiegeticViewController.IsAnyViewActive) is
        // active. Setting PlayerUI.Instance.gameObject directly bypassed every one of those
        // guards: Dismiss() (called by SetSuspectCamActive(false) whenever the suspect cam
        // deactivates, or by any other tutorial-bar sequence ending) could pop the HUD back up
        // over a screen that explicitly hides it, or before the player has regained control.
        if (UIController.Instance == null)
        {
            Debug.LogWarning("[PlayerTutorialUI] UIController.Instance is null — could not toggle Player UI.", this);
            return;
        }

        if (active)
            UIController.Instance.ShowPlayerUI();
        else
            UIController.Instance.ClosePlayerUI();
    }

    private IEnumerator SequenceCoroutine(string message, float holdDuration)
    {
        SetPlayerUIActive(false);

        textReveal.gameObject.SetActive(true);
        _animator.SetBool(BlackBarsOn, true);

        // Bounded + polled instead of `yield return textReveal.RevealText(...)`: yielding on another
        // object's Coroutine handle never resumes if that routine dies (exception, StopCoroutine, or
        // deactivation), which left the black bars on screen forever and blocked the day-end UI.
        yield return textReveal.RevealTextBounded(message, revealTimeout);
        yield return new WaitForSeconds(holdDuration);

        Dismiss();
    }

    private IEnumerator TextOnlySequenceCoroutine(string message, float holdDuration)
    {
        textReveal.gameObject.SetActive(true);

        yield return textReveal.RevealTextBounded(message, revealTimeout);
        yield return new WaitForSeconds(holdDuration);

        textReveal.Clear();
        textReveal.gameObject.SetActive(false);
        _sequenceCoroutine = null;
        gameObject.SetActive(false);
    }

    private void StopSequence()
    {
        if (_sequenceCoroutine != null)
        {
            StopCoroutine(_sequenceCoroutine);
            _sequenceCoroutine = null;
        }
    }
}
