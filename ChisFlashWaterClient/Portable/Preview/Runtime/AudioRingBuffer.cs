namespace ChisFlash.Preview.Runtime;

/// <summary>
/// 无阻塞单写单读交错 PCM16 环形缓冲，满时丢弃最旧样本避免反压卡死模拟核心。
/// </summary>
public sealed class AudioRingBuffer
{
    private readonly short[] _buffer;
    private readonly int _capacity;
    private readonly object _lock = new();
    private int _readPos;
    private int _writePos;
    private int _count;

    public AudioRingBuffer(int sampleCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleCapacity, 2);
        // 保持偶数容量以对齐立体声帧。
        _capacity = sampleCapacity & ~1;
        _buffer = new short[_capacity];
    }

    public int Capacity => _capacity;

    public int AvailableSamples
    {
        get
        {
            lock (_lock) return _count;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _readPos = 0;
            _writePos = 0;
            _count = 0;
        }
    }

    public int Write(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty) return 0;
        int inputLength = samples.Length;

        lock (_lock)
        {
            if (inputLength >= _capacity)
            {
                samples = samples.Slice(inputLength - _capacity, _capacity);
                _readPos = 0;
                _writePos = 0;
                _count = 0;
            }
            else if (_count + inputLength > _capacity)
            {
                int overflow = _count + inputLength - _capacity;
                if ((overflow & 1) != 0) overflow++;
                overflow = Math.Min(overflow, _count);
                _readPos = (_readPos + overflow) % _capacity;
                _count -= overflow;
            }

            int first = Math.Min(samples.Length, _capacity - _writePos);
            samples[..first].CopyTo(_buffer.AsSpan(_writePos, first));
            int remaining = samples.Length - first;
            if (remaining > 0)
                samples.Slice(first, remaining).CopyTo(_buffer.AsSpan(0, remaining));

            _writePos = (_writePos + samples.Length) % _capacity;
            _count += samples.Length;
        }

        return inputLength;
    }

    public int Read(Span<short> destination)
    {
        if (destination.IsEmpty) return 0;
        lock (_lock)
        {
            int toRead = Math.Min(destination.Length, _count);
            if (toRead == 0) return 0;

            int first = Math.Min(toRead, _capacity - _readPos);
            _buffer.AsSpan(_readPos, first).CopyTo(destination[..first]);
            int remaining = toRead - first;
            if (remaining > 0)
                _buffer.AsSpan(0, remaining).CopyTo(destination.Slice(first, remaining));

            _readPos = (_readPos + toRead) % _capacity;
            _count -= toRead;
            return toRead;
        }
    }
}
