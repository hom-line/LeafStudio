using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.Json;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T212HandwritingMathBits()
    {
        string path = Path.Combine(S53aRef("t212"), "e2_math.tsv");
        True(S53aExists(path), "Python mathematical reference exists: " + path);
        int checkedRows = 0;
        var differences = new Dictionary<string, (int Count, string First)>();
        foreach (string row in S53aLines(path).Skip(1))
        {
            string[] parts = row.Split('\t');
            Eq(4, parts.Length, "mathematical reference columns");
            double[] args = parts[2].Split(',').Select(s => BitConverter.Int64BitsToDouble(
                unchecked((long)ulong.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))).ToArray();
            double actual = parts[1] switch
            {
                "sin" => Math.Sin(args[0]),
                "cos" => Math.Cos(args[0]),
                "atan2" => Math.Atan2(args[0], args[1]),
                "hypot" => PythonVectorNorm.Hypot(args[0], args[1]),
                "sqrt" => Math.Sqrt(args[0]),
                "exp" => Math.Exp(args[0]),
                "log" => Math.Log(args[0]),
                "dist" => PythonVectorNorm.Dist(args[0], args[1], args[2], args[3]),
                "degrees" => args[0] * (180.0 / Math.PI),
                "radians" => args[0] * (Math.PI / 180.0),
                "ceil" => (double)(long)Math.Ceiling(args[0]),
                "isfinite" => double.IsFinite(args[0]) ? 1.0 : 0.0,
                _ => throw new InvalidOperationException("Unknown math function: " + parts[1]),
            };
            ulong actualBits = unchecked((ulong)BitConverter.DoubleToInt64Bits(actual));
            ulong expectedBits = ulong.Parse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (actualBits != expectedBits)
            {
                string first = $"row {checkedRows + 1}, {parts[0]} {parts[1]}({string.Join(", ", args.Select(a => a.ToString("R", CultureInfo.InvariantCulture)))}): Python 0x{expectedBits:x16}, C# 0x{actualBits:x16}";
                differences[parts[1]] = differences.TryGetValue(parts[1], out var prior)
                    ? (prior.Count + 1, prior.First) : (1, first);
            }
            checkedRows++;
        }
        True(checkedRows > 120000, "actual and random mathematical reference rows");
        Measurements["t212_math_rows"] = checkedRows;
        Measurements["t212_math_differences"] = differences.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
        if (differences.Count > 0)
            throw new InvalidOperationException(string.Join(" | ", differences.OrderBy(pair => pair.Key)
                .Select(pair => $"{pair.Key}: {pair.Value.Count} differences; first {pair.Value.First}")));
    }

    private static void T213HandwritingRandomBits()
    {
        string path = Path.Combine(S53aRef("t213"), "e2_random.tsv");
        True(S53aExists(path), "Python random reference exists: " + path);
        string previous = "";
        PythonRandom? generator = null;
        List<int>? shuffled = null;
        int checkedRows = 0;
        var differences = new Dictionary<string, (int Count, string First)>();
        foreach (string row in S53aLines(path).Skip(1))
        {
            string[] parts = row.Split('\t');
            Eq(6, parts.Length, "random reference columns");
            string key = string.Join("/", parts[0], parts[1], parts[2]);
            int index = int.Parse(parts[3], CultureInfo.InvariantCulture);
            if (key != previous)
            {
                Eq(0, index, "first random index for " + key);
                generator = parts[0] == "int"
                    ? new PythonRandom(BigInteger.Parse(parts[1], CultureInfo.InvariantCulture))
                    : new PythonRandom(parts[1]);
                shuffled = null;
                if (parts[2] == "shuffle")
                {
                    shuffled = Enumerable.Range(0, 10000).ToList();
                    generator.Shuffle(shuffled);
                }
                previous = key;
            }
            Eq(checkedRows % 10000, index, "random index for " + key);
            string actual;
            if (parts[2] is "random" or "uniform" or "gauss")
            {
                double number;
                if (parts[2] == "random") number = generator!.NextDouble();
                else
                {
                    double[] bounds = parts[4].Split(',').Select(s => BitConverter.Int64BitsToDouble(
                        unchecked((long)ulong.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture)))).ToArray();
                    number = parts[2] == "uniform" ? generator!.Uniform(bounds[0], bounds[1])
                        : generator!.Gauss(bounds[0], bounds[1]);
                }
                actual = unchecked((ulong)BitConverter.DoubleToInt64Bits(number)).ToString("x16", CultureInfo.InvariantCulture);
            }
            else if (parts[2] == "getrandbits")
                actual = generator!.GetRandBits(int.Parse(parts[4], CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
            else if (parts[2] == "randbelow")
                actual = generator!.RandBelow(BigInteger.Parse(parts[4], CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);
            else if (parts[2] == "choice")
                actual = generator!.Choice(Enumerable.Range(0, 97).ToArray()).ToString(CultureInfo.InvariantCulture);
            else if (parts[2] == "shuffle")
                actual = shuffled![index].ToString(CultureInfo.InvariantCulture);
            else throw new InvalidOperationException("Unknown random operation: " + parts[2]);
            if (actual != parts[5])
            {
                string first = $"row {checkedRows + 1}, {key}, index {index}, parameter {parts[4]}: Python {parts[5]}, C# {actual}";
                differences[key] = differences.TryGetValue(key, out var prior)
                    ? (prior.Count + 1, prior.First) : (1, first);
            }
            checkedRows++;
        }
        Eq(350000, checkedRows, "five seeds, seven random methods, 10000 values each");
        Measurements["t213_random_rows"] = checkedRows;
        if (differences.Count > 0)
            throw new InvalidOperationException(string.Join(" | ", differences.OrderBy(pair => pair.Key)
                .Select(pair => $"{pair.Key}: {pair.Value.Count} differences; first {pair.Value.First}")));
    }

    private static void T214HandwritingShortlist()
    {
        string folder = S53aRef("t214");
        JsonObject metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "metadata.json")))!.AsObject();
        var matrices = new Dictionary<string, float[]>();
        foreach (string name in new[] { "single", "line" })
        {
            byte[] bytes = S53aBytes(Path.Combine(folder, "matrix-" + name + ".f32"));
            float[] values = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            matrices[name] = values;
        }
        float[] vectors = ReadFloatFile(Path.Combine(folder, "vectors.f32"));
        float[] expectedSimilarities = ReadFloatFile(Path.Combine(folder, "similarities.f32"));
        int queryCount = 0, similarityDifferences = 0, shortlistDifferences = 0;
        int allowedTieChanges = 0;
        var tieChangesByQuery = new List<string>();
        string? firstSimilarity = null, firstShortlist = null;
        double maximumRelative = 0.0;
        foreach (JsonNode? queryNode in metadata["queries"]!.AsArray())
        {
            var query = queryNode!.AsObject();
            string bankName = (string)query["bank"]!;
            var bank = metadata["banks"]![bankName]!.AsObject();
            int rows = (int)bank["rows"]!, columns = (int)bank["columns"]!;
            int k = (int)bank["k"]!, maxPerChar = (int?)bank["max_per_char"] ?? 0;
            float[] matrix = matrices[bankName];
            float[] calculated = new float[rows];
            int offset = (int)query["offset"]!;
            for (int row = 0; row < rows; row++)
            {
                double sum = 0;
                int matrixIndex = row * columns;
                int vectorIndex = queryCount * columns;
                for (int column = 0; column < columns; column++)
                    sum += (double)matrix[matrixIndex + column] * vectors[vectorIndex + column];
                calculated[row] = (float)sum;
                float expected = expectedSimilarities[offset + row];
                double relative = expected == 0 ? (calculated[row] == 0 ? 0 : double.PositiveInfinity)
                    : Math.Abs((double)calculated[row] - expected) / Math.Abs(expected);
                maximumRelative = Math.Max(maximumRelative, relative);
                if (relative > 1e-6)
                {
                    similarityDifferences++;
                    firstSimilarity ??= $"{(string)query["name"]!}, row {row}: Python 0x{BitConverter.SingleToInt32Bits(expected):x8}, C# 0x{BitConverter.SingleToInt32Bits(calculated[row]):x8}, relative {relative:R}";
                }
            }
            var allowed = query["allowed"]!.AsArray().Select(value => (string)value!).ToHashSet(StringComparer.Ordinal);
            var perCharacter = new Dictionary<string, int>();
            var selected = new List<int>();
            JsonArray items = bank["items"]!.AsArray();
            foreach (int index in Enumerable.Range(0, rows).OrderByDescending(index => calculated[index]))
            {
                JsonArray item = items[index]!.AsArray();
                string category = (string)item[0]!, character = (string)item[1]!, provenance = (string)item[2]!;
                if (!allowed.Contains(category)) continue;
                if (maxPerChar > 0 && provenance == "synthetic-from-author")
                {
                    int count = perCharacter.GetValueOrDefault(character);
                    if (count >= maxPerChar) continue;
                    perCharacter[character] = count + 1;
                }
                selected.Add(index);
                if (selected.Count >= k) break;
            }
            int[] expectedIndices = query["expected"]!.AsArray().Select(value => (int)value!).ToArray();
            int tieChanges = 0;
            for (int position = 0; position < Math.Max(selected.Count, expectedIndices.Length); position++)
            {
                if (position < selected.Count && position < expectedIndices.Length && selected[position] == expectedIndices[position])
                    continue;
                int expectedBits = position < expectedIndices.Length
                    ? BitConverter.SingleToInt32Bits(expectedSimilarities[offset + expectedIndices[position]]) : 0;
                int actualBits = position < selected.Count
                    ? BitConverter.SingleToInt32Bits(expectedSimilarities[offset + selected[position]]) : 0;
                if (position < selected.Count && position < expectedIndices.Length && expectedBits == actualBits)
                {
                    tieChanges++;
                    continue;
                }
                shortlistDifferences++;
                firstShortlist ??= $"{(string)query["name"]!}, position {position}: Python " +
                    (position < expectedIndices.Length ? $"{expectedIndices[position]} (0x{expectedBits:x8})" : "missing") +
                    ", C# " + (position < selected.Count ? $"{selected[position]} (Python score 0x{actualBits:x8})" : "missing");
            }
            allowedTieChanges += tieChanges;
            tieChangesByQuery.Add($"{(string)query["name"]!}\t{tieChanges}");
            queryCount++;
        }
        Eq(165, queryCount, "all valid handwriting queries compared");
        Measurements["t214_similarity_max_relative"] = maximumRelative;
        Measurements["t214_similarity_differences"] = similarityDifferences;
        Measurements["t214_shortlist_differences"] = shortlistDifferences;
        Measurements["t214_allowed_tie_changes"] = allowedTieChanges;
        File.WriteAllLines(Path.Combine(E2Folder("shortlist"), "tie-changes.tsv"),
            new[] { "query\tallowed_tie_changes" }.Concat(tieChangesByQuery));
        if (similarityDifferences > 0 || shortlistDifferences > 0)
            throw new InvalidOperationException($"{queryCount} queries; similarity differences {similarityDifferences}, max relative {maximumRelative:R}, first {firstSimilarity ?? "none"}; non-tie shortlist differences {shortlistDifferences}, first {firstShortlist ?? "none"}; allowed tie changes {allowedTieChanges}, details in tie-changes.tsv");
    }

    private static float[] ReadFloatFile(string path)
    {
        byte[] bytes = S53aBytes(path);
        float[] values = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
        return values;
    }

    private static void T215HandwritingEnglish()
    {
        string dataPath = Path.Combine(_repo, "app", "Dsp.Core", "HandwritingTranslations.json");
        string referencePath = Path.Combine(S53aRef("t215"), "e2_i18n.tsv");
        var status = JsonNode.Parse(File.ReadAllText(Path.Combine(S53aRef("t215"), "status.json")))!;
        True((bool)status["catalogue_current"]!,
            "the catalogue in Dsp.Core is i18n_en.EN as it is now: " + status.ToJsonString());
        True(File.Exists(dataPath), "English catalogue data exists");
        True(File.Exists(referencePath), "Python translation reference exists");
        var translator = new HandwritingTranslations(dataPath);
        int checkedRows = 0;
        var differences = new List<string>();
        foreach (string row in File.ReadLines(referencePath).Skip(1))
        {
            string[] parts = row.Split('\t');
            Eq(2, parts.Length, "translation reference columns");
            string chinese = JsonSerializer.Deserialize<string>(parts[0])!;
            string expected = JsonSerializer.Deserialize<string>(parts[1])!;
            string actual = translator.Translate(chinese);
            if (actual != expected)
                differences.Add($"{checkedRows + 1}: {JsonSerializer.Serialize(chinese)}, Python {JsonSerializer.Serialize(expected)}, C# {JsonSerializer.Serialize(actual)}");
            checkedRows++;
        }
        Measurements["t215_translation_rows"] = checkedRows;
        Measurements["t215_translation_differences"] = differences.Count;
        if (differences.Count > 0)
            throw new InvalidOperationException($"{differences.Count}/{checkedRows} translation differences; first: " +
                string.Join(" | ", differences.Take(5)));
    }
}
