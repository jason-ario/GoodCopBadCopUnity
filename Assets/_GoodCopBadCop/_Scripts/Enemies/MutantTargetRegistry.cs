using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A non-player, non-soldier character that mutants may chase and melee (e.g. Day 5's escorted
/// Lamp Day villagers). Server-side only: <see cref="MutantEnemy"/> picks the nearest living
/// registered target alongside players and guard soldiers, and <see cref="MutantAttackHitbox"/>
/// routes melee hits to <see cref="TakeMutantHit"/>. Implementations live on the root
/// GameObject of the character (the hitbox resolves them from the collider's root).
/// </summary>
public interface IMutantTarget
{
    /// <summary>Transform mutants path toward and measure distance to.</summary>
    Transform MutantTargetTransform { get; }

    /// <summary>False once dead; dead targets are skipped.</summary>
    bool IsMutantTargetAlive { get; }

    /// <summary>Server-only. Applies one mutant melee hit.</summary>
    void TakeMutantHit(float damage, Vector3 hitPoint);
}

/// <summary>
/// Server-side registry of extra <see cref="IMutantTarget"/>s. Register on the server while the
/// target should draw aggro, unregister when it dies or despawns.
/// </summary>
public static class MutantTargetRegistry
{
    private static readonly List<IMutantTarget> _targets = new List<IMutantTarget>();

    public static IReadOnlyList<IMutantTarget> Targets => _targets;

    public static void Register(IMutantTarget target)
    {
        if (target != null && !_targets.Contains(target))
            _targets.Add(target);
    }

    public static void Unregister(IMutantTarget target)
    {
        if (target != null)
            _targets.Remove(target);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => _targets.Clear();
}
