using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tern.Rendering.Preview;

/// <summary>A collision-resistant identity for a block's content and source positions relative to that block.</summary>
public readonly record struct PreviewFingerprint(ulong A, ulong B, ulong C, ulong D);

internal sealed class PreviewFingerprintBuilder(SourceLocation origin, CancellationToken cancellationToken) : IDisposable
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public static PreviewFingerprint Compute(BlockNode block, CancellationToken cancellationToken)
    {
        using var builder = new PreviewFingerprintBuilder(block.Source, cancellationToken);
        builder.Add(block);
        cancellationToken.ThrowIfCancellationRequested();
        var digest = builder._hash.GetHashAndReset();
        return new PreviewFingerprint(
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(8, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(16, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(24, 8)));
    }

    private void Add(object? value)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (value)
        {
            case null:
                Tag(0);
                return;
            case string text:
                Tag(1);
                String(text);
                return;
            case byte[] bytes:
                Tag(2);
                Number(bytes.Length);
                Bytes(bytes);
                return;
            case SourceLocation source:
                Tag(3);
                Number(source.StartLine - origin.StartLine);
                Number(source.EndLine - origin.StartLine);
                Number(source.StartOffset - origin.StartOffset);
                Number(source.EndOffset - origin.StartOffset);
                return;
            case bool flag:
                Tag(flag ? (byte)4 : (byte)5);
                return;
            case int number:
                Tag(6);
                Number(number);
                return;
            case Enum enumeration:
                Tag(7);
                String(enumeration.GetType().FullName ?? enumeration.GetType().Name);
                String(Convert.ToString(enumeration, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                return;
            case Uri uri:
                Tag(8);
                String(uri.OriginalString);
                return;
            case IEnumerable sequence:
                Tag(9);
                foreach (var item in sequence) Add(item);
                Tag(10);
                return;
        }

        var type = value.GetType();
        if (type.IsPrimitive)
        {
            Tag(11);
            String(type.FullName ?? type.Name);
            String(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            return;
        }

        Tag(12);
        String(type.FullName ?? type.Name);
        var properties = Properties.GetOrAdd(type, static current =>
            [.. current.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 && property.CanRead && property.Name != "EqualityContract")
                .OrderBy(property => property.Name, StringComparer.Ordinal)]);
        Number(properties.Length);
        foreach (var property in properties)
        {
            String(property.Name);
            Add(property.GetValue(value));
        }
    }

    private void String(string text)
    {
        Number(text.Length);
        Bytes(MemoryMarshal.AsBytes(text.AsSpan()));
    }

    private void Number(int number)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, number);
        _hash.AppendData(bytes);
    }

    private void Tag(byte value)
    {
        Span<byte> bytes = stackalloc byte[1];
        bytes[0] = value;
        _hash.AppendData(bytes);
    }

    private void Bytes(ReadOnlySpan<byte> bytes)
    {
        const int chunk = 64 * 1024;
        while (!bytes.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(chunk, bytes.Length);
            _hash.AppendData(bytes[..length]);
            bytes = bytes[length..];
        }
    }

    public void Dispose() => _hash.Dispose();
}
