using HighlightPlus;
using UnityEngine;

/// <summary>
/// Diegetic view controller for the electrical panel puzzle.
///
/// While this view is active:
///   • Raycasts each frame to detect <see cref="CircuitSwitch"/> hover and clicks.
///   • Detects a click-and-drag on the knob collider and feeds screen-space
///     angle deltas to <see cref="TurningNobController"/>.
///   • Checks every frame whether all switches are On and the knob has reached
///     its On position; if so, triggers <see cref="ElectricPanelController.RestorePower"/>
///     and exits the view.
///
/// Cursor panning is suppressed while the player is dragging the knob (same
/// pattern as <see cref="DoorWheelDiegeticController"/>).
/// </summary>
public class ElectricPanelDiegeticController : DiegeticViewController
{
    [Header("References")]
    [Tooltip("The ElectricPanelController that owns this view.")]
    [SerializeField] private ElectricPanelController _panelController;

    [Tooltip("All circuit switches on the panel — must ALL be On to solve the puzzle.")]
    [SerializeField] private CircuitSwitch[] _switches;

    [Tooltip("The turning knob controller.")]
    [SerializeField] private TurningNobController _nob;

    [Tooltip("The BoxCollider on the Turning_nob mesh. Used for knob drag detection.")]
    [SerializeField] private Collider _nobCollider;

    [Tooltip("The outer collider on the panel root. Disabled while the view is open so it doesn't block raycasts to the switches.")]
    [SerializeField] private Collider _panelCollider;

    // ─── Runtime state ────────────────────────────────────────────────────────

    private bool _isDraggingNob;
    private float _lastMouseAngle;
    private HighlightEffect _hoveredHighlight;

    // ─── DiegeticViewController overrides ────────────────────────────────────

    /// <summary>Suppress camera panning while the player is dragging the knob.</summary>
    protected override bool SuppressCameraMovement => _isDraggingNob;
    protected override bool UsesPointer => true;
    protected override bool PointerBlocked => _isDraggingNob;

    protected override void OnOpened()
    {
        if (_panelCollider != null) _panelCollider.enabled = false;

        // Hide the player HUD while the player is focused on the diegetic panel view.
        UIController.Instance?.ClosePlayerUI();
    }

    protected override void OnClosed()
    {
        // Release knob drag and spring it back if not at On.
        if (_isDraggingNob)
        {
            _isDraggingNob = false;
            _nob?.OnRelease();
        }

        SetHoveredHighlight(null);

        if (_panelCollider != null) _panelCollider.enabled = true;

        // Restore the player HUD now that the panel view is closing.
        UIController.Instance?.ShowPlayerUI();

        // Notify the panel controller so it can close the door.
        _panelController?.OnViewClosed();
    }

    protected override void OnUpdate()
    {
        // A grid outage started while the view was open (its OnPowerOff may still be waiting on
        // the blackout wave). The panel can't restore this outage, so leave and say why.
        if (_panelController != null && _panelController.IsGridOutage)
        {
            Close();
            _panelController.ShowDeadPanelFeedbackLocal();
            return;
        }

        Camera cam = RaycastCamera;
        if (cam == null) return;

        if (_isDraggingNob)
            HandleNobDrag(cam);
        else
            HandleHoverAndClick(cam);
    }

    // ─── Hover and click ─────────────────────────────────────────────────────

    private void HandleHoverAndClick(Camera cam)
    {
        Ray ray = cam.ScreenPointToRay(PointerPosition);
        bool didHit = Physics.Raycast(ray, out RaycastHit hit, 100f, ~0, QueryTriggerInteraction.Collide);

        bool hitNob = didHit && _nobCollider != null && hit.collider == _nobCollider;
        CircuitSwitch switchHit = didHit && !hitNob ? hit.collider.GetComponentInParent<CircuitSwitch>() : null;

        // Hover highlight: knob or switch under the cursor.
        HighlightEffect hoverTarget = null;
        if (hitNob)                 hoverTarget = _nobCollider.GetComponent<HighlightEffect>();
        else if (switchHit != null) hoverTarget = switchHit.GetComponent<HighlightEffect>();
        SetHoveredHighlight(hoverTarget);

        if (!PointerDown || !didHit) return;

        if (hitNob)
        {
            BeginNobDrag(cam);
        }
        else
        {
            if (switchHit == null) return;

            switchHit.OnClick();
            _panelController?.NotifySwitchFlipped(switchHit);

            // Touching a breaker switch while power is already on trips the breaker and cuts
            // power entirely, same as a real panel.
            if (_panelController != null && _panelController.IsPowerOn)
            {
                _panelController.TripPower();
                return;
            }

            CheckPuzzleSolved();
        }
    }

