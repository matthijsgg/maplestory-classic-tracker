using System.Text.Json;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

// Offline helper for developing the screen readers. It only reads local image files.
//
//   inspect <image> [--ocr] [--glyphs] [--templates <file.json>]
//       Shows what the status-bar finder and reader see in a screenshot.
//   build <manifest.json> <out.json>
//       Builds digit templates from screenshots whose status-bar text is known.
//       Manifest: [{ "image": "path", "hp": "[332/562]", "mp": "[540/838]", "exp": "23,785[69.30%]" }]
//       Each string must list exactly the characters the reader cuts out of that field (labels included,
//       when they are white). Use "inspect --glyphs" to see them.

if (args.Length < 2)
{
    Console.WriteLine("usage: inspect <image> [--ocr] [--glyphs] [--templates f.json] | build <manifest.json> <out.json>");
    return 1;
}

var finder = new TextFinder();
Console.WriteLine($"OCR language: {finder.Language}");

switch (args[0])
{
    case "inspect":
    {
        var classifier = args.SkipWhile(a => a != "--templates").Skip(1).FirstOrDefault() is { } tpl
            ? new GlyphClassifier(JsonSerializer.Deserialize<List<GlyphTemplate>>(File.ReadAllText(tpl))!)
            : GlyphClassifier.LoadDefault();
        Console.WriteLine($"templates: {classifier.Templates.Count}");
        var frame = await Frame.LoadAsync(args[1]);
        var lines = await finder.ReadAsync(frame);
        if (args.Contains("--ocr"))
            foreach (var l in lines) Console.WriteLine($"  ocr [{l.Box.X},{l.Box.Y} {l.Box.Width}x{l.Box.Height}] {l.Text}");

        var layout = await StatusBarReader.FindAsync(finder, frame, lines);
        if (layout is null)
        {
            Console.WriteLine("status bar: not found");
            return 2;
        }
        Console.WriteLine($"layout: {layout}");
        var reader = new StatusBarReader(classifier);
        var reading = reader.Read(frame, layout);
        Console.WriteLine($"reading: {reading}");

        if (args.Contains("--glyphs"))
            foreach (var (name, rect) in new[] { ("hp", layout.Hp), ("mp", layout.Mp), ("exp", (PixelRect?)layout.Exp) })
            {
                if (rect is not { } r) continue;
                var glyphs = GlyphSegmenter.Segment(InkMask.LightText(frame, r, maxSaturation: 255));
                var feats = GlyphFeatureExtractor.Extract(glyphs);
                Console.WriteLine($"--- {name}: {glyphs.Count} glyphs");
                for (var i = 0; i < glyphs.Count; i++)
                {
                    var (ch, d) = classifier.Classify(feats[i]);
                    Console.WriteLine($"#{i} x={glyphs[i].Left} {glyphs[i].Width}x{glyphs[i].Height} relH={feats[i].RelHeight:0.00} relTop={feats[i].RelTop:0.00} -> '{ch}' d={(d > 9 ? 9 : d):0.000}");
                    if (args.Contains("--art")) Console.Write(glyphs[i]);
                }
            }
        return 0;
    }

    case "build":
    {
        var manifest = JsonSerializer.Deserialize<List<Dictionary<string, string>>>(File.ReadAllText(args[1]))!;
        var all = new List<GlyphTemplate>();
        var ok = true;
        foreach (var entry in manifest)
        {
            var frame = await Frame.LoadAsync(entry["image"]);
            var layout = await StatusBarReader.FindAsync(finder, frame, await finder.ReadAsync(frame));
            if (layout is null)
            {
                Console.WriteLine($"{entry["image"]}: status bar not found");
                ok = false;
                continue;
            }
            foreach (var (name, rect) in new[] { ("hp", layout.Hp), ("mp", layout.Mp), ("exp", (PixelRect?)layout.Exp) })
            {
                if (!entry.TryGetValue(name, out var expected) || rect is not { } r) continue;
                var glyphs = GlyphSegmenter.Segment(InkMask.LightText(frame, r, maxSaturation: 255));
                var built = GlyphClassifier.BuildTemplates(glyphs, expected,
                    $"{Path.GetFileName(entry["image"])}:{name}");
                if (built is null)
                {
                    Console.WriteLine($"{entry["image"]} {name}: {glyphs.Count} glyphs, expected '{expected}' " +
                                      $"({expected.Count(c => !char.IsWhiteSpace(c))})");
                    ok = false;
                    continue;
                }
                all.AddRange(built);
                Console.WriteLine($"{Path.GetFileName(entry["image"])} {name}: +{built.Count}");
            }
        }
        File.WriteAllText(args[2], JsonSerializer.Serialize(all));
        Console.WriteLine($"wrote {all.Count} templates ({string.Concat(all.Select(t => t.Char).Distinct().Order())}) to {args[2]}");
        return ok ? 0 : 3;
    }

    case "read":
    {
        // Runs every reader on one screenshot, as the app would on one frame.
        var frame = await Frame.LoadAsync(args[1]);
        var lines = await finder.ReadAsync(frame);
        var layout = await StatusBarReader.FindAsync(finder, frame, lines);
        var status = layout is null ? null : new StatusBarReader(GlyphClassifier.LoadDefault()).Read(frame, layout);
        Console.WriteLine($"status:  {(status is null ? "not found" : $"EXP {status.Exp} [{status.ExpPercent}%]  HP {status.Hp}/{status.HpMax}  MP {status.Mp}/{status.MpMax}")}");

        var title = await MinimapReader.FindTitleAsync(finder, frame, lines);
        var map = title is null ? null : await new MinimapReader(finder).ReadAsync(frame, title);
        Console.WriteLine($"minimap: {(title is null ? "title not found" : map is null ? $"title at {title.Box.X},{title.Box.Y}, no name shown" : $"{map.Value.Region} / {map.Value.Map}")}");

        var parser = new MapleTracker.Core.Parsing.PickupLogParser();
        var pickups = await new PickupLogReader(finder, parser).ReadAsync(frame, layout, DateTimeOffset.UtcNow);
        Console.WriteLine($"pickups: {pickups.Count}");
        foreach (var p in pickups) Console.WriteLine($"  {p}  =>  {parser.Parse(p)}");

        var label = InventoryMesoReader.FindLabel(lines);
        var mesos = label is null ? null : await new InventoryMesoReader(finder).ReadAsync(frame, label);
        Console.WriteLine($"mesos:   {(label is null ? "inventory label not found" : mesos?.ToString() ?? "label found, number unreadable")}");
        return 0;
    }

    default:
        Console.WriteLine($"unknown command {args[0]}");
        return 1;
}
