using UnityEngine;

/// <summary>
/// Runtime-only (non-networked) companion added by <see cref="CultGateEvent"/> to every spawned
/// gate cultist on every peer. Never put this on a prefab.
///
/// Takes over the cultist's Talk interaction (<see cref="ISuspectTalkOverride"/>) so talking to
/// any member of the crowd asks the server to start the recruitment dialogue.
/// </summary>
public class CultGateCultist : MonoBehaviour, ISuspectTalkOverride
{
    private CultGateEvent _owner;
    private SuspectCharacter _character;

    public SuspectCharacter Character => _character;

    public void Init(CultGateEvent owner, SuspectCharacter character)
    {
        _owner = owner;
        _character = character;
    }

    public bool TryHandleTalk(SuspectCharacter character)
    {
        if (_owner != null) _owner.RequestTalkFromCultist(character);
        return true;
    }
}
