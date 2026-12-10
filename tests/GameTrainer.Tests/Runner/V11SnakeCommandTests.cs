using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameTrainer.Brain;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;
using GameTrainer.GameBoy.Snake;
using GameTrainer.Gui;
using GameTrainer.Runner;
using GameTrainer.Tests.GameBoy;

namespace GameTrainer.Tests.Runner;

[Collection("Visual milestone")]
public class V11SnakeCommandTests
{
    [Fact]
    public void RunnerCommand_ParsesGbSnakeAndRomCoreOptions()
    {
        var options = RunnerCommand.ParseOptions([
            "--game", "gb-snake",
            "--modality", "Visual",
            "--mode", "Scratch",
            "--rom", "foo.gb",
            "--core", "bar.dll"
        ]);

        Assert.Equal("gb-snake", options.GameId);
        Assert.Equal(TrainingModality.Visual, options.Modality);
        Assert.Equal(GenerationalMode.Scratch, options.Mode);
        Assert.Equal("foo.gb", options.RomPath);
        Assert.Equal("bar.dll", options.CorePath);
    }

    [Fact]
    public void V11SnakeCommand_WithFakeCore_WritesReportJsonPlaybackHtmlAndCatalogRuns()
    {
        WithDirectory(directory =>
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = V11SnakeCommand.Run(
                ["--version", "v1.1-smoke", "--episodes", "2", "--catalog", directory],
                output,
                error,
                coreFactory: CreateDeterministicSnakeFakeCore,
                evaluationEpisodesOverride: 3);

            Assert.Equal(2, exitCode);
            Assert.Empty(error.ToString());

            var reportPath = Path.Combine(directory, "benchmarks", "v1.1-smoke", "report.json");
            var playbackPath = Path.Combine(directory, "benchmarks", "v1.1-smoke", "playback.html");
            Assert.True(File.Exists(reportPath));
            Assert.True(File.Exists(playbackPath));

            var originalReportText = File.ReadAllText(reportPath);
            using var report = JsonDocument.Parse(originalReportText);
            var root = report.RootElement;
            Assert.Equal("v1.1-smoke", root.GetProperty("version").GetString());
            Assert.Equal("gb-snake", root.GetProperty("gameId").GetString());
            Assert.Equal("NotQualified", root.GetProperty("status").GetString());
            Assert.False(root.GetProperty("passed").GetBoolean());
            Assert.Equal(3.0f, root.GetProperty("targetMeanApples").GetSingle());
            Assert.Equal(3.0f, root.GetProperty("minRandomMultiplier").GetSingle());
            Assert.Equal(2.0f, root.GetProperty("aggregateMeanApples").GetSingle(), precision: 3);
            Assert.Equal(2.0f, root.GetProperty("randomMeanApples").GetSingle(), precision: 3);
            var trainingLayouts = root.GetProperty("trainingLayouts");
            Assert.Equal(GbSnakeProfile.TrainingLayouts.First, trainingLayouts.GetProperty("first").GetInt32());
            Assert.Equal(GbSnakeProfile.TrainingLayouts.Count, trainingLayouts.GetProperty("count").GetInt32());
            var evaluationLayouts = root.GetProperty("evaluationLayouts");
            Assert.Equal(GbSnakeProfile.EvaluationLayouts.First, evaluationLayouts.GetProperty("first").GetInt32());
            Assert.Equal(GbSnakeProfile.EvaluationLayouts.Count, evaluationLayouts.GetProperty("count").GetInt32());

            var runs = root.GetProperty("runs").EnumerateArray().ToArray();
            Assert.Equal(5, runs.Length);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, runs.Select(r => r.GetProperty("seed").GetInt32()));
            foreach (var run in runs)
            {
                var eval = run.GetProperty("evaluation");
                Assert.Equal(3, eval.GetProperty("episodes").GetInt32());
                Assert.Equal(2.0f, eval.GetProperty("meanApples").GetSingle(), precision: 3);
                Assert.Equal(2, eval.GetProperty("maxApples").GetInt32());
                Assert.Equal(3, eval.GetProperty("deaths").GetInt32());
                Assert.Equal(0, eval.GetProperty("truncations").GetInt32());
                Assert.True(File.Exists(run.GetProperty("checkpointPath").GetString()));
            }

            var playback = File.ReadAllText(playbackPath);
            Assert.Contains("application/json", playback);
            Assert.DoesNotContain("https://", playback);
            Assert.DoesNotContain("http://", playback);
            var replayJson = Regex.Match(
                playback,
                """<script id="replay-data" type="application/json">(.*?)</script>""",
                RegexOptions.Singleline).Groups[1].Value;
            using var replay = JsonDocument.Parse(replayJson);
            Assert.Equal(3, replay.RootElement.GetArrayLength());
            foreach (var episode in replay.RootElement.EnumerateArray())
            {
                Assert.Equal(1, episode.GetProperty("seed").GetInt32());
                // Saved checkpoints are scored on held-out layouts, never on the layouts they trained on.
                Assert.InRange(
                    episode.GetProperty("startLayout").GetInt32(),
                    GbSnakeProfile.EvaluationLayouts.First,
                    GbSnakeProfile.EvaluationLayouts.First + GbSnakeProfile.EvaluationLayouts.Count - 1);
                Assert.Equal(2, episode.GetProperty("apples").GetInt32());
                Assert.True(episode.GetProperty("died").GetBoolean());
                var frames = episode.GetProperty("frames").EnumerateArray().ToArray();
                Assert.Equal(4, frames.Length);
                Assert.Equal(JsonValueKind.Null, frames[0].GetProperty("action").ValueKind);
                Assert.Equal(2, frames[^1].GetProperty("apples").GetInt32());

                var rleBytes = Convert.FromBase64String(frames[0].GetProperty("rgbRle").GetString()!);
                var decodedPixelCount = 0;
                for (var i = 0; i < rleBytes.Length; i += 4)
                {
                    decodedPixelCount += rleBytes[i];
                }

                Assert.Equal(IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight, decodedPixelCount);
            }

            var store = new CatalogStore(directory);
            var snakeGame = store.GetGame("gb-snake");
            Assert.NotNull(snakeGame);
            Assert.Equal(5, snakeGame!.Versions.Count);
            Assert.All(snakeGame.Versions, version =>
            {
                Assert.Equal(TrainingModality.Visual, version.Modality);
                Assert.Equal(GenerationalMode.Scratch, version.Mode);
                Assert.Null(version.ParentVersion);
            });

            var dashboard = new DashboardViewModel(store);
            Assert.Contains(dashboard.Games, g => g.GameId == "gb-snake");
            Assert.Equal(5, dashboard.ModelVersions.Count);
            Assert.Contains("Saved checkpoint evaluation:", dashboard.SelectedVersionTrainingLog);

            // Re-running the same version must fail with BENCHMARK_ALREADY_EXISTS and never overwrite.
            using var rerunOut = new StringWriter();
            using var rerunErr = new StringWriter();
            var rerunExit = RunnerCommand.Run(
                ["v1.1", "--version", "v1.1-smoke", "--episodes", "2", "--catalog", directory],
                rerunOut,
                rerunErr);

            Assert.Equal(1, rerunExit);
            Assert.Contains(ErrorCodes.BenchmarkAlreadyExists, rerunErr.ToString());
            Assert.Equal(originalReportText, File.ReadAllText(reportPath));
        });
    }

    [Theory]
    [InlineData("--version", "../escape")]
    [InlineData("--unknown", "value")]
    public void V11SnakeCommand_WithInvalidOptions_RejectsBeforeCreatingCatalog(string option, string value)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"v11-test-{Guid.NewGuid():N}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            var exitCode = RunnerCommand.Run(
                ["v1.1", "--episodes", "1", "--catalog", directory, option, value],
                output,
                error);

            Assert.Equal(1, exitCode);
            Assert.False(Directory.Exists(directory));
            Assert.Contains(ErrorCodes.CliInvalidOption, error.ToString());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void DashboardViewModel_DefaultDescriptors_IncludesGbSnakeWithoutRequiringNativeCore()
    {
        WithDirectory(directory =>
        {
            var store = new CatalogStore(directory);
            var dashboard = new DashboardViewModel(store);

            Assert.Contains(dashboard.UnregisteredDescriptors, d => d.Id == GbSnakeProfile.GameId);
        });
    }

    /// <summary>
    /// Creates a deterministic <see cref="FakeGameBoyCore"/> simulating a 3-step Snake episode:
    /// step 1 eats apple 1 (score=1), step 2 eats apple 2 (score=2), step 3 dies
    /// (0xFFFF sentinel -> ReadWramState score=0, gameOver=true).
    /// </summary>
    private static IGameBoyCore CreateDeterministicSnakeFakeCore()
    {
        // Scratch WRAM (beyond every Snake offset) so each layout's save state carries its own gameplay anchor.
        const int mapFlagOffset = 0x1F00;
        const int gameplayAnchorOffset = 0x1F04;
        var core = new FakeGameBoyCore();
        core.FillFramebuffer(224, 248, 208);

        core.OnStepFrame = c =>
        {
            if (c.CurrentButtons == GameBoyButtons.Select)
            {
                // Select only works on the map, so it marks that the title screen is behind us.
                c.Wram[mapFlagOffset] = 1;
                return;
            }

            if (c.CurrentButtons == GameBoyButtons.Start)
            {
                // The map's Start press (not the title's) begins gameplay after the profile's 2-frame release.
                if (c.Wram[mapFlagOffset] == 1)
                    BinaryPrimitives.WriteInt32LittleEndian(c.Wram.AsSpan(gameplayAnchorOffset, 4), c.FrameCount + 2);
                return;
            }

            var anchor = BinaryPrimitives.ReadInt32LittleEndian(c.Wram.AsSpan(gameplayAnchorOffset, 4));
            var gameplayFrames = c.FrameCount - anchor;
            if (anchor == 0 || gameplayFrames <= 0)
            {
                return;
            }

            // Each RL step is FrameSkip=8 frames.
            if (gameplayFrames >= 24)
            {
                // Game-over sentinel 0xFFFF (GbSnakeProfile.ReadWramState returns Score=0, IsGameOver=true)
                c.Wram[GbSnakeProfile.ScoreLowOffset] = 0xFF;
                c.Wram[GbSnakeProfile.ScoreHighOffset] = 0xFF;
                c.FillFramebuffer(48, 98, 48);
            }
            else if (gameplayFrames >= 16)
            {
                c.Wram[GbSnakeProfile.ScoreLowOffset] = 2;
                c.Wram[GbSnakeProfile.ScoreHighOffset] = 0;
                c.FillFramebuffer(139, 172, 15);
            }
            else if (gameplayFrames >= 8)
            {
                c.Wram[GbSnakeProfile.ScoreLowOffset] = 1;
                c.Wram[GbSnakeProfile.ScoreHighOffset] = 0;
                c.FillFramebuffer(155, 188, 15);
            }
        };

        return core;
    }

    private static void WithDirectory(Action<string> action)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"v11-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
