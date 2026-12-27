using System.Security.Cryptography;

namespace KerkenezMental.Crypto;

/// <summary>
/// Owned byte buffer whose contents are wiped with <see cref="CryptographicOperations.ZeroMemory"/>
/// when disposed. Avoids holding secrets inside immutable managed strings longer than necessary.
/// </summary>
public sealed class SecretBytes : IDisposable
{
    private byte[]? _buffer;

    public SecretBytes(byte[] buffer)
    {
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
    }

    public static SecretBytes CopyFrom(ReadOnlySpan<byte> source)
    {
        byte[] copy = GC.AllocateUninitializedArray<byte>(source.Length);
        source.CopyTo(copy);
        return new SecretBytes(copy);
    }

    public int Length
    {
        get
        {
            ThrowIfDisposed();
            return _buffer!.Length;
        }
    }

    public ReadOnlySpan<byte> Span
    {
        get
        {
            ThrowIfDisposed();
            return _buffer!;
        }
    }

    public Span<byte> MutableSpan
    {
        get
        {
            ThrowIfDisposed();
            return _buffer!;
        }
    }

    public SecretBytes Clone()
    {
        ThrowIfDisposed();
        return CopyFrom(_buffer!);
    }

    public void Dispose()
    {
        byte[]? buf = Interlocked.Exchange(ref _buffer, null);
        if (buf is not null)
        {
            CryptographicOperations.ZeroMemory(buf);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
    }
}
