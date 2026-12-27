using UnityEngine;

public class TVController : MonoBehaviour
{
    [SerializeField] private LowFPSSecurityCamera securityCamera;
    [SerializeField] private Material liveScreen;
    [SerializeField] private Material offScreen;
    [SerializeField] private GameObject screenLight;

    private bool _unlocked;
    private bool _powered = true;

    private void Start()
    {
        // The purchase collider disappears on unlock, but the screen stays in place.
        var highlight = GetComponentInChildren<HighlightPlus.HighlightEffect>();
        if (highlight != null && securityCamera != null)
            highlight.target = securityCamera.monitorRenderer.transform;
    }

    public void Unlock()
    {
        if (_unlocked) return;

        _unlocked = true;
        _powered = ElectricityController.Instance == null || ElectricityController.Instance.IsPowerOn;
        RefreshFeed();
    }

    // Called by the booth's ElectricObject events, including power restoration.
    public void SetPowered(bool powered)
    {
        _powered = powered;
        RefreshFeed();
    }

    private void RefreshFeed()
    {
        if (securityCamera == null) return;

        bool live = _unlocked && _powered;
        securityCamera.monitorRenderer.sharedMaterial = live ? liveScreen : offScreen;
        screenLight.SetActive(live);
        securityCamera.gameObject.SetActive(live);
    }
}
