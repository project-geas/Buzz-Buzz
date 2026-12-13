// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Formats;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;

// A development tool that runs the cartridge's own scripts and prints what they say, so that the
// port's wording and behaviour can be checked against the installed cartridge instead of guessed.
//
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> run <hex address>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> action <action id>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> allactions
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> field <hex address>...
//   dotnet run --project tools/probe/Probe.csproj -c Release -- <installation> palette <hex address>...
//
// `run` starts each script at the given 24-bit address and prints the lines it shows. `palette` prints the
// colours of a palette the cartridge holds. `action`
// resolves one entry of the retail's battle action table ($D5:7FE0) the way the battle does, and
// `allactions` walks the whole table. `field` runs one of the cartridge's field lines.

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
}
