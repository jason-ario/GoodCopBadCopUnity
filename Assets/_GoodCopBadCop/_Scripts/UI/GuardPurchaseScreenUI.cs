using Image = UnityEngine.UI.Image;
using Duty = GuardPurchasePoint.Duty;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Drives the Guard Purchase Screen.
/// Supports two display modes:
/// - Purchase mode: shows the hiring cost and disables confirmation when funds are short.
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

    [SerializeField] private Texture2D _portrait;
    [SerializeField] private Sprite _reportPaper, _stamp, _highlight;
    [SerializeField] private Sprite _trashIcon, _graffitiIcon, _fenceIcon, _rifleIcon, _armorIcon;
    [SerializeField] private Sprite _coupon, _warningIcon, _check;
    [SerializeField] private Texture2D _cross;

    private GuardPurchasePoint _post;
    private int _price;
    private int _shownFrame = -1;

    private enum Icon { Trash, Graffiti, Fence, Rifle, Armor }

    private static readonly Color Ink = new Color32(40, 34, 29, 255);
    private static readonly Color Faded = new Color32(82, 67, 53, 255);

    private static readonly Color Paper = new Color32(255, 245, 219, 255);
    // Darken the flat gold ticket on paper, keeping its cutouts readable.
    private static readonly Color TicketOnPaper = new Color(.64f, .52f, .34f);
    private static readonly Color Selected = new Color32(30, 72, 39, 255);
    private static readonly Color Red = new Color32(150, 36, 21, 255);

    private sealed class Choice
    {
        public Button Button;
        public Image Symbol, Check, Ticket, Wash;
        public TextMeshProUGUI Title, Detail, Price;
    }

    private RectTransform _backing, _orders, _exit;
    private TextMeshProUGUI _details, _duties, _equipment, _warning, _guarding, _okay;
    private TextMeshProUGUI _hireTitle, _balance, _service, _extra, _confirm, _cancel;
    private TextMeshProUGUI _hireCost;
    private Choice _trash, _graffiti, _fence, _rifle, _armor;

    public void SetPurchaseMode(int price)
    {
        _post = null;
        _price = price;
    }

    public void SetHiredMode(GuardPurchasePoint post) => _post = post;

    private void OnEnable()
    {
        _shownFrame = Time.frameCount;
        if (_post == null && _hireTitle == null)
        {
            // Assign font roles and sizes before LocalizedText captures them on enable.
            _purchaseContent.SetActive(false);
            BuildPurchasePanel();
        }
        _purchaseContent.SetActive(_post == null);
        if (_exit == null) BuildExit();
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

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one * .5f;
        rect.localScale = Vector3.one;
        rect.sizeDelta = new Vector2(width, height);
        rect.anchoredPosition = new Vector2(x, y);
    }

    private static T Graphic<T>(Transform parent, string label, float x, float y, float w, float h, Color color)
        where T : MaskableGraphic
    {
        var go = new GameObject(label, typeof(RectTransform), typeof(T));
        go.transform.SetParent(parent, false);
        var graphic = go.GetComponent<T>();
        Place(graphic.rectTransform, x, y, w, h);
        graphic.color = color;
        graphic.raycastTarget = false;
        return graphic;
    }

    private static Image Art(Transform parent, Sprite sprite, float x, float y, float w, float h, Color color)
    {
        var image = Graphic<Image>(parent, sprite.name, x, y, w, h, color);
        image.sprite = sprite;
        return image;
    }

    private static Image Symbol(Transform parent, Sprite sprite, float x, float y, float size, Color color)
    {
        var image = Art(parent, sprite, x, y, size, size, color);
        image.preserveAspect = true;
        return image;
    }

    // The typewriter numerals sit slightly above the center of their text box.
    private Image Coupon(Transform parent, float x, float y, float size, Color color) =>
        Symbol(parent, _coupon, x, y + 4f, size, color);

    private void BuildExit()
    {
        _exit = Instantiate(_dismiss, transform, false);
        _exit.name = "Close guard screen";
        _exit.Find("Container").gameObject.SetActive(false);
        var button = ConfigureButton(_exit, 0, 0, 72, 72);
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(() => UIController.Instance.CloseGuardPurchaseScreen());
        // The game's confirmation artwork pairs a tick with a cross on the right.
        var cross = Graphic<RawImage>(_exit, "Close", 0, 0, 44, 44, new Color(.72f,.45f,.35f,1));
        cross.texture = _cross;
        cross.uvRect = new Rect(.56f, .24f, .44f, .52f);
    }

    // Use the shift report's typewriter role, including its language-specific fonts.
    private TextMeshProUGUI Label(Transform parent, string name, float x, float y, float width,
        float size, Color color, TextAlignmentOptions alignment = TextAlignmentOptions.Center,
        string role = "ID Card")
    {
        var text = Graphic<TextMeshProUGUI>(parent, name, x, y, width, size * 1.5f, color);
        text.font = _status.font;
        text.alignment = alignment;
        text.enableAutoSizing = true;
        text.fontSizeMin = 15;
        text.fontSizeMax = size;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.gameObject.AddComponent<LocalizedText>().fontRole = role;
        return text;
    }

    private void Rule(float y, float opacity = .45f)
    {
        Graphic<Image>(_orders, "Rule", 0, y, 1100, 2, new Color(Ink.r, Ink.g, Ink.b, opacity));
    }

    private TextMeshProUGUI Section(float y)
    {
        var label = Label(_orders, "Section", -292, y, 516, 33, Red, TextAlignmentOptions.Left);
        label.characterSpacing = 4;
        label.fontStyle = FontStyles.UpperCase;
        Rule(y - 30, .65f);
        return label;
    }

    private void Portrait(Transform parent, float x, float y)
    {
        var frame = Graphic<Image>(parent, "ID photo", x, y, 112, 116, Ink);
        frame.rectTransform.localRotation = Quaternion.Euler(0, 0, 4);
        Graphic<RawImage>(frame.transform, "Guard photo", 0, 0, 104, 108, Color.white).texture = _portrait;
    }

    private void BuildPurchasePanel()
    {
        var panel = (RectTransform)_purchaseContent.transform;
        Place(panel, 0, 0, 1040, 528);
        var paper = Art(panel, _reportPaper, 0, 0, 1040, 528, Color.white);
        paper.rectTransform.SetAsFirstSibling();
        paper.raycastTarget = true;
        panel.Find("Title Text").gameObject.SetActive(false);
        Portrait(panel, -390, 163);
        _hireTitle = Label(panel, "Hire guard", -103, 163, 390, 62, Ink, TextAlignmentOptions.Left);
        Coupon(panel, 130, 163, 44, TicketOnPaper);
        _balance = Label(panel, "Balance", 272, 163, 224, 34, Ink, TextAlignmentOptions.Left);
        Graphic<Image>(panel, "Rule", 0, 72, 900, 2, Faded);
        _service = Label(panel, "Service", 0, 16, 900, 44, Ink, role: "Secondary UI");
        _extra = Label(panel, "Training", 0, -44, 900, 30, Faded);

        // Preserve the prefab's purchase and cancel callbacks.
        var buttons = (RectTransform)_yesButton.transform.parent;
        buttons.GetComponent<HorizontalLayoutGroup>().enabled = false;
        Place(buttons, 0, -156, 900, 96);
        var yes = (RectTransform)_yesButton.transform;
        var no = (RectTransform)buttons.Find("Panel No");
        ConfigureButton(yes, -204, 0, 386, 96);
        ConfigureButton(no, 204, 0, 386, 96);
        yes.Find("Container").gameObject.SetActive(false);
        no.Find("Container").gameObject.SetActive(false);
        var colors = _yesButton.colors;
        colors.normalColor = Selected;
        colors.highlightedColor = colors.selectedColor = new Color32(91, 126, 64, 255);
        colors.pressedColor = Ink;
        colors.disabledColor = new Color(.2f, .2f, .2f, .7f);
        _yesButton.colors = colors;
        _confirm = Label(yes, "Hire", -67, 0, 184, 39, Paper);
        Coupon(yes, 57, 0, 40, Color.white);
        _priceLabel.gameObject.SetActive(false);
        _hireCost = Label(yes, "Cost", 119, 0, 82, 36, Paper);
        Art(no, _stamp, 0, 0, 368, 86, Ink);
        _cancel = Label(no, "Cancel", 0, 0, 322, 39, Ink);
    }

    private void BuildEquipmentPanel()
    {
        var panel = _hiredPanel.transform;
        _backing = Art(panel, _reportPaper, 0, 0, 1240, 956, Color.white).rectTransform;
        _backing.SetAsFirstSibling();
        _backing.GetComponent<Image>().raycastTarget = true;
        _status.GetComponent<LocalizedText>().key = "";
        _status.GetComponent<LocalizedText>().fontRole = "ID Card";
        _status.GetComponent<TMPWobbleText>().enabled = false;
        _status.color = Ink;
        _status.enableAutoSizing = true;
        _status.fontSizeMin = 25;
        _status.fontSizeMax = 68;
        _details = Label(panel, "Deployment status", 0, 0, 820, 34, Ink);
        _orders = new GameObject("Orders", typeof(RectTransform)).GetComponent<RectTransform>();
        _orders.SetParent(panel, false);
        Place(_orders, 0, 0, 1240, 956);
        Portrait(_orders, -490, 382);
        Coupon(_orders, 207, 380, 46, TicketOnPaper);
        _guarding = Label(_orders, "Guard status", 262, 272, 576, 28, Faded, TextAlignmentOptions.Right);
        _duties = Section(272);
        foreach (int x in new[] { -184, 184 })
            Graphic<Image>(_orders, "Divider", x, 110, 2, 218, new Color(.16f, .14f, .12f, .32f));
        _trash = AddChoice(Icon.Trash, _trashIcon, -368, 110, () => _post.Assign(Duty.Trash));
        _graffiti = AddChoice(Icon.Graffiti, _graffitiIcon, 0, 110, () => _post.Assign(Duty.Graffiti));
        _fence = AddChoice(Icon.Fence, _fenceIcon, 368, 110, () => _post.Assign(Duty.Fence));
        _equipment = Section(-52);
        _rifle = AddChoice(Icon.Rifle, _rifleIcon, 0, -138, () => _post.BuyUpgrade(GuardPurchasePoint.Gear.Rifle));
        Rule(-191, .24f);
        _armor = AddChoice(Icon.Armor, _armorIcon, 0, -244, () => _post.BuyUpgrade(GuardPurchasePoint.Gear.Armor));
        Rule(-298);
        Symbol(_orders, _warningIcon, -522, -374, 44, Ink);
        _warning = Label(_orders, "Equipment loss", -105, -374, 736, 30, Faded, TextAlignmentOptions.Left);
        ConfigureButton(_dismiss, 424, -374, 240, 84);
        _dismiss.Find("Container").gameObject.SetActive(false);
        Art(_dismiss, _stamp, 0, 0, 234, 78, Ink);
        _okay = Label(_dismiss, "Okay", 0, 0, 194, 36, Ink);
        _dismiss.SetAsLastSibling();
    }

    // Reuse the existing button's navigation, sounds and events. The highlight
    // is only visible for pointer or gamepad focus, leaving the paper exposed.
    private Button ConfigureButton(RectTransform rect, float x, float y, float w, float h)
    {
        Place(rect, x, y, w, h);
        rect.GetComponent<Animator>().enabled = false;
        rect.GetComponent<CanvasGroup>().alpha = 1;
        var image = rect.GetComponent<Image>();
        image.raycastTarget = true;
        image.sprite = _highlight;
        image.color = Color.white;
        var button = rect.GetComponent<Button>();
        button.targetGraphic = image;
        button.transition = Selectable.Transition.ColorTint;
        var focus = new Color(1, 1, 1, .38f);
        button.colors = new ColorBlock
        {
            normalColor = Color.clear, highlightedColor = focus, selectedColor = focus,
            pressedColor = new Color(1, 1, 1, .65f), disabledColor = Color.clear,
            colorMultiplier = 1, fadeDuration = .08f
        };
        return button;
    }

    private Choice AddChoice(Icon icon, Sprite symbol, float x, float y, UnityEngine.Events.UnityAction action)
    {
        bool duty = icon is Icon.Trash or Icon.Graffiti or Icon.Fence;
        var row = Instantiate(_dismiss, _orders, false);
        row.name = icon.ToString();
        row.Find("Container").gameObject.SetActive(false);
        var choice = new Choice { Button = ConfigureButton(row, x, y, duty ? 356 : 1100, duty ? 254 : 100) };
        choice.Button.onClick = new Button.ButtonClickedEvent();
        choice.Button.onClick.AddListener(action);
        choice.Wash = Art(row, _highlight, 0, 0, row.sizeDelta.x, row.sizeDelta.y,
            duty ? Selected : new Color(.15f, .38f, .14f, .18f));
        float size = duty ? 86 : icon == Icon.Rifle ? 82 : 66;
        choice.Symbol = Symbol(row, symbol, duty ? 0 : -493, duty ? 61 : 0, size, Ink);
        choice.Title = Label(row, "Name", duty ? 0 : -248, duty ? -14 : 0, 338,
            44, Ink, duty ? TextAlignmentOptions.Center : TextAlignmentOptions.Left, "Secondary UI");
        choice.Check = Symbol(row, _check, duty ? -85 : 308, duty ? -79 : 0, 38, duty ? Paper : Selected);
        choice.Detail = Label(row, "Action", duty ? 0 : 77, duty ? -79 : 0, duty ? 222 : 334,
            32, Ink, duty ? TextAlignmentOptions.Center : TextAlignmentOptions.Left);
        choice.Ticket = Coupon(row, duty ? 45 : 407, duty ? -79 : 0, 40, TicketOnPaper);
        choice.Price = Label(row, "Cost", duty ? 96 : 478, duty ? -79 : 0, duty ? 64 : 90, 34, Ink);
        return choice;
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
            bool affordable = balance >= _price;
            _exit.anchoredPosition = new Vector2(435, 163);
            _hireTitle.text = Loc.T("Hire guard");
            _balance.text = Loc.T("{0} coupons", balance);
            _balance.color = affordable ? Ink : Red;
            _service.text = Loc.T("Defends this post against mutants.");
            _extra.text = affordable ? Loc.T("Training and equipment cost extra.") :
                _price - balance == 1 ? Loc.T("You need 1 more coupon to hire this guard.") :
                Loc.T("You need {0} more coupons to hire this guard.", _price - balance);
            _extra.color = affordable ? Faded : Red;
            _confirm.text = Loc.T("Hire");
            _cancel.text = Loc.T("Cancel");
            _hireCost.text = _price.ToString();
            _yesButton.interactable = affordable;
            return;
        }

        bool ready = _post.Hired && _post.Arrived;
        _orders.gameObject.SetActive(ready);
        _exit.anchoredPosition = ready ? new Vector2(532, 382) : new Vector2(403, 127);
        _backing.sizeDelta = ready ? new Vector2(1240, 956) : new Vector2(980, 425);
        _status.text = !_post.Hired ? Loc.T("Guard lost") :
            ready ? Loc.T("Guard orders") : Loc.T("Guard on the way");
        _status.alignment = ready ? TextAlignmentOptions.Left : TextAlignmentOptions.Center;
        Place(_status.rectTransform, ready ? -119 : 0, ready ? 382 : 98, ready ? 556 : 690, 90);
        _okay.text = Loc.T("Okay");
        _details.text = !_post.Hired ? Loc.T("Reopen this post to hire a replacement.") :
            ready ? Loc.T("{0} coupons", balance) : Loc.T("Upgrades unlock when the guard reaches this post.");
        _details.alignment = ready ? TextAlignmentOptions.Left : TextAlignmentOptions.Center;
        _details.color = Ink;
        Place(_details.rectTransform, ready ? 355 : 0, ready ? 380 : 4, ready ? 224 : 870, 65);
        _dismiss.anchoredPosition = ready ? new Vector2(424, -374) : new Vector2(0, -104);
        if (!ready) return;

        _duties.text = Loc.T("Checkpoint integrity");
        _guarding.text = Loc.T("Guards the post between tasks.");
        _equipment.text = Loc.T("Equipment upgrades");
        _warning.text = Loc.T("If this guard dies, all upgrades are lost.");
        ShowDuty(_fence, Duty.Fence, Loc.T("Fence repairs"), balance);
        ShowDuty(_trash, Duty.Trash, Loc.T("Trash cleanup"), balance);
        ShowDuty(_graffiti, Duty.Graffiti, Loc.T("Graffiti cleanup"), balance);
        ShowGear(_rifle, GuardPurchasePoint.Gear.Rifle, Loc.T("Heavy rifle"), Loc.T("2x damage"), _post.RiflePrice, balance);
        ShowGear(_armor, GuardPurchasePoint.Gear.Armor, Loc.T("Body armor"), Loc.T("35% less damage"), _post.ArmorPrice, balance);
    }

    private void ShowDuty(Choice choice, Duty duty, string title, int balance)
    {
        bool active = _post.Assignment == duty;
        bool trained = GuardPurchasePoint.IsTrained(_post.Equipment, duty);
        int price = trained ? 0 : _post.TrainingPrice(duty);
        ShowChoice(choice, title, active, price, balance);
        choice.Detail.text = active ? Loc.T("On duty") : Loc.T("Assign");
        choice.Detail.color = active ? Paper : price > balance ? Faded : Ink;
        Place(choice.Detail.rectTransform, active ? 23 : trained ? 0 : -56, -79, active ? 162 : 144, 54);
    }

    private void ShowGear(Choice choice, GuardPurchasePoint.Gear gear, string title, string benefit, int price, int balance)
    {
        bool owned = (_post.Equipment & gear) != 0;
        ShowChoice(choice, title, owned, owned ? 0 : price, balance);
        choice.Detail.text = benefit;
        if (owned)
        {
            choice.Price.text = Loc.T("Equipped");
            choice.Price.color = Selected;
        }
        Place(choice.Price.rectTransform, owned ? 434 : 478, 0, owned ? 200 : 90, 56);
    }

    private static void ShowChoice(Choice choice, string title, bool selected, int price, int balance)
    {
        choice.Title.text = title;
        choice.Button.interactable = !selected && balance >= price;
        choice.Symbol.color = choice.Title.color = selected ? choice.Check.color : Ink;
        choice.Check.gameObject.SetActive(selected);
        choice.Wash.gameObject.SetActive(selected);
        choice.Ticket.gameObject.SetActive(price > 0);
        choice.Price.text = price > 0 ? price.ToString() : "";
        choice.Price.color = price > balance ? Faded : Ink;
    }
}
