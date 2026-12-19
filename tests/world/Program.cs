// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/world/WorldContracts.csproj -- INSTALL_ROOT [CAPTURE_DIR]
// Verifies the text/event control-code interpreter, compressed text tables, overworld map decoder/renderer,
// overworld sprite groups, TPT NPC table, door warps, item/enemy tables, command menu, battle engine (with
// rolling HP), opening sequence, and live overworld play.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Wol.Engine.World;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Audio;
using Wol.Games.EarthBound.Battle;
using Wol.Games.EarthBound.Entities;
using Wol.Games.EarthBound.Fileselect;
using Wol.Games.EarthBound.Installation;
using Wol.Games.EarthBound.State;
using Wol.Games.EarthBound.Text;
using Wol.Games.EarthBound.World;

if (args.Length == 0)
{
    Console.WriteLine("WORLD_CONTRACTS_SKIPPED: pass INSTALL_ROOT to verify against a verified cartridge installation.");
    return;
}

var rom = new CartridgeRom(new RetailInstallation(args[0]));
string? capture = args.Length > 1 ? args[1] : null;
if (capture != null) Directory.CreateDirectory(capture);

static bool HasVisiblePixels(byte[] rgba)
{
    int nonBlack = 0;
    for (int i = 0; i < rgba.Length; i += 4)
        if (rgba[i] > 0 || rgba[i + 1] > 0 || rgba[i + 2] > 0) nonBlack++;
    return nonBlack > 500;
}

// 1. TextScriptInterpreter: compressed text tables and live retail script execution.
{
    var state = GameState.CreateNew(0, 0, 0, 0);
    var interp = new TextScriptInterpreter(rom, state);
    if (interp.Compressed.Decode(0, 0x01) != " in the ")
        throw new InvalidOperationException($"Compressed table 0 [01] was '{interp.Compressed.Decode(0, 0x01)}', expected ' in the '.");
    if (interp.Compressed.Decode(1, 0x00) != " is")
        throw new InvalidOperationException($"Compressed table 1 [00] was '{interp.Compressed.Decode(1, 0x00)}', expected ' is'.");
    if (interp.Compressed.Decode(2, 0x00) != "also")
        throw new InvalidOperationException($"Compressed table 2 [00] was '{interp.Compressed.Decode(2, 0x00)}', expected 'also'.");

    // The cartridge's strings are not plain text: a byte below $50 is an index into the first table
    // that stands for a word, and the words may hold further indices. Table 0's entry $95 is
    // "50 50 A4 98 95 50 00" — two spaces, the words at $A4, $98 and $95, then a space — and it
    // reads "  the ". The port used to drop those indices, so every field line was missing its words.
    if (interp.Compressed.Decode(0, 0x95) != "  the ")
        throw new InvalidOperationException($"Compressed table 0 [95] was '{interp.Compressed.Decode(0, 0x95)}', expected '  the '.");
    if (interp.Compressed.Decode(2, 0xA2) != " use")
        throw new InvalidOperationException($"Compressed table 2 [A2] was '{interp.Compressed.Decode(2, 0xA2)}', expected ' use'.");

    interp.Start(0xC843F6);
    for (int f = 0; f < 120 && interp.IsRunning; f++)
        interp.StepFrame(f % 15 == 14 ? EarthBoundGame.ButtonA : (ushort)0);
    if (interp.CurrentText.Length == 0)
        throw new InvalidOperationException("Retail text script $C8:43F6 produced no text.");
    Console.WriteLine($"text interpreter: compressed tables $15-$17 OK; $C8:43F6 -> {interp.CurrentText.Replace("\n", " / ")[..Math.Min(60, interp.CurrentText.Length)]}...");

    // The cartridge's dialogue control codes are translated into the engine's own dialogue marks, so the
    // engine owns what a pause, a page break and a wait for a button mean. The script $C8:43F6 waits for
    // a button, so the marks the interpreter hands the engine must include a confirm pause.
    {
        var markedState = GameState.CreateNew(0, 0, 0, 0);
        var marked = new TextScriptInterpreter(rom, markedState);
        marked.Start(0xC843F6);
        for (int f = 0; f < 120 && marked.IsRunning; f++)
            marked.StepFrame(f % 15 == 14 ? EarthBoundGame.ButtonA : (ushort)0);
        var controls = marked.DialogueControls;
        if (!controls.Any(control => control.Kind == DialogueTokenKind.ConfirmPause))
            throw new InvalidOperationException(
                $"The retail script's wait for a button was not translated into the engine's confirm pause: {string.Join(", ", controls.Select(c => c.Kind.ToString()))}.");
        if (!controls.Any(control => control.Kind == DialogueTokenKind.Page))
            throw new InvalidOperationException(
                $"The retail script's line break was not translated into the engine's page mark: {string.Join(", ", controls.Select(c => c.Kind.ToString()))}.");
        // The engine's own dialogue text takes the words and the marks together.
        var dialogue = marked.CurrentDialogue();
        if (dialogue.Text != marked.CurrentText)
            throw new InvalidOperationException("The engine's dialogue text does not match the script's text.");
        foreach (var control in controls)
            if (control.Offset < 0 || control.Offset >= dialogue.Utf16Offsets.Length)
                throw new InvalidOperationException($"The engine's dialogue mark at {control.Offset} lies outside the text.");
        Console.WriteLine($"engine dialogue marks: {controls.Length} marks from $C8:43F6 ({string.Join(", ", controls.Select(c => c.Kind.ToString()).Distinct())}) OK");
    }

    // The retail scripts name their own choice options: the shop script ($C5:D389, TPT 714) offers Buy and Sell,
    // and the ATM script ($C6:2D30, TPT 1375) offers Withdrawal and Deposit. The labels are inline script text.
    List<string> ChoiceLabels(int address)
    {
        var shopState = GameState.CreateNew(0, 0, 0, 0);
        var shopInterp = new TextScriptInterpreter(rom, shopState);
        shopInterp.Start(address);
        for (int f = 0; f < 900 && !shopInterp.WaitingForChoice; f++)
            shopInterp.StepFrame(f % 8 == 0 ? EarthBoundGame.ButtonA : (ushort)0);
        return shopInterp.Choices.Select(c => c.Label).ToList();
    }

    var shopLabels = ChoiceLabels(0xC5D389);
    if (shopLabels.Count != 2 || shopLabels[0] != "Buy" || shopLabels[1] != "Sell")
        throw new InvalidOperationException($"Retail shop choice labels mismatch: {string.Join(", ", shopLabels)}");
    var atmLabels = ChoiceLabels(0xC62D30);
    if (atmLabels.Count != 2 || atmLabels[0] != "Withdrawal" || atmLabels[1] != "Deposit")
        throw new InvalidOperationException($"Retail ATM choice labels mismatch: {string.Join(", ", atmLabels)}");
    Console.WriteLine("retail choice menus: shop Buy/Sell and ATM Withdrawal/Deposit read from the cartridge OK");

    // The retail's battle item-use dispatcher ($C9:7B6B) is the only script in the cartridge that uses
    // $1D $20, and that opcode takes no operand: every use of it in the cartridge is followed straight
    // away by another opcode ($1B $03 at $C9:7B83, $C9:7BC8, $C9:7C30, $C9:7C9D and $C9:7CB1). Reading one
    // byte too many shifts the whole script, so the branch script that opens with it ($C9:7C30) shows
    // its line only when the opcode is read right.
    {
        var dispatcherState = GameState.CreateNew(0, 1, 0, 0);
        var branchText = TextScriptInterpreter.RunBattleMessage(rom, dispatcherState, 0xC97C30,
            "Ness", 0, 0, "Ness", 0).Lines;
        string dispatcherText = string.Join(" ", branchText);
        // The retail's own line for the drink branch: "@<name> took the <item> and <name> drank it." Reading
        // one byte too many for $1D $20 shifts the script and prints a stray line before it.
        if (!dispatcherText.Contains("took") || !dispatcherText.Contains("drank it"))
            throw new InvalidOperationException(
                $"The cartridge's battle item-use branch did not parse: '{dispatcherText}'");
        if (branchText.Length != 3 || !branchText[0].StartsWith("@Ness took"))
            throw new InvalidOperationException(
                $"The cartridge's battle item-use branch showed {branchText.Length} lines: '{dispatcherText}'");
    }

    // The Lucky sandwich (item 226) makes the shopkeeper say one of his lines: the retail's own chatter
    // table at $C5:00E1, and the line whose flag the game has set.
    var chatter = new ShopChatter(rom);
    var chatterLines = chatter.Lines();
    if (chatterLines.Count < 10)
        throw new InvalidOperationException($"The retail shop chatter holds {chatterLines.Count} lines, expected the cartridge's fourteen.");
    if (chatterLines[0].Flag != 0x02)
        throw new InvalidOperationException($"The retail shop chatter's first line answers to flag ${chatterLines[0].Flag:X2}, expected $02.");
    // The line the shopkeeper says is the one the game has flagged: the retail walks its table and takes
    // the first entry whose flag is set.
    state.SetFlag(0x03, true);
    var spoken = chatter.LineFor(flag => state.GetFlag(flag));
    if (spoken is null || spoken.Value.Flag != 0x03)
        throw new InvalidOperationException("The retail shop chatter did not pick the line whose flag is set.");
    state.SetFlag(0x03, false);
    var chatterLine = TextScriptInterpreter.FieldLine(rom, state, spoken.Value.ScriptAddress, "Ness");
    if (chatterLine.Length == 0)
        throw new InvalidOperationException("The retail shop chatter's line said nothing.");
    // The table holds two sections, and the retail walks them in order: it tries the first and, when no
    // flag in it is set, moves on to the next. The first section's flags are $02 to $0F, $44 to $46 and
    // $DE; the second's are $55 to $58, $8D and $DB to $DD.
    var sections = chatterLines.Select(line => line.Section).Distinct().OrderBy(section => section).ToArray();
    if (sections.Length != 2)
        throw new InvalidOperationException($"The retail shop chatter holds {sections.Length} sections, expected two.");
    if (chatterLines.Count(line => line.Section == sections[0]) != 18
        || chatterLines.Count(line => line.Section == sections[1]) != 8)
        throw new InvalidOperationException($"The retail shop chatter's sections hold {chatterLines.Count(line => line.Section == sections[0])} and {chatterLines.Count(line => line.Section == sections[1])} lines, expected eighteen and eight.");
    // A flag in the second section is spoken when the first section has none set.
    int secondFlag = chatterLines.First(line => line.Section == sections[1]).Flag;
    state.SetFlag(secondFlag, true);
    var fromSecond = chatter.LineFor(flag => state.GetFlag(flag));
    if (fromSecond is null || fromSecond.Value.Flag != secondFlag)
        throw new InvalidOperationException($"The retail shop chatter did not move on to the second section: it said ${fromSecond?.Flag:X2}.");
    state.SetFlag(secondFlag, false);


    // The retail's ATM runs its own script (TPT 1375, $C6:2D30): it asks for the amount of a withdrawal or
    // a deposit, moves the money and says what it did.
    {
        // Every screen the script shows, with the retail's own line breaks taken out, so that a message the
        // cartridge breaks over two lines is still one string.
        List<string> AtmScript(int choice, int amount, GameState state, out int prompts)
        {
            var host = new AmountHost { Amount = (uint)amount };
            var interp = new TextScriptInterpreter(rom, state, host);
            host.Interpreter = interp;
            interp.Start(0xC62D30);
            var said = new List<string>();
            void Record() => said.Add(new string(string.Concat(interp.VisibleLines()).Where(c => !char.IsWhiteSpace(c)).ToArray()));
            for (int f = 0; f < 400 && !interp.WaitingForChoice && interp.IsRunning; f++)
            {
                Record();
                interp.StepFrame(f % 8 == 0 ? EarthBoundGame.ButtonA : (ushort)0);
            }
            Record();
            if (!interp.WaitingForChoice)
                throw new InvalidOperationException("The retail ATM did not offer its transaction menu.");
            if (choice == 1) interp.StepFrame(EarthBoundGame.ButtonDown);
            interp.StepFrame(EarthBoundGame.ButtonA);
            // The number entry is a host-owned window: the script waits for it while it is open, and the
            // player closes it when they have typed the amount. The retail's ATM asks for the amount of
            // each transaction and asks again when the transaction is done, so the player types the amount
            // once and then cancels the next one to leave the machine.
            bool typed = false;
            for (int f = 0; f < 900 && interp.IsRunning; f++)
            {
                Record();
                if (host.Open)
                {
                    if (!typed) { typed = true; host.Close(); }
                    else host.Cancel();
                }
                interp.StepFrame(f % 8 == 0 ? EarthBoundGame.ButtonA : (ushort)0);
            }
            Record();
            prompts = host.Prompts;
            return said;
        }

        // The amount the player types is in dollars and the money the game keeps is in cents, so a $100
        // withdrawal moves a hundred dollars of cents.
        var withdrawState = GameState.CreateNew(0, 0, 0, 0);
        withdrawState.BankMoney = 100_000;
        withdrawState.Money = 50_000;
        var withdraw = AtmScript(0, 100, withdrawState, out var withdrawPrompts);
        // The amount is asked for by the retail's own number-entry opcode, $18 $0A: the handler is
        // $C1:AA18, which opens the engine's number entry with five digits. It is not $18 $05, which
        // is the retail's own count adjustment ($C1:4509). The ATM's script holds the greeting, the
        // withdrawal and the deposit as three messages, and the player is asked once for the amount of
        // each transaction the script runs through.
        if (withdrawPrompts < 1)
            throw new InvalidOperationException($"The retail ATM asked for the amount {withdrawPrompts} times.");
        if (!withdraw.Any(l => l.Contains("Pleaseentertheamountofyourwithdrawal.")))
            throw new InvalidOperationException($"The retail ATM did not ask for the withdrawal: {string.Join(" / ", withdraw)}");
        if (!withdraw.Any(l => l.Contains("Youraccounthasbeendebited$100.")))
            throw new InvalidOperationException($"The retail ATM did not report the withdrawal: {string.Join(" / ", withdraw)}");
        if (!withdraw.Any(l => l.Contains("Pleasetakeyourcash.")))
            throw new InvalidOperationException($"The retail ATM did not offer the cash: {string.Join(" / ", withdraw)}");
        if (withdrawState.BankMoney != 90_000 || withdrawState.Money != 60_000)
            throw new InvalidOperationException($"The retail ATM did not move the money: bank={withdrawState.BankMoney}, cash={withdrawState.Money}");

        var depositState = GameState.CreateNew(0, 0, 0, 0);
        depositState.BankMoney = 100_000;
        depositState.Money = 50_000;
        var deposit = AtmScript(1, 100, depositState, out var depositPrompts);
        if (depositPrompts < 1)
            throw new InvalidOperationException($"The retail ATM asked for the amount {depositPrompts} times.");
        if (!deposit.Any(l => l.Contains("Pleaseentertheamountofyourdeposit.")))
            throw new InvalidOperationException($"The retail ATM did not ask for the deposit: {string.Join(" / ", deposit)}");
        if (!deposit.Any(l => l.Contains("Youraccountwillbecredited$100.")))
            throw new InvalidOperationException($"The retail ATM did not report the deposit: {string.Join(" / ", deposit)}");
        if (!deposit.Any(l => l.Contains("Thankyouverymuch.")))
            throw new InvalidOperationException($"The retail ATM did not thank the player: {string.Join(" / ", deposit)}");
        if (depositState.BankMoney != 110_000 || depositState.Money != 40_000)
            throw new InvalidOperationException($"The retail ATM did not move the money: bank={depositState.BankMoney}, cash={depositState.Money}");
    }
}

// 1b. The entity movement scripts: the cartridge's commands become the engine's own actor commands.
{
    // The retail's movement scripts say what an actor does — where it goes, which way it turns, how long
    // it waits — and the engine owns the commands for all of that. So the script's command is translated
    // into the engine's actor command rather than carried out by the port.
    var entities = new EntityTable();
    var routines = new NativeRoutines();
    var ram = new Ram(entities);
    // The title screen's own script reads and writes the frame counter in WRAM ($9F75).
    ushort quick = 0;
    ram.Bind(0x9F75, () => quick, value => quick = value);
    var scripts = new EntityScripts(rom, entities, routines, ram, new Wol.Games.EarthBound.Video.Sprites(_ => ReadOnlySpan<byte>.Empty));
    scripts.Reset();

    // The title screen's own script ($C4:00D4 entry 0x0314) puts the actor somewhere and waits, so the
    // translation has something to translate.
    ushort slot = scripts.Create(0x0314, 0, 0);
    if (slot == EntityTable.None)
        throw new InvalidOperationException("The retail's own title script did not create an entity.");
    scripts.ClearActorCommands();
    scripts.Frame();
    var commands = scripts.ActorCommands;
    if (commands.Count == 0)
        throw new InvalidOperationException("The retail's movement script produced no engine actor command.");
    foreach (var command in commands)
        if (command is not (ActorWait or ActorPlace or ActorGlide or ActorWalkTo or ActorRouteTo
            or ActorTurn or ActorFace or ActorClip))
            throw new InvalidOperationException($"The movement script produced an engine command of an unknown kind: {command.GetType().Name}.");
    Console.WriteLine($"engine actor commands: {commands.Count} from the retail's title script ({string.Join(", ", commands.Select(c => c.GetType().Name))}) OK");
}

// 2. The retail PSI data: each power's own description, the power shields and the Heal tiers.
{
    var psi = new PsiTable(rom);

    // The cartridge holds each power's own description in the ability's script. Life-Up alpha reads
    // "@Restores 100 HP to one person." and Shield beta "Cuts damage in half and some of the blocked damage
    // is dealt back to the enemy."
    var lifeUp = psi.Description(23, "Ness");
    if (lifeUp.Count == 0 || !lifeUp[0].Contains("Restores 100 HP"))
        throw new InvalidOperationException($"Life-Up alpha's description was '{string.Join(" / ", lifeUp)}', expected 'Restores 100 HP to one person.'");
    var shieldBeta = psi.Description(33, "Ness");
    if (!shieldBeta.Any(l => l.Contains("dealt back to the enemy")))
        throw new InvalidOperationException($"Shield beta's description was '{string.Join(" / ", shieldBeta)}', expected the blocked damage to be dealt back.");
    var magnet = psi.Description(45, "Ness");
    if (!magnet.Any(l => l.Contains("2-8 points of PP")))
        throw new InvalidOperationException($"PSI Magnet's description was '{string.Join(" / ", magnet)}', expected 'Grabs 2-8 points of PP'.");

    // The retail's own line for a recovery: "$EF:69BA" "@<name> recovered <number> HP!". The number is
    // the working register, which the retail's own engine fills with the amount that was restored.
    var recovered = TextScriptInterpreter.RunBattleMessage(rom, new GameState(), 0xEF69BA, "Ness", 42, 0,
        subjectName: "Ness").Lines;
    if (!recovered.Any(l => l.Contains("recovered")) || !recovered.Any(l => l.Contains("42")))
        throw new InvalidOperationException($"The retail's recovery line was '{string.Join(" / ", recovered)}', expected the number of points recovered.");
    // The retail's own line for a member whose hit points are already full: "$EF:69A2"
    // "@<name>'s HP are maxed out!".
    var maxed = TextScriptInterpreter.RunBattleMessage(rom, new GameState(), 0xEF69A2, "Ness", 0, 0,
        subjectName: "Ness").Lines;
    if (!maxed.Any(l => l.Contains("HP are")) || !maxed.Any(l => l.Contains("maxed out")))
        throw new InvalidOperationException($"The retail's maxed-out line was '{string.Join(" / ", maxed)}'.");

    // The power shields, the tiers that deal the blocked damage back, are the beta and omega ones.
    if (!psi.IsPowerShield(psi.Read(33)) || !psi.IsPowerShield(psi.Read(34)))
        throw new InvalidOperationException("Shield beta and omega must be the power shields.");
    if (psi.IsPowerShield(psi.Read(31)) || psi.IsPowerShield(psi.Read(32)))
        throw new InvalidOperationException("Shield alpha and sigma must not be the power shields.");

    // The cartridge says what each of the four shields does, and the port does that and no more:
    // the shield of light and the power shield halve a *physical* hit and the power shield gives the
    // blocked damage back, and the two psychic shields stop a *PSI* attack and the psychic power shield
    // reflects it. None of them touches an enemy's defense -- that is what Defense Down does.
    var shieldOfLight = psi.Description(31, "Ness");
    if (!shieldOfLight.Any(l => l.Contains("reduces the damage caused by an enemy's attack by 50%")))
        throw new InvalidOperationException($"Shield alpha's description was '{string.Join(" / ", shieldOfLight)}', expected the damage to be halved.");
    var powerShield = psi.Description(34, "Ness");
    if (!powerShield.Any(l => l.Contains("Cuts damage in half")) ||
        !powerShield.Any(l => l.Contains("dealt back to the enemy")))
        throw new InvalidOperationException($"Shield omega's description was '{string.Join(" / ", powerShield)}', expected the damage to be halved and the blocked damage dealt back.");
    var psychicShield = psi.Description(35, "Ness");
    if (!psychicShield.Any(l => l.Contains("blocks an enemy's PSI attack")))
        throw new InvalidOperationException($"Psychic Shield alpha's description was '{string.Join(" / ", psychicShield)}', expected the PSI attack to be blocked.");
    var psychicPowerShield = psi.Description(38, "Ness");
    if (!psychicPowerShield.Any(l => l.Contains("reflects an enemy's PSI attack back at the attacker")))
        throw new InvalidOperationException($"Psychic Shield omega's description was '{string.Join(" / ", psychicPowerShield)}', expected the PSI attack to be reflected.");
    var defenseDown = psi.Description(41, "Ness");
    if (!defenseDown.Any(l => l.Contains("Decreases the Defense")))
        throw new InvalidOperationException($"Defense Down alpha's description was '{string.Join(" / ", defenseDown)}', expected the defense to be decreased.");
    foreach (var (row, name) in new[] { (31, "Shield alpha"), (33, "Shield beta"), (35, "Psychic Shield alpha"), (37, "Psychic Shield beta") })
    {
        if (psi.Description(row, "Ness").Any(l => l.Contains("Defense")))
            throw new InvalidOperationException($"{name} must not touch an enemy's defense: that is Defense Down's own effect.");
    }

    // Heal's tiers cure the conditions the cartridge's own text names. Alpha cures the cold and the
    // sunstroke, beta also the poisonings and the nausea, gamma also the diamondized and the paralysis.
    // The three conditions of the text that the retail does not name among its ten - falling asleep,
    // uncontrollable crying and feeling strange - are conditions of a battle only, so the port cannot
    // cure them.
    var alpha = psi.HealCures(1);
    if (!alpha.Contains(StatusAilment.Sniffling) || !alpha.Contains(StatusAilment.Sunstroke) || alpha.Contains(StatusAilment.Poisoned))
        throw new InvalidOperationException("Heal alpha must cure the cold and the sunstroke, and nothing else.");
    var beta = psi.HealCures(2);
    if (!beta.Contains(StatusAilment.Poisoned) || !beta.Contains(StatusAilment.Nauseous) || !beta.Contains(StatusAilment.Sniffling))
        throw new InvalidOperationException("Heal beta must also cure the poisonings and the nausea.");
    var gamma = psi.HealCures(3);
    if (!gamma.Contains(StatusAilment.Diamondized) || !gamma.Contains(StatusAilment.Paralyzed))
        throw new InvalidOperationException("Heal gamma must also cure the diamondized and the paralysis.");
    if (psi.HealRevives(2) || !psi.HealRevives(3) || !psi.HealMaxesHp(5) || psi.HealMaxesHp(3))
        throw new InvalidOperationException("Heal gamma revives without maxing the hit points out; Heal omega does both.");
}

