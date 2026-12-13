using Tern.Markdown;

namespace Tern.App.Documents;

/// <summary>
/// A complete analysis being prepared for one immutable editor revision. It does not retain
/// the document text; consumers must capture their own text on the same owning context.
/// </summary>
public sealed class DocumentAnalysisSnapshot
{
    private readonly Task<MarkdownAnalysis?> _work;

    internal DocumentAnalysisSnapshot(Guid sessionId, long textRevision, int length, MarkdownProfile profile,
        Task<MarkdownAnalysis?> work)
    {
        SessionId = sessionId;
        TextRevision = textRevision;
        Length = length;
        Profile = profile;
        _work = work;
    }

    public Guid SessionId { get; }
    public long TextRevision { get; }
    public int Length { get; }
    public MarkdownProfile Profile { get; }

    internal bool Matches(Guid sessionId, long textRevision, int length, MarkdownProfile profile) =>
        SessionId == sessionId && TextRevision == textRevision && Length == length && Profile == profile;

    public async Task<MarkdownAnalysis?> GetAsync(MarkdownProfile profile, int length, CancellationToken cancellationToken)
    {
        if (Profile != profile || Length != length) return null;
        return Valid(await _work.WaitAsync(cancellationToken).ConfigureAwait(false), profile, length);
    }

    public MarkdownAnalysis? TryGetCompleted(MarkdownProfile profile, int length) =>
        _work.IsCompletedSuccessfully && Profile == profile && Length == length
            ? Valid(_work.Result, profile, length) : null;

    private static MarkdownAnalysis? Valid(MarkdownAnalysis? analysis, MarkdownProfile profile, int length) =>
        analysis is not null && analysis.Profile == profile && analysis.CharacterCount == length ? analysis : null;
}
