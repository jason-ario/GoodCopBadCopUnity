using Duty = GuardPurchasePoint.Duty;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Drives the Guard Purchase Screen.
/// Supports two display modes:
/// - Purchase mode: shows price and Yes/No buttons, greying out Yes when the player cannot afford the guard.
/// - Hired mode: manages equipment and duties.
/// Set the mode before activating the screen's root GameObject.
/// </summary>
public class GuardPurchaseScreenUI : MonoBehaviour
{
    [Header("Purchase Mode")]
    [SerializeField] private GameObject _purchaseContent;
    [SerializeField] private TextMeshProUGUI _priceLabel;
    [SerializeField] private Button _yesButton;

    [Header("Hired Mode")]
    [SerializeField] private GameObject _hiredPanel;

    [SerializeField] private TextMeshProUGUI _status;
    [SerializeField] private RectTransform _dismiss;

    private GuardPurchasePoint _post;
    private int _price;
    private int _shownFrame = -1;
    private Button _rifle, _armor, _security, _trash, _graffiti;
    private TextMeshProUGUI _securityText, _trashText, _graffitiText;
    private RectTransform _backing;
    private TextMeshProUGUI _rifleText, _armorText, _details, _warning;

    public void SetPurchaseMode(int price)
    {
        _post = null;
        _price = price;
    }

    public void SetHiredMode(GuardPurchasePoint post) => _post = post;

    private void OnEnable()
    {
        _shownFrame = Time.frameCount;
        _purchaseContent.SetActive(_post == null);
        if (_post != null)
        {
            if (_rifle == null) BuildEquipmentPanel();
            _post.Changed += Refresh;
        }
        _hiredPanel.SetActive(_post != null);
        if (GlobalHostVariables.Instance != null)
            GlobalHostVariables.Instance.money.OnValueChanged += OnMoneyChanged;
        Loc.LanguageChanged += Refresh;
        Refresh();
    }

    private void OnDisable()
    {
        if (_post != null) _post.Changed -= Refresh;
        if (GlobalHostVariables.Instance != null)
            GlobalHostVariables.Instance.money.OnValueChanged -= OnMoneyChanged;
        Loc.LanguageChanged -= Refresh;
    }

    // Reuse the existing panel's art, hover animation, sounds and navigation.
    private void BuildEquipmentPanel()
    {
        _backing = AddBacking("Guard orders", new Color(0.065f, 0.058f, 0.045f, 0.98f), 0);
        _backing.SetAsFirstSibling();
        _status.GetComponent<LocalizedText>().enabled = false;
        _status.rectTransform.sizeDelta = new Vector2(900, 80);
        _details = AddCaption("Deployment status", 33);
        _warning = AddCaption("Equipment loss", 29);
        _warning.color = new Color(1f, 0.76f, 0.48f);
        _rifle = AddChoice("Rifle", -51, () => _post.BuyUpgrade(GuardPurchasePoint.Gear.Rifle), out _rifleText);
        _armor = AddChoice("Armor", -139, () => _post.BuyUpgrade(GuardPurchasePoint.Gear.Armor), out _armorText);
        _security = AddChoice("Security", 213, () => _post.Assign(Duty.Security), out _securityText);
        _trash = AddChoice("Trash", 125, () => _post.Assign(Duty.Trash), out _trashText);
        _graffiti = AddChoice("Graffiti", 37, () => _post.Assign(Duty.Graffiti), out _graffitiText);
    }

    private RectTransform AddBacking(string label, Color color, float y)
    {
        var go = new GameObject(label, typeof(RectTransform), typeof(UnityEngine.UI.Image));
        var image = go.GetComponent<UnityEngine.UI.Image>();
        image.color = color;
        image.raycastTarget = false;
        var rect = image.rectTransform;
        rect.SetParent(_hiredPanel.transform, false);
        rect.anchoredPosition = new Vector2(0, y);
        return rect;
    }

    private TextMeshProUGUI AddCaption(string label, float size)
    {
        var text = Instantiate(_priceLabel, _hiredPanel.transform, false);
        text.name = label;
        text.GetComponent<LocalizedText>().enabled = false;
        text.rectTransform.localScale = Vector3.one;
        text.rectTransform.anchorMin = text.rectTransform.anchorMax = Vector2.one * 0.5f;
        text.rectTransform.sizeDelta = new Vector2(1100, 80);
        text.enableAutoSizing = true;
        text.fontSizeMin = 20;
        text.fontSizeMax = size;
        text.color = new Color(0.82f, 0.82f, 0.82f);
        text.raycastTarget = false;
        return text;
    }

