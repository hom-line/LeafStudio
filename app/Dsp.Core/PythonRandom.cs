using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace DuplexScanPDF.Dsp;

/// <summary>Python 3.12 random.Random seed version 2 and MT19937 draws.</summary>
public sealed class PythonRandom
{
    private const int StateSize = 624;
    private const int Shift = 397;
    private readonly uint[] _state = new uint[StateSize];
    private int _index;
    private double? _gaussNext;

    public PythonRandom(BigInteger seed) => Seed(seed);

    public PythonRandom(string seed)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(seed);
        byte[] digest = SHA512.HashData(encoded);
        byte[] combined = new byte[encoded.Length + digest.Length];
        encoded.CopyTo(combined, 0);
        digest.CopyTo(combined, encoded.Length);
        Seed(new BigInteger(combined, isUnsigned: true, isBigEndian: true));
    }

    public void Seed(BigInteger seed)
    {
        byte[] bytes = BigInteger.Abs(seed).ToByteArray(isUnsigned: true, isBigEndian: false);
        uint[] words = new uint[Math.Max(1, (bytes.Length + 3) / 4)];
        for (int offset = 0; offset < bytes.Length; offset++)
            words[offset / 4] |= (uint)bytes[offset] << (8 * (offset % 4));
        Initialize(19650218u);
        int stateIndex = 1, keyIndex = 0;
        for (int remaining = Math.Max(StateSize, words.Length); remaining > 0; remaining--)
        {
            uint previous = _state[stateIndex - 1];
            _state[stateIndex] = unchecked((_state[stateIndex] ^ ((previous ^ (previous >> 30)) * 1664525u))
                                           + words[keyIndex] + (uint)keyIndex);
            stateIndex++;
            keyIndex++;
            if (stateIndex >= StateSize) { _state[0] = _state[StateSize - 1]; stateIndex = 1; }
            if (keyIndex >= words.Length) keyIndex = 0;
        }
        for (int remaining = StateSize - 1; remaining > 0; remaining--)
        {
            uint previous = _state[stateIndex - 1];
            _state[stateIndex] = unchecked((_state[stateIndex] ^ ((previous ^ (previous >> 30)) * 1566083941u))
                                           - (uint)stateIndex);
            stateIndex++;
            if (stateIndex >= StateSize) { _state[0] = _state[StateSize - 1]; stateIndex = 1; }
        }
        _state[0] = 0x80000000u;
        _index = StateSize;
        _gaussNext = null;
    }

    private void Initialize(uint seed)
    {
        _state[0] = seed;
        for (int index = 1; index < StateSize; index++)
        {
            uint previous = _state[index - 1];
            _state[index] = unchecked(1812433253u * (previous ^ (previous >> 30)) + (uint)index);
        }
        _index = StateSize;
    }

    private uint NextUInt32()
    {
        if (_index >= StateSize)
        {
            for (int index = 0; index < StateSize; index++)
            {
                uint next = (_state[index] & 0x80000000u) | (_state[(index + 1) % StateSize] & 0x7fffffffu);
                _state[index] = _state[(index + Shift) % StateSize] ^ (next >> 1)
                                ^ ((next & 1) == 0 ? 0u : 0x9908b0dfu);
            }
            _index = 0;
        }
        uint value = _state[_index++];
        value ^= value >> 11;
        value ^= (value << 7) & 0x9d2c5680u;
        value ^= (value << 15) & 0xefc60000u;
        return value ^ (value >> 18);
    }

    public double NextDouble()
    {
        uint first = NextUInt32() >> 5;
        uint second = NextUInt32() >> 6;
        return (first * 67108864.0 + second) / 9007199254740992.0;
    }

    public double Uniform(double first, double second) => first + (second - first) * NextDouble();

    public double Gauss(double mean = 0.0, double standardDeviation = 1.0)
    {
        double value;
        if (_gaussNext is { } cached)
        {
            value = cached;
            _gaussNext = null;
        }
        else
        {
            double angle = NextDouble() * (2.0 * Math.PI);
            double radius = Math.Sqrt(-2.0 * Math.Log(1.0 - NextDouble()));
            value = Math.Cos(angle) * radius;
            _gaussNext = Math.Sin(angle) * radius;
        }
        return mean + value * standardDeviation;
    }

    public BigInteger GetRandBits(int bits)
    {
        if (bits < 0) throw new ArgumentOutOfRangeException(nameof(bits));
        if (bits == 0) return BigInteger.Zero;
        int words = (bits - 1) / 32 + 1;
        byte[] bytes = new byte[words * 4];
        int remaining = bits;
        for (int index = 0; index < words; index++)
        {
            uint value = NextUInt32();
            if (remaining < 32) value >>= 32 - remaining;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4, 4), value);
            remaining -= 32;
        }
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
    }

    public BigInteger RandBelow(BigInteger limit)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        int bits = checked((int)limit.GetBitLength());
        BigInteger value;
        do { value = GetRandBits(bits); } while (value >= limit);
        return value;
    }

    public T Choice<T>(IReadOnlyList<T> values)
    {
        if (values.Count == 0) throw new ArgumentException("empty sequence", nameof(values));
        return values[(int)RandBelow(values.Count)];
    }

    public void Shuffle<T>(IList<T> values)
    {
        for (int index = values.Count - 1; index > 0; index--)
        {
            int chosen = (int)RandBelow(index + 1);
            (values[index], values[chosen]) = (values[chosen], values[index]);
        }
    }
}
