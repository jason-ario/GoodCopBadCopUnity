using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Lets players hit the gate bell post themselves, the same way the Day 5 cultist ringer does
/// (<see cref="CultGateEvent"/>). Available every day; purely cosmetic and does not affect the
/// gate disturbance flow.
///
/// The interacting client plays <see cref="_playerAnimTrigger"/> on its player (replicated by
/// <see cref="PlayerAnimationController.SetAnimTrigger"/>) and asks the server to strike. The server
/// waits <see cref="_strikeDelay"/> (hand-to-bell contact) and then swings and rings the local
/// <see cref="CultBell"/> on every peer. A server-side cooldown stops spam from any player.
///
/// The interaction ray needs a collider on this GameObject: when <see cref="_fitColliderToBell"/>
/// is set, the BoxCollider here (added if missing) is sized around the bell's resting bounds on Awake.
/// </summary>
[RequireComponent(typeof(CultBell))]
public class CultBellInteractable : Interactable
{
    [Header("Bell")]
    [SerializeField] private CultBell _bell;

    [Header("Player Strike")]
    [Tooltip("Animator trigger played on the interacting player (body + arms). Player.controller has no Swat clip; PressButton is the closest reach.")]
    [SerializeField] private string _playerAnimTrigger = "PressButton";
    [Tooltip("Seconds from the interact press to the bell being struck (hand contact).")]
    [SerializeField, Min(0f)] private float _strikeDelay = 0.3f;
    [Tooltip("Minimum seconds between strikes (any player).")]
    [SerializeField, Min(0f)] private float _cooldown = 0.8f;
    [SerializeField] private Vector2 _intensityRange = new Vector2(0.9f, 1.15f);

    [Header("Interact Collider")]
    [Tooltip("Size this object's BoxCollider around the bell's resting bounds on Awake (adds a trigger BoxCollider if missing).")]
    [SerializeField] private bool _fitColliderToBell = true;
    [Tooltip("Extra margin (m) added on each side of the fitted collider.")]
    [SerializeField, Min(0f)] private float _colliderPadding = 0.1f;

    private float _localNextAllowedTime;
    private float _serverNextAllowedTime;

    protected override string DefaultInteractVerb => Loc.N("Ring");

    protected override void Awake()
    {
        base.Awake();
        if (_bell == null) _bell = GetComponent<CultBell>();
        if (_fitColliderToBell) FitColliderToBell();
    }

    private void FitColliderToBell()
    {
        if (_bell == null || !_bell.TryGetRestBoundsLocal(out Vector3 center, out Vector3 size)) return;

        BoxCollider box = GetComponent<BoxCollider>();
        if (box == null)
        {
            box = gameObject.AddComponent<BoxCollider>();
            box.isTrigger = true;
        }

        box.center = center;
        box.size = size + Vector3.one * (_colliderPadding * 2f);
    }

    public override void Interact(PlayerInteractionController player)
    {
        base.Interact(player);

        if (Time.time < _localNextAllowedTime) return;
        _localNextAllowedTime = Time.time + _cooldown;

        if (player != null && player.playerAnimationController != null && !string.IsNullOrEmpty(_playerAnimTrigger))
            player.playerAnimationController.SetAnimTrigger(_playerAnimTrigger);

        if (IsSpawned)
            RequestStrikeServerRpc();
        else
            StartCoroutine(StrikeAfterDelayLocal());
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestStrikeServerRpc()
    {
        if (Time.time < _serverNextAllowedTime) return;
        _serverNextAllowedTime = Time.time + _cooldown;
        StartCoroutine(StrikeAfterDelayServer());
    }

    private IEnumerator StrikeAfterDelayServer()
    {
        if (_strikeDelay > 0f) yield return new WaitForSeconds(_strikeDelay);
        if (IsSpawned) StrikeBellClientRpc(RandomIntensity());
    }

    private IEnumerator StrikeAfterDelayLocal()
    {
        if (_strikeDelay > 0f) yield return new WaitForSeconds(_strikeDelay);
        if (_bell != null) _bell.Strike(RandomIntensity());
    }

    private float RandomIntensity()
        => Random.Range(Mathf.Min(_intensityRange.x, _intensityRange.y), Mathf.Max(_intensityRange.x, _intensityRange.y));

    [ClientRpc]
    private void StrikeBellClientRpc(float intensity)
    {
        if (_bell != null) _bell.Strike(intensity);
    }
}