    private Button AddChoice(string label, float y, UnityEngine.Events.UnityAction action, out TextMeshProUGUI text)
    {
        var strip = AddBacking(label + " background", new Color(0.21f, 0.19f, 0.14f), y);
        strip.sizeDelta = new Vector2(920, 76);
        var row = Instantiate(_dismiss, _hiredPanel.transform, false);
        row.name = label;
        strip.SetParent(row, false);
        strip.anchoredPosition = Vector2.zero;
        strip.SetAsFirstSibling();
        row.anchoredPosition = new Vector2(0, y);
        row.sizeDelta = new Vector2(920, 76);
        var button = row.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(action);
        text = row.Find("Container/Text Button").GetComponent<TextMeshProUGUI>();
        text.GetComponent<LocalizedText>().enabled = false;
        text.rectTransform.sizeDelta = new Vector2(875, 71);
        text.rectTransform.localScale = Vector3.one;
        text.enableAutoSizing = true;
        text.fontSizeMin = 20;
        text.fontSizeMax = 35;
        return button;
    }

    private void Update()
    {
        // The press that opened the screen must not also close it.
        if (Time.frameCount == _shownFrame) return;
        if (!(Gamepad.current?.buttonEast.wasPressedThisFrame ?? false)) return;
        if (ConfirmationDialogController.IsAnyOpen || ConfirmationDialogController.CancelHandledThisFrame) return;
        if (UIController.Instance == null || UIController.Instance.IsPaused) return;

        UIController.Instance.CloseGuardPurchaseScreen();
    }

    private void OnMoneyChanged(int previousValue, int newValue) => Refresh();

    private void Refresh()
    {
        int balance = GlobalHostVariables.Instance != null ? GlobalHostVariables.Instance.money.Value : 0;
        if (_post == null)
        {
            _priceLabel.text = Loc.T("{0} coupons", _price);
            _yesButton.interactable = balance >= _price;
            return;
        }

        bool ready = _post.Hired && _post.Arrived;
        _backing.sizeDelta = new Vector2(1060, ready ? 930 : 435);
        _status.text = !_post.Hired ? Loc.T("Guard lost") :
            ready ? Loc.T("Guard on duty") : Loc.T("Guard on the way");
        _status.rectTransform.anchoredPosition = new Vector2(0, ready ? 374 : 130);
        _details.rectTransform.anchoredPosition = new Vector2(0, ready ? 295 : 22);
        _details.text = !_post.Hired ? Loc.T("Reopen this post to hire a replacement.") :
            ready ? Loc.T("Available: {0} coupons", balance) :
            Loc.T("Upgrades unlock when the guard reaches this post.");
        _warning.gameObject.SetActive(ready);
        _warning.text = Loc.T("If this guard dies, all upgrades are lost.");
        _warning.rectTransform.anchoredPosition = new Vector2(0, -224);
        _dismiss.anchoredPosition = new Vector2(0, ready ? -350 : -115);
        _rifle.gameObject.SetActive(ready);
        _armor.gameObject.SetActive(ready);
        _security.gameObject.SetActive(ready);
        _trash.gameObject.SetActive(ready);
        _graffiti.gameObject.SetActive(ready);
        if (!ready) return;

        ShowDuty(_security, _securityText, Duty.Security, Loc.T("Security"), balance);
        ShowDuty(_trash, _trashText, Duty.Trash, Loc.T("Trash cleanup"), balance);
        ShowDuty(_graffiti, _graffitiText, Duty.Graffiti, Loc.T("Graffiti cleanup"), balance);

        ShowChoice(_rifle, _rifleText, GuardPurchasePoint.Gear.Rifle,
            Loc.T("Heavy rifle  /  2x damage"), _post.RiflePrice, balance);
        ShowChoice(_armor, _armorText, GuardPurchasePoint.Gear.Armor,
            Loc.T("Body armor  /  35% less damage"), _post.ArmorPrice, balance);
    }

    private void ShowDuty(Button button, TextMeshProUGUI text, Duty duty, string label, int balance)
    {
        bool active = _post.Assignment == duty;
        bool trained = GuardPurchasePoint.IsTrained(_post.Equipment, duty);
        int price = _post.TrainingPrice(duty);
        button.interactable = !active && (trained || balance >= price);
        text.text = label + "    " + (active ? Loc.T("On duty") : trained ? Loc.T("Assign") :
            Loc.T("Train & assign for {0} coupons", price));
        text.color = active ? new Color(0.64f, 0.9f, 0.66f) :
            button.interactable ? Color.white : new Color(1f, 0.65f, 0.55f);
    }

    private void ShowChoice(Button button, TextMeshProUGUI text, GuardPurchasePoint.Gear item,
        string label, int cost, int balance)
    {
        bool owned = (_post.Equipment & item) != 0;
        button.interactable = !owned && balance >= cost;
        text.text = label + "    " + (owned ? Loc.T("Equipped") : Loc.T("{0} coupons", cost));
        text.color = owned ? new Color(0.64f, 0.9f, 0.66f) :
            button.interactable ? Color.white : new Color(1f, 0.65f, 0.55f);
    }
}
