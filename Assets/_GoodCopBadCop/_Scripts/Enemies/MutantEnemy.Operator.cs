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

    // Imported attacks were authored for a different skeleton. Match the
    // attendant's shoulder height and sweep a low arc across the player's chest.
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
        data.moveSpeed = 3.25f;
        data.knockbackDistance = .12f;
        data.detectionRadius = 60;
        data.loseInterestDelay = 90;
        data.aggroChance = 0;
        _signature = new FullMutantAttack(OperatorKit.Move(0));
        InitialiseServer();
        SetBossHealthBar(Loc.T("The Radio Operator"));
        PauseOperator(1.8f, true);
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
        data.attackCooldown = 2.35f;
        data.moveSpeed = 4.65f;
        data.damagePerHit = 18;
        PauseOperator(2.45f, true);
        _enragedOperator = true;
        _operatorMove = 0;
        _signature = new FullMutantAttack(FullMutantStyle.WhipSpin);
    }

    internal void PauseOperator(float seconds, bool roar)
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
        OperatorReactionClientRpc(roar);
    }

    [Unity.Netcode.ClientRpc]
    private void OperatorReactionClientRpc(bool roar)
    {
        if (animator && animator.isActiveAndEnabled)
            animator.CrossFadeInFixedTime(roar ? "Mutant Roar" : "Mutant Hit", .12f, 0, 0);
    }

    internal void TryShakeOff(ulong playerId)
    {
        if (_operatorOriginal && _attackCue.Value.CaughtPlayerPlusOne == playerId + 1 &&
            _signature.Holding(DispatchAge)) PauseOperator(1.2f, false);
    }

    private void OperatorStrikeEnded()
    {
        if (!_operatorOriginal || IsDead) return;
        ++_operatorMove;
        var next = _enragedOperator
            ? (_operatorMove % 2 == 0 ? FullMutantStyle.WhipSpin :
                _operatorMove % 4 == 1 ? FullMutantStyle.ClingBite : FullMutantStyle.ShoulderCheck)
            : OperatorKit.Move(_operatorMove);
        _signature = new FullMutantAttack(next);
        _agent.speed = data.moveSpeed;
    }
}
