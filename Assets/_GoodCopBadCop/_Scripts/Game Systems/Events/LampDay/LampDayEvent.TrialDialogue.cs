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
            Loc.N("Inspector. Do you remember the bell this morning?"),
            Loc.N("The one who rang it has been waiting all day to meet you."),
            Loc.N("At your gate, I watched you study every face for signs of the change."),
            Loc.N("Tell me something. When you find it, how do you know what to do?"));
        scene.nodes[1].cameraTrigger = KneelShot;
        return scene;
    }

    private ScriptedDialogue Unmasking()
    {
        var scene = TrialLines("The offering",
            Loc.N("Kneel, little bell. Show the inspector what you asked our Mother for."),
            Loc.N("Go on. Take a reading."),
            Loc.N("You call it a mutation. We pray to the tree that gave us this gift."),
            Loc.N("Here there's no gate. Let the bell ringer pass, take them into quarantine, or kill them. I want to see what you choose."));
        scene.nodes[0].cameraTrigger = KneelShot;
        scene.nodes[0].unskippable = true;
        scene.nodes[1].cameraTrigger = FaceShot;
        return scene;
    }

    private ScriptedDialogue ProfessionOfFaith()
    {
        var scene = TrialLines("A voice", Loc.N("I asked the First Root to change me. Whatever you decide, I serve her."));
        var node = scene.nodes[0];
        node.cameraTrigger = FaceShot;
        node.type = ScriptedDialogueNodeType.Choice;
        node.choices = new[]
        {
            new ScriptedDialogueChoice { playerChoiceText = Loc.N("Pass the bell ringer."), npcResponse = Loc.N("Then I'll ring for her again.") },
            new ScriptedDialogueChoice { playerChoiceText = Loc.N("Kill the bell ringer."), npcResponse = Loc.N("May she take root where I fall.") }
        };
        return scene;
    }

    private ScriptedDialogue AcceptCustody()
    {
        var scene = TrialLines("In irons", Loc.N("I'll go with you. Our Mother has roots beneath the ward, too."));
        scene.nodes[0].cameraTrigger = FaceShot;
        return scene;
    }

    private ScriptedDialogue Response() => Decision switch
    {
        Verdict.Mercy => TrialLines("Mercy",
            Loc.N("You let our bell ringer walk. Even with all these people here."),
            Loc.N("Did you trust the one who knelt before you? Or are you beginning to trust our Mother?")),
        Verdict.Custody => TrialLines("Custody",
            Loc.N("Quarantine. How curious. You've put a lock on a door you could have closed forever."),
            Loc.N("When you go back to that cell, Inspector, what will you be hoping to find?")),
        _ => TrialLines("Death",
            Loc.N("You knew the bell ringer would kneel there and let you do it."),
            Loc.N("I wonder who you thought you were saving. The people behind you? Or the one on their knees?"))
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
