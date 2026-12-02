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
        Assert.Equal(1.0f, profile.AppleReward);
        Assert.Equal(-1.0f, profile.DeathPenalty);
        Assert.Equal(-0.005f, profile.StepPenalty);
        Assert.Equal(500, profile.MaxSteps);
        Assert.Equal(150, profile.StarvationLimit);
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
        using var env = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(42));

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
