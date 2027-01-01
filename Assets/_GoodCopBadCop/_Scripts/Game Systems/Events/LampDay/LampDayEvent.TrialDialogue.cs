using UnityEngine;

public partial class LampDayEvent
{
    private const string LeaderShot = "Lamp Day - Irakli";
    private const string KneelShot = "Lamp Day - Witness";
    private const string FaceShot = "Lamp Day - Face";

    private ScriptedDialogue TrialLines(string key, params string[] lines)
    {
        if (_bonfireChats.TryGetValue(key, out var existing)) return existing;
        ScriptedDialogue built = null;
        BuildRuntimeDialogue(ref built, lines, "Lamp Day / " + key);
        foreach (var node in built.nodes) node.cameraTrigger = LeaderShot;
        _bonfireChats.Add(key, built);
        return built;
    }

    private ScriptedDialogue Opening()
    {
        var scene = TrialLines("The bell",
            Loc.N("Inspector. Hear that?"),
            Loc.N("No bell. The one who rang it at your gate is here, and for once I have asked for silence."),
            Loc.N("Sandro leaves a lamp burning for me. If I came home changed, would he still open the door?"),
            Loc.N("The First Root heard me ask. Tonight our Mother has brought me someone who can answer."));
        scene.nodes[1].cameraTrigger = KneelShot;
        return scene;
    }

    private ScriptedDialogue Unmasking()
    {
        var scene = TrialLines("The offering",
            Loc.N("Kneel, little bell. Let the inspector see what has flowered under there."),
            Loc.N("Use your instruments. Take all the time you need."),
            Loc.N("The tree that sheltered us after the blast is a goddess to me. This is how she answers a prayer."),
            Loc.N("Let this one walk, put them in irons, or take their life. I want to know whose law you keep when the gate is gone."));
        scene.nodes[0].cameraTrigger = KneelShot;
        scene.nodes[0].unskippable = true;
        scene.nodes[1].cameraTrigger = FaceShot;
        return scene;
    }

    private ScriptedDialogue Appeal()
    {
        var scene = TrialLines("A voice", Loc.N("I rang until you came this morning. I knew you could hear me. Can I go home?"));
        var node = scene.nodes[0];
        node.cameraTrigger = FaceShot;
        node.type = ScriptedDialogueNodeType.Choice;
        node.choices = new[]
        {
            new ScriptedDialogueChoice { playerChoiceText = Loc.N("Pass. Go home."), npcResponse = Loc.N("I'll go quietly.") },
            new ScriptedDialogueChoice { playerChoiceText = Loc.N("Kill the bell ringer."), npcResponse = Loc.N("Please. Turn my lamp away.") }
        };
        return scene;
    }

    private ScriptedDialogue Response() => Decision switch
    {
        Verdict.Mercy => TrialLines("Mercy",
            Loc.N("You saw every sign. And you opened the door."),
            Loc.N("I thought I was testing your faith in her. Perhaps I was testing my faith in Sandro. I'll go home tonight.")),
        Verdict.Custody => TrialLines("Custody",
            Loc.N("You have a key now. That makes you responsible for the life on the other side of the lock."),
            Loc.N("The First Root grows under your ward, too. When the bell rings there, go and answer it.")),
        _ => TrialLines("Death",
            Loc.N("I promised that child you would listen. I was right about that much."),
            Loc.N("Tell Sandro to put out my lamp. The Mother can have what is left of me."))
    };

    private ScriptedDialogue WitnessChat(LampDayVillager v)
    {
        int i = Mathf.Max(0, _villagers.IndexOf(v));
        if (i % 3 == 2 && !Shaken) return OrdinaryChat(v);
        var text = Decision switch
        {
            Verdict.Death => i % 2 == 0 ? Loc.N("Please stay over there. I can hear you fine from here.") :
                Loc.N("I can still see those hands coming up to take the mask off."),
            Verdict.Custody => i % 2 == 0 ? Loc.N("Can they see the lamps from the ward?") :
                Loc.N("Give me a name. I'll bring some bread to intake tomorrow."),
            _ => i % 2 == 0 ? Loc.N("I was holding my breath. I didn't notice until you let them go.") :
                Loc.N("Will you remember that face when you're back behind the glass?")
        };
        string key = $"Witness {Decision} {i % 2}";
        if (_bonfireChats.TryGetValue(key, out var cached)) return cached;
        ScriptedDialogue line = null;
        BuildRuntimeDialogue(ref line, new[] { text }, key);
        _bonfireChats[key] = line;
        return line;
    }
}
