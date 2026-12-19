using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Zero-dependency pure-C# BLAKE3-256 cryptographic hash implementation for verifying
/// <c>blake3:&lt;64 hex&gt;</c> sidecar attestation digests per VerifiedMark Core §10.4.
/// </summary>
internal static class Blake3Hash
{
    private const int BlockLen = 64;
    private const int ChunkLen = 1024;
    private const uint FlagChunkStart = 1u << 0;
    private const uint FlagChunkEnd = 1u << 1;
    private const uint FlagParent = 1u << 2;
    private const uint FlagRoot = 1u << 3;

    private static readonly ImmutableArray<uint> Iv =
    [
        0x6A09E667u, 0xBB67AE85u, 0x3C6EF372u, 0xA54FF53Au,
        0x510E527Fu, 0x9B05688Cu, 0x1F83D9ABu, 0x5BE0CD19u,
    ];

    private static readonly ImmutableArray<int> MsgPermutation = [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8];

    private static uint[] CopyIv() => [.. Iv];

    public static byte[] HashData(ReadOnlySpan<byte> input)
    {
        var cvStack = new List<uint[]>();
        ulong chunkCounter = 0;
        int offset = 0;

        while (true)
        {
            int remaining = input.Length - offset;
            int take = Math.Min(ChunkLen, remaining);
            bool isOnlyChunk = chunkCounter == 0 && remaining <= ChunkLen;
            ReadOnlySpan<byte> chunk = input.Slice(offset, take);
            offset += take;

            if (isOnlyChunk)
            {
                return FinalizeChunk(chunk, 0, isRoot: true);
            }

            uint[] newCv = CompressChunkToCv(chunk, chunkCounter);
            chunkCounter++;
            ulong totalChunks = chunkCounter;

            if (offset == input.Length)
            {
                return FinalizeTree(cvStack, newCv);
            }

            while ((totalChunks & 1UL) == 0UL)
            {
                uint[] leftCv = cvStack[^1];
                cvStack.RemoveAt(cvStack.Count - 1);
                newCv = ParentCv(leftCv, newCv, isRoot: false);
                totalChunks >>= 1;
            }

            cvStack.Add(newCv);
        }
    }

    public static string HashHexLower(ReadOnlySpan<byte> input) => Convert.ToHexStringLower(HashData(input));

    private static byte[] FinalizeTree(List<uint[]> cvStack, uint[] rightCv)
    {
        uint[] current = rightCv;
        while (cvStack.Count > 1)
        {
            uint[] left = cvStack[^1];
            cvStack.RemoveAt(cvStack.Count - 1);
            current = ParentCv(left, current, isRoot: false);
        }

        uint[] rootLeft = cvStack[0];
        uint[] parentBlock = BuildParentBlock(rootLeft, current);
        uint[] state = Compress(CopyIv(), parentBlock, 0, BlockLen, FlagParent | FlagRoot);
        return ExtractOutputBytes(state);
    }

    private static uint[] CompressChunkToCv(ReadOnlySpan<byte> chunk, ulong chunkCounter)
    {
        uint[] cv = CopyIv();
        int blocks = Math.Max(1, (chunk.Length + BlockLen - 1) / BlockLen);
        for (int b = 0; b < blocks; b++)
        {
            int start = b * BlockLen;
            int len = Math.Min(BlockLen, chunk.Length - start);
            uint flags = (b == 0 ? FlagChunkStart : 0u) | (b == blocks - 1 ? FlagChunkEnd : 0u);
            uint[] words = ReadBlockWords(chunk.Slice(start, len));
            uint[] state = Compress(cv, words, chunkCounter, checked((uint)len), flags);
            Array.Copy(state, 0, cv, 0, 8);
        }

        return cv;
    }

