/// <summary>
/// An anomaly whose look is randomised per activation (e.g. the subdermal worm's path).
/// The server picks the seed through <see cref="AnomalyController"/> and relays it in the anomaly
/// snapshot, so every client reproduces the same randomness. Activating without a seed
/// (<see cref="Anomaly.ActivateAnomaly"/>, e.g. the Anomaly Lab) should pick a fresh local one.
/// </summary>
public interface ISeededAnomaly
{
    /// <summary>Server side: a new random seed for the next activation.</summary>
    int PickSeed();

    /// <summary>Activates with a seed chosen by the server (identical on every peer).</summary>
    void ActivateWithSeed(int seed);
}
