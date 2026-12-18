namespace FlyBrain.Visualization.Viewer;

/// <summary>
/// One compartment (MBON cell type) of the LEARNING overlay: its label (PAM / PPL1 / mixed), the mean and minimum
/// w/w0 of its KC->MBON pairs, how many pairs are below w0, its MBONs' mean response in the shown trial
/// (mV-equivalent) and its MBON roots.
/// </summary>
public sealed record LearningOverlayCompartment(
    string Compartment,
    string Label,
    double MeanRatio,
    double MinRatio,
    int PairsBelowW0,
    double Response,
    IReadOnlyList<long> MbonRootIds);

/// <summary>
/// The LEARNING overlay of BRAIN VIEW for mushroom_body runs (task 0011 L4): per-compartment weight bars, the
/// approach/avoid group responses and V of the shown trial, and a tint of each MBON by its compartment's weight
/// change. <see cref="Plastic"/> is false for a frozen session (all weights at w0).
/// </summary>
public sealed record LearningOverlay(
    string Title,
    bool Plastic,
    double Approach,
    double Avoid,
    double Valence,
    IReadOnlyList<LearningOverlayCompartment> Compartments)
{
    /// <summary>Label codes of the viewer protocol.</summary>
    public static byte LabelCode(string label) => label switch
    {
        "PAM" => 0,
        "PPL1" => 1,
        _ => 2,
    };

    /// <summary>
    /// Tint strength 0..1 of a compartment: its mean depression (1 - mean w/w0) relative to the most depressed
    /// compartment of the overlay, so the strongest change is fully tinted; 0 everywhere while no weight changed.
    /// </summary>
    public double TintStrength(LearningOverlayCompartment compartment)
    {
        ArgumentNullException.ThrowIfNull(compartment);
        var largest = Compartments.Count == 0 ? 0 : Compartments.Max(c => 1.0 - c.MeanRatio);
        return largest > 0 ? Math.Clamp((1.0 - compartment.MeanRatio) / largest, 0, 1) : 0;
    }
}
