using Pal4.Core.Archive;
using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4SoundChecks
{
    public static void Run(Action<bool, string> check)
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");

        // Native ScriptSound2d::Play appends ".wav" and validates the name.
        check(Pal4SoundLibrary.IsValidName("WJ001"), "Sound names accept upper-case digits");
        check(Pal4SoundLibrary.IsValidName("wa10"), "Sound names accept lower-case names");
        check(!Pal4SoundLibrary.IsValidName("../WJ001"), "Sound names reject path separators");
        check(!Pal4SoundLibrary.IsValidName("WJ 001"), "Sound names reject whitespace");
        check(!Pal4SoundLibrary.IsValidName(""), "Sound names reject empty strings");

        string? upper = Pal4SoundLibrary.ResolveWavPath(root, "WJ001");
        check(upper != null && File.Exists(upper), "WJ001 resolves to PALSound/WJ001.wav");
        check(Pal4SoundLibrary.ResolveWavPath(root, "wj001") == upper,
            "Sound lookup ignores file-name case for Android/macOS");
        byte[]? bytes = Pal4SoundLibrary.ReadWav(root, "WJ001");
        check(bytes is { Length: > 44 } &&
              bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F',
            "WJ001 reads as a RIFF WAV sample");
        check(Pal4SoundLibrary.ResolveWavPath(root, "PAL4_MISSING_SOUND_TEST") == null,
            "A missing sound resolves to null instead of a guessed path");
        check(Pal4SoundLibrary.ReadWav(root, "WA06") is { Length: > 44 },
            "The original PAL4 item reward sound WA06 is available");
        var catalog = Pal4GameText.Load(root);
        check(catalog.MainQuestHint(0).Length == 0 && catalog.MainQuestHint(10200).Length == 0 &&
              catalog.MainQuestHint(10201).Contains("小木屋") && catalog.MainQuestHint(10299) == catalog.MainQuestHint(10201) &&
              catalog.MainQuestHint(10300).Contains("石沉溪洞") && catalog.MainQuestHint(21700).Contains("阳春客栈") &&
              catalog.MainQuestHint(161200).Length > 0 && catalog.MainQuestHint(170000).Length == 0,
            "PAL4 Mission thresholds, intermediate values and ending marker");
        var names = catalog.Names;
        check(names.TryGetValue(3000, out string? propertyName) && propertyName.Length > 0 &&
              names.TryGetValue(3501, out string? equipmentName) && equipmentName.Length > 0,
            "Original PAL4 database resolves property and equipment names");
        check(catalog.RewardTemplate.Contains("%s") && catalog.RewardTemplate.Contains("%d"),
            "Original PAL4 reward template retains its item and count placeholders");

        // gi2DSoundPlay ID rules: mode<0 allocates 0,1,... for StopID;
        // mode>=0 returns -1 and plays into the current slot.
        using (var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk")))
        {
            var session = new Pal4GameSession(library) { DataRoot = root };
            var rewards = new List<(int Id, int Count)>();
            session.ItemRewarded += (id, count) => rewards.Add((id, count));
            void AddProperty(int item, int count, bool show)
            {
                session.Vm.PushU32(show ? 1u : 0u);
                session.Vm.PushU32((uint)count);
                session.Vm.PushU32((uint)item);
                session.Vm.Context.Functions.Single(entry => entry.Name == "giAddProperty").Invoke(session.Vm);
            }
            AddProperty(3000, 2, true);
            check(session.GetItemCount(3000) == 2 && rewards.SequenceEqual(new[] { (3000, 2) }) &&
                  session.TryTakeSoundCommand(out var rewardSound) &&
                  rewardSound.Kind == Pal4SoundCommandKind.PlayOneShot && rewardSound.Name == "WA06",
                "A shown scripted item reward queues WA06 and the item notice once");
            AddProperty(3000, 1, false);
            AddProperty(0, 1, true);
            check(session.GetItemCount(3000) == 3 && rewards.Count == 1 && !session.TryTakeSoundCommand(out _),
                "Silent or invalid scripted rewards do not emit an item notice or sound");
            int detached = session.QueueSound("WJ001", -1);
            check(detached == 0 &&
                  session.TryTakeSoundCommand(out Pal4SoundCommand firstPlay) &&
                  firstPlay.Kind == Pal4SoundCommandKind.Play &&
                  firstPlay.Name == "WJ001" && firstPlay.Mode == -1 && firstPlay.Id == 0,
                "gi2DSoundPlay mode<0 returns script ID 0");
            check(session.QueueSound("WA01", -1) == 1,
                "gi2DSoundPlay detached IDs increase");
            check(session.TryTakeSoundCommand(out _), "Second detached play is queued");
            int current = session.QueueSound("WJ001", 0);
            check(current == -1 &&
                  session.TryTakeSoundCommand(out Pal4SoundCommand currentPlay) &&
                  currentPlay.Kind == Pal4SoundCommandKind.Play &&
                  currentPlay.Mode == 0 && currentPlay.Id == -1,
                "gi2DSoundPlay mode>=0 returns -1 and targets the current slot");
            session.QueueSoundStop();
            check(session.TryTakeSoundCommand(out Pal4SoundCommand stop) &&
                  stop.Kind == Pal4SoundCommandKind.StopCurrent,
                "gi2DSoundStop queues a current-slot stop");
            check(session.QueueSoundStopId(3) &&
                  session.TryTakeSoundCommand(out Pal4SoundCommand stopId) &&
                  stopId.Kind == Pal4SoundCommandKind.StopId && stopId.Id == 3,
                "gi2DSoundStopID queues the requested detached ID");
            check(!session.QueueSoundStopId(-1),
                "gi2DSoundStopID ignores a negative ID");
            check(session.QueueSound("PAL4_MISSING_SOUND_TEST", -1) == -1 &&
                  !session.TryTakeSoundCommand(out _),
                "A missing WAV returns -1 and queues no detached sample");
            for (int i = 0; i < 300; i++) session.QueueSoundStopId(i);
            int queued = 0;
            while (session.TryTakeSoundCommand(out _)) queued++;
            check(queued == 256,
                $"The sound command queue is capped for headless runs (got {queued})");
        }

        using (var library = new Pal4ScriptLibrary(Path.Combine(root, "script.cpk")))
        using (var scenes = new Pal4SceneData(Path.Combine(root, "scenedata.cpk")))
        {
            var game = new Pal4GameSession(library) { DataRoot = root, SceneData = scenes };
            check(game.StartAtStoryPoint(Pal4StoryPoints.Find("qingluan-after-opening")!), "PAL4 pickup fixture starts");
            game.RunUntilIdle(20000);
            while (game.TryTakeSoundCommand(out _)) { }
            var pickup = game.Population.Objects.Single(item => item.Name == "item001" && item.Kind == GobKind.Pickup);
            var rewards = new List<(int Id, int Count)>();
            game.ItemRewarded += (id, count) => rewards.Add((id, count));
            game.DebugSetPlayerPosition(pickup.Position);
            check(game.TryInteract() && rewards.SequenceEqual(new[] { (3000, 1) }) &&
                  game.TryTakeSoundCommand(out var sound) && sound.Kind == Pal4SoundCommandKind.PlayOneShot && sound.Name == "WA06",
                "A real scene pickup emits its item notice and WA06");
            check(!game.TryInteract() && rewards.Count == 1 && !game.TryTakeSoundCommand(out _),
                "A collected scene pickup cannot repeat its notice or sound");
        }

        // H_081's Sound3DObject plays WE050.wav once at effect time zero.
        using var archive = Pal4CpkArchive.Open(Path.Combine(root, "Effect.cpk"));
        Pal4EffectDefinition? Load(string name)
        {
            Pal4CpkEntry? entry = archive.FindByPath($"script/{name}.eft") ?? archive.Find($"{name}.eft");
            return entry == null ? null : Pal4EffectDefinition.Parse(name, archive.ReadAllBytes(entry));
        }

        Pal4EffectDefinition? duel = Load("H_081");
        check(duel?.Sounds.Count == 1 &&
              duel.Sounds[0].File.Equals("WE050.wav", StringComparison.OrdinalIgnoreCase) &&
              duel.Sounds[0].PlayTime == 0f && !duel.Sounds[0].Loop && !duel.Sounds[0].Spatial,
            "H_081 parses its one-shot WE050.wav Sound3DObject");

        // H_112's PlaySound3DTask sets Loop>0; the sample loops with the effect.
        Pal4EffectDefinition? loop = Load("H_112");
        check(loop?.Sounds.Any(s => s.Loop) == true,
            "H_112 parses a looping PlaySound3DTask");

        // H_B06_X02.1 delays its second sample to 1.3s.
        Pal4EffectDefinition? delayed = Load("H_B06_X02.1");
        check(delayed?.Sounds.Any(s => MathF.Abs(s.PlayTime - 1.3f) < 0.01f) == true,
            "H_B06_X02.1 preserves the authored 1.3s sound delay");
    }
}
