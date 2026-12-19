using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace GoodCopBadCop.Broadcast
{
    public sealed class TunerPanel : MonoBehaviour
    {
        public RectTransform[] Dials;
        public Graphic[] Selection;
        public TMP_Text[] Readouts;
        public TMP_Text Instruction, Status;
        public RectTransform Needle;
        public UnityEngine.UI.Image Progress;
        public TunerTrace Trace;
        public Transform[] Knobs;
        public bool Relay;
        private Camera _lens;
        public float Scale => _lens ? Mathf.Min(_lens.pixelWidth / 1390f, _lens.pixelHeight / 915f) : 1;

        public void Focus(Camera lens)
        {
            _lens = lens;
            GetComponent<Canvas>().worldCamera = lens;
            GetComponent<GraphicRaycaster>().enabled = lens != null;
        }

        public int DialAt(Vector2 screenPoint)
        {
            for (int i = 0; i < Dials.Length; i++)
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(Dials[i], screenPoint, _lens, out var local)
                    && local.sqrMagnitude <= 105 * 105) return i;
            }
            return -1;
        }

        public void Display(RadioTuning dial, RadioState state, int selected, float progress, bool locked, float time)
        {
            for (int i = 0; i < 3; i++)
            {
                Dials[i].localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(135, -135, dial.Fraction(i)));
                Knobs[i].localRotation = Dials[i].localRotation;
                Selection[i].enabled = selected == i && !locked;
            }
            Readouts[0].SetText("{0},{1}  МГц", dial.Frequency / 10, dial.Frequency % 10);
            Readouts[1].SetText("{0}", dial.Gain);
            Readouts[2].SetText(dial.Trim > 0 ? "+{0}" : "{0}", dial.Trim);
            Needle.anchoredPosition = new Vector2(Mathf.Lerp(-172, 172, dial.Fraction(0)), Needle.anchoredPosition.y);
            Progress.fillAmount = progress;
            bool onBand = dial.Frequency == RadioTuning.Channel;
            Status.text = locked ? "ЗАХВАТ" : progress > 0 ? "СИНХР." :
                onBand ? "НЕСУЩАЯ" : "ПОИСК";
            Instruction.text = locked ? (Relay ? Loc.T("Relay locked. Transmission aligned.") : Loc.T("Studio locked. Tune the relay at the top of the tower.")) :
                !onBand ? Loc.T("Find the district broadcast on 93.7 FM.") :
                !dial.LevelMatched(state) ? Loc.T("Adjust gain until the peaks match the dotted trace.") :
                !dial.Aligned(state) ? Loc.T("Turn fine tuning to line up the two waves.") :
                Loc.T("Hold the signal steady...");
            Trace.Refresh(dial, state, time);
        }
    }
}
