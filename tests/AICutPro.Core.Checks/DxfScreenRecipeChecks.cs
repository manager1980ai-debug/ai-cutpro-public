using System.Text;
using AICutPro.Core;

internal static class DxfScreenRecipeChecks
{
    internal static void Run()
    {
        static void Ensure(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        static void Refuses(Action action, string message)
        {
            try { action(); }
            catch (FormatException) { return; }
            throw new Exception(message);
        }
        static byte[] Drawing(int width, int height, int cx) => Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1032\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n0\nLWPOLYLINE\n8\nMODEL\n90\n4\n70\n1\n10\n0\n20\n0\n10\n{width}\n20\n0\n10\n{width}\n20\n{height}\n10\n0\n20\n{height}\n0\nCIRCLE\n8\nMODEL\n10\n{cx}\n20\n10\n40\n3\n0\nENDSEC\n0\nEOF\n"));
        var tall = Drawing(55, 100, 12);
        var shortPart = Drawing(40, 45, 15);
        var sourceCopies = new[] { tall.ToArray(), shortPart.ToArray() };
        DxfScreenRecipeSelection[] inputs = [
            new("Высокая.dxf", tall, 1, true),
            new("Малая.dxf", shortPart, 2),
        ];
        var (recipe, original) = DxfScreenRecipeCodec.Capture(inputs, new(108, 110), 0.02, 4, true);
        var json = DxfScreenRecipeCodec.Serialize(recipe);
        var text = Encoding.UTF8.GetString(json);
        var decoded = DxfScreenRecipeCodec.Deserialize(json);
        Ensure(decoded.WidthMm == 108 && decoded.HeightMm == 110 && decoded.ToleranceMm == 0.02 &&
            decoded.ClearanceMm == 4 && decoded.AllowQuarterTurn &&
            decoded.Sources.SequenceEqual(recipe.Sources) && decoded.Sources[0].KeepSourceOrientation &&
            decoded.Sources[1].Quantity == 2 &&
            !text.Contains("LWPOLYLINE", StringComparison.Ordinal) &&
            !text.Contains("ENTITIES", StringComparison.Ordinal),
            "Recipe retains only explicitly confirmed settings and source identifiers.");
        var preview = DxfScreenRecipeCodec.Replay(decoded, [shortPart, tall]);
        Ensure(original.CopyLayout != null && preview.CopyLayout != null &&
            preview.CopyLayout.Copies.SequenceEqual(original.CopyLayout.Copies) &&
            preview.CopyLayout.Copies.Select(c => c.SourceNumber).SequenceEqual([1, 2, 2]) &&
            preview.Frames.Count == 6 && !preview.CanStartMachine &&
            preview.Frames.Zip(original.Frames).All(pair =>
                pair.First.CopyNumber == pair.Second.CopyNumber && pair.First.Depth == pair.Second.Depth &&
                pair.First.ParentIndex == pair.Second.ParentIndex && pair.First.Polyline.SequenceEqual(pair.Second.Polyline)),
            "Out-of-order selection repeats the exact screen layout, holes and source identities.");
        var temporary = tall.ToArray();
        var verified = DxfScreenRecipeCodec.PrepareReplay(decoded, [shortPart, temporary]);
        Array.Clear(temporary); // comparing uses only the snapshot that passed verification
        var larger = verified.Compare(new(160, 130));
        var smaller = verified.Compare(new(70, 60));
        Ensure(larger.CopyLayout is { MarginAndGapMm: 4 } alternative &&
            alternative.Copies.Select(c => c.SourceNumber).SequenceEqual([1, 2, 2]) &&
            !alternative.Copies[0].QuarterTurn && larger.Frames.Count == 6 &&
            Math.Abs(larger.NetAreaMm2 - original.NetAreaMm2) < 1e-10 &&
            larger.SheetMetrics!.PartAreaPercent < original.SheetMetrics!.PartAreaPercent &&
            smaller.CopyLayout is null && smaller.Frames.Count == 0 && !smaller.IsReadyForDisplay &&
            !larger.CanStartMachine && DxfScreenRecipeCodec.Serialize(decoded).SequenceEqual(json),
            "An alternate sheet changed the verified settings, retained invalid placements, or used altered bytes.");
        Refuses(() => DxfScreenRecipeCodec.PrepareReplay(decoded with { LayoutSha256 = new('0', 64) }, [shortPart, tall]),
            "Alternate sheet comparison was exposed before verifying the baseline.");
        Console.WriteLine("DXF verified recipe sheet comparison PASS: fixed sources, count and gap, fit and complete refusal");
        var baselineSheet = new Sheet(160, 130);
        var bestSheet = new Sheet(108, 110);
        var narrowSheet = new Sheet(70, 60);
        var comparison = new DxfScreenSheetComparison(baselineSheet, larger);
        comparison.Record(narrowSheet, smaller);
        comparison.Record(bestSheet, original);
        comparison.Record(bestSheet, original);
        comparison.Record(baselineSheet, larger);
        Ensure(comparison.Count == 2 && comparison.SmallestComplete() == bestSheet &&
            comparison.Descriptions.Any(s => s.Contains("70 × 60 мм. Раскладка отклонена.")) &&
            !comparison.CanCheck(new Sheet(double.NaN, 130)),
            "Comparison counted duplicates or suggested a refused or invalid sheet.");
        var justOne = original.CopyLayout! with { Copies = original.CopyLayout.Copies.Take(1).ToArray() };
        comparison.Record(bestSheet, original with { CopyLayout = justOne });
        Ensure(comparison.SmallestComplete() == baselineSheet, "A partial placement won the comparison.");
        for (var n = 0; n < DxfScreenSheetComparison.MaxAlternatives - 2; n++)
            comparison.Record(new Sheet(50 + n, 60), smaller);
        Ensure(comparison.Count == 8 && !comparison.CanCheck(new Sheet(90, 60)) && comparison.CanCheck(bestSheet),
            "Comparison limit blocked a refresh or admitted an unchecked ninth size.");
        var tied = new DxfScreenSheetComparison(new Sheet(130, 160), verified.Compare(new Sheet(130, 160)));
        tied.Record(baselineSheet, larger);
        Ensure(tied.SmallestComplete() == new Sheet(130, 160), "Equal areas did not resolve by width then height.");
        comparison.Clear();
        Ensure(comparison.Count == 0 && comparison.SmallestComplete() == baselineSheet &&
            DxfScreenRecipeCodec.Serialize(decoded).SequenceEqual(json), "Clearing alternatives changed the baseline.");
        Console.WriteLine("DXF sheet comparison set PASS: complete fit only, duplicates, limit and reset");
        var modified = shortPart.Concat(new byte[] { (byte)'\n' }).ToArray();
        Refuses(() => DxfScreenRecipeCodec.Replay(decoded, [tall, modified]),
            "A byte-different DXF was accepted.");
        Refuses(() => DxfScreenRecipeCodec.Replay(decoded, [tall, tall]),
            "A duplicated selection substituted for a different source.");
        Refuses(() => DxfScreenRecipeCodec.Replay(decoded with { LayoutSha256 = new('0', 64) }, [shortPart, tall]),
            "A changed layout fingerprint was accepted.");
        Refuses(() => DxfScreenRecipeCodec.Replay(decoded with { ClearanceMm = 3 }, [shortPart, tall]),
            "Changed placements were silently accepted.");
        Refuses(() => DxfScreenRecipeCodec.Capture(inputs, new(106, 110), 0.02, 4, false),
            "An incomplete layout was captured.");
        Refuses(() => DxfScreenRecipeCodec.Capture([inputs[0] with { Name = "../lost.dxf" }, inputs[1]],
            new(108, 110), 0.02, 4, true), "A filename containing a path was retained.");
        Refuses(() => DxfScreenRecipeCodec.Deserialize(Encoding.UTF8.GetBytes(text.Replace(
            "\"version\": 1,", "\"version\": 1, \"version\": 1,"))), "Duplicate JSON member accepted.");
        Refuses(() => DxfScreenRecipeCodec.Deserialize(Encoding.UTF8.GetBytes(text.Replace(
            "\"version\": 1,", "\"version\": 2,"))), "Unknown recipe version accepted.");
        Refuses(() => DxfScreenRecipeCodec.Deserialize(Encoding.UTF8.GetBytes(text.Replace(
            "\"version\": 1,", "\"version\": 1, \"unknown\": 1,"))), "Unknown JSON member accepted.");
        Refuses(() => DxfScreenRecipeCodec.Deserialize(Encoding.UTF8.GetBytes(text.Replace(
            "\"clearanceMm\": 4,", ""))), "Missing required JSON member accepted.");
        Refuses(() => DxfScreenRecipeCodec.Deserialize(new byte[DxfScreenRecipeCodec.MaxRecipeBytes + 1]),
            "Oversize recipe accepted.");
        Ensure(tall.SequenceEqual(sourceCopies[0]) && shortPart.SequenceEqual(sourceCopies[1]),
            "Recipe capture or replay changed supplied source bytes.");
        var folder = Path.Combine(Path.GetTempPath(), $"aicutpro-recipe-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "recipe.json");
            var stalePath = Path.Combine(folder, "stale.json");
            var checks = 0;
            void RejectStale()
            {
                if (++checks > 1) throw new FormatException("Screen changed during save.");
            }
            Refuses(() => DxfScreenRecipeCodec.SaveNewAsync(stalePath, recipe, RejectStale).GetAwaiter().GetResult(),
                "Stale screen settings were published.");
            Ensure(!File.Exists(stalePath) && !Directory.EnumerateFiles(folder).Any(),
                "A refused save leaked a staging or destination file.");
            DxfScreenRecipeCodec.SaveNewAsync(path, recipe).GetAwaiter().GetResult();
            var otherRecipe = DxfScreenRecipeCodec.Capture(inputs, new(160, 130), 0.02, 4, true).Recipe;
            var contested = Path.Combine(folder, "contested.json");
            using (var finish = new Barrier(2))
            {
                async Task<DxfScreenRecipe?> WriteAtSameTime(DxfScreenRecipe item)
                {
                    var checks = 0;
                    try
                    {
                        await DxfScreenRecipeCodec.SaveNewAsync(contested, item, () =>
                        {
                            if (++checks == 2 && !finish.SignalAndWait(TimeSpan.FromSeconds(15)))
                                throw new TimeoutException("Two recipes did not reach publication.");
                        });
                        return item;
                    }
                    catch (IOException) { return null; }
                }
                var completed = Task.WhenAll(Task.Run(() => WriteAtSameTime(recipe)),
                    Task.Run(() => WriteAtSameTime(otherRecipe))).GetAwaiter().GetResult();
                Ensure(File.ReadAllBytes(contested).SequenceEqual(DxfScreenRecipeCodec.Serialize(
                    completed.OfType<DxfScreenRecipe>().Single())), "One exact recipe must win without replacement.");
                File.Delete(contested);
            }
            Console.WriteLine("Concurrent screen recipe publication PASS: one complete winner and no replacement");
            try
            {
                DxfScreenRecipeCodec.SaveNewAsync(path, recipe with { ClearanceMm = 5 }).GetAwaiter().GetResult();
                throw new Exception("Existing recipe was overwritten.");
            }
            catch (IOException) { }
            Ensure(File.ReadAllBytes(path).SequenceEqual(json) && Directory.EnumerateFiles(folder).Count() == 1,
                "The saved recipe was changed or an extra file was left behind.");
            var project = CutProject.CreateDefault() with { ScreenLayoutRecipe = recipe };
            var projectText = CutProjectSerializer.Serialize(project);
            var projectPath = Path.Combine(folder, "project.json");
            var archive = new CutProjectArchive(Path.Combine(folder, "archive"));
            CutProjectFile.Save(projectPath, project);
            var loaded = CutProjectSerializer.Deserialize(File.ReadAllText(projectPath));
            var first = archive.Save(project);
            var second = archive.Save(project with { ScreenLayoutRecipe = null });
            var restored = archive.Open(first.Id).ScreenLayoutRecipe;
            Ensure(loaded.ScreenLayoutRecipe is { } embedded && restored is not null &&
                DxfScreenRecipeCodec.Serialize(embedded).SequenceEqual(json) &&
                DxfScreenRecipeCodec.Serialize(restored).SequenceEqual(json) &&
                !DxfScreenRecipeCodec.Replay(restored, [shortPart, tall]).CanStartMachine &&
                archive.Open(second.Id).ScreenLayoutRecipe is null &&
                CutProjectSerializer.Deserialize(CutProjectSerializer.Serialize(CutProject.CreateDefault()))
                    .ScreenLayoutRecipe is null,
                "Linked recipe did not round-trip through project JSON and independent archive snapshots.");
            Refuses(() => CutProjectSerializer.Deserialize(projectText.Replace(
                "\"version\": 1,", "\"version\": 1, \"path\": \"ignored.dxf\",")),
                "Embedded recipe accepted an external path.");
            Refuses(() => CutProjectSerializer.Deserialize(projectText.Replace(
                "\"clearanceMm\": 4,", "")), "Embedded recipe accepted missing settings.");
            Refuses(() => CutProjectSerializer.Deserialize(projectText.Replace(
                "\"version\": 1,", "\"version\": 1," + new string(' ', DxfScreenRecipeCodec.MaxRecipeBytes))),
                "Embedded recipe accepted more than 32 KiB.");
            Console.WriteLine("Project screen recipe PASS: exact JSON and archive, old projects, strict embedded scope");
            Console.WriteLine("DXF screen recipe file PASS: bounded JSON, stale save refused, no overwrite or temp");
        }
        finally { Directory.Delete(folder, recursive: true); }
        Console.WriteLine("DXF screen recipe PASS: reordered exact sources, repeated layout, strict JSON and atomic refusal");
    }
}
