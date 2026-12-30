using System.Text.Json;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

// Offline helper for developing the screen readers. It only reads local image files.
//
//   inspect <image> [--ocr] [--glyphs] [--templates <file.json>]
//       Shows what the status-bar finder and reader see in a screenshot.
//   pickup-lines <image> [--art]
//       Shows the pickup log lines the glyph reader finds, and how it reads them.
//   build-pickup <manifest.json> <out.json> [--no-synth]
//       Builds pickup-font templates. Manifest: [{ "image": "path", "lines": ["You received EXP (+26)", ...] }]
//       Adds templates for every letter and digit drawn in the log's font (Arial 12px, see PickupSynth).
//   synth-read "<line>" ["<line>" ...]
//       Draws lines in the pickup log's font over several backgrounds and shows how they read.
//   replay <recording folder> [--list] [--sheet <out prefix>] [--draft-truth] [--write-baseline]
//       Replays a pickup-log recording (tray menu "Record pickup log") with the current reader and tracker and
//       scores it against the folder's truth.json. --list prints every read that changed and what it counted;
//       --sheet draws the bottom rows of those reads into numbered PNG pages, for writing truth.json;
//       --draft-truth writes the replay's count as a draft truth.json (when there is none) to correct by hand;
//       --write-baseline stores the current score in truth.json, which the replay test then holds it to.
//   looks <recording folder>
//       Whether a recording kept the looks between reads, how often they came and the longest gaps (see Looks.cs).
//   lines [--save <file>] [--against <file>] [--sheets <prefix>]
//       Reads the pickup log of every diag frame in samples/ as the tracker does and scores it against the
//       frames' pickup-truth.json (see Lines.cs); --against lists the rows that read differently than a --save.
//   score [--margin <m>] [--no-recordings]
//       Scores the glyph reader, to compare a change with what it replaces (see Score.cs): the live glyphs in the
//       font files, each read without its own screenshot's templates; the manifest's lines in samples/ at 1366Ã—768
//       and stretched as in the 1920Ã—1080 mode; and every recording in samples/user/recordings with a truth.json.
//       --margin sets the pickup font's minimum margin (default: the app's).
//   quickslots <frame.png ...> [--art] [--window WxH] [--icons <maplestory-io item folder>]
//       Finds and reads the quick slot panel in saved frames: label width, count, and the item named from its icon.
//       --window reads the way the tracker does when the game window had that size (stretched).
//   stretch <screenshot.png> [--window w,h] [--client x,y] [--save <out.png>]
//       Whether the game's stretch can be undone exactly in a raw screenshot, as the app decides it: what each picture
//       size leaves over (grey levels) and the choice. Also which display setting it shows (UI Size Default or Ideal, the
//       filter) and what says so: 2x2 blocks, at which size the level is found, the white share around the labels. The screenshot may have the title bar and borders on it (Alt+PrtSc).
//       --window: the size of the game's picture area on screen; without it, the largest usual size that fits.
//       --client: where that area starts in the screenshot; without it, looked for. --save: the picture as the app reads it.
//   stretch-fit <sharp.png> <stretched.png> x,y,w,h [...] [--scan]
//       Which window size a stretched frame came from: blurs areas of a sharp 1366×768 frame for each size and
//       compares them with the stretched one (use areas that never change, like the HUD buttons).
//   party-names <screenshot.png> [<another.png> ...] [--art] [--zoom <out.png>] [--area x,y,w,h] [--averaged-from WxH]
//       The party panel's rows: where each name was looked for, its colour and fingerprint, and which fingerprints are the same.
//       Screenshots are of the game window, uncropped. --zoom saves the rows enlarged, --art draws the letters as text.
//       THE OUTPUT SHOWS PLAYERS' NAMES: keep it on this PC. See PartyNames.cs.
//   character <frame.png ...> [--out <folder>] [--sheet <out.png>]
//       Finds the character's name in the status bar and its name tag in each frame, and cuts the character out of all of them
//       together (see CharacterCutout). --out saves the cut-out, --sheet the copies it was made from.
//       THE OUTPUT SHOWS THE CHARACTER AND ITS NAME: keep it on this PC. See Characters.cs.
//   jobs <frame.png | folder ...>
//       Reads the job in the status bar of each frame as the tracker does: one line per frame with the job's key, or null and why, and
//       what the OCR read on the job's line (never the name under it). Then the count per result. See Jobs.cs.
//   character-synth <folder> [--places n] [--stretched] [--seed n] [--out <folder>]
//       Pastes character sprites from <folder> (name-stand1N.png, feet in the middle: maplestory.io's renderMode=FeetCenter) on its map
//       pictures (map*.png) at random places with a made-up name tag, and cuts them out (see CharacterSynth.cs). Keep the pictures local.
//   build <manifest.json> <out.json>
//       Builds digit templates from screenshots whose status-bar text is known.
//       Manifest: [{ "image": "path", "hp": "[332/562]", "mp": "[540/838]", "exp": "23,785[69.30%]" }]
//       Each string must list exactly the characters the reader cuts out of that field (labels included,
//       when they are white). Use "inspect --glyphs" to see them.