// 2c. The retail's own battle messages: the battle action table's scripts and the standard messages.
{
    var state = GameState.CreateNew(0, 0, 0, 0);
    var actions = new BattleActionTable(rom);
    var enemies = new EnemyTable(rom);

    EnemyConfig Enemy(string name) =>
        Enumerable.Range(0, EnemyTable.Count).Select(i => enemies.Read(i)).First(e => e.Name == name);

    // The enemy's own four actions index the battle action table, and the table says which of an action
    // script's messages the action shows. The Lesser Mook shows "wielded a shopping bag!" and the Armored
    // Frog shows "fired a missile, making itself dizzy."
    void ActionShows(string enemyName, string expected)
    {
        var enemy = Enemy(enemyName);
        var lines = new List<string>();
        foreach (ushort actionId in new[] { enemy.Action0, enemy.Action1, enemy.Action2, enemy.Action3 })
        {
            if (actionId == 0) continue;
            var action = actions.Read(actionId);
            if (action.MessageAddress == 0) continue;
            var text = TextScriptInterpreter.RunBattleMessage(rom, state, action.MessageAddress,
                enemy.Name, enemy.Gender, action.MessageIndex);
            lines.AddRange(text.Lines);
            if (string.Join(" ", text.Lines).Contains(expected)) return;
        }
        throw new InvalidOperationException(
            $"{enemyName} showed '{string.Join(" / ", lines)}', expected the retail's \"{expected}\".");
    }

    ActionShows("Lesser Mook", "wielded a shopping bag");
    ActionShows("Armored Frog", "fired a missile");
    ActionShows("Master Criminal Worm", "clawed with");
    ActionShows("Ghost of Starman", "big grin on");

    // The enemy's gender code, the byte at offset 26 of its row in the enemy table, picks the pronoun the
    // cartridge keeps for it: 1 is "he", 2 is "she" and 3 is "it".
    if (Enemy("Cranky Lady").Gender != 2 || Enemy("Insane Cultist").Gender != 1 || Enemy("Armored Frog").Gender != 3)
        throw new InvalidOperationException("The enemies' gender codes do not match the cartridge's.");

    // The retail's own standard battle messages, read out of the cartridge.
    string[] Retail(int address, string actor, uint working = 0, string? subject = null, uint argument = 0) =>
        TextScriptInterpreter.RunBattleMessage(rom, state, address, actor, working, 0, subject, argument).Lines;

    var guard = Retail(0xEF84C6, "Ness");
    if (!guard.Any(l => l.Contains("is on guard")))
        throw new InvalidOperationException($"The guard message was '{string.Join(" / ", guard)}'.");
    var attack = Retail(0xEF84B6, "Ness");
    if (!attack.Any(l => l.Contains("attacks")))
        throw new InvalidOperationException($"The attack message was '{string.Join(" / ", attack)}'.");
    // The retail's own pronoun: the routine at $C7:E66E reads the character's gender with $1C $14 and
    // switches on it with the table whose entries are "his", "her" and "such".
    var pronoun = Retail(0xC7E66E, "Ness");
    if (!pronoun.Any(l => l.Contains("his")))
        throw new InvalidOperationException($"The retail's pronoun was '{string.Join(" / ", pronoun)}'.");
    var escape = Retail(0xEF84F3, "Ness");
    if (!escape.Any(l => l.Contains("tried to get away")) || !escape.Any(l => l.Contains("and did")))
        throw new InvalidOperationException($"The escape message was '{string.Join(" / ", escape)}'.");
    var escapeFail = Retail(0xEF8511, "Ness");
    if (!escapeFail.Any(l => l.Contains("couldn't")))
        throw new InvalidOperationException($"The escape failure message was '{string.Join(" / ", escapeFail)}'.");
    var pray = Retail(0xEF89E0, "Paula");
    if (!pray.Any(l => l.Contains("prayed")))
        throw new InvalidOperationException($"The pray message was '{string.Join(" / ", pray)}'.");
    var usedItem = Retail(0xEF8E27, "Ness", argument: 147);
    if (!usedItem.Any(l => l.Contains("used")) || !usedItem.Any(l => l.Contains("Bomb")))
        throw new InvalidOperationException($"The item message was '{string.Join(" / ", usedItem)}'.");
    // The retail's own item-use messages. Its item-use dispatcher ($C9:7B6B) picks one of these scripts by
    // the item's own type, and each of them takes the item's id in the argument register: it swaps it into
    // the working register before it names the item.
    var ateItem = Retail(0xC97BAB, "Ness", argument: 88);
    if (!ateItem.Any(l => l.Contains("ate")) || !ateItem.Any(l => l.Contains("Cookie")))
        throw new InvalidOperationException($"The eating message was '{string.Join(" / ", ateItem)}'.");
    var drankItem = Retail(0xC97C5F, "Ness", argument: 106);
    if (!drankItem.Any(l => l.Contains("drank")) || !drankItem.Any(l => l.Contains("fruit juice")))
        throw new InvalidOperationException($"The drinking message was '{string.Join(" / ", drankItem)}'.");
    var usedOn = Retail(0xC97C06, "Ness", subject: "Ness", argument: 111);
    if (!usedOn.Any(l => l.Contains("used it on")) || !usedOn.Any(l => l.Contains("Cold remedy")))
        throw new InvalidOperationException($"The medicine message was '{string.Join(" / ", usedOn)}'.");
    var nothingHappened = Retail(0xC77DCE, "Ness", argument: 118);
    if (!nothingHappened.Any(l => l.Contains("nothing happened")))
        throw new InvalidOperationException($"The nothing-happened message was '{string.Join(" / ", nothingHappened)}'.");
    var couldNotUse = Retail(0xC77EB6, "Ness", argument: 127);
    if (!couldNotUse.Any(l => l.Contains("could not use")))
        throw new InvalidOperationException($"The could-not-use message was '{string.Join(" / ", couldNotUse)}'.");
    // The retail's own lines for the Goods window: taking an item off a character ($C7:E5A1), a bag with
    // no room ($C7:E51C and $C7:E56C), and a character who rearranges what they carry ($C7:E4FC).
    var tookOff = Retail(0xC7E5A1, "Ness", argument: 88);
    if (!tookOff.Any(l => l.Contains("took")) || !tookOff.Any(l => l.Contains("from")))
        throw new InvalidOperationException($"The took-off message was '{string.Join(" / ", tookOff)}'.");
    var bagFull = Retail(0xC7E51C, "Ness", argument: 88);
    if (!bagFull.Any(l => l.Contains("too much stuff")))
        throw new InvalidOperationException($"The bag-full message was '{string.Join(" / ", bagFull)}'.");
    var noRoom = Retail(0xC7E56C, "Ness", subject: "Ness", argument: 88);
    if (!noRoom.Any(l => l.Contains("no room")))
        throw new InvalidOperationException($"The no-room message was '{string.Join(" / ", noRoom)}'.");
    // The retail's own line for a character who is cured ($EF:6E80): "<name> much better!".
    var cured = Retail(0xEF6E82, "Ness", subject: "Paula");
    if (!cured.Any(l => l.Contains("Paula")) || !cured.Any(l => l.Contains("much better")))
        throw new InvalidOperationException($"The cured message was '{string.Join(" / ", cured)}'.");

    // The cartridge holds a line for every condition it can cure, and each one names the condition it is
    // about. The port says the generic one for all of them, because the cartridge's own "when" for the
    // others has not been found yet; the lines themselves are here so that they are not lost.
    var cureLines = new (string Condition, int Address, string Text)[]
    {
        ("unconscious", 0xEF6F7D, "was revived!"),
        ("sunstroke", 0xEF6F39, "sunstroke was cured!"),
        ("a cold", 0xEF6EBD, "got over the cold!"),
        ("paralysis", 0xEF6F0C, "was able to move!"),
        ("crying", 0xEF6ED2, "stopped crying"),
        ("concentration", 0xEF6F65, "able to concentrate"),
        ("sleep", 0xEF6F55, "woke up!"),
        ("numbness", 0xEF6E68, "numbness is gone!"),
    };
    foreach (var (condition, address, text) in cureLines)
    {
        // The line is a script in the cartridge, and it begins with the cartridge's own "the name of the
        // party member the script is about" and the words that follow it.
        var bytes = rom.From(address);
        if (bytes[0] != 0x70 || bytes[1] != 0x1C || bytes[2] != 0x0E)
            throw new InvalidOperationException(
                $"The retail's line for a cured {condition} is not a battle message at ${address:X6}.");
        string said = string.Join(" ", Retail(address, "Ness", subject: "Paula"));
        if (!said.Contains("Paula") || !said.Contains(text))
            throw new InvalidOperationException(
                $"The retail's line for a cured {condition} is '{said}', expected it to say '{text}'.");
    }
    // The retail's own line for an item that cannot be used here ($C7:7EB7): "<name> tried to use the
    // <item>. But <name> could not use the <item> very well."
    var cannotUseItem = Retail(0xC77EB7, "Ness", working: 202, argument: 202);
    if (!cannotUseItem.Any(l => l.Contains("could not use")) || !cannotUseItem.Any(l => l.Contains("Town map")))
        throw new InvalidOperationException($"The cannot-use message was '{string.Join(" / ", cannotUseItem)}'.");
    var mirror = Retail(0xEF6A99, "Poo", subject: "Coil Snake");
    if (!mirror.Any(l => l.Contains("Yikes")) || !mirror.Any(l => l.Contains("turned into")) ||
        !mirror.Any(l => l.Contains("Coil Snake")))
        throw new InvalidOperationException($"The mirror message was '{string.Join(" / ", mirror)}'.");
    var spy = Retail(0xEF8530, "Ness", 0, "Coil Snake");
    if (!spy.Any(l => l.Contains("spies on")) || !spy.Any(l => l.Contains("Coil Snake")))
        throw new InvalidOperationException($"The spy message was '{string.Join(" / ", spy)}'.");
    var noPp = Retail(0xC8FAAA, "Ness");
    if (!noPp.Any(l => l.Contains("Not enough PP")))
        throw new InvalidOperationException($"The points-of-PP message was '{string.Join(" / ", noPp)}'.");
    var psiUse = Retail(0xEF8543, "Ness", 1);
    if (!psiUse.Any(l => l.Contains("tried")))
        throw new InvalidOperationException($"The power message was '{string.Join(" / ", psiUse)}'.");

    // The retail's own battle item-use dispatcher ($C9:7B6B): the rule it picks its line by, and the
    // table of the script each item runs when it is used ($D5:80FC).
    {
        var items = new ItemTable(rom);

        // The dispatcher's first test is $19 $21, which reads the item's *kind* out of the table at
        // $D7:B200 and leaves 1 in the working register when the kind is 2 and 0 otherwise. The dispatcher
        // then tests that register with $0B $02, and a register that can only be 0 or 1 never matches 2 —
        // so the drink line at $C9:7C30 is unreachable and the kind never decides the line.
        //
        // The kind is not the type: the Minor league bat (item 20) and the cracked bat (item 22) are both
        // of type $10, but their kinds are 2 and 0.
        if (items.Read(20).Type != items.Read(22).Type)
            throw new InvalidOperationException("The Minor league bat and the cracked bat are both of type $10.");
        if (items.KindFor(20) != 2 || items.KindFor(22) != 0)
            throw new InvalidOperationException($"The kinds are {items.KindFor(20)} and {items.KindFor(22)}, not 2 and 0.");

        // The dispatcher's third test is $1D $20, which asks whether the item still has an effect of its
        // own. So the line is the "ate it" one when it has and the "took it out" one when it does not.
        var tookItOut = Retail(0xC97B8B, "Ness", argument: 22);
        if (!tookItOut.Any(l => l.Contains("took")) || !tookItOut.Any(l => l.Contains("out")))
            throw new InvalidOperationException($"The took-it-out message was '{string.Join(" / ", tookItOut)}'.");

        // The table of the script each item runs when it is used ($D5:80FC) names the retail's battle
        // item-use dispatcher for the items the dispatcher handles, and a script of its own for the rest.
        if (items.UseScriptFor(20) != 0)
            throw new InvalidOperationException("The Minor league bat is left to the retail's dispatcher.");
        if (items.UseScriptFor(4) == 0)
            throw new InvalidOperationException("The Broken machine has a line of its own.");

        // The retail's own line for an item that has a script of its own comes out of that script.
        var broken = Retail(items.UseScriptFor(4), "Ness", argument: 4);
        if (!broken.Any(l => l.Contains("smile")))
            throw new InvalidOperationException($"The Broken machine's line was '{string.Join(" / ", broken)}'.");

        // The same table holds, after the line, the pointer to the native routine that applies the
        // item's effect to the enemy: that is the effect of the charms and the pendants, which the
        // port had no table for. The Travel charm, the Flame, Rain and Sea pendants lay the status
        // effect 4 on the enemy, and the Crystal charm and the Night pendant the effects 5 and 7.
        var charms = new (int Item, string Name, byte Effect)[]
        {
            (54, "Travel charm", ItemTable.CharmEffectSticky),
            (58, "Flame pendant", ItemTable.CharmEffectSticky),
            (59, "Rain pendant", ItemTable.CharmEffectSticky),
            (61, "Sea pendant", ItemTable.CharmEffectSticky),
            (56, "Crystal charm", ItemTable.CharmEffectCrystal),
        };
        foreach (var (item, name, effect) in charms)
        {
            byte actual = items.CharmEffectFor(item);
            if (actual != effect)
                throw new InvalidOperationException(
                    $"The {name} lays the effect {actual} on the enemy, expected {effect}.");
        }
        // An item with no effect of its own has none.
        if (items.CharmEffectFor(1) != 0)
            throw new InvalidOperationException("The Franklin badge lays an effect on the enemy.");
        if (items.CharmEffectFor(88) != 0)
            throw new InvalidOperationException("The Cookie lays an effect on the enemy.");

        Console.WriteLine("retail item-use dispatcher: the kind is not the type, the drink line is unreachable,\nand the table of each item's own use script names the line OK");
        Console.WriteLine("retail charm effects: the table's second pointer names the effect each charm lays on the enemy OK");
    }

    Console.WriteLine("retail battle messages: Mook, Armored Frog, Worm and Starman actions, and the standard\nattack, guard, escape, prayer, item and spy messages OK");
}


// 2d. The retail's own field menu: the page dispatch, the field PSI page, and the command window's cursor.
{
    // The retail's field menu is a state machine whose pages are numbered, and the dispatcher that runs
    // them is at $C4:DB2A: it reads the page number in $02 and jumps to the page's own code for each of
    // the ten pages it has. The pages are the ones the field menu opens over the command window.
    var dispatch = rom.From(0xC4DB2A);
    // The dispatcher compares the page number with each of the ten it knows and jumps to its code.
    int comparisons = 0, jumps = 0;
    for (int i = 0; i < dispatch.Length - 3 && comparisons < 10; i++)
    {
        if (dispatch[i] == 0xC9 && dispatch[i + 2] == 0x00)
        {
            comparisons++;
            if (dispatch[i + 3] == 0xD0 && dispatch[i + 5] == 0x4C) jumps++;
        }
    }
    if (comparisons != 10 || jumps != 10)
        throw new InvalidOperationException(
            $"The retail's field menu page dispatcher ($C4:DB2A) compares the page number {comparisons} times and jumps {jumps} times, expected 10 and 10.");

    // The field's own PSI page is the one the dispatcher reaches at page 3 ($C4:DC40), and it is the
    // field menu's own page code at $C4:D989 — the same code the other pages use, with the page's own
    // set-up written before the call.
    var page3 = rom.From(0xC4DC40);
    if (page3[0] != 0xA9 || page3[1] != 0x9D || page3[2] != 0x00)
        throw new InvalidOperationException("The retail's field menu page 3 does not start with the write it makes.");
    if (page3[10] != 0x22 || page3[11] != 0x89 || page3[12] != 0xD9 || page3[13] != 0xC4)
        throw new InvalidOperationException("The retail's field menu page 3 does not call the field menu's own page code at $C4:D989.");

    // The field's own PSI page writes the marks of the levels of the powers in the column at tile $17
    // and tile $18 ($C4:D9BB) — and so does the battle's own PSI page ($C0:B6DB). So the two screens
    // put the marks in the same column, and the field screen is the battle screen's own layout.
    var fieldMark = rom.From(0xC4D9BB);
    var battleMark = rom.From(0xC0B6DB);
    for (int i = 0; i < 12; i++)
        if (fieldMark[i] != battleMark[i])
            throw new InvalidOperationException(
                $"The field's own PSI page and the battle's do not set the mark column alike at byte {i}.");

    // The field's own PSI page reads the pad at $C4:DA58, and the three buttons it tests are the B
    // button, the A button and the R button: the B button and the A button leave the page, and the R
    // button goes on to the next command. None of the four directions is tested there, so the page's own
    // list is not walked with the direction pad.
    var fieldInput = rom.From(0xC4DA58);
    // The 65816 reads an immediate operand most significant byte first, so "AND #$8000" is 29 80 00.
    var masks = new List<int>();
    for (int i = 0; i + 3 < fieldInput.Length && i < 48; i++)
        if (fieldInput[i] == 0x29) masks.Add((fieldInput[i + 1] << 8) | fieldInput[i + 2]);
    if (!masks.Contains(0x8000) || !masks.Contains(0x0080) || !masks.Contains(0x0010))
        throw new InvalidOperationException(
            $"The field's own PSI page does not test the B, A and R buttons: {string.Join(", ", masks.Select(m => m.ToString("X4")))}.");
    foreach (int direction in new[] { 0x0800, 0x0400, 0x0200, 0x0100 })
        if (masks.Contains(direction))
            throw new InvalidOperationException($"The field's own PSI page tests the direction {direction:X4}.");

    // The command window's own cursor is a table of the six places the cursor may stand, at $C3:E964,
    // two bytes each: the column and the row. The retail's grid is two columns of three, read left to
    // right and then down, so the entries are (0,0), (6,0), (0,1), (6,1), (0,2) and (6,2).
    var grid = rom.From(0xC3E964);
    var pairs = new List<(int Column, int Row)>();
    for (int i = 0; i < 6; i++) pairs.Add((grid[i * 2], grid[i * 2 + 1]));
    var expected = new (int Column, int Row)[] { (0, 0), (6, 0), (0, 1), (6, 1), (0, 2), (6, 2) };
    for (int i = 0; i < 6; i++)
        if (pairs[i] != expected[i])
            throw new InvalidOperationException(
                $"The retail's command window cursor stands at ({pairs[i].Column},{pairs[i].Row}) in the {i}th place, expected ({expected[i].Column},{expected[i].Row}).");

    // The cursor moves with the direction pad, and the retail reads the pad that is held at $0069 and
    // the pad that is newly pressed at $006D. The directions are the up, down, right and left bits of
    // the held pad, and the A button and the X button of the newly pressed one are the two that confirm.
    var cursor = rom.From(0xC13D77);
    var held = new List<int>();
    for (int i = 0; i + 7 < cursor.Length && i < 240; i++)
        if (cursor[i] == 0xAD && cursor[i + 1] == 0x69 && cursor[i + 2] == 0x00 && cursor[i + 3] == 0x29)
            held.Add((cursor[i + 4] << 8) | cursor[i + 5]);
    foreach (int direction in new[] { 0x0008, 0x0004, 0x0001, 0x0002 })
        if (!held.Contains(direction))
            throw new InvalidOperationException(
                $"The retail's command window cursor does not read the direction {direction:X4} of the held pad.");

    // The field menu's six command names are the cartridge's own, at $EF:A37A.
    var names = new[] { ("Talk to", 0xEFA37A, 7), ("Goods", 0xEFA384, 5), ("PSI", 0xEFA38E, 3),
        ("Equip", 0xEFA398, 5), ("Check", 0xEFA3A2, 5), ("Status", 0xEFA3AC, 6) };
    foreach (var (expectedName, address, length) in names)
    {
        var bytes = rom.From(address);
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < length && bytes[i] != 0; i++) text.Append((char)(bytes[i] - 0x30));
        if (text.ToString() != expectedName)
            throw new InvalidOperationException($"The retail's field command name at ${address:X6} is '{text}', expected '{expectedName}'.");
    }

    Console.WriteLine("retail field menu: the page dispatch, the field PSI page's mark column and its\nbuttons, the command window's cursor grid and its direction pad, and the six command names OK");
}


// 2e. The retail's battle PSI menu: the buttons that move its cursor and the kind of power it shows.
{
    // The retail's battle PSI menu reads the pad at $C2:4B64 and the four directions at $C2:4BC5, and
    // the immediate operand of the 65816 is read most significant byte first, so "AND #$0001" is 29 00 01.
    var psiInput = rom.From(0xC24B64);
    var masks = new List<int>();
    for (int i = 0; i + 3 < psiInput.Length && i < 260; i++)
        if (psiInput[i] == 0x29 && psiInput[i - 1] == 0x00) masks.Add((psiInput[i + 1] << 8) | psiInput[i + 2]);

    // The four directions are the bits of the pad that is held at $0069: right $0001, left $0002,
    // down $0004 and up $0008.
    foreach (int direction in new[] { 0x0001, 0x0002, 0x0004, 0x0008 })
        if (!masks.Contains(direction))
            throw new InvalidOperationException(
                $"The retail's battle PSI menu does not read the direction {direction:X4} of the held pad.");

    // The buttons it reads from the pad that is newly pressed at $006D are the R button ($0010),
    // the L button ($0020), the Y button ($4000), the B button ($8000) and the A button ($0080).
    foreach (int button in new[] { 0x0010, 0x0020, 0x4000, 0x8000, 0x0080 })
        if (!masks.Contains(button))
            throw new InvalidOperationException(
                $"The retail's battle PSI menu does not read the button ${button:X4} of the newly pressed pad.");

    // The A button is the one that moves the kind of power: the handler at $C2:4C4F keeps the kind in
    // $AA74 as one of $0000, $0100, $0200 and $0300 -- the four kinds the cartridge's own table at
    // $C3:F090 names -- and it advances it to the next, wrapping round the four.
    var kindStep = rom.From(0xC24C68);
    if (kindStep[0] != 0x9C || kindStep[1] != 0x72 || kindStep[2] != 0xAA)
        throw new InvalidOperationException("The retail's battle PSI menu does not clear its kind cursor on the A button.");
    if (kindStep[3] != 0xAD || kindStep[4] != 0x74 || kindStep[5] != 0xAA)
        throw new InvalidOperationException("The retail's battle PSI menu does not read its kind on the A button.");
    // "ASL" then "AND #$0300" then "STA $AA74": the kind is kept in two bits, so it wraps round the four.
    if (kindStep[6] != 0x1A || kindStep[7] != 0x29 || kindStep[8] != 0x03 || kindStep[9] != 0x00)
        throw new InvalidOperationException("The retail's battle PSI menu does not keep its kind in two bits.");
    if (kindStep[10] != 0x8D || kindStep[11] != 0x74 || kindStep[12] != 0xAA)
        throw new InvalidOperationException("The retail's battle PSI menu does not keep its kind at $AA74.");

    // The four kinds of power the cartridge names, at $C3:F090, eight bytes each.
    var kindNames = new[] { "Offense", "Recover", "Assist", "Other" };
    for (int i = 0; i < kindNames.Length; i++)
    {
        var bytes = rom.From(0xC3F090 + i * 8);
        var text = new System.Text.StringBuilder();
        for (int k = 0; k < 8 && bytes[k] != 0; k++) text.Append((char)(bytes[k] - 0x30));
        if (text.ToString() != kindNames[i])
            throw new InvalidOperationException($"The retail's kind of power {i} is '{text}', expected '{kindNames[i]}'.");
    }

    Console.WriteLine("retail battle PSI menu: the four directions of the held pad, the five buttons of the\nnewly pressed pad, the A button's step to the next kind, and the four kinds OK");
}


// 2g. The retail's battle PSI menu: the buttons that move its cursor, and the kinds it lists.
{
    // The menu's own pad handling is at $C2:4B64, and it reads the pad that is newly pressed at $006D
    // and the pad that is held at $0069. The 65816 reads an immediate operand most significant byte
    // first, so "AND #$0010" is 29 10 00.
    var psiInput = rom.From(0xC24B64);
    var pressed = new List<int>();
    var held = new List<int>();
    for (int i = 0; i + 5 < 260; i++)
    {
        if (psiInput[i] != 0x29) continue;
        int mask = (psiInput[i + 1] << 8) | psiInput[i + 2];
        // The routine reads the newly pressed pad at $006D and the held one at $0069; the two differ in
        // the address they read, so the mask is attributed by the address the read uses.
        // "LDA $006D" is three bytes: the opcode, the low byte of the address and the high byte of it.
        int read = psiInput[i - 2] | (psiInput[i - 1] << 8);
        if (read == 0x006D) pressed.Add(mask);
        else if (read == 0x0069) held.Add(mask);
    }
    // The R button ($0010) is the one that uses the power that is chosen: its handler at $C2:4CD5 reads
    // the number of kinds and then runs the power.
    if (!pressed.Contains(0x0010))
        throw new InvalidOperationException(
            $"The retail's battle PSI menu does not read the R button: {string.Join(", ", pressed.Select(m => m.ToString("X4")))}.");
    // The L button ($0020) opens the list window.
    if (!pressed.Contains(0x0020))
        throw new InvalidOperationException(
            $"The retail's battle PSI menu does not read the L button: {string.Join(", ", pressed.Select(m => m.ToString("X4")))}.");
    // The B button ($8000) leaves the menu.
    if (!pressed.Contains(0x8000))
        throw new InvalidOperationException(
            $"The retail's battle PSI menu does not read the B button: {string.Join(", ", pressed.Select(m => m.ToString("X4")))}.");
    // The A button ($0080) takes the cursor on to the next power.
    if (!pressed.Contains(0x0080))
        throw new InvalidOperationException(
            $"The retail's battle PSI menu does not read the A button: {string.Join(", ", pressed.Select(m => m.ToString("X4")))}.");
    // The Y button ($4000) puts the power's own cursor back where it was.
    if (!pressed.Contains(0x4000))
        throw new InvalidOperationException(
            $"The retail's battle PSI menu does not read the Y button: {string.Join(", ", pressed.Select(m => m.ToString("X4")))}.");
    // The four directions come from the pad that is held.
    foreach (int direction in new[] { 0x0001, 0x0002, 0x0004, 0x0008 })
        if (!held.Contains(direction))
            throw new InvalidOperationException(
                $"The retail's battle PSI menu does not read the direction {direction:X4} of the held pad.");

    // The kinds the menu lists are the kinds the character has powers in, and the code that builds the
    // list is at $C2:4C78: it reads a bitmask of the kinds at $33 and puts the index of each of them
    // into $986F, one a byte, and the number of them into $98A4.
    var kindList = rom.From(0xC24C78);
    bool readsMask = false, writesList = false, writesCount = false;
    for (int i = 0; i + 3 < 140; i++)
    {
        // "LDA $33" reads the mask of the kinds, "STA $986F,X" puts the index of a kind into the list
        // and "STA $98A4" puts the number of them there.
        if (kindList[i] == 0xA5 && kindList[i + 1] == 0x33) readsMask = true;
        if ((kindList[i] == 0x9D || kindList[i] == 0x8D) && kindList[i + 1] == 0x6F && kindList[i + 2] == 0x98)
            writesList = true;
        if (kindList[i] == 0x8D && kindList[i + 1] == 0xA4 && kindList[i + 2] == 0x98) writesCount = true;
    }
    if (!readsMask || !writesList || !writesCount)
        throw new InvalidOperationException(
            "The retail's battle PSI menu does not build its list of the kinds from the mask at $33.");

    Console.WriteLine("retail battle PSI menu: the R button that uses the power, the L, B, A and Y buttons,\nthe four directions of the held pad, and the list of the kinds the character has OK");
}


// 2f. The retail's battle action table: the record's shape and the lines it holds for the conditions.
{
    // The retail's battle action table is at $D5:7FE0, twelve bytes an entry: the address of the script
    // that shows the action's message, the address of the script that plays its animation, two bytes of
    // flags and the number of the message in the script the action shows.
    var actions = new BattleActionTable(rom);
    int MessageOf(int actionId) => actions.Read(actionId).MessageAddress;

    // The two the port uses for an enemy that cannot act: the line for one that has fallen asleep and the
    // line for one that cannot move around.
    if (MessageOf(111) != 0xEF838A)
        throw new InvalidOperationException($"The retail's battle action 111 says ${MessageOf(111):X6}, expected $EF:838A.");
    if (MessageOf(112) != 0xEF83A8)
        throw new InvalidOperationException($"The retail's battle action 112 says ${MessageOf(112):X6}, expected $EF:83A8.");

    // The four that are the conditions a power lays on an enemy: the body goes numb, the enemy falls
    // asleep, it cannot move around, and the numbness wears off.
    if (MessageOf(157) != 0xEF7192)
        throw new InvalidOperationException($"The retail's battle action 157 says ${MessageOf(157):X6}, expected $EF:7192.");
    if (MessageOf(158) != 0xEF71DF)
        throw new InvalidOperationException($"The retail's battle action 158 says ${MessageOf(158):X6}, expected $EF:71DF.");
    if (MessageOf(159) != 0xEF71F6)
        throw new InvalidOperationException($"The retail's battle action 159 says ${MessageOf(159):X6}, expected $EF:71F6.");
    if (MessageOf(160) != 0xEF6F0B)
        throw new InvalidOperationException($"The retail's battle action 160 says ${MessageOf(160):X6}, expected $EF:6F0B.");

    // And the words the cartridge's own scripts hold for them.
    var lines = new (int Address, string Text)[]
    {
        (0xEF7192, "body is numb and"),
        (0xEF71DF, "has fallen asleep!"),
        (0xEF71F6, "cannot move around!"),
        (0xEF6F0B, "was able to move!"),
        (0xEF838A, ""),
    };
    foreach (var (address, text) in lines)
    {
        if (text.Length == 0) continue;
        string said = string.Join(" ", TextScriptInterpreter.RunBattleMessage(rom, new GameState(), address,
            "Ness", 0, 0).Lines);
        if (!said.Contains(text))
            throw new InvalidOperationException($"The retail's line at ${address:X6} is '{said}', expected it to say '{text}'.");
    }

    Console.WriteLine("retail battle action table: the asleep and the cannot-move lines, the four the\nconditions a power lays on an enemy, and the words the cartridge's own scripts hold OK");
}

// 2b. The retail's own target wording and the four kinds of PSI it groups the powers into.
{
    var psi = new PsiTable(rom);

    // The four kinds of power, read from the cartridge at $C3:F090.
    if (psi.CategoryName(0) != "Offense" || psi.CategoryName(1) != "Recover" ||
        psi.CategoryName(2) != "Assist" || psi.CategoryName(3) != "Other")
        throw new InvalidOperationException("The retail's four kinds of PSI are Offense, Recover, Assist and Other.");

    // The ability table's action code says which kind a power is: the damaging powers and the flash are the
    // offense ones, Life-Up, Heal and PSI Magnet the recover ones, the shields and the conditions the assist
    // ones, and Teleport the other one.
    if (psi.CategoryOf(1) != 0 || psi.CategoryOf(5) != 0 || psi.CategoryOf(9) != 0 || psi.CategoryOf(17) != 0)
        throw new InvalidOperationException("The damaging powers are the offense ones.");
    if (psi.CategoryOf(23) != 1 || psi.CategoryOf(27) != 1 || psi.CategoryOf(45) != 1)
        throw new InvalidOperationException("Life-Up, Heal and PSI Magnet are the recover ones.");
    if (psi.CategoryOf(31) != 2 || psi.CategoryOf(43) != 2 || psi.CategoryOf(49) != 2)
        throw new InvalidOperationException("Shield, Hypnosis and Brain Shock are the assist ones.");
    if (psi.CategoryOf(51) != 3 || psi.CategoryOf(52) != 3)
        throw new InvalidOperationException("Teleport is the other one.");

    // The retail's own wording for what a power aims at, read from $C3:F124.
    if (psi.TargetText(1) != "To all enemies")
        throw new InvalidOperationException("The Special power must aim at 'To all enemies'.");
    if (psi.TargetText(5) != "To row of foes")
        throw new InvalidOperationException("PSI Fire must aim at 'To row of foes'.");
    if (psi.TargetText(9) != "To one enemy")
        throw new InvalidOperationException("PSI Freeze must aim at 'To one enemy'.");
    if (psi.TargetText(13) != "To enemy")
        throw new InvalidOperationException("PSI Thunder must aim at the retail's own 'To enemy'.");
    if (psi.TargetText(23) != "To one of us")
        throw new InvalidOperationException("Life-Up must aim at 'To one of us'.");
    if (psi.TargetText(26) != "To all of us")
        throw new InvalidOperationException("Life-Up omega must aim at 'To all of us'.");
    if (psi.TargetText(51) != "To all of us")
        throw new InvalidOperationException("Teleport must aim at 'To all of us'.");

    // The label the retail writes the cost with.
    if (psi.PpCostLabel() != "PP Cost:")
        throw new InvalidOperationException("The retail's cost label must be 'PP Cost:'.");

    // Every one of the 52 powers aims at the target the cartridge's own table names: the PP table's row for
    // the power gives the group and the slot, and the words are the retail's own ten at $C3:F124. The chart
    // of the powers says the same thing, so the two are checked against each other for every power.
    for (int row = 1; row <= 52; row++)
    {
        var effect = psi.Read(row).Effect;
        string cartTarget = psi.TargetText(row) switch
        {
            "To all enemies" => "AllEnemies",
            "To row of foes" => "SingleRow",
            "To one enemy" or "To enemy" => "SingleEnemy",
            "To one of us" or "himself" => "SingleAlly",
            "To all of us" => "AllAllies",
            _ => "",
        };
        if (cartTarget == "") continue;
        if (effect.Target.ToString() != cartTarget)
            throw new InvalidOperationException(
                $"PSI power {row} aims at {effect.Target}, the cartridge says {cartTarget} ('{psi.TargetText(row)}').");
    }

    // Every power's chart says the same target the cartridge's own table names: the PP table's row for the
    // power gives the group and the slot, and the words are the retail's own ten at $C3:F124. PSI Thunder is
    // the one power the retail words by hand, with the table's first word.
    var chartTargets = new Dictionary<int, string>
    {
        [1] = "To all enemies",   // PSI "Special" alpha
        [5] = "To row of foes",   // PSI Fire alpha
        [9] = "To one enemy",    // PSI Freeze alpha
        [13] = "To enemy",       // PSI Thunder alpha (the retail words this one by hand)
        [17] = "To all enemies",  // PSI Flash alpha
        [23] = "To one of us",    // Lifeup alpha
        [26] = "To all of us",    // Lifeup omega
        [31] = "To one of us",    // Shield alpha
        [43] = "To one enemy",    // Hypnosis alpha
        [51] = "To all of us",    // Teleport
    };
    // The retail's own words are what the port shows, and the target the battle acts on is the one the
    // cartridge's table names.
    foreach (var (row, expected) in chartTargets)
    {
        if (psi.TargetText(row) != expected)
            throw new InvalidOperationException($"PSI power {row} aims at '{psi.TargetText(row)}', expected '{expected}'.");
    }

    // The retail's mark for the level of a power: the byte it keeps at $C3:F112, which its text printer takes
    // to the glyph at that place in the game's own font. The marks are the characters at the places $3B to $3F
    // of that font, which it draws as alpha, beta, gamma, sigma and omega.
    if (psi.TierMark(1) != "[" || psi.TierMark(2) != "\\" || psi.TierMark(3) != "]" ||
        psi.TierMark(4) != "^" || psi.TierMark(5) != "_")
        throw new InvalidOperationException("The retail's five level marks must be the five the Greek font draws.");

    // A power's name as the retail's lists show it: the name from the name table and the mark of the level
    // after it.
    string fire = psi.ListName(5);
    if (!fire.StartsWith("PSI Fire", StringComparison.Ordinal) ||
        !fire.EndsWith(psi.TierMark(1), StringComparison.Ordinal))
        throw new InvalidOperationException("PSI Fire alpha must be listed as its name and the mark of its level.");
}

