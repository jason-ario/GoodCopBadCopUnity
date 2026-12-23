using System.Collections;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using TMPro;

/// <summary>
/// Displays today's prohibited goods categories on the "Prohibited Goods Sign" — reads directly
/// from <see cref="SortMailTask.ProhibitedGoodsToday"/>, which is replicated to all clients, so
/// the sign always matches whatever <see cref="SortMailTask"/> chose for the current delivery.
/// <see cref="SortMailTask"/> rolls today's categories at day start (see
/// <see cref="SortMailTask.OnDayChanged"/>), so this display refreshes at day start too, not
/// whenever the mail task itself actually kicks off.
///
/// Plain MonoBehaviour (not networked) — it just observes the already-replicated
/// <see cref="NetworkList{T}"/> on <see cref="SortMailTask"/>. Since SortMailTask is a scene
/// object, it may not be spawned yet when this component enables, so binding is retried until
/// it becomes available (covers both host/server start-up and late-joining clients).
///
/// The paper and its 3D text write depth before volumetric fog is composited.
/// </summary>
public class ProhibitedGoodsSignDisplay : MonoBehaviour
{
    [Tooltip("TMP labels on the sign, one per prohibited-goods slot, in display order.")]
    [SerializeField] private TextMeshPro[] _goodsTypeTexts;

    [Tooltip("Text shown in a slot when there is no prohibited category for it today.")]
    [SerializeField, LocalizeField] private string _emptySlotText = "";

    [Tooltip("The WorldSpace canvas holding the sign's HiddenUI text. Kept inactive except while " +
             "the render camera is capturing it, so it never sits around doing nothing.")]
    [SerializeField] private GameObject _signCanvas;

    private InspectionBench _inspection;
    private SortMailTask _boundTask;
    private TextMeshPro[] _labels;

    private void Awake()
    {
        _inspection = GetComponentInParent<InspectionBench>(true);
        _labels = GetComponentsInChildren<TextMeshPro>(true);
    }

    // A localized font may finish switching after the task or language event.
    // Bind its live atlas on TMP's local material, leaving shared font assets untouched.
    private IEnumerator BindSignInk()
    {
        yield return null;
        foreach (var label in _labels)
        {
            if (!label || !label.font || !label.font.atlasTexture) continue;
            var ink = label.fontMaterial;
            if (!ink || !ink.HasProperty("_AlphaClip")) continue;
            ink.mainTexture = label.font.atlasTexture;
            ink.SetFloat("_ZWrite", 1);
            ink.SetFloat("_AlphaClip", 1);
            ink.EnableKeyword("_ALPHATEST_ON");
            ink.renderQueue = 2451;
            label.ForceMeshUpdate();
        }
    }

    private void OnEnable()
    {
        Loc.LanguageChanged += OnLanguageChanged;
        if (_inspection)
        {
            CampaignManager.OnDayChanged += RefreshOrder;
            RefreshDisplay();
        }
        else TryBind();
        StartCoroutine(BindSignInk());
    }

    private void OnDisable()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        CampaignManager.OnDayChanged -= RefreshOrder;
        Unbind();
    }

    private void OnLanguageChanged()
    {
        RefreshDisplay();
        StartCoroutine(BindSignInk());
    }

    private void Update()
    {
        if (!_inspection && _boundTask == null)
            TryBind();
    }

    private void RefreshOrder(int day) => RefreshDisplay();

    private void TryBind()
    {
        SortMailTask task = SortMailTask.Instance;
        if (task == null || !task.IsSpawned) return;

        _boundTask = task;
        _boundTask.ProhibitedGoodsToday.OnListChanged += HandleProhibitedGoodsChanged;
        RefreshDisplay();
    }

    private void Unbind()
    {
        if (_boundTask == null) return;
        _boundTask.ProhibitedGoodsToday.OnListChanged -= HandleProhibitedGoodsChanged;
        _boundTask = null;
    }

    private void HandleProhibitedGoodsChanged(NetworkListEvent<FixedString64Bytes> _)
    {
        RefreshDisplay();
    }

    // Also runs on Loc.LanguageChanged: TranslateSource bakes the current language into the label (with the
    // already-localized marker, so render-time localization skips it), while each label's LocalizedText swaps
    // to the new language's font. Without re-translating here, the old language's glyphs render as tofu boxes.
    private void RefreshDisplay()
    {
        if (_inspection)
        {
            for (int i = 0; i < _goodsTypeTexts.Length; i++)
                _goodsTypeTexts[i].text = Loc.TranslateSource(_inspection.ListedCategory(i));
            return;
        }
        if (_boundTask == null || _goodsTypeTexts == null) return;

        NetworkList<FixedString64Bytes> prohibited = _boundTask.ProhibitedGoodsToday;
        for (int i = 0; i < _goodsTypeTexts.Length; i++)
        {
            if (_goodsTypeTexts[i] == null) continue;
            _goodsTypeTexts[i].text = i < prohibited.Count ? Loc.TranslateSource(prohibited[i].ToString()) : Loc.TranslateSource(_emptySlotText);
        }
    }
    
}

