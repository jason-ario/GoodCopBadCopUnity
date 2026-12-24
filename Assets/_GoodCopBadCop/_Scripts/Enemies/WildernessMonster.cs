using Unity.Netcode;

namespace GoodCopBadCop.Enemies
{
    // World predators share weapon validation, outside the station mutant lifecycle.
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
    public abstract partial class WildernessMonster : NetworkBehaviour
    {
        // Server lethal hits only. Routine day changes despawn the entire population.
        public static event System.Action<WildernessMonster> Killed;
        protected void ReportKill() => Killed?.Invoke(this);

        public abstract void TakeDamage(float amount);
    }
}