if (args.Length < 2 && args.FirstOrDefault() is not ("score" or "lines" or "typeface" or "words" or "items-fetch" or "names"))
{
    Console.WriteLine("usage: inspect <image> [--ocr] [--glyphs] [--templates f.json] | build <manifest.json> <out.json>");
    return 1;
}

// Experiments with the ink mask's fade scaling (see InkMask.ShadowedText), for any command.
if (args.SkipWhile(a => a != "--min-fade").Skip(1).FirstOrDefault() is { } minFadeArg)
    MapleTracker.Vision.Glyphs.InkMask.MinFade = double.Parse(minFadeArg, System.Globalization.CultureInfo.InvariantCulture);

// Needs Windows OCR only for recordings: it makes its own engine, only when there are recordings to replay.
Sentences.Configure(args);
if (args[0] == "score") return await Score.RunAsync(args);
if (args[0] == "lines") return await Lines.RunAsync(args);
if (args[0] == "truth-add") return Lines.AddTruth(args);
if (args[0] == "words-probe") return await Words.ProbeAsync(args);
if (args[0] == "typeface") return Words.Typeface(args);
if (args[0] == "words") return await Words.RunAsync(args);
if (args[0] == "words-show") return await Words.ShowAsync(args);
if (args[0] == "items-fetch") return await ItemNames.FetchAsync();
if (args[0] == "fade") return await Fade.RunAsync(args);
if (args[0] == "looks") return Looks.Run(args);
if (args[0] == "party-names") return await PartyNames.RunAsync(args);
if (args[0] == "character-synth") return await CharacterSynth.RunAsync(args);

// --lang nl-NL: use that installed OCR language instead of the one the app would pick.
var finder = new TextFinder(args.SkipWhile(a => a != "--lang").Skip(1).FirstOrDefault());
Console.WriteLine($"OCR language: {finder.Language}");

if (args[0] == "character") return await Characters.RunAsync(args, finder);
if (args[0] == "jobs") return await Jobs.RunAsync(args, finder);

