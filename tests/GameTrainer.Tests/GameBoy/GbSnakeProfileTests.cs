using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;
using GameTrainer.GameBoy.Snake;

namespace GameTrainer.Tests.GameBoy;

[Collection("LibretroCore")]
public sealed class GbSnakeProfileTests
{
    [Fact]
    public void GbSnakeProfile_ReadWramState_ParsesScoreAndGameOverCorrectly()
    {
        var wram = new byte[0x200];

        // Active gameplay with score = 0
        var initial = GbSnakeProfile.ReadWramState(wram);
        Assert.Equal(0, initial.Score);
        Assert.False(initial.IsGameOver);

        // Active gameplay with score = 259 (0x0103 little-endian)
        wram[GbSnakeProfile.ScoreLowOffset] = 0x03;
        wram[GbSnakeProfile.ScoreHighOffset] = 0x01;
        var midGame = GbSnakeProfile.ReadWramState(wram);
        Assert.Equal(259, midGame.Score);
        Assert.False(midGame.IsGameOver);

        // Game over sentinel (0xFFFF) -> IsGameOver = true, Score = 0 (never +65535 reward)
        wram[GbSnakeProfile.ScoreLowOffset] = 0xFF;
        wram[GbSnakeProfile.ScoreHighOffset] = 0xFF;
        var gameOver = GbSnakeProfile.ReadWramState(wram);
        Assert.Equal(0, gameOver.Score);
        Assert.True(gameOver.IsGameOver);

        // Truncated WRAM buffer throws ArgumentOutOfRangeException
        var shortWram = new byte[GbSnakeProfile.ScoreHighOffset];
        Assert.Throws<ArgumentOutOfRangeException>(() => GbSnakeProfile.ReadWramState(shortWram));
    }

    [Fact]
    public void GbSnakeProfile_Create_DefinesExpectedActionsRewardsAndSpec()
    {
        var profile = GbSnakeProfile.Create();

        Assert.Equal("gb-snake", profile.Id);
        Assert.Equal(
            [GameBoyButtons.Up, GameBoyButtons.Down, GameBoyButtons.Left, GameBoyButtons.Right],
            profile.ActionButtons);
        Assert.Equal(["Up", "Down", "Left", "Right"], profile.ActionNames);
        Assert.Equal(3.0f, profile.AppleReward);
        Assert.Equal(-1.0f, profile.DeathPenalty);
        Assert.Equal(-0.003f, profile.StepPenalty);
        Assert.Equal(250, profile.MaxSteps);
        Assert.Equal(45, profile.StarvationLimit);
        Assert.Equal(0, profile.MaxJitterFrames);
        // Observations use the hue-class palette so apples, walls, and the snake stay distinct after downsampling.
        Assert.Equal<Func<byte, byte, byte, float>?>(GbSnakeProfile.PaletteIntensity, profile.PixelIntensity);
        Assert.True(profile.FrameSkip > 0);
        Assert.InRange(profile.ActionHoldFrames, 1, profile.FrameSkip);
        Assert.NotEmpty(profile.BootSequence);

        var spec = profile.BuildSpec();
        Assert.Equal(4, spec.ActionCount);
        Assert.Equal(4, spec.VisualChannels);
        Assert.Equal(36, spec.VisualHeight);
        Assert.Equal(40, spec.VisualWidth);
    }

    [Fact]
    public void GbSnakeProfile_Create_CyclesSelectForFreshAppleLayouts_WithDisjointTrainingAndEvaluationRanges()
    {
        var profile = GbSnakeProfile.Create();

        Assert.True(profile.SupportsMultipleLayouts);
        // Boot stops on the map (enable_move == 0) after nine Select presses: 1 -> 10 apples, gameplay not started.
        Assert.Equal(9, profile.BootSequence.Count(step => step.Buttons == GameBoyButtons.Select));
        Assert.Equal(1, profile.BootSequence.Count(step => step.Buttons == GameBoyButtons.Start));
        Assert.Contains(profile.GameplayStartSequence!, step => step.Buttons == GameBoyButtons.Start);

        // Ten Select presses wrap 10 -> 1 -> 10 apples with the ROM's RNG advanced (a fresh layout).
        var advance = profile.LayoutAdvanceSequence!;
        Assert.Equal(10, advance.Count(step => step.Buttons == GameBoyButtons.Select));
        // The wrap redraws the whole map; releases shorter than 8 frames drop the next press on SameBoy.
        Assert.All(advance.Where(step => step.Buttons == GameBoyButtons.None), step => Assert.True(step.Frames >= 8));

        var training = GbSnakeProfile.TrainingLayouts;
        var evaluation = GbSnakeProfile.EvaluationLayouts;
        Assert.True(training.Count > 1);
        Assert.True(evaluation.Count > 1);
        Assert.True(
            evaluation.First >= training.First + training.Count
                || training.First >= evaluation.First + evaluation.Count,
            "Evaluation layouts must be held out from training layouts.");
    }

