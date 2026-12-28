// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LeafStem.Engine.Scientific;

public sealed record MatVariableInfo(
    string Name,
    string ArrayClass,
    int[] Dimensions,
    bool IsComplex,
    bool IsSparse,
    string SummaryText,
    double? MinValue = null,
    double? MaxValue = null,
    double? MeanValue = null,
    int NanCount = 0,
    double[,]? NumericPreviewGrid = null,
    string? CharText = null,
    IReadOnlyList<string>? StructFieldNames = null,
    IReadOnlyList<MatVariableInfo>? Children = null)
{
    public string DimensionsLabel => Dimensions.Length == 0 ? "0×0" : string.Join("×", Dimensions);
}

public sealed record MatFileParseResult(
    string FilePath,
    bool IsV73Hdf5,
    string HeaderDescription,
    string EndianIndicator,
    long FileSizeBytes,
    IReadOnlyList<MatVariableInfo> Variables,
    string? WarningMessage = null);

public sealed record MatlabPlotSeries(
    string Name,
    double[] XData,
    double[] YData);

public sealed record MatlabFigParseResult(
    string FilePath,
    bool IsV73Hdf5,
    string FigureTitle,
    string XLabel,
    string YLabel,
    IReadOnlyList<MatlabPlotSeries> Series,
    IReadOnlyList<string> ObjectHierarchyLines,
    MatFileParseResult UnderlyingMat,
    string? Note = null);

/// <summary>
/// Pure C# zero-dependency MATLAB Level-5 MAT-file parser (.mat &amp; .fig).
/// Supports little-endian (IM) and big-endian (MI), miCOMPRESSED (ZLibStream), 4-byte small elements,
/// 8-byte standard elements, recursive miMATRIX structs/cells, numeric summary stats, and v7.3 HDF5 detection.
/// </summary>
public static class MatlabMatFileParser
{
    private const int MaxPreviewRows = 200;
    private const int MaxPreviewCols = 50;
    private const int MaxDecompressedBytes = 64 * 1024 * 1024; // 64 MiB safety cap

    // MAT-file Data Types (mi*)
    private const int MiInt8 = 1;
    private const int MiUInt8 = 2;
    private const int MiInt16 = 3;
    private const int MiUInt16 = 4;
    private const int MiInt32 = 5;
    private const int MiUInt32 = 6;
    private const int MiSingle = 7;
    private const int MiDouble = 9;
    private const int MiInt64 = 12;
    private const int MiUInt64 = 13;
    private const int MiMatrix = 14;
    private const int MiCompressed = 15;
    private const int MiUtf8 = 16;
    private const int MiUtf16 = 17;

    // MATLAB Array Classes (mx*)
    private const int MxCellClass = 1;
    private const int MxStructClass = 2;
    private const int MxObjectClass = 3;
    private const int MxCharClass = 4;
    private const int MxSparseClass = 5;
    private const int MxDoubleClass = 6;
    private const int MxSingleClass = 7;
    private const int MxInt8Class = 8;
    private const int MxUInt8Class = 9;
    private const int MxInt16Class = 10;
    private const int MxUInt16Class = 11;
    private const int MxInt32Class = 12;
    private const int MxUInt32Class = 13;
    private const int MxInt64Class = 14;
    private const int MxUInt64Class = 15;

    private static readonly byte[] Hdf5Magic = [0x89, (byte)'H', (byte)'D', (byte)'F', 0x0D, 0x0A, 0x1A, 0x0A];