switch (args[0])
{
    case "inspect":
    {
        var classifier = args.SkipWhile(a => a != "--templates").Skip(1).FirstOrDefault() is { } tpl
            ? new GlyphClassifier(JsonSerializer.Deserialize<List<GlyphTemplate>>(File.ReadAllText(tpl))!)
            : GlyphClassifier.LoadDefault();
        Console.WriteLine($"templates: {classifier.Templates.Count}");
        var frame = StretchCheck.AsRead(await Frame.LoadAsync(args[1])); // as the app sees it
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
        var frame = StretchCheck.AsRead(await Frame.LoadAsync(args[1])); // as the app sees it
        var lines = await finder.ReadAsync(frame);
        var layout = await StatusBarReader.FindAsync(finder, frame, lines);
        var status = layout is null ? null : new StatusBarReader(GlyphClassifier.LoadDefault()).Read(frame, layout);
        Console.WriteLine($"status:  {(status is null ? "not found" : $"EXP {status.Exp} [{status.ExpPercent}%]  HP {status.Hp}/{status.HpMax}  MP {status.Mp}/{status.MpMax}")}");
        Console.WriteLine($"level:   {(status?.Level is { } lv ? $"{lv.Level?.ToString() ?? "unknown"} (read '{lv.Raw}')" : "boxes not found")}");

        var title = await MinimapReader.FindTitleAsync(finder, frame, lines);
        var map = title is null ? null : await new MinimapReader(finder).ReadAsync(frame, title);
        Console.WriteLine($"minimap: {(title is null ? "title not found" : map is null ? $"title at {title.Box.X},{title.Box.Y}, no name shown" : $"{map.Value.Region} / {map.Value.Map}")}");

        var parser = new MapleTracker.Core.Parsing.PickupLogParser();
        var pickups = await new PickupLogReader(finder, parser).ReadAsync(frame, layout, DateTimeOffset.UtcNow);
        Console.WriteLine($"pickups: {pickups.Count}");
        foreach (var p in pickups) Console.WriteLine($"  row {p.Row}: {p.Text}  =>  {parser.Parse(p.Text)}");

        var label = await InventoryMesoReader.FindLabelAsync(finder, frame, lines);
        var mesos = label is null ? null : await new InventoryMesoReader(finder).ReadAsync(frame, label);
        Console.WriteLine($"mesos:   {(label is null ? "inventory label not found" : mesos?.ToString() ?? "label found, number unreadable")}");
        return 0;
    }

    case "pickup-lines":
    {
        // The pickup log lines the glyph reader cuts out of a screenshot, and how it reads them.
        var frame = StretchCheck.AsRead(await Frame.LoadAsync(args[1])); // as the app sees it
        var classifier = GlyphClassifier.LoadPickupFont();
        Console.WriteLine($"pickup templates: {classifier.Templates.Count}");
        foreach (var line in ShadowTextLines.Find(frame, PickupArea(frame), ShadowTextLines.DefaultGridPhase(frame.Height)))
        {
            Console.WriteLine($"[{line.Box.X},{line.Box.Y} {line.Box.Width}x{line.Box.Height}] {line.Glyphs.Count} glyphs: {line.Read(classifier)}");
            if (args.Contains("--dist"))
                Console.WriteLine("   " + string.Join(" ", line.Features.Select(f => classifier.Classify(f)).Select(c => $"{c.Char}:{Math.Min(c.Distance, 9):0.00}")));
            if (args.Contains("--boxes"))
                Console.WriteLine("   " + string.Join(" ", line.Glyphs.Select((g, i) => $"{(line.SpaceBefore[i] ? "| " : "")}{g.Left}+{g.Width}x{g.Height}@{g.Top}")));
            if (args.Contains("--art"))
                foreach (var g in line.Glyphs) Console.Write(g + "\n");
        }
        return 0;
    }

    case "synth-read":
    {
        // Draws lines in the pickup log's font over several backgrounds and reads them back.
        foreach (var line in PickupSynth.ReadBack(args.Skip(1), GlyphClassifier.LoadPickupFont()))
            Console.WriteLine(line);
        return 0;
    }

    case "build-pickup":
    {
        // Manifest: [{ "image": "path", "lines": ["You received EXP (+26)", ...] }], lines top to bottom.
        // Found lines whose glyph count doesn't match the next expected line are skipped (scenery).
        var manifest = JsonSerializer.Deserialize<List<PickupSample>>(File.ReadAllText(args[1]),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var all = new List<GlyphTemplate>();
        var ok = true;
        foreach (var entry in manifest)
        {
            var frame = StretchCheck.AsRead(await Frame.LoadAsync(entry.Image));
            var found = ShadowTextLines.Find(frame, PickupArea(frame), ShadowTextLines.DefaultGridPhase(frame.Height));
            var next = 0;
            foreach (var expected in entry.Lines)
            {
                var count = expected.Count(c => !char.IsWhiteSpace(c));
                while (next < found.Count && found[next].Glyphs.Count != count) next++;
                if (next == found.Count)
                {
                    Console.WriteLine($"{Path.GetFileName(entry.Image)}: no line with {count} glyphs for '{expected}' " +
                                      $"(found: {string.Join(", ", found.Select(f => f.Glyphs.Count))})");
                    ok = false;
                    break;
                }
                var built = GlyphClassifier.BuildTemplates(found[next].Features, expected,
                    $"{Path.GetFileName(entry.Image)}:{found[next].Box.Y}")!;
                all.AddRange(built);
                Console.WriteLine($"{Path.GetFileName(entry.Image)} y={found[next].Box.Y}: +{built.Count}  {expected}");
                next++;
            }
        }
        // Every other character, drawn in the log's font (see PickupSynth). Check first that the drawn font
        // reads the live glyphs: each live template, classified with the synthetic ones only.
        var synth = PickupSynth.Templates(Console.WriteLine);
        var synthFont = new GlyphClassifier(synth, maxDistance: 0.13,
            separatorMaxRelHeight: GlyphClassifier.PickupSeparatorMaxRelHeight, smallHigh: '\'');
        var checks = all.Select(t => (t.Char, Read: synthFont.Classify(new GlyphFeatures(t.Grid, t.Aspect, t.RelHeight, t.RelTop)).Char, t.Source)).ToList();
        var wrong = checks.Where(c => c.Read != c.Char && c.Read != '?').ToList();
        Console.WriteLine($"live glyphs read with the drawn font: {checks.Count(c => c.Read == c.Char)} right, " +
                          $"{checks.Count(c => c.Read == '?')} unknown, {wrong.Count} wrong");
        foreach (var w in wrong.GroupBy(w => (w.Char, w.Read)).OrderByDescending(g => g.Count()))
            Console.WriteLine($"   '{w.Key.Char}' read as '{w.Key.Read}' x{w.Count()} ({w.First().Source})");
        if (!args.Contains("--no-synth")) all.AddRange(synth);

        File.WriteAllText(args[2], JsonSerializer.Serialize(all));
        Console.WriteLine($"wrote {all.Count} templates ({string.Concat(all.Select(t => t.Char).Distinct().Order())}) to {args[2]}");
        return ok ? 0 : 3;
    }

    case "replay":
    {
        // A pickup-log recording (tray menu "Record pickup log"), replayed with the current reader and tracker.
        var dir = args[1];
        var result = await MapleTracker.Vision.Diagnostics.PickupReplay.RunAsync(dir, ocr: finder,
            keepCrops: args.Contains("--sheet"), stretch: Sentences.Stretch(args), itemNames: Sentences.Names(args));
        string? previous = null;
        foreach (var s in result.Steps)
        {
            var text = string.Join(" | ", s.Lines.Select(l => $"{l.Row}:{l.Text}" + (args.Contains("--strength") && l.Strength is { } st ? $"[{st}]" : "")));
            var counted = s.Counted.Select(MapleTracker.Core.Diagnostics.PickupScore.Describe).ToList();
            if (args.Contains("--list") && (text != previous || counted.Count > 0))
                Console.WriteLine($"#{s.Record.Index:00000} {s.Record.At:HH:mm:ss.f} {text}" +
                                  (counted.Count > 0 ? $"\n        => {string.Join(", ", counted)}" : ""));
            previous = text;
        }
        if (result.AtEnd.Count > 0)
            Console.WriteLine($"at the end: {string.Join(", ", result.AtEnd.Select(MapleTracker.Core.Diagnostics.PickupScore.Describe))}");
        var all = result.Counted;
        Console.WriteLine($"{result.Steps.Count} reads, {all.Count} counted; grid phases " +
                          string.Join(", ", result.Steps.GroupBy(s => s.Grid).Select(g => $"{g.Key}: {g.Count()}")));

        // What each read counted, to compare two versions of the reader: --save writes it, --against lists the
        // messages only one of them counted (lined up in order, so a message counted a read later is no change).
        var countedNow = result.Steps.SelectMany(s => s.Counted.Select(e =>
            (Step: s.Record.Index, Event: MapleTracker.Core.Diagnostics.PickupScore.Describe(e)))).ToList();
        if (args.SkipWhile(a => a != "--against").Skip(1).FirstOrDefault() is { } againstFile)
        {
            var before = File.ReadAllLines(againstFile).Select(l => l.Split('\t', 2))
                .Select(p => (Step: int.Parse(p[0]), Event: p[1])).ToList();
            var (gone, added) = CountedDiff(before, countedNow);
            foreach (var (step, e, sign) in gone.Select(g => (g.Step, g.Event, '-')).Concat(added.Select(a => (a.Step, a.Event, '+')))
                         .OrderBy(x => x.Step))
                Console.WriteLine($" {sign} #{step:00000} {e}   read then: " +
                                  string.Join(" | ", result.Steps.First(s => s.Record.Index >= step).Lines.Select(l => $"{l.Row}:{l.Text}")));
            Console.WriteLine($"against {Path.GetFileName(againstFile)}: {added.Count} counted only now (+), {gone.Count} only then (-)");
        }
        if (args.SkipWhile(a => a != "--save").Skip(1).FirstOrDefault() is { } saveFile)
            File.WriteAllLines(saveFile, countedNow.Select(c => $"{c.Step}\t{c.Event}"));

        var live = result.Steps.SelectMany(s => s.Record.Counted)
            .Select(MapleTracker.Core.Diagnostics.PickupScore.ParseDescription).OfType<MapleTracker.Core.Parsing.PickupEvent>().ToList();
        Console.WriteLine($"against the live count ({live.Count}): {MapleTracker.Core.Diagnostics.PickupScore.Compare(live, all)}");

        var truthFile = MapleTracker.Vision.Diagnostics.PickupRecorder.LoadTruthFile(dir);
        if (truthFile is not null)
        {
            var score = MapleTracker.Core.Diagnostics.PickupScore.Compare(
                MapleTracker.Vision.Diagnostics.PickupRecorder.LoadTruth(dir)!, all);
            Console.WriteLine($"against truth.json: {score}  (baseline: {truthFile.Baseline})");
            if (args.Contains("--write-baseline"))
            {
                MapleTracker.Vision.Diagnostics.PickupRecorder.SaveTruthFile(dir,
                    truthFile with { Baseline = new(score.Right, score.Extra) });
                Console.WriteLine("baseline written");
            }
        }
        else if (args.Contains("--draft-truth"))
        {
            // A starting point for labelling: what the replay counted. Check it against the sheet.
            MapleTracker.Vision.Diagnostics.PickupRecorder.SaveTruthFile(dir, new(
                all.Select(MapleTracker.Core.Diagnostics.PickupScore.Describe).ToList(), null,
                "DRAFT from the replay: check every message against the sheet before writing a baseline"));
            Console.WriteLine("draft truth.json written");
        }

        if (args.SkipWhile(a => a != "--sheet").Skip(1).FirstOrDefault() is { } sheetPrefix)
            foreach (var page in RecordingSheet.Draw(result.Steps, sheetPrefix))
                Console.WriteLine($"sheet: {page}");
        return 0;
    }

    case "quickslots":
    {
        // The quick slot panel in 1366×768 frames (as the tracker saves them): each slot's count, and with --art the
        // count's rows ('#' digit fill, 'o' black, '.' other).
        //   quickslots <frame.png ...> [--art] [--window WxH [--icons <maplestory-io item folder>]]
        // --window: the game window was that size (stretched): read the way the tracker then does, naming each slot
        // from its icon when --icons gives the game data's item folder.
        var windowArg = args.SkipWhile(a => a != "--window").Skip(1).FirstOrDefault()?.Split('x').Select(int.Parse).ToArray();
        var stretch = windowArg is null ? null : StretchModel.For(windowArg[0], windowArg[1], 1366, 768);
        var iconDir = args.SkipWhile(a => a != "--icons").Skip(1).FirstOrDefault();
        var icons = new List<SlotIcon>();
        if (iconDir is not null)
            foreach (var json in Directory.EnumerateFiles(iconDir, "*.json"))
                if (MapleTracker.Core.GameData.GameDataJson.Item(await File.ReadAllTextAsync(json)) is { Icon: { } png } item &&
                    await Frame.FromPngAsync(png) is { } image)
                    icons.Add(new SlotIcon(item.Name, image));
        var options = new HashSet<string> { "--window", "--icons" };
        foreach (var file in args.Skip(1).Where((a, i) => !a.StartsWith("--") && !options.Contains(args[i])))
        {
            var frame = await Frame.LoadAsync(file);
            var panel = QuickSlotReader.Find(frame, stretched: stretch is not null);
            Console.WriteLine($"{Path.GetFileName(file)} {frame.Width}x{frame.Height}: " +
                              (panel is null ? "no panel" : $"panel {panel.Bounds}, {panel.Slots.Count} slots"));
            if (panel is null) continue;
            var names = new Dictionary<string, SlotIconMatch>();
            Func<QuickSlotReading, SlotIconMatch?>? name = icons.Count == 0 ? null
                : r => names[r.Slot.Key] = QuickSlotIconMatcher.Match(r, icons, stretched: stretch is not null);
            foreach (var r in QuickSlotReader.Read(frame.Crop(panel.Bounds), panel, stretch, name))
            {
                if (name is not null && !names.ContainsKey(r.Slot.Key)) name(r);
                var named = names.TryGetValue(r.Slot.Key, out var m) ? $"  {m.Item ?? $"(closest {m.Closest})"} {m.Score:0.0}/{m.Second:0.0}" : "";
                var fit = "";
                if (stretch is not null)
                {
                    // The count again, with the closest icon behind it (named or not): how well it fits, and its margin.
                    (Frame, (int, int))? behind = m is { Icon: { } img } ? (img, m.At) : null;
                    var c = StretchedCountReader.Read(frame.Crop(panel.Bounds), r.Slot.Box.X - panel.Bounds.X, r.Slot.Box.Y - panel.Bounds.Y,
                        panel.Bounds.X, panel.Bounds.Y, stretch, behind);
                    fit = $"  [closest icon behind: '{c.Text}' error {c.Error:0.0} margin {c.Margin:0.00}]";
                }
                Console.WriteLine($"  {r.Slot.Key} at {r.Slot.Box.X},{r.Slot.Box.Y} label<{QuickSlotReader.LabelRight(frame, r.Slot.Box.X, r.Slot.Box.Y)}: '{r.CountText}' -> {r.Count?.ToString() ?? "-"}{named}{fit}");
                if (!args.Contains("--art")) continue;
                foreach (var row in QuickSlotReader.CountArt(frame, r.Slot.Box.X, r.Slot.Box.Y))
                    Console.WriteLine($"      {row}");
            }
        }
        return 0;
    }

    case "stretch":
        return await StretchCheck.RunAsync(args);

    case "stretch-fit":
    {
        // Which window size a stretched frame came from: blurs an area of a sharp 1366×768 frame with the stretch
        // model for each window size and compares it with the same area of the stretched (shrunk) frame.
        //   stretch-fit <sharp.png> <stretched.png> x,y,w,h [x,y,w,h ...]
        var sharp = await Frame.LoadAsync(args[1]);
        var blurred = await Frame.LoadAsync(args[2]);
        var areas = args.Skip(3).Where(a => !a.StartsWith("--")).Select(a => a.Split(',').Select(int.Parse).ToArray())
            .Select(v => new PixelRect(v[0], v[1], v[2], v[3])).ToList();
        (float, float, float) Drawn(int x, int y)
        {
            var (b, g, r) = sharp.Pixel(Math.Clamp(x, 0, sharp.Width - 1), Math.Clamp(y, 0, sharp.Height - 1));
            return (b, g, r);
        }
        var sizes = new (int W, int H)[]
        {
            (1366, 768), (1440, 810), (1536, 864), (1600, 900), (1680, 945), (1707, 960), (1760, 990), (1792, 1008),
            (1920, 1080), (2048, 1152), (2133, 1200), (2304, 1296), (2400, 1350), (2560, 1440), (2880, 1620),
            (3072, 1728), (3200, 1800), (3840, 2160),
        };
        if (args.Contains("--scan")) // every 16:9 window from 1380 to 3840 wide, best first
            sizes = Enumerable.Range(1380, 3840 - 1380 + 1)
                .SelectMany(w => new[] { -1, 0, 1 }.Select(d => (w, (int)Math.Round(w * 9 / 16.0) + d))).ToArray();
        var results = new List<(int W, int H, double Error)>();
        foreach (var (w, h) in sizes)
        {
            var model = new StretchModel((double)w / 1366, (double)h / 768);
            double error = 0;
            var n = 0;
            foreach (var area in areas)
            {
                var px = model.Blur(area, Drawn);
                for (var j = 0; j < area.Height; j++)
                for (var i = 0; i < area.Width; i++)
                {
                    var (b, g, r) = blurred.Pixel(area.X + i, area.Y + j);
                    var o = (j * area.Width + i) * 3;
                    error += Math.Abs(px[o] - b) + Math.Abs(px[o + 1] - g) + Math.Abs(px[o + 2] - r);
                    n += 3;
                }
            }
            results.Add((w, h, error / n));
        }
        foreach (var (w, h, e) in args.Contains("--scan") ? results.OrderBy(r => r.Error).Take(12) : results)
            Console.WriteLine($"{w}x{h}: mean error {e:0.00}");
        return 0;
    }

    default:
        Console.WriteLine($"unknown command {args[0]}");
        return 1;
}

// The messages only one of two counts has, after lining both up in order (longest common subsequence).
static (List<(int Step, string Event)> Gone, List<(int Step, string Event)> Added) CountedDiff(
    List<(int Step, string Event)> a, List<(int Step, string Event)> b)
{
    var lcs = new int[a.Count + 1, b.Count + 1];
    for (var i = a.Count - 1; i >= 0; i--)
    for (var j = b.Count - 1; j >= 0; j--)
        lcs[i, j] = a[i].Event == b[j].Event ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
    var (gone, added) = (new List<(int, string)>(), new List<(int, string)>());
    int x = 0, y = 0;
    while (x < a.Count || y < b.Count)
    {
        if (x < a.Count && y < b.Count && a[x].Event == b[y].Event) { x++; y++; }
        else if (y < b.Count && (x == a.Count || lcs[x, y + 1] >= lcs[x + 1, y])) added.Add(b[y++]);
        else gone.Add(a[x++]);
    }
    return (gone, added);
}

// Where the tracker looks for the pickup log before it has seen any (no status bar known).
static PixelRect PickupArea(Frame frame) => PickupLogReader.DefaultSearch(frame.Width, frame.Height);

internal sealed record PickupSample(string Image, List<string> Lines);
