using Unity.Netcode;

namespace GoodCopBadCop.Enemies
{
    // World predators share weapon validation, outside the station mutant lifecycle.
    public abstract class WildernessMonster : NetworkBehaviour
    {
        public abstract void TakeDamage(float amount);
    }
}
