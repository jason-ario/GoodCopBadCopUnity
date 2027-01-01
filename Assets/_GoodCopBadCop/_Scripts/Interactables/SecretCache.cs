using System;
using System.Collections.Generic;
using DG.Tweening;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(NetworkObject), typeof(BoxCollider))]
public sealed class SecretCache : Interactable
{
    [Serializable]
    public struct Contents
    {
        public PickableItemData item;
        public Transform slot;
    }

    [SerializeField] private string cacheId;
    [SerializeField] private Transform hinge;
    [SerializeField] private AudioSource latch;
    [SerializeField] private Contents[] contents;

    private readonly NetworkVariable<bool> _opened = new();
    private Tween _swing;

    protected override bool UseOverlayPulseForHold => true;
    public override bool ShowInteractHint => true;
    public override bool IsInteractable => base.IsInteractable && IsSpawned && !_opened.Value;
    public override bool PassesInteractionRayThrough => _opened.Value;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _opened.OnValueChanged += OnOpenedChanged;
        Apply(_opened.Value, false);
    }

    public override void OnNetworkDespawn()
    {
        _opened.OnValueChanged -= OnOpenedChanged;
        _swing?.Kill();
        SetForceHighlight(false, HighlightHold.PickupAffordance);
        base.OnNetworkDespawn();
    }

    public override void Interact(PlayerInteractionController player)
    {
        if (IsInteractable && player && player.IsOwner) OpenRpc();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void OpenRpc(RpcParams rpc = default)
    {
        if (!IsInteractable || !NetworkManager.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out var client)
            || !client.PlayerObject) return;
        var player = client.PlayerObject.GetComponentInChildren<PlayerInteractionController>();
        if (!player) return;
        var position = client.PlayerObject.transform.position;
        var nearest = GetComponent<BoxCollider>().ClosestPoint(position);
        if (Vector3.Distance(position, nearest) > player.interactDistance + .75f) return;

        // Commit before spawning so concurrent requests cannot dispense a second set.
        _opened.Value = true;
        foreach (var entry in contents)
            PickableObjectRegistry.SpawnRuntimeItemServer(entry.item, entry.slot.position, entry.slot.rotation);
    }

    private void OnOpenedChanged(bool previous, bool opened) => Apply(opened, opened);

    private void Apply(bool opened, bool animate)
    {
        SetForceHighlight(!opened, HighlightHold.PickupAffordance);
        if (opened) Highlight(false);
        GetComponent<BoxCollider>().enabled = !opened;
        _swing?.Kill();
        Vector3 angle = opened ? Vector3.right * 108f : Vector3.zero;
        if (!animate) hinge.localRotation = Quaternion.Euler(angle);
        else
        {
            if (latch) latch.Play();
            _swing = hinge.DOLocalRotate(angle, .54f).SetEase(Ease.OutCubic);
        }
    }

    // The item registry restores remaining contents independently of the lid.
    internal static string[] CaptureOpened()
    {
        var ids = new List<string>();
        foreach (var cache in FindObjectsByType<SecretCache>(FindObjectsInactive.Include))
            if (cache._opened.Value) ids.Add(cache.cacheId);
        return ids.ToArray();
    }

    internal static void RestoreOpened(string[] ids)
    {
        foreach (var cache in FindObjectsByType<SecretCache>(FindObjectsInactive.Include))
        {
            if (!cache.IsServer) continue;
            bool opened = ids != null && Array.IndexOf(ids, cache.cacheId) >= 0;
            cache._opened.OnValueChanged -= cache.OnOpenedChanged;
            cache._opened.Value = opened;
            cache._opened.OnValueChanged += cache.OnOpenedChanged;
            cache.Apply(opened, false);
        }
    }
}
