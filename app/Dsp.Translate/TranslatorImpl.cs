using System.Text.Json.Nodes;

namespace DuplexScanPDF.Translate;

internal static class TranslatorImpl
{
    internal static int LinkContinuations(TranslationWork work, double tolerance)
    {
        var bodies = work.Pages.SelectMany((p, i) => p.Translatable().Where(b => b.Kind == "body").Select(b => (Page: i, Block: b))).ToList();
        int links = 0;
        for (int i = 0; i + 1 < bodies.Count; i++)
        {
            var (pi, a) = bodies[i]; var (ni, b) = bodies[i + 1];
            if (a.Cont.Length > 0 || work.Pages[pi].Origin != work.Pages[ni].Origin) continue;
            string ta = a.Text.TrimEnd(), tb = b.Text.TrimStart();
            if (ta.Length == 0 || tb.Length == 0 || ".!?。！？:：;；)）」』\"”".Contains(ta[^1]) || !Py.Lower(tb.EnumerateRunes().First())) continue;
            if (Math.Abs(a.Size - b.Size) > tolerance) continue;
            bool column = ni == pi && (b.Bbox[1] < a.Bbox[1] || b.Bbox[0] >= a.Bbox[2] - 2);
            if (ni == pi + 1 || column) { a.Cont = b.Id; links++; }
        }
        return links;
    }
    internal static List<string> SplitTranslation(string text, IReadOnlyList<int> weights)
    {
        text = text.Trim(); int length = Py.Length(text);
        if (weights.Count <= 1) return [text];
        double total = weights.Sum(w => Math.Max(1, w)); double acc = 0;
        var cuts = new List<int>();
        foreach (var w in weights.Take(weights.Count - 1))
        {
            acc += Math.Max(1, w) / total;
            int target = (int)Py.Round(acc * length, 0), window = Math.Max(4, length / 12), best = target, bestRank = 9;
            for (int pos = Math.Max(1, target - window); pos <= Math.Min(length - 1, target + window); pos++)
            {
                string ch = Py.Slice(text, pos - 1, pos);
                int rank = "。！？.!?".Contains(ch, StringComparison.Ordinal) ? 0 : "，、；,;:：".Contains(ch, StringComparison.Ordinal) ? 1 : ch == " " ? 2 : 9;
                if (rank < bestRank || (rank == bestRank && Math.Abs(pos - target) < Math.Abs(best - target))) { best = pos; bestRank = rank; }
            }
            if (cuts.Count > 0 && best <= cuts[^1]) best = Math.Min(length - 1, cuts[^1] + 1);
            cuts.Add(best);
        }
        var result = new List<string>(); int start = 0;
        foreach (int cut in cuts.Append(length)) { result.Add(Py.Slice(text, start, cut).Trim()); start = cut; }
        return result;
    }
    internal static (int Done, int Flagged) TranslateWork(TranslationWork work, ITranslateEngine engine, int? firstPage,
        Func<bool>? cancel, Action<int, Block>? onBlock, int retries)
    {
        int done = 0, flagged = 0;
        foreach (var (page, block) in work.BlocksTodo(firstPage))
        {
            if (cancel?.Invoke() == true) break;
            var chain = block.Cont.Length > 0 ? work.Chain(block) : [(page, block)];
            var source = Paragraphs.JoinLines(chain.Select(x => x.Block.Text));
            List<string>? issues = null; string output = "";
            for (int attempt = 0; attempt <= retries; attempt++)
            {
                try { output = engine.Translate(source, work.TargetLang, work.Glossary, issues); }
                catch (ModelEngineException ex)
                {
                    if (ex.Code is "ENGINE_UNREACHABLE" or "ENGINE_NOT_LOCAL") throw;
                    output = ""; issues = ["ENGINE"]; continue;
                }
                issues = Checks.CheckTranslation(source, output, work.TargetLang);
                if (issues.Count == 0) break;
            }
            var parts = chain.Count > 1 ? SplitTranslation(output, chain.Select(x => Py.Length(x.Block.Text)).ToList()) : [output];
            foreach (var ((pi, b), part) in chain.Zip(parts))
            {
                b.Translation = part; b.Issues = issues is null ? [] : [.. issues]; b.Status = b.Issues.Count == 0 ? "done" : "check";
                done++; if (b.Issues.Count > 0) flagged++; onBlock?.Invoke(pi, b);
            }
            work.Dirty = true;
        }
        return (done, flagged);
    }
    internal static string PlaceholderTranslation(Block b, string lang)
    {
        int n = Py.Length(b.Text);
        if (Languages.IsCjk(lang))
        {
            int k = Math.Max(2, (int)Py.Round(n * 0.35, 0)); const string filler = "版面測試文字";
            return Py.Slice(string.Concat(Enumerable.Repeat(filler, k / Py.Length(filler) + 1)), 0, k);
        }
        return Py.Slice(string.Concat(Enumerable.Repeat("layout test ", n / 12 + 1)), 0, Math.Max(4, n)).Trim();
    }
    internal static TranslationWork WithPlaceholders(TranslationWork work)
    {
        var copy = TranslationWork.FromJson(work.ToJson(DateTimeOffset.Now));
        foreach (var p in copy.Pages)
            foreach (var b in p.Translatable())
                if (string.IsNullOrWhiteSpace(b.Translation)) { b.Translation = PlaceholderTranslation(b, copy.TargetLang); b.Status = "done"; }
        return copy;
    }
    internal static (TranslationWork Work, int Links) BuildWork(string title, string lang, IEnumerable<PageSource> sources)
    {
        var work = new TranslationWork { Title = title, TargetLang = lang };
        int i = 0;
        foreach (var src in sources)
        {
            i++;
            if (!work.Sources.Any(x => x.Key == src.Path)) work.Sources.Add(new(src.Path, src.Sha256));
            var page = new PageWork { PageId = src.Uid, Label = $"第 {i} 頁", Path = src.Path, Kind = src.Kind,
                PdfPage = src.PdfPage, Origin = "none", Rotation = ((src.Rotation % 4) + 4) % 4, Mirrored = src.Mirrored };
            if (src.Kind == "pdf" && src.TextDict is not null)
            {
                var blocks = Paragraphs.BlocksFromTextDict(src.TextDict, i);
                if (blocks.Any(b => b.Translatable))
                {
                    page.Origin = "text_layer"; page.Blocks = blocks; page.Width = src.Width; page.Height = src.Height;
                    page.Obstacles = Paragraphs.ImageBoxes(src.TextDict);
                }
            }
            if (page.Origin == "none" && src.Ocr is not null)
            {
                var blocks = Paragraphs.BlocksFromOcr(src.Ocr, i);
                if (blocks.Count > 0) { page.Origin = "ocr"; page.Blocks = blocks; page.Width = Py.Num(src.Ocr["width"]); page.Height = Py.Num(src.Ocr["height"]); }
            }
            work.Pages.Add(page);
        }
        return (work, LinkContinuations(work, 1.5));
    }
    internal static JsonObject Manifest(TranslationWork work, DateTimeOffset now)
    {
        var pages = new JsonArray();
        for (int i = 0; i < work.Pages.Count; i++)
        {
            var p = work.Pages[i]; var paras = new JsonArray();
            foreach (var b in p.Translatable()) paras.Add(new JsonObject { ["id"] = b.Id, ["kind"] = b.Kind, ["bbox"] = Py.JArray(b.Bbox),
                ["source"] = b.Text, ["translation"] = b.Translation, ["status"] = b.Status, ["issues"] = Py.JStrings(b.Issues), ["continues_into"] = b.Cont });
            pages.Add(new JsonObject { ["index"] = i + 1, ["label"] = p.Label, ["page_id"] = p.PageId, ["origin"] = p.Origin,
                ["coordinate_space"] = p.Origin == "text_layer" ? "pdf_points" : p.Origin == "ocr" ? "image_pixels" : "none",
                ["width"] = p.Width, ["height"] = p.Height, ["image"] = $"pages/p{i + 1:000}.png", ["paragraphs"] = paras });
        }
        var result = new JsonObject { ["schema"] = NotePackage.Schema, ["title"] = work.Title, ["source_language"] = "auto",
            ["target_language"] = work.TargetLang, ["created_at"] = Py.Timestamp(now), ["created_by"] = "DuplexScanPDF 全文翻譯",
            ["sources_sha256"] = Py.Pairs(work.Sources), ["uploaded"] = false, ["pages"] = pages };
        return JsonNode.Parse(result.ToJsonString())!.AsObject();
    }
    internal static TextCopyGate.Decision CheckGate(IEnumerable<TextCopyGate.Source> sources)
    {
        var reasons = new List<string>(); var warnings = new List<string>(); string code = "OK";
        void Deny(string newCode, string message) { if (code == "OK") code = newCode; reasons.Add(message); }
        foreach (var s in sources)
        {
            if (s.Kind != "pdf") continue;
            string name = Path.GetFileName(s.Path);
            if (s.Error.Length > 0) Deny("INSPECTION_FAILED", $"無法檢查此 PDF 的安全屬性，為安全起見停止：{name}（{s.Error}）");
            else if (s.NeedsPassword) Deny("ENCRYPTED_NEEDS_PASSWORD", $"此 PDF 需要開啟密碼；DuplexScanPDF 不處理加密文件：{name}");
            else if (s.Encrypted) Deny("TEXT_COPY_RESTRICTED", $"此 PDF 已加密或設有權限限制，不能把文字複製成翻譯工作稿：{name}");
        }
        return new(code == "OK", code, reasons, warnings);
    }
}
