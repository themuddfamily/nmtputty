using System.Text.Json;

namespace NmTputty.Core.Services;

internal static class BoundedJsonSerialization
{
    public static byte[] SerializeToUtf8Bytes<T>(
        T value,
        JsonSerializerOptions options,
        long maximumBytes,
        Func<InvalidDataException> tooLarge)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        ArgumentNullException.ThrowIfNull(tooLarge);

        using var memory = new MemoryStream();
        using (var bounded = new BoundedOutputStream(
            memory,
            maximumBytes,
            tooLarge))
        {
            JsonSerializer.Serialize(
                bounded,
                value,
                options);
            bounded.Flush();
        }

        return memory.ToArray();
    }

    private sealed class BoundedOutputStream(
        Stream inner,
        long maximumBytes,
        Func<InvalidDataException> tooLarge) : Stream
    {
        private long _bytesWritten;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _bytesWritten;

        public override long Position
        {
            get => _bytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override void Write(
            byte[] buffer,
            int offset,
            int count)
        {
            Reserve(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Reserve(buffer.Length);
            inner.Write(buffer);
        }

        public override int Read(
            byte[] buffer,
            int offset,
            int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(
            long offset,
            SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        private void Reserve(int count)
        {
            if (count < 0 ||
                _bytesWritten > maximumBytes - count)
            {
                throw tooLarge();
            }

            _bytesWritten += count;
        }
    }
}
