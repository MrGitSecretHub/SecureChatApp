namespace SecureChat.App.Services;

/// <summary>
/// Обёртка над ImageSource.FromStream для Android: MAUI/Java BitmapFactory
/// иногда продолжает читать InputStream после того, как MAUI уже вызвал
/// Dispose у MemoryStream, что даёт ObjectDisposedException в логах.
/// На Android поток-обёртка игнорирует Dispose и остаётся читаемым до GC.
/// </summary>
public static class SafeImageSource
{
    public static ImageSource FromBytes(byte[] bytes) =>
        FromStream(() => new MemoryStream(bytes, writable: false));

    public static ImageSource FromStream(Func<Stream> factory)
    {
#if ANDROID
        return ImageSource.FromStream(() => new NonDisposingStream(factory()));
#else
        return ImageSource.FromStream(factory);
#endif
    }

#if ANDROID
    private sealed class NonDisposingStream : Stream
    {
        private readonly Stream _inner;

        public NonDisposingStream(Stream inner) => _inner = inner;

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) =>
            _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => _inner.Read(buffer);
        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) =>
            _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) =>
            _inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
        public override Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            // Намеренно не освобождаем inner: Java-декодер может ещё читать поток.
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#endif
}
