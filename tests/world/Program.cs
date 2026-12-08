// SPDX-License-Identifier: AGPL-3.0-only
// Usage: dotnet run --project tests/world/WorldContracts.csproj -- INSTALL_ROOT [CAPTURE_DIR]
// Verifies the text/event control-code interpreter, compressed text tables, overworld map decoder/renderer,
// overworld sprite groups, TPT NPC table, door warps, item/enemy tables, command menu, battle engine (with
// rolling HP), opening sequence, and live overworld play.
using System;
using System.IO;
using Wol.Games.EarthBound;
using Wol.Games.EarthBound.Audio;
using Wol.Games.EarthBound.Battle;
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
    if (interp.DecodeCompressed(0, 0x01) != " in the ")
        throw new InvalidOperationException($"Compressed table 0 [01] was '{interp.DecodeCompressed(0, 0x01)}', expected ' in the '.");
    if (interp.DecodeCompressed(1, 0x00) != " is")
        throw new InvalidOperationException($"Compressed table 1 [00] was '{interp.DecodeCompressed(1, 0x00)}', expected ' is'.");
    if (interp.DecodeCompressed(2, 0x00) != "also")
        throw new InvalidOperationException($"Compressed table 2 [00] was '{interp.DecodeCompressed(2, 0x00)}', expected 'also'.");

    interp.Start(0xC843F6);
    for (int f = 0; f < 120 && interp.IsRunning; f++)
        interp.StepFrame(f % 15 == 14 ? EarthBoundGame.ButtonA : (ushort)0);
    if (interp.CurrentText.Length == 0)
        throw new InvalidOperationException("Retail text script $C8:43F6 produced no text.");
    Console.WriteLine($"text interpreter: compressed tables $15-$17 OK; $C8:43F6 -> {interp.CurrentText.Replace("\n", " / ")[..Math.Min(60, interp.CurrentText.Length)]}...");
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

    var enemies = new EnemyTable(rom);
    var dog = enemies.Read(121);
    var crow = enemies.Read(159);
    if (dog.Name != "Runaway Dog" || dog.Hp != 21 || dog.Experience != 4 || dog.Money != 3 || dog.BattleMusic != 0x65 || dog.DropItemId != 103)
        throw new InvalidOperationException($"Runaway Dog mismatch: {dog}");
    if (crow.Name != "Spiteful Crow" || crow.Hp != 24 || crow.Experience != 3 || crow.Money != 5 || crow.DropItemId != 88 || crow.DropRate != 7)
        throw new InvalidOperationException($"Spiteful Crow mismatch: {crow}");

    // NamingScreen Don't Care presets ($D5:F4CF), PsiTable ($D5:8A50/$D5:8D93), TeleportTable ($D5:F2FB), BattleSprites ($CE:62EE).
    if (NamingScreen.ReadPreset(rom, 0, 0) != "Ness" || NamingScreen.ReadPreset(rom, 0, 1) != "Alec" ||
        NamingScreen.ReadPreset(rom, 1, 0) != "Paula" || NamingScreen.ReadPreset(rom, 4, 0) != "King" ||
        NamingScreen.ReadPreset(rom, 5, 0) != "Steak")
        throw new InvalidOperationException("Don't Care preset names mismatch.");

    var psi = new PsiTable(rom);
    if (!psi.Read(1).Name.Contains("Fire", StringComparison.Ordinal))
        throw new InvalidOperationException($"PSI[1] mismatch: {psi.Read(1)}");

    var teleports = new TeleportTable(rom);
    var (tx, ty) = teleports.ReadDestination(2);
    if (tx == 0 || ty == 0) throw new InvalidOperationException($"Teleport[2] returned ({tx},{ty}).");

    var shops = new ShopTable(rom);
    var drugstore = shops.ReadItems(1);
    if (drugstore.Length == 0 || drugstore[0] != 17)
        throw new InvalidOperationException($"Shop[1] Onett Drugstore mismatch: len={drugstore.Length}");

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
    var session = new OverworldSession(game, state, saves);
    var run = session.Run(playOpening: true).GetEnumerator();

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
    var runNaming = new NamingScreen(game, state, session.Window).Run().GetEnumerator();
    for (int f = 0; f < 40; f++) { game.NewlyPressed = 0; runNaming.MoveNext(); game.Display.VerticalBlank(); }
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming.rgba"), game.Display.Video.Render().Pixels);
    // Press Start to jump to the retail Confirmation screen ("Are you sure?" Yep / Nope with all 4 party sprites).
    game.NewlyPressed = EarthBoundGame.ButtonStart; runNaming.MoveNext(); game.Display.VerticalBlank();
    for (int f = 0; f < 4; f++) { game.NewlyPressed = 0; runNaming.MoveNext(); game.Display.VerticalBlank(); }
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "naming-confirm.rgba"), game.Display.Video.Render().Pixels);

    // Step into OpeningScene Stage 1 ("The year is 199X"), Stage 2 ("Onett, a small town in Eagleland"),
    // then Ness's bedroom asleep in bed (Zzz), then awake in pajamas!
    Step(60);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-199x.rgba"), game.Display.Video.Render().Pixels);
    Step(160);
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "opening-onett.rgba"), game.Display.Video.Render().Pixels);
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

    // Open and close the overworld command menu, equip Cracked bat via Goods, and verify Offense increases.
    int offBefore = state.Leader.EffectiveOffense(session.Items);
    session.Menu.Open();
    if (!session.Menu.IsOpen) throw new InvalidOperationException("Overworld command menu did not open.");
    Step(1, pressed: EarthBoundGame.ButtonDown); // Goods
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Goods (cursor on Cracked bat)
    Step(1, pressed: EarthBoundGame.ButtonA);    // equip Cracked bat!
    Step(1, pressed: EarthBoundGame.ButtonA);    // dismiss feedback
    if (state.Leader.EquippedWeapon != 17 || state.Leader.EffectiveOffense(session.Items) <= offBefore)
        throw new InvalidOperationException("Equipping Cracked bat via Goods menu did not raise EffectiveOffense.");
    Step(1, pressed: EarthBoundGame.ButtonB);    // back to Commands
    Step(1, pressed: EarthBoundGame.ButtonDown); // PSI
    Step(1, pressed: EarthBoundGame.ButtonA);    // open PSI
    Step(1, pressed: EarthBoundGame.ButtonDown); // Healing
    Step(1, pressed: EarthBoundGame.ButtonDown); // Teleport alpha
    Step(1, pressed: EarthBoundGame.ButtonA);    // open Teleport destinations (cursor on Onett)
    Step(1, pressed: EarthBoundGame.ButtonA);    // teleport to Onett!
    if (state.LeaderX != 2024 || state.LeaderY != 1488)
        throw new InvalidOperationException($"PSI Teleport to Onett landed at ({state.LeaderX},{state.LeaderY}), expected (2024,1488).");
    state.Leader.Hp = 5;
    state.Leader.Status = StatusAilment.Poison;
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

    // Test ShopMenu (Onett Drugstore, Shop 1): buy Cracked bat ($18) with $100 cash, then close.
    state.Money = 100;
    session.OpenShop(1);
    Step(1, pressed: EarthBoundGame.ButtonA); // Buy
    Step(1, pressed: EarthBoundGame.ButtonA); // Buy Cracked bat ($18)
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss feedback
    Step(1, pressed: EarthBoundGame.ButtonB); // back to root
    Step(1, pressed: EarthBoundGame.ButtonB); // close shop
    if (state.Money != 82 || session.ShopMenu.IsOpen)
        throw new InvalidOperationException($"Shop buy failed: cash={state.Money}, open={session.ShopMenu.IsOpen}");

    // Test AtmMenu: withdraw $10 from $200 bank balance, then close.
    state.BankMoney = 200;
    session.OpenAtm();
    Step(1, pressed: EarthBoundGame.ButtonA); // Withdraw
    Step(1, pressed: EarthBoundGame.ButtonA); // $10
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss feedback
    Step(1, pressed: EarthBoundGame.ButtonB); // back to root
    Step(1, pressed: EarthBoundGame.ButtonB); // close ATM
    if (state.BankMoney != 190 || state.Money != 92 || session.AtmMenu.IsOpen)
        throw new InvalidOperationException($"ATM withdraw failed: bank={state.BankMoney}, cash={state.Money}");

    // Test PhoneMenu (calling Dad saves to slot 0 and reports EXP to next level).
    session.OpenPhone();
    Step(1, pressed: EarthBoundGame.ButtonA); // call Dad
    Step(1, pressed: EarthBoundGame.ButtonA); // close
    if (session.PhoneMenu.IsOpen) throw new InvalidOperationException("PhoneMenu did not close after Dad's call.");

    // Test Escargo Express StorageMenu (store Hamburger -> verify StoredItems -> retrieve back -> close).
    session.OpenStorage();
    Step(1, pressed: EarthBoundGame.ButtonA); // Store
    Step(1, pressed: EarthBoundGame.ButtonA); // Store first held item
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss feedback
    if (state.StoredItems.Count != 1) throw new InvalidOperationException($"Expected 1 stored item, got {state.StoredItems.Count}.");
    Step(1, pressed: EarthBoundGame.ButtonB); // back to root
    Step(1, pressed: EarthBoundGame.ButtonDown); // Retrieve
    Step(1, pressed: EarthBoundGame.ButtonA); // open Retrieve
    Step(1, pressed: EarthBoundGame.ButtonA); // retrieve item
    Step(1, pressed: EarthBoundGame.ButtonA); // dismiss feedback
    Step(1, pressed: EarthBoundGame.ButtonB); // back to root
    Step(1, pressed: EarthBoundGame.ButtonB); // close storage
    if (state.StoredItems.Count != 0 || session.StorageMenu.IsOpen)
        throw new InvalidOperationException("Escargo Express retrieve/close failed.");

    // Run a multi-party battle (Ness + Paula vs EnemyGroup 3: Coil Snake) with retail battle background 261!
    int expBefore = state.Leader.Experience;
    int moneyBefore = state.Money;
    session.StartBattleGroup(3);
    if (session.LastMusicTrack != 0x60)
        throw new InvalidOperationException($"Coil Snake battle music was ${session.LastMusicTrack:X2}, expected $60.");
    if (session.Battle.Sprites.LoadedWidthPixels <= 0 || session.Battle.Backgrounds.LoadedLayer != 261)
        throw new InvalidOperationException($"Battle sprite or retail BG 261 failed to load (layer={session.Battle.Backgrounds.LoadedLayer}).");
    Step(2);
    var battlePixels = session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels;
    if (capture != null) File.WriteAllBytes(Path.Combine(capture, "battle.rgba"), battlePixels);
    for (int turn = 0; turn < 80 && session.Battle.IsActive; turn++)
        Step(12, pressed: EarthBoundGame.ButtonA);
    if (session.Battle.Result != BattleEngine.Outcome.Victory)
        throw new InvalidOperationException($"Expected Victory against EnemyGroup 3 (Coil Snake), got {session.Battle.Result}.");
    if (state.Leader.Experience <= expBefore || state.Money <= moneyBefore)
        throw new InvalidOperationException($"Battle rewards mismatch: EXP={state.Leader.Experience}, Money={state.Money}.");

    Console.WriteLine($"opening + overworld + equip + shop + party trail + battle: Group 3 (Coil Snake, BG 261) defeated (+{state.Leader.Experience - expBefore} EXP, +${state.Money - moneyBefore}) OK");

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
        if (!session.Menu.IsOpen) throw new InvalidOperationException("Menu button (ButtonX) did not open the overworld menu.");
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-menu.rgba"), game.Display.Video.Render().Pixels);
        session.Window.ApplyFlavorPalette(1); // Mint flavour preview
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-menu-mint.rgba"), game.Display.Video.Render().Pixels);
        session.Window.ApplyFlavorPalette(0); // Restore Plain flavour
        // Navigate to Status (Up once wraps 0 -> 5 Status) and capture Status screen!
        Step(1, pressed: EarthBoundGame.ButtonUp);
        Step(2, pressed: EarthBoundGame.ButtonA);
        File.WriteAllBytes(Path.Combine(capture, "overworld-status.rgba"), game.Display.Video.Render().Pixels);
        session.Menu.Close();
        // Open Onett Drugstore Shop (Shop 1) and capture Buy menu!
        session.ShopMenu.Open(1);
        Step(1, pressed: EarthBoundGame.ButtonA); // Enter Buy list
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-shop.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB);
        Step(1, pressed: EarthBoundGame.ButtonB);
        // Capture ATM menu, Phone directory, and Town Map overlay!
        session.AtmMenu.Open();
        Step(2);
        File.WriteAllBytes(Path.Combine(capture, "overworld-atm.rgba"), game.Display.Video.Render().Pixels);
        Step(1, pressed: EarthBoundGame.ButtonB);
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
        Step(2, pressed: EarthBoundGame.ButtonA); // Dismiss encounter banner -> 2-column retail battle command menu!
        File.WriteAllBytes(Path.Combine(capture, "battle-command-menu.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

        session.StartBattleGroup(450); // Titanic Ant + 2 Black Antoids (Giant Step boss, retail BG 170)
        Step(12);
        File.WriteAllBytes(Path.Combine(capture, "battle-titanic-ant.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);
        Step(1, pressed: EarthBoundGame.ButtonA); // Dismiss banner -> Battle Command Menu
        Step(1, pressed: EarthBoundGame.ButtonA); // Select Bash -> ChooseTarget
        Step(1, pressed: EarthBoundGame.ButtonRight); // Cycle target to Black Antoid (2/3)
        File.WriteAllBytes(Path.Combine(capture, "battle-target.rgba"), session.Battle.Backgrounds.RenderComposite(game.Display.Video).Pixels);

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
            // with 2x3 Battle Command Menu + 4 bottom HP/PP cards!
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

Console.WriteLine("WORLD_CONTRACTS_OK: text scripts, sprites, TPT NPCs, doors, items, enemies, overworld menu, battle engine, and opening sequence");