    public static MatFileParseResult ParseFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException($"找不到 MAT 檔案：{filePath}", filePath);
        }

        byte[] data = File.ReadAllBytes(filePath);
        return ParseBytes(filePath, data);
    }

    public static MatFileParseResult ParseBytes(string filePath, byte[] data)
    {
        if (data.Length >= Hdf5Magic.Length && data.AsSpan(0, Hdf5Magic.Length).SequenceEqual(Hdf5Magic))
        {
            return new MatFileParseResult(
                FilePath: filePath,
                IsV73Hdf5: true,
                HeaderDescription: "MATLAB v7.3 (HDF5) 格式檔案",
                EndianIndicator: "HDF5",
                FileSizeBytes: data.Length,
                Variables: Array.Empty<MatVariableInfo>(),
                WarningMessage: "此檔案採用 MATLAB v7.3 (HDF5) 格式；可點擊「以本機 Python (h5py) 檢視」唯讀列出 dataset 清單與維度。");
        }

        if (data.Length < 128)
        {
            return new MatFileParseResult(
                filePath, false, "檔案過小，非標準 Level-5 MAT 格式", "?", data.Length,
                Array.Empty<MatVariableInfo>(), "檔案長度小於 128 bytes。");
        }

        string headerText = Encoding.ASCII.GetString(data, 0, 116).TrimEnd('\0', ' ');
        string endian = Encoding.ASCII.GetString(data, 126, 2);
        bool isLittleEndian = endian switch
        {
            "IM" => true,
            "MI" => false,
            _ => true
        };

        var variables = new List<MatVariableInfo>();
        int offset = 128;

        while (offset + 8 <= data.Length)
        {
            if (!TryReadElementHeader(data, ref offset, isLittleEndian, out int dataType, out int numBytes, out bool isSmall))
            {
                break;
            }

            if (numBytes < 0 || offset + numBytes > data.Length)
            {
                break;
            }

            ReadOnlySpan<byte> payload = data.AsSpan(offset, numBytes);
            int paddedSize = isSmall ? 4 : Align8(numBytes);
            offset += paddedSize;

            if (dataType == MiCompressed)
            {
                byte[]? decompressed = TryDecompressZlib(payload);
                if (decompressed is not null && decompressed.Length >= 8)
                {
                    int innerOffset = 0;
                    if (TryReadElementHeader(decompressed, ref innerOffset, isLittleEndian, out int innerType, out int innerBytes, out _) &&
                        innerType == MiMatrix &&
                        innerBytes >= 0 &&
                        innerOffset + innerBytes <= decompressed.Length)
                    {
                        var matVar = ParseMiMatrix(decompressed.AsSpan(innerOffset, innerBytes), isLittleEndian, depth: 0);
                        if (matVar is not null) variables.Add(matVar);
                    }
                }
            }
            else if (dataType == MiMatrix)
            {
                var matVar = ParseMiMatrix(payload, isLittleEndian, depth: 0);
                if (matVar is not null) variables.Add(matVar);
            }
        }

        return new MatFileParseResult(
            FilePath: filePath,
            IsV73Hdf5: false,
            HeaderDescription: string.IsNullOrWhiteSpace(headerText) ? "MATLAB 5.0 MAT-file" : headerText,
            EndianIndicator: endian,
            FileSizeBytes: data.Length,
            Variables: variables);
    }

    private static MatVariableInfo? ParseMiMatrix(ReadOnlySpan<byte> matrixBytes, bool littleEndian, int depth)
    {
        if (depth > 16 || matrixBytes.Length < 16) return null;

        int pos = 0;

        // 1. Array Flags (2 x uint32)
        if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out var flagsBytes) || flagsBytes.Length < 8)
        {
            return null;
        }

        uint flags0 = ReadUInt32(flagsBytes, 0, littleEndian);
        int arrayClass = (int)(flags0 & 0xFF);
        bool isComplex = (flags0 & 0x0800) != 0;
        bool isLogical = (flags0 & 0x0200) != 0;
        bool isSparse = arrayClass == MxSparseClass;

        // 2. Dimensions Array (int32[])
        if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out var dimsBytes))
        {
            return null;
        }

        int dimCount = dimsBytes.Length / 4;
        int[] dims = new int[dimCount];
        for (int d = 0; d < dimCount; d++)
        {
            dims[d] = ReadInt32(dimsBytes, d * 4, littleEndian);
        }

        // 3. Array Name (int8 / uint8)
        if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out var nameBytes))
        {
            return null;
        }

        string varName = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0');
        if (string.IsNullOrWhiteSpace(varName)) varName = "(anonymous)";

        string classLabel = isLogical ? "logical" : GetClassName(arrayClass);

        // 4. Class-specific payload
        if (arrayClass == MxCharClass)
        {
            string text = string.Empty;
            if (TryReadSubElement(matrixBytes, ref pos, littleEndian, out int charType, out var charBytes))
            {
                text = DecodeMatlabChar(charBytes, charType, littleEndian);
            }

            string preview = text.Length > 60 ? text[..60] + "…" : text;
            return new MatVariableInfo(
                varName, "char", dims, isComplex, false,
                SummaryText: $"\"{preview}\"",
                CharText: text);
        }

        if (arrayClass == MxStructClass || arrayClass == MxObjectClass)
        {
            if (arrayClass == MxObjectClass)
            {
                // Object class has an extra class name subelement before field name length
                TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out _);
            }

            // Field name length (int32)
            if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out var fnLenBytes) || fnLenBytes.Length < 4)
            {
                return new MatVariableInfo(varName, classLabel, dims, isComplex, false, "struct");
            }

            int fieldNameLen = Math.Max(1, ReadInt32(fnLenBytes, 0, littleEndian));
            if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out _, out var fnBytes))
            {
                return new MatVariableInfo(varName, classLabel, dims, isComplex, false, "struct");
            }

            var fieldNames = new List<string>();
            for (int off = 0; off + fieldNameLen <= fnBytes.Length; off += fieldNameLen)
            {
                string fName = Encoding.UTF8.GetString(fnBytes.Slice(off, fieldNameLen)).TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(fName)) fieldNames.Add(fName);
            }

            var children = new List<MatVariableInfo>();
            long totalStructElements = Math.Max(1, ComputeElementCount(dims));
            int maxElemsToRead = (int)Math.Min(totalStructElements, 16);

            for (int elemIdx = 0; elemIdx < maxElemsToRead; elemIdx++)
            {
                foreach (string fieldName in fieldNames)
                {
                    if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out int subType, out var subBytes))
                    {
                        break;
                    }

                    if (subType == MiMatrix)
                    {
                        var child = ParseMiMatrix(subBytes, littleEndian, depth + 1);
                        if (child is not null)
                        {
                            string labeledName = totalStructElements > 1 ? $"{fieldName}[{elemIdx + 1}]" : fieldName;
                            children.Add(child with { Name = labeledName });
                        }
                    }
                }
            }

            string summary = $"{fieldNames.Count} fields ({string.Join(", ", fieldNames.Take(5))}{(fieldNames.Count > 5 ? ", …" : "")})";
            return new MatVariableInfo(
                varName, classLabel, dims, isComplex, false,
                SummaryText: summary,
                StructFieldNames: fieldNames,
                Children: children);
        }

        if (arrayClass == MxCellClass)
        {
            var children = new List<MatVariableInfo>();
            long totalCells = ComputeElementCount(dims);
            int maxCells = (int)Math.Min(totalCells, 64);

            for (int c = 0; c < maxCells; c++)
            {
                if (!TryReadSubElement(matrixBytes, ref pos, littleEndian, out int subType, out var subBytes))
                {
                    break;
                }

                if (subType == MiMatrix)
                {
                    var child = ParseMiMatrix(subBytes, littleEndian, depth + 1);
                    if (child is not null)
                    {
                        children.Add(child with { Name = $"{{{c + 1}}}" });
                    }
                }
            }

            return new MatVariableInfo(
                varName, "cell", dims, isComplex, false,
                SummaryText: $"cell ({children.Count}/{totalCells} items)",
                Children: children);
        }

        if (isSparse)
        {
            return new MatVariableInfo(varName, "sparse", dims, isComplex, true, $"sparse matrix {string.Join("×", dims)}");
        }

        // Numeric / logical array: read real part subelement
        if (TryReadSubElement(matrixBytes, ref pos, littleEndian, out int numType, out var realBytes))
        {
            // S6.80 (codex680 #7): every value is counted, and the preview reads its own places (not only the first 200,000)
            int count = ElementSize(numType) is > 0 and var size ? realBytes.Length / size : 0;
            if (count > 0)
            {
                double min = double.PositiveInfinity;
                double max = double.NegativeInfinity;
                double sum = 0;
                int validCount = 0;
                int nanCount = 0;

                for (int i = 0; i < count; i++)
                {
                    double v = ValueAt(realBytes, numType, littleEndian, i);
                    if (double.IsNaN(v)) { nanCount++; continue; }
                    if (v < min) min = v;
                    if (v > max) max = v;
                    sum += v;
                    validCount++;
                }

                double? mean = validCount > 0 ? sum / validCount : null;
                double? minVal = validCount > 0 ? min : null;
                double? maxVal = validCount > 0 ? max : null;

                // Build column-major 2D preview grid (MATLAB stores arrays in column-major order!)
                int rows = dims.Length >= 1 ? Math.Max(1, dims[0]) : 1;
                int cols = dims.Length >= 2 ? Math.Max(1, dims[1]) : Math.Max(1, count / rows);
                int pRows = Math.Min(rows, MaxPreviewRows);
                int pCols = Math.Min(cols, MaxPreviewCols);
                var grid = new double[pRows, pCols];

                for (int c = 0; c < pCols; c++)
                {
                    for (int r = 0; r < pRows; r++)
                    {
                        long linearIdx = (long)c * rows + r;
                        grid[r, c] = linearIdx < count ? ValueAt(realBytes, numType, littleEndian, (int)linearIdx) : double.NaN;
                    }
                }

                string summary = validCount > 0
                    ? $"min={minVal:G4}, max={maxVal:G4}, mean={mean:G4}" + (nanCount > 0 ? $", NaN={nanCount}" : "")
                    : $"All NaN ({nanCount})";

                return new MatVariableInfo(
                    varName, classLabel, dims, isComplex, false,
                    SummaryText: summary,
                    MinValue: minVal,
                    MaxValue: maxVal,
                    MeanValue: mean,
                    NanCount: nanCount,
                    NumericPreviewGrid: grid);
            }
        }

        return new MatVariableInfo(varName, classLabel, dims, isComplex, isSparse, $"{classLabel} {string.Join("×", dims)}");
    }

    private static bool TryReadElementHeader(
        ReadOnlySpan<byte> span,
        ref int offset,
        bool littleEndian,
        out int dataType,
        out int numBytes,
        out bool isSmall)
    {
        dataType = 0;
        numBytes = 0;
        isSmall = false;

        if (offset + 4 > span.Length) return false;
        uint firstWord = ReadUInt32(span, offset, littleEndian);
        uint upperHalf = (firstWord >> 16) & 0xFFFF;

        if (upperHalf != 0)
        {
            // Small Data Element Format (4-byte tag + 4-byte inline data)
            dataType = (int)(firstWord & 0xFFFF);
            numBytes = (int)upperHalf;
            isSmall = true;
            offset += 4;
            return numBytes <= 4 && offset + 4 <= span.Length;
        }

        if (offset + 8 > span.Length) return false;
        dataType = (int)firstWord;
        numBytes = ReadInt32(span, offset + 4, littleEndian);
        isSmall = false;
        offset += 8;
        return numBytes >= 0 && offset + numBytes <= span.Length;
    }

    private static bool TryReadSubElement(
        ReadOnlySpan<byte> span,
        ref int pos,
        bool littleEndian,
        out int dataType,
        out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (!TryReadElementHeader(span, ref pos, littleEndian, out dataType, out int numBytes, out bool isSmall))
        {
            return false;
        }

        if (pos + numBytes > span.Length) return false;
        payload = span.Slice(pos, numBytes);
        pos += isSmall ? 4 : Align8(numBytes);
        return true;
    }

    private static byte[]? TryDecompressZlib(ReadOnlySpan<byte> compressed)
    {
        try
        {
            using var input = new MemoryStream(compressed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            int total = 0;
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxDecompressedBytes) return null;
                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static int ElementSize(int miType) => miType switch
    {
        MiInt8 or MiUInt8 => 1,
        MiInt16 or MiUInt16 => 2,
        MiInt32 or MiUInt32 or MiSingle => 4,
        MiDouble or MiInt64 or MiUInt64 => 8,
        _ => 0
    };

    private static double ValueAt(ReadOnlySpan<byte> bytes, int miType, bool littleEndian, int i)
    {
        int off = i * ElementSize(miType);
        return miType switch
        {
            MiInt8 => (sbyte)bytes[off],
            MiUInt8 => bytes[off],
            MiInt16 => littleEndian ? BinaryPrimitives.ReadInt16LittleEndian(bytes[off..]) : BinaryPrimitives.ReadInt16BigEndian(bytes[off..]),
            MiUInt16 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes[off..]) : BinaryPrimitives.ReadUInt16BigEndian(bytes[off..]),
            MiInt32 => ReadInt32(bytes, off, littleEndian),
            MiUInt32 => ReadUInt32(bytes, off, littleEndian),
            MiSingle => littleEndian ? BinaryPrimitives.ReadSingleLittleEndian(bytes[off..]) : BinaryPrimitives.ReadSingleBigEndian(bytes[off..]),
            MiDouble => littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(bytes[off..]) : BinaryPrimitives.ReadDoubleBigEndian(bytes[off..]),
            MiInt64 => littleEndian ? BinaryPrimitives.ReadInt64LittleEndian(bytes[off..]) : BinaryPrimitives.ReadInt64BigEndian(bytes[off..]),
            MiUInt64 => littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(bytes[off..]) : BinaryPrimitives.ReadUInt64BigEndian(bytes[off..]),
            _ => 0
        };
    }

    private static string DecodeMatlabChar(ReadOnlySpan<byte> bytes, int miType, bool littleEndian) => miType switch
    {
        MiUtf16 or MiUInt16 or MiInt16 => (littleEndian ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes),
        MiUtf8 or MiUInt8 or MiInt8 => Encoding.UTF8.GetString(bytes),
        _ => Encoding.UTF8.GetString(bytes)
    };

    private static string GetClassName(int arrayClass) => arrayClass switch
    {
        MxCellClass => "cell",
        MxStructClass => "struct",
        MxObjectClass => "object",
        MxCharClass => "char",
        MxSparseClass => "sparse",
        MxDoubleClass => "double",
        MxSingleClass => "single",
        MxInt8Class => "int8",
        MxUInt8Class => "uint8",
        MxInt16Class => "int16",
        MxUInt16Class => "uint16",
        MxInt32Class => "int32",
        MxUInt32Class => "uint32",
        MxInt64Class => "int64",
        MxUInt64Class => "uint64",
        _ => $"class({arrayClass})"
    };

    private static long ComputeElementCount(int[] dims)
    {
        if (dims.Length == 0) return 0;
        long total = 1;
        foreach (int d in dims) total *= Math.Max(0, d);
        return total;
    }

    private static int Align8(int n) => (n + 7) & ~7;

    private static uint ReadUInt32(ReadOnlySpan<byte> s, int off, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(s[off..]) : BinaryPrimitives.ReadUInt32BigEndian(s[off..]);

    private static int ReadInt32(ReadOnlySpan<byte> s, int off, bool le) =>
        le ? BinaryPrimitives.ReadInt32LittleEndian(s[off..]) : BinaryPrimitives.ReadInt32BigEndian(s[off..]);
}

/// <summary>
/// Extracts Figure metadata, Axes labels, 2D curve XData/YData series, and object hierarchy from MATLAB .fig files.
/// </summary>
public static class MatlabFigExtractor
{
    public static MatlabFigParseResult ParseFile(string filePath)
    {
        var mat = MatlabMatFileParser.ParseFile(filePath);
        return ExtractFromMat(mat);
    }

    public static MatlabFigParseResult ExtractFromMat(MatFileParseResult mat)
    {
        if (mat.IsV73Hdf5)
        {
            return new MatlabFigParseResult(
                mat.FilePath, true, Path.GetFileName(mat.FilePath), "X", "Y",
                Array.Empty<MatlabPlotSeries>(),
                ["MATLAB v7.3 (HDF5) .fig 檔案 — 可點擊「以系統 MATLAB 開啟」或「Python h5py 檢視」"],
                mat,
                mat.WarningMessage);
        }

        string title = string.Empty;
        string xLabel = string.Empty;
        string yLabel = string.Empty;
        var series = new List<MatlabPlotSeries>();
        var hierarchy = new List<string>();

        foreach (var rootVar in mat.Variables)
        {
            WalkVariable(rootVar, depth: 0, ref title, ref xLabel, ref yLabel, series, hierarchy);
        }

        string note = series.Count > 0
            ? $"已萃取 {series.Count} 條 2D 曲線資料"
            : "此 .fig 檔案未包含可直接繪製之 2D XData/YData 曲線（可能為 3D 曲面或新版物件格式），仍可檢視下方物件樹。";

        return new MatlabFigParseResult(
            FilePath: mat.FilePath,
            IsV73Hdf5: false,
            FigureTitle: string.IsNullOrWhiteSpace(title) ? Path.GetFileName(mat.FilePath) : title,
            XLabel: string.IsNullOrWhiteSpace(xLabel) ? "X" : xLabel,
            YLabel: string.IsNullOrWhiteSpace(yLabel) ? "Y" : yLabel,
            Series: series,
            ObjectHierarchyLines: hierarchy,
            UnderlyingMat: mat,
            Note: note);
    }

    private static void WalkVariable(
        MatVariableInfo node,
        int depth,
        ref string title,
        ref string xLabel,
        ref string yLabel,
        List<MatlabPlotSeries> series,
        List<string> hierarchy)
    {
        if (hierarchy.Count < 250)
        {
            hierarchy.Add($"{new string(' ', depth * 2)}• {node.Name} [{node.ArrayClass} {node.DimensionsLabel}] {node.SummaryText}");
        }

        if (node.Children is { Count: > 0 })
        {
            // Check if this struct holds XData / YData (e.g., line properties)
            var xNode = node.Children.FirstOrDefault(c => c.Name.StartsWith("XData", StringComparison.OrdinalIgnoreCase) && c.NumericPreviewGrid is not null);
            var yNode = node.Children.FirstOrDefault(c => c.Name.StartsWith("YData", StringComparison.OrdinalIgnoreCase) && c.NumericPreviewGrid is not null);
            if (xNode is not null && yNode is not null)
            {
                double[] xs = FlattenGrid(xNode.NumericPreviewGrid!);
                double[] ys = FlattenGrid(yNode.NumericPreviewGrid!);
                int len = Math.Min(xs.Length, ys.Length);
                if (len >= 2)
                {
                    string displayName = node.Children.FirstOrDefault(c => c.Name.StartsWith("DisplayName", StringComparison.OrdinalIgnoreCase))?.CharText
                                         ?? $"Series {series.Count + 1}";
                    series.Add(new MatlabPlotSeries(
                        string.IsNullOrWhiteSpace(displayName) ? $"Series {series.Count + 1}" : displayName,
                        xs[..len],
                        ys[..len]));
                }
            }

            // Check for Title / XLabel / YLabel / String fields
            foreach (var child in node.Children)
            {
                if (string.IsNullOrEmpty(title) && child.Name.StartsWith("Title", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(child.CharText))
                    title = child.CharText;
                else if (string.IsNullOrEmpty(xLabel) && child.Name.StartsWith("XLabel", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(child.CharText))
                    xLabel = child.CharText;
                else if (string.IsNullOrEmpty(yLabel) && child.Name.StartsWith("YLabel", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(child.CharText))
                    yLabel = child.CharText;

                WalkVariable(child, depth + 1, ref title, ref xLabel, ref yLabel, series, hierarchy);
            }
        }
    }

    private static double[] FlattenGrid(double[,] grid)
    {
        int rows = grid.GetLength(0);
        int cols = grid.GetLength(1);
        var arr = new double[rows * cols];
        int k = 0;
        for (int c = 0; c < cols; c++)
        {
            for (int r = 0; r < rows; r++)
            {
                arr[k++] = grid[r, c];
            }
        }

        return arr;
    }
}
