namespace Raffinert.FuzzySharp.SimilarityRatio.Scorer.StrategySensitive;

public abstract class CachedSimpleRatioScorerBase : ICachedRatioScorer
{
    protected abstract CachedScorer Scorer { get; }
    public abstract void Dispose();

    public double Score(string input2)
    {
        return Scorer(input2);
    }

    /// <inheritdoc/>
    public virtual double Score(string input2, double scoreCutoff) =>
        ScoreCutoff.Filter(Score(input2), scoreCutoff);

}
