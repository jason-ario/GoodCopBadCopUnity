using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using System.Reflection;
#endif

/// <summary>
/// Coroutine and delta-time entry point for anomaly visuals. In Play Mode (and in builds) this is a straight
/// pass-through to <see cref="MonoBehaviour.StartCoroutine(IEnumerator)"/> and <see cref="Time.deltaTime"/>.
/// In the editor, the Anomaly Lab window registers its preview scene here and drives these routines with its own
/// clock, because Unity does not tick coroutines or <see cref="Time"/> outside Play Mode.
/// Use it for any time-based anomaly logic so the anomaly can be previewed without entering Play Mode.
/// </summary>
public static class AnomalyRoutines
{
    /// <summary>Frame delta for anomaly logic. Uses the Anomaly Lab clock while an editor preview is ticking.</summary>
    public static float DeltaTime
    {
        get
        {
#if UNITY_EDITOR
            if (s_editorTicking)
                return s_editorDeltaTime;
#endif
            return Time.deltaTime;
        }
    }

    /// <summary>Starts <paramref name="routine"/> on <paramref name="owner"/>; simulated when the owner lives in the editor preview scene.</summary>
    public static Coroutine Start(MonoBehaviour owner, IEnumerator routine)
    {
        if (owner == null || routine == null)
            return null;

#if UNITY_EDITOR
        if (IsEditorSimulated(owner))
        {
            // A dormant real coroutine gives callers a valid, unique handle; the actual routine is stepped by EditorTick.
            Coroutine handle = owner.StartCoroutine(Dormant());
            s_routines.Add(new SimRoutine(owner, handle, routine));
            return handle;
        }
#endif
        return owner.StartCoroutine(routine);
    }

    /// <summary>Stops a routine started with <see cref="Start"/>.</summary>
    public static void Stop(MonoBehaviour owner, Coroutine handle)
    {
        if (owner == null || handle == null)
            return;

#if UNITY_EDITOR
        for (int i = s_routines.Count - 1; i >= 0; i--)
        {
            if (s_routines[i].Handle == handle)
                s_routines.RemoveAt(i);
        }
#endif
        owner.StopCoroutine(handle);
    }

#if UNITY_EDITOR
    private sealed class SimRoutine
    {
        public readonly MonoBehaviour Owner;
        public readonly Coroutine Handle;
        public readonly Stack<IEnumerator> Stack = new();
        public float WaitSeconds;
        public CustomYieldInstruction WaitInstruction;
        public Coroutine WaitHandle;

        public SimRoutine(MonoBehaviour owner, Coroutine handle, IEnumerator routine)
        {
            Owner = owner;
            Handle = handle;
            Stack.Push(routine);
        }
    }

    private static readonly List<SimRoutine> s_routines = new();
    private static readonly FieldInfo s_waitForSecondsField =
        typeof(WaitForSeconds).GetField("m_Seconds", BindingFlags.Instance | BindingFlags.NonPublic);

    private static Scene s_editorScene;
    private static bool s_editorSceneSet;
    private static bool s_editorTicking;
    private static float s_editorDeltaTime;

    /// <summary>Editor only: routes routines whose owner is in <paramref name="scene"/> through the editor clock.</summary>
    public static void EditorBeginSimulation(Scene scene)
    {
        EditorEndSimulation();
        s_editorScene = scene;
        s_editorSceneSet = scene.IsValid();
    }

    /// <summary>Editor only: drops every simulated routine and stops routing.</summary>
    public static void EditorEndSimulation()
    {
        s_routines.Clear();
        s_editorSceneSet = false;
        s_editorTicking = false;
    }

    /// <summary>Editor only: number of routines currently simulated.</summary>
    public static int EditorRoutineCount => s_routines.Count;

    /// <summary>Editor only: wraps a block of preview logic so <see cref="DeltaTime"/> reports <paramref name="deltaTime"/>.</summary>
    public static void EditorSetTicking(bool ticking, float deltaTime)
    {
        s_editorTicking = ticking;
        s_editorDeltaTime = deltaTime;
    }

    /// <summary>Editor only: advances every simulated routine by <paramref name="deltaTime"/> seconds.</summary>
    public static void EditorTick(float deltaTime)
    {
        if (!s_editorSceneSet)
            return;

        bool wasTicking = s_editorTicking;
        float previousDelta = s_editorDeltaTime;
        s_editorTicking = true;
        s_editorDeltaTime = deltaTime;

        try
        {
            foreach (SimRoutine routine in s_routines.ToArray())
            {
                if (!s_routines.Contains(routine))
                    continue;

                if (routine.Owner == null || !routine.Owner.isActiveAndEnabled)
                {
                    s_routines.Remove(routine);
                    continue;
                }

                if (!StepRoutine(routine, deltaTime))
                    s_routines.Remove(routine);
            }
        }
        finally
        {
            s_editorTicking = wasTicking;
            s_editorDeltaTime = previousDelta;
        }
    }

    private static bool IsEditorSimulated(MonoBehaviour owner)
    {
        return s_editorSceneSet && !Application.isPlaying && owner.gameObject.scene == s_editorScene;
    }

    private static IEnumerator Dormant()
    {
        while (true)
            yield return null;
    }

    /// <summary>Returns false when the routine has finished.</summary>
    private static bool StepRoutine(SimRoutine routine, float deltaTime)
    {
        if (routine.WaitSeconds > 0f)
        {
            routine.WaitSeconds -= deltaTime;
            if (routine.WaitSeconds > 0f)
                return true;
        }

        if (routine.WaitInstruction != null)
        {
            if (routine.WaitInstruction.keepWaiting)
                return true;
            routine.WaitInstruction = null;
        }

        if (routine.WaitHandle != null)
        {
            if (s_routines.Exists(r => r.Handle == routine.WaitHandle))
                return true;
            routine.WaitHandle = null;
        }

        // Advance until the routine yields something that waits (guard against tight loops).
        for (int guard = 0; guard < 64; guard++)
        {
            if (routine.Stack.Count == 0)
                return false;

            IEnumerator top = routine.Stack.Peek();
            bool moved;
            try
            {
                moved = top.MoveNext();
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning($"[AnomalyRoutines] Preview routine on '{routine.Owner.name}' threw: {exception.Message}", routine.Owner);
                return false;
            }

            if (!moved)
            {
                routine.Stack.Pop();
                continue;
            }

            switch (top.Current)
            {
                case null:
                case WaitForEndOfFrame:
                case WaitForFixedUpdate:
                    return true;
                case WaitForSeconds wait:
                    routine.WaitSeconds = s_waitForSecondsField != null ? (float)s_waitForSecondsField.GetValue(wait) : 0f;
                    return true;
                case WaitForSecondsRealtime realtime:
                    routine.WaitSeconds = realtime.waitTime;
                    return true;
                case CustomYieldInstruction custom:
                    if (!custom.keepWaiting)
                        continue;
                    routine.WaitInstruction = custom;
                    return true;
                case IEnumerator nested:
                    routine.Stack.Push(nested);
                    continue;
                case Coroutine other:
                    routine.WaitHandle = other;
                    return true;
                default:
                    return true;
            }
        }

        return true;
    }
#endif
}
