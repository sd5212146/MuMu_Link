using System.Buffers.Binary;

namespace MuMuLink.Core.Render.Lsfg;

/// <summary>
/// 从 Lossless Scaling 的 DLL 里读 RT_RCDATA 资源（PE 资源目录 → 数据）。
/// 这些资源是预编译的 DXBC compute 着色器，按数字 ID 索引；本类只负责搬运字节，不校验内容。
/// </summary>
internal static class LsfgResources
{
    public static Dictionary<uint, byte[]> ReadRcData(string dllPath)
    {
        return ReadRcData(File.ReadAllBytes(dllPath));
    }

    public static Dictionary<uint, byte[]> ReadRcData(byte[] b)
    {
        if (b.Length < 0x40 || BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0)) != 0x5A4D)
            throw new InvalidDataException("不是有效的 DLL（缺少 MZ 头）");
        int pe = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x3C));
        if (pe < 0 || pe + 4 > b.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pe)) != 0x00004550)
            throw new InvalidDataException("不是有效的 DLL（缺少 PE 签名）");

        int coff = pe + 4;
        int numSec = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(coff + 2));
        int optSize = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(coff + 16));
        int opt = coff + 20;
        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(opt));
        int dirOff = magic == 0x20B ? opt + 112 : opt + 96;
        int rsrcDirOff = dirOff + 2 * 8; // data directory index 2 = resource table
        uint rsrcRva = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(rsrcDirOff));
        uint rsrcSize = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(rsrcDirOff + 4));
        if (rsrcRva == 0 || rsrcSize == 0)
            throw new InvalidDataException("DLL 里没有资源段");

        var secs = new List<(uint vsize, uint vaddr, uint rsize, uint roff)>();
        int secOff = opt + optSize;
        for (int i = 0; i < numSec; i++)
        {
            int h = secOff + i * 40;
            secs.Add((
                BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(h + 8)),
                BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(h + 12)),
                BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(h + 16)),
                BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(h + 20))));
        }
        int Rva2Off(uint rva)
        {
            foreach (var s in secs)
            {
                if (rva >= s.vaddr && rva < s.vaddr + Math.Max(s.vsize, s.rsize))
                    return (int)(rva - s.vaddr + s.roff);
            }
            return -1;
        }

        int rsrcBase = Rva2Off(rsrcRva);
        if (rsrcBase < 0) throw new InvalidDataException("资源段不在任何节内");
        var result = new Dictionary<uint, byte[]>();

        void Walk(int dirOff2, int level, uint nameId)
        {
            int named = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(dirOff2 + 12));
            int ids = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(dirOff2 + 14));
            int total = named + ids;
            for (int i = 0; i < total; i++)
            {
                int e = dirOff2 + 16 + i * 8;
                uint nm = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(e));
                uint to = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(e + 4));
                bool isDir = (to & 0x80000000) != 0;
                int off = (int)(to & 0x7FFFFFFF);
                if (level == 0)
                {
                    if (!isDir || nm != 10) continue; // 只要 RT_RCDATA
                    Walk(rsrcBase + off, 1, 0);
                }
                else if (level == 1)
                {
                    if (!isDir) continue;
                    Walk(rsrcBase + off, 2, nm);
                }
                else
                {
                    if (isDir) continue;
                    int d = rsrcBase + off;
                    if (d < 0 || d + 8 > b.Length) continue;
                    uint rva = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(d));
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(d + 4));
                    int fo = Rva2Off(rva);
                    if (fo < 0 || fo + size > b.Length) continue;
                    var data = new byte[size];
                    Array.Copy(b, fo, data, 0, size);
                    result[nameId] = data;
                }
            }
        }

        Walk(rsrcBase, 0, 0);
        return result;
    }
}
