namespace KerkenezMental.Evaluation;

public interface IEvaluationInferenceClient
{
    string ModelId { get; }
    int MaxEntryChars { get; }
    Task<string> EvaluateAsync(string entryText, CancellationToken cancellationToken = default);
}
