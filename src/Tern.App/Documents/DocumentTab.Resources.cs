using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tern.Filesystem;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Documents;

public enum OutsideAttachmentChoice { Cancel, SaveWithoutCopying, RewriteAbsolute }

public sealed class OutsideAttachmentsException(IReadOnlyList<string> references)
    : IOException("A relative reference leaves the document folder: " + string.Join(", ", references))
{
    public IReadOnlyList<string> References { get; } = references;
}

public sealed partial class DocumentTab
{
    /// <summary>Resource base for an imported or recovered draft; never its saved-file identity.</summary>
    public string? ResourceDocumentPath { get; set; }
    public IReadOnlyDictionary<string, byte[]> ResourceFiles { get; set; } = new Dictionary<string, byte[]>();
    public string? LastResourceSaveWarning { get; private set; }

    internal Action? BeforeResourceCopyForTest { get; set; }

    private sealed record ResourceCopyResult(List<string> Created, string Text, IReadOnlyList<string> Outside);
    private sealed record ResourceCopyContext(string? SourceDocument, MarkdownProfile Profile, IReadOnlyDictionary<string, byte[]> Files);

    private ResourceCopyContext CaptureResourceCopyContext(MarkdownProfile profile)
    {
        var resources = ResourceFiles;
        var comparer = resources is Dictionary<string, byte[]> dictionary ? dictionary.Comparer : StringComparer.Ordinal;
        return new ResourceCopyContext(FilePath ?? ResourceDocumentPath, profile,
            resources.ToDictionary(pair => pair.Key, pair => pair.Value, comparer));
    }