    [Fact]
    public void GbSnakeProfile_PaletteIntensity_SeparatesBackgroundOutlinesWallsSnakeAndApples()
    {
        // SameBoy CGB colours observed in gb-snake frames.
        var background = GbSnakeProfile.PaletteIntensity(255, 255, 255);
        var outline = GbSnakeProfile.PaletteIntensity(0, 57, 41);
        var wallLight = GbSnakeProfile.PaletteIntensity(255, 189, 0);
        var wallShade = GbSnakeProfile.PaletteIntensity(214, 148, 0);
        var snakeLight = GbSnakeProfile.PaletteIntensity(57, 189, 66);
        var snakeShade = GbSnakeProfile.PaletteIntensity(33, 115, 49);
        var apple = GbSnakeProfile.PaletteIntensity(231, 82, 0);

        Assert.Equal(0f, background);
        Assert.Equal(1f, apple);
        Assert.Equal(wallLight, wallShade);
        Assert.Equal(snakeLight, snakeShade);
        Assert.True(apple > snakeLight && snakeLight > wallLight && wallLight > outline && outline > background);
    }

    [Fact]
    public void GbSnakeDescriptor_CreateEnvironment_DrawsTrainingLayoutsByDefault_AndHeldOutLayoutsOnRequest()
    {
        var descriptor = new GbSnakeDescriptor(coreFactory: () => new FakeGameBoyCore());
        var training = GbSnakeProfile.TrainingLayouts;
        var evaluation = GbSnakeProfile.EvaluationLayouts;

        using (var env = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(1)))
        {
            for (var episode = 0; episode < 10; episode++)
            {
                env.Reset();
                Assert.InRange(env.CurrentStartLayout, training.First, training.First + training.Count - 1);
            }
        }