    // ─── Knob drag ────────────────────────────────────────────────────────────

    private void BeginNobDrag(Camera cam)
    {
        _isDraggingNob = true;
        _lastMouseAngle = ScreenAngleAroundNob(cam);
    }

    private void HandleNobDrag(Camera cam)
    {
        if (!PointerHeld)
        {
            _isDraggingNob = false;

            // Sample BEFORE OnRelease: StartCoroutine runs the spring-back's first step
            // synchronously, which already pulls progress down by springSpeed * deltaTime.
            // On lower-framerate peers (typically clients) that dropped it below the On
            // threshold, so the solve silently failed even with every switch On.
            bool reachedOn = _nob != null && _nob.IsAtOnPosition;
            _nob?.OnRelease();
            CheckPuzzleSolved(reachedOn);
            return;
        }

        if (_nob == null) return;

        if (GoodCopBadCop.Input.ActiveInputDeviceTracker.IsGamepad && UnityEngine.InputSystem.Gamepad.current is { } pad)
        {
            // RT grips the knob. A steady push turns it without tracing a circle around a tiny target.
            Vector2 turn = pad.leftStick.ReadValue() + pad.rightStick.ReadValue() + pad.dpad.ReadValue();
            _nob.AddDragDelta(-Mathf.Clamp(turn.x + turn.y, -1f, 1f) * 300f * Time.deltaTime);
            return;
        }

        float current = ScreenAngleAroundNob(cam);
        float delta   = Mathf.DeltaAngle(_lastMouseAngle, current);
        _lastMouseAngle = current;

        _nob.AddDragDelta(delta);
    }

    // ─── Puzzle check ─────────────────────────────────────────────────────────

    private void CheckPuzzleSolved() => CheckPuzzleSolved(_nob != null && _nob.IsAtOnPosition);

    private void CheckPuzzleSolved(bool nobAtOn)
    {
        if (_nob == null || !nobAtOn) return;

        bool allSwitchesOn = true;
        if (_switches != null)
        {
            foreach (CircuitSwitch sw in _switches)
            {
                if (sw != null && !sw.IsOn)
                {
                    allSwitchesOn = false;
                    break;
                }
            }
        }

        if (!allSwitchesOn)
        {
            // The knob reached On but not every switch is On — fail the attempt and reset
            // the whole panel back to Off.
            ResetPanel();
            return;
        }

        // All switches are On and the knob has reached its On position — restore power!
        _panelController?.RestorePower();

        // Exit the view right away (as documented above). Staying inside it meant the very next
        // click on any breaker — now that power is on — tripped the breaker and cut power again.
        Close();
    }

    private void ResetPanel()
    {
        _nob?.ForceSpringBack();

        if (_switches != null)
            foreach (CircuitSwitch sw in _switches)
                sw?.SetSwitchOff();

        // Extra one-shot cue on top of the individual switch-flip sounds, signalling that
        // the whole panel just failed and reset.
        _panelController?.PlayAllSwitchesResetSound();

        // Replicate the reset (switch states + cue) to the other players.
        _panelController?.NotifySwitchesReset();
    }

    // ─── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Moves the hover highlight to <paramref name="target"/> (null clears it). While dragging
    /// the knob, hover isn't re-evaluated, so the knob stays highlighted until release.
    /// </summary>
    private void SetHoveredHighlight(HighlightEffect target)
    {
        if (_hoveredHighlight == target) return;
        if (_hoveredHighlight != null) _hoveredHighlight.SetHighlighted(false);
        _hoveredHighlight = target;
        if (_hoveredHighlight != null) _hoveredHighlight.SetHighlighted(true);
    }

    private float ScreenAngleAroundNob(Camera cam)
    {
        if (_nobCollider == null) return 0f;
        Vector2 screen = cam.WorldToScreenPoint(_nobCollider.transform.position);
        Vector2 dir    = PointerPosition - screen;
        return Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
    }
}