    private Task<ResourceCopyResult> CopyResourcesAsync(string destination, string text, ResourceCopyContext context, CancellationToken token,
        OutsideAttachmentChoice outsideChoice = OutsideAttachmentChoice.Cancel, IReadOnlySet<string>? approvedOutside = null)
    {
        var beforeCopy = BeforeResourceCopyForTest;
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            beforeCopy?.Invoke();
            token.ThrowIfCancellationRequested();
            return CopyResourcesCoreAsync(destination, text, context, outsideChoice, approvedOutside, token);
        }, token);
    }

    private static async Task<ResourceCopyResult> CopyResourcesCoreAsync(string destination, string text, ResourceCopyContext context,
        OutsideAttachmentChoice outsideChoice, IReadOnlySet<string>? approvedOutside, CancellationToken token)
    {
        const long maxFileBytes = 64 * 1024 * 1024;
        const long maxBundleBytes = 256 * 1024 * 1024;
        const int maxFiles = 512;
        var created = new List<string>();
        var sourceDocument = context.SourceDocument;
        var sourceRoot = sourceDocument is null ? null : Path.GetDirectoryName(Path.GetFullPath(sourceDocument))!;
        var destinationRoot = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        // An ordinary save must never restore attachments over the user's edited files.
        if (sourceRoot is not null && WorkspacePaths.PathsEqual(sourceRoot, destinationRoot)) return new(created, text, []);

        var pending = new Queue<string>();
        var seen = new HashSet<string>(WorkspacePaths.Comparer);
        long totalBytes = 0;
        var outside = new HashSet<string>(WorkspacePaths.Comparer);

        string Collect(string markdown, string relativeDirectory)
        {
            var edits = new List<TextEdit>();
            foreach (var link in MarkdownAnalyzer.Analyze(markdown, context.Profile, token).Links)
            {
                var parsed = LinkTarget.Parse(link.Destination, link.Kind == LinkKind.WikiLink);
                if (parsed.Kind is not (LinkTargetKind.Relative or LinkTargetKind.WikiLink)) continue;
                // An already-invalid reference must not prevent saving the note itself.
                if (parsed.Path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                var relative = Path.GetRelativePath(destinationRoot, Path.GetFullPath(Path.Combine(destinationRoot, relativeDirectory, parsed.Path)));
                if (sourceRoot is not null && link.Kind == LinkKind.WikiLink
                    && !File.Exists(Path.Combine(sourceRoot, relative)) && Path.GetExtension(relative).Length == 0)
                    relative += ".md";
                var source = sourceRoot is null ? null : Path.GetFullPath(Path.Combine(sourceRoot, relative));
                // Never copy through ../ outside the chosen destination.
                if (!WorkspacePaths.IsSameOrUnder(destinationRoot, Path.Combine(destinationRoot, relative)))
                {
                    if (source is not null && (File.Exists(source) || Directory.Exists(source)))
                    {
                        outside.Add(relative.Replace('\\', '/'));
                        if (outsideChoice == OutsideAttachmentChoice.RewriteAbsolute)
                        {
                            var replacement = link.Kind == LinkKind.WikiLink
                                ? source.Replace('\\', '/') + (parsed.Fragment is { Length: > 0 } fragment ? "#" + fragment : "")
                                : LinkTarget.FormatPath(source, parsed.Fragment);
                            edits.Add(new TextEdit(link.Range.Start, link.Range.Length, replacement));
                        }
                    }
                    continue;
                }
                if ((source is not null && File.Exists(source)) || context.Files.ContainsKey(relative.Replace('\\', '/')))
                    pending.Enqueue(relative);
            }
            return edits.Count == 0 ? markdown : TextEdit.ApplyAll(markdown, edits.Distinct().ToArray());
        }

        try
        {
            foreach (var relative in context.Files.Keys)
            {
                if (!Regex.IsMatch(relative, @"^assets/[a-f0-9]{64}(?:\.[a-z0-9]{1,11})?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
                    throw new IOException("The downloaded resource path is unsafe.");
                pending.Enqueue(relative);
            }
            text = Collect(text, string.Empty);
            while (pending.TryDequeue(out var relative))
            {
                token.ThrowIfCancellationRequested();
                var target = Path.GetFullPath(Path.Combine(destinationRoot, relative));
                if (!seen.Add(target)) continue;
                if (seen.Count > maxFiles) throw new IOException("The attachment bundle exceeds 512 files. Keep this copy in the original folder.");
                if (WorkspacePaths.PathsEqual(target, destination))
                    throw new IOException("The document filename conflicts with a referenced attachment. Choose another filename.");
                if (!WorkspacePaths.IsSameOrUnder(destinationRoot, target)) throw new IOException("The attachment path leaves the destination folder.");
                for (FileSystemInfo? entry = new FileInfo(target); entry is not null; entry = entry is DirectoryInfo directory ? directory.Parent : ((FileInfo)entry).Directory)
                    if (entry.Exists && CloudFiles.IsUnsafeReparsePoint(entry)) throw new IOException("Attachments cannot be saved through a linked directory or file.");

                var source = sourceRoot is null ? null : Path.GetFullPath(Path.Combine(sourceRoot, relative));
                byte[] bytes;
                if (source is not null && File.Exists(source))
                {
                    if (!WorkspacePaths.IsPhysicallyContained(sourceRoot!, source)) throw new IOException("A linked attachment leaves the document folder.");
                    await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                    if (input.Length > maxFileBytes || totalBytes + input.Length > maxBundleBytes) throw new IOException("The attachment bundle exceeds its size limit (64 MiB per file, 256 MiB total).");
                    using var buffer = new MemoryStream();
                    var chunk = new byte[65536];
                    int count;
                    while ((count = await input.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
                    {
                        if (buffer.Length + count > maxFileBytes || totalBytes + buffer.Length + count > maxBundleBytes)
                            throw new IOException("The attachment bundle exceeds its size limit (64 MiB per file, 256 MiB total).");
                        buffer.Write(chunk, 0, count);
                    }
                    bytes = buffer.ToArray();
                }
                else if (!context.Files.TryGetValue(relative.Replace('\\', '/'), out bytes!))
                    throw new IOException("An attachment became unavailable: " + relative);

                if (source is not null && Path.GetExtension(source).ToLowerInvariant() is ".md" or ".markdown" or ".mdown")
                {
                    var decoded = TextFileCodec.Decode(bytes);
                    if (decoded.IsLossless)
                    {
                        var rewritten = Collect(decoded.Text, Path.GetDirectoryName(relative) ?? string.Empty);
                        if (rewritten != decoded.Text) bytes = TextFileCodec.Encode(rewritten, decoded.Format);
                    }
                }
                totalBytes += bytes.Length;
                if (bytes.LongLength > maxFileBytes || totalBytes > maxBundleBytes) throw new IOException("The attachment bundle exceeds its size limit (64 MiB per file, 256 MiB total).");
                if (File.Exists(target))
                {
                    await using var existing = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                    if (existing.Length != bytes.LongLength || !(await SHA256.HashDataAsync(existing, token).ConfigureAwait(false)).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                        throw new IOException("A different attachment already exists at " + target + ". Choose another destination folder.");
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                created.Add(target);
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
            }
            if (outside.Count > 0 && (outsideChoice == OutsideAttachmentChoice.Cancel
                || approvedOutside is not null && outside.Any(reference => !approvedOutside.Contains(reference))))
                throw new OutsideAttachmentsException(outside.Order(WorkspacePaths.Comparer).ToArray());
            return new(created, text, outside.Order(WorkspacePaths.Comparer).ToArray());
        }
        catch { RemoveCreatedResources(created); throw; }
    }

    private static string? ResourceSaveWarning(ResourceCopyResult resources, OutsideAttachmentChoice choice) =>
        resources.Outside.Count == 0 ? null
            : (choice == OutsideAttachmentChoice.SaveWithoutCopying
                ? "Saved without copying outside attachments; links may break: "
                : "Outside attachment links use absolute local paths and are not portable: ")
                + string.Join(", ", resources.Outside);

    private static void RemoveCreatedResources(List<string> paths)
    {
        foreach (var path in paths)
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Keep the original save failure. */ }
    }
}