        using (var env = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(1), evaluation))
        {
            for (var episode = 0; episode < 10; episode++)
            {
                env.Reset();
                Assert.InRange(env.CurrentStartLayout, evaluation.First, evaluation.First + evaluation.Count - 1);
            }
        }
    }

    [Fact]
    public void GbSnakeRealCore_LayoutCycling_StartsGameplayWithTenApplesOnDistinctBoards()
    {
        var corePath = GbSnakeDescriptor.ResolveDefaultCorePath();
        if (!File.Exists(corePath))
        {
            // Native SameBoy core is optional in unit CI; return cleanly when not provisioned.
            return;
        }

        var boards = new List<byte[]>();
        for (var layout = 0; layout < 3; layout++)
        {
            LibretroGameBoyCore? core = null;
            var descriptor = new GbSnakeDescriptor(coreFactory: () => core = new LibretroGameBoyCore(corePath));
            using var env = (GameBoyEnvironment)descriptor.CreateEnvironment(
                new Random(0), new StartLayoutRange(layout, 1));

            env.Reset();

            var wram = core!.ReadWram();
            Assert.Equal(1, wram[GbSnakeProfile.EnableMoveOffset]);
            Assert.Equal(10, wram[GbSnakeProfile.NumApplesOffset]);
            Assert.Equal(0, env.LastScore);
            boards.Add(env.LastRawRgb24Frame.ToArray());
        }

        Assert.NotEqual(boards[0], boards[1]);
        Assert.NotEqual(boards[0], boards[2]);
        Assert.NotEqual(boards[1], boards[2]);
    }

    [Fact]
    public void GbSnakeRealCore_ResetRestoresTheInitialFramebuffer()
    {
        var corePath = GbSnakeDescriptor.ResolveDefaultCorePath();
        var romPath = GbSnakeDescriptor.ResolveDefaultRomPath();
        if (!File.Exists(corePath) || !File.Exists(romPath))
        {
            return;
        }

        LibretroGameBoyCore? core = null;
        var descriptor = new GbSnakeDescriptor(
            romPath,
            corePath,
            coreFactory: () => core = new LibretroGameBoyCore(corePath));
        using var env = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(1), new StartLayoutRange(0, 1));

        env.Reset();
        var initialFrame = env.LastRawRgb24Frame.ToArray();

        for (var frame = 0; frame < 60; frame++)
        {
            core!.StepFrame();
        }

        env.Reset();

        Assert.Equal(initialFrame, env.LastRawRgb24Frame);
    }

    [Fact]
    public void GbSnakeDescriptor_ThrowsGbRomInvalid_WhenRomPathMissingOrCorrupt()
    {
        var missingPath = Path.Combine(
            Directory.GetCurrentDirectory(),
            $"missing_snake_{Guid.NewGuid():N}.gb");

        var missingDescriptor = new GbSnakeDescriptor(
            romPath: missingPath,
            coreFactory: () => new FakeGameBoyCore());

        var missingEx = Assert.Throws<InvalidOperationException>(() => missingDescriptor.CreateEnvironment());
        Assert.Equal(ErrorCodes.GbRomInvalid, ErrorDiagnostic.Code(missingEx));

        var corruptPath = Path.Combine(
            Directory.GetCurrentDirectory(),
            $"corrupt_snake_{Guid.NewGuid():N}.gb");
        try
        {
            File.WriteAllBytes(corruptPath, new byte[64]);

            var corruptDescriptor = new GbSnakeDescriptor(
                romPath: corruptPath,
                coreFactory: () => new FakeGameBoyCore());

            var corruptEx = Assert.Throws<InvalidOperationException>(() => corruptDescriptor.CreateEnvironment());
            Assert.Equal(ErrorCodes.GbRomInvalid, ErrorDiagnostic.Code(corruptEx));

            // Full-size buffer with invalid header checksum (0x14D) must also fail with GbRomInvalid
            var badChecksumRom = new byte[0x200];
            badChecksumRom[0x14D] = 0x00; // Computed checksum for all-zero 0x134..0x14C is 0xE7, not 0x00
            File.WriteAllBytes(corruptPath, badChecksumRom);

            var badChecksumEx = Assert.Throws<InvalidOperationException>(() => corruptDescriptor.CreateEnvironment());
            Assert.Equal(ErrorCodes.GbRomInvalid, ErrorDiagnostic.Code(badChecksumEx));
        }
        finally
        {
            if (File.Exists(corruptPath))
            {
                File.Delete(corruptPath);
            }
        }
    }

    [Fact]
    public void GameBoyGames_ExposesGbSnakeDescriptorById()
    {
        var descriptor = GameBoyGames.FindById("gb-snake");
        Assert.NotNull(descriptor);
        Assert.Equal(GbSnakeProfile.GameId, descriptor.Id);
        Assert.Contains(GameBoyGames.All, g => g.Id == GbSnakeProfile.GameId);
        Assert.Null(GameBoyGames.FindById("nonexistent-gb-game"));
    }

    [Fact]
    public void GbSnakeRealCore_SmokeTest_BootsAndStepsWhenCoreProvisioned()
    {
        var corePath = GbSnakeDescriptor.ResolveDefaultCorePath();
        if (!File.Exists(corePath))
        {
            // Native SameBoy core is optional in unit CI; return cleanly when not provisioned.
            return;
        }

        var descriptor = new GbSnakeDescriptor(corePath: corePath);
        using var env = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(42), StartLayoutRange.Single);

        env.Reset();
        var initialVisual = env.GetVisualObservation();
        Assert.Equal(4, initialVisual.Channels);
        Assert.Equal(36, initialVisual.Height);
        Assert.Equal(40, initialVisual.Width);
        Assert.Contains(initialVisual.Pixels, v => v > 0f);

        // Step 20 actions (Up once, then Left into the left wall to test D-pad response and wall collision)
        var sawTermination = false;
        for (var i = 0; i < 20; i++)
        {
            var action = i == 0 ? 0 : 2; // Up once, then Left into the left wall
            var outcome = env.Step(action);
            Assert.True(float.IsFinite(outcome.Reward));
            Assert.False(outcome.ReachedGoal);

            var frame = env.GetVisualObservation();
            Assert.Equal(4 * 36 * 40, frame.Pixels.Length);
            Assert.Contains(frame.Pixels, v => v > 0f);

            if (outcome.Terminated)
            {
                sawTermination = true;
                break;
            }
        }

        Assert.True(sawTermination, "Expected snake to collide with the left wall and terminate within 20 steps.");
    }
}