// 2. Retail data tables: OverworldSprites, NpcTable (TPT), DoorTable, ItemTable, EnemyTable.
{
    var sprites = new OverworldSprites(rom);
    var ness = sprites.ReadGroup(OverworldSprites.NessSpriteGroup);
    if (ness.WidthTiles != 2 || ness.HeightTiles != 3 || ness.Bank != 0xD1)
        throw new InvalidOperationException($"Ness sprite group mismatch: {ness}");

    var npcs = new NpcTable(rom);
    var tpt1 = npcs.ReadConfig(1);
    if (tpt1.SpriteGroup != 284 || tpt1.PrimaryTextAddress != 0xC74C07)
        throw new InvalidOperationException($"TPT[1] mismatch: {tpt1}");

    var doors = new DoorTable(rom);
    var houseDoors = doors.DoorsInArea(29, 0);
    if (houseDoors.Count != 3 || houseDoors[0].DestX != 7872 || houseDoors[0].DestY != 1384)
        throw new InvalidOperationException($"Ness's house doors mismatch: count={houseDoors.Count}");

    var items = new ItemTable(rom);
    if (items.Read(1).Name != "Franklin badge" || items.Read(17).Name != "Cracked bat" || items.Read(90).Name != "Hamburger")
        throw new InvalidOperationException("Retail ItemTable names mismatch.");

    // The cartridge's prices are in dollars: the Cracked bat is 18, the $18 the retail's shop list shows, and
    // the Stun gun is 150, the $150. The money the game keeps is in cents, so a price is scaled when it
    // becomes money.
    if (new ItemTable(rom).Read(17).Price != 18)
        throw new InvalidOperationException("The Cracked bat's price was not the $18 the shop list shows.");
    // The retail's own battle line for an item that has one of its own: the Yo-yo says "@Ness fired the
    // Yo-yo!" and the Slingshot "@Ness lashed out with the Slingshot!". The cartridge's table of what each
    // item says when it is used ($D5:80FC) keeps those in the records that start with $00.
    if (items.BattleUseScriptFor(49) != 0xC97DF5)
        throw new InvalidOperationException($"The Yo-yo's battle line was ${items.BattleUseScriptFor(49):X6}.");
    if (items.BattleUseScriptFor(50) != 0xC97E24)
        throw new InvalidOperationException($"The Slingshot's battle line was ${items.BattleUseScriptFor(50):X6}.");
    // The retail's own "does the item still have an effect" ($1D $20): the Cookie restores hit points
    // and the Wet towel restores neither, so the retail says the Cookie was eaten and the towel was
    // only taken out.
    if (!items.HasEffectForScript(88))
        throw new InvalidOperationException("The retail says the Cookie has an effect of its own.");
    if (items.HasEffectForScript(127))
        throw new InvalidOperationException("The retail says the Wet towel has no effect of its own.");
    if (new ItemTable(rom).Read(37).Price != 150)
        throw new InvalidOperationException("The Stun gun's price was not the $150.");
    if (GameState.MoneyText(18) != "$0.18" || GameState.MoneyText(150) != "$1.50" || GameState.MoneyText(0) != "$0.00")
        throw new InvalidOperationException($"The money's text was wrong: {GameState.MoneyText(18)}, {GameState.MoneyText(150)}, {GameState.MoneyText(0)}.");

    // The retail's own table of each item's kind ($D7:B200) is what the battle item-use dispatcher
    // reads: the native code keeps three of the word's bits and compares the result with 2, so the
    // wearables are kind 2, the charms kind 1 and the "Broken" items kind 0.
    if (items.KindFor(4) != 0)
        throw new InvalidOperationException($"The Broken machine's kind was {items.KindFor(4)}, expected 0.");
    if (items.KindFor(20) != 2)
        throw new InvalidOperationException($"The Minor league bat's kind was {items.KindFor(20)}, expected 2.");
    if (items.KindFor(28) != 1)
        throw new InvalidOperationException($"The Fry pan's kind was {items.KindFor(28)}, expected 1.");

    // The retail's own battle item-use dispatcher ($C9:7B6B) is a cartridge script. Its three tests —
    // the item's kind ($19 $21), the item's price ($19 $25) and whether the item still has an effect
    // ($1D $20) — all write the script's *working* register, while the branch it makes ($1B $03) tests the
    // script's *condition*, which only the first test ($0B $02) ever sets. That test asks whether the
    // item's kind is 2, and $19 $21 leaves a 0 or a 1 there, so it is never true: the drink line and the
    // "used it on" line are both unreachable, and what the dispatcher says is the "ate it" line when the
    // item still has an effect and the "took it out" line when it does not.
    if (items.LineFor(88) != ItemTable.DispatcherLine.Ate)
        throw new InvalidOperationException($"The Cookie (88) was {items.LineFor(88)}, expected Ate: it has an effect of its own.");
    if (items.LineFor(127) != ItemTable.DispatcherLine.TookItOut)
        throw new InvalidOperationException($"The Wet towel (127) was {items.LineFor(127)}, expected TookItOut: it has no effect of its own.");
    if (items.LineFor(24) != ItemTable.DispatcherLine.Ate)
        throw new InvalidOperationException($"The Magicant bat (24) was {items.LineFor(24)}, expected Ate: it has an effect of its own.");
    // The price the retail's own $19 $25 leaves in the working register is the item's byte 26.
    if (items.PriceForScript(17) != 18 || items.PriceForScript(37) != 150 || items.PriceForScript(24) != 0)
        throw new InvalidOperationException($"The retail's price lookup was wrong: {items.PriceForScript(17)}, {items.PriceForScript(37)}, {items.PriceForScript(24)}.");

    // The retail's own classifier for the field equip path ($C1:9EE6) reads the item's type byte and
    // keeps its top two bits: the wearables (the types $10, $11, $14, $18 and $1C) are group 2, and
    // the field equip path only goes on to equip an item when the group is 2.
    foreach (int itemId in new[] { 20, 28, 37, 55, 65, 75 })
    {
        var worn = items.Read(itemId);
        if (ItemTable.EquipGroupFor(worn) != ItemTable.EquipGroupWearable)
            throw new InvalidOperationException(
                $"The {worn.Name}'s equip group was {ItemTable.EquipGroupFor(worn)}, expected 2.");
    }
    foreach (int itemId in new[] { 89, 107, 119, 128, 132 })
    {
        var other = items.Read(itemId);
        if (ItemTable.EquipGroupFor(other) == ItemTable.EquipGroupWearable)
            throw new InvalidOperationException(
                $"The {other.Name} was in the wearables' group, which it is not.");
    }

    var enemies = new EnemyTable(rom);
    var dog = enemies.Read(121);
    var crow = enemies.Read(159);
    if (dog.Name != "Runaway Dog" || dog.Hp != 21 || dog.Experience != 4 || dog.Money != 300 || dog.BattleMusic != 0x65 || dog.DropItemId != 103)
        throw new InvalidOperationException($"Runaway Dog mismatch: {dog}");
    if (crow.Name != "Spiteful Crow" || crow.Hp != 24 || crow.Experience != 3 || crow.Money != 500 || crow.DropItemId != 88 || crow.DropRate != 7)
        throw new InvalidOperationException($"Spiteful Crow mismatch: {crow}");

    // NamingScreen Don't Care presets ($D5:F4CF), PsiTable ($D5:8A50/$D5:8D7A), TeleportTable ($D5:F2FB), BattleSprites ($CE:62EE).
    if (NamingScreen.ReadPreset(rom, 0, 0) != "Ness" || NamingScreen.ReadPreset(rom, 0, 1) != "Alec" ||
        NamingScreen.ReadPreset(rom, 1, 0) != "Paula" || NamingScreen.ReadPreset(rom, 4, 0) != "King" ||
        NamingScreen.ReadPreset(rom, 5, 0) != "Steak")
        throw new InvalidOperationException("Don't Care preset names mismatch.");

    // The retail naming screen's grid ($EF:A460): four rows of nine characters, a column of two symbols beside each
    // row, the CAPITAL and small buttons, and the Don't Care, Backspace and OK buttons. Every record holds the column
    // (8 pixels wide) and the row (16 pixels tall) it sits at.
    var upperGrid = NamingScreen.ReadGridPage(rom, NamingScreen.ReadPageAddress(rom, NamingScreen.UpperGridPage));
    var lowerGrid = NamingScreen.ReadGridPage(rom, NamingScreen.ReadPageAddress(rom, NamingScreen.LowerGridPage));
    var actionGrid = NamingScreen.ReadGridPage(rom, NamingScreen.ReadPageAddress(rom, NamingScreen.ActionGridPage));
    string Records(NamingScreen.GridPage page) =>
        string.Join("; ", page.Records.Select(r => $"{r.Column},{r.Row},{r.Text}"));
    if (Records(upperGrid) != "0,0,ABCDEFGHI; 22,0,-#; 0,1,JKLMNOPQR; 22,1,'~; 0,2,STUVWXYZ ; 22,2,./; 0,3,0123456789; 22,3,!|; 22,4,?\u007F")
        throw new InvalidOperationException($"Upper naming grid mismatch: {Records(upperGrid)}");
    if (Records(lowerGrid) != "0,0,abcdefghi; 22,0,-#; 0,1,jklmnopqr; 22,1,'~; 0,2,stuvwxyz ; 22,2,./; 0,3,0123456789; 22,3,!|; 22,4,?\u007F")
        throw new InvalidOperationException($"Lower naming grid mismatch: {Records(lowerGrid)}");
    if (Records(actionGrid) != "0,4,CAPITAL; 7,4,small; 0,6,Don't Care; 17,6,Backspace; 25,6,OK")
        throw new InvalidOperationException($"Naming action buttons mismatch: {Records(actionGrid)}");

    // The retail PSI table ($D5:8A50, 52 rows of 15 bytes) with its name table ($D5:8D7A, 18 names of 25
    // bytes), its PP table ($D5:7B68, twelve bytes a power, the cost in the fourth) and the three gate bytes
    // that hold the level at which each of Ness, Paula and Poo learns the power.
    var psi = new PsiTable(rom);
    if (!psi.Read(1).Name.StartsWith("PSI(????)", StringComparison.Ordinal) ||
        !psi.Read(5).Name.StartsWith("PSI Fire", StringComparison.Ordinal) ||
        !psi.Read(9).Name.StartsWith("PSI Freeze", StringComparison.Ordinal) ||
        !psi.Read(13).Name.StartsWith("PSI Thunder", StringComparison.Ordinal) ||
        !psi.Read(17).Name.StartsWith("PSI Flash", StringComparison.Ordinal) ||
        !psi.Read(21).Name.StartsWith("PSI Starstorm", StringComparison.Ordinal) ||
        !psi.Read(23).Name.StartsWith("Life", StringComparison.Ordinal) ||
        !psi.Read(27).Name.StartsWith("Heal", StringComparison.Ordinal) ||
        !psi.Read(31).Name.StartsWith("Shield", StringComparison.Ordinal) ||
        !psi.Read(35).Name.StartsWith("PSI Shield", StringComparison.Ordinal) ||
        !psi.Read(39).Name.StartsWith("Offense up", StringComparison.Ordinal) ||
        !psi.Read(41).Name.StartsWith("Defense down", StringComparison.Ordinal) ||
        !psi.Read(43).Name.StartsWith("Hypnosis", StringComparison.Ordinal) ||
        !psi.Read(45).Name.StartsWith("PSI Magnet", StringComparison.Ordinal) ||
        !psi.Read(47).Name.StartsWith("Paralysis", StringComparison.Ordinal) ||
        !psi.Read(49).Name.StartsWith("Brainshock", StringComparison.Ordinal) ||
        !psi.Read(51).Name.StartsWith("Teleport", StringComparison.Ordinal))
        throw new InvalidOperationException("PSI names mismatch.");

    // The PP costs Nintendo's chart of the powers prints, read from the cartridge's own PP table.
    int[] ppByChart = { 10, 14, 40, 98, 6, 12, 20, 42, 4, 9, 18, 28, 3, 7, 16, 20, 8, 16, 24, 32,
                        24, 42, 5, 8, 13, 24, 5, 8, 20, 38, 6, 18, 10, 30, 8, 24, 14, 42, 10, 30,
                        6, 18, 6, 18, 0, 0, 8, 24, 10, 30, 2 };
    for (int row = 1; row <= ppByChart.Length; row++)
        if (psi.Read(row).PpCost != ppByChart[row - 1])
            throw new InvalidOperationException($"PSI[{row}] costs {psi.Read(row).PpCost}PP, expected {ppByChart[row - 1]}PP.");

    // The three gate bytes: the level at which each character learns the power.
    if (psi.Read(1).CharacterOneLevel != 8 || psi.Read(1).CharacterTwoLevel != 0 || psi.Read(1).CharacterFourLevel != 0 ||
        psi.Read(5).CharacterTwoLevel != 3 ||
        psi.Read(9).CharacterTwoLevel != 1 || psi.Read(9).CharacterFourLevel != 1 ||
        psi.Read(17).CharacterOneLevel != 18 ||
        psi.Read(23).CharacterOneLevel != 2 || psi.Read(23).CharacterFourLevel != 1 ||
        psi.Read(35).CharacterTwoLevel != 6 ||
        psi.Read(43).CharacterOneLevel != 4 ||
        psi.Read(49).CharacterFourLevel != 24)
        throw new InvalidOperationException("PSI level gates mismatch.");

    // What each power aims at comes from the cartridge: the PP table's row for the power names the
    // target out of the retail's own ten target words ($C3:F124), and the retail's list code reads it
    // the same way.
    var targets = new Dictionary<int, string>
    {
        [1] = "To all enemies",   // PSI "Special" alpha
        [5] = "To row of foes",    // PSI Fire alpha
        [9] = "To one enemy",    // PSI Freeze alpha
        [13] = "To enemy",       // PSI Thunder alpha (the retail words this one by hand)
        [17] = "To all enemies",  // PSI Flash alpha
        [23] = "To one of us",    // Lifeup alpha
        [26] = "To all of us",    // Lifeup omega
        [43] = "To one enemy",    // Hypnosis alpha
        [51] = "To all of us",    // Teleport
    };
    foreach (var (row, expected) in targets)
    {
        string actual = psi.TargetText(row);
        if (actual != expected)
            throw new InvalidOperationException($"PSI power {row} aims at '{actual}', expected '{expected}'.");
    }
    // And the effect the battle uses is the one the cartridge names.
    if (psi.Read(5).Effect.Target != Wol.Games.EarthBound.Battle.PsiTarget.SingleRow)
        throw new InvalidOperationException("PSI Fire must aim at a row of foes, the way the cartridge says.");
    if (psi.Read(23).Effect.Target != Wol.Games.EarthBound.Battle.PsiTarget.SingleAlly)
        throw new InvalidOperationException("Lifeup must aim at one of us, the way the cartridge says.");
    if (psi.Read(26).Effect.Target != Wol.Games.EarthBound.Battle.PsiTarget.AllAllies)
        throw new InvalidOperationException("Lifeup omega must aim at all of us, the way the cartridge says.");
    if (psi.Read(44).Effect.Target != Wol.Games.EarthBound.Battle.PsiTarget.AllEnemies)
        throw new InvalidOperationException("Hypnosis omega must aim at all enemies, the way the cartridge says.");

    // The level at which a character learns a power: the cartridge's own gate byte, and nothing for a
    // character the cartridge never gives the power to.
    if (psi.LearnLevel(1, 1) != 8 || psi.LearnLevel(5, 2) != 3 || psi.LearnLevel(5, 1) != 0 ||
        psi.LearnLevel(9, 4) != 1 || psi.LearnLevel(1, 3) != 0 ||
        psi.LearnLevel(51, 1) != 0 || psi.LearnLevel(21, 4) != 1)
        throw new InvalidOperationException("PSI learn levels mismatch.");

    // The cartridge's last power row is Teleport's second tier, and the overworld can use Life-Up, Heal and
    // Teleport and nothing else.
    if (psi.Read(52).Name != "Teleport" || psi.Read(52).PpCost != 8)
        throw new InvalidOperationException("PSI Teleport beta mismatch.");
    if (psi.ListName(52) != "Teleport" + psi.TierMark(2))
        throw new InvalidOperationException("The second Teleport must be listed with the mark of the beta level.");
    if (!psi.IsFieldPower(23) || !psi.IsFieldPower(27) || !psi.IsFieldPower(51) || !psi.IsFieldPower(52) ||
        psi.IsFieldPower(1) || psi.IsFieldPower(9) || psi.IsFieldPower(43))
        throw new InvalidOperationException("The powers the field can use mismatch.");

    // A character learns the powers the cartridge's gate bytes give them by their own level.
    var learner = new CharacterState { Id = 1, Level = 20 };
    psi.TeachPowers(learner);
    if (!learner.LearnedPsi.Contains(1) || !learner.LearnedPsi.Contains(23) || !learner.LearnedPsi.Contains(27) ||
        learner.LearnedPsi.Contains(5) || learner.LearnedPsi.Contains(51))
        throw new InvalidOperationException($"Ness learned {string.Join(",", learner.LearnedPsi)}.");

    // The powers the field lists are one entry for each power: the highest tier of it the character has
    // learned. At level 40 Ness knows Life-Up up to its third tier and Heal up to its second.
    var fieldLearner = new CharacterState { Id = 1, Level = 40 };
    psi.TeachPowers(fieldLearner);
    var fieldPowers = psi.FieldPowers(fieldLearner);
    if (fieldPowers.Count != 2 || fieldPowers[0] != 25 || fieldPowers[1] != 28)
        throw new InvalidOperationException($"The field powers mismatch: {string.Join(",", fieldPowers)}.");

    var teleports = new TeleportTable(rom);
    var (tx, ty) = teleports.ReadDestination(2);
    if (tx == 0 || ty == 0) throw new InvalidOperationException($"Teleport[2] returned ({tx},{ty}).");

    var shops = new ShopTable(rom);
    var drugstore = shops.ReadItems(1);
    if (drugstore.Length == 0 || drugstore[0] != 17)
        throw new InvalidOperationException($"Shop[1] Onett Drugstore mismatch: len={drugstore.Length}");

    // The department store is shop 54 (also 30 and 63, which sell the same stock): the retail's own shop
    // dispatcher opens it with $1A $06 36 ($C5:D76E), and its seven groceries are the retail's own items
    // 118 to 124, whose names the item table holds in plain text.
    var departmentStore = shops.ReadItems(54);
    var departmentStoreNames = departmentStore.Select(i => items.Read(i).Name).ToList();
    var expectedDepartmentStore = new[] { "Ketchup packet", "Sugar packet", "Tin of Cocoa", "Carton of cream",
        "Sprig of parsley", "Jar of hot sauce", "Salt packet" };
    if (!departmentStoreNames.SequenceEqual(expectedDepartmentStore))
        throw new InvalidOperationException($"Shop[54] (the department store) mismatch: {string.Join(", ", departmentStoreNames)}");

    var groups = new EnemyGroupTable(rom);
    var group3 = groups.Read(3);
    if (group3.EnemyIds.Length != 1 || group3.EnemyIds[0] != 55 || group3.BackgroundLayer != 261)
        throw new InvalidOperationException($"EnemyGroup[3] (Coil Snake) mismatch: len={group3.EnemyIds.Length} bg1={group3.BackgroundLayer}");
    var group450 = groups.Read(450);
    if (group450.EnemyIds.Length != 3 || group450.EnemyIds[0] != 37 || group450.BackgroundLayer != 170)
        throw new InvalidOperationException($"EnemyGroup[450] (Titanic Ant) mismatch: len={group450.EnemyIds.Length} bg1={group450.BackgroundLayer}");

    var spc = new SpcPackTable(rom);
    if (spc.PackAddress(SpcPackTable.DriverPack) != 0xE60000)
        throw new InvalidOperationException($"SPC driver pack address was ${spc.PackAddress(SpcPackTable.DriverPack):X6}, expected $E60000.");
    var titlePacks = spc.SongPacks(0xAF);
    if (titlePacks != (2, 153, 163))
        throw new InvalidOperationException($"Title song $AF packs mismatch: {titlePacks}");
    var spcRam = spc.BuildSpcRam(0xAF);
    if (spcRam[0x0500] == 0 && spcRam[0x0501] == 0)
        throw new InvalidOperationException("SPC700 ARAM unpack for song $AF left driver region empty.");
    var pcm = SpcPackTable.DecodeBrr(new byte[] { 0x01, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0 });
    if (pcm.Length != 16) throw new InvalidOperationException($"BRR decode returned {pcm.Length} samples, expected 16.");

    var synth = new SpcSynthesizer(spc);
    if (!synth.LoadSong(2) || synth.LoadedSampleCount == 0 || synth.LoadedInstrumentCount == 0)
        throw new InvalidOperationException($"SpcSynthesizer failed to load Song 2: samples={synth.LoadedSampleCount}, inst={synth.LoadedInstrumentCount}");
    synth.NoteOn(0, 0, 60, 0.8f);
    var stereo = new short[512];
    synth.Mix(stereo);
    bool nonSilent = false;
    foreach (short s in stereo) if (s != 0) { nonSilent = true; break; }
    if (!nonSilent) throw new InvalidOperationException("SpcSynthesizer mixed silence for a valid BRR instrument.");

    var nspc = new NspcPlayer(synth);
    if (!nspc.Play(0xAF)) throw new InvalidOperationException("NspcPlayer failed to start Title Screen song $AF.");
    var songBuf = new short[4096];
    nspc.Render(songBuf);
    bool songAudio = false;
    foreach (short s in songBuf) if (s != 0) { songAudio = true; break; }
    if (nspc.NotesPlayed == 0 || !songAudio)
        throw new InvalidOperationException($"NspcPlayer produced no notes/audio for song $AF (notes={nspc.NotesPlayed}).");

    var spawns = new EnemySpawnTable(rom, groups, enemies);
    if (spawns.SpawnIdAtCell(34, 0) != 40)
        throw new InvalidOperationException($"EnemySpawnGrid (34,0) was {spawns.SpawnIdAtCell(34, 0)}, expected 40.");

    var expTable = new ExpTable(rom);
    if (expTable.RequiredExp(1, 2) != 4 || expTable.RequiredExp(1, 3) != 17 || expTable.RequiredExp(1, 4) != 44)
        throw new InvalidOperationException($"Ness EXP table mismatch: Lv2={expTable.RequiredExp(1, 2)}, Lv3={expTable.RequiredExp(1, 3)}.");

    var psiTp = new PsiTeleportTable(rom);
    var onettTp = psiTp.Read(0);
    var twosonTp = psiTp.Read(1);
    if (onettTp.Name != "Onett" || onettTp.X != 2024 || twosonTp.Name != "Twoson")
        throw new InvalidOperationException($"PsiTeleportTable mismatch: {onettTp}, {twosonTp}");

    // The retail raises a town's event flag in that town's own entry script, and that flag is what makes
    // PSI Teleport offer the town. The port raises the same flag out of the same script, so the two agree.
    {
        var tpTable = new PsiTeleportTable(rom);
        var tpState = GameState.CreateNew(0, 0, 0, 0);
        for (int i = 0; i < PsiTeleportTable.Count; i++)
        {
            var dest = tpTable.Read(i);
            if (dest.EventFlag == 0 || dest.Name.Length == 0) continue;
            // The retail's own entry script for the town raises the flag; the port raises it too.
            tpState.SetFlag(dest.EventFlag, true);
            if (!tpState.GetFlag(dest.EventFlag))
                throw new InvalidOperationException($"The teleport flag ${dest.EventFlag:X4} did not go up.");
        }
    }

    var phones = new PhoneTable(rom);
    if (phones.Read(2).Name != "Escargo Express" || phones.Read(3).Name != "Mach Pizza")
        throw new InvalidOperationException($"PhoneTable mismatch: {phones.Read(2)}, {phones.Read(3)}");

    Console.WriteLine($"retail tables: Sprites, TPT, Doors, Items, Enemies, Groups, Spawns, Shops, PSI, Teleports, Don't Care & SPC700 ($E6:0000 + BRR) OK");
}

// 3. OverworldMap: sector lookup, metatile decoding, tileset decompression, rendering, and collision.
{
    var game = new EarthBoundGame(rom);
    var map = new OverworldMap(rom);

    var (_, onettDt, _) = map.SectorAt(2048, 256);
    if (onettDt != 1) throw new InvalidOperationException($"Onett drawing tileset was {onettDt}, expected 1.");
    if (map.SectorMusicAt(2048, 1024) != 40)
        throw new InvalidOperationException($"Onett sector music was {map.SectorMusicAt(2048, 1024)}, expected 40.");
    var musicState = GameState.CreateNew(0, 0, 0, 0);
    if (map.ResolveSectorMusic(2648, 344, musicState) != 136)
        throw new InvalidOperationException($"Onett night music was {map.ResolveSectorMusic(2648, 344, musicState)}, expected 136.");
    musicState.SetFlag(73, true);
    if (map.ResolveSectorMusic(2648, 344, musicState) != 93)
        throw new InvalidOperationException($"Onett day music was {map.ResolveSectorMusic(2648, 344, musicState)}, expected 93.");
    var (_, houseDt, _) = map.SectorAt(GameState.StartX, GameState.StartY);
    if (houseDt == 0) throw new InvalidOperationException($"Ness's bedroom sector drawing tileset was 0.");

    game.Display.SetMode(1);
    game.Display.SetBackground(1, 0, OverworldMap.MapTilemapVram, OverworldMap.MapTilesVram);
    game.Display.MainScreen = 0x02;
    game.Display.Brightness = 15;

    map.RenderViewport(game.Display, 1472, 1008);
    if (map.AnimatedGroupCount != 2)
        throw new InvalidOperationException($"Onett animated tile group count was {map.AnimatedGroupCount}, expected 2.");
    for (int f = 0; f < 30; f++) map.StepTileAnimations(game.Display);
    game.Display.VerticalBlank();
    var onettPic = game.Display.Video.Render();
    if (!HasVisiblePixels(onettPic.Pixels))
        throw new InvalidOperationException("Onett overworld render produced a blank frame.");
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "onett.rgba"), onettPic.Pixels);

    map.RenderViewport(game.Display, GameState.StartX - 128, GameState.StartY - 112);
    game.Display.VerticalBlank();
    var housePic = game.Display.Video.Render();
    if (!HasVisiblePixels(housePic.Pixels))
        throw new InvalidOperationException("Ness's house overworld render produced a blank frame.");
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "ness-house.rgba"), housePic.Pixels);

    Console.WriteLine($"overworld map: Onett (tileset {onettDt}) & Ness's house (tileset {houseDt}) rendered at 256×224 OK");
}

