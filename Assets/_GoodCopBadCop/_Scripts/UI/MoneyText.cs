using System.Collections;
using TMPro;
using UnityEngine;

public class MoneyText : MonoBehaviour
{
    [SerializeField] TextMeshProUGUI moneyText;

    [Tooltip("Keep the authored font in every language. The label only shows digits, which every font has, and a " +
             "language's UI font (e.g. Oswald for Polish) can be taller or have a different baseline, which breaks the HUD layout.")]
    [SerializeField] bool keepAuthoredFont = true;

    private GlobalHostVariables _host;

    private void Awake()
    {
        if (keepAuthoredFont && moneyText != null && moneyText.GetComponent<LocalizedText>() == null)
            LocalizationTextRuntime.KeepOwnFont(moneyText);
    }

    private void OnEnable()
    {
        StartCoroutine(BindBalance());
    }

    private IEnumerator BindBalance()
    {
        while (GlobalHostVariables.Instance == null)
            yield return null;

        _host = GlobalHostVariables.Instance;
        _host.money.OnValueChanged += UpdateText;
        // The shop hides the HUD while the server deducts the purchase price.
        moneyText.text = _host.money.Value.ToString();
    }

    private void OnDisable()
    {
        StopAllCoroutines();
        if (_host != null)
            _host.money.OnValueChanged -= UpdateText;
        _host = null;
    }

    private void UpdateText(int previousValue, int newValue)
    {
        moneyText.text = newValue.ToString();
    }
}
