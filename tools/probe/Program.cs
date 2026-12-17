// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.World;

// A development tool that runs the cartridge's own scripts and prints what they say, so that the
// port's wording and behaviour can be checked against the installed cartridge instead of guessed.
//
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> run <hex address>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> action <action id>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> allactions
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> field <hex address>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> palette <hex address>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> map <x> <y> <out.rgba> [flag=value]...
//
// `run` starts each script at the given 24-bit address and prints the lines it shows. `palette` prints the
// colours of a palette the cartridge holds. `action`
// resolves one entry of the retail's battle action table ($D5:7FE0) the way the battle does, and
// `allactions` walks the whole table. `field` runs one of the cartridge's field lines. `map` renders the
// overworld viewport at a camera position and writes the raw RGBA frame, so a recording can be matched
// against the port's own view of the same place.

var install = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("EB_INSTALL")!;
var rom = new CartridgeRom(new RetailInstallation(install));
var cmd = args.Length > 1 ? args[1] : "help";

switch (cmd)
{
    case "action":
    {
        var state = GameState.CreateNew(0, 1, 0, 0);
        var table = new BattleActionTable(rom);
        foreach (var a in args[2..])
        {
            int id = Convert.ToInt32(a, 10);
            var action = table.Read(id);
            var message = TextScriptInterpreter.RunBattleMessage(rom, state, action.MessageAddress, "Mook", 0,
                action.MessageIndex, "Ness", 0);
            Console.WriteLine($"action {id}: msg={action.MessageAddress:X6} idx={action.MessageIndex} namedItem={message.NamedItem}");
            foreach (string line in message.Lines) Console.WriteLine($"    | {line}");
        }
        break;
    }
    case "allactions":
    {
        var state = GameState.CreateNew(0, 1, 0, 0);
        var table = new BattleActionTable(rom);
        for (int i = 0; i < BattleActionTable.EntryCount; i++)
        {
            var action = table.Read(i);
            if (action.MessageAddress == 0) { Console.WriteLine($"{i}: (none)"); continue; }
            var message = TextScriptInterpreter.RunBattleMessage(rom, state, action.MessageAddress, "Mook", 0,
                action.MessageIndex, "Ness", 0);
            string text = string.Join(" / ", message.Lines);
            if (text.Length > 110) text = text[..110];
            Console.WriteLine($"{i}: {action.MessageAddress:X6} idx={action.MessageIndex} namedItem={message.NamedItem} | {text}");
        }
        break;
    }
    case "run":
    {
        var state = GameState.CreateNew(0, 1, 0, 0);
        foreach (var a in args[2..])
        {
            var parts = a.Split(':');
            var address = Convert.ToInt32(parts[0], 16);
            uint working = parts.Length > 1 ? uint.Parse(parts[1]) : 0;
            var message = TextScriptInterpreter.RunBattleMessage(rom, state, address, "Ness", working, 0, "Ness", 0);
            Console.WriteLine($"{address:X6} working={working} namedItem={message.NamedItem}");
            foreach (string line in message.Lines) Console.WriteLine($"    | {line}");
        }
        break;
    }
    case "psi":
    {
        var state = GameState.CreateNew(0, 1, 0, 0);
        var psi = new PsiTable(rom);
        foreach (var a in args[2..])
        {
            int row = Convert.ToInt32(a, 10);
            var cfg = psi.Read(row);
            Console.WriteLine($"row {row}: name='{cfg.Name}' tier={cfg.Tier} rid={cfg.RetailId} target='{psi.TargetText(row)}' effect={cfg.Effect.Target}");
        }
        break;
    }
    case "palette":
    {
        // The colours of a palette the cartridge holds: the picture's own palette, for one, is a
        // compressed block of 256 Super NES colours.
        foreach (var a in args[2..])
        {
            int address = Convert.ToInt32(a, 16);
            var bytes = HalCompression.Expand(rom.From(address));
            Console.WriteLine($"{address:X6}: {bytes.Length} bytes, {bytes.Length / 2} colours");
            for (int i = 0; i + 1 < bytes.Length; i += 2)
            {
                ushort colour = (ushort)(bytes[i] | (bytes[i + 1] << 8));
                int red = colour & 0x1F, green = (colour >> 5) & 0x1F, blue = (colour >> 10) & 0x1F;
                Console.WriteLine($"  {i / 2,3}: {red,2},{green,2},{blue,2}  #{red * 8:X2}{green * 8:X2}{blue * 8:X2}");
            }
        }
        break;
    }
    case "field":
    {
        var state = GameState.CreateNew(0, 1, 0, 0);
        foreach (var a in args[2..])
        {
            var parts = a.Split(':');
            var address = Convert.ToInt32(parts[0], 16);
            uint working = parts.Length > 1 ? uint.Parse(parts[1]) : 0;
            string name = parts.Length > 2 ? parts[2] : "Ness";
            Console.WriteLine($"{address:X6} -> {TextScriptInterpreter.FieldLine(rom, state, address, name, working)}");
        }
        break;
    }
    case "map":
    {
        // `map <out directory> <x,y> [<x,y> ...] [flag=value ...]`: every camera position is rendered to its own
        // raw RGBA file, so a recording can be matched against the port's own view of the same places.
        var state = GameState.CreateNew(0, 1, 0, 0);
        string outDir = args[2];
        Directory.CreateDirectory(outDir);
        var cameras = new List<(int X, int Y)>();
        foreach (var a in args[3..])
        {
            if (a.Contains('='))
            {
                var parts = a.Split('=');
                state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
                continue;
            }
            var xy = a.Split(',');
            cameras.Add((Convert.ToInt32(xy[0], 10), Convert.ToInt32(xy[1], 10)));
        }
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        foreach (var (cameraX, cameraY) in cameras)
        {
            map.InvalidateTileset();
            map.RenderViewport(game.Display, cameraX, cameraY, state);
            game.Display.VerticalBlank();
            string path = Path.Combine(outDir, $"m{cameraX}_{cameraY}.rgba");
            File.WriteAllBytes(path, game.Display.Video.Render().Pixels);
        }
        Console.WriteLine($"{cameras.Count} camera positions -> {outDir}");
        break;
    }
    case "sweep":
    {
        // `sweep <out directory> <x0> <y0> <x1> <y1> <step> [flag=value ...]`: every camera position of a
        // rectangle is rendered to its own raw RGBA file, so a recording can be matched against the port's own
        // view of the same places.
        var state = GameState.CreateNew(0, 1, 0, 0);
        string outDir = args[2];
        Directory.CreateDirectory(outDir);
        int x0 = Convert.ToInt32(args[3], 10), y0 = Convert.ToInt32(args[4], 10);
        int x1 = Convert.ToInt32(args[5], 10), y1 = Convert.ToInt32(args[6], 10);
        int step = Convert.ToInt32(args[7], 10);
        foreach (var a in args[8..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        int count = 0;
        for (int y = y0; y <= y1; y += step)
            for (int x = x0; x <= x1; x += step)
            {
                map.InvalidateTileset();
                map.RenderViewport(game.Display, x, y, state);
                game.Display.VerticalBlank();
                File.WriteAllBytes(Path.Combine(outDir, $"m{x}_{y}.rgba"), game.Display.Video.Render().Pixels);
                count++;
            }
        Console.WriteLine($"{count} camera positions -> {outDir}");
        break;
    }
    case "match":
    {
        // `match <reference.png> <x0> <y0> <x1> <y1> <step> [flag=value ...]`: renders the overworld viewport at
        // every camera position of a rectangle and scores each against a reference frame, so a recording can be
        // matched against the port's own view of the same place without writing every frame out.
        var state = GameState.CreateNew(0, 1, 0, 0);
        string reference = args[2];
        int x0 = Convert.ToInt32(args[3], 10), y0 = Convert.ToInt32(args[4], 10);
        int x1 = Convert.ToInt32(args[5], 10), y1 = Convert.ToInt32(args[6], 10);
        int step = Convert.ToInt32(args[7], 10);
        foreach (var a in args[8..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var refGray = LoadReference(reference);
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        Console.WriteLine($"palette chain for flag 422 clear: {map.ResolvePaletteAddress(1472, 656, state)}");
        var scores = new List<(float Score, int X, int Y)>();
        for (int y = y0; y <= y1; y += step)
            for (int x = x0; x <= x1; x += step)
            {
                map.InvalidateTileset();
                map.RenderViewport(game.Display, x, y, state);
                game.Display.VerticalBlank();
                var gray = Grayscale(game.Display.Video.Render().Pixels);
                scores.Add((Correlation(refGray, gray), x, y));
            }
        scores.Sort((a, b) => b.Score.CompareTo(a.Score));
        foreach (var s in scores.Take(10))
            Console.WriteLine($"{s.Score:F4}  {s.X},{s.Y}");
        break;
    }
    case "anim":
    {
        // `anim <x,y> <frames> [flag=value ...]`: the overworld at a camera position, with the map's own tile
        // animations stepped, and the screen pixels that change and the period they change at. The cartridge
        // says the period in game frames, so the same feature in a recording says how many game frames a
        // recorded frame holds.
        var state = GameState.CreateNew(0, 1, 0, 0);
        int cameraX = Convert.ToInt32(args[2].Split(',')[0], 10);
        int cameraY = Convert.ToInt32(args[2].Split(',')[1], 10);
        int frames = Convert.ToInt32(args[3], 10);
        foreach (var a in args[4..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        var shots = new List<byte[]>();
        for (int i = 0; i < frames; i++)
        {
            map.InvalidateTileset();
            map.RenderViewport(game.Display, cameraX, cameraY, state);
            map.StepTileAnimations(game.Display);
            game.Display.VerticalBlank();
            shots.Add(game.Display.Video.Render().Pixels);
        }
        var changed = new List<(int X, int Y)>();
        for (int y = 0; y < 224; y++)
            for (int x = 0; x < 256; x++)
            {
                int at = (y * 256 + x) * 4;
                bool differs = false;
                for (int i = 1; i < shots.Count && !differs; i++)
                    differs = shots[i][at] != shots[0][at] || shots[i][at + 1] != shots[0][at + 1] || shots[i][at + 2] != shots[0][at + 2];
                if (differs) changed.Add((x, y));
            }
        Console.WriteLine($"{changed.Count} pixels change over {frames} frames");
        foreach (var c in changed.Take(40))
        {
            var series = new List<string>();
            for (int i = 0; i < shots.Count; i++)
            {
                int at = (c.Y * 256 + c.X) * 4;
                series.Add($"{shots[i][at]:X2}{shots[i][at + 1]:X2}");
            }
            Console.WriteLine($"  ({c.X},{c.Y}) {string.Join(' ', series)}");
        }
        break;
    }
    case "find":
    {
        // `find <reference.rgba> <x0> <y0> <x1> <y1> <step> [flag=value ...]`: the camera position whose rendered
        // view differs least from the reference, scored pixel by pixel over the whole frame, which is sharp
        // enough to tell one pixel of camera movement from the next.
        var state = GameState.CreateNew(0, 1, 0, 0);
        string reference = args[2];
        int x0 = Convert.ToInt32(args[3], 10), y0 = Convert.ToInt32(args[4], 10);
        int x1 = Convert.ToInt32(args[5], 10), y1 = Convert.ToInt32(args[6], 10);
        int step = Convert.ToInt32(args[7], 10);
        foreach (var a in args[8..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var refPixels = File.ReadAllBytes(reference);
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        var scores = new List<(double Score, int X, int Y)>();
        for (int y = y0; y <= y1; y += step)
            for (int x = x0; x <= x1; x += step)
            {
                map.InvalidateTileset();
                map.RenderViewport(game.Display, x, y, state);
                game.Display.VerticalBlank();
                var pixels = game.Display.Video.Render().Pixels;
                long total = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    total += Math.Abs(pixels[i] - refPixels[i]);
                    total += Math.Abs(pixels[i + 1] - refPixels[i + 1]);
                    total += Math.Abs(pixels[i + 2] - refPixels[i + 2]);
                }
                scores.Add((total / (double)(pixels.Length / 4 * 3), x, y));
            }
        scores.Sort((a, b) => a.Score.CompareTo(b.Score));
        foreach (var s in scores.Take(10))
            Console.WriteLine($"{s.Score:F4}  {s.X},{s.Y}");
        break;
    }
    case "follow":
    {
        // `follow <reference.rgba> ... <-- <x0,y0> <radius> <step> [flag=value ...]`: for each reference frame in
        // turn, the camera position that shows it best, searched in a window around the given position. The
        // window is searched whole, so a frame whose camera has moved far is still found.
        var state = GameState.CreateNew(0, 1, 0, 0);
        var references = new List<float[]>();
        var separator = args.IndexOf("--");
        foreach (var a in args[2..separator]) references.Add(LoadReference(a));
        int centreX = Convert.ToInt32(args[separator + 1].Split(',')[0], 10);
        int centreY = Convert.ToInt32(args[separator + 1].Split(',')[1], 10);
        int radius = Convert.ToInt32(args[separator + 2], 10);
        int step = Convert.ToInt32(args[separator + 3], 10);
        foreach (var a in args[(separator + 4)..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        foreach (var reference in references)
        {
            float best = float.MinValue;
            int bestX = centreX, bestY = centreY;
            for (int y = centreY - radius; y <= centreY + radius; y += step)
                for (int x = centreX - radius; x <= centreX + radius; x += step)
                {
                    map.InvalidateTileset();
                    map.RenderViewport(game.Display, x, y, state);
                    game.Display.VerticalBlank();
                    float s = Correlation(reference, Grayscale(game.Display.Video.Render().Pixels));
                    if (s > best) { best = s; bestX = x; bestY = y; }
                }
            centreX = bestX;
            centreY = bestY;
            Console.WriteLine($"{best:F4}  {centreX},{centreY}");
        }
        break;
    }
    case "track":
    {
        // `track <reference.rgba> ... <-- <start x,y> <radius> <step> [flag=value ...]`: follows a panning camera
        // through a sequence of reference frames, each one searched for in a window around the previous match.
        var state = GameState.CreateNew(0, 1, 0, 0);
        var references = new List<float[]>();
        var separator = args.IndexOf("--");
        foreach (var a in args[2..separator]) references.Add(LoadReference(a));
        int startX = Convert.ToInt32(args[separator + 1].Split(',')[0], 10);
        int startY = Convert.ToInt32(args[separator + 1].Split(',')[1], 10);
        int radius = Convert.ToInt32(args[separator + 2], 10);
        int step = Convert.ToInt32(args[separator + 3], 10);
        foreach (var a in args[(separator + 4)..])
        {
            var parts = a.Split('=');
            state.SetFlag(Convert.ToInt32(parts[0], 10), parts[1] is "1" or "true" or "set");
        }
        var game = new EarthBoundGame(rom);
        game.Display.SetMode(1);
        game.Display.SetBackground(1, 1, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
        game.Display.MainScreen = 0x02;
        game.Display.Brightness = 15;
        var map = new OverworldMap(rom);
        int cameraX = startX, cameraY = startY;
        foreach (var reference in references)
        {
            float best = float.MinValue;
            int bestX = cameraX, bestY = cameraY;
            for (int y = cameraY - radius; y <= cameraY + radius; y += step)
                for (int x = cameraX - radius; x <= cameraX + radius; x += step)
                {
                    map.InvalidateTileset();
                    map.RenderViewport(game.Display, x, y, state);
                    game.Display.VerticalBlank();
                    float s = Correlation(reference, Grayscale(game.Display.Video.Render().Pixels));
                    if (s > best) { best = s; bestX = x; bestY = y; }
                }
            cameraX = bestX;
            cameraY = bestY;
            Console.WriteLine($"{best:F4}  {cameraX},{cameraY}");
        }
        break;
    }
}

/// <summary>Downsamples a frame to a coarse grayscale grid, the way the matching scores shapes rather than noise.</summary>
static float[] Grayscale(byte[] rgba)
{
    const int cells = 32 * 28;
    var sums = new float[cells];
    int per = (224 / 28) * (256 / 32);
    for (int cy = 0; cy < 28; cy++)
        for (int cx = 0; cx < 32; cx++)
        {
            float sum = 0;
            for (int py = cy * 8; py < cy * 8 + 8; py++)
                for (int px = cx * 8; px < cx * 8 + 8; px++)
                {
                    int at = (py * 256 + px) * 4;
                    sum += rgba[at] * 0.299f + rgba[at + 1] * 0.587f + rgba[at + 2] * 0.114f;
                }
            sums[cy * 32 + cx] = sum / per;
        }
    return sums;
}

static float[] LoadReference(string path)
{
    // The reference frame as raw RGBA, 256 × 224.
    byte[] pixels = File.ReadAllBytes(path);
    var sums = new float[32 * 28];
    int per = (224 / 28) * (256 / 32);
    for (int cy = 0; cy < 28; cy++)
        for (int cx = 0; cx < 32; cx++)
        {
            float sum = 0;
            for (int py = cy * 8; py < cy * 8 + 8; py++)
                for (int px = cx * 8; px < cx * 8 + 8; px++)
                {
                    int at = (py * 256 + px) * 4;
                    sum += pixels[at] * 0.299f + pixels[at + 1] * 0.587f + pixels[at + 2] * 0.114f;
                }
            sums[cy * 32 + cx] = sum / per;
        }
    return sums;
}

static float Correlation(float[] a, float[] b)
{
    float meanA = 0, meanB = 0;
    for (int i = 0; i < a.Length; i++) { meanA += a[i]; meanB += b[i]; }
    meanA /= a.Length; meanB /= b.Length;
    float dot = 0, normA = 0, normB = 0;
    for (int i = 0; i < a.Length; i++)
    {
        float da = a[i] - meanA, db = b[i] - meanB;
        dot += da * db; normA += da * da; normB += db * db;
    }
    return normA > 0 && normB > 0 ? dot / (MathF.Sqrt(normA) * MathF.Sqrt(normB)) : 0;
}