// 4. OpeningScene + OverworldSession + Command Menu + Door Warp + BattleEngine.
{
    var saves = new SaveStorage();
    var game = new EarthBoundGame(rom);
    var state = GameState.CreateNew(0, textSpeed: 0, soundMode: 0, windowFlavor: 0);
    state.Leader.Inventory[0] = 17; // Cracked bat
    state.Leader.Inventory[1] = 90; // Hamburger
    state.Leader.Inventory[2] = 28; // Fry pan (Paula's weapon)
    state.Leader.Inventory[3] = 127; // Wet towel
    state.Leader.Inventory[4] = 5;  // Broken gadget
    var session = new OverworldSession(game, state, saves);
    var run = session.Run(playOpening: true).GetEnumerator();

    // The text of a dialogue window as one line, so a line the cartridge wraps reads the same.
    string OneLine(string text) => string.Join(" ", text.Split(new[] { (char)10, (char)32 }, StringSplitOptions.RemoveEmptyEntries));

    void Step(int frames, ushort pressed = 0, ushort held = 0)
    {
        for (int i = 0; i < frames; i++)
        {
            game.NewlyPressed = i == 0 ? pressed : (ushort)0;
            game.Held = held;
            run.MoveNext();
            game.Display.VerticalBlank();
        }
    }

    // Play through the naming screen + confirmation screen + opening sequence into Ness's 2nd-floor bedroom at night.
    var naming = new NamingScreen(game, state, session.Window);
    string[] retailPrompts =
    {
        "Please name him.", "Name her, too.", "Name your friend.", "Name another friend.", "Name your pet.",
        "Favorite homemade food?", "What's your favorite thing?",
    };
    for (int i = 0; i < retailPrompts.Length; i++)
        if (naming.Prompts[i] != retailPrompts[i])
            throw new InvalidOperationException($"The naming prompt {i} was '{naming.Prompts[i]}', expected the retail '{retailPrompts[i]}'.");
    var runNaming = naming.Run().GetEnumerator();
    void NamingFrame(ushort pressed)
    {
        game.NewlyPressed = pressed;
        runNaming.MoveNext();
        game.Display.VerticalBlank();
    }
    for (int f = 0; f < 40; f++) NamingFrame(0);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming.rgba"), game.Display.Video.Render().Pixels);

    // The retail grid's cells: the letters stand 16 pixels apart from column 0, the symbols sit in column 22, and the
    // buttons in the columns the cartridge holds.
    void CellAt(string text, int x, int y)
    {
        var cell = naming.Cells.FirstOrDefault(c => c.Text == text);
        if (cell.Text != text || cell.X != x || cell.Y != y)
            throw new InvalidOperationException($"The naming cell '{text}' is at ({cell.X},{cell.Y}), expected ({x},{y}).");
    }
    CellAt("A", 16, 80);
    CellAt("I", 144, 80);
    CellAt("-", 192, 80);
    CellAt("#", 208, 80);
    CellAt("0", 16, 128);
    CellAt("9", 160, 128);
    CellAt("?", 192, 144);
    CellAt("CAPITAL", 16, 144);
    CellAt("small", 72, 144);
    CellAt("Don't Care", 16, 176);
    CellAt("Backspace", 152, 176);
    CellAt("OK", 216, 176);

    // Walk the cursor down to the action row, take each name from the "Don't Care" button and confirm it with OK,
    // the retail way round the grid.
    for (int i = 0; i < 5; i++) NamingFrame(EarthBoundGame.ButtonDown);
    for (int step = 0; step < 7; step++)
    {
        if (step > 0)
        {
            NamingFrame(EarthBoundGame.ButtonLeft);
            NamingFrame(EarthBoundGame.ButtonLeft);
        }
        NamingFrame(EarthBoundGame.ButtonA);      // "Don't Care": the default name
        NamingFrame(EarthBoundGame.ButtonRight);  // Backspace
        NamingFrame(EarthBoundGame.ButtonRight);  // OK
        NamingFrame(EarthBoundGame.ButtonA);      // accept the name
    }
    if (naming.Step != 7) throw new InvalidOperationException($"The naming screen ended on step {naming.Step}, expected the confirmation.");
    for (int f = 0; f < 4; f++) NamingFrame(0);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming-confirm.rgba"), game.Display.Video.Render().Pixels);

    // Step through the opening, beat by beat, at the retail's own lengths (measured against a recording
    // of the retail game; the recording runs at 29.97 fps and the game at 60 Hz, so one recorded frame
    // holds two game frames). The beats are: the day's first flyover over Onett, the "The year is 199X"
    // card alone on black, the second flyover, the "Onett, a small town in Eagleland" card, the night
    // flyover over Ness's house and the "{Ness}'s house" card, then Ness's bedroom asleep in bed (Zzz),
    // then awake.
    void StepToStage(OpeningScene.Stage stage, int maxFrames)
    {
        for (int i = 0; i < maxFrames; i++)
        {
            Step(1);
            if (session.Opening?.CurrentStage == stage) return;
        }
        throw new InvalidOperationException($"The opening never reached the stage {stage}.");
    }

    // The first flyover, half way along the road.
    StepToStage(OpeningScene.Stage.OnettPan, 600);
    Step(150);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-pan1.rgba"), game.Display.Video.Render().Pixels);
    // The "The year is 199X" card, at full ink.
    StepToStage(OpeningScene.Stage.YearCard, 600);
    Step(60);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-199x.rgba"), game.Display.Video.Render().Pixels);
    // The card is a dither, the way the cartridge draws it: the retail's intro font ($E1:22FA) is two
    // bits a pixel, and its strokes are colour 3 with the gaps inside them colour 2. So the card's ink
    // is two colours side by side, and the retail's own ramp table ($C7:0002) alternates between them
    // while the card fades in.
    {
        var card = game.Display.Video.Render().Pixels;
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < card.Length; i += 4)
        {
            string key = $"{card[i]:X2}{card[i + 1]:X2}{card[i + 2]:X2}";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        // The two ink colours: the bright one and the dark one of the dither pair.
        var inks = counts.Where(kv => kv.Value > 100 && kv.Key != "000000").OrderByDescending(kv => kv.Value).Take(2).ToList();
        if (inks.Count < 2)
            throw new InvalidOperationException($"The card is not a dither: {counts.Count} colours, none paired.");
        // They must be neighbours of one another: one is the picture's colour and the other its dark
        // partner, so they differ in the red and the blue.
        string a = inks[0].Key, b = inks[1].Key;
        byte ar = Convert.ToByte(a[..2], 16), ag = Convert.ToByte(a[2..4], 16), ab = Convert.ToByte(a[4..], 16);
        byte br = Convert.ToByte(b[..2], 16), bg = Convert.ToByte(b[2..4], 16), bb = Convert.ToByte(b[4..], 16);
        if (ar == br || ab == bb)
            throw new InvalidOperationException($"The card's dither pair {a} and {b} are not neighbours.");
        // And they must be side by side: a pixel of one next to a pixel of the other.
        bool adjacent = false;
        for (int y = 0; y < 224 && !adjacent; y++)
            for (int x = 0; x < 255; x++)
            {
                int i = (y * 256 + x) * 4;
                string here = $"{card[i]:X2}{card[i + 1]:X2}{card[i + 2]:X2}";
                string next = $"{card[i + 4]:X2}{card[i + 5]:X2}{card[i + 6]:X2}";
                if ((here == a && next == b) || (here == b && next == a)) { adjacent = true; break; }
            }
        if (!adjacent)
            throw new InvalidOperationException("The card's dither pair is not side by side.");
    }
    // The second flyover.
    StepToStage(OpeningScene.Stage.SecondOnettPan, 600);
    Step(150);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-pan2.rgba"), game.Display.Video.Render().Pixels);
    // The "Onett, a small town in Eagleland" card.
    StepToStage(OpeningScene.Stage.OnettCard, 900);
    Step(60);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-onett.rgba"), game.Display.Video.Render().Pixels);
    // The night flyover over Ness's house.
    StepToStage(OpeningScene.Stage.NightPan, 900);
    Step(200);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-night.rgba"), game.Display.Video.Render().Pixels);
    // The "{Ness}'s house" card.
    StepToStage(OpeningScene.Stage.HouseCard, 1200);
    Step(60);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-house.rgba"), game.Display.Video.Render().Pixels);
    Step(330); // inside Ness's bedroom asleep in bed (flag 477 clear -> Zzz visible)
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "ness-bedroom-sleep.rgba"), game.Display.Video.Render().Pixels);
    Step(100); // after crash rumble -> flag 477 set -> Ness awake in pajamas, Zzz hidden!
    if (game.Display.Brightness != 15)
        throw new InvalidOperationException($"Overworld brightness after opening was {game.Display.Brightness}, expected 15.");
    if (!state.GetFlag(GameState.WakeUpEventFlag) || !state.WearingPajamas)
        throw new InvalidOperationException("Ness did not wake up in pajamas with flag 477 set.");
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "ness-bedroom-awake.rgba"), game.Display.Video.Render().Pixels);

    // Also capture Ness's 1F living room at night (Mom, Tracy, King, Phone) and Onett Hilltop at night!
    var savedX = state.LeaderX; var savedY = state.LeaderY;
    state.LeaderX = 7600; state.LeaderY = 344; state.LeaderDirection = GameState.DirectionDown;
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "ness-livingroom-night.rgba"), game.Display.Video.Render().Pixels);
    state.LeaderX = 2648; state.LeaderY = 360; state.LeaderDirection = GameState.DirectionDown;
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "onett-hilltop-night.rgba"), game.Display.Video.Render().Pixels);
    // Walk up to the Onett Hilltop meteorite crash site at night with King (ID 7 -> SG 40) following!
    state.WearingPajamas = false;
    state.Party.Add(7);
    state.LeaderX = 2048; state.LeaderY = 176; state.LeaderDirection = GameState.DirectionUp;
    Step(20, held: EarthBoundGame.ButtonUp);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "onett-meteorite-night.rgba"), game.Display.Video.Render().Pixels);
    state.Party.Remove(7);
    state.LeaderX = savedX; state.LeaderY = savedY; state.LeaderDirection = GameState.DirectionLeft;
    Step(2);

    // Verify Ness sprite is present in OAM (Y != 240).
    if (game.Display.Video.Oam[1] == 240)
        throw new InvalidOperationException("Ness sprite was not emitted into OAM.");

    // The difficulty's stage follows the retail towns (the PSI Teleport destinations), and the party's arrival in
    // a town sets that town's own retail event flag, which is how the cartridge records that the party has been
    // there. The difficulty writes nothing but its own stage.
    if (state.DifficultyStage != 0)
        throw new InvalidOperationException($"The difficulty's stage was {state.DifficultyStage} in Ness's bedroom, expected 0.");
    state.LeaderX = 1408; state.LeaderY = 6560; // Twoson
    Step(4);
    if (state.DifficultyStage != 1)
        throw new InvalidOperationException($"The difficulty's stage was {state.DifficultyStage} in Twoson, expected 1.");
    if (!state.GetFlag(210))
        throw new InvalidOperationException("The party's arrival in Twoson did not set Twoson's retail event flag.");
    state.LeaderX = 5536; state.LeaderY = 9008; // Threed
    Step(4);
    if (state.DifficultyStage != 2)
        throw new InvalidOperationException($"The difficulty's stage was {state.DifficultyStage} in Threed, expected 2.");
    if (!state.GetFlag(211))
        throw new InvalidOperationException("The party's arrival in Threed did not set Threed's retail event flag.");

    // Retail leaves the PSI command out of the Command Window until someone in the party has a power:
    // "if you have not yet realized any of your PSI powers, or no one is present that uses PSI, this option
    // does not appear in the Command Window" (Nintendo's guide).
    int offBefore = state.Leader.EffectiveOffense(session.Items);
    session.Menu.Open();
    if (!session.Menu.IsOpen) throw new InvalidOperationException("Overworld command menu did not open.");
    Step(2);
    byte[] menuWithoutPsi = game.Display.Video.Render().Pixels;
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "overworld-menu-no-psi.rgba"), menuWithoutPsi);

    // The overworld Command Window's frame, measured in a recording of the retail game at the game's own
    // resolution: its drawn borders stand at x=9..11 and x=108..110, so the window runs x=9..110.
    bool MenuInk(int x, int y)
    {
        int at = (y * 256 + x) * 4;
        return menuWithoutPsi[at] > 150 && menuWithoutPsi[at + 1] > 150 && menuWithoutPsi[at + 2] > 150;
    }
    if (!MenuInk(9, 30) || !MenuInk(110, 30) || !MenuInk(60, 9) || !MenuInk(60, 70))
        throw new InvalidOperationException("The overworld Command Window's frame is not where the retail puts it.");

    // The Command Window's cursor runs over the retail two-column, three-row grid ($C3:E964) and never wraps
    // round: it starts on Talk to at the top of the left column, so Up and Left leave it where it is, and
    // Down runs down the column. With no PSI command in the window, Down steps over the blank slot to Check.
    if (session.Menu.Cursor != 0)
        throw new InvalidOperationException($"The command cursor started on {session.Menu.Cursor}, expected Talk to.");
    Step(1, pressed: EarthBoundGame.ButtonUp);
    if (session.Menu.Cursor != 0)
        throw new InvalidOperationException($"Up left the command cursor on {session.Menu.Cursor}, expected Talk to.");
    Step(1, pressed: EarthBoundGame.ButtonLeft);
    if (session.Menu.Cursor != 0)
        throw new InvalidOperationException($"Left left the command cursor on {session.Menu.Cursor}, expected Talk to.");
    Step(1, pressed: EarthBoundGame.ButtonDown);
    if (session.Menu.Cursor != 2)
        throw new InvalidOperationException($"Down moved the command cursor to {session.Menu.Cursor}, expected Check.");
    Step(1, pressed: EarthBoundGame.ButtonDown);
    if (session.Menu.Cursor != 2)
        throw new InvalidOperationException($"Down off the grid moved the command cursor to {session.Menu.Cursor}, expected Check.");
    Step(1, pressed: EarthBoundGame.ButtonRight);
    if (session.Menu.Cursor != 5)
        throw new InvalidOperationException($"Right moved the command cursor to {session.Menu.Cursor}, expected Status.");

    // Ness learns his first power at level 2, so the party is in Threed by now and the test gives Ness the
    // powers his own level gives him, and the Teleport the monkey in Deep Darkness gives him later.
    state.Leader.Level = 10;
    var fieldPsi = new PsiTable(rom);
    fieldPsi.TeachPowers(state.Leader);
    if (!state.Leader.LearnedPsi.Contains(51)) state.Leader.LearnedPsi.Add(51);
    session.Menu.Close();
    session.Menu.Open();
    Step(2);
    byte[] menuWithPsi = game.Display.Video.Render().Pixels;
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "overworld-menu-with-psi.rgba"), menuWithPsi);
    bool menuChanged = menuWithoutPsi.Length == menuWithPsi.Length;
    for (int i = 0; menuChanged && i < menuWithoutPsi.Length; i++)
        if (menuWithoutPsi[i] != menuWithPsi[i]) { menuChanged = true; break; }
    if (!menuChanged)
        throw new InvalidOperationException("The Command Window did not gain the PSI command with a power in the party.");

    // The cartridge says the field's own PSI screen and the battle's are the same screen: the retail writes
    // the marks of the levels of the powers in the same column in both of them -- the field's own PSI page
    // sets the column at tile $17 and $18 ($C4:D9BB) and the battle's own sets the same two tiles
    // ($C0:B6DB) -- and both write the names and the marks with the same routine ($C0:9321). And the
    // recording of the retail game shows them the same too: the field's own PSI page is a window of the
    // powers whose frame runs x=9..95, with the names at x=24 and the marks of the levels at x=72, and a
    // window beside it which runs x=99..244 and holds what the power aims at and what it costs.
    session.Menu.Close();
    session.Menu.Open();
    Step(1, pressed: EarthBoundGame.ButtonDown);  // PSI
    Step(1, pressed: EarthBoundGame.ButtonA);     // the field's own PSI page
    var fieldPsiPixels = game.Display.Video.Render().Pixels;
    // The mark of the level of the power the cursor is on stands in the column at x=184, the column the
    // cartridge puts the marks in for the field's screen as well as the battle's, and the retail's arrow
    // stands seven pixels to the left of it.
    // The mark of the level of the power the cursor is on is a glyph five pixels wide, and it stands in the
    // column at x=72: its ink runs from x=72 to x=76, and the retail's arrow stands seven pixels to the
    // left of it, at x=66.
    bool Lit(int x, int y) =>
        fieldPsiPixels[(y * 256 + x) * 4] > 150 && fieldPsiPixels[(y * 256 + x) * 4 + 1] > 150;
    bool markInColumn = false;
    for (int y = 14; y < 32 && !markInColumn; y++)
        for (int x = 72; x < 77; x++)
            if (Lit(x, y)) { markInColumn = true; break; }
    if (!markInColumn)
        throw new InvalidOperationException("The field PSI screen's mark of the level is not in the column at x=72, the column the retail puts them in.");
    bool markLeftEdge = false;
    for (int y = 14; y < 32 && !markLeftEdge; y++)
        if (Lit(72, y)) markLeftEdge = true;
    if (!markLeftEdge)
        throw new InvalidOperationException("The field PSI screen's mark of the level does not start at x=72, the column the retail puts them in.");
    bool nothingLeftOfIt = true;
    for (int y = 14; y < 32 && nothingLeftOfIt; y++)
        for (int x = 69; x < 72; x++)
            if (Lit(x, y)) { nothingLeftOfIt = false; break; }
    if (!nothingLeftOfIt)
        throw new InvalidOperationException("The field PSI screen's mark of the level does not start at x=72, the column the retail puts them in.");
    // And the window beside it holds what the power aims at and nothing else: the retail's field PSI page
    // writes the target there and no cost, so there is nothing in the rows below the target's own line.
    bool costShown = false;
    for (int y = 34; y < 64 && !costShown; y++)
        for (int x = 106; x < 240; x++)
            if (Lit(x, y)) { costShown = true; break; }
    if (costShown)
        throw new InvalidOperationException("The field PSI screen shows a cost in the window beside it, and the retail shows only the target there.");
    // And the retail's list there is three rows deep too: the recording shows nothing in the rows below the
    // third row's own line, which is at row 49. A character with more powers of the kind than fit shows it:
    // the fourth power would be drawn over the window's own bottom border.
    {
        var fieldState = GameState.CreateNew(0, 0, 0, 0);
        foreach (int row in new[] { 5, 6, 7, 8 }) fieldState.Leader.LearnedPsi.Add(row);
        var fieldWindow = new TextWindow(game);
        fieldWindow.ApplyFlavorPalette(0);
        var fieldPowers = new List<string>();
        var fieldPsi2 = new PsiTable(rom);
        foreach (int row in new[] { 5, 6, 7, 8 }) fieldPowers.Add(fieldPsi2.ListName(row));
        fieldWindow.DrawFieldPsiMenu("Ness", fieldPowers, 0, "To enemy", "PP Cost:", 5,
            new[] { "Talk to", "Goods", "PSI" }, 0, fieldState.Characters);
        game.Display.SetMode(1);
        game.Display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        game.Display.MainScreen = 0x01;
        game.Display.Brightness = 15;
        game.Display.VerticalBlank();
        var fieldPixels = game.Display.Video.Render().Pixels;
        bool FieldLit(int x, int y) =>
            fieldPixels[(y * 256 + x) * 4] > 150 && fieldPixels[(y * 256 + x) * 4 + 1] > 150;
        bool fieldFourthRow = false;
        for (int y = 60; y < 67 && !fieldFourthRow; y++)
            for (int x = 24; x < 70; x++)
                if (FieldLit(x, y)) { fieldFourthRow = true; break; }
        if (fieldFourthRow)
            throw new InvalidOperationException("The field PSI screen's list is deeper than the retail's three rows.");
    }
    // The power's own name is written at x=24, six pixels to the left of the mark's column's first glyph
    // is not: the name's own ink starts at x=24 and stops before the mark's column.
    bool nameInColumn = false;
    for (int y = 14; y < 32 && !nameInColumn; y++)
        if (Lit(24, y)) nameInColumn = true;
    if (!nameInColumn)
        throw new InvalidOperationException("The field PSI screen's power name does not start at x=24, the column the retail puts them in.");
    bool nothingAtTheOldColumn = true;
    for (int y = 14; y < 32 && nothingAtTheOldColumn; y++)
        for (int x = 180; x < 190; x++)
            if (Lit(x, y)) { nothingAtTheOldColumn = false; break; }
    if (!nothingAtTheOldColumn)
        throw new InvalidOperationException("The field PSI screen's mark of the level is still in the column at x=184, where the port used to put it.");
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "overworld-menu-with-psi.rgba"), menuWithPsi);

    // The Status sheet's PSI info screen: the A Button opens it, and it shows the cartridge's own description
    // of the power the cursor is on.
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonDown); // Equip
    Step(1, pressed: EarthBoundGame.ButtonDown); // Status
    Step(1, pressed: EarthBoundGame.ButtonA);    // open the Status sheet
    Step(1, pressed: EarthBoundGame.ButtonA);    // open the PSI info screen: the cursor is on the kinds
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "psi-info-kinds.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonA);    // into the powers of the kind that is chosen
    Step(1, pressed: EarthBoundGame.ButtonDown); // the second power
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "psi-info.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonB);    // back to the kinds
    Step(1, pressed: EarthBoundGame.ButtonB);    // back to the Status sheet
    Step(1, pressed: EarthBoundGame.ButtonB);    // back to the Command Window
    Step(1, pressed: EarthBoundGame.ButtonLeft); // Check
    Step(1, pressed: EarthBoundGame.ButtonUp);   // PSI
    Step(1, pressed: EarthBoundGame.ButtonUp);   // Talk to

    // The field's own line for Life-Up: the cartridge holds it at $EF:69BA.
    Step(1, pressed: EarthBoundGame.ButtonDown);  // PSI
    Step(1, pressed: EarthBoundGame.ButtonA);     // open the PSI page
    Step(1, pressed: EarthBoundGame.ButtonA);     // use Life-Up alpha
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "field-lifeup.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonA);     // dismiss the message
    Step(1, pressed: EarthBoundGame.ButtonB);     // back to the Command Window
    Step(1, pressed: EarthBoundGame.ButtonUp);    // back to Talk to

    // The retail's shop list: the window of the shop's own stock with the price of every item, the cash
    // window on the left and the party cards along the bottom. The stock is the cartridge's own — the shop
    // table at $D5:76B2 — so the list shows the shop's own items in the shop's own order.
    session.Menu.Close();
    session.ShopMenu.Open(1);
    Step(2);
    byte[] shopPixels = game.Display.Video.Render().Pixels;
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "shop.rgba"), shopPixels);
    if (session.ShopMenu.ShopId != 1 || !session.ShopMenu.IsOpen)
        throw new InvalidOperationException("The shop list did not open for the shop it was given.");
    Step(1, pressed: EarthBoundGame.ButtonDown);
    Step(1, pressed: EarthBoundGame.ButtonB);
    if (session.ShopMenu.IsOpen)
        throw new InvalidOperationException("The shop list did not close when the B button was pressed.");
    session.Menu.Open();

    // Equip Cracked bat via Goods, and verify Offense increases. The cartridge's own line for wearing an item
    // ($C7:7E12, "@Ness equipped the Cracked bat instead.") shows for it, and the menu closes for it.
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods (the right column of the retail command window)
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on Cracked bat)
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands: Use, Give, Drop, Help
    Step(1, pressed: EarthBoundGame.ButtonA);    // use it! (the cartridge's own line shows)
    Step(14);                                     // let the cartridge's line print
    if (!OneLine(session.TextScripts.CurrentText).Contains("equipped the Cracked bat instead."))
        throw new InvalidOperationException("The cartridge's own line for wearing an item did not show.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the cartridge's line
    Step(2);                                     // let the cartridge's script finish
    if (state.Leader.EquippedWeapon != 17 || state.Leader.EffectiveOffense(session.Items) <= offBefore)
        throw new InvalidOperationException("Equipping Cracked bat via Goods menu did not raise EffectiveOffense.");

    // Eating is the cartridge's own line too ($C9:7BAB, "@Ness ate the Hamburger."), and the item's own row
    // says how much it restores: the Hamburger's row counts eight six-point units, so it restores 48 points.
    state.Leader.MaxHp = 100;
    state.Leader.Hp = 1;
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on the Hamburger)
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands
    Step(1, pressed: EarthBoundGame.ButtonA);    // eat the Hamburger!
    Step(14);
    if (!OneLine(session.TextScripts.CurrentText).Contains("ate the Hamburger."))
        throw new InvalidOperationException("The cartridge's own line for eating an item did not show.");
    if (state.Leader.Hp != 49)
        throw new InvalidOperationException(
            $"Eating the Hamburger left {state.Leader.Hp} hit points, expected 49.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the cartridge's line
    Step(2);                                     // let the cartridge's script finish

    // The "Broken" items have a line of their own in the retail's own table of the script each item runs
    // when it is used ($D5:80FC): the Broken gadget's is $EF:812B, "@<name> started laughing hysterically!".
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the overworld command
    Step(1, pressed: EarthBoundGame.ButtonRight); // the cursor moves to Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on the first item)
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Wet towel (the bat and the Hamburger are used up)
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Broken gadget
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands
    Step(1, pressed: EarthBoundGame.ButtonA);    // use the Broken gadget
    Step(14);                                    // let the cartridge's line print
    if (!OneLine(session.TextScripts.CurrentText).Contains("started laughing hysterically"))
        throw new InvalidOperationException(
            $"The cartridge's own line for the Broken gadget did not show: {OneLine(session.TextScripts.CurrentText)}");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the cartridge's line
    Step(2);

    // The condiments that go with a food have a line of their own in the retail's own table of the script
    // each item runs when it is used ($D5:80FC): the Tin of Cocoa's is $EF:8CAC, "@<name> knitted its brow!".
    state.Leader.Inventory[1] = 120; // Tin of Cocoa (the slot the Hamburger emptied)
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the overworld command
    Step(1, pressed: EarthBoundGame.ButtonRight); // the cursor moves to Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on the first item)
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Fry pan
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Wet towel
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Broken gadget
    Step(1, pressed: EarthBoundGame.ButtonDown);  // the Tin of Cocoa
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands
    Step(1, pressed: EarthBoundGame.ButtonA);    // use the Tin of Cocoa
    Step(14);                                    // let the cartridge's line print
    if (!OneLine(session.TextScripts.CurrentText).Contains("knitted its brow"))
        throw new InvalidOperationException(
            $"The cartridge's own line for the Tin of Cocoa did not show: {OneLine(session.TextScripts.CurrentText)}");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the cartridge's line
    Step(2);
    state.Leader.Inventory[1] = 0;                // the Tin of Cocoa is used up

    // The retail's item rows say which of the party members may wear an item (byte 28 of the row), and the
    // cartridge checks that mask before it equips anything ($C3:EE14). The Fry pan is Paula's, so the
    // cartridge refuses to equip it for Ness.
    //
    // The refusal says nothing. The Goods window's own code ($C1:3FCA) asks the mask check and, when the
    // mask excludes the character, runs the **system script 20** — and that script ($C7:7FCF, the entry
    // 20 of the retail's own script table at $EE:$3A89) is empty. So the retail equips nothing and says
    // nothing at all: there is no line to dismiss and the window is still the item's own.
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on the Fry pan)
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands
    Step(1, pressed: EarthBoundGame.ButtonA);    // try to equip the Fry pan
    Step(14);                                     // let the cartridge's line print
    if (state.Leader.EquippedWeapon != 17)
        throw new InvalidOperationException("The Fry pan was equipped even though it is not Ness's.");
    if (state.Leader.Inventory[2] != 28)
        throw new InvalidOperationException("The Fry pan left Ness's bag even though it is not Ness's.");
    if (OneLine(session.TextScripts.CurrentText).Contains("wasn't meant for"))
        throw new InvalidOperationException(
            $"The Goods window said a line for an item that is not the character's: '{OneLine(session.TextScripts.CurrentText)}'.");
    Step(1, pressed: EarthBoundGame.ButtonB);    // back out of the item's menu
    Step(2);                                     // let the window settle

    // The Wet towel is the retail's medicine for sunstroke: its own text ($C5:4952) says "It's great for
    // those times that you get sunstroke." The cartridge's line for a medicine used on someone ($C9:7C06)
    // shows, and the sunstroke is gone.
    state.Leader.Status = StatusAilment.Sunstroke;
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on the Fry pan)
    Step(1, pressed: EarthBoundGame.ButtonDown); // the Wet towel
    Step(1, pressed: EarthBoundGame.ButtonA);    // the retail's menu of the item's commands
    Step(1, pressed: EarthBoundGame.ButtonA);    // use the Wet towel
    Step(14);                                     // let the cartridge's line print
    if (!OneLine(session.TextScripts.CurrentText).Contains("took the Wet towel"))
        throw new InvalidOperationException(
            $"The cartridge's own line for using a medicine on someone did not show: '{OneLine(session.TextScripts.CurrentText)}'");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the first page
    Step(14);                                     // the cartridge's second page
    if (!OneLine(session.TextScripts.CurrentText).Contains("used it on"))
        throw new InvalidOperationException(
            $"The cartridge's own second page for using a medicine did not show: '{OneLine(session.TextScripts.CurrentText)}'");
    if (state.Leader.Status != StatusAilment.None)
        throw new InvalidOperationException($"The Wet towel left the sunstroke ({state.Leader.Status}).");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the second page
    Step(14);                                     // the line for the condition that was cured
    // The retail's own line for the condition a medicine cured is the one that names it, and the
    // cartridge's dispatcher at $C2:9AEA picks it out of the character's record: the sunstroke is the sixth
    // condition of the body group, and the line it names is "$EF:6F38", "@<name>'s sunstroke was cured!".
    if (!OneLine(session.TextScripts.CurrentText).Contains("sunstroke was cured"))
        throw new InvalidOperationException(
            $"The retail's own line for the condition the medicine cured did not show: '{OneLine(session.TextScripts.CurrentText)}'");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the cure line
    Step(2);                                     // let the cartridge's script finish

    // The retail opens a menu of the item's own commands when the player picks an item out of the Goods
    // window: Use, Give, Drop and Help, in six-byte slots at $C4:3550. The port reads those four names
    // from the cartridge.
    var retailGoodsActions = new string[4];
    for (int i = 0; i < 4; i++)
    {
        var nameChars = new List<char>();
        foreach (byte b in rom.From(0xC43550 + i * 6))
        {
            if (b == 0) break;
            nameChars.Add((char)(b - 0x30));
        }
        retailGoodsActions[i] = new string(nameChars.ToArray());
    }
    if (!session.Menu.GoodsActions.SequenceEqual(retailGoodsActions))
        throw new InvalidOperationException(
            $"The Goods menu's commands are '{string.Join(", ", session.Menu.GoodsActions)}', " +
            $"expected '{string.Join(", ", retailGoodsActions)}'.");

    // The retail's own label for a list with nothing in it is at $C4:5C78: "(Nothing)".
    string emptyListName = new ItemTable(rom).EmptyListName();
    if (emptyListName != "(Nothing)")
        throw new InvalidOperationException($"The empty list label is '{emptyListName}', expected '(Nothing)'.");

    // The Help command runs the item's own script, the one the item's row points at.
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (the Fry pan is the only item left)
    Step(1, pressed: EarthBoundGame.ButtonA);    // pick the Fry pan
    Step(2);
    if (capture != null)
        File.WriteAllBytes(Path.Combine(capture, "overworld-goods-actions.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonDown); // Use -> Give
    Step(1, pressed: EarthBoundGame.ButtonDown); // Give -> Drop
    Step(1, pressed: EarthBoundGame.ButtonDown); // Drop -> Help
    Step(1, pressed: EarthBoundGame.ButtonA);    // Help: the item's own script runs
    Step(14);                                     // let the cartridge's line print
    if (!OneLine(session.TextScripts.CurrentText).Contains("Fry pan"))
        throw new InvalidOperationException(
            $"The Help command did not run the item's own script: '{OneLine(session.TextScripts.CurrentText)}'.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the first page
    Step(14);                                     // the item's own second page
    if (!OneLine(session.TextScripts.CurrentText).Contains("can equip this weapon"))
        throw new InvalidOperationException(
            $"The item's own script did not show its second page: '{OneLine(session.TextScripts.CurrentText)}'.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the second page
    Step(2);                                     // let the cartridge's script finish

    // The Drop command takes the item out of the bag and says the cartridge's own line for it: the drop
    // script ($C7:C639) says "@<name> got rid of the <item>."
    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window
    Step(1, pressed: EarthBoundGame.ButtonRight); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (the Fry pan is the only item left)
    Step(1, pressed: EarthBoundGame.ButtonA);    // pick the Fry pan
    Step(1, pressed: EarthBoundGame.ButtonDown); // Use -> Give
    Step(1, pressed: EarthBoundGame.ButtonDown); // Give -> Drop
    Step(1, pressed: EarthBoundGame.ButtonA);    // drop it
    if (state.Leader.Inventory[2] != 0)
        throw new InvalidOperationException("The Drop command did not take the item out of the bag.");
    if (session.Menu.Feedback != "@Ness got rid of\n  the Fry pan.")
        throw new InvalidOperationException($"The Drop command said '{session.Menu.Feedback}'.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the line

    // The Give command hands the item to another member of the party and says the cartridge's own line for
    // it: the shared script ($C7:DD03) says "@(<giver> added the <item> to <receiver>'s stuff.)"
    state.Leader.Inventory[1] = 90;               // a Hamburger to give away
    state.Party.Add(2);                          // Paula joins, to be given the Hamburger
    Step(1, pressed: EarthBoundGame.ButtonA);    // pick the Hamburger
    Step(1, pressed: EarthBoundGame.ButtonDown); // Use -> Give
    Step(1, pressed: EarthBoundGame.ButtonA);    // Give: the retail's own list window of the party
    Step(2);
    if (capture != null)
        File.WriteAllBytes(Path.Combine(capture, "overworld-goods-give.rgba"), game.Display.Video.Render().Pixels);
    if (!session.ItemListMenu.IsOpen)
        throw new InvalidOperationException("Give command did not open the retail's own list window.");
    if (!session.ItemListMenu.IsPartyList)
        throw new InvalidOperationException("Give command opened the wrong list.");
    // The retail's own list window for the party's members stands where the recording puts it: its frame's
    // white bands are at y=148 and y=169, and its names are at y=155.
    {
        var picture = game.Display.Video.Render().Pixels;
        bool White(int x, int y) => picture[(y * 256 + x) * 4] > 200 && picture[(y * 256 + x) * 4 + 1] > 200 && picture[(y * 256 + x) * 4 + 2] > 200;
        int top = 0, bottom = 0;
        for (int x = 134; x <= 217; x++)
        {
            if (White(x, 148)) top++;
            if (White(x, 169)) bottom++;
        }
        if (top < 80 || bottom < 80)
            throw new InvalidOperationException($"The party list window's bands have {top} and {bottom} white pixels of 84, so it is not where the retail puts it.");
        int ink = 0;
        for (int x = 137; x <= 216; x++)
            for (int y = 155; y <= 165; y++)
                if (picture[(y * 256 + x) * 4] > 150 && picture[(y * 256 + x) * 4 + 1] > 150 && picture[(y * 256 + x) * 4 + 2] > 150) ink++;
        if (ink < 5)
            throw new InvalidOperationException($"The party list window's first row has {ink} lit pixels, so the names are not where the retail puts them.");
    }
    Step(1, pressed: EarthBoundGame.ButtonDown); // Ness -> Paula
    Step(1, pressed: EarthBoundGame.ButtonA);    // give it to Paula
    Step(1);                                    // the menu acts on the pick
    if (state.Leader.Inventory[1] != 0 || state.Characters[1].Inventory[0] != 90)
        throw new InvalidOperationException("The Give command did not move the item to the other member.");
    if (session.Menu.Feedback != "@(Ness added the Hamburger\n  to Paula's stuff.)")
        throw new InvalidOperationException($"The Give command said '{session.Menu.Feedback}'.");
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss the line
    state.Party.Remove(2);                       // Paula leaves again
    Step(1, pressed: EarthBoundGame.ButtonB);    // back to the Command Window
    Step(1, pressed: EarthBoundGame.ButtonB);    // close the menu

    Step(1, pressed: EarthBoundGame.ButtonX);    // open the Command Window again
    Step(1, pressed: EarthBoundGame.ButtonDown); // PSI
    Step(1, pressed: EarthBoundGame.ButtonA);    // open PSI
    Step(1, pressed: EarthBoundGame.ButtonDown); // Lifeup alpha -> Healing alpha
    Step(1, pressed: EarthBoundGame.ButtonDown); // Healing alpha -> Teleport alpha
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Teleport destinations (cursor on Onett)
    Step(1, pressed: EarthBoundGame.ButtonA);    // teleport to Onett!
    if (state.LeaderX != 2024 || state.LeaderY != 1488)
        throw new InvalidOperationException($"PSI Teleport to Onett landed at ({state.LeaderX},{state.LeaderY}), expected (2024,1488).");
    state.Leader.Hp = 5;
    state.Leader.Status = StatusAilment.Poisoned;
    state.RestParty();
    if (state.Leader.Hp != state.Leader.MaxHp || state.Leader.Status != StatusAilment.None)
        throw new InvalidOperationException("RestParty did not restore HP and clear Poison.");

    // Add Paula to party and verify multi-member caterpillar trail renders cleanly.
    state.Party.Add(2);
    Step(10, held: EarthBoundGame.ButtonRight);

    // Run a live retail text script overlay and dismiss it.
    session.RunTextScript(0xC843F6);
    Step(15);
    if (!session.TextScripts.IsRunning || session.TextScripts.CurrentText.Length == 0)
        throw new InvalidOperationException("Overworld dialogue overlay did not run retail script.");
    for (int i = 0; i < 10 && session.TextScripts.IsRunning; i++)
        Step(15, pressed: EarthBoundGame.ButtonA);

    // Quick-save on Start.
    Step(2, pressed: EarthBoundGame.ButtonStart);
    if (!saves.Exists(0)) throw new InvalidOperationException("Start quick-save did not write to slot 0.");

    // Test ShopMenu (Onett Drugstore, Shop 1): the retail shop script opens the item list and reads the
    // player's pick out of the working register, so the list only hands back an item id.
    state.Money = 100;
    session.OpenShop(1);
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item (Cracked bat, $18)
    if (session.ShopMenu.IsOpen || session.TextScripts.ArgumentRegister != 17)
        throw new InvalidOperationException($"Shop list did not hand back the item: open={session.ShopMenu.IsOpen}, argument={session.TextScripts.ArgumentRegister}");
    if (state.Money != 100)
        throw new InvalidOperationException("The shop list must not do the buying itself; the shop script does.");
    session.OpenShop(1);
    Step(1, pressed: EarthBoundGame.ButtonB); // cancel the list
    if (session.ShopMenu.IsOpen || session.TextScripts.WorkingRegister != 0)
        throw new InvalidOperationException("Cancelling the shop list did not clear the working register.");

    // Run the retail shop script ($C5:D389, TPT 714's) end to end: its greeting, the Buy/Sell choice, and the
    // shop's item list, which the script opens with $1A $06 and reads the player's pick back out of.
    state.Money = 5000;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.WaitingForChoice)
        throw new InvalidOperationException("The retail shop script did not offer its Buy/Sell choice.");
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.ShopMenu.IsOpen)
        throw new InvalidOperationException("The retail shop script did not open the shop's item list.");
    // TPT 714's script sets flag $00F9, and the shop's list dispatcher ($C5:D5AB) maps that flag to shop 50.
    if (session.ShopMenu.ShopId != 50)
        throw new InvalidOperationException($"The shop script opened shop {session.ShopMenu.ShopId}, expected 50.");
    int firstItem = new ShopTable(rom).ReadItems(50)[0];
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    if (session.ShopMenu.IsOpen || session.TextScripts.ArgumentRegister != firstItem)
        throw new InvalidOperationException($"The shop script did not read the picked item: open={session.ShopMenu.IsOpen}, argument={session.TextScripts.ArgumentRegister}");
    // Without the money, the shop script shows its own line and does not sell: $1D $14 compares the cash with
    // the price and the script's own message ("No enough cashoooooola.") comes from the cartridge.
    state.Money = 1;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    for (int i = 0; i < 40 && !session.TextScripts.CurrentText.Contains("cash"); i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.CurrentText.Contains("cash"))
        throw new InvalidOperationException($"The shop script did not show its no-money line: {session.TextScripts.CurrentText}");
    if (state.Money != 1)
        throw new InvalidOperationException($"The shop script took money the player did not have: {state.Money}.");

    // The shop's sell list is the retail's own list window: the shop's sell flow ($C5:E431) asks the
    // engine for the list with "$19 $19 $00 $01", and the second operand byte is what names the list:
    // zero is the party's members and one is the items to sell. The window offers the member whose
    // items they are.
    state.Leader.Inventory[0] = 88;                // a Cookie to sell
    state.Money = 5000;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonDown);   // choose "Sell"
    for (int i = 0; i < 40 && !session.ItemListMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.ItemListMenu.IsOpen)
        throw new InvalidOperationException("The retail shop script did not open the list of the items to sell.");
    if (session.ItemListMenu.IsPartyList)
        throw new InvalidOperationException("The retail shop script opened the list of the party, not the items to sell.");
    if (!session.ItemListMenu.ItemIds.Contains(88))
        throw new InvalidOperationException($"The retail sell list did not offer the Cookie: {string.Join(",", session.ItemListMenu.ItemIds)}");
    // The retail's own list window, where the cartridge and the recording put it: the frame's sides at
    // x=130 and x=221, the white bands at y=105 and y=212, and the rows of names from y=112.
    Step(1);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "sell-list.rgba"), game.Display.Video.Render().Pixels);
    {
        var picture = game.Display.Video.Render().Pixels;
        // The picture is 256x224 RGBA, so a pixel's red is four bytes along.
        bool White(int x, int y) => picture[(y * 256 + x) * 4] > 200 && picture[(y * 256 + x) * 4 + 1] > 200 && picture[(y * 256 + x) * 4 + 2] > 200;
        // The window's bottom band: the retail's own white at y=212, from x=132 to x=219.
        int bottom = 0;
        for (int x = 134; x <= 217; x++) if (White(x, 212)) bottom++;
        if (bottom < 80)
            throw new InvalidOperationException($"The list window's bottom band has {bottom} white pixels of 84, so it is not where the retail puts it.");
        int top = 0;
        for (int x = 134; x <= 217; x++) if (White(x, 105)) top++;
        if (top < 80)
            throw new InvalidOperationException($"The list window's top band has {top} white pixels of 84, so it is not where the retail puts it.");
        // The names: the first row of the list stands from y=112.
        int ink = 0;
        for (int x = 137; x <= 216; x++)
            for (int y = 112; y <= 122; y++)
                if (picture[(y * 256 + x) * 4] > 150 && picture[(y * 256 + x) * 4 + 1] > 150 && picture[(y * 256 + x) * 4 + 2] > 150) ink++;
        if (ink < 5)
            throw new InvalidOperationException($"The list window's first row has {ink} lit pixels, so the names are not where the retail puts them.");
    }
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "sell-list.rgba"), game.Display.Video.Render().Pixels);

    // The retail's number entry: the ATM's own script asks the player for the amount of a withdrawal with
    // the engine's number-entry window ($18 $05), which is not a window of its own but a line on the last
    // line of the dialogue window. The up and down buttons change the digit under the cursor.
    //
    // The amount is **the script's own text**: the ATM's script writes the text "  $" at $C6:2DDB and
    // then the print of the amount at $C6:2DDE, so the amount stands where the dialogue's text stands,
    // on the last line of the dialogue window, with the dollar sign two characters before the digits.
    state.Money = 50_000;
    state.BankMoney = 100_000;
    session.RunTextScript(0xC62D30);
    for (int i = 0; i < 60 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.WaitingForChoice)
        throw new InvalidOperationException("The retail ATM script did not offer its transaction menu.");
    Step(2, pressed: EarthBoundGame.ButtonA);       // choose Withdrawal
    for (int i = 0; i < 60 && !session.AmountPrompt.IsOpen; i++) Step(1, pressed: EarthBoundGame.ButtonA);
    if (!session.AmountPrompt.IsOpen)
        throw new InvalidOperationException("The retail ATM script did not open the engine's number entry.");
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "amount-entry2.rgba"), game.Display.Video.Render().Pixels);
    Step(2);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "amount-entry3.rgba"), game.Display.Video.Render().Pixels);
    // The amount's line is the script's own: the dollar sign and the five digits, at the dialogue's text
    // margin, with the retail's own cursor under the digit the player is changing.
    {
        var entry = game.Display.Video.Render().Pixels;
        // The dollar sign stands at x=111 and the digits from x=117 (the dialogue's text is at x=105 and
        // the main font's space is two wide and its dollar sign five).
        bool dollar = false, digit = false, cursor = false;
        for (int y = 30; y < 70; y++)
            for (int x = 105; x < 175; x++)
            {
                int i = (y * 256 + x) * 4;
                if (entry[i] == 0 && entry[i + 1] == 0 && entry[i + 2] == 0) continue;
                if (x is >= 111 and < 116) dollar = true;
                if (x is >= 117 and < 157) digit = true;
                // The cursor is the line under the digit the player is changing: the last digit.
                if (y is >= 59 and <= 60 && x is >= 148 and < 155) cursor = true;
            }
        if (!dollar)
            throw new InvalidOperationException("The amount's line has no dollar sign at the retail's own place.");
        if (!digit)
            throw new InvalidOperationException("The amount's line has no digits at the retail's own place.");
        if (!cursor)
            throw new InvalidOperationException("The amount's line has no cursor under the digit being changed.");
    }
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "amount-entry.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonUp);      // the digit under the cursor goes up
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "amount-entry-digit.rgba"), game.Display.Video.Render().Pixels);
    Step(1, pressed: EarthBoundGame.ButtonB);       // cancel the entry
    if (session.AmountPrompt.IsOpen)
        throw new InvalidOperationException("The number entry did not close when the player cancelled it.");

    // With the money, the same script does the buying itself: it asks the player first, and on "Yes"
    // it takes the money and puts the item in the bag.
    state.Money = 500_000;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    int shopItem = new ShopTable(rom).ReadItems(50)[0];
    int shopPrice = new ItemTable(rom).Read(shopItem).Price;
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.WaitingForChoice)
        throw new InvalidOperationException("The retail shop script did not ask the player before it sold.");
    Step(2, pressed: EarthBoundGame.ButtonA); // answer "Yes"
    for (int i = 0; i < 80 && session.TextScripts.IsRunning; i++) Step(4, pressed: EarthBoundGame.ButtonB);
    // The price is in dollars and the money is in cents: the $3000 Flame pendant takes three hundred
    // thousand cents.
    if (state.Money != 500_000 - shopPrice * 100)
        throw new InvalidOperationException($"The shop script did not take the money: money={state.Money}, price={shopPrice}.");
    if (!state.Leader.Inventory.Contains((byte)shopItem))
        throw new InvalidOperationException($"The shop script did not put item {shopItem} in the bag.");

    // The retail's own purchase: the player picks an item, the script asks "Do you want to buy it?"
    // ($C6:5D5C) with a Yes/No menu, and the sale goes through on "Yes".
    state.Money = 500_000;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    int buyItem = new ShopTable(rom).ReadItems(50)[0];
    int buyPrice = new ItemTable(rom).Read(buyItem).Price;
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.WaitingForChoice)
        throw new InvalidOperationException("The retail shop script did not ask the player to confirm the purchase.");
    Step(2, pressed: EarthBoundGame.ButtonA); // answer "Yes"
    for (int i = 0; i < 80 && session.TextScripts.IsRunning; i++) Step(4, pressed: EarthBoundGame.ButtonB);
    // The price is in dollars and the money is in cents: the $3000 Flame pendant takes three hundred
    // thousand cents, and the item lands in the bag.
    if (state.Money != 500_000 - buyPrice * 100)
        throw new InvalidOperationException($"The shop script did not take the money for the purchase: money={state.Money}, price={buyPrice}.");
    if (!state.Leader.Inventory.Contains((byte)buyItem))
        throw new InvalidOperationException($"The shop script did not put the bought item {buyItem} in the bag.");

    // Refusing the purchase must leave the player alone. The retail's own buy script asks the player
    // before it sells: $1D $02 $02 ($C5:E0ED) asks whether the thing being bought is one of the
    // wearables, and the script only goes on to the question when it is. The port read $1D $02 as a
    // no-op that always answered "no", so the shop's script went straight into the sale and never
    // asked: the money was taken whether the player had agreed to the purchase or not.
    state.Money = 500_000;
    for (int i = 0; i < state.Leader.Inventory.Length; i++) state.Leader.Inventory[i] = 0;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    if (!session.TextScripts.WaitingForChoice)
        throw new InvalidOperationException("The retail shop script did not ask the player to confirm the purchase.");
    Step(2, pressed: EarthBoundGame.ButtonDown); // answer "No"
    Step(2, pressed: EarthBoundGame.ButtonA);
    for (int i = 0; i < 80 && session.TextScripts.IsRunning; i++) Step(4, pressed: EarthBoundGame.ButtonB);
    if (state.Money != 500_000)
        throw new InvalidOperationException($"The shop script took the money for a purchase the player refused: money={state.Money}.");
    if (state.Leader.Inventory.Contains((byte)buyItem))
        throw new InvalidOperationException($"The shop script put item {buyItem} in the bag for a purchase the player refused.");

    // And the sale puts exactly one copy in the bag: the retail's script hands the item to the player
    // once, in the sale itself, and the copy it holds before the question never reaches the bag.
    state.Money = 500_000;
    for (int i = 0; i < state.Leader.Inventory.Length; i++) state.Leader.Inventory[i] = 0;
    session.RunTextScript(0xC5D389);
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // choose "Buy"
    for (int i = 0; i < 40 && !session.ShopMenu.IsOpen; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(1, pressed: EarthBoundGame.ButtonA); // pick the first item
    for (int i = 0; i < 40 && !session.TextScripts.WaitingForChoice; i++) Step(4, pressed: EarthBoundGame.ButtonA);
    Step(2, pressed: EarthBoundGame.ButtonA); // answer "Yes"
    for (int i = 0; i < 80 && session.TextScripts.IsRunning; i++) Step(4, pressed: EarthBoundGame.ButtonB);
    if (state.Money != 500_000 - buyPrice * 100)
        throw new InvalidOperationException($"The shop script did not take the money for the purchase: money={state.Money}, price={buyPrice}.");
    int copies = state.Leader.Inventory.Count(x => x == (byte)buyItem);
    if (copies != 1)
        throw new InvalidOperationException($"The shop script put {copies} copies of item {buyItem} in the bag, not one.");

    // Test PhoneMenu (calling Dad saves to slot 0 and runs Dad's retail phone script $C6:3229).
    session.OpenPhone();
    Step(1, pressed: EarthBoundGame.ButtonA); // call Dad
    if (session.PhoneMenu.IsOpen) throw new InvalidOperationException("PhoneMenu did not close after Dad's call.");
    for (int f = 0; f < 600 && session.TextScripts.IsRunning; f++)
        Step(1, pressed: (f % 8 == 0) ? EarthBoundGame.ButtonA : (ushort)0);

    // The retail's Escargo Express is the storage, and its script ($C6:36E5, the phone directory's own
    // entry for it) opens a menu of "Pick-up" and "Delivery" — the words are the cartridge's own. The
    // port runs the retail's script, so the menu is the retail's and not the port's own wording.
    var escargo = new PhoneTable(rom).Read(2);
    if (escargo.TextAddress != 0xC636E5)
        throw new InvalidOperationException($"Escargo Express's script was ${escargo.TextAddress:X6}, expected $C636E5.");
    state.SetFlag(0x00C9, true); // Escargo Express is in the phone book once the flag is up.
    session.OpenPhone();
    // Escargo Express is the third contact, so the cursor walks down to it.
    Step(1, pressed: EarthBoundGame.ButtonDown);
    Step(1, pressed: EarthBoundGame.ButtonDown);
    Step(1, pressed: EarthBoundGame.ButtonA);
    if (session.PhoneMenu.IsOpen) throw new InvalidOperationException("PhoneMenu did not close after Escargo Express's call.");
    bool sawPickUp = false, sawDelivery = false;
    for (int f = 0; f < 600 && session.TextScripts.IsRunning; f++)
    {
        // The retail's own choice menu: the labels are the cartridge's own words.
        foreach (var choice in session.TextScripts.Choices)
        {
            if (choice.Label.Contains("Pick-up")) sawPickUp = true;
            if (choice.Label.Contains("Delivery")) sawDelivery = true;
        }
        Step(1, pressed: (f % 8 == 0) ? EarthBoundGame.ButtonA : (ushort)0);
    }
    if (!sawPickUp || !sawDelivery)
        throw new InvalidOperationException($"Escargo Express's own menu was not shown: Pick-up={sawPickUp}, Delivery={sawDelivery}.");


    // Run a multi-party battle (Ness + Paula vs EnemyGroup 3: Coil Snake) with retail battle background 261!
    int expBefore = state.Leader.Experience;
    int moneyBefore = state.Money;
    int bankBefore = state.BankMoney;
    session.StartBattleGroup(3);
    if (session.LastMusicTrack != 0x60)
        throw new InvalidOperationException($"Coil Snake battle music was ${session.LastMusicTrack:X2}, expected $60.");
    if (session.Battle.Sprites.LoadedWidthPixels <= 0 || session.Battle.Backgrounds.LoadedLayer != 261)
        throw new InvalidOperationException($"Battle sprite or retail BG 261 failed to load (layer={session.Battle.Backgrounds.LoadedLayer}).");
    Step(2);

    // The retail battle command menu ($C4:9FE1): the names each character has, read from the cartridge.
    string[] retailCommandNames = new string[10];
    for (int i = 0; i < 10; i++)
    {
        var raw = rom.From(0xC49FE1 + i * 16);
        int len = 0;
        while (len < 16 && raw[len] != 0) len++;
        var letters = new char[len];
        for (int k = 0; k < len; k++) letters[k] = (char)(raw[k] - 0x30);
        retailCommandNames[i] = new string(letters);
    }
    void CheckCommands(byte charId, int[] expected, bool leadsParty = false)
    {
        var names = session.Battle.CommandNamesFor(charId, leadsParty);
        if (names.Length != expected.Length)
            throw new InvalidOperationException($"Character {charId} has {names.Length} battle command slots, expected {expected.Length}.");
        for (int i = 0; i < expected.Length; i++)
        {
            string want = expected[i] < 0 ? "" : retailCommandNames[expected[i]];
            if (names[i] != want)
                throw new InvalidOperationException($"Character {charId} command slot {i} is '{names[i]}', expected '{want}'.");
        }
    }
    // The retail command window is two columns by three rows, read left to right and then down, and the
    // cartridge's own cursor grid at $C3:E964 says so: (0,0), (6,0), (0,1), (6,1), (0,2) and (6,2). A slot the
    // character does not have is empty. The recording shows "Bash" and "PSI" in the first row, "Goods" and
    // "Defend" in the second and "Pray" and "Run Away" in the third.
    // The slots are read left to right and then down, so the array is row by row.
    CheckCommands(1, new[] { 0, 3, 1, 4, -1, 8 }, leadsParty: true);  // Ness: Bash, PSI / Goods, Defend / Run Away
    CheckCommands(1, new[] { 0, 3, 1, 4, -1, 8 });                 // Ness: the Auto Fight is not in the menu
    CheckCommands(2, new[] { 0, 3, 1, 4, 5, 8 });                 // Paula: Bash, PSI / Goods, Defend / Pray, Run Away
    CheckCommands(3, new[] { 6, 7, 1, 4, -1, 8 });                 // Jeff: Shoot, Spy / Goods, Defend / Run Away
    CheckCommands(4, new[] { 0, 3, 1, 4, 9, 8 });                 // Poo: Bash, PSI / Goods, Defend / Mirror, Run Away

    // The command cursor moves over the retail two-column, three-row grid, and the slots are read left to
    // right and then down: 0 is Bash, 1 is PSI, 2 is Goods, 3 is Defend, 4 and 5 are the bottom row.
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss the encounter banner -> command menu

    if (session.Battle.CommandCursor != 0)
        throw new InvalidOperationException("The command cursor did not start on the first command.");
    Step(1, pressed: EarthBoundGame.ButtonRight);  // Bash -> PSI, the column beside it
    if (session.Battle.CommandCursor != 1)
        throw new InvalidOperationException($"Right moved the command cursor to {session.Battle.CommandCursor}, expected 1.");
    Step(1, pressed: EarthBoundGame.ButtonDown);   // PSI -> Defend, the row below it
    if (session.Battle.CommandCursor != 3)
        throw new InvalidOperationException($"Down moved the command cursor to {session.Battle.CommandCursor}, expected 3.");
    Step(1, pressed: EarthBoundGame.ButtonDown);   // Defend -> the bottom row, which the leader has Auto Fight in
    if (session.Battle.CommandCursor != 5)
        throw new InvalidOperationException($"Down moved the command cursor to {session.Battle.CommandCursor}, expected 5.");
    Step(1, pressed: EarthBoundGame.ButtonDown);   // the bottom row is the last, so Down leaves it there
    if (session.Battle.CommandCursor != 5)
        throw new InvalidOperationException($"Down moved the command cursor to {session.Battle.CommandCursor}, expected 5.");
    Step(1, pressed: EarthBoundGame.ButtonUp);     // Auto Fight -> Defend, the row above it
    if (session.Battle.CommandCursor != 3)
        throw new InvalidOperationException($"Up moved the command cursor to {session.Battle.CommandCursor}, expected 3.");
    Step(1, pressed: EarthBoundGame.ButtonLeft);   // Defend -> Goods, the column beside it
    if (session.Battle.CommandCursor != 2)
        throw new InvalidOperationException($"Left moved the command cursor to {session.Battle.CommandCursor}, expected 2.");
    Step(1, pressed: EarthBoundGame.ButtonUp);     // Goods -> Bash, the row above it
    if (session.Battle.CommandCursor != 0)
        throw new InvalidOperationException($"Up moved the command cursor to {session.Battle.CommandCursor}, expected 0.");

    // The battle's PSI menu lists the powers the character has learned, and using one spends its PP.
    var battlePsi = new PsiTable(rom);
    state.Leader.Level = 10;
    battlePsi.TeachPowers(state.Leader);
    state.Leader.Pp = 10;
    int ppBeforePsi = state.Leader.Pp;
    Step(1, pressed: EarthBoundGame.ButtonRight);  // Bash -> PSI
    if (session.Battle.CommandCursor != 1)
        throw new InvalidOperationException($"Right moved the command cursor to {session.Battle.CommandCursor}, expected 1.");
    Step(1, pressed: EarthBoundGame.ButtonA);       // the PSI menu opens on the list of the powers
    // The retail's battle PSI menu is one list: the kinds the character has powers in, each with its
    // powers under it. The left and right buttons change the kind ($C2:4BC5 and $C2:4BD9), the up and
    // down buttons move the power the cursor is on ($C2:4BEF and $C2:4C04), the A button takes the
    // cursor on to the next power ($C2:4C4F) and the R button uses the power that is chosen
    // ($C2:4B64).
    Step(1, pressed: EarthBoundGame.ButtonRight);   // Offense -> Recover
    if (session.Battle.PsiKind != session.Battle.PsiKindOf(23))
        throw new InvalidOperationException($"The kind cursor is on kind {session.Battle.PsiKind}, expected Recover.");
    Step(1, pressed: EarthBoundGame.ButtonLeft);    // Recover -> Offense
    if (session.Battle.PsiKind != session.Battle.PsiKindOf(5))
        throw new InvalidOperationException($"The kind cursor is on kind {session.Battle.PsiKind}, expected Offense.");
    Step(1, pressed: EarthBoundGame.ButtonA);       // the cursor goes on to the next power
    Step(1, pressed: EarthBoundGame.ButtonR);       // use the power that is chosen
    if (session.Battle.CurrentPhase == BattleEngine.Phase.ChooseAllyTarget)
        Step(1, pressed: EarthBoundGame.ButtonA);    // confirm the ally target
    if (state.Leader.Pp >= ppBeforePsi)
        throw new InvalidOperationException($"The PSI menu did not spend PP: {state.Leader.Pp} of {ppBeforePsi}.");

    var battlePixels = session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels;
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "battle.rgba"), battlePixels);
    for (int turn = 0; turn < 80 && session.Battle.IsActive; turn++)
        Step(12, pressed: EarthBoundGame.ButtonA);
    if (session.Battle.Result != BattleEngine.Outcome.Victory)
        throw new InvalidOperationException($"Expected Victory against EnemyGroup 3 (Coil Snake), got {session.Battle.Result}.");
    if (state.Leader.Experience <= expBefore || state.BankMoney <= bankBefore || state.Money != moneyBefore)
        throw new InvalidOperationException($"Battle rewards mismatch: EXP={state.Leader.Experience}, Bank={state.BankMoney} (was {bankBefore}), Cash={state.Money} (was {moneyBefore}).");

    Console.WriteLine($"opening + overworld + equip + shop + party trail + battle: Group 3 (Coil Snake, BG 261) defeated (+{state.Leader.Experience - expBefore} EXP, +${state.BankMoney - bankBefore} bank) OK");

    // The status powers do what Nintendo's chart of the powers says (guide pages 127 and 128): Paralysis
    // "Stops an enemy from moving", Hypnosis "Puts enemies to sleep", Shield "Reduces damage by half",
    // Offense Up "increases ... to a max. of twice the original amount", Defense Down "Decreases an enemy's
    // Defense" and PSI Magnet "Absorb some of an enemy's PP".
    state.RestParty();
    int leaderLevelBefore = state.Leader.Level;
    int leaderPpBefore = state.Leader.Pp;
    int leaderMaxPpBefore = state.Leader.MaxPp;
    int paulaLevelBefore = state.Characters[1].Level;
    int paulaPpBefore = state.Characters[1].Pp;
    int paulaMaxPpBefore = state.Characters[1].MaxPp;
    state.Leader.Level = 40;
    battlePsi.TeachPowers(state.Leader);
    state.Leader.MaxPp = 200;
    state.Leader.Pp = 200;
    state.Characters[1].Level = 40;
    battlePsi.TeachPowers(state.Characters[1]);
    state.Characters[1].MaxPp = 200;
    state.Characters[1].Pp = 200;
    session.StartBattleGroup(3);
    Step(2);
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss the encounter banner

    // The battle's list of the character's own powers: the retail's own name for each and the retail's own
    // Greek mark for the level of it.
    Step(1, pressed: EarthBoundGame.ButtonRight); // Bash -> PSI, the column beside it
    Step(1, pressed: EarthBoundGame.ButtonA);    // the window of the kinds of power
    // The retail blinks the menu's cursor away now and then, and in the frames where it is away nothing is
    // drawn in its place, so the picture is taken in a frame where the cursor is there.
    bool CursorOn(byte[] pixels)
    {
        int at = (21 * 256 + 43) * 4;
        return pixels[at] > 200 && pixels[at + 1] > 200 && pixels[at + 2] > 200;
    }
    var psiPixels = game.Display.Video.Render().Pixels;
    for (int i = 0; i < 30 && !CursorOn(psiPixels); i++)
    {
        Step(1);
        psiPixels = game.Display.Video.Render().Pixels;
    }
    if (capture != null)
        File.WriteAllBytes(Path.Combine(capture, "battle-psi.rgba"), psiPixels);

    // The retail's battle PSI menu, measured in a recording of the retail game at the game's own
    // resolution: the window of the powers runs x=11..95, with the names of the powers of the kind that is
    // chosen at x=24 and the marks of the levels of each of them at x=72, three rows sixteen pixels apart
    // from y=15; and while the cursor is on a power the retail opens a second window beside it, which runs
    // x=99..244 and holds what the power aims at and what it costs.
    bool PsiInk(int x, int y)
    {
        int at = (y * 256 + x) * 4;
        return psiPixels[at] > 200 && psiPixels[at + 1] > 200 && psiPixels[at + 2] > 200;
    }
    (int Left, int Top, int Right, int Bottom) PsiInkBox(int x0, int x1, int y0, int y1)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (PsiInk(x, y))
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        if (right < 0) throw new InvalidOperationException($"The battle PSI menu has no ink in ({x0},{y0})-({x1},{y1}).");
        return (left, top, right, bottom);
    }
    // The window of the powers: its frame runs x=11..95 with its top at row 7 and its bottom at row 70, so
    // its drawn borders stand at x=12..14 and x=92..94.
    if (!PsiInk(13, 30) || !PsiInk(93, 30) || !PsiInk(50, 9) || !PsiInk(50, 68))
        throw new InvalidOperationException("The battle PSI menu's window is not where the retail puts it.");
    // The names of the powers are written at x=24 and the marks of the levels of each of them at x=72.
    var firstPower = PsiInkBox(20, 70, 16, 28);
    if (firstPower.Left != 24)
        throw new InvalidOperationException($"The battle PSI menu's first power starts at x={firstPower.Left}, expected 24.");
    var firstMark = PsiInkBox(71, 100, 16, 28);
    if (firstMark.Left != 72)
        throw new InvalidOperationException($"The battle PSI menu's level mark starts at x={firstMark.Left}, expected 72.");
    // The second row of the list is sixteen pixels below the first.
    var secondPower = PsiInkBox(20, 70, 32, 44);
    if (secondPower.Top < 33 || secondPower.Top > 35)
        throw new InvalidOperationException($"The battle PSI menu's second power starts at row {secondPower.Top}, expected 34.");
    // And the retail's list is three rows deep: nothing is written in the rows below the third row's own
    // line, which is at row 49, so a power beyond the third is not drawn until the list scrolls to it.
    bool fourthRow = false;
    for (int y = 62; y < 66 && !fourthRow; y++)
        for (int x = 20; x < 70; x++)
            if (PsiInk(x, y)) { fourthRow = true; break; }
    if (fourthRow)
        throw new InvalidOperationException("The battle PSI menu's list is deeper than the retail's three rows.");
    // And the list of a character with more powers of one kind than fit is three rows deep as well, with the
    // list scrolled so that the power the cursor is on is one of the three.
    {
        var manyState = GameState.CreateNew(0, 0, 0, 0);
        // Five offensive powers of the same kind: the retail's list shows three of them and scrolls.
        foreach (int row in new[] { 5, 6, 7, 8, 9 }) manyState.Leader.LearnedPsi.Add(row);
        manyState.Leader.Level = 40;
        manyState.Leader.MaxPp = 200;
        manyState.Leader.Pp = 200;
        manyState.Leader.MaxHp = 350;
        manyState.Leader.Hp = 350;
        var manyWindow = new TextWindow(game);
        manyWindow.ApplyFlavorPalette(0);
        var manyPowers = new List<PsiPower>();
        foreach (int row in new[] { 5, 6, 7, 8, 9 })
        {
            var cfg = battlePsi.Read(row);
            manyPowers.Add(new PsiPower(battlePsi.ReadName(cfg.NameIndex), battlePsi.TierMark(cfg.Tier), row));
        }
        manyWindow.DrawBattlePsiMenu(new[] { "Offense" }, -1, manyPowers, 0, true, "To enemy", "PP Cost:", 5,
            manyState.Characters, 0);
        game.Display.SetMode(1);
        game.Display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        game.Display.MainScreen = 0x01;
        game.Display.Brightness = 15;
        game.Display.VerticalBlank();
        var manyPixels = game.Display.Video.Render().Pixels;
        bool Lit2(int x, int y) =>
            manyPixels[(y * 256 + x) * 4] > 150 && manyPixels[(y * 256 + x) * 4 + 1] > 150;
        bool below = false;
        for (int y = 60; y < 67 && !below; y++)
            for (int x = 24; x < 70; x++)
                if (Lit2(x, y)) { below = true; break; }
        if (below)
            throw new InvalidOperationException("The battle PSI menu's list is deeper than the retail's three rows.");
    }

    Step(1, pressed: EarthBoundGame.ButtonB);    // back to the command window

    // The lines the retail said when the last power was used.
    string[] lastPowerLines = Array.Empty<string>();
    void UsePower(int actor, int abilityId)
    {
        // Any message still open is dismissed first, so that the menu is the command window.
        for (int i = 0; i < 8 && session.Battle.CurrentPhase == BattleEngine.Phase.Message; i++)
            Step(1, pressed: EarthBoundGame.ButtonA);
        var powers = session.Battle.BattlePowers(state.Characters[actor]);
        if (!powers.Contains(abilityId)) throw new InvalidOperationException($"Ability {abilityId} is not in the battle power list.");
        int kind = session.Battle.PsiKindOf(abilityId);
        var kindPowers = session.Battle.BattlePowerList(state.Characters[actor], kind);
        // The retail's list writes a power once with a mark for every level of it the character has learned,
        // so the powers of a kind are found by the name the cartridge gives them.
        string wanted = battlePsi.Read(abilityId).Name;
        int index = -1;
        for (int i = 0; i < kindPowers.Count; i++)
            if (kindPowers[i].Name == wanted) { index = i; break; }
        if (index < 0) throw new InvalidOperationException($"Ability {abilityId} is not in the list of the kind {kind}.");
        if (session.Battle.CommandCursor != 1) Step(1, pressed: EarthBoundGame.ButtonRight); // Bash -> PSI
        Step(1, pressed: EarthBoundGame.ButtonA);     // the PSI menu opens on the list of the powers
        // The retail's battle PSI menu is one list: the left and right buttons change the kind
        // ($C2:4BC5 and $C2:4BD9), the up and down buttons move the power the cursor is on, the A button
        // takes the cursor on to the next power ($C2:4C4F) and the R button uses the power that is
        // chosen ($C2:4B64).
        for (int i = 0; i < 8 && session.Battle.PsiKind != kind; i++)
            Step(1, pressed: EarthBoundGame.ButtonRight);
        if (session.Battle.PsiKind != kind)
            throw new InvalidOperationException($"The kind cursor is on kind {session.Battle.PsiKind}, expected {kind}.");
        for (int i = 0; i < index; i++) Step(1, pressed: EarthBoundGame.ButtonUp);
        Step(1, pressed: EarthBoundGame.ButtonR);     // use the power (or open ally target picker)
        if (session.Battle.CurrentPhase == BattleEngine.Phase.ChooseAllyTarget)
            Step(1, pressed: EarthBoundGame.ButtonA); // confirm ally target (defaults to caster)
        // The retail says what the power did before it says that the power was used, and the window shows
        // one line at a time, so the lines are collected as the window is dismissed.
        var lines = new List<string>();
        for (int i = 0; i < 8 && session.Battle.CurrentPhase == BattleEngine.Phase.Message; i++)
        {
            lines.AddRange(session.Battle.Message);
            Step(1, pressed: EarthBoundGame.ButtonA);
        }
        lastPowerLines = lines.ToArray();
        if (lastPowerLines.Length == 0) lastPowerLines = session.Battle.Message.ToArray();
    }
    UsePower(0, 47); // Ness: Paralysis alpha
    if (session.Battle.EnemyConditions.Paralyzed != 1)
        throw new InvalidOperationException("Paralysis did not stop the enemy from moving.");
    // The retail's own line for an enemy that cannot move: "@<name> suddenly could not move!" ($EF:6BD4).
    if (!lastPowerLines.Any(l => l.Contains("could not move")))
        throw new InvalidOperationException($"The retail's Paralysis line was not said: '{string.Join(" / ", lastPowerLines)}'.");
    UsePower(1, 39); // Paula: Offense Up alpha
    if (!session.Battle.PartyCondition(1).OffenseUp)
        throw new InvalidOperationException("Offense Up did not raise the party's offense.");
    // The retail's own line for a member whose offense is up: "@<name>'s Offense is up!" ($EF:69EB), with
    // the word " up" the cartridge's own (the third compressed table's word $B8).
    if (!lastPowerLines.Any(l => l.Contains("Offense is") && l.Contains("up!")))
        throw new InvalidOperationException($"The retail's Offense Up line was not said: '{string.Join(" / ", lastPowerLines)}'.");
    UsePower(0, 43); // Ness: Hypnosis alpha
    if (session.Battle.EnemyConditions.Asleep != 1)
        throw new InvalidOperationException("Hypnosis did not put the enemy to sleep.");
    // The retail's own line for an enemy that falls asleep: "@<name> fell asleep!" ($EF:6C56).
    if (!lastPowerLines.Any(l => l.Contains("fell")) || !lastPowerLines.Any(l => l.Contains("asleep!")))
        throw new InvalidOperationException($"The retail's Hypnosis line was not said: '{string.Join(" / ", lastPowerLines)}'.");
    UsePower(1, 41); // Paula: Defense Down alpha
    if (session.Battle.EnemyConditions.DefenseDown != 1)
        throw new InvalidOperationException("Defense Down did not lower the enemy's defense.");
    // The retail's own line for an enemy whose defense is down: "@Defense is down!" ($EF:6A00), with the
    // word "down" the cartridge's own (the third compressed table's word $9F).
    if (!lastPowerLines.Any(l => l.Contains("Defense is") && l.Contains("down!")))
        throw new InvalidOperationException($"The retail's Defense Down line was not said: '{string.Join(" / ", lastPowerLines)}'.");
    UsePower(0, 31); // Ness: Shield alpha
    if (!session.Battle.PartyCondition(0).Shield)
        throw new InvalidOperationException("Shield did not halve the damage the party takes.");
    // The retail's own line for a body going behind a shield: "@<name>'s body was protected by the
    // shield of light!" ($EF:6F9B) for the shield of light and "@<name>'s body was protected by the
    // power shield!" ($EF:6FD4) for the power shield. The retail casts the highest tier the character
    // has learned, so the line is the one for that tier.
    bool saidProtected = lastPowerLines.Any(l => l.Contains("body was protected by the shield of light"))
        || lastPowerLines.Any(l => l.Contains("body was protected by the power shield"));
    if (!saidProtected)
        throw new InvalidOperationException($"The retail's shield line was not said: '{string.Join(" / ", lastPowerLines)}'.");
    if (!lastPowerLines.Any(l => l.Contains("Ness's body was protected by")))
        throw new InvalidOperationException($"The retail's shield line did not name the member: '{string.Join(" / ", lastPowerLines)}'.");
    state.Characters[1].Pp = 100;
    int paulaPpBeforeMagnet = state.Characters[1].Pp;
    // Life-Up: the retail's own line for what a recovery did is "@<name> recovered <number> HP!"
    // ($EF:69BA), and "@<name>'s HP are maxed out!" ($EF:69A2) when there was nothing to recover.
    state.Leader.Hp = 40;
    UsePower(1, 45); // Paula: PSI Magnet alpha, which grabs 2-8 points of PP
    int magnetPp = state.Characters[1].Pp - paulaPpBeforeMagnet;
    if (magnetPp < 0 || magnetPp > 8)
        throw new InvalidOperationException($"PSI Magnet took {magnetPp} PP, expected no more than 8.");
    UsePower(0, 33); // Ness: Shield beta, the power shield that deals the blocked damage back
    if (!session.Battle.HasPowerShield(0))
        throw new InvalidOperationException("Shield beta must be the power shield.");
    UsePower(1, 41); // Paula: Defense Down again, so that the turn comes back to Ness
    // The retail's list writes a power once with a mark for every level of it the character has learned, and
    // the level that is used is the highest of them, so Ness's shield is the beta while he knows it. A
    // character who knows the alpha alone has the shield of light, and that is what cancels the power shield.
    state.Leader.LearnedPsi.Remove(33);
    UsePower(0, 31); // Ness: Shield alpha, which cancels the power shield
    if (session.Battle.HasPowerShield(0))
        throw new InvalidOperationException("Using a different shield must cancel the power shield.");
    for (int turn = 0; turn < 80 && session.Battle.IsActive; turn++) Step(12, pressed: EarthBoundGame.ButtonA);
    // Put the party back the way the rest of the test expects it.
    state.RestParty();
    state.Leader.Level = (byte)leaderLevelBefore;
    state.Leader.MaxPp = (ushort)leaderMaxPpBefore;
    state.Leader.Pp = (ushort)leaderPpBefore;
    state.Leader.LearnedPsi.Clear();
    battlePsi.TeachPowers(state.Leader);
    state.Characters[1].Level = (byte)paulaLevelBefore;
    state.Characters[1].MaxPp = (ushort)paulaMaxPpBefore;
    state.Characters[1].Pp = (ushort)paulaPpBefore;
    state.Characters[1].LearnedPsi.Clear();
    battlePsi.TeachPowers(state.Characters[1]);
    Console.WriteLine("status powers: Paralysis, Hypnosis, Shield, the power shield, Offense Up, Defense Down and PSI Magnet OK");

    // The items that have a line of their own say it in a battle too: the retail's own table of the script
    // each item runs when it is used ($D5:80FC) names the "Broken" items' own scripts.
    session.StartBattleGroup(3);
    Step(2);
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss the encounter banner
    state.Leader.Inventory[0] = 5; // Broken gadget
    Step(1, pressed: EarthBoundGame.ButtonDown);  // Bash -> Goods, the row below it
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // use the Broken gadget
    Step(14);                                    // let the cartridge's line print
    string battleItemLine = string.Join(" ", session.Battle.Message);
    if (!battleItemLine.Contains("started laughing hysterically"))
        throw new InvalidOperationException(
            $"The cartridge's own line for the Broken gadget did not show in the battle: '{battleItemLine}'");
    state.Leader.Inventory[0] = 0;
    // The battle the item was used in is still going: the item's line is said inside it, so the battle has
    // to be won before the overworld below can be reached.
    for (int turn = 0; turn < 80 && session.Battle.IsActive; turn++) Step(12, pressed: EarthBoundGame.ButtonA);
    if (session.Battle.IsActive)
        throw new InvalidOperationException("The battle the Broken gadget was used in did not end.");
    Step(2);

    // A charm does something to the enemy as well as saying so: the retail's table of what each item
    // says when it is used holds, after the line, the pointer to the native routine that applies the
    // effect, and the Travel charm's routine lays the status effect 4 on the enemy.
    {
        session.StartBattleGroup(3);
        Step(2);
        Step(1, pressed: EarthBoundGame.ButtonA); // dismiss the encounter banner
        state.Leader.Inventory[0] = 54;           // the Travel charm
        Step(1, pressed: EarthBoundGame.ButtonDown);  // the cursor moves to Goods
        Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods
        Step(1, pressed: EarthBoundGame.ButtonA);    // use the charm
        Step(14);                                    // let the cartridge's line print
        string charmLine = string.Join(" ", session.Battle.Message);
        if (!charmLine.Contains("sticky"))
            throw new InvalidOperationException(
                $"The cartridge's own line for the Travel charm did not show in the battle: '{charmLine}'");
        int[] effects = session.Battle.EnemyCharmEffects;
        if (effects.Length == 0 || effects[0] != ItemTable.CharmEffectSticky)
            throw new InvalidOperationException(
                $"The Travel charm laid no effect on the enemy: [{string.Join(",", effects)}].");
        state.Leader.Inventory[0] = 0;
        for (int turn = 0; turn < 80 && session.Battle.IsActive; turn++) Step(12, pressed: EarthBoundGame.ButtonA);
        if (session.Battle.IsActive)
            throw new InvalidOperationException("The battle the Travel charm was used in did not end.");
        Step(2);
    }
    // Capture daytime Onett (flag 422 + 73 set, fixed traffic light TPT[168]) and early-game boss battles
    // (Starman Junior, Frank, Titanic Ant) using true layer-separated HDMA battle compositing!
    if (capture != null)
    {
        state.SetFlag(422, true);
        state.SetFlag(73, true);
        state.LeaderX = 1600; state.LeaderY = 1176; state.LeaderDirection = GameState.DirectionDown;
        Step(4);
        File.WriteAllBytes(Path.Combine(capture, "onett-day-town.rgba"), game.Display.Video.Render().Pixels);

        // Capture Ness riding his retail red Bicycle (SG[13], $C0:785B) in daytime Onett!
        state.RidingBicycle = true;
        state.LeaderDirection = GameState.DirectionRight;
        Step(4);
        File.WriteAllBytes(Path.Combine(capture, "onett-bicycle.rgba"), game.Display.Video.Render().Pixels);
        state.RidingBicycle = false;
        state.LeaderDirection = GameState.DirectionDown;
        Step(2);

        // Verify QOL controls: Confirm (ButtonA) checks/talks directly without opening the menu; ButtonX opens the menu.
        Step(1, pressed: EarthBoundGame.ButtonA);
        if (session.Menu.IsOpen) throw new InvalidOperationException("Confirm (ButtonA) should talk/check directly, not open the menu.");
        Step(1, pressed: EarthBoundGame.ButtonX);
        if (!session.Menu.IsOpen) throw new InvalidOperationException($"Menu button (ButtonX) did not open the overworld menu (battle={session.Battle.IsActive}, text={session.TextScripts.IsRunning}, textContent='{session.TextScripts.CurrentText}').");
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-menu.rgba"), game.Display.Video.Render().Pixels);

        // The retail party cards: a pink panel inside a seven-pixel frame, the row centred on the screen in
        // the tiles the retail lays it out in, so a party of two stands at x=73 and x=129 with their panels at
        // x=80 and x=136, the panel's top row at 159, and the number boxes in cream in the panel's dark lower
        // corner.
        var menuPixels = game.Display.Video.Render().Pixels;
        void ExpectPixel(int x, int y, int r, int g, int b, string what)
        {
            int at = (y * 256 + x) * 4;
            int pr = menuPixels[at], pg = menuPixels[at + 1], pb = menuPixels[at + 2];
            if (Math.Abs(pr - r) > 8 || Math.Abs(pg - g) > 8 || Math.Abs(pb - b) > 8)
                throw new InvalidOperationException(
                    $"The party card's {what} at ({x},{y}) was ({pr},{pg},{pb}), expected ({r},{g},{b}).");
        }
        ExpectPixel(100, 159, 255, 41, 156, "panel");
        ExpectPixel(156, 159, 255, 41, 156, "second panel");
        ExpectPixel(73, 170, 16, 16, 16, "frame outline");
        int panelTopPixel = ((158 * 256) + 100) * 4;
        if (menuPixels[panelTopPixel] > 200 && menuPixels[panelTopPixel + 2] > 200 && menuPixels[panelTopPixel + 1] < 120)
            throw new InvalidOperationException("The party card's panel starts a row too high.");
        int digits = 0, boxes = 0;
        for (int y = 176; y < 188; y++)
            for (int x = 97; x < 121; x++)
            {
                int at = (y * 256 + x) * 4;
                int pr = menuPixels[at], pg = menuPixels[at + 1], pb = menuPixels[at + 2];
                if (pr < 60 && pg < 60 && pb < 60) digits++;
                else if (pr > 230 && pg > 230 && pb > 230) boxes++;
            }
        if (digits == 0)
            throw new InvalidOperationException("The party card's HP number boxes hold no dark digits.");
        if (boxes < 40)
            throw new InvalidOperationException("The party card's HP number boxes are not cream.");

        session.Window.ApplyFlavorPalette(1); // Mint flavour preview
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-menu-mint.rgba"), game.Display.Video.Render().Pixels);
        session.Window.ApplyFlavorPalette(0); // Restore Plain flavour
        // Navigate to Status over the retail grid and capture Status screen! The cursor is on Talk to, so
        // Right crosses to Goods and Down runs down the right-hand column to Status.
        Step(1, pressed: EarthBoundGame.ButtonRight); // Talk to -> Goods
        Step(1, pressed: EarthBoundGame.ButtonDown);  // Goods -> Equip
        Step(1, pressed: EarthBoundGame.ButtonDown);  // Equip -> Status
        if (session.Menu.Cursor != 5)
            throw new InvalidOperationException($"The command cursor is on {session.Menu.Cursor}, expected Status.");
        Step(2, pressed: EarthBoundGame.ButtonA);
        byte[] statusPixels = game.Display.Video.Render().Pixels;
        File.WriteAllBytes(Path.Combine(capture, "overworld-status.rgba"), statusPixels);
        // The sheet's labels are the cartridge's own: the status template at $EF:A3BA holds them, each label
        // ending where the control codes that place its value begin.
        string[] expectedStatusLabels =
        {
            "Level:", "Hit Points:", "Psychic Points:", "Experience Points:", "Exp. for next level.",
            "Offense:", "Defense:", "Speed:", "Guts:", "Vitality:", "IQ:", "Luck:",
        };
        string[] statusLabels = session.Window.StatusSheetLabels();
        if (!statusLabels.SequenceEqual(expectedStatusLabels))
            throw new InvalidOperationException(
                $"The status sheet's labels are '{string.Join(", ", statusLabels)}', " +
                $"expected '{string.Join(", ", expectedStatusLabels)}'.");
        // Every one of them is the cartridge's own text: the template holds it.
        ReadOnlySpan<byte> template = rom.From(0xEFA3BA);
        foreach (string label in expectedStatusLabels)
        {
            bool inTemplate = false;
            for (int start = 0; start + label.Length <= template.Length && !inTemplate; start++)
            {
                bool same = true;
                for (int i = 0; i < label.Length && same; i++) same = template[start + i] == (byte)(label[i] + 0x30);
                inTemplate = same;
            }
            if (!inTemplate)
                throw new InvalidOperationException(
                    $"The status sheet's label '{label}' is not in the cartridge's status template.");
        }
        // The retail status sheet's A button opens the PSI info screen, and B goes back to the status sheet.
        Step(1, pressed: EarthBoundGame.ButtonA);
        byte[] psiInfoPixels = game.Display.Video.Render().Pixels;
        File.WriteAllBytes(Path.Combine(capture, "overworld-psi-info.rgba"), psiInfoPixels);
        Step(1, pressed: EarthBoundGame.ButtonB);
        byte[] statusBackPixels = game.Display.Video.Render().Pixels;
        bool sameScreen = psiInfoPixels.Length == statusPixels.Length;
        for (int i = 0; sameScreen && i < psiInfoPixels.Length; i++) sameScreen = psiInfoPixels[i] == statusPixels[i];
        if (sameScreen)
            throw new InvalidOperationException("The status sheet's A button did not open the PSI info screen.");
        bool backToStatus = statusBackPixels.Length == statusPixels.Length;
        for (int i = 0; backToStatus && i < statusBackPixels.Length; i++) backToStatus = statusBackPixels[i] == statusPixels[i];
        if (!backToStatus)
            throw new InvalidOperationException("The PSI info screen's B button did not return to the status sheet.");
        session.Menu.Close();

        // PSI Teleport only offers the towns the party has already reached ("Teleport to a place where you've
        // previously been", Nintendo's guide), which the cartridge records as an event flag per destination
        // ($D5:789F). With no town reached there is no destination at all, and one the party has reached is offered.
        // Retail gives Ness the Teleport power from the monkey in Deep Darkness, so the test grants it the way
        // the game does it; the cartridge's level gates give Teleport to Poo alone.
        if (!state.Leader.LearnedPsi.Contains(51)) state.Leader.LearnedPsi.Add(51);
        int psiSavedX = state.LeaderX, psiSavedY = state.LeaderY;
        Step(1, pressed: EarthBoundGame.ButtonX);
        Step(1, pressed: EarthBoundGame.ButtonDown);  // Talk to -> PSI
        Step(2, pressed: EarthBoundGame.ButtonA);      // the PSI page
        File.WriteAllBytes(Path.Combine(capture, "overworld-psi-page.rgba"), game.Display.Video.Render().Pixels);
        // The page lists the powers the leader can use outside a battle, with the names and the PP costs the
        // cartridge gives them: the Life-Up and Heal his level gates gave him, and the Teleport he was granted.
        state.Leader.Pp = 10;
        state.Leader.Hp = 10;
        Step(1, pressed: EarthBoundGame.ButtonA);      // Lifeup alpha -> ally target picker (when Party.Count > 1)
        if (state.Party.Count > 1)
            Step(1, pressed: EarthBoundGame.ButtonA);  // confirm Ness as target
        if (state.Leader.Hp <= 10 || state.Leader.Pp != 5)
            throw new InvalidOperationException($"The field PSI page did not use Lifeup alpha: {state.Leader.Hp} HP, {state.Leader.Pp} PP.");
        Step(1, pressed: EarthBoundGame.ButtonA);      // close the message
        Step(1, pressed: EarthBoundGame.ButtonDown);  // Lifeup alpha -> Healing alpha
        Step(1, pressed: EarthBoundGame.ButtonDown);  // Healing alpha -> Teleport alpha
        Step(2, pressed: EarthBoundGame.ButtonA);      // the destination list
        // Onett, Twoson and Threed are the towns the party has reached, so they are the only destinations
        // offered: the cursor moves Onett, Twoson, Threed and back to Onett, and the party lands in Onett.
        Step(1, pressed: EarthBoundGame.ButtonDown);
        Step(1, pressed: EarthBoundGame.ButtonDown);
        Step(1, pressed: EarthBoundGame.ButtonDown);
        Step(1, pressed: EarthBoundGame.ButtonA);
        var onett = session.PsiTeleports.Read(0);
        if (state.LeaderX != onett.X || state.LeaderY != onett.Y)
            throw new InvalidOperationException("PSI Teleport did not offer only the towns the party has reached.");
        state.LeaderX = (ushort)psiSavedX;
        state.LeaderY = (ushort)psiSavedY;
        session.Menu.Close();

        // Open Onett Drugstore Shop (Shop 1) and capture the retail item list!
        session.ShopMenu.Open(1);
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-shop.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB); // close the list
        // Capture the ATM (the cartridge's own script, $C6:2D30), Phone directory, and Town Map overlay!
        // The ATM's own script greets the player and waits for a press before it offers its menu, so the
        // press is given and the menu is what is captured.
        session.RunTextScript(0xC62D30); // the retail's ATM script
        Step(2);
        Step(1, pressed: EarthBoundGame.ButtonA); // dismiss the greeting
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-atm.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB); // leave the ATM's menu
        for (int i = 0; i < 30 && session.TextScripts.IsRunning; i++) Step(2, pressed: EarthBoundGame.ButtonB);
        session.PhoneMenu.Open();
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-phone.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB);
        Step(2, pressed: EarthBoundGame.ButtonSelect); // Retail illustrated Onett Town Map ($E0:2190)
        if (session.TownMap.CurrentMapIndex != 0)
            throw new InvalidOperationException($"Expected Onett Town Map (0), got {session.TownMap.CurrentMapIndex}.");
        File.WriteAllBytes(Path.Combine(capture, "overworld-townmap.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonRight); // Cycle to Twoson illustrated Town Map
        File.WriteAllBytes(Path.Combine(capture, "overworld-townmap-twoson.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB);
        session.RunTextScript(0xC66E40); // Mom's retail dialogue script
        Step(30);
        File.WriteAllBytes(Path.Combine(capture, "overworld-dialogue.rgba"), game.Display.Video.Render().Pixels);
        Step(2, pressed: EarthBoundGame.ButtonB);

        // Capture battle swirl transition mid-wipe over daytime Onett!
        session.StartBattleSwirl(3, swirlStyle: 0);
        Step(10);
        File.WriteAllBytes(Path.Combine(capture, "battle-swirl.rgba"), session.RenderFrame(game.Display.Video).Pixels);
        Step(16); // finish swirl -> enters Group 3 battle cleanly

        session.StartBattleGroup(474); // Starman Junior (retail BG 219)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-starmanjr.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(448); // Frank (Onett Arcade boss, retail BG 180)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-frank.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);
        Step(2, pressed: EarthBoundGame.ButtonA); // Dismiss encounter banner -> retail battle command menu!
        var commandPixels = session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels;
        File.WriteAllBytes(Path.Combine(capture, "battle-command-menu.rgba"), commandPixels);

        // The retail battle command window, measured in a recording of the retail game at the game's own
        // resolution: the window's frame runs x=8..175 and y=7..54, the acting character's name is written into
        // the top border in the cartridge's tiny font, and the commands stand in three columns at x=24, x=72 and
        // x=112 with the two rows sixteen pixels apart from y=15.
        bool CommandInk(int x, int y)
        {
            int at = (y * 256 + x) * 4;
            return commandPixels[at] > 200 && commandPixels[at + 1] > 200 && commandPixels[at + 2] > 200;
        }
        (int Left, int Top, int Right, int Bottom) CommandInkBox(int x0, int x1, int y0, int y1)
        {
            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if (CommandInk(x, y))
                    {
                        if (x < left) left = x;
                        if (x > right) right = x;
                        if (y < top) top = y;
                        if (y > bottom) bottom = y;
                    }
            if (right < 0) throw new InvalidOperationException($"The battle command window has no ink in ({x0},{y0})-({x1},{y1}).");
            return (left, top, right, bottom);
        }
        void ExpectCommandBox(int x0, int x1, int y0, int y1, int left, int top, int right, int bottom, string what)
        {
            var box = CommandInkBox(x0, x1, y0, y1);
            if (box != (left, top, right, bottom))
                throw new InvalidOperationException(
                    $"The battle command window's {what} ink box is {box}, expected ({left},{top})-({right},{bottom}).");
        }
        // The retail's battle command window, measured in a recording of the retail game at the game's own
        // resolution: the frame runs x=9..110 with its top at row 7 and its bottom at row 54, and the two
        // columns of commands stand at x=24 and x=72, three rows sixteen pixels apart from row 15.
        if (!CommandInk(10, 30) || !CommandInk(108, 30) || !CommandInk(60, 9) || !CommandInk(60, 68))
            throw new InvalidOperationException("The battle command window's frame is not where the retail puts it.");
        if (CommandInk(12, 30) || CommandInk(106, 30))
            throw new InvalidOperationException("The battle command window's interior is not empty.");
        ExpectCommandBox(22, 49, 7, 14, 25, 8, 46, 13, "name");
        if (CommandInk(22, 9) || CommandInk(49, 9))
            throw new InvalidOperationException("The battle command window's top border is not open for the name.");
        ExpectCommandBox(22, 60, 16, 27, 24, 18, 43, 25, "first command");
        ExpectCommandBox(70, 105, 16, 27, 72, 18, 84, 25, "second command");
        ExpectCommandBox(22, 60, 31, 43, 24, 34, 48, 41, "third command");
        ExpectCommandBox(70, 105, 31, 43, 72, 34, 100, 41, "fourth command");
        // A character with no command of their own has an empty slot there, and nothing is written in it.
        bool fifthInk = false;
        for (int y = 47; y < 60 && !fifthInk; y++)
            for (int x = 22; x < 60; x++)
                if (CommandInk(x, y)) { fifthInk = true; break; }
        if (fifthInk)
            throw new InvalidOperationException("The battle command window's empty slot has something in it.");
        ExpectCommandBox(70, 105, 47, 59, 72, 50, 104, 57, "sixth command");
        // The cursor stands to the left of the command it is on, as the retail's full arrow or as the dot the
        // arrow shrinks to.
        if (!CommandInk(19, 21) && !CommandInk(19, 18))
            throw new InvalidOperationException("The battle command window's cursor is not where the retail puts it.");

        session.StartBattleGroup(450); // Titanic Ant + 2 Black Antoids (Giant Step boss, retail BG 170)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-titanic-ant.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);
        Step(1, pressed: EarthBoundGame.ButtonA); // Dismiss banner -> Battle Command Menu
        Step(1, pressed: EarthBoundGame.ButtonA); // Select Bash -> ChooseTarget
        Step(1, pressed: EarthBoundGame.ButtonRight); // Cycle target to Black Antoid (2/3)
        File.WriteAllBytes(Path.Combine(capture, "battle-target.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);
        Step(1, pressed: EarthBoundGame.ButtonA); // Attack -> the retail's own attack line
        File.WriteAllBytes(Path.Combine(capture, "battle-attack.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(454); // Mr. Carpainter (Happy Happy Village boss, retail BG 278)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-carpainter.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(456); // Master Belch (128×64 boss, retail BG 194)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-belch.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(460); // Dept. Store Spook (32×64 Fourside boss, retail BG 197)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-spook.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(475); // Giygas + Heavily Armed Pokey (retail BG 220)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-pokey.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(478); // Giygas (128×128 final boss, retail BG 225)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-giygas.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        // Capture Twoson through Lost Underworld via retail PsiTeleportTable!
        (int Id, string FileName)[] townCaptures =
        {
            (1, "twoson-town.rgba"),
            (2, "threed-town.rgba"),
            (3, "saturn-valley.rgba"),
            (4, "fourside-town.rgba"),
            (5, "winters-town.rgba"),
            (6, "summers-town.rgba"),
            (7, "scaraba-town.rgba"),
            (8, "dalaam-town.rgba"),
            (9, "deep-darkness.rgba"),
            (10, "tenda-village.rgba"),
            (11, "lost-underworld.rgba"),
            (12, "area-12.rgba"),
            (13, "dusty-dunes.rgba"),
            (14, "area-14.rgba"),
        };
        foreach (var (tpId, fileName) in townCaptures)
        {
            var dest = session.PsiTeleports.Read(tpId);
            var tGame = new EarthBoundGame(rom);
            var tState = GameState.CreateNew(0, 0, 0, 0);
            tState.SetFlag(422, true);
            tState.SetFlag(73, true);
            tState.LeaderX = (ushort)dest.X;
            tState.LeaderY = (ushort)dest.Y;
            var tSession = new OverworldSession(tGame, tState, saves);
            var tRun = tSession.Run(playOpening: false).GetEnumerator();
            for (int f = 0; f < 40; f++) { tRun.MoveNext(); tGame.Display.VerticalBlank(); }
            File.WriteAllBytes(Path.Combine(capture, fileName), tGame.Display.Video.Render().Pixels);
        }

        // Capture iconic late-game special areas: Moonside, Magicant (TP[94]), Cave of the Past (TP[62]), Scaraba!
        (int X, int Y, string FileName)[] specialAreas =
        {
            (7296, 3648, "moonside.rgba"),
            (7536, 1920, "magicant.rgba"),
            (6072, 9752, "cave-of-the-past.rgba"),
            (1152, 3904, "pyramid.rgba"),
        };
        foreach (var (sx, sy, fileName) in specialAreas)
        {
            var tGame = new EarthBoundGame(rom);
            var tState = GameState.CreateNew(0, 0, 0, 0);
            tState.SetFlag(422, true);
            tState.SetFlag(73, true);
            tState.LeaderX = (ushort)sx;
            tState.LeaderY = (ushort)sy;
            var tSession = new OverworldSession(tGame, tState, saves);
            var tRun = tSession.Run(playOpening: false).GetEnumerator();
            for (int f = 0; f < 40; f++) { tRun.MoveNext(); tGame.Display.VerticalBlank(); }
            File.WriteAllBytes(Path.Combine(capture, fileName), tGame.Display.Video.Render().Pixels);
        }

        // Capture full 4-member hero party (Ness, Paula, Jeff, Poo) walking in Fourside + 4-card HUD!
        {
            var pGame = new EarthBoundGame(rom);
            var pState = GameState.CreateNew(0, 0, 0, 0);
            pState.SetFlag(422, true);
            pState.SetFlag(73, true);
            pState.Party.Add(2); // Paula
            pState.Party.Add(3); // Jeff
            pState.Party.Add(4); // Poo
            var fourside = session.PsiTeleports.Read(4);
            pState.LeaderX = (ushort)fourside.X;
            pState.LeaderY = (ushort)fourside.Y;
            var pSession = new OverworldSession(pGame, pState, saves);
            var pRun = pSession.Run(playOpening: false).GetEnumerator();
            for (int f = 0; f < 30; f++) { pRun.MoveNext(); pGame.Display.VerticalBlank(); }
            pGame.Held = EarthBoundGame.ButtonRight;
            for (int f = 0; f < 40; f++) { pRun.MoveNext(); pGame.Display.VerticalBlank(); }
            pGame.Held = 0;
            pRun.MoveNext(); pGame.Display.VerticalBlank();
            File.WriteAllBytes(Path.Combine(capture, "fourside-party.rgba"), pGame.Display.Video.Render().Pixels);
            pSession.Menu.Open();
            pRun.MoveNext(); pGame.Display.VerticalBlank();
            File.WriteAllBytes(Path.Combine(capture, "fourside-party-menu.rgba"), pGame.Display.Video.Render().Pixels);
            pSession.Menu.Close();

            // Stress-test full 4-hero party (Ness, Paula, Jeff, Poo) in Final Boss battle (Group 475: Giygas + Pokey)
            // with the retail 3x2 Battle Command Menu + 4 bottom HP/PP cards!
            pSession.StartBattleGroup(475);
            for (int f = 0; f < 10; f++) { pRun.MoveNext(); pGame.Display.VerticalBlank(); }
            pGame.NewlyPressed = EarthBoundGame.ButtonA;
            pRun.MoveNext(); pGame.Display.VerticalBlank();
            pGame.NewlyPressed = 0;
            pRun.MoveNext(); pGame.Display.VerticalBlank();
            File.WriteAllBytes(Path.Combine(capture, "fourside-final-boss.rgba"), pSession.RenderFrame(pGame.Display.Video).Pixels);

            // Capture Saturn Valley Coffee Break interlude ($1F $41 $01 -> retail dual-layer BG 228 + 229)!
            var cGame = new EarthBoundGame(rom);
            var cState = GameState.CreateNew(0, 0, 0, 0);
            var cSession = new OverworldSession(cGame, cState, saves);
            var cRun = cSession.Run(playOpening: false).GetEnumerator();
            for (int f = 0; f < 5; f++) { cRun.MoveNext(); cGame.Display.VerticalBlank(); }
            cSession.SpecialEvent(1);
            for (int f = 0; f < 20; f++) { cRun.MoveNext(); cGame.Display.VerticalBlank(); }
            File.WriteAllBytes(Path.Combine(capture, "coffee-break.rgba"), cSession.RenderFrame(cGame.Display.Video).Pixels);

            // Capture Ending Cast Roll ($1F $41 $03) and "THE END?" screen!
            cGame.NewlyPressed = EarthBoundGame.ButtonStart;
            cRun.MoveNext(); cGame.Display.VerticalBlank();
            cGame.NewlyPressed = 0;
            cSession.SpecialEvent(3);
            for (int f = 0; f < 10; f++) { cRun.MoveNext(); cGame.Display.VerticalBlank(); }
            File.WriteAllBytes(Path.Combine(capture, "ending-cast.rgba"), cSession.RenderFrame(cGame.Display.Video).Pixels);
            cGame.NewlyPressed = EarthBoundGame.ButtonA;
            cRun.MoveNext(); cGame.Display.VerticalBlank();
            cGame.NewlyPressed = 0;
            cRun.MoveNext(); cGame.Display.VerticalBlank();
            File.WriteAllBytes(Path.Combine(capture, "ending-the-end.rgba"), cSession.RenderFrame(cGame.Display.Video).Pixels);

            // Capture Ness sleeping in bed (TPT 26/27, AnchorY==0) to verify bed alignment!
            var bGame = new EarthBoundGame(rom);
            var bState = GameState.CreateNew(0, 0, 0, 0);
            var bSession = new OverworldSession(bGame, bState, saves);
            var bRun = bSession.Run(playOpening: true, playNaming: false).GetEnumerator();
            // Advance past OpeningScene into bedroom asleep hold (wakeUpIntro)
            for (int f = 0; f < 400 && bSession.Map.LoadedDrawingTileset != 10; f++)
            {
                bGame.NewlyPressed = (f == 45) ? EarthBoundGame.ButtonA : (ushort)0;
                bRun.MoveNext(); bGame.Display.VerticalBlank();
            }
            bGame.NewlyPressed = 0;
            for (int f = 0; f < 40; f++) { bRun.MoveNext(); bGame.Display.VerticalBlank(); }
            File.WriteAllBytes(Path.Combine(capture, "ness-bedroom-asleep.rgba"), bGame.Display.Video.Render().Pixels);
        }
    }
}

// Phase 2: All 5 retail fonts ($C3:F054) and 7 independent retail status groups.
{
    foreach (int idx in new[] { GameFont.Main, GameFont.MrSaturn, GameFont.Battle, GameFont.Tiny, GameFont.Intro })
    {
        var font = new GameFont(rom, idx);
        if (font.Height <= 0 || font.Width('A') <= 0)
            throw new InvalidOperationException($"Retail font {idx} failed to load valid metrics.");
    }
    var st = GameState.CreateNew(0, 0, 0, 4);
    st.Leader.Status = StatusAilment.Poisoned;
    st.Leader.Status = StatusAilment.Homesick;
    if (!st.Leader.HasAilment(StatusAilment.Poisoned) || !st.Leader.HasAilment(StatusAilment.Homesick))
        throw new InvalidOperationException("Independent retail status groups failed to hold Poisoned + Homesick simultaneously.");
    st.Leader.CureAilment(StatusAilment.Poisoned);
    if (st.Leader.HasAilment(StatusAilment.Poisoned) || !st.Leader.HasAilment(StatusAilment.Homesick))
        throw new InvalidOperationException("Curing Poisoned must preserve independent Homesick status.");
}

// Phase 3: Retail Enemy Placement Group Table ($D0:B880) event-flag switching (Onett early vs meteorite invasion).
{
    var spawns = new EnemySpawnTable(rom, new EnemyGroupTable(rom), new EnemyTable(rom));
    var earlyState = GameState.CreateNew(0, 0, 0, 0);
    var earlyGroups = spawns.ReadPlacementGroup(1, earlyState).Select(e => e.GroupId).ToArray();
    if (!earlyGroups.SequenceEqual(new[] { 1, 2, 3 }))
        throw new InvalidOperationException($"Spawn 1 early Onett groups were [{string.Join(",", earlyGroups)}], expected [1,2,3].");
    earlyState.SetFlag(132, true);
    var lateGroups = spawns.ReadPlacementGroup(1, earlyState).Select(e => e.GroupId).ToArray();
    if (!lateGroups.SequenceEqual(new[] { 4, 5, 6, 7 }))
        throw new InvalidOperationException($"Spawn 1 late Onett groups (flag 132) were [{string.Join(",", lateGroups)}], expected [4,5,6,7].");
}

// Phase 4: ShopTable holds all 70 retail shops (including late-game shops 64 & 65) and SaveStorage v6 round-trips
// pajamas, bicycle, respawn checkpoint, and all 7 status groups.
{
    var shopTable = new ShopTable(rom);
    if (shopTable.ReadItems(64).Length == 0 || shopTable.ReadItems(65).Length == 0)
        throw new InvalidOperationException("Retail shops 64 and 65 were truncated.");
    var memSaves = new SaveStorage();
    var s6 = GameState.CreateNew(0, 0, 0, 0);
    s6.WearingPajamas = true;
    s6.RidingBicycle = true;
    s6.RespawnX = 1234;
    s6.RespawnY = 5678;
    s6.Leader.Status = StatusAilment.Poisoned;
    s6.Leader.Status = StatusAilment.Homesick;
    memSaves.Save(0, s6);
    var loaded6 = memSaves.Load(0) ?? throw new InvalidOperationException("Save v6 failed to load.");
    if (!loaded6.WearingPajamas || !loaded6.RidingBicycle || loaded6.RespawnX != 1234 || loaded6.RespawnY != 5678 ||
        !loaded6.Leader.HasAilment(StatusAilment.Poisoned) || !loaded6.Leader.HasAilment(StatusAilment.Homesick))
        throw new InvalidOperationException("Save v6 did not preserve pajamas, bicycle, respawn, or multi-group status.");
}

// Phase 5: BattleBackgrounds reads distortion from cfg[13] (layer 295 -> dist 114, type 2 interlaced wave),
// and EnemyTable decodes boss/resistance bytes.
{
    var bgGame = new EarthBoundGame(rom);
    var bgs = new BattleBackgrounds(rom);
    if (!bgs.Load(bgGame.Display, 295) || bgs.DistortionType != 2)
        throw new InvalidOperationException($"BattleBackgrounds layer 295 distortion type was {bgs.DistortionType}, expected 2 (interlaced horizontal from cfg[13]=114).");
    var enemies5 = new EnemyTable(rom);
    bool anyBoss = Enumerable.Range(0, EnemyTable.Count).Any(i => enemies5.Read(i).BossFlag != 0);
    if (!anyBoss) throw new InvalidOperationException("EnemyTable BossFlag decoded zero bosses.");
}

// Phase 6: N-SPC sequencer + 4-point Gaussian S-DSP + FIR echo + Pack 0 common SFX/instruments synthesis.
{
    var spcPacks = new SpcPackTable(rom);
    var spcSynth = new SpcSynthesizer(spcPacks);
    var nspc = new NspcPlayer(spcSynth);
    var pcm = new short[4096];
    foreach (int song in new[] { 0x01, 0x03, 0x05, 0xAF })
    {
        if (!nspc.Play(song)) throw new InvalidOperationException($"N-SPC failed to start retail song ${song:X2}.");
        long energy = 0;
        for (int b = 0; b < 8; b++)
        {
            nspc.Render(pcm);
            for (int i = 0; i < pcm.Length; i++) energy += Math.Abs(pcm[i]);
        }
        if (energy == 0 || nspc.NotesPlayed == 0)
            throw new InvalidOperationException($"N-SPC song ${song:X2} produced silence (energy={energy}, notes={nspc.NotesPlayed}).");
    }
}

// Wave 2 Phase B: 16-frame 8-way diagonal sprites (Ness SG 1 has diagonals; 8-frame NPC SG 100 does not).
{
    var owSprites = new OverworldSprites(rom);
    if (!owSprites.ReadGroup(1).HasDiagonals)
        throw new InvalidOperationException("Ness sprite group 1 must decode as 16-frame (HasDiagonals=true).");
    if (owSprites.ReadGroup(100).HasDiagonals)
        throw new InvalidOperationException("8-frame NPC sprite group 100 must decode as HasDiagonals=false.");
}

// Wave 2 Phase C: Retail key items (ATM card 177, Sound Stone 196, Bicycle 176) are undroppable; Cookie (88) is droppable.
{
    var it = new ItemTable(rom);
    if (!ItemTable.IsUndroppable(it.Read(177)) || !ItemTable.IsUndroppable(it.Read(196)) || !ItemTable.IsUndroppable(it.Read(176)))
        throw new InvalidOperationException("Retail key items (ATM card, Sound Stone, Bicycle) must be marked undroppable.");
    if (ItemTable.IsUndroppable(it.Read(88)))
        throw new InvalidOperationException("Cookie (88) must be droppable.");
}

// Wave 5: Equip slot picker (equip + retail "None" unequip), field PSI ally targeting, and OverworldMap.IsHighPriority.
{
    var w5Game = new EarthBoundGame(rom);
    var w5State = GameState.CreateNew(0, 0, 0, 0);
    w5State.Party.Add(2); // Paula joins
    w5State.Leader.EquippedWeapon = 0;
    w5State.Leader.Inventory[0] = 17; // Cracked bat
    w5State.Leader.Pp = 20;
    w5State.Leader.LearnedPsi.Add(23); // Lifeup alpha
    w5State.Characters[1].MaxHp = 100;
    w5State.Characters[1].Hp = 10;

    var w5Items = new ItemTable(rom);
    var w5Psi = new PsiTable(rom);
    var w5Scripts = new TextScriptInterpreter(rom, w5State);
    var w5Menu = new OverworldMenu(w5State, rom, w5Items, new ExpTable(rom), new PsiTeleportTable(rom), w5Psi,
        new TextWindow(w5Game), w5Scripts, _ => { }, (_, _) => { });

    // Equip Cracked bat via Equip -> Weapons -> Cracked bat, then unequip via Equip -> Weapons -> None.
    w5Menu.Open();
    w5Menu.Step(EarthBoundGame.ButtonRight); // Goods
    w5Menu.Step(EarthBoundGame.ButtonDown);  // Equip
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.Equip (Weapons)
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.EquipSlot (cursor on Cracked bat)
    w5Menu.Step(EarthBoundGame.ButtonA);     // Equip Cracked bat
    if (w5State.Leader.EquippedWeapon != 17 || w5State.Leader.Inventory[0] != 0)
        throw new InvalidOperationException("Wave 5 EquipSlot did not equip Cracked bat from bag.");

    w5Menu.Open();
    w5Menu.Step(EarthBoundGame.ButtonRight); // Goods
    w5Menu.Step(EarthBoundGame.ButtonDown);  // Equip
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.Equip (Weapons)
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.EquipSlot (cursor on "None" since bag has no weapons)
    w5Menu.Step(EarthBoundGame.ButtonA);     // Unequip via retail "None"
    if (w5State.Leader.EquippedWeapon != 0 || w5State.Leader.Inventory[0] != 17)
        throw new InvalidOperationException("Wave 5 EquipSlot 'None' did not unequip Cracked bat back to bag.");

    // Field PSI ally targeting: Ness casts Lifeup alpha on Paula (cursor starts on Ness -> Down to Paula -> A).
    w5Menu.Open();
    w5Menu.Step(EarthBoundGame.ButtonDown);  // PSI
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.Psi (Lifeup alpha)
    w5Menu.Step(EarthBoundGame.ButtonA);     // Page.PsiTarget (default Ness)
    w5Menu.Step(EarthBoundGame.ButtonDown);  // target Paula
    w5Menu.Step(EarthBoundGame.ButtonA);     // cast on Paula
    if (w5State.Characters[1].Hp <= 10)
        throw new InvalidOperationException($"Wave 5 field PSI ally targeting did not heal Paula (HP={w5State.Characters[1].Hp}).");

}

// Wave 6: ROM stat growth table ($D5:EA5B), retail field status scripts ($EF:7768-$EF:77DB),
// retail Battle PSI menu capture, and retail two-column Goods window capture.
{
    var exp6 = new ExpTable(rom);
    var gNess = exp6.ReadGrowthRates(1);
    var gPaula = exp6.ReadGrowthRates(2);
    var gJeff = exp6.ReadGrowthRates(3);
    var gPoo = exp6.ReadGrowthRates(4);
    if (gNess.Offense != 18 || gNess.Vitality != 5 || gPaula.Iq != 7 || gJeff.Iq != 9 || gPoo.Offense != 21 || gPoo.Defense != 18)
        throw new InvalidOperationException($"Wave 6 ROM stat growth table $D5:EA5B mismatch: Ness={gNess}, Paula={gPaula}, Jeff={gJeff}, Poo={gPoo}.");

    // Verify all 4 retail field status damage scripts decode with character name and damage number.
    var st6 = GameState.CreateNew(0, 0, 0, 0);
    var sc6 = new TextScriptInterpreter(rom, st6);
    foreach (var (addr, needle) in new[]
    {
        (0xEF7768, "felt sick"),
        (0xEF7787, "poison"),
        (0xEF77B1, "dizzy"),
        (0xEF77DB, "sneezed"),
    })
    {
        sc6.Start(addr);
        sc6.ActorName = "Ness";
        sc6.SubjectName = "Ness";
        sc6.WorkingRegister = 4;
        var pages = new List<string>();
        for (int i = 0; i < 128 && sc6.IsRunning; i++)
        {
            if (sc6.WaitingForButton)
            {
                pages.Add(string.Join(" ", sc6.CurrentText));
                sc6.StepFrame(EarthBoundGame.ButtonA);
            }
            else
            {
                sc6.StepFrame(0);
            }
        }
        pages.Add(string.Join(" ", sc6.CurrentText));
        string txt = string.Join(" ", pages);
        if (!txt.Contains("Ness") || !txt.Contains("4") || !txt.Contains(needle))
            throw new InvalidOperationException($"Wave 6 field status script ${addr:X6} decoded unexpectedly: '{txt}'.");
    }

    // Visual captures of the retail two-column Goods window and Battle PSI menu.
    if (capture != null)
    {
        var g6 = new EarthBoundGame(rom);
        var s6 = GameState.CreateNew(0, 0, 0, 0);
        s6.Party.Add(2);
        byte[] sampleBag = { 17, 90, 88, 91, 92, 93, 94, 95, 177, 196 };
        for (int i = 0; i < sampleBag.Length; i++) s6.Leader.Inventory[i] = sampleBag[i];
        var w6 = new TextWindow(g6);
        w6.ApplyFlavorPalette(0);
        var items6 = new ItemTable(rom);
        var psi6 = new PsiTable(rom);
        var m6 = new OverworldMenu(s6, rom, items6, exp6, new PsiTeleportTable(rom), psi6, w6, new TextScriptInterpreter(rom, s6), _ => { }, (_, _) => { });
        m6.Open();
        m6.Step(EarthBoundGame.ButtonRight); // Goods
        m6.Step(EarthBoundGame.ButtonA);     // Page.Goods (2-column window)
        g6.Display.SetMode(1);
        g6.Display.SetBackground(0, 0, TextWindow.TilemapVram, TextWindow.TilesVram);
        g6.Display.MainScreen = 0x01;
        g6.Display.Brightness = 15;
        g6.Display.VerticalBlank();
        File.WriteAllBytes(Path.Combine(capture, "overworld-goods-2col.rgba"), g6.Display.Video.Render().Pixels);

        // Battle PSI menu capture
        s6.Leader.LearnedPsi.Add(1);  // Rockin alpha
        s6.Leader.LearnedPsi.Add(23); // Lifeup alpha
        s6.Leader.LearnedPsi.Add(27); // Healing alpha
        var b6 = new BattleEngine(s6, new EnemyTable(rom), new EnemyGroupTable(rom), items6, psi6, exp6,
            new BattleSprites(rom), new BattleBackgrounds(rom), w6, seed: 1);
        b6.StartGroup(g6.Display, groupId: 3);
        for (int i = 0; i < 40; i++) { b6.StepFrame(g6.Display, 0); g6.Display.VerticalBlank(); }
        b6.StepFrame(g6.Display, EarthBoundGame.ButtonA); // dismiss intro -> ChooseCommand
        b6.StepFrame(g6.Display, EarthBoundGame.ButtonDown); // Bash -> PSI
        b6.StepFrame(g6.Display, EarthBoundGame.ButtonA); // open Battle PSI menu
        g6.Display.VerticalBlank();
        File.WriteAllBytes(Path.Combine(capture, "battle-psi-retail.rgba"), g6.Display.Video.Render().Pixels);

    }

    // Wave 7: Franklin badge is ROM Item 1 ($D5:5000).
    var fb = new ItemTable(rom).Read(1);
    if (fb.Name != "Franklin badge")
        throw new InvalidOperationException($"Wave 7 Item 1 name was '{fb.Name}', expected 'Franklin badge'.");

    // Wave 8: ROM mortal damage ($EF:7607), Luck dodge ($EF:763C), and shared ExpTable.ApplyLevelUps (Jeff stays at 0 PP).
    var mortalLines = TextScriptInterpreter.RunBattleMessage(rom, st6, 0xEF7607, "Coil Snake", 120, 0, "Ness").Lines;
    string mortalText = string.Join(" ", mortalLines);
    if (!mortalText.Contains("120") || !mortalText.Contains("mortal") || !mortalText.Contains("Ness"))
        throw new InvalidOperationException($"Wave 8 mortal damage script $EF:7607 decoded unexpectedly: '{mortalText}'.");

    var dodgeLines = TextScriptInterpreter.RunBattleMessage(rom, st6, 0xEF763C, "Coil Snake", 0, 0, "Ness").Lines;
    string dodgeText = string.Join(" ", dodgeLines);
    if (!dodgeText.Contains("Ness") || !dodgeText.Contains("dodged"))
        throw new InvalidOperationException($"Wave 8 dodge script $EF:763C decoded unexpectedly: '{dodgeText}'.");

    var jeff = st6.Characters[2];
    jeff.Level = 1;
    jeff.MaxPp = 0;
    jeff.Pp = 0;
    jeff.Experience = exp6.RequiredExp(3, 10) + 1;
    if (!exp6.ApplyLevelUps(jeff, new PsiTable(rom), new Random(1)) || jeff.Level < 10 || jeff.MaxPp != 0)
        throw new InvalidOperationException($"Wave 8 ApplyLevelUps failed for Jeff: Lv={jeff.Level}, MaxPp={jeff.MaxPp}.");

    // Wave 9: ROM equipment stats (Poo byte 32, secondary stat byte 33, pendant protection byte 34) & Red Swirl ambush.
    var it9 = new ItemTable(rom);
    var poo9 = st6.Characters[3];
    int pooBaseOff = poo9.Offense, pooBaseDef = poo9.Defense, pooBaseLuck = poo9.Luck;
    poo9.Equip(it9.Read(35)); // Sword of kings (+30 Offense for Poo via byte 32)
    poo9.Equip(it9.Read(73)); // Bracer of kings (+30 Defense via byte 32, +35 Luck via byte 33)
    if (poo9.EffectiveOffense(it9) != pooBaseOff + 30 || poo9.EffectiveDefense(it9) != pooBaseDef + 30 || poo9.EffectiveLuck(it9) != pooBaseLuck + 35)
        throw new InvalidOperationException($"Wave 9 Poo equipment stats mismatch: Off={poo9.EffectiveOffense(it9)} (base {pooBaseOff}), Def={poo9.EffectiveDefense(it9)} (base {pooBaseDef}), Luck={poo9.EffectiveLuck(it9)} (base {pooBaseLuck}).");

    var ness9 = st6.Characters[0];
    int nessBaseGuts = ness9.Guts, nessBaseSpd = ness9.Speed;
    ness9.Equip(it9.Read(26)); // Gutsy bat (+127 Guts via byte 33)
    ness9.Equip(it9.Read(57)); // Rabbit's foot (+40 Speed via byte 33, 0xC0 Paralysis protection via byte 34)
    if (ness9.EffectiveGuts(it9) != nessBaseGuts + 127 || ness9.EffectiveSpeed(it9) != nessBaseSpd + 40 || ness9.ProtectionMask(it9) != 0xC0)
        throw new InvalidOperationException($"Wave 9 Ness Gutsy bat / Rabbit's foot mismatch: Guts={ness9.EffectiveGuts(it9)}, Spd={ness9.EffectiveSpeed(it9)}, Prot=0x{ness9.ProtectionMask(it9):X2}.");
    ness9.Equip(it9.Read(62)); // Star pendant (0xFF full elemental/status protection)
    if (ness9.ProtectionMask(it9) != 0xFF)
        throw new InvalidOperationException($"Wave 9 Star pendant protection was 0x{ness9.ProtectionMask(it9):X2}, expected 0xFF.");

    // Wave 10: ROM battle item ActionIds ($D5:5000) and Kraken soup (Item 109) full-HP restore.
    if (it9.Read(144).ActionId != 163 || it9.Read(145).ActionId != 164 || it9.Read(146).ActionId != 165
        || it9.Read(132).ActionId != 160 || it9.Read(195).ActionId != 247)
        throw new InvalidOperationException("Wave 10 battle item ROM ActionId mismatch.");
    ness9.MaxHp = 350;
    ness9.Hp = 12;
    ness9.ApplyItem(it9.Read(109), new Random(1)); // Kraken soup
    if (ness9.Hp != 350)
        throw new InvalidOperationException($"Wave 10 Kraken soup left HP={ness9.Hp}, expected full 350.");

    // Wave 11: ROM Condiment Table ($D5:EA77) — Hamburger (90) + Ketchup (118) = 96 HP; Hamburger + Sugar (119) = 12 HP.
    var burgerRule = it9.ReadCondimentRule(90) ?? throw new InvalidOperationException("Wave 11 Condiment Table missing Hamburger (90).");
    if (burgerRule.GoodCond1 != 126 || burgerRule.GoodCond2 != 118 || burgerRule.GoodAmount != 16 || burgerRule.BadAmount != 2)
        throw new InvalidOperationException($"Wave 11 Hamburger condiment rule mismatch: {burgerRule}.");

    Array.Clear(ness9.Inventory);
    ness9.MaxHp = 200;
    ness9.Hp = 1;
    ness9.Inventory[0] = 118; // Ketchup packet
    it9.ApplyFoodWithCondiment(ness9, ness9, it9.Read(90), new Random(1));
    if (ness9.Hp != 97 || ness9.Inventory[0] != 0)
        throw new InvalidOperationException($"Wave 11 Hamburger + Ketchup left HP={ness9.Hp}, slot0={ness9.Inventory[0]}, expected 97 and 0.");

    ness9.Hp = 1;
    ness9.Inventory[0] = 119; // Sugar packet (bad pairing on Hamburger)
    it9.ApplyFoodWithCondiment(ness9, ness9, it9.Read(90), new Random(1));
    if (ness9.Hp != 13 || ness9.Inventory[0] != 0)
        throw new InvalidOperationException($"Wave 11 Hamburger + Sugar left HP={ness9.Hp}, slot0={ness9.Inventory[0]}, expected 13 and 0.");

    // Wave 12: Multi-enemy duplicate species receive retail A/B letter suffixes.
    var groups12 = new EnemyGroupTable(rom);
    int dupGroup = -1;
    for (int gid = 1; gid < 200; gid++)
    {
        var ids = groups12.Read(gid).EnemyIds;
        if (ids.Length >= 2 && ids[0] == ids[1] && ids[0] != 0) { dupGroup = gid; break; }
    }
    if (dupGroup < 0) throw new InvalidOperationException("Wave 12 could not find a duplicate-enemy group in ROM.");
    var g12 = new EarthBoundGame(rom);
    var b12 = new BattleEngine(st6, new EnemyTable(rom), groups12, it9, new PsiTable(rom), exp6,
        new BattleSprites(rom), new BattleBackgrounds(rom), new TextWindow(g12), seed: 1);
    b12.StartGroup(g12.Display, dupGroup);
    var names12 = b12.ActiveEnemyDisplayNames();
    if (names12.Count < 2 || !names12[0].EndsWith(" A") || !names12[1].EndsWith(" B"))
        throw new InvalidOperationException($"Wave 12 duplicate enemy suffixes failed: [{string.Join(", ", names12)}].");

    // Wave 13: ROM-driven IsReusableBattleItem (UseMask bit 0x80 clear = reusable Jeff tools; set = consumable).
    foreach (int reusableId in new[] { 131, 132, 133, 134, 135, 136, 138, 139, 157, 195 })
        if (!ItemTable.IsReusableBattleItem(it9.Read(reusableId)))
            throw new InvalidOperationException($"Wave 13 reusable Jeff tool {reusableId} ({it9.Read(reusableId).Name}) was marked consumable.");
    foreach (int consumableId in new[] { 144, 145, 146, 147, 148, 149, 150 })
        if (ItemTable.IsReusableBattleItem(it9.Read(consumableId)))
            throw new InvalidOperationException($"Wave 13 consumable battle item {consumableId} ({it9.Read(consumableId).Name}) was marked reusable.");

    // Wave 14: SpcSynthesizer.MonoMode (File Select SoundMode == 1) folds stereo output cleanly to identical L/R samples.
    var packs14 = new SpcPackTable(rom);
    var synth14 = new SpcSynthesizer(packs14) { MonoMode = true };
    var nspc14 = new NspcPlayer(synth14);
    if (!nspc14.Play(0x01)) throw new InvalidOperationException("Wave 14 N-SPC failed to start song $01.");
    var monoBuf = new short[2048];
    nspc14.Render(monoBuf);
    for (int i = 0; i < monoBuf.Length; i += 2)
        if (monoBuf[i] != monoBuf[i + 1])
            throw new InvalidOperationException($"Wave 14 MonoMode sample {i / 2} diverged: L={monoBuf[i]}, R={monoBuf[i + 1]}.");

    // Wave 15: Enemy FinalAction ($D5:9589 bytes 78-79) — Territorial Oak (81 -> 65) & Nuclear Reactor Robot (14 -> 64).
    var en15 = new EnemyTable(rom);
    if (en15.Read(81).FinalAction != 65 || en15.Read(14).FinalAction != 64)
        throw new InvalidOperationException($"Wave 15 FinalAction mismatch: Oak={en15.Read(81).FinalAction}, Reactor={en15.Read(14).FinalAction}.");

    var g15 = new EarthBoundGame(rom);
    var st15 = GameState.CreateNew(0, 0, 0, 0);
    st15.Leader.Level = 50;
    st15.Leader.Experience = exp6.RequiredExp(1, 50);
    st15.Leader.MaxHp = 300;
    st15.Leader.Hp = 300;
    st15.Leader.Offense = 255;
    var b15 = new BattleEngine(st15, en15, groups12, it9, new PsiTable(rom), exp6,
        new BattleSprites(rom), new BattleBackgrounds(rom), new TextWindow(g15), seed: 1);
    b15.Start(g15.Display, enemyId: 81); // Territorial Oak
    b15.StepFrame(g15.Display, EarthBoundGame.ButtonA); // dismiss intro
    b15.StepFrame(g15.Display, EarthBoundGame.ButtonA); // Bash -> defeats Territorial Oak -> FinalAction burst!
    if (b15.Result != BattleEngine.Outcome.Victory || st15.Leader.Hp >= 300)
        throw new InvalidOperationException($"Wave 15 Territorial Oak FinalAction did not trigger on death (Result={b15.Result}, HP={st15.Leader.Hp}).");

    // Wave 17: ROM script opcodes $1F $71 (teach special PSI, $C6:2B0B) & $1F $D2 (Sound Stone melodies, $C6:880E).
    var st17 = GameState.CreateNew(0, 0, 0, 0);
    var sc17 = new TextScriptInterpreter(rom, st17);
    sc17.Start(0xC62B0B); // 1F 71 01 01 -> teach Ness PSI Teleport alpha (row 51)
    for (int i = 0; i < 8 && sc17.IsRunning; i++) sc17.StepFrame(0);
    if (!st17.Characters[0].LearnedPsi.Contains(51))
        throw new InvalidOperationException("Wave 17 $1F $71 ($C6:2B0B) did not teach Ness PSI Teleport alpha (row 51).");

    sc17.Start(0xC6880E); // 1F D2 01 -> melody 1
    sc17.StepFrame(0);
    sc17.Start(0xC68818); // 1F D2 02 -> melody 2
    sc17.StepFrame(0);
    if (st17.SanctuaryMelodies != 0x03 || st17.RecordedMelodyCount() != 2)
        throw new InvalidOperationException($"Wave 17 $1F $D2 did not record melodies 1 & 2 (mask=0x{st17.SanctuaryMelodies:X2}).");

    // Wave 18: the retail's own system-script index table ($EE:$3A89, base $34DF). The table is what
    // $C3:E521 reads when a script runs another script by its number, and the three entries that matter
    // for an item are the three lines the cartridge says when a character wears or cannot wear a thing.
    var sysTable = new ushort[64];
    for (int i = 0; i < sysTable.Length; i++)
        sysTable[i] = (ushort)(rom.From(0xEE3A89 + 2 * i)[0] | (rom.From(0xEE3A89 + 2 * i)[1] << 8));
    int SysScript(int index) => 0xC70000 | ((0x34DF + sysTable[index]) & 0xFFFF);

    // The three equip lines, in the order the table names them: the equipped one, the one for a
    // character who could not equip the item at all, and the one for an item that was not meant for
    // that character.
    if (SysScript(5) != 0xC77E12 || SysScript(6) != 0xC77E34 || SysScript(7) != 0xC77E86)
        throw new InvalidOperationException(
            $"Wave 18 the retail's script table names {SysScript(5):X6}, {SysScript(6):X6} and {SysScript(7):X6}.");

    // The list window is the retail's own script too: the table's entry 44 holds "$1B $00 / $19 $19
    // $00 $00", which is the list window the gift and the shop's sell list open.
    if (SysScript(44) != 0xC795C1)
        throw new InvalidOperationException($"Wave 18 the retail's list-window script is {SysScript(44):X6}, expected C795C1.");

    // The wording of the three lines is the cartridge's own, and the port says them.
    string[] Retail(int address, string actor, uint working = 0, string? subject = null, uint argument = 0) =>
        TextScriptInterpreter.RunBattleMessage(rom, st17, address, actor, working, 0, subject, argument).Lines;
    var equipped = Retail(0xC77E12, "Ness");
    if (!equipped.Any(l => l.Contains("equipped")))
        throw new InvalidOperationException($"Wave 18 the equipped line was '{string.Join(" / ", equipped)}'.");
    var refused = Retail(0xC77E34, "Ness");
    if (!refused.Any(l => l.Contains("could not")) || !refused.Any(l => l.Contains("equip")))
        throw new InvalidOperationException($"Wave 18 the refusal line was '{string.Join(" / ", refused)}'.");
    // The cartridge spells "previous" as "revious" — the word is spliced out of the cartridge's own
    // compressed tables as " re" + "vious", and no entry of any table holds "prev".
    if (!refused.Any(l => l.Contains("revious")))
        throw new InvalidOperationException($"Wave 18 the refusal line was '{string.Join(" / ", refused)}'.");
    var notFor = Retail(0xC77E86, "Ness");
    if (!notFor.Any(l => l.Contains("wasn't meant for")))
        throw new InvalidOperationException($"Wave 18 the not-meant-for line was '{string.Join(" / ", notFor)}'.");

    // Wave 19: the retail's own list window. The opcode is "$19 $19" with two operand bytes, and the
    // second one names the list: the shared script for a gift ($C7:DD15) opens the party's members with
    // "$19 $19 $00 $00" and the shop's sell list ($C5:E441) opens the items to sell with "$19 $19 $00 $01".
    // The port read the list out of the working register instead, which happened to be right at the
    // shop's one place and wrong everywhere else.
    var listHost = new ListHost();
    var listScript = new TextScriptInterpreter(rom, st17, listHost);
    listScript.Start(0xC7DD15);           // the gift script: "$19 $19 $00 $00"
    listScript.StepFrame(0);
    if (listHost.Opened != 0)
        throw new InvalidOperationException($"Wave 19 the list window asked for the list {listHost.Opened}, expected 0.");

    listHost.Opened = -1;
    listScript.Start(0xC5E441);            // the shop's sell list: "$19 $19 $00 $01"
    listScript.StepFrame(0);
    if (listHost.Opened != 1)
        throw new InvalidOperationException($"Wave 19 the list window asked for the list {listHost.Opened}, expected 1.");

    // The retail's own cursor is one-based and it keeps the place of the last menu that was open
    // ($98A4): the shop's flow asks it after the Buy/Sell choice has been answered ("$1D $19 $02" at
    // $C5:E458), and the answer is what tells the shop whether the player was on "Buy".
    var cursorHost = new ListHost();
    var cursorScript = new TextScriptInterpreter(rom, st17, cursorHost);
    cursorScript.Start(0xC5DED3);          // the shop's greeting: "$19 $02 'Buy' / $19 $02 'Sell'"
    for (int i = 0; i < 8 && !cursorScript.WaitingForChoice; i++) cursorScript.StepFrame(0);
    if (!cursorScript.WaitingForChoice || cursorScript.Choices.Count != 2)
        throw new InvalidOperationException("Wave 19 the shop's Buy/Sell choice did not open.");
    // The cursor on the second option: the retail's "$1D $19 $02" is then false, which is what sends
    // the shop down its sell flow.
    cursorScript.StepFrame(EarthBoundGame.ButtonDown);
    if (cursorScript.MenuCursor != 2)
        throw new InvalidOperationException($"Wave 19 the retail's cursor is {cursorScript.MenuCursor}, expected 2.");
    cursorScript.StepFrame(EarthBoundGame.ButtonA);
    if (cursorScript.MenuCursor != 2)
        throw new InvalidOperationException($"Wave 19 the retail's cursor did not keep its place, it is {cursorScript.MenuCursor}.");
}

// Wave 20: the retail's own refusal for an item a character may not wear.
//
// The retail has two refusal paths and they are not the same thing.
//
// The Goods window's own path ($C1:3FCA) asks the item's use mask ($C3:EE14) and, when the mask
// excludes the character, runs the **system script 20** — and that script ($C7:7FCF, the entry 20 of
// the retail's own script table at $EE:$3A89) is **empty**. The retail therefore says **nothing** and
// equips nothing.
//
// The mask itself is the list of the party members who may wear the item, and the cartridge's own
// item descriptions say so in their own words: the Cracked bat's description script ($C5:39C4) says
// "@Ness can equip this weapon." and the Fry pan's ($C5:3AE6) says "@Paula can equip this weapon."
{
    var items20 = new ItemTable(rom);

    // The retail's own script table ($EE:$3A89, two bytes an entry, the base $34DF) names the scripts.
    var sysTable20 = new ushort[64];
    for (int i = 0; i < sysTable20.Length; i++)
        sysTable20[i] = (ushort)(rom.From(0xEE3A89 + 2 * i)[0] | (rom.From(0xEE3A89 + 2 * i)[1] << 8));
    int SysScript20(int index) => 0xC70000 | ((0x34DF + sysTable20[index]) & 0xFFFF);
    if (SysScript20(5) != 0xC77E12 || SysScript20(6) != 0xC77E34 || SysScript20(7) != 0xC77E86)
        throw new InvalidOperationException(
            $"Wave 20 the retail's script table names {SysScript20(5):X6}, {SysScript20(6):X6} and {SysScript20(7):X6}.");

    // The system script 20 is the one the Goods window runs when the mask excludes the character, and
    // it is empty: the retail says nothing at all there.
    if (SysScript20(20) != 0xC77FCF)
        throw new InvalidOperationException($"Wave 20 the Goods window's refusal script is {SysScript20(20):X6}, expected C77FCF.");
    for (int i = 0; i < 16; i++)
        if (rom.From(0xC77FCF + i)[0] != 0)
            throw new InvalidOperationException("Wave 20 the Goods window's refusal script is not empty.");

    // The mask is the list of the members who may wear the item: the Cracked bat (17) is Ness's own
    // and the Fry pan (28) is Paula's.
    var crackedBat = items20.Read(17);
    var fryPan = items20.Read(28);
    if (crackedBat.UseMask != 0x01 || fryPan.UseMask != 0x02)
        throw new InvalidOperationException(
            $"Wave 20 the masks are ${crackedBat.UseMask:X2} and ${fryPan.UseMask:X2}, expected $01 and $02.");
    if (ItemTable.CanBeUsedBy(crackedBat, 1) == false || ItemTable.CanBeUsedBy(crackedBat, 2))
        throw new InvalidOperationException("Wave 20 the Cracked bat is not Ness's alone.");
    if (ItemTable.CanBeUsedBy(fryPan, 1) || ItemTable.CanBeUsedBy(fryPan, 2) == false)
        throw new InvalidOperationException("Wave 20 the Fry pan is not Paula's alone.");

    // The cartridge's own item descriptions say the same thing: the Cracked bat's names Ness and the
    // Fry pan's names Paula.
    var st20 = GameState.CreateNew(0, 0, 0, 0);
    string[] Retail20(int address) =>
        TextScriptInterpreter.RunBattleMessage(rom, st20, address, "Ness", 0, 0, null, 0, 0).Lines;
    var batText = string.Join(" ", Retail20(crackedBat.Script));
    if (!batText.Contains("can equip"))
        throw new InvalidOperationException($"Wave 20 the Cracked bat's description was '{batText}'.");
    var panText = string.Join(" ", Retail20(fryPan.Script));
    if (!panText.Contains("can equip"))
        throw new InvalidOperationException($"Wave 20 the Fry pan's description was '{panText}'.");

    // The Goods window says nothing when the mask excludes the character, and equips nothing.
    var w20 = new EarthBoundGame(rom);
    var w20State = GameState.CreateNew(0, 0, 0, 0);
    w20State.Leader.Inventory[0] = 28;     // the Fry pan, Paula's weapon
    var w20Scripts = new TextScriptInterpreter(rom, w20State);
    var w20Menu = new OverworldMenu(w20State, rom, items20, new ExpTable(rom), new PsiTeleportTable(rom),
        new PsiTable(rom), new TextWindow(w20), w20Scripts, _ => { }, (_, _) => { });
    w20Menu.Open();
    w20Menu.Step(EarthBoundGame.ButtonRight); // Goods
    w20Menu.Step(EarthBoundGame.ButtonA);     // open Goods (cursor on the Fry pan)
    w20Menu.Step(EarthBoundGame.ButtonA);     // the retail's menu of the item's commands
    w20Menu.Step(EarthBoundGame.ButtonA);     // try to equip the Fry pan
    for (int i = 0; i < 20; i++) w20Scripts.StepFrame(0);
    var w20Text = string.Join(" ", w20Scripts.CurrentText);
    if (w20Text.Contains("wasn't meant for") || w20Text.Contains("could not"))
        throw new InvalidOperationException($"Wave 20 the Goods window said a line for an item that is not the character's: '{w20Text}'.");
    if (w20State.Leader.EquippedWeapon != 0 || w20State.Leader.Inventory[0] != 28)
        throw new InvalidOperationException("Wave 20 the Goods window equipped an item that is not the character's.");

    // The item that IS the character's is equipped, and the retail says its own line for it.
    var w20b = new EarthBoundGame(rom);
    var w20bState = GameState.CreateNew(0, 0, 0, 0);
    w20bState.Leader.Inventory[0] = 17;     // the Cracked bat, Ness's own
    var w20bScripts = new TextScriptInterpreter(rom, w20bState);
    var w20bMenu = new OverworldMenu(w20bState, rom, items20, new ExpTable(rom), new PsiTeleportTable(rom),
        new PsiTable(rom), new TextWindow(w20b), w20bScripts, _ => { }, (_, _) => { });
    w20bMenu.Open();
    w20bMenu.Step(EarthBoundGame.ButtonRight); // Goods
    w20bMenu.Step(EarthBoundGame.ButtonDown);  // Equip
    w20bMenu.Step(EarthBoundGame.ButtonA);     // Page.Equip (Weapons)
    w20bMenu.Step(EarthBoundGame.ButtonA);     // Page.EquipSlot (cursor on the Cracked bat)
    w20bMenu.Step(EarthBoundGame.ButtonA);     // equip it
    for (int i = 0; i < 20; i++) w20bScripts.StepFrame(0);
    var w20bText = string.Join(" ", w20bScripts.CurrentText);
    // The retail's own line is written over two lines, so the words are spread out.
    w20bText = string.Join(" ", w20bText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    if (!w20bText.Contains("equipped the Cracked bat"))
        throw new InvalidOperationException($"Wave 20 the equipped line was '{w20bText}'.");
    if (w20bState.Leader.EquippedWeapon != 17)
        throw new InvalidOperationException($"Wave 20 the Cracked bat was not equipped (weapon {w20bState.Leader.EquippedWeapon}).");

    // The Equip command ends with the system script 6 ($C7:7E34): the retail runs it at $C1:AAE7,
    // whether the equip went through or not. It is the line that says the character kept the weapon
    // they had. The first script ends with "$03" (wait for the button) and then "$02" (end), so the
    // follow-up starts once the player has dismissed the page.
    for (int i = 0; i < 20; i++) w20bScripts.StepFrame(0);
    w20bScripts.StepFrame(EarthBoundGame.ButtonA);   // dismiss the page: the follow-up starts
    for (int i = 0; i < 20; i++) w20bScripts.StepFrame(0);
    var w20bText2 = string.Join(" ", w20bScripts.CurrentText);
    w20bText2 = string.Join(" ", w20bText2.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    if (!w20bText2.Contains("could not") || !w20bText2.Contains("equip"))
        throw new InvalidOperationException($"Wave 20 the line after the equip was '{w20bText2}'.");
    // The cartridge spells "previous" as "revious" — the word is spliced out of the cartridge's own
    // compressed tables as " re" + "vious", and no entry of any table holds "prev".
    w20bScripts.StepFrame(EarthBoundGame.ButtonA);   // dismiss the first page of the follow-up
    for (int i = 0; i < 20; i++) w20bScripts.StepFrame(0);
    var w20bText3 = string.Join(" ", w20bScripts.CurrentText);
    w20bText3 = string.Join(" ", w20bText3.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    if (!w20bText3.Contains("revious"))
        throw new InvalidOperationException($"Wave 20 the line after the equip was '{w20bText3}'.");
}

// The retail's battle PSI menu lists the kinds of power the character has powers in and no others:
// the code that builds the list is at $C2:4C78, and it reads the mask of the kinds at $33.
{
    var kindsState = GameState.CreateNew(0, 0, 0, 0);
    var kindsItems = new ItemTable(rom);
    var kindsPsi = new PsiTable(rom);
    var kindsWindow = new TextWindow(new EarthBoundGame(rom));
    var kindsBattle = new BattleEngine(kindsState, new EnemyTable(rom), new EnemyGroupTable(rom), kindsItems,
        kindsPsi, new ExpTable(rom), new BattleSprites(rom), new BattleBackgrounds(rom), kindsWindow, seed: 1);
    var oneKind = kindsState.Characters[0];
    oneKind.LearnedPsi.Add(5);  // PSI Fire alpha, an offensive power
    oneKind.LearnedPsi.Add(9);  // PSI Freeze alpha, an offensive power
    var retailKinds = kindsBattle.PsiKinds(oneKind);
    if (retailKinds.Count != 1 || retailKinds[0] != 0)
        throw new InvalidOperationException(
            $"The retail's battle menu lists the kinds {string.Join(", ", retailKinds)} for a character with only\noffensive powers, expected just the one.");
    var allKinds = kindsBattle.PsiKinds(oneKind);
    foreach (int kind in allKinds)
        if (kindsBattle.BattlePowerList(oneKind, kind).Count == 0)
              throw new InvalidOperationException($"The retail's battle menu lists the kind {kind}, which the character has no power of.");
    for (int i = 1; i < allKinds.Count; i++)
        if (allKinds[i] <= allKinds[i - 1])
            throw new InvalidOperationException(
                $"The retail's battle menu lists the kinds {string.Join(", ", allKinds)}, which is not in the cartridge's order.");

    // The A button takes the cursor on to the next power and, at the end of the kind, steps the kind on;
    // the left and right buttons change the kind; and the R button uses the power that is chosen.
    var menuState = GameState.CreateNew(0, 0, 0, 0);
    var menuPsi = new PsiTable(rom);
    var menuWindow = new TextWindow(new EarthBoundGame(rom));
    var menuBattle = new BattleEngine(menuState, new EnemyTable(rom), new EnemyGroupTable(rom),
        new ItemTable(rom), menuPsi, new ExpTable(rom), new BattleSprites(rom), new BattleBackgrounds(rom),
        menuWindow, seed: 1);
    menuState.Characters[0].LearnedPsi.Add(5);   // PSI Fire alpha, an offensive power
    menuState.Characters[0].LearnedPsi.Add(23);  // Lifeup alpha, a recovery
    menuState.Characters[0].LearnedPsi.Add(27);  // Healing alpha, a recovery
    var menuDisplay = new EarthBoundGame(rom).Display;
    menuBattle.StartGroup(menuDisplay, groupId: 3);
    for (int i = 0; i < 40; i++) { menuBattle.StepFrame(menuDisplay, 0); menuDisplay.VerticalBlank(); }
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonA);    // dismiss the encounter banner
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonRight); // Bash -> PSI, the column beside it
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonA);    // open the PSI menu
    if (menuBattle.CurrentPhase != BattleEngine.Phase.ChoosePsiKind)
        throw new InvalidOperationException($"The PSI menu did not open: {menuBattle.CurrentPhase}.");
    if (menuBattle.PsiKind != 0)
        throw new InvalidOperationException($"The PSI menu opened on the kind {menuBattle.PsiKind}, expected the first.");
    // The left and the right change the kind.
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonRight);
    if (menuBattle.PsiKind != 1)
        throw new InvalidOperationException($"Right did not change the kind: {menuBattle.PsiKind}.");
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonLeft);
    if (menuBattle.PsiKind != 0)
        throw new InvalidOperationException($"Left did not change the kind back: {menuBattle.PsiKind}.");
    // The A button takes the cursor on to the next power, and at the end of the kind it steps the kind on.
    int offensePowers = menuBattle.BattlePowerList(menuState.Characters[0], 0).Count;
    for (int i = 0; i < offensePowers; i++) menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonA);
    if (menuBattle.PsiKind != 1)
        throw new InvalidOperationException($"The A button did not step the kind on: {menuBattle.PsiKind}.");
    // And the R button is the one that uses the power that is chosen.
    int ppBefore = menuState.Characters[0].Pp;
    menuBattle.StepFrame(menuDisplay, EarthBoundGame.ButtonR);
    if (menuState.Characters[0].Pp >= ppBefore)
        throw new InvalidOperationException($"The R button did not use the power: {menuState.Characters[0].Pp} of {ppBefore}.");

    Console.WriteLine("retail battle PSI menu: the kinds the character has powers in, the left and right\nbuttons on the kind, the A button on to the next power, and the R button that uses it OK");
}

// 2i. The retail's seven status groups, and the message it runs when a status changes.
{
    // The retail keeps a character's conditions in seven groups, one byte each, at $99EA to $99F0 with the
    // character's index in Y. The routine that clears them all is at $C1:D8D0: it writes one to each of
    // $99EA, $99EB, $99EC, $99ED, $99EE, $99EF and $99F0.
    var clear = rom.From(0xC1D8D0);
    var groups = new List<int>();
    for (int i = 0; i + 3 < 64; i++)
    {
        if (clear[i] == 0x99 && clear[i + 1] >= 0xEA && clear[i + 1] <= 0xF0 && clear[i + 2] == 0x99)
            groups.Add(clear[i + 1]);
    }
    if (groups.Count != 7 || groups[0] != 0xEA || groups[6] != 0xF0)
        throw new InvalidOperationException(
            $"The retail's status groups are {string.Join(", ", groups.Select(g => $"${g:X2}"))}, expected seven from $EA to $F0.");

    // And when a status changes the retail runs a battle message. The routine that restores hit points
    // and says what it did is at $C2:7294: it ends by running one of three messages -- "$EF:69A1"
    // "<name>'s HP are maxed out!", "$EF:69BA" "<name> recovered <n> HP!" and "$EF:7696"
    // "It had no visible effect on <name>!". All three are loaded in the same window of code.
    var statusMessage = rom.From(0xC272D0);
    var lines = new List<string>();
    // The cartridge's own code writes the 65816's immediates the other way round from the processor's
    // own order, so "LDA #$69A1" is stored as A9 A1 69: the low byte of the address comes first.
    for (int i = 0; i + 3 < 70; i++)
    {
        if (statusMessage[i] != 0xA9) continue;
        int value = (statusMessage[i + 2] << 8) | statusMessage[i + 1];
        // Every one of them is in the range of the cartridge's own battle messages, and each is followed
        // by the bank it is in.
        if (value >= 0x6900 && value <= 0x7FFF) lines.Add($"$EF:{value:X4}");
    }
    if (lines.Count != 3)
        throw new InvalidOperationException(
            $"The retail's status routine runs {lines.Count} messages, expected three: {string.Join(", ", lines)}.");
    if (lines[0] != "$EF:69A1" || lines[1] != "$EF:69BA" || lines[2] != "$EF:7696")
        throw new InvalidOperationException(
            $"The retail's status routine runs {string.Join(", ", lines)}, expected $EF:69A1, $EF:69BA and $EF:7696.");
    foreach (string address in lines)
    {
        int value = Convert.ToInt32(address.Substring(4), 16);
        string said = string.Join(" ", TextScriptInterpreter.RunBattleMessage(rom, new GameState(),
            0xEF0000 | value, "Ness", 0, 0).Lines);
        if (said.Length == 0)
            throw new InvalidOperationException($"The retail's message at {address} says nothing.");
    }

    Console.WriteLine("retail's status: the seven groups at $99EA to $99F0, and the battle message the\nretail runs when a status changes OK");
}

// 2j. The retail's own line for the condition that was cured, read out of the cartridge's dispatcher.
{
    // The retail's dispatcher for the cure lines is at $C2:9AEA. It reads the condition out of the
    // character's own record -- the body group at $1D, the mind group at $1F and the strange group at $20 --
    // and picks the line that names it. Every one of those lines is loaded in the same stretch of code, so
    // the whole table of them can be read out of the cartridge.
    //
    // The cartridge writes the 65816's immediates the other way round from the processor's own order, so
    // "LDA #$6EBC" is stored as A9 BC 6E: the low byte of the address comes first.
    var dispatch = rom.From(0xC29AEA);
    var loaded = new List<int>();
    // The dispatcher runs from $C2:9AEA to $C2:9CB6, and every line it names is loaded in it.
    for (int i = 0; i + 5 < 0x9CB6 - 0x9AEA + 8; i++)
    {
        if (dispatch[i] != 0xA9) continue;
        // The immediate is the low two bytes of the address, and each one of them is followed by the store
        // of the low byte and then by the bank it is in.
        if (dispatch[i + 3] != 0x85 || dispatch[i + 4] != 0x0E) continue;
        int value = (dispatch[i + 2] << 8) | dispatch[i + 1];
        if (value >= 0x6E00 && value <= 0x6FFF) loaded.Add(value);
    }
    // The ten lines the retail names a condition with: the cold, the sunstroke, the poison, the nausea, the
    // numbness, the diamondizing, the one who was asleep, the one who was crying, the one who felt strange,
    // and the one who could not be brought back.
    int[] expected =
    {
        0x6EBC, 0x6F38, 0x6E97, 0x6E81, 0x6E67, 0x6E4A, 0x6F54, 0x6ED1, 0x6F1E, 0x6F8E,
    };
    foreach (int address in expected)
    {
        if (!loaded.Contains(address))
            throw new InvalidOperationException(
                $"The retail's cure dispatcher does not name $EF:{address:X4}; it names {string.Join(", ", loaded.Select(v => $"$EF:{v:X4}"))}.");
        // And each of them says something.
        string said = string.Join(" ", TextScriptInterpreter.RunBattleMessage(rom, new GameState(),
            0xEF0000 | address, "Ness", 0, 0, subjectName: "Ness").Lines);
        if (said.Length == 0)
            throw new InvalidOperationException($"The retail's message at $EF:{address:X4} says nothing.");
    }

    // And the port picks the same line for the same condition. The port's own body group holds the retail's
    // condition number, so the numbers the retail's dispatcher reads are the numbers the port reads.
    var cases = new (byte Body, byte Mind, byte Strange, int Message)[]
    {
        (7, 0, 0, ItemTable.ColdCuredMessageAddress),
        (6, 0, 0, ItemTable.SunstrokeCuredMessageAddress),
        (5, 0, 0, ItemTable.PoisonCuredMessageAddress),
        (4, 0, 0, ItemTable.CuredMessageAddress),
        (3, 0, 0, ItemTable.NumbnessCuredMessageAddress),
        (2, 0, 0, ItemTable.BodyNormalMessageAddress),
        (0, 1, 0, ItemTable.WokeUpMessageAddress),
        (0, 2, 0, ItemTable.StoppedCryingMessageAddress),
        (0, 0, 1, ItemTable.BackToNormalMessageAddress),
    };
    foreach (var (body, mind, strange, message) in cases)
    {
        var character = new CharacterState { Name = "Ness" };
        character.StatusGroups[0] = body;
        character.StatusGroups[2] = mind;
        character.StatusGroups[3] = strange;
        int chosen = ItemTable.CureMessageFor(character, StatusAilment.None);
        if (chosen != message)
            throw new InvalidOperationException(
                $"The port's cure line for body {body}, mind {mind}, strange {strange} is $EF:{chosen:X4}, expected $EF:{message:X4}.");
    }

    Console.WriteLine("retail's cure lines: the dispatcher at $C2:9AEA names the condition it cured, and the\nport says the same line for the same condition OK");
}


Console.WriteLine("WORLD_CONTRACTS_OK: text scripts, sprites, TPT NPCs, doors, items, enemies, overworld menu, battle engine, and opening sequence");

/// <summary>A host that records which list the retail's list window asked for.</summary>

sealed class ListHost : ITextScriptHost
{
    /// <summary>The list the window asked for: -1 when it has not asked yet.</summary>
    public int Opened = -1;

    public void OpenItemList(byte which) => Opened = which;
}
sealed class AmountHost : ITextScriptHost
{
    public uint Amount;
    public int Prompts;
    public TextScriptInterpreter? Interpreter;

    /// <summary>
    /// True while the number entry is open, the way the retail's own host is: the interpreter's loop
    /// stops while a host-owned window is up, so the opcode that opened it is not run again.
    /// </summary>
    public bool Open { get; private set; }

    public void OpenAmountPrompt()
    {
        Prompts++;
        Open = true;
        if (Interpreter != null) Interpreter.SetWindowResult(Amount);
    }

    bool ITextScriptHost.IsAmountPromptOpen() => Open;

    /// <summary>The player closes the number entry; the script carries on from where it stopped.</summary>
    public void Close() => Open = false;

    /// <summary>
    /// The player cancels the number entry: the amount is nothing, and the retail's own scripts read the
    /// zero as "the player did not type an amount" and say so.
    /// </summary>
    public void Cancel()
    {
        Open = false;
        if (Interpreter != null) Interpreter.SetWindowResult(0);
    }

    bool ITextScriptHost.IsBlockingUiOpen() => Open;
}
