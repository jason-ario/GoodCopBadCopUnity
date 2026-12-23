using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

/// <summary>Plays the local, skippable apartment Timeline for a new campaign.</summary>
public class IntroCinematicController : MonoBehaviour
{
    public static IntroCinematicController Instance { get; private set; }

    [SerializeField] private GameObject panelRoot;
    [SerializeField] private CanvasGroup continuePrompt;

    /// <summary>True while the intro cinematic panel is showing on this client.</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>
    /// True once this cinematic has locked the local player's controls. The server spawns
    /// players before the cinematic starts (so no player has to wait for another to finish
    /// watching), which means the local player object can appear mid-cinematic — its input must
    /// stay locked until this player finishes, or E/click presses would leak into gameplay.
    /// </summary>
    private PlayerInstance _lockedPlayer;

    private void Awake()
    {
        Instance = this;

        if (panelRoot != null)
            panelRoot.SetActive(false);
    }

    private void Update()
    {
        // Re-assert every frame, not once: the host's player spawns (and its spawn restore grants
        // control) just before the cinematic starts, and a respawned player object replaces the
        // locked one. The CanControl/SetCanLook guards block re-enables while IsPlaying.
        PlayerInstance local = PlayerInstance.Instance;
        if (IsPlaying && local != null && (local != _lockedPlayer || local.CanControl))
        {
            _lockedPlayer = local;
            _lockedPlayer.OpenedUIPanel();
        }
    }

    /// <summary>
    /// True when any keyboard key, mouse button, or (non-synthetic) gamepad button was pressed
    /// this frame. The rebindable Interact action is still honoured so binds to extra mouse
    /// buttons keep working. Analog stick directions are synthetic and are ignored, so stick
    /// drift can't skip the shot.
    /// </summary>
    private static bool AnyInputPressedThisFrame()
    {
        if (GoodCopBadCop.Input.RebindableInput.GetKeyDown(GoodCopBadCop.Input.GameAction.Interact))
            return true;

        if (!GoodCopBadCop.Input.TextInputFocus.IsCapturingKeyboard
            && Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame)
            return true;

        Mouse mouse = Mouse.current;
        if (mouse != null
            && (mouse.leftButton.wasPressedThisFrame
                || mouse.rightButton.wasPressedThisFrame
                || mouse.middleButton.wasPressedThisFrame
                || mouse.forwardButton.wasPressedThisFrame
                || mouse.backButton.wasPressedThisFrame))
        {
            bool overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (!overUI)
                return true;
        }

        Gamepad pad = Gamepad.current;
        if (pad != null)
        {
            foreach (InputControl control in pad.allControls)
            {
                if (control is ButtonControl button && !button.synthetic && button.wasPressedThisFrame)
                    return true;
            }
        }

        return false;
    }

    public IEnumerator PlayOpening()
    {
        if (IsPlaying) yield break;

        var opening = Resources.Load<GameObject>("SaplaviIntro/Opening")
            ?.GetComponent<GoodCopBadCop.Cutscenes.SaplaviIntro>();
        if (!panelRoot || !panelRoot.TryGetComponent<Canvas>(out var panel) || !opening || !opening.CanPlay)
        {
            Debug.LogWarning("Saplavi opening unavailable. Continuing to the lobby.", this);
            yield break;
        }

        panelRoot.SetActive(true);
        IsPlaying = true;

        // Lock immediately (same frame) rather than waiting for Update.
        if (PlayerInstance.Instance != null)
        {
            _lockedPlayer = PlayerInstance.Instance;
            _lockedPlayer.OpenedUIPanel();
        }

        // Pausing is blocked while IsPlaying (UIController.IsPauseBlocked); also dismiss a pause
        // menu that was opened during the black-screen spawn window right before this started.
        if (UIController.Instance != null && UIController.Instance.IsPaused)
            UIController.Instance.ClosePauseMenu();

        int order = panel.sortingOrder;
        panel.sortingOrder = 100;
        if (continuePrompt) continuePrompt.alpha = 0;
        GoodCopBadCop.Cutscenes.SaplaviIntro shot = null;
        try
        {
            shot = Instantiate(opening, panel.transform, false);
            yield return shot.Play(panel, AnyInputPressedThisFrame);
        }
        finally
        {
            if (shot) Destroy(shot.gameObject);
            if (panel) panel.sortingOrder = order;
            if (panelRoot) panelRoot.SetActive(false);
            IsPlaying = false;

            // A teammate may have started the shift while we were watching.
            var shift = ShiftManager.Instance;
            if (shift) shift.PlaceLocalPlayerInBoothIfShiftAlreadyStarted();
            if (_lockedPlayer && (!shift || !shift.IsLocalIntroCutsceneActive))
                _lockedPlayer.ClosedUIPanel();
            _lockedPlayer = null;
        }
    }
}
