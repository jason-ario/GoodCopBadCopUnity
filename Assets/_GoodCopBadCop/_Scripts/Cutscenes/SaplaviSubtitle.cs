using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace GoodCopBadCop.Cutscenes
{
    public sealed class SaplaviSubtitle : Marker, INotification
    {
        [LocalizeField] public string speaker;
        [LocalizeField, TextArea] public string line;
        public PropertyName id => new PropertyName(nameof(SaplaviSubtitle));
    }
}
