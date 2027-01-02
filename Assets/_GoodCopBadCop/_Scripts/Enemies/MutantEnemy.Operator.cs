using GoodCopBadCop.Broadcast;
using GoodCopBadCop.Enemies;
using UnityEngine;

public partial class MutantEnemy
{
    private MutantEnemyData _operatorOriginal;
    private float _resumeOperator;
    private int _operatorMove;
    private bool _enragedOperator;
    internal FullMutantAttack OperatorStrike => new FullMutantAttack(_attackCue.Value.Style);
    internal float OperatorLashHit => _attackCue.Value.LashHitAt;

    internal void RecoilLash(float sample)
    {
        if (!IsServer || !_operatorOriginal || !_signature.Lashes || !InSignatureAttack) return;
        var cue = _attackCue.Value;
        cue.LashHitAt = sample;
        _attackCue.Value = cue;
    }

    internal bool CanSmash(Vector3 point) =>
        !IsLineBlockedByGeometry(transform.position + Vector3.up, point);

    // The radio operator's contact path is specified in metres, independent
    // of the humanoid model's import scale.
    internal Vector3 SweepWorld(Transform rig, FullMutantAttack attack, float elapsed)
    {
        if (!_operatorOriginal) return rig.TransformPoint(attack.SweepPosition(elapsed));
        return OperatorKit.Contact(transform, attack, elapsed);
    }

    internal bool OperatorCanScream => _operatorOriginal && !_isHeld && !InSignatureAttack &&
        _currentTarget && (_currentTarget.position - transform.position).sqrMagnitude < 144f;

    internal void ReleaseOperator(int players)
    {
        if (!IsServer || !_passiveOperator.Value || IsDead) return;
        _passiveOperator.Value = false;
        _operatorOriginal = data;
        data = Instantiate(data);
        data.maxHealth = OperatorKit.Health(players);
        data.liftSlash = false;
        data.attackCooldown = 3.4f;
        data.damagePerHit = 14;
        data.moveSpeed = OperatorKit.WalkSpeed;
        data.angularSpeed = Mathf.Min(170f, data.angularSpeed);
        _operatorMove = 0;
        _enragedOperator = false;
        data.knockbackDistance = .12f;
        data.detectionRadius = 60;
        data.loseInterestDelay = 90;
        data.aggroChance = 0;
        _signature = new FullMutantAttack(OperatorKit.Move(0));
        InitialiseServer();
        SetBossHealthBar(Loc.T("The Radio Operator"));
        PauseOperator(1.9f, true, breakout: true);
    }

    private void RestoreOperatorData()
    {
        if (!_operatorOriginal) return;
        Destroy(data);
        data = _operatorOriginal;
        _operatorOriginal = null;
    }

    internal void EnrageOperator()
    {
        data.attackCooldown = 2.85f;
        data.damagePerHit = 18;
        PauseOperator(2.45f, true);
        _enragedOperator = true;
        _operatorMove = 0;
        _signature = new FullMutantAttack(OperatorKit.Move(0, true));
    }

    internal void PauseOperator(float seconds, bool roar, bool breakout = false)
    {
        if (!_operatorOriginal || IsDead) return;
        SetHeld(true);
        _resumeOperator = Mathf.Max(_resumeOperator, Time.time + seconds);
        _attackCooldownTimer = _resumeOperator + .45f;
        if (_agent.isOnNavMesh)
        {
            _agent.ResetPath();
            _agent.velocity = Vector3.zero;
        }
        OperatorReactionClientRpc(roar, breakout);
    }

    [Unity.Netcode.ClientRpc]
    private void OperatorReactionClientRpc(bool roar, bool breakout)
    {
        if (!animator || !animator.isActiveAndEnabled) return;
        if (breakout)
        {
            OperatorKit.BindAttack(animator, FullMutantStyle.ShoulderCheck);
            animator.Play(secondAttackStateName, 0, 0);
        }
        else animator.CrossFadeInFixedTime(roar ? "Mutant Roar" : "Mutant Hit", .12f, 0, 0);
    }

    internal void TryShakeOff(ulong playerId)
    {
        if (_operatorOriginal && _attackCue.Value.CaughtPlayerPlusOne == playerId + 1 &&
            _signature.Holding(DispatchAge)) PauseOperator(1.2f, false);
    }

    private void OperatorStrikeEnded()
    {
        if (!_operatorOriginal || IsDead) return;
        _signature = new FullMutantAttack(OperatorKit.Move(++_operatorMove, _enragedOperator));
        _agent.speed = data.moveSpeed;
    }
}