    private static byte[] FinalizeChunk(ReadOnlySpan<byte> chunk, ulong chunkCounter, bool isRoot)
    {
        uint[] cv = CopyIv();
        int blocks = Math.Max(1, (chunk.Length + BlockLen - 1) / BlockLen);
        uint[] lastState = [];
        for (int b = 0; b < blocks; b++)
        {
            int start = b * BlockLen;
            int len = Math.Min(BlockLen, chunk.Length - start);
            uint flags = (b == 0 ? FlagChunkStart : 0u)
                | (b == blocks - 1 ? FlagChunkEnd : 0u)
                | (b == blocks - 1 && isRoot ? FlagRoot : 0u);
            uint[] words = ReadBlockWords(chunk.Slice(start, len));
            lastState = Compress(cv, words, chunkCounter, checked((uint)len), flags);
            if (b < blocks - 1)
            {
                Array.Copy(lastState, 0, cv, 0, 8);
            }
        }

        return ExtractOutputBytes(lastState);
    }

    private static uint[] ParentCv(uint[] left, uint[] right, bool isRoot)
    {
        uint[] block = BuildParentBlock(left, right);
        uint[] state = Compress(CopyIv(), block, 0, BlockLen, FlagParent | (isRoot ? FlagRoot : 0u));
        uint[] cv = new uint[8];
        Array.Copy(state, 0, cv, 0, 8);
        return cv;
    }

    private static uint[] BuildParentBlock(uint[] left, uint[] right)
    {
        uint[] block = new uint[16];
        Array.Copy(left, 0, block, 0, 8);
        Array.Copy(right, 0, block, 8, 8);
        return block;
    }

    private static uint[] ReadBlockWords(ReadOnlySpan<byte> block)
    {
        Span<byte> padded = stackalloc byte[BlockLen];
        block.CopyTo(padded);
        uint[] words = new uint[16];
        for (int i = 0; i < 16; i++)
        {
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(i * 4, 4));
        }

        return words;
    }

    private static byte[] ExtractOutputBytes(uint[] state)
    {
        byte[] output = new byte[32];
        for (int i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), state[i]);
        }

        return output;
    }

    private static uint[] Compress(uint[] cv, uint[] blockWords, ulong counter, uint blockLen, uint flags)
    {
        uint[] state =
        [
            cv[0], cv[1], cv[2], cv[3],
            cv[4], cv[5], cv[6], cv[7],
            Iv[0], Iv[1], Iv[2], Iv[3],
            checked((uint)(counter & 0xFFFFFFFFUL)), checked((uint)(counter >> 32)), blockLen, flags,
        ];

        uint[] m = (uint[])blockWords.Clone();
        uint[] next = new uint[16];
        for (int round = 0; round < 7; round++)
        {
            RunRound(state, m);
            if (round < 6)
            {
                for (int i = 0; i < 16; i++)
                {
                    next[i] = m[MsgPermutation[i]];
                }

                Array.Copy(next, m, 16);
            }
        }

        for (int i = 0; i < 8; i++)
        {
            state[i] ^= state[i + 8];
            state[i + 8] ^= cv[i];
        }

        return state;
    }

    private static void RunRound(uint[] s, uint[] m)
    {
        G(s, 0, 4, 8, 12, m[0], m[1]);
        G(s, 1, 5, 9, 13, m[2], m[3]);
        G(s, 2, 6, 10, 14, m[4], m[5]);
        G(s, 3, 7, 11, 15, m[6], m[7]);
        G(s, 0, 5, 10, 15, m[8], m[9]);
        G(s, 1, 6, 11, 12, m[10], m[11]);
        G(s, 2, 7, 8, 13, m[12], m[13]);
        G(s, 3, 4, 9, 14, m[14], m[15]);
    }

    private static void G(uint[] s, int a, int b, int c, int d, uint mx, uint my)
    {
        s[a] = s[a] + s[b] + mx;
        s[d] = BitOperations.RotateRight(s[d] ^ s[a], 16);
        s[c] = s[c] + s[d];
        s[b] = BitOperations.RotateRight(s[b] ^ s[c], 12);
        s[a] = s[a] + s[b] + my;
        s[d] = BitOperations.RotateRight(s[d] ^ s[a], 8);
        s[c] = s[c] + s[d];
        s[b] = BitOperations.RotateRight(s[b] ^ s[c], 7);
    }
}
